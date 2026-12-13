using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UvfLib.Core.Api;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Manages in-memory chunks for random write operations in encrypted files.
    /// Chunks are cached (LRU); when the cache fills, every dirty chunk is encrypted at once, in parallel
    /// across cores, and runs of adjacent chunks go to the underlying stream as one write.
    /// </summary>
    internal class ChunkManager : IDisposable
    {
        private const int CLEARTEXT_CHUNK_SIZE = ChunkBuffer.CLEARTEXT_CHUNK_SIZE;
        private const int ENCRYPTED_CHUNK_SIZE = CLEARTEXT_CHUNK_SIZE + ChunkCipher.Overhead;
        private const long HEADER_SIZE = 68; // UVF v3 and Cryptomator v8 file headers are both 68 bytes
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

        private bool _disposed;

        public ChunkManager(Stream underlyingStream, ICryptor cryptor, FileHeader fileHeader, bool leaveOpen = false)
        {
            _underlyingStream = underlyingStream ?? throw new ArgumentNullException(nameof(underlyingStream));
            ArgumentNullException.ThrowIfNull(cryptor);
            ArgumentNullException.ThrowIfNull(fileHeader);
            _leaveOpen = leaveOpen;

            _cipher = ChunkCipher.For(fileHeader);
            _cipherPool = new ChunkCipherPool(fileHeader);

            _activeChunks = new Dictionary<long, ChunkBuffer>();
            _lruOrder = new LinkedList<long>();
            _lruNodes = new Dictionary<long, LinkedListNode<long>>();
        }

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
                long chunkNumber = currentPosition / CLEARTEXT_CHUNK_SIZE;
                int offsetInChunk = (int)(currentPosition % CLEARTEXT_CHUNK_SIZE);
                int bytesToWrite = Math.Min(data.Length, CLEARTEXT_CHUNK_SIZE - offsetInChunk);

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

            long keptChunks = newLength / CLEARTEXT_CHUNK_SIZE;
            int tailBytes = (int)(newLength % CLEARTEXT_CHUNK_SIZE);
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
                FlushChunkToDisk(lastChunk);
                encryptedLength += tailBytes + ChunkCipher.Overhead;
            }

            _underlyingStream.SetLength(encryptedLength);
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
            var chunk = new ChunkBuffer(chunkNumber);
            long encryptedPosition = GetEncryptedChunkStartPosition(chunkNumber);
            if (!_underlyingStream.CanSeek || _underlyingStream.Length <= encryptedPosition)
            {
                return chunk; // past the end: a new, empty chunk
            }

            byte[] encrypted = ArrayPool<byte>.Shared.Rent(ENCRYPTED_CHUNK_SIZE);
            try
            {
                _underlyingStream.Position = encryptedPosition;
                int bytesRead = ReadUpTo(_underlyingStream, encrypted.AsSpan(0, ENCRYPTED_CHUNK_SIZE));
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

            byte[] encrypted = ArrayPool<byte>.Shared.Rent(ENCRYPTED_CHUNK_SIZE);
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

            byte[] encrypted = ArrayPool<byte>.Shared.Rent(dirty.Length * ENCRYPTED_CHUNK_SIZE);
            var lengths = new int[dirty.Length];
            try
            {
                EncryptAll(dirty, encrypted, lengths);
                WriteRuns(dirty, encrypted, lengths);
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

        private static int EncryptInto(ChunkCipher cipher, ChunkBuffer chunk, byte[] encrypted, int slot) =>
            cipher.Encrypt(chunk.ValidData, encrypted.AsSpan(slot * ENCRYPTED_CHUNK_SIZE, ENCRYPTED_CHUNK_SIZE), chunk.ChunkNumber);

        /// <summary>
        /// Writes the encrypted slots. Chunk n+1 directly follows chunk n on disk when n is full, and its slot
        /// directly follows n's slot in the buffer, so such a run is one contiguous write.
        /// </summary>
        private void WriteRuns(ChunkBuffer[] chunks, byte[] encrypted, int[] lengths)
        {
            int start = 0;
            while (start < chunks.Length)
            {
                int end = start;
                while (end + 1 < chunks.Length
                       && chunks[end + 1].ChunkNumber == chunks[end].ChunkNumber + 1
                       && lengths[end] == ENCRYPTED_CHUNK_SIZE)
                {
                    end++;
                }

                int bytes = (end - start) * ENCRYPTED_CHUNK_SIZE + lengths[end];
                _underlyingStream.Position = GetEncryptedChunkStartPosition(chunks[start].ChunkNumber);
                _underlyingStream.Write(encrypted, start * ENCRYPTED_CHUNK_SIZE, bytes);
                start = end + 1;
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

        private static long GetEncryptedChunkStartPosition(long chunkNumber) =>
            HEADER_SIZE + chunkNumber * ENCRYPTED_CHUNK_SIZE;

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
