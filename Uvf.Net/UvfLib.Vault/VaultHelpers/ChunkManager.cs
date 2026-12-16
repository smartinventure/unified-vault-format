using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Manages in-memory chunks for random write operations in encrypted files.
    /// Chunks are cached (LRU); when the cache fills, every dirty chunk is encrypted at once, in parallel
    /// across cores, and runs of adjacent chunks go to the underlying stream as one write. In a format with an EOF
    /// block, the write that makes the file end in a full chunk carries the EOF block along, so a reader that opens
    /// the file between two writes finds a complete one.
    /// </summary>
    internal class ChunkManager : IDisposable
    {
        /// <summary>Chunks kept in memory (2 MiB): a 1 MiB write fits twice, so a batch is worth parallelising.</summary>
        private const int MAX_CACHED_CHUNKS = 64;
        /// <summary>Below this many dirty chunks a flush stays on the calling thread.</summary>
        private const int PARALLEL_THRESHOLD = 4;

        private readonly Dictionary<long, ChunkBuffer> _activeChunks;
        private readonly LinkedList<long> _lruOrder; // For LRU eviction
        private readonly Dictionary<long, LinkedListNode<long>> _lruNodes; // Fast LRU node lookup

        private readonly Stream _underlyingStream;
        private readonly ChunkCipher _cipher;
        private readonly ChunkCipherPool _cipherPool;
        private readonly bool _leaveOpen;
        private readonly int _cleartextChunkSize;
        private readonly int _encryptedChunkSize;

        private bool _disposed;

        public ChunkManager(Stream underlyingStream, ICryptor cryptor, FileHeader fileHeader, bool leaveOpen = false)
        {
            _underlyingStream = underlyingStream ?? throw new ArgumentNullException(nameof(underlyingStream));
            ArgumentNullException.ThrowIfNull(cryptor);
            ArgumentNullException.ThrowIfNull(fileHeader);
            _leaveOpen = leaveOpen;

            _cipher = ChunkCipher.For(fileHeader);
            _cipherPool = new ChunkCipherPool(fileHeader);
            _cleartextChunkSize = Layout.CleartextSize;
            _encryptedChunkSize = Layout.CiphertextSize;

            _activeChunks = new Dictionary<long, ChunkBuffer>();
            _lruOrder = new LinkedList<long>();
            _lruNodes = new Dictionary<long, LinkedListNode<long>>();
        }

        /// <summary>The block layout of the file's format.</summary>
        public BlockLayout Layout => _cipher.Layout;

        /// <summary>
        /// Checks that the existing file is complete: its size is possible and its last chunk is authentic at that
        /// position, so no chunk was cut off. Returns the cleartext length. Must run before the first write.
        /// </summary>
        /// <exception cref="CryptoException">The file is truncated or damaged.</exception>
        public long AuthenticateLastChunk()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkManager));

            long length = Layout.CleartextLength(_underlyingStream.Length);
            long lastChunk = length / _cleartextChunkSize;
            var chunk = ReadChunkFromDisk(lastChunk);
            if (chunk.ValidDataSize != length % _cleartextChunkSize)
            {
                chunk.Dispose();
                throw new InvalidCiphertextException("The file changed while it was opened.");
            }

            AddChunkToCache(lastChunk, chunk);
            return length;
        }

        /// <summary>
        /// Writes the EOF block if the format has one, a file of <paramref name="cleartextLength"/> bytes needs it, and
        /// it isn't there yet. All chunks before it must be on disk.
        /// </summary>
        public void CompleteTail(long cleartextLength)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkManager));
            if (!Layout.HasEofBlock || cleartextLength % _cleartextChunkSize != 0) return;

            long chunkNumber = cleartextLength / _cleartextChunkSize;
            if (IsEofBlockOnDisk(chunkNumber)) return;

            Span<byte> eofBlock = stackalloc byte[ChunkCipher.Overhead];
            _cipher.Encrypt(ReadOnlySpan<byte>.Empty, eofBlock, chunkNumber);
            _underlyingStream.Position = GetEncryptedChunkStartPosition(chunkNumber);
            _underlyingStream.Write(eofBlock);
        }

        /// <summary>
        /// Whether the file ends in an empty block at this position. The length is enough to tell: the last block was
        /// authenticated on opening or written by this instance.
        /// </summary>
        private bool IsEofBlockOnDisk(long chunkNumber) =>
            Layout.HasEofBlock && _underlyingStream.Length == GetEncryptedChunkStartPosition(chunkNumber) + ChunkCipher.Overhead;

        /// <summary>
        /// Gets or loads a chunk for the specified chunk number
        /// </summary>
        public ChunkBuffer GetChunk(long chunkNumber)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkManager));

            if (_activeChunks.TryGetValue(chunkNumber, out var existingChunk))
            {
                UpdateLRU(chunkNumber);
                return existingChunk;
            }

            if (_activeChunks.Count >= MAX_CACHED_CHUNKS)
            {
                MakeRoom();
            }

            var chunk = LoadChunkFromDisk(chunkNumber);
            AddChunkToCache(chunkNumber, chunk);
            return chunk;
        }

        /// <summary>
        /// Writes data to the specified position across potentially multiple chunks
        /// </summary>
        public void WriteAt(long virtualPosition, byte[] data, int offset, int count) =>
            WriteAt(virtualPosition, new ReadOnlySpan<byte>(data, offset, count));

        /// <summary>
        /// Writes data to the specified position across potentially multiple chunks
        /// </summary>
        public void WriteAt(long virtualPosition, ReadOnlySpan<byte> data)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkManager));

            long currentPosition = virtualPosition;
            while (!data.IsEmpty)
            {
                long chunkNumber = currentPosition / _cleartextChunkSize;
                int offsetInChunk = (int)(currentPosition % _cleartextChunkSize);
                int bytesToWrite = Math.Min(data.Length, _cleartextChunkSize - offsetInChunk);

                GetChunk(chunkNumber).WriteAt(offsetInChunk, data.Slice(0, bytesToWrite));

                data = data.Slice(bytesToWrite);
                currentPosition += bytesToWrite;
            }
        }

        /// <summary>
        /// Flushes all dirty chunks to disk
        /// </summary>
        public void FlushAll()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkManager));
            FlushDirtyChunks();
        }

        /// <summary>
        /// Flushes a specific chunk to disk if it's dirty
        /// </summary>
        public void FlushChunk(long chunkNumber)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkManager));

            if (_activeChunks.TryGetValue(chunkNumber, out var chunk) && chunk.IsDirty)
            {
                FlushChunkToDisk(chunk);
            }
        }

        /// <summary>
        /// Cuts the file to <paramref name="newLength"/> cleartext bytes. Cached chunks past the new end are dropped
        /// unwritten, the chunk the new end falls in is re-encrypted with its kept bytes, and the underlying stream
        /// is cut right after it. Chunks before that stay as they are.
        /// </summary>
        public void Truncate(long newLength)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkManager));
            ArgumentOutOfRangeException.ThrowIfNegative(newLength);

            long keptChunks = newLength / _cleartextChunkSize;
            int tailBytes = (int)(newLength % _cleartextChunkSize);
            long firstDroppedChunk = tailBytes == 0 ? keptChunks : keptChunks + 1;
            DropCachedChunksFrom(firstDroppedChunk);

            long encryptedLength = GetEncryptedChunkStartPosition(keptChunks);
            if (tailBytes > 0)
            {
                var lastChunk = GetChunk(keptChunks);
                if (lastChunk.ValidDataSize > tailBytes)
                {
                    lastChunk.ValidDataSize = tailBytes;
                    lastChunk.IsDirty = true;
                }
                if (!Layout.HasEofBlock)
                {
                    FlushChunkToDisk(lastChunk);
                }
                encryptedLength += tailBytes + ChunkCipher.Overhead;
            }

            if (Layout.HasEofBlock)
            {
                // Besides the new last chunk, writes every kept chunk that is only in memory so far: it would be a
                // hole in the cut file.
                FlushDirtyChunks();
            }

            _underlyingStream.SetLength(encryptedLength);
            CompleteTail(newLength);
        }

        private void DropCachedChunksFrom(long firstDroppedChunk)
        {
            foreach (long chunkNumber in _activeChunks.Keys.Where(n => n >= firstDroppedChunk).ToList())
            {
                RemoveFromCache(chunkNumber);
            }
        }

        private ChunkBuffer LoadChunkFromDisk(long chunkNumber)
        {
            if (!_underlyingStream.CanSeek
                || _underlyingStream.Length <= GetEncryptedChunkStartPosition(chunkNumber)
                || IsEofBlockOnDisk(chunkNumber))
            {
                return new ChunkBuffer(chunkNumber, _cleartextChunkSize); // past the end: a new, empty chunk
            }

            return ReadChunkFromDisk(chunkNumber);
        }

        private ChunkBuffer ReadChunkFromDisk(long chunkNumber)
        {
            var chunk = new ChunkBuffer(chunkNumber, _cleartextChunkSize);
            byte[] encrypted = ArrayPool<byte>.Shared.Rent(_encryptedChunkSize);
            try
            {
                _underlyingStream.Position = GetEncryptedChunkStartPosition(chunkNumber);
                int bytesRead = ReadUpTo(_underlyingStream, encrypted.AsSpan(0, _encryptedChunkSize));
                if (bytesRead >= ChunkCipher.Overhead) // shorter: a torn or empty chunk, treated as empty as before
                {
                    chunk.ValidDataSize = _cipher.Decrypt(encrypted.AsSpan(0, bytesRead), chunk.Data, chunkNumber);
                }
                return chunk;
            }
            catch (Exception ex) when (ex is not CryptoException)
            {
                chunk.Dispose();
                throw new CryptoException($"Failed to decrypt chunk {chunkNumber}: {ex.Message}", ex);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(encrypted);
            }
        }

        /// <summary>Encrypts and writes one chunk (truncate's re-encrypted tail).</summary>
        private void FlushChunkToDisk(ChunkBuffer chunk)
        {
            if (!chunk.IsDirty || chunk.ValidDataSize == 0)
                return;

            byte[] encrypted = ArrayPool<byte>.Shared.Rent(_encryptedChunkSize);
            try
            {
                int length = _cipher.Encrypt(chunk.ValidData, encrypted, chunk.ChunkNumber);
                _underlyingStream.Position = GetEncryptedChunkStartPosition(chunk.ChunkNumber);
                _underlyingStream.Write(encrypted, 0, length);
                chunk.IsDirty = false;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(encrypted);
            }
        }

        /// <summary>
        /// Encrypts every dirty chunk (in parallel when there are several) into one buffer, one fixed-size slot
        /// per chunk, then writes each run of consecutive chunks with a single write.
        /// </summary>
        private void FlushDirtyChunks()
        {
            var dirty = _activeChunks.Values
                .Where(c => c.IsDirty && c.ValidDataSize > 0)
                .OrderBy(c => c.ChunkNumber)
                .ToArray();
            if (dirty.Length == 0) return;

            byte[] encrypted = ArrayPool<byte>.Shared.Rent(dirty.Length * _encryptedChunkSize + ChunkCipher.Overhead);
            var lengths = new int[dirty.Length];
            try
            {
                EncryptAll(dirty, encrypted, lengths);
                int eofBlockLength = AppendEofBlock(dirty[^1], encrypted.AsSpan(dirty.Length * _encryptedChunkSize));
                WriteRuns(dirty, encrypted, lengths, eofBlockLength);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(encrypted); // ciphertext only: no need to wipe
            }

            foreach (var chunk in dirty)
            {
                chunk.IsDirty = false;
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

        /// <summary>
        /// If the file will end in the full chunk <paramref name="last"/>, encrypts the EOF block into
        /// <paramref name="destination"/>, which directly follows that chunk's slot. Returns the bytes added.
        /// </summary>
        private int AppendEofBlock(ChunkBuffer last, Span<byte> destination)
        {
            bool endsFile = last.ValidDataSize == _cleartextChunkSize
                && GetEncryptedChunkStartPosition(last.ChunkNumber + 1) >= _underlyingStream.Length;
            return Layout.HasEofBlock && endsFile
                ? _cipher.Encrypt(ReadOnlySpan<byte>.Empty, destination, last.ChunkNumber + 1)
                : 0;
        }

        private int EncryptInto(ChunkCipher cipher, ChunkBuffer chunk, byte[] encrypted, int slot) =>
            cipher.Encrypt(chunk.ValidData, encrypted.AsSpan(slot * _encryptedChunkSize, _encryptedChunkSize), chunk.ChunkNumber);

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
            long lengthBefore = Layout.HasEofBlock ? _underlyingStream.Length : 0;
            try
            {
                _underlyingStream.Position = GetEncryptedChunkStartPosition(chunks[0].ChunkNumber);
                _underlyingStream.Write(encrypted.Array!, encrypted.Offset, encrypted.Count);
            }
            catch (IOException) when (Layout.HasEofBlock)
            {
                TryRestoreLength(chunks, lengthBefore);
                throw;
            }
        }

        /// <summary>
        /// After a failed write (disk full), cuts the file back to its previous length and writes the chunks of the run
        /// up to there again. Without this, one failed append would make the whole file count as truncated. The chunks
        /// stay dirty, so a later flush tries the rest again.
        /// </summary>
        private void TryRestoreLength(ArraySegment<ChunkBuffer> chunks, long length)
        {
            ChunkBuffer last = chunks[^1];
            if (last.ValidDataSize < _cleartextChunkSize)
            {
                // The file's last chunk. It is shorter than before when the write was part of a truncation.
                length = Math.Min(length,
                    GetEncryptedChunkStartPosition(last.ChunkNumber) + last.ValidDataSize + ChunkCipher.Overhead);
            }

            byte[] encrypted = ArrayPool<byte>.Shared.Rent(_encryptedChunkSize);
            try
            {
                _underlyingStream.SetLength(length);
                foreach (ChunkBuffer chunk in chunks)
                {
                    long start = GetEncryptedChunkStartPosition(chunk.ChunkNumber);
                    if (start >= length) break;

                    int size = (int)Math.Min(_encryptedChunkSize, length - start);
                    _cipher.Encrypt(chunk.ValidData.Slice(0, size - ChunkCipher.Overhead), encrypted, chunk.ChunkNumber);
                    _underlyingStream.Position = start;
                    _underlyingStream.Write(encrypted, 0, size);
                }
            }
            catch (IOException)
            {
                // The caller reports the first error; the storage does not even allow the repair.
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(encrypted);
            }
        }

        /// <summary>
        /// Frees the cache: flushes all dirty chunks as one batch, then drops every chunk except the most recently
        /// used one (a partly written tail chunk that the next write likely continues).
        /// </summary>
        private void MakeRoom()
        {
            FlushDirtyChunks();
            var keep = _lruOrder.First?.Value;
            foreach (long chunkNumber in _activeChunks.Keys.Where(n => n != keep).ToList())
            {
                RemoveFromCache(chunkNumber);
            }
        }

        private void AddChunkToCache(long chunkNumber, ChunkBuffer chunk)
        {
            _activeChunks[chunkNumber] = chunk;
            _lruNodes[chunkNumber] = _lruOrder.AddFirst(chunkNumber);
        }

        private void RemoveFromCache(long chunkNumber)
        {
            if (_activeChunks.Remove(chunkNumber, out var chunk))
            {
                chunk.Dispose();
            }
            if (_lruNodes.Remove(chunkNumber, out var node))
            {
                _lruOrder.Remove(node);
            }
        }

        private void UpdateLRU(long chunkNumber)
        {
            if (_lruNodes.TryGetValue(chunkNumber, out var node))
            {
                _lruOrder.Remove(node);
                _lruOrder.AddFirst(node);
            }
        }

        private long GetEncryptedChunkStartPosition(long chunkNumber) =>
            BlockLayout.FileHeaderSize + chunkNumber * _encryptedChunkSize;

        private static int ReadUpTo(Stream stream, Span<byte> buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int read = stream.Read(buffer.Slice(total));
                if (read == 0) break;
                total += read;
            }
            return total;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                try
                {
                    FlushDirtyChunks();
                }
                catch
                {
                    // Ignore flush errors during disposal
                }

                foreach (var chunk in _activeChunks.Values)
                {
                    chunk.Dispose();
                }

                _activeChunks.Clear();
                _lruOrder.Clear();
                _lruNodes.Clear();
                _cipher.Dispose();
                _cipherPool.Dispose();

                if (!_leaveOpen)
                {
                    _underlyingStream?.Dispose();
                }

                _disposed = true;
            }
        }
    }
}
