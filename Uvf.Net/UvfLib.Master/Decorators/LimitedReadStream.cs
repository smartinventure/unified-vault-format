using Microsoft.Win32.SafeHandles;
using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// The file stream of a <see cref="StorageLib.Connectors.LocalStorage"/> handle with reads within a
    /// <see cref="BackingReadLimit"/>, for a local folder that is a network mount (the box hands an rclone mount to the vault
    /// as a local folder). Used only while a limit is set; everything but reading goes to the file stream as it is.
    /// </summary>
    /// <remarks>
    /// A read that times out keeps running in the background, so it must not use the file stream's state: reads go by
    /// position to the file's handle (<see cref="RandomAccess"/>), and this stream keeps the position. The file stream of a
    /// local storage is unbuffered, so this sees what it wrote.
    /// </remarks>
    internal sealed class LimitedReadStream : Stream, IDiskFlushable
    {
        /// <summary>Reads <c>count</c> bytes into <c>buffer</c> at <c>offset</c> of the file; 0 at its end.</summary>
        internal delegate int PositionalRead(SafeFileHandle handle, IntPtr buffer, int count, long offset);

        private readonly FileStream _inner;
        private readonly string _path;
        private readonly BackingReadLimit _limit;
        private readonly PositionalRead _read;

        public LimitedReadStream(FileStream inner, string path, BackingReadLimit limit, PositionalRead? read = null)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(path);
            ArgumentNullException.ThrowIfNull(limit);
            _inner = inner;
            _path = path;
            _limit = limit;
            _read = read ?? ReadAtPosition;
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => _inner.CanSeek;

        public override bool CanWrite => _inner.CanWrite;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_limit.IsStalled(_path))
            {
                throw new IOException(StorageHandleStream.StalledMessage);
            }

            if (_limit.Timeout is null || buffer.IsEmpty)
            {
                return _inner.Read(buffer);
            }

            long start = _inner.Position;
            int read = ReadAll(buffer, start);
            _inner.Position = start + read;
            EnsureNotEndedEarly(start, read, buffer.Length);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _inner.WriteAsync(buffer, offset, count, cancellationToken);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(buffer, cancellationToken);

        public override void Flush() => _inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public void FlushToDisk() => _inner.Flush(true);

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void SetLength(long value) => _inner.SetLength(value);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private int ReadAll(Span<byte> buffer, long start)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                long offset = start + read;
                int count;
                try
                {
                    count = _limit.Read(_path, buffer[read..], (own, size) => _read(_inner.SafeFileHandle, own, size, offset));
                }
                catch (TimeoutException exception)
                {
                    throw new IOException(exception.Message, exception);
                }

                if (count <= 0)
                {
                    break;
                }

                read += count;
            }

            return read;
        }

        /// <summary>As in <see cref="StorageHandleStream"/>: an end before the length is a lost part of the file.</summary>
        private void EnsureNotEndedEarly(long start, int read, int wanted)
        {
            if (read >= wanted)
            {
                return;
            }

            long length = _inner.Length;
            long expected = Math.Min(wanted, Math.Max(0, length - start));
            if (read < expected)
            {
                throw new IOException($"The storage delivered {read} of {expected} bytes of the encrypted file at {start}; the file ends before its length of {length} bytes.");
            }
        }

        private static unsafe int ReadAtPosition(SafeFileHandle handle, IntPtr buffer, int count, long offset) =>
            RandomAccess.Read(handle, new Span<byte>((void*)buffer, count), offset);
    }
}
