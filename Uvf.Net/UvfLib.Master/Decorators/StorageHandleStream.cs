using System.Buffers;
using StorageLib.Abstractions;
using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// A seekable stream over an open handle of any <see cref="IStorage"/>, using the storage's own handle
    /// operations. Reads fill the buffer unless the file ends, as the crypto streams expect. The length is the one all
    /// handles of this vault instance on the file share, see <see cref="OpenFileState"/>.
    /// </summary>
    internal sealed class StorageHandleStream : Stream, IRefreshableStream
    {
        private readonly UnderlyingFile _file;
        private readonly OpenFileReference _reference;
        private readonly StorageHandleOwnership _ownership;
        private long _position;
        private bool _isDisposed;

        /// <summary>Takes over <paramref name="reference"/> and gives it back when the stream is disposed.</summary>
        public StorageHandleStream(UnderlyingFile file, OpenFileReference reference, StorageHandleOwnership ownership)
        {
            ArgumentNullException.ThrowIfNull(file.Storage);
            ArgumentNullException.ThrowIfNull(file.Path);
            ArgumentNullException.ThrowIfNull(reference);
            _file = file;
            _reference = reference;
            _ownership = ownership;
        }

        public override bool CanRead => !_isDisposed;

        public override bool CanSeek => !_isDisposed;

        public override bool CanWrite => !_isDisposed;

        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);
                return _reference.File.Length;
            }
        }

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
            _reference.File.SetLength(value);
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
                    _reference.File.ExtendTo(_position + written);
                }
            }

            _position += written;
        }

        /// <inheritdoc/>
        public void RefreshLength() => Wait(_reference.LookUpLengthAsync(_file.Storage, CancellationToken.None));

        /// <summary>The crypto stream on top has been created.</summary>
        public void CompleteOpening() => _reference.CompleteOpening();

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
            try
            {
                if (_ownership == StorageHandleOwnership.CloseWithStream)
                {
                    await _file.Storage.CloseAsync(_file.Path, _file.Handle).ConfigureAwait(false);
                }
            }
            finally
            {
                _reference.Dispose();
            }

            GC.SuppressFinalize(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (!_isDisposed && disposing)
            {
                Wait(DisposeAsync().AsTask());
            }

            base.Dispose(disposing);
        }

        private static unsafe IntPtr AddressOf(in MemoryHandle pin) => (IntPtr)pin.Pointer;

        private static T Wait<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        private static void Wait(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();
    }
}
