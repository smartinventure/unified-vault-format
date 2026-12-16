using StorageLib.Abstractions;
using UvfLib.Vault;
using System.Runtime.InteropServices;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Wrapper for encrypted file handles that combines virtual/physical paths with crypto streams.
    /// Writes into an empty file from its start use the fast sequential encrypting stream. Any other write, and any
    /// read after a write, goes through the chunk-aware stream, which keeps the file's header and re-encrypts only
    /// the chunks it changes. Calls on one handle run one at a time, because all streams share the underlying
    /// stream's position.
    /// </summary>
    public class CryptoHandle : IDisposable
    {
        public string VirtualPath { get; }
        public string PhysicalPath { get; }
        public IntPtr UnderlyingHandle { get; }
        public OpenFlags Flags { get; }

        private readonly VaultHandler _vault;
        private readonly CryptorStorageDecoratorBase _parent;
        private readonly SemaphoreSlim _streamLock = new(1, 1);

        // All crypto streams are created with leaveOpen:true: the underlying stream belongs to the underlying
        // storage's file handle, which CloseAsync closes on its own.
        private Stream? _sequentialEncryptingStream;
        private Stream? _randomAccessStream;
        private Stream? _decryptingStream;
        private Stream? _underlyingStream;

        private GCHandle _gcHandle;
        private bool _disposed = false;

        public CryptoHandle(string virtualPath, string physicalPath, IntPtr underlyingHandle, VaultHandler vault, OpenFlags flags, CryptorStorageDecoratorBase parent)
        {
            VirtualPath = virtualPath;
            PhysicalPath = physicalPath;
            UnderlyingHandle = underlyingHandle;
            _vault = vault;
            Flags = flags;
            _parent = parent;
        }

        private bool IsAppendMode => (Flags & OpenFlags.Append) != 0;

        public IntPtr CreateContext()
        {
            _gcHandle = GCHandle.Alloc(this);
            return GCHandle.ToIntPtr(_gcHandle);
        }

        /// <summary>
        /// A file that was just created or truncated by opening this handle has 0 bytes, which is no valid UVF file.
        /// Writes the complete empty file right away, as the handle may be closed without any write.
        /// </summary>
        internal void CompleteNewFile()
        {
            bool isCreatedOrTruncated = (Flags & (OpenFlags.Create | OpenFlags.Truncate)) != 0;
            bool isWritable = (Flags & OpenFlags.AccessMode) != OpenFlags.ReadOnly;
            if (!_vault.ContentLayout.HasEofBlock || !isCreatedOrTruncated || !isWritable)
            {
                return;
            }

            Stream underlyingStream = GetUnderlyingStream();
            if (underlyingStream.Length == 0)
            {
                _sequentialEncryptingStream = _vault.GetEncryptingStream(underlyingStream, leaveOpen: true);
            }
        }

        public async Task<int> ReadAsync(long offset, byte[] buffer, CancellationToken cancellationToken)
        {
            await _streamLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Stream stream = GetReadStream();
                if (stream.CanSeek)
                {
                    stream.Seek(offset, SeekOrigin.Begin);
                }

                return await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _streamLock.Release();
            }
        }

        /// <summary>
        /// Writes cleartext at <paramref name="offset"/>, or at the end for a handle opened with
        /// <see cref="OpenFlags.Append"/>, as POSIX O_APPEND does.
        /// </summary>
        public async Task WriteAsync(long offset, byte[] data, CancellationToken cancellationToken)
        {
            await _streamLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Stream stream = GetWriteStream(offset);
                if (stream == _randomAccessStream)
                {
                    if (IsAppendMode)
                    {
                        stream.Seek(0, SeekOrigin.End);
                    }
                    else
                    {
                        stream.Seek(offset, SeekOrigin.Begin);
                    }
                }

                await stream.WriteAsync(data, 0, data.Length, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _streamLock.Release();
            }
        }

        /// <summary>
        /// Writes the cleartext the encrypting stream still holds to the underlying stream: the partly filled chunk
        /// of the sequential stream, or the changed chunks of the chunk-aware stream. Later writes keep working.
        /// </summary>
        public async Task FlushEncryptingStreamAsync(CancellationToken cancellationToken)
        {
            await _streamLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Stream? stream = _randomAccessStream ?? _sequentialEncryptingStream;
                if (stream != null)
                {
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _streamLock.Release();
            }
        }

        private Stream GetReadStream()
        {
            if (_sequentialEncryptingStream != null)
            {
                SwitchToRandomAccess();
            }

            if (_randomAccessStream != null)
            {
                return _randomAccessStream;
            }

            _decryptingStream ??= _vault.GetDecryptingStream(GetUnderlyingStream(), leaveOpen: true);
            return _decryptingStream;
        }

        private Stream GetWriteStream(long offset)
        {
            if (_randomAccessStream != null)
            {
                return _randomAccessStream;
            }

            if (_sequentialEncryptingStream != null)
            {
                if (IsAppendMode || offset == _sequentialEncryptingStream.Position)
                {
                    return _sequentialEncryptingStream;
                }

                SwitchToRandomAccess();
                return _randomAccessStream!;
            }

            DisposeDecryptingStream();
            Stream underlyingStream = GetUnderlyingStream();
            if (underlyingStream.Length == 0 && (offset == 0 || IsAppendMode))
            {
                underlyingStream.Position = 0;
                _sequentialEncryptingStream = _vault.GetEncryptingStream(underlyingStream, leaveOpen: true);
                return _sequentialEncryptingStream;
            }

            _randomAccessStream = _vault.GetRandomWriteEncryptingStream(underlyingStream, existingHeader: null, leaveOpen: true);
            return _randomAccessStream;
        }

        /// <summary>
        /// Finishes the sequential stream, which writes its last partial chunk, and continues on the chunk-aware
        /// stream over the same file and header.
        /// </summary>
        private void SwitchToRandomAccess()
        {
            _sequentialEncryptingStream?.Dispose();
            _sequentialEncryptingStream = null;
            DisposeDecryptingStream();
            _randomAccessStream = _vault.GetRandomWriteEncryptingStream(GetUnderlyingStream(), existingHeader: null, leaveOpen: true);
        }

        private Stream GetUnderlyingStream() => _underlyingStream ??= _parent.GetUnderlyingStream(PhysicalPath, UnderlyingHandle);

        private void DisposeDecryptingStream()
        {
            _decryptingStream?.Dispose();
            _decryptingStream = null;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _sequentialEncryptingStream?.Dispose();
                _randomAccessStream?.Dispose();
                _decryptingStream?.Dispose();
                _streamLock.Dispose();

                if (_gcHandle.IsAllocated)
                    _gcHandle.Free();

                _disposed = true;
            }
        }
    }
}
