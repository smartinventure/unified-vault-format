using System;
using System.Buffers;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// The cleartext of one chunk held in memory for random writes. The buffer is rented from the
    /// shared array pool and wiped before it goes back, since it holds plaintext.
    /// </summary>
    internal class ChunkBuffer : IDisposable
    {
        private readonly int _capacity;

        public long ChunkNumber { get; }

        /// <summary>The chunk's bytes; only the first <see cref="ValidDataSize"/> are meaningful.</summary>
        public byte[] Data { get; }

        public bool IsDirty { get; set; }

        public int ValidDataSize { get; set; }

        private bool _disposed;

        /// <param name="chunkNumber">The chunk's number in the file.</param>
        /// <param name="capacity">Cleartext bytes in a full chunk of the file's format.</param>
        public ChunkBuffer(long chunkNumber, int capacity)
        {
            _capacity = capacity;
            ChunkNumber = chunkNumber;
            // A pooled array may hold stale bytes. Only [0, ValidDataSize) is ever read, and a write that
            // starts past ValidDataSize zeroes the gap first (see WriteAt).
            Data = ArrayPool<byte>.Shared.Rent(_capacity);
            IsDirty = false;
            ValidDataSize = 0;
        }

        public void WriteAt(int offset, byte[] data, int dataOffset, int count) =>
            WriteAt(offset, new ReadOnlySpan<byte>(data, dataOffset, count));

        public void WriteAt(int offset, ReadOnlySpan<byte> data)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkBuffer));
            if (offset < 0 || offset >= _capacity)
                throw new ArgumentOutOfRangeException(nameof(offset));
            if (offset + data.Length > _capacity)
                throw new ArgumentException("Write would exceed chunk boundary");

            // A write that starts past the current end leaves a hole; it must read back as zeros.
            if (offset > ValidDataSize)
            {
                Array.Clear(Data, ValidDataSize, offset - ValidDataSize);
            }
            data.CopyTo(Data.AsSpan(offset));

            if (offset + data.Length > ValidDataSize)
            {
                ValidDataSize = offset + data.Length;
            }

            IsDirty = true;
        }

        public int ReadAt(int offset, byte[] buffer, int bufferOffset, int count) =>
            ReadAt(offset, buffer.AsSpan(bufferOffset, count));

        public int ReadAt(int offset, Span<byte> destination)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ChunkBuffer));
            if (offset < 0 || offset >= _capacity)
                throw new ArgumentOutOfRangeException(nameof(offset));

            // Don't read beyond the valid data
            int availableBytes = Math.Max(0, ValidDataSize - offset);
            int bytesToRead = Math.Min(destination.Length, availableBytes);

            if (bytesToRead > 0)
            {
                Data.AsSpan(offset, bytesToRead).CopyTo(destination);
            }

            return bytesToRead;
        }

        /// <summary>The chunk's meaningful bytes.</summary>
        public ReadOnlySpan<byte> ValidData
        {
            get
            {
                if (_disposed) throw new ObjectDisposedException(nameof(ChunkBuffer));
                return new ReadOnlySpan<byte>(Data, 0, ValidDataSize);
            }
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                // Wipe the plaintext before the array is handed to anyone else.
                ArrayPool<byte>.Shared.Return(Data, clearArray: true);
            }
        }
    }
}
