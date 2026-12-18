using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Keeps the cleartext chunks that random writes work on in memory. When the cache fills, every changed chunk goes
    /// to the <see cref="ChunkFile"/> as one batch.
    /// </summary>
    internal sealed class ChunkManager : IDisposable
    {
        /// <summary>Chunks kept in memory (2 MiB): a 1 MiB write fits twice, so a batch is worth parallelising.</summary>
        private const int MAX_CACHED_CHUNKS = 64;

        private readonly Dictionary<long, ChunkBuffer> _activeChunks = new();
        private readonly LinkedList<long> _lruOrder = new(); // For LRU eviction
        private readonly Dictionary<long, LinkedListNode<long>> _lruNodes = new(); // Fast LRU node lookup
        private readonly ChunkFile _file;
        private readonly int _cleartextChunkSize;

        private bool _disposed;

        /// <summary>Takes over <paramref name="file"/> and disposes it.</summary>
        public ChunkManager(ChunkFile file)
        {
            ArgumentNullException.ThrowIfNull(file);
            _file = file;
            _cleartextChunkSize = file.Layout.CleartextSize;
        }

        /// <summary>A range with all changed chunks that are not written yet.</summary>
        public BlockRange UnsavedBlocks { get; private set; }

        /// <summary>Counts the changes of the file, also those that failed.</summary>
        public int FileChanges => _file.Changes;

        /// <summary>Forgets the unchanged chunks in a range, as another handle has written there.</summary>
        public void DropUnchanged(BlockRange range)
        {
            foreach (ChunkBuffer chunk in _activeChunks.Values.Where(c => !c.IsDirty && range.Contains(c.ChunkNumber)).ToList())
            {
                RemoveFromCache(chunk.ChunkNumber);
            }
        }

        /// <summary>Forgets every chunk, also the changed ones.</summary>
        public void DropAll() => DropCachedChunksFrom(0);

        /// <summary>
        /// Gets or loads a chunk for the specified chunk number
        /// </summary>
        public ChunkBuffer GetChunk(long chunkNumber)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (FindInCache(chunkNumber) is ChunkBuffer existingChunk)
            {
                UpdateLRU(chunkNumber);
                return existingChunk;
            }

            if (_activeChunks.Count >= MAX_CACHED_CHUNKS)
            {
                MakeRoom();
            }

            var chunk = _file.Load(chunkNumber);
            _activeChunks[chunkNumber] = chunk;
            _lruNodes[chunkNumber] = _lruOrder.AddFirst(chunkNumber);
            return chunk;
        }

        /// <summary>
        /// Writes the part of <paramref name="data"/> that falls into the chunk at <paramref name="position"/>.
        /// Returns its length.
        /// </summary>
        public int WriteAt(long position, ReadOnlySpan<byte> data)
        {
            (long chunkNumber, long offset) = Math.DivRem(position, _cleartextChunkSize);
            int count = (int)Math.Min(data.Length, _cleartextChunkSize - offset);
            GetChunk(chunkNumber).WriteAt((int)offset, data.Slice(0, count));
            UnsavedBlocks = UnsavedBlocks.Hull(new BlockRange(chunkNumber, chunkNumber + 1));
            return count;
        }

        /// <summary>
        /// Flushes all dirty chunks to disk
        /// </summary>
        public void FlushAll()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            WriteDirtyChunks(_ => true);
        }

        /// <summary>
        /// Cuts the file to <paramref name="newLength"/> cleartext bytes. Cached chunks past the new end are dropped
        /// unwritten, the chunk the new end falls in is re-encrypted with its kept bytes, and the file is cut right
        /// after it. If this fails in a format with an EOF block, nothing is lost, in memory or on disk.
        /// </summary>
        public void Truncate(long newLength)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(newLength);

            (long lastChunk, long size) = Math.DivRem(newLength, _cleartextChunkSize);
            if (_file.Layout.HasEofBlock)
            {
                EndFileIn(lastChunk, (int)size);
            }
            else
            {
                CutFileIn(lastChunk, (int)size);
            }
        }

        /// <summary>The file ends in chunk <paramref name="chunkNumber"/>, which is not full and may be empty.</summary>
        private void EndFileIn(long chunkNumber, int size)
        {
            // Kept chunks that are only in memory so far would be a hole in the cut file.
            WriteDirtyChunks(n => n < chunkNumber);

            ChunkBuffer? last = FindInCache(chunkNumber);
            bool isCached = last != null;
            if (size > 0)
            {
                last ??= _file.Load(chunkNumber); // not through the cache: making room could write chunks to be dropped
            }

            try
            {
                if (size > 0 && last!.ValidDataSize < size)
                {
                    last.WriteAt(last.ValidDataSize, new byte[size - last.ValidDataSize]); // another handle cut the file
                }

                _file.EndWith(chunkNumber, size > 0 ? last!.ValidData.Slice(0, size) : default);
            }
            finally
            {
                if (!isCached) last?.Dispose();
            }

            DropCachedChunksFrom(size == 0 ? chunkNumber : chunkNumber + 1);
            if (isCached && size > 0)
            {
                last!.ValidDataSize = size;
                last.IsDirty = false;
            }

            FindUnsavedBlocks();
        }

        /// <summary>The file ends in chunk <paramref name="chunkNumber"/>, or right before it if nothing of it is kept.</summary>
        private void CutFileIn(long chunkNumber, int size)
        {
            DropCachedChunksFrom(size == 0 ? chunkNumber : chunkNumber + 1);
            if (size > 0)
            {
                ChunkBuffer last = GetChunk(chunkNumber);
                if (last.ValidDataSize > size)
                {
                    last.ValidDataSize = size;
                    last.IsDirty = true;
                    FindUnsavedBlocks();
                }
                WriteDirtyChunks(n => n == chunkNumber);
            }

            _file.CutAfter(chunkNumber, size);
        }

        private void WriteDirtyChunks(Func<long, bool> isIncluded)
        {
            var dirty = _activeChunks.Values
                .Where(c => c.IsDirty && c.ValidDataSize > 0 && isIncluded(c.ChunkNumber))
                .OrderBy(c => c.ChunkNumber)
                .ToArray();
            _file.Write(dirty);
            foreach (var chunk in dirty)
            {
                chunk.IsDirty = false;
            }

            FindUnsavedBlocks();
        }

        private void FindUnsavedBlocks()
        {
            UnsavedBlocks = BlockRange.None;
            foreach (ChunkBuffer chunk in _activeChunks.Values)
            {
                if (chunk.IsDirty)
                {
                    UnsavedBlocks = UnsavedBlocks.Hull(new BlockRange(chunk.ChunkNumber, chunk.ChunkNumber + 1));
                }
            }
        }

        /// <summary>
        /// Frees the cache: flushes all dirty chunks as one batch, then drops every chunk except the most recently
        /// used one (a partly written tail chunk that the next write likely continues).
        /// </summary>
        private void MakeRoom()
        {
            FlushAll();
            var keep = _lruOrder.First?.Value;
            foreach (long chunkNumber in _activeChunks.Keys.Where(n => n != keep).ToList())
            {
                RemoveFromCache(chunkNumber);
            }
        }

        private void DropCachedChunksFrom(long firstDroppedChunk)
        {
            foreach (long chunkNumber in _activeChunks.Keys.Where(n => n >= firstDroppedChunk).ToList())
            {
                RemoveFromCache(chunkNumber);
            }

            FindUnsavedBlocks();
        }

        /// <summary>
        /// The cached chunk, or null. An unchanged chunk is dropped if another handle has made it longer or shorter:
        /// writing it back would undo that and damage the file.
        /// </summary>
        private ChunkBuffer? FindInCache(long chunkNumber)
        {
            if (!_activeChunks.TryGetValue(chunkNumber, out ChunkBuffer? chunk))
            {
                return null;
            }

            if (chunk.IsDirty || _file.HasCurrentSize(chunk))
            {
                return chunk;
            }

            RemoveFromCache(chunkNumber);
            return null;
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

        public void Dispose()
        {
            if (_disposed) return;

            try
            {
                FlushAll();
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
            _file.Dispose();
            _disposed = true;
        }
    }
}
