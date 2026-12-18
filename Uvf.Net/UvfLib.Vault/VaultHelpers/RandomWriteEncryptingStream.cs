using System;
using System.IO;
using System.Runtime.ExceptionServices;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Stream wrapper that encrypts data using chunk-aware random write management.
    /// This stream supports random writes within encrypted files by managing chunks in memory.
    /// A UVF file is valid on disk at any time: a new one is written as a complete empty file at once, an existing one
    /// was checked before, and whatever makes the file longer or shorter also moves its EOF block.
    /// A stream that changed nothing writes nothing.
    /// </summary>
    internal class RandomWriteEncryptingStream : Stream, ISharedFileWriter
    {
        private readonly ChunkManager _chunkManager;
        private readonly Stream _underlyingStream;
        private readonly ICryptor _cryptor;
        private readonly FileHeader _fileHeader;
        private readonly bool _leaveOpen;
        private readonly BlockLayout _layout;
        
        private long _virtualPosition = 0;
        private long _virtualLength = 0;

        // Bytes [0, _writtenLength) hold real content (on disk or in dirty chunks). An extension through
        // SetLength only moves _virtualLength; the zeros between are written when a later write skips over
        // them or when the stream is disposed. Copy tools size the target first and then write it in order,
        // so writing the zeros up front would write every byte twice.
        private long _writtenLength = 0;
        private bool _disposed = false;
        private bool _headerWritten = false;
        private bool _ownsExtension = false; // this stream writes the zeros of an extension when it is disposed
        private bool _isAbandoned = false;

        private long _storedLength;
        private int _storedLengthIsFrom; // the number of file changes at which it was right

        /// <param name="underlyingStream">The encrypted file.</param>
        /// <param name="cryptor">The vault's cryptor.</param>
        /// <param name="fileHeader">The file's header, or the one for a new file. This stream disposes it.</param>
        /// <param name="existingLength">
        /// The cleartext length of an existing UVF file as <see cref="UvfFileOpener"/> proved it; null for a new file.
        /// Not used for Cryptomator v8, where the file size decides.
        /// </param>
        /// <param name="leaveOpen">Whether the underlying stream stays open when this one is disposed.</param>
        public RandomWriteEncryptingStream(Stream underlyingStream, ICryptor cryptor, FileHeader fileHeader, long? existingLength, bool leaveOpen)
        {
            _underlyingStream = underlyingStream ?? throw new ArgumentNullException(nameof(underlyingStream));
            _cryptor = cryptor ?? throw new ArgumentNullException(nameof(cryptor));
            _fileHeader = fileHeader ?? throw new ArgumentNullException(nameof(fileHeader));
            _leaveOpen = leaveOpen;
            
            if (!_underlyingStream.CanWrite)
                throw new ArgumentException("Underlying stream must be writable.", nameof(underlyingStream));
            
            var chunkFile = new ChunkFile(_underlyingStream, fileHeader);
            _layout = chunkFile.Layout;
            _chunkManager = new ChunkManager(chunkFile);

            try
            {
                if (!_layout.HasEofBlock)
                {
                    // Check if header already exists (for existing files)
                    _headerWritten = _underlyingStream.CanSeek && _underlyingStream.Length > 0;
                    _virtualLength = _underlyingStream.CanSeek ? _layout.CleartextLengthForListing(_underlyingStream.Length) : 0;
                }
                else
                {
                    if (!_underlyingStream.CanSeek)
                        throw new ArgumentException("Random writes need a seekable underlying stream.", nameof(underlyingStream));

                    if (existingLength == null)
                    {
                        EmptyUvfFile.Write(_underlyingStream, cryptor.FileHeaderCryptor().EncryptHeader(fileHeader), chunkFile.Cipher);
                    }

                    _headerWritten = true;
                    _virtualLength = existingLength ?? 0;
                }
            }
            catch
            {
                _chunkManager.Dispose(); // holds no changes yet, so this writes nothing
                _fileHeader.Dispose();
                throw;
            }

            _writtenLength = _virtualLength;
            _storedLength = _virtualLength;
        }

        /// <inheritdoc/>
        public BlockRange UnsavedBlocks
        {
            get
            {
                if (!_headerWritten) return BlockRange.All;

                BlockRange unsaved = _chunkManager.UnsavedBlocks;
                return unsaved.IsEmpty || _writtenLength <= StoredLength ? unsaved : BlockRange.From(unsaved.First);
            }
        }

        /// <inheritdoc/>
        public long StoredLength
        {
            get
            {
                if (_storedLengthIsFrom != _chunkManager.FileChanges)
                {
                    _storedLength = _layout.CleartextLengthForListing(_underlyingStream.Length);
                    _storedLengthIsFrom = _chunkManager.FileChanges;
                }

                return _storedLength;
            }
        }

        /// <inheritdoc/>
        public bool IsExtended => _writtenLength < _virtualLength;

        /// <inheritdoc/>
        public bool OwnsExtension => _ownsExtension && IsExtended;

        /// <inheritdoc/>
        public BlockRange BlocksTouchedByWrite(long position, long count)
        {
            long start = Math.Min(position, _writtenLength); // a gap is filled first
            BlockRange written = BlockRange.OfBytes(start, position + count - start, _layout.CleartextSize);
            bool isAppend = position + count > _writtenLength;
            return UnsavedBlocks.Hull(isAppend ? BlockRange.From(written.First) : written);
        }

        /// <summary>The blocks that <see cref="SetLength"/> may change.</summary>
        public BlockRange BlocksTouchedBySetLength(long length) =>
            UnsavedBlocks.Hull(BlockRange.From(Math.Min(length, _writtenLength) / _layout.CleartextSize));

        /// <inheritdoc/>
        public BlockRange BlocksTouchedByClosing => OwnsExtension ? BlocksTouchedBySetLength(_writtenLength) : UnsavedBlocks;

        /// <summary>
        /// Takes over what other handles did. Only for a stream without unsaved blocks: they are saved before another
        /// handle changes the file.
        /// </summary>
        /// <param name="length">The length now.</param>
        /// <param name="changed">Where they may have written.</param>
        /// <param name="ownsExtension">Whether it is still this stream that extended the file.</param>
        public void Refresh(ContentLength length, BlockRange changed, bool ownsExtension)
        {
            CheckDisposed();
            _chunkManager.DropUnchanged(changed);
            _writtenLength = length.Stored;
            _storedLength = length.Stored;
            _storedLengthIsFrom = _chunkManager.FileChanges;
            _virtualLength = length.Visible;
            _ownsExtension = ownsExtension;
        }

        /// <inheritdoc/>
        public void Abandon()
        {
            _isAbandoned = true;
            Dispose();
        }

        private void EnsureHeaderWritten()
        {
            if (!_headerWritten)
            {
                Memory<byte> encryptedHeaderMemory = _cryptor.FileHeaderCryptor().EncryptHeader(_fileHeader);
                byte[] encryptedHeaderBytes = encryptedHeaderMemory.ToArray();
                if (_underlyingStream.CanSeek)
                {
                    _underlyingStream.Position = 0;
                }
                _underlyingStream.Write(encryptedHeaderBytes, 0, encryptedHeaderBytes.Length);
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

            Write(new ReadOnlySpan<byte>(buffer, offset, count));
        }

        /// <summary>Writes straight from the caller's memory (no intermediate array), e.g. a native buffer.</summary>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            CheckDisposed();
            int count = buffer.Length;
            if (count > _layout.MaxCleartextLength - _virtualPosition)
                throw new IOException("The file would become larger than the format allows.");

            // Ensure header is written before any data
            EnsureHeaderWritten();

            // Chunks must stay contiguous: every chunk before the last one is full, so a write past the end
            // first fills the gap with zeros, as a sparse write on a plain file reads back.
            FillGapWithZeros();

            WriteChunks(_virtualPosition, buffer);
            _virtualPosition += count;
        }

        /// <summary>Hands the data to the chunk cache, chunk by chunk, and updates the length.</summary>
        private void WriteChunks(long position, ReadOnlySpan<byte> data)
        {
            long end = position;
            try
            {
                while (!data.IsEmpty)
                {
                    int count = _chunkManager.WriteAt(end, data);
                    data = data.Slice(count);
                    end += count;
                }
            }
            catch when (_layout.HasEofBlock)
            {
                // The chunks accepted before the error are part of the file, on disk or with the next flush.
                // A length that ignored them would let a later write fill them with zeros.
                ExtendTo(end);
                throw;
            }

            ExtendTo(end);
        }

        private void ExtendTo(long end)
        {
            _writtenLength = Math.Max(_writtenLength, end);
            _virtualLength = Math.Max(_virtualLength, end);
        }

        private void FillGapWithZeros()
        {
            WriteZerosUpTo(_virtualPosition);
        }

        /// <summary>
        /// Writes zeros from the end of the real content up to <paramref name="newLength"/>, so that every chunk
        /// before the last stays full.
        /// </summary>
        private void WriteZerosUpTo(long newLength)
        {
            if (newLength <= _writtenLength)
                return;

            byte[] zeros = new byte[_layout.CleartextSize];
            long gapPosition = _writtenLength;
            while (gapPosition < newLength)
            {
                int count = (int)Math.Min(zeros.Length - (gapPosition % _layout.CleartextSize), newLength - gapPosition);
                WriteChunks(gapPosition, zeros.AsSpan(0, count));
                gapPosition += count;
            }
        }

        public override void Flush()
        {
            CheckDisposed();
            
            // Ensure header is written before flushing
            EnsureHeaderWritten();
            
            // Flush all dirty chunks to disk
            _chunkManager.FlushAll();
            
            // Flush the underlying stream
            _underlyingStream.Flush();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            CheckDisposed();
            
            if (!CanSeek)
                throw new NotSupportedException("Stream does not support seeking.");

            long targetPosition;
            switch (origin)
            {
                case SeekOrigin.Begin:
                    targetPosition = offset;
                    break;
                case SeekOrigin.Current:
                    targetPosition = _virtualPosition + offset;
                    break;
                case SeekOrigin.End:
                    targetPosition = _virtualLength + offset;
                    break;
                default:
                    throw new ArgumentException("Invalid seek origin.", nameof(origin));
            }

            if (targetPosition < 0)
                throw new IOException("Cannot seek before the beginning of the stream.");

            _virtualPosition = targetPosition;
            return _virtualPosition;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            // Phase 2: Add read support using ChunkManager
            CheckDisposed();
            
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (buffer.Length - offset < count) throw new ArgumentException("Invalid offset/count combination.");

            // Check if we've reached the end of the stream
            if (_virtualPosition >= _virtualLength)
                return 0;

            // Adjust count if it would read beyond the end of the stream
            count = (int)Math.Min(count, _virtualLength - _virtualPosition);

            // Past the real content, up to the length set by SetLength, the file reads as zeros.
            int zeroTail = (int)Math.Max(0, Math.Min(count, _virtualPosition + count - Math.Max(_writtenLength, _virtualPosition)));
            int zeroStart = offset + count - zeroTail;
            count -= zeroTail;

            int totalBytesRead = 0;
            int remainingBytes = count;
            int currentOffset = offset;
            long currentPosition = _virtualPosition;

            while (remainingBytes > 0)
            {
                long chunkNumber = currentPosition / _layout.CleartextSize;
                int offsetInChunk = (int)(currentPosition % _layout.CleartextSize);
                
                // Get the chunk (will load from disk if needed)
                var chunk = _chunkManager.GetChunk(chunkNumber);
                
                // Calculate how much we can read from this chunk
                int availableInChunk = Math.Max(0, chunk.ValidDataSize - offsetInChunk);
                if (availableInChunk == 0)
                    break; // No more data available
                
                int bytesToRead = Math.Min(remainingBytes, availableInChunk);
                
                // Read from the chunk
                int bytesRead = chunk.ReadAt(offsetInChunk, buffer, currentOffset, bytesToRead);
                if (bytesRead == 0)
                    break; // No more data available
                
                // Update positions
                totalBytesRead += bytesRead;
                remainingBytes -= bytesRead;
                currentOffset += bytesRead;
                currentPosition += bytesRead;
            }

            if (totalBytesRead == count && zeroTail > 0)
            {
                Array.Clear(buffer, zeroStart, zeroTail);
                totalBytesRead += zeroTail;
                currentPosition += zeroTail;
            }

            _virtualPosition = currentPosition;
            return totalBytesRead;
        }

        /// <summary>
        /// Writes what is still in memory and closes the file. If that fails, the exception is thrown for a UVF file
        /// after everything is closed, and an error of closing the file is then not reported, as only the first one
        /// means lost data. For Cryptomator v8 it is ignored, as it has always been.
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            ExceptionDispatchInfo? error = null;
            if (!_disposed)
            {
                if (disposing)
                {
                    try
                    {
                        // An extension nothing was written into still has to exist on disk.
                        if (OwnsExtension && !_isAbandoned)
                        {
                            EnsureHeaderWritten();
                            WriteZerosUpTo(_virtualLength);
                        }

                        if (_isAbandoned)
                        {
                            _chunkManager.DropAll();
                        }
                        else
                        {
                            Flush(); // any remaining data
                        }
                    }
                    catch (Exception ex)
                    {
                        error = _layout.HasEofBlock ? ExceptionDispatchInfo.Capture(ex) : null;
                    }

                    _disposed = true;
                    _chunkManager.Dispose();
                    _fileHeader.Dispose(); // the content key

                    // Dispose underlying stream if we own it
                    if (!_leaveOpen)
                    {
                        try
                        {
                            _underlyingStream.Dispose();
                        }
                        catch when (error != null)
                        {
                            // The first error is thrown below.
                        }
                    }
                }
                _disposed = true;
            }
            base.Dispose(disposing);
            error?.Throw();
        }

        private void CheckDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(RandomWriteEncryptingStream));
        }

        // Stream properties
        public override bool CanRead => true; // Phase 2: Read-write support
        public override bool CanSeek => _underlyingStream.CanSeek;
        public override bool CanWrite => true;

        public override long Length => _virtualLength;
        
        public override long Position
        {
            get => _virtualPosition;
            set => Seek(value, SeekOrigin.Begin);
        }

        /// <summary>
        /// Truncates or extends the cleartext. Extending reads as zeros, as on a plain file; they are written only
        /// where a later write skips over them, or on dispose. Truncating re-encrypts the new last chunk. The
        /// position is left where it is.
        /// </summary>
        public override void SetLength(long value)
        {
            CheckDisposed();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (!_underlyingStream.CanSeek)
                throw new NotSupportedException("Setting the length needs a seekable underlying stream.");
            if (value > _layout.MaxCleartextLength)
                throw new IOException("The file would become larger than the format allows.");

            EnsureHeaderWritten();
            bool isCut = value < _writtenLength;
            if (isCut)
            {
                _chunkManager.Truncate(value);
                _writtenLength = value;
            }

            _virtualLength = value;
            _ownsExtension = value > _writtenLength;
            if (isCut && _layout.HasEofBlock)
            {
                _underlyingStream.Flush(); // a small EOF block must not wait in the stream's own buffer
            }
        }
    }
} 