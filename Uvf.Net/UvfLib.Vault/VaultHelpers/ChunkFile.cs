using System.Buffers;
using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// The encrypted chunks of a file on disk: loads, writes and cuts them. Several chunks are encrypted in parallel
    /// across cores, and runs of adjacent chunks go to the underlying stream as one write.
    /// In a format with an EOF block, the write that makes the file end in a full chunk carries the EOF block along, and
    /// a failed write is undone. So the file is complete after every call, and there is no separate step that could
    /// put an EOF block where another handle has written meanwhile.
    /// </summary>
    internal sealed class ChunkFile : IDisposable
    {
        /// <summary>Below this many chunks they are encrypted on the calling thread.</summary>
        private const int PARALLEL_THRESHOLD = 4;

        private readonly Stream _stream;
        private readonly ChunkCipher _cipher;
        private readonly ChunkCipherPool _cipherPool;
        private readonly int _encryptedChunkSize;

        public ChunkFile(Stream stream, FileHeader fileHeader)
        {
            ArgumentNullException.ThrowIfNull(stream);
            ArgumentNullException.ThrowIfNull(fileHeader);
            _stream = stream;
            _cipher = ChunkCipher.For(fileHeader);
            _cipherPool = new ChunkCipherPool(fileHeader);
            _encryptedChunkSize = Layout.CiphertextSize;
        }

        /// <summary>The block layout of the file's format.</summary>
        public BlockLayout Layout => _cipher.Layout;

        /// <summary>Counts the writes and cuts, also those that failed.</summary>
        public int Changes { get; private set; }

        /// <summary>The cipher of this file, for the calling thread only.</summary>
        public ChunkCipher Cipher => _cipher;

        /// <summary>Reads a chunk. One past the end of the file is new and empty.</summary>
        public ChunkBuffer Load(long chunkNumber)
        {
            var chunk = new ChunkBuffer(chunkNumber, Layout.CleartextSize);
            long start = GetChunkStart(chunkNumber);
            if (!_stream.CanSeek || _stream.Length <= start || IsEofBlock(start))
            {
                return chunk;
            }

            byte[] encrypted = ArrayPool<byte>.Shared.Rent(_encryptedChunkSize);
            try
            {
                int bytesRead = ReadAt(start, encrypted.AsSpan(0, _encryptedChunkSize));
                if (bytesRead >= ChunkCipher.Overhead)
                {
                    chunk.ValidDataSize = _cipher.Decrypt(encrypted.AsSpan(0, bytesRead), chunk.Data, chunkNumber);
                }
                else if (Layout.HasEofBlock)
                {
                    throw new InvalidCiphertextException($"Chunk {chunkNumber} is incomplete.");
                }
                // Cryptomator v8: a torn or empty chunk is treated as empty.
                return chunk;
            }
            catch (AuthenticationTagMismatchException ex)
            {
                chunk.Dispose();
                throw new AuthenticationFailedException($"Chunk {chunkNumber} is not authentic. The file is damaged.", ex);
            }
            catch
            {
                // An error of the storage stays one: only a chunk that fails authentication is damage.
                chunk.Dispose();
                throw;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(encrypted);
            }
        }

        /// <summary>
        /// Whether a chunk that was loaded or written earlier still has the size it has in the file. If not, another
        /// handle has moved the end of the file. In Cryptomator v8 files this is not checked.
        /// </summary>
        public bool HasCurrentSize(ChunkBuffer chunk)
        {
            if (!Layout.HasEofBlock) return true;

            long start = GetChunkStart(chunk.ChunkNumber);
            long end = start + chunk.ValidDataSize + ChunkCipher.Overhead;
            long fileLength = _stream.Length;
            if (chunk.ValidDataSize == Layout.CleartextSize) return fileLength >= end;
            return fileLength == end || (chunk.ValidDataSize == 0 && fileLength <= start);
        }

        /// <summary>
        /// Encrypts the chunks, which are in ascending order, into one buffer, one fixed-size slot per chunk, then
        /// writes each run of consecutive chunks with a single write.
        /// </summary>
        public void Write(ChunkBuffer[] chunks)
        {
            if (chunks.Length == 0) return;

            Changes++;
            byte[] encrypted = ArrayPool<byte>.Shared.Rent(chunks.Length * _encryptedChunkSize + ChunkCipher.Overhead);
            var lengths = new int[chunks.Length];
            try
            {
                EncryptAll(chunks, encrypted, lengths);
                int eofBlockLength = AppendEofBlock(chunks[^1], encrypted.AsSpan(chunks.Length * _encryptedChunkSize));
                WriteRuns(chunks, encrypted, lengths, eofBlockLength);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(encrypted); // ciphertext only: no need to wipe
            }
        }

        /// <summary>Cuts the file after <paramref name="lastChunkNumber"/> of a format without an EOF block.</summary>
        public void CutAfter(long lastChunkNumber, int lastChunkSize)
        {
            Changes++;
            int encryptedSize = lastChunkSize == 0 ? 0 : lastChunkSize + ChunkCipher.Overhead;
            _stream.SetLength(GetChunkStart(lastChunkNumber) + encryptedSize);
        }

        /// <summary>
        /// Ends the file in chunk <paramref name="chunkNumber"/> with the given cleartext, which is empty for the EOF
        /// block. The new last block is written in place before the rest is cut off, and if cutting fails, the bytes it
        /// replaced are put back.
        /// </summary>
        public void EndWith(long chunkNumber, ReadOnlySpan<byte> cleartext)
        {
            Changes++;
            byte[] encrypted = new byte[cleartext.Length + ChunkCipher.Overhead];
            _cipher.Encrypt(cleartext, encrypted, chunkNumber);

            long start = GetChunkStart(chunkNumber);
            long lengthBefore = _stream.Length;
            byte[] replaced = new byte[encrypted.Length];
            int replacedLength = _stream.CanRead ? ReadAt(start, replaced) : 0;
            try
            {
                _stream.Position = start;
                _stream.Write(encrypted, 0, encrypted.Length);
                _stream.SetLength(start + encrypted.Length);
            }
            catch
            {
                TryRepair(() =>
                {
                    _stream.Position = start;
                    _stream.Write(replaced, 0, replacedLength);
                    if (_stream.Length > lengthBefore) _stream.SetLength(lengthBefore);
                });
                throw;
            }
        }

        private void EncryptAll(ChunkBuffer[] chunks, byte[] encrypted, int[] lengths)
        {
            if (chunks.Length < PARALLEL_THRESHOLD)
            {
                for (int i = 0; i < chunks.Length; i++)
                {
                    lengths[i] = EncryptInto(_cipher, chunks[i], encrypted, i);
                }
                return;
            }

            Parallel.For(0, chunks.Length,
                () => _cipherPool.Rent(),
                (i, _, cipher) =>
                {
                    lengths[i] = EncryptInto(cipher, chunks[i], encrypted, i);
                    return cipher;
                },
                cipher => _cipherPool.Return(cipher));
        }

        private int EncryptInto(ChunkCipher cipher, ChunkBuffer chunk, byte[] encrypted, int slot) =>
            cipher.Encrypt(chunk.ValidData, encrypted.AsSpan(slot * _encryptedChunkSize, _encryptedChunkSize), chunk.ChunkNumber);

        /// <summary>
        /// If the file will end in the full chunk <paramref name="last"/>, encrypts the EOF block into
        /// <paramref name="destination"/>, which directly follows that chunk's slot. Returns the bytes added.
        /// </summary>
        private int AppendEofBlock(ChunkBuffer last, Span<byte> destination)
        {
            bool needsEofBlock = Layout.HasEofBlock
                && last.ValidDataSize == Layout.CleartextSize
                && GetChunkStart(last.ChunkNumber + 1) >= _stream.Length;
            return needsEofBlock ? _cipher.Encrypt(ReadOnlySpan<byte>.Empty, destination, last.ChunkNumber + 1) : 0;
        }

        /// <summary>Whether the file ends in an empty block at this position. Saves reading it, which a new file opened only for writing doesn't allow.</summary>
        private bool IsEofBlock(long position) =>
            Layout.HasEofBlock && _stream.Length == position + ChunkCipher.Overhead;

        /// <summary>
        /// Writes the encrypted slots. Chunk n+1 directly follows chunk n on disk when n is full, and its slot
        /// directly follows n's slot in the buffer, so such a run is one contiguous write.
        /// </summary>
        private void WriteRuns(ChunkBuffer[] chunks, byte[] encrypted, int[] lengths, int eofBlockLength)
        {
            int start = 0;
            while (start < chunks.Length)
            {
                int end = start;
                while (end + 1 < chunks.Length
                       && chunks[end + 1].ChunkNumber == chunks[end].ChunkNumber + 1
                       && lengths[end] == _encryptedChunkSize)
                {
                    end++;
                }

                int bytes = (end - start) * _encryptedChunkSize + lengths[end];
                if (end == chunks.Length - 1)
                {
                    bytes += eofBlockLength;
                }

                WriteRun(
                    new ArraySegment<ChunkBuffer>(chunks, start, end - start + 1),
                    new ArraySegment<byte>(encrypted, start * _encryptedChunkSize, bytes));
                start = end + 1;
            }
        }

        private void WriteRun(ArraySegment<ChunkBuffer> chunks, ArraySegment<byte> encrypted)
        {
            long lengthBefore = Layout.HasEofBlock ? _stream.Length : 0;
            try
            {
                _stream.Position = GetChunkStart(chunks[0].ChunkNumber);
                _stream.Write(encrypted.Array!, encrypted.Offset, encrypted.Count);
            }
            catch when (Layout.HasEofBlock)
            {
                TryRepair(() => RestoreLength(chunks, lengthBefore));
                throw;
            }
        }

        /// <summary>
        /// After a failed write (disk full), cuts the file back to its previous length and writes the chunks of the run
        /// up to there again. Without this, one failed append would make the whole file count as truncated. The chunks
        /// stay dirty, so a later flush tries the rest again.
        /// </summary>
        private void RestoreLength(ArraySegment<ChunkBuffer> chunks, long length)
        {
            byte[] encrypted = new byte[_encryptedChunkSize];
            _stream.SetLength(length);
            foreach (ChunkBuffer chunk in chunks)
            {
                long start = GetChunkStart(chunk.ChunkNumber);
                if (start >= length) break;

                int room = (int)Math.Min(_encryptedChunkSize, length - start) - ChunkCipher.Overhead;
                int size = _cipher.Encrypt(chunk.ValidData.Slice(0, Math.Min(room, chunk.ValidDataSize)), encrypted, chunk.ChunkNumber);
                _stream.Position = start;
                _stream.Write(encrypted, 0, size);
            }
        }

        private static void TryRepair(Action repair)
        {
            try
            {
                repair();
            }
            catch (Exception)
            {
                // The caller reports the first error; the storage does not even allow the repair.
            }
        }

        private int ReadAt(long position, Span<byte> buffer)
        {
            _stream.Position = position;
            return _stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }

        private long GetChunkStart(long chunkNumber) => BlockLayout.FileHeaderSize + chunkNumber * _encryptedChunkSize;

        public void Dispose()
        {
            _cipher.Dispose();
            _cipherPool.Dispose();
        }
    }
}
