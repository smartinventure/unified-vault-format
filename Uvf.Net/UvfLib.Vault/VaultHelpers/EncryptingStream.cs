// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.



using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using System;
using System.IO;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Stream that encrypts a new UVF v3 or Cryptomator v8 file from start to end as it is written.
    /// On a seekable output a UVF file is valid at any time: it starts as a complete empty file, and a full chunk is
    /// written together with the EOF block, which the next chunk replaces.
    /// </summary>
    internal class EncryptingStream : Stream
    {
        private readonly Cryptor _cryptor;
        private readonly Stream _outputStream;
        private readonly bool _leaveOpen;
        private readonly FileHeader _fileHeader;
        private readonly ChunkCipher _cipher;
        private readonly BlockLayout _layout;
        private readonly byte[] _cleartextChunkBuffer;
        private readonly byte[] _ciphertextBuffer; // a full chunk and the EOF block
        private int _bufferPosition = 0;
        private int _bufferedBytesOnDisk = 0; // what the last flush wrote of the buffered chunk
        private long _currentChunkNumber = 0;
        private bool _isPendingChunkWritten = false;
        private bool _headerWritten = false;
        private bool _hasOldBody = false; // existing header: the old chunks are still behind it
        private bool _isDisposed = false;

#if DEBUG
        private readonly PerformanceMetrics _metrics;
#endif

        private long _virtualLength = 0; // Cleartext bytes written so far

        public EncryptingStream(Cryptor cryptor, Stream outputStream, bool leaveOpen)
            : this(cryptor, outputStream, leaveOpen, null)
        {
        }

        /// <summary>
        /// With an existing header, the file stays as it is until the first write replaces its body, unless
        /// <paramref name="isBodyEmpty"/> says that there is nothing to replace.
        /// </summary>
        public EncryptingStream(Cryptor cryptor, Stream outputStream, bool leaveOpen, FileHeader? existingHeader, bool isBodyEmpty = false)
        {
            _cryptor = cryptor ?? throw new ArgumentNullException(nameof(cryptor));
            _outputStream = outputStream ?? throw new ArgumentNullException(nameof(outputStream));
            _leaveOpen = leaveOpen;
#if DEBUG
            _metrics = new PerformanceMetrics("EncryptingStream")
            {
                Operation1Name = "NonceGen",
                Operation2Name = "AADPrep",
                Operation3Name = "EncryptOp",
                Operation4Name = "StreamWrite"
            };
#endif

            if (!_outputStream.CanWrite) throw new ArgumentException("Output stream must be writable.", nameof(outputStream));
            if (_cryptor.FileHeaderCryptor() == null || _cryptor.FileContentCryptor() == null)
                throw new InvalidOperationException("Cryptor not fully initialized for file operations.");

            // Use existing header if provided, otherwise create new one
            _fileHeader = existingHeader ?? _cryptor.FileHeaderCryptor().Create();
            _cipher = ChunkCipher.For(_fileHeader);
            _layout = _cipher.Layout;
            _cleartextChunkBuffer = new byte[_layout.CleartextSize];
            _ciphertextBuffer = new byte[_layout.CiphertextSize + ChunkCipher.Overhead];

            if (existingHeader != null)
            {
                _headerWritten = true;
                _isPendingChunkWritten = true;
                _hasOldBody = !isBodyEmpty;
                return;
            }

            if (_layout.HasEofBlock && _outputStream.CanSeek)
            {
                try
                {
                    EmptyUvfFile.Write(_outputStream, _cryptor.FileHeaderCryptor().EncryptHeader(_fileHeader), _cipher);
                    _headerWritten = true;
                    _isPendingChunkWritten = true;
                }
                catch
                {
                    _cipher.Dispose();
                    _fileHeader.Dispose();
                    throw;
                }
            }
        }

        private void EnsureHeaderWritten()
        {
            if (!_headerWritten)
            {
                Memory<byte> encryptedHeaderMemory = _cryptor.FileHeaderCryptor().EncryptHeader(_fileHeader);
                byte[] encryptedHeaderBytes = encryptedHeaderMemory.ToArray();
                _outputStream.Write(encryptedHeaderBytes, 0, encryptedHeaderBytes.Length);
                _headerWritten = true;
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            CheckDisposed();
            
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (buffer.Length - offset < count) throw new ArgumentException("Invalid offset/count combination.");

            if (count > _layout.MaxCleartextLength - _virtualLength)
                throw new IOException("The file would become larger than the format allows.");

            EnsureHeaderWritten();
            if (count > 0) RemoveOldBody();

            int bytesToProcess = count;
            int currentOffset = offset;

            while (bytesToProcess > 0)
            {
                // Calculate how much we can write to current chunk
                int spaceInCurrentChunk = _layout.CleartextSize - _bufferPosition;
                int bytesToCopy = Math.Min(bytesToProcess, spaceInCurrentChunk);
                
                Buffer.BlockCopy(buffer, currentOffset, _cleartextChunkBuffer, _bufferPosition, bytesToCopy);
                _bufferPosition += bytesToCopy;
                _isPendingChunkWritten = false;
                currentOffset += bytesToCopy;
                bytesToProcess -= bytesToCopy;
                _virtualLength += bytesToCopy;

                // If buffer is full, encrypt and write chunk
                if (_bufferPosition == _layout.CleartextSize)
                {
                    EncryptAndWriteChunk(_bufferPosition);
                    _bufferPosition = 0;
                    _bufferedBytesOnDisk = 0;
                    _currentChunkNumber++; // Move to next chunk
                    _isPendingChunkWritten = _outputStream.CanSeek; // the EOF block went along
                }
            }
        }

        /// <summary>
        /// The chunks behind an existing header are replaced as a whole. What the new content doesn't cover would
        /// follow its last chunk and make a UVF file invalid.
        /// </summary>
        private void RemoveOldBody()
        {
            if (_hasOldBody && _layout.HasEofBlock && _outputStream.CanSeek)
            {
                EncryptAndWriteChunk(0); // over the start of the old body, so that the file stays complete
                _outputStream.SetLength(EmptyUvfFile.Size);
            }

            _hasOldBody = false;
        }

        private long GetEncryptedChunkStartPosition(long chunkNumber)
        {
            return BlockLayout.FileHeaderSize + (chunkNumber * _layout.CiphertextSize);
        }

        /// <summary>
        /// Encrypts the first <paramref name="length"/> buffered bytes and writes them as the current chunk.
        /// </summary>
        private void EncryptAndWriteChunk(int length)
        {
            if (!_outputStream.CanSeek)
            {
                _outputStream.Write(_ciphertextBuffer, 0, EncryptChunk(length));
                return;
            }

            // A flushed partial chunk is rewritten in place once later writes extend it, so every chunk is
            // written at its own slot rather than wherever the previous write left the stream.
            int size = EncryptChunk(length);
            if (_layout.HasEofBlock && length == _layout.CleartextSize)
            {
                size += _cipher.Encrypt(ReadOnlySpan<byte>.Empty, _ciphertextBuffer.AsSpan(size), _currentChunkNumber + 1);
            }

            try
            {
                _outputStream.Position = GetEncryptedChunkStartPosition(_currentChunkNumber);
                _outputStream.Write(_ciphertextBuffer, 0, size);
            }
            catch when (_layout.HasEofBlock)
            {
                TryRestoreLastFlush();
                throw;
            }
        }

        private int EncryptChunk(int length) =>
            _cipher.Encrypt(_cleartextChunkBuffer.AsSpan(0, length), _ciphertextBuffer, _currentChunkNumber);

        /// <summary>
        /// After a failed write (disk full), cuts the file back to what was there before, so that it stays readable.
        /// </summary>
        private void TryRestoreLastFlush()
        {
            try
            {
                long start = GetEncryptedChunkStartPosition(_currentChunkNumber);
                _outputStream.SetLength(start);
                _outputStream.Position = start;
                _outputStream.Write(_ciphertextBuffer, 0, EncryptChunk(_bufferedBytesOnDisk));
            }
            catch (Exception)
            {
                // The caller reports the first error; the storage does not even allow the repair.
            }
        }

        public override void Flush()
        {
            CheckDisposed();

            EnsureHeaderWritten(); // Ensure header is written even if no data follows

            // The partly filled chunk stays buffered so later writes complete it. Writing it now is only
            // possible where its slot can be rewritten then; a non-seekable output gets it on Dispose.
            if (_outputStream.CanSeek)
            {
                WritePendingChunk();
            }

            _outputStream.Flush();
        }

        private void WritePendingChunk()
        {
            // An empty chunk is written only as the EOF block.
            if (_isPendingChunkWritten || (_bufferPosition == 0 && !_layout.HasEofBlock))
            {
                return;
            }

            EncryptAndWriteChunk(_bufferPosition);
            _bufferedBytesOnDisk = _bufferPosition;
            _isPendingChunkWritten = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (!_isDisposed)
            {
                if (disposing)
                {
                    try
                    {
                        EnsureHeaderWritten();
                        WritePendingChunk();
                        _outputStream.Flush();
                        
                        // Force OS to sync to disk if it's a FileStream
                        if (_outputStream is FileStream fileStream)
                        {
                            fileStream.Flush(true); // Force OS flush
                        }
                    }
                    finally
                    {
                        _cipher.Dispose();
                        _fileHeader.Dispose();
                        CryptographicOperations.ZeroMemory(_cleartextChunkBuffer);

                        if (!_leaveOpen)
                        {
                            _outputStream?.Dispose();
                        }
#if DEBUG
                        _metrics?.Report();
#endif
                    }
                }
                _isDisposed = true;
            }
            base.Dispose(disposing);
        }

        private void CheckDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(GetType().FullName);
            }
        }

        // --- Stream abstract members implementation ---

        public override bool CanRead => false;
        public override bool CanSeek => false;  // Sequential encryption stream does not support seeking - use chunk-aware stream instead
        public override bool CanWrite => true;

        public override long Length => _virtualLength;
        public override long Position
        {
            get => _virtualLength;
            set => throw new NotSupportedException("Sequential EncryptingStream does not support seeking. Use OpenWriteAsync with requestRandomWrite=true for random write support.");
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("EncryptingStream does not support reading.");
        
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException("Sequential EncryptingStream does not support seeking. Use OpenWriteAsync with requestRandomWrite=true for random write support.");
        }
        
        public override void SetLength(long value)
        {
            throw new NotSupportedException("Sequential EncryptingStream does not support SetLength. Use OpenWriteAsync with requestRandomWrite=true for random write support.");
        }
    }
}