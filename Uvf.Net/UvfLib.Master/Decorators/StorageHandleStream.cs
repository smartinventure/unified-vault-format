using System.Buffers;
using StorageLib.Abstractions;
using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// A seekable stream over an open handle of any <see cref="IStorage"/>, using the storage's own handle
    /// operations. Reads fill the buffer unless the file ends, as the crypto streams expect. The length is asked from
    /// the storage once; this stream's writes and truncations keep it current. Writes through other handles of the
    /// same file are seen only after <see cref="RefreshLength"/>.
    /// </summary>
    internal sealed class StorageHandleStream : Stream, IRefreshableStream
    {
        private readonly UnderlyingFile _file;
        private readonly StorageHandleOwnership _ownership;
        private long _position;
        private long? _length;
        private long _ownLength; // how long this stream's own writes made the file
        private bool _isDisposed;

        public StorageHandleStream(UnderlyingFile file, StorageHandleOwnership ownership)
        {
            ArgumentNullException.ThrowIfNull(file.Storage);
            ArgumentNullException.ThrowIfNull(file.Path);
            _file = file;
            _ownership = ownership;
        }

        public override bool CanRead => !_isDisposed;

        public override bool CanSeek => !_isDisposed;

        public override bool CanWrite => !_isDisposed;

        public override long Length => Wait(GetLengthAsync(CancellationToken.None));

        public override long Position
        {
            get => _position;
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                _position = value;
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            return _position;
        }

        public override void SetLength(long value)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            Wait(_file.Storage.TruncateAsync(_file.Path, _file.Handle, value));
            _length = value;
            _ownLength = value;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Wait(ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask());

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (buffer.IsEmpty)
            {
                return 0;
            }

            int read = 0;
            using (MemoryHandle pin = buffer.Pin())
            {
                IntPtr address = AddressOf(pin);
                while (read < buffer.Length)
                {
                    int count = await _file.Storage
                        .ReadAsync(_file.Path, _file.Handle, _position + read, buffer.Length - read, address + read, cancellationToken)
                        .ConfigureAwait(false);
                    if (count <= 0)
                    {
                        break;
                    }

                    read += count;
                }
            }

            _position += read;
            return read;
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            Wait(WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask());

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (buffer.IsEmpty)
            {
                return;
            }

            long length = await GetLengthAsync(cancellationToken).ConfigureAwait(false);
            int written = 0;
            using (MemoryHandle pin = buffer.Pin())
            {
                IntPtr address = AddressOf(pin);
                while (written < buffer.Length)
                {
                    int count = await _file.Storage
                        .WriteAsync(_file.Path, _file.Handle, _position + written, buffer.Length - written, address + written, cancellationToken)
                        .ConfigureAwait(false);
                    if (count <= 0)
                    {
                        throw new IOException($"The storage accepted no bytes for '{_file.Path}'.");
                    }

                    written += count;
                }
            }

            _position += written;
            _length = Math.Max(length, _position);
            _ownLength = Math.Max(_ownLength, _position);
        }

        /// <summary>
        /// Asks the storage for the length again when it is needed next. Some storages report what was written only
        /// after the handle is closed, so the length never falls below what this stream wrote.
        /// </summary>
        public void RefreshLength() => _length = null;

        public override void Flush() => Wait(FlushAsync(CancellationToken.None));

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return _file.Storage.FlushAsync(_file.Path, _file.Handle, cancellationToken);
        }

        public override async ValueTask DisposeAsync()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            if (_ownership == StorageHandleOwnership.CloseWithStream)
            {
                await _file.Storage.CloseAsync(_file.Path, _file.Handle).ConfigureAwait(false);
            }

            GC.SuppressFinalize(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (!_isDisposed && disposing)
            {
                _isDisposed = true;
                if (_ownership == StorageHandleOwnership.CloseWithStream)
                {
                    Wait(_file.Storage.CloseAsync(_file.Path, _file.Handle));
                }
            }

            base.Dispose(disposing);
        }

        private async Task<long> GetLengthAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_length is long known)
            {
                return known;
            }

            FileObject info = await _file.Storage.GetFileInfoAsync(_file.Path, cancellationToken).ConfigureAwait(false);
            long length = Math.Max(info.Size, _ownLength);
            _length = length;
            return length;
        }

        private static unsafe IntPtr AddressOf(in MemoryHandle pin) => (IntPtr)pin.Pointer;

        private static T Wait<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        private static void Wait(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();
    }
}
