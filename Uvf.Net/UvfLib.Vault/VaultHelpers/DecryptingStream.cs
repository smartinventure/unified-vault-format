// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Buffers;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Stream that decrypts a UVF v3 or Cryptomator v8 file as it is read. Small or unaligned reads go through a
    /// one-chunk plaintext buffer. A read that starts on a chunk boundary and covers whole chunks fetches their
    /// ciphertext with one read and decrypts them in parallel straight into the caller's buffer.
    /// Opening a UVF file authenticates its last chunk, so a truncated file is rejected before any content is returned.
    /// </summary>
    internal class DecryptingStream : Stream
    {
        /// <summary>Whole chunks fetched per bulk read (2 MiB of ciphertext).</summary>
        private const int MAX_BULK_CHUNKS = 64;
        /// <summary>Below this many chunks a bulk read decrypts on the calling thread.</summary>
        private const int PARALLEL_THRESHOLD = 4;

        private readonly Stream _inputStream;
        private readonly bool _leaveOpen;
        private readonly FileChangeTiming _timing;
        private readonly FileHeader _fileHeader;
        private readonly BlockLayout _layout;
        private readonly int _plaintextChunkSize;
        private readonly int _ciphertextChunkSize;
        private readonly ChunkCipher _cipher;
        private readonly ChunkCipherPool _cipherPool;
        private readonly byte[] _ciphertextChunkBuffer;
        private readonly byte[] _plaintextChunkBuffer;
        private int _plaintextBufferLength = 0;
        private long _currentChunkNumber = 0;
        private bool _isDisposed = false;
        private long _virtualPosition = 0;  // Track position in decrypted stream
        private long _storedLength;  // Decrypted length of the stored blocks
        private long _virtualLength;  // Total decrypted length; zeros follow the stored blocks

        public DecryptingStream(Cryptor cryptor, Stream inputStream, bool leaveOpen, FileChangeTiming? timing = null)
        {
            ArgumentNullException.ThrowIfNull(cryptor);
            _inputStream = inputStream ?? throw new ArgumentNullException(nameof(inputStream));
            _leaveOpen = leaveOpen;
            _timing = timing ?? FileChangeTiming.Default;

            if (!_inputStream.CanRead) throw new ArgumentException("Input stream must be readable.", nameof(inputStream));
            if (cryptor.FileHeaderCryptor() == null || cryptor.FileContentCryptor() == null)
                throw new InvalidOperationException("Cryptor not fully initialized for file operations.");

            bool isUvf = cryptor.FileHeaderCryptor() is UvfLib.Core.V3.FileHeaderCryptorImpl;
            _layout = isUvf ? BlockLayout.Uvf : BlockLayout.CryptomatorV8;
            _plaintextChunkSize = _layout.CleartextSize;
            _ciphertextChunkSize = _layout.CiphertextSize;
            _ciphertextChunkBuffer = new byte[_ciphertextChunkSize];
            _plaintextChunkBuffer = new byte[_plaintextChunkSize];

            if (isUvf)
            {
                (_fileHeader, _storedLength) = UvfFileOpener.Open(cryptor, _inputStream, _timing, _plaintextChunkBuffer);
                _currentChunkNumber = GetChunkNumber(_storedLength); // the last chunk is in the buffer now
                _plaintextBufferLength = GetOffsetInChunk(_storedLength);
            }
            else
            {
                _fileHeader = ReadCryptomatorHeader(cryptor, _inputStream);
                _storedLength = _layout.CleartextLengthForListing(_inputStream.Length);
            }

            _virtualLength = _storedLength;
            _cipher = ChunkCipher.For(_fileHeader);
            _cipherPool = new ChunkCipherPool(_fileHeader);
        }

        /// <summary>The cleartext length of the stored blocks.</summary>
        public long StoredLength => _storedLength;

        /// <summary>Whether these blocks can be read without the encrypted file: it is one block, and it is in the buffer.</summary>
        public bool Holds(BlockRange range) =>
            _plaintextBufferLength > 0 && range.First == _currentChunkNumber && range.End == range.First + 1;

        /// <summary>Takes over what other handles of the file did.</summary>
        /// <param name="length">The length now.</param>
        /// <param name="changed">Where they may have written.</param>
        public void Refresh(ContentLength length, BlockRange changed)
        {
            CheckDisposed();
            _storedLength = length.Stored;
            _virtualLength = length.Visible;
            if (changed.Contains(_currentChunkNumber))
            {
                _plaintextBufferLength = 0;
            }
        }

        private static FileHeader ReadCryptomatorHeader(Cryptor cryptor, Stream input)
        {
            byte[] encryptedHeader = new byte[BlockLayout.FileHeaderSize];
            if (ReadUpTo(input, encryptedHeader) < encryptedHeader.Length)
            {
                throw new InvalidCiphertextException("Input stream ended before header could be fully read.");
            }

            return cryptor.FileHeaderCryptor().DecryptHeader(encryptedHeader);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (buffer.Length - offset < count) throw new ArgumentException("Invalid offset length combination.");
            return Read(buffer.AsSpan(offset, count));
        }

        /// <summary>Reads into the caller's memory (no intermediate array), e.g. a native buffer.</summary>
        public override int Read(Span<byte> destination)
        {
            CheckDisposed();
            if (_virtualPosition >= _virtualLength) return 0;

            int count = (int)Math.Min(destination.Length, _virtualLength - _virtualPosition);
            int total = 0;
            while (total < count)
            {
                Span<byte> rest = destination.Slice(total, count - total);
                int n = ReadWholeChunks(rest);
                if (n == 0) n = ReadFromChunkBuffer(rest);
                if (n == 0) n = ReadZeros(rest);
                if (n == 0) break; // end of the ciphertext
                total += n;
            }
            return total;
        }

        /// <summary>Behind the stored blocks, a file that a handle has extended reads as zeros.</summary>
        private int ReadZeros(Span<byte> destination)
        {
            if (_virtualPosition < _storedLength) return 0;

            destination.Clear();
            _virtualPosition += destination.Length;
            return destination.Length;
        }

        /// <summary>
        /// The bulk path: when the position is on a chunk boundary and at least two full chunks are wanted, read
        /// their ciphertext at once and decrypt each straight into <paramref name="destination"/>. Returns 0 when
        /// the request doesn't qualify. The file's last chunk may be short and is left to the buffered path.
        /// </summary>
        private int ReadWholeChunks(Span<byte> destination)
        {
            if (GetOffsetInChunk(_virtualPosition) != 0 || !_inputStream.CanSeek) return 0;

            long first = GetChunkNumber(_virtualPosition);
            long fullChunksInFile = _storedLength / _plaintextChunkSize;
            int chunks = (int)Math.Min(Math.Min(destination.Length / _plaintextChunkSize, fullChunksInFile - first), MAX_BULK_CHUNKS);
            if (chunks < 2) return 0;

            int ciphertextBytes = chunks * _ciphertextChunkSize;
            byte[] ciphertext = ArrayPool<byte>.Shared.Rent(ciphertextBytes);
            try
            {
                _inputStream.Position = GetChunkStartPosition(first);
                if (ReadUpTo(_inputStream, ciphertext.AsSpan(0, ciphertextBytes)) < ciphertextBytes)
                {
                    throw new InvalidCiphertextException($"Ciphertext ended inside chunk range {first}..{first + chunks - 1}. Possible truncation.");
                }
                DecryptAll(ciphertext, destination.Slice(0, chunks * _plaintextChunkSize), first, chunks);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(ciphertext); // ciphertext only: no need to wipe
            }

            _virtualPosition += (long)chunks * _plaintextChunkSize;
            _plaintextBufferLength = 0; // the input moved on; the buffered path re-seeks
            return chunks * _plaintextChunkSize;
        }

        private unsafe void DecryptAll(byte[] ciphertext, Span<byte> destination, long firstChunk, int chunks)
        {
            if (chunks < PARALLEL_THRESHOLD)
            {
                for (int i = 0; i < chunks; i++)
                {
                    DecryptInto(_cipher, ciphertext, destination, firstChunk, i);
                }
                return;
            }

            // Parallel workers can't capture a Span; the destination stays pinned for the duration of the loop.
            fixed (byte* dest = destination)
            {
                byte* destPtr = dest;
                int destLength = destination.Length;
                try
                {
                    Parallel.For(0, chunks,
                        () => _cipherPool.Rent(),
                        (i, _, cipher) =>
                        {
                            DecryptInto(cipher, ciphertext, new Span<byte>(destPtr, destLength), firstChunk, i);
                            return cipher;
                        },
                        cipher => _cipherPool.Return(cipher));
                }
                catch (AggregateException ae) when (ae.InnerExceptions.Count > 0)
                {
                    ExceptionDispatchInfo.Capture(ae.InnerExceptions[0]).Throw();
                }
            }
        }

        private void DecryptInto(ChunkCipher cipher, byte[] ciphertext, Span<byte> destination, long firstChunk, int i)
        {
            long chunkNumber = firstChunk + i;
            try
            {
                cipher.Decrypt(ciphertext.AsSpan(i * _ciphertextChunkSize, _ciphertextChunkSize),
                    destination.Slice(i * _plaintextChunkSize, _plaintextChunkSize), chunkNumber);
            }
            catch (AuthenticationTagMismatchException ex)
            {
                throw AuthenticationFailure(chunkNumber, ex);
            }
        }

        /// <summary>The buffered path: copy from the current chunk, decrypting it first if needed.</summary>
        private int ReadFromChunkBuffer(Span<byte> destination)
        {
            if (_virtualPosition >= _storedLength) return 0;

            long requiredChunk = GetChunkNumber(_virtualPosition);
            if (requiredChunk != _currentChunkNumber || _plaintextBufferLength == 0)
            {
                bool isLoaded = LoadChunk(requiredChunk);
                if (_layout.HasEofBlock && _plaintextBufferLength < Math.Min(_plaintextChunkSize, _storedLength - GetChunkStart(requiredChunk)))
                {
                    throw new InvalidCiphertextException($"Ciphertext ended inside chunk {requiredChunk}. The file was cut after it was opened.");
                }
                if (!isLoaded) return 0;
            }

            int bufferOffset = GetOffsetInChunk(_virtualPosition);
            int available = _plaintextBufferLength - bufferOffset;
            if (available <= 0) return 0;

            int bytesToCopy = Math.Min(destination.Length, available);
            _plaintextChunkBuffer.AsSpan(bufferOffset, bytesToCopy).CopyTo(destination);
            _virtualPosition += bytesToCopy;
            return bytesToCopy;
        }

        /// <summary>
        /// Reads and decrypts chunk <paramref name="chunkNumber"/> into the plaintext buffer. An append by another
        /// handle replaces the last chunk of a UVF file, so that one may be half written right now.
        /// </summary>
        private bool LoadChunk(long chunkNumber)
        {
            if (!_layout.HasEofBlock || chunkNumber != GetChunkNumber(_storedLength))
            {
                return TryLoadChunk(chunkNumber);
            }

            var watch = new FileChangeWatch(_timing);
            while (true)
            {
                try
                {
                    return TryLoadChunk(chunkNumber);
                }
                catch (CryptoException)
                {
                    if (!watch.WaitForChange(_inputStream.Length, _ciphertextChunkBuffer))
                    {
                        throw;
                    }

                    UvfFileOpener.Refresh(_inputStream);
                }
            }
        }

        private bool TryLoadChunk(long chunkNumber)
        {
            _inputStream.Position = GetChunkStartPosition(chunkNumber);
            _currentChunkNumber = chunkNumber;
            _plaintextBufferLength = 0;

            int bytesRead = ReadUpTo(_inputStream, _ciphertextChunkBuffer);
            if (bytesRead == 0) return false;
            if (bytesRead < ChunkCipher.Overhead)
            {
                throw new InvalidCiphertextException($"Incomplete ciphertext chunk read (read {bytesRead}, needed at least {ChunkCipher.Overhead}). Possible truncation or corruption.");
            }

            try
            {
                _plaintextBufferLength = _cipher.Decrypt(_ciphertextChunkBuffer.AsSpan(0, bytesRead), _plaintextChunkBuffer, chunkNumber);
            }
            catch (AuthenticationTagMismatchException ex)
            {
                _plaintextChunkBuffer.AsSpan().Clear();
                throw AuthenticationFailure(chunkNumber, ex);
            }
            return true;
        }

        /// <summary>The exception each format has always thrown for a chunk that fails authentication.</summary>
        private Exception AuthenticationFailure(long chunkNumber, CryptographicException inner) => _layout.HasEofBlock
            ? new AuthenticationFailedException("Chunk decryption failed, possibly due to invalid authentication tag.", inner)
            : new AuthenticationTagMismatchException($"Chunk {chunkNumber} authentication failed", inner);

        private static int ReadUpTo(Stream stream, Span<byte> buffer)
        {
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = stream.Read(buffer.Slice(totalRead));
                if (read == 0) break; // End of stream
                totalRead += read;
            }
            return totalRead;
        }

        protected override void Dispose(bool disposing)
        {
            if (!_isDisposed)
            {
                if (disposing)
                {
                    DisposeSecrets();

                    if (!_leaveOpen)
                    {
                        _inputStream?.Dispose();
                    }
                }
                _isDisposed = true;
            }
            base.Dispose(disposing);
        }

        private void DisposeSecrets()
        {
            _cipher.Dispose();
            _cipherPool.Dispose();
            CryptographicOperations.ZeroMemory(_plaintextChunkBuffer);
            _fileHeader.Dispose(); // Dispose the content key within the header
        }

        private void CheckDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(GetType().FullName);
            }
        }

        // --- Stream abstract members implementation ---

        public override bool CanRead => true;
        public override bool CanSeek => _inputStream.CanSeek;
        public override bool CanWrite => false;

        public override long Length => _virtualLength;

        public override long Position
        {
            get => _virtualPosition;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override void Flush() { /* No-op for read-only stream */ }

        public override long Seek(long offset, SeekOrigin origin)
        {
            CheckDisposed();
            if (!_inputStream.CanSeek)
                throw new NotSupportedException("Underlying stream must support seeking.");

            long targetPosition = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _virtualPosition + offset,
                SeekOrigin.End => _virtualLength + offset,
                _ => throw new ArgumentException("Invalid seek origin", nameof(origin)),
            };

            if (targetPosition < 0)
                throw new IOException("Cannot seek before the beginning of the stream.");

            // Chunks are decrypted lazily on the next read, which also authenticates them.
            _virtualPosition = Math.Min(targetPosition, _virtualLength);
            return _virtualPosition;
        }

        private long GetChunkNumber(long position) => position / _plaintextChunkSize;

        private int GetOffsetInChunk(long position) => (int)(position % _plaintextChunkSize);

        private long GetChunkStart(long chunkNumber) => chunkNumber * _plaintextChunkSize;

        private long GetChunkStartPosition(long chunkNumber) =>
            BlockLayout.FileHeaderSize + (chunkNumber * _ciphertextChunkSize);

        public override void SetLength(long value) => throw new NotSupportedException("DecryptingStream length cannot be set.");
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("DecryptingStream does not support writing.");
    }
}
