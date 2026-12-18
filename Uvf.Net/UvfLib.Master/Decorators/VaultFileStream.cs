namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// The cleartext of a vault file as a stream with its own position. Disposing it writes what is still in memory and
    /// closes the storage's handle.
    /// </summary>
    internal sealed class VaultFileStream(VaultFileAccess file, VaultFileUse use) : Stream
    {
        private long _position;
        private int _isDisposed;

        private bool IsDisposed => Volatile.Read(ref _isDisposed) != 0;

        public override bool CanRead => !IsDisposed && use != VaultFileUse.WriteSequential;

        public override bool CanSeek => CanRead;

        public override bool CanWrite => !IsDisposed && use != VaultFileUse.Read;

        public override long Length => use == VaultFileUse.WriteSequential ? _position : CurrentLength;

        private long CurrentLength => Wait(file.GetLengthAsync(CallMode.Blocking));

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        /// <summary>Reads into the caller's memory (no intermediate array), e.g. a native buffer.</summary>
        public override int Read(Span<byte> buffer)
        {
            EnsureMayRead();
            int count = file.Read(_position, buffer);
            _position += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureMayRead();
            int count = await file.ReadAsync(_position, buffer, cancellationToken).ConfigureAwait(false);
            _position += count;
            return count;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        /// <summary>Takes the data straight from the caller's memory (no intermediate array), e.g. a native buffer.</summary>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureMayWrite();
            file.Write(_position, buffer);
            _position += buffer.Length;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureMayWrite();
            await file.WriteAsync(_position, buffer, cancellationToken).ConfigureAwait(false);
            _position += buffer.Length;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (use == VaultFileUse.WriteSequential)
            {
                throw new NotSupportedException(
                    "This stream writes from start to end. Open the file with requestRandomWrite=true to write anywhere.");
            }

            long position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => CurrentLength + offset,
                _ => throw new ArgumentException("Invalid seek origin", nameof(origin)),
            };
            if (position < 0)
            {
                throw new IOException("Cannot seek before the beginning of the stream.");
            }

            // A stream that only reads has never gone past the end.
            _position = use == VaultFileUse.Read ? Math.Min(position, CurrentLength) : position;
            return _position;
        }

        public override void SetLength(long value)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (use != VaultFileUse.WriteRandom)
            {
                throw new NotSupportedException("Open the file with requestRandomWrite=true to set its length.");
            }

            Wait(file.SetLengthAsync(value, CallMode.Blocking));
        }

        public override void Flush() => Wait(FlushAsync(CallMode.Blocking));

        public override Task FlushAsync(CancellationToken cancellationToken) => FlushAsync(CallMode.Async(cancellationToken)).AsTask();

        public override async ValueTask DisposeAsync()
        {
            await CloseAsync(CallMode.Async(CancellationToken.None)).ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Wait(CloseAsync(CallMode.Blocking));
            }

            base.Dispose(disposing);
        }

        private void EnsureMayRead()
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (use == VaultFileUse.WriteSequential)
            {
                throw new NotSupportedException("This stream does not support reading.");
            }
        }

        private void EnsureMayWrite()
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (use == VaultFileUse.Read)
            {
                throw new NotSupportedException("This stream does not support writing.");
            }
        }

        private ValueTask FlushAsync(CallMode call)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return use == VaultFileUse.Read ? ValueTask.CompletedTask : file.FlushAsync(call);
        }

        /// <summary>If writing the rest fails, the handle is closed and that error is thrown, as it means lost data.</summary>
        private async ValueTask CloseAsync(CallMode call)
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            {
                return;
            }

            try
            {
                await file.CloseAsync(call).ConfigureAwait(false);
            }
            catch
            {
                await CloseHandleAfterErrorAsync().ConfigureAwait(false);
                throw;
            }

            await file.File.CloseAsync(CancellationToken.None).ConfigureAwait(false);
        }

        private async Task CloseHandleAfterErrorAsync()
        {
            try
            {
                await file.File.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The first error is thrown.
            }
        }

        private static T Wait<T>(ValueTask<T> task) => task.IsCompletedSuccessfully ? task.Result : task.AsTask().GetAwaiter().GetResult();

        private static void Wait(ValueTask task) => task.AsTask().GetAwaiter().GetResult();
    }
}
