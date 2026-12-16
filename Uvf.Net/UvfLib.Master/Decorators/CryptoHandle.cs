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
        private readonly Stream _underlyingStream;
        private readonly SemaphoreSlim _streamLock = new(1, 1);

        // All crypto streams are created with leaveOpen:true: the underlying stream belongs to the underlying
        // storage's file handle, which CloseAsync closes on its own.
        private Stream? _sequentialEncryptingStream;
        private Stream? _randomAccessStream;
        private Stream? _decryptingStream;

        private GCHandle _gcHandle;
        private bool _disposed = false;

        internal CryptoHandle(string virtualPath, string physicalPath, OpenedFile file, VaultHandler vault, OpenFlags flags)
        {
            VirtualPath = virtualPath;
            PhysicalPath = physicalPath;
            UnderlyingHandle = file.Handle;
            _underlyingStream = file.Stream;
            _vault = vault;
            Flags = flags;
        }

        private bool IsAppendMode => (Flags & OpenFlags.Append) != 0;

        public IntPtr CreateContext()
        {
            _gcHandle = GCHandle.Alloc(this);
            return GCHandle.ToIntPtr(_gcHandle);
        }

        /// <summary>
        /// A file that was just created or truncated by opening this handle has 0 bytes, which is no valid UVF file.
        /// Writes the complete empty file right away, as the handle may be closed without any write. Keeps no stream:
        /// another handle may write the file before this one does. This ends the opening of the handle.
        /// </summary>
        internal void CompleteNewFile()
        {
            (_underlyingStream as StorageHandleStream)?.CompleteOpening();
            bool isCreatedOrTruncated = (Flags & (OpenFlags.Create | OpenFlags.Truncate)) != 0;
            bool isWritable = (Flags & OpenFlags.AccessMode) != OpenFlags.ReadOnly;
            if (!_vault.ContentLayout.HasEofBlock || !isCreatedOrTruncated || !isWritable)
            {
                return;
            }

            if (_underlyingStream.Length == 0)
            {
                _vault.WriteEmptyUvfFile(_underlyingStream);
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

            _decryptingStream ??= _vault.GetDecryptingStream(_underlyingStream, leaveOpen: true);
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
            Stream stream = _vault.GetFirstWriteStream(_underlyingStream, offset == 0 || IsAppendMode, out bool isSequential);
            if (isSequential)
            {
                _sequentialEncryptingStream = stream;
            }
            else
            {
                _randomAccessStream = stream;
            }

            return stream;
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
            _randomAccessStream = _vault.GetRandomWriteEncryptingStream(_underlyingStream, existingHeader: null, leaveOpen: true);
        }

        private void DisposeDecryptingStream()
        {
            _decryptingStream?.Dispose();
            _decryptingStream = null;
        }

        /// <summary>
        /// Gives up the handle's share in what the vault knows about the open file. Called after the underlying handle
        /// is closed, as the storage may report what was written only then.
        /// </summary>
        internal void LeaveOpenFile() => (_underlyingStream as StorageHandleStream)?.Dispose();

        /// <exception cref="IOException">What the streams still held could not be written.</exception>
        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                try
                {
                    _sequentialEncryptingStream?.Dispose();
                    _randomAccessStream?.Dispose();
                    _decryptingStream?.Dispose();
                }
                finally
                {
                    _streamLock.Dispose();

                    if (_gcHandle.IsAllocated)
                        _gcHandle.Free();
                }
            }
        }
    }
}
