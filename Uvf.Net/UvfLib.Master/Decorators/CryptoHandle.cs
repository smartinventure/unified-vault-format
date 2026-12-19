using StorageLib.Abstractions;
using System.Runtime.InteropServices;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// An open file of the handle API: its paths, flags and crypto streams. Calls on one handle run one at a time. Those of
    /// several handles on one file take turns where they work on the same part of it.
    /// </summary>
    public class CryptoHandle : IDisposable
    {
        private readonly VaultFileAccess _file;
        private GCHandle _gcHandle;

        public string VirtualPath { get; }
        public string PhysicalPath => _file.File.Path;
        public IntPtr UnderlyingHandle => _file.File.Handle;
        public OpenFlags Flags { get; }

        internal CryptoHandle(string virtualPath, VaultFileAccess file, OpenFlags flags)
        {
            VirtualPath = virtualPath;
            _file = file;
            Flags = flags;
        }

        internal bool IsClosed => _file.IsClosed;

        /// <summary>Whether closing the handle would have to wait now.</summary>
        internal bool IsBusy => _file.IsBusy;

        private bool IsAppendMode => (Flags & OpenFlags.Append) != 0;

        public IntPtr CreateContext()
        {
            _gcHandle = GCHandle.Alloc(this);
            return GCHandle.ToIntPtr(_gcHandle);
        }

        public Task<int> ReadAsync(long offset, byte[] buffer, CancellationToken cancellationToken) =>
            _file.ReadAsync(offset, buffer, cancellationToken).AsTask();

        /// <summary>
        /// Writes cleartext at <paramref name="offset"/>, or at the end for a handle opened with
        /// <see cref="OpenFlags.Append"/>, as POSIX O_APPEND does.
        /// </summary>
        public Task WriteAsync(long offset, byte[] data, CancellationToken cancellationToken) =>
            _file.WriteAsync(IsAppendMode ? null : offset, data, cancellationToken).AsTask();

        /// <summary>Sets the cleartext length. Bytes past the old end read as zeros.</summary>
        internal Task SetLengthAsync(long length, CancellationToken cancellationToken) =>
            _file.SetLengthAsync(length, CallMode.Async(cancellationToken)).AsTask();

        /// <summary>Makes the cleartext at least this long, with zeros. Never shortens it.</summary>
        internal Task ExtendAsync(long length, CancellationToken cancellationToken) =>
            _file.ExtendAsync(length, CallMode.Async(cancellationToken)).AsTask();

        /// <summary>Writes the cleartext that is still in memory to the underlying stream. Later writes keep working.</summary>
        public Task FlushEncryptingStreamAsync(CancellationToken cancellationToken) =>
            _file.FlushAsync(CallMode.Async(cancellationToken)).AsTask();

        /// <summary>
        /// Writes what is still in memory and closes the crypto streams, also if writing fails, but not the underlying
        /// handle. Returns false if that was done before. The number of the handle stays taken until
        /// <see cref="FreeContext"/>.
        /// </summary>
        /// <exception cref="OperationCanceledException">The handle is still open and usable.</exception>
        internal Task<bool> CloseStreamsAsync(CallMode call) => _file.CloseAsync(call).AsTask();

        internal Task CloseUnderlyingHandleAsync(CancellationToken cancellationToken) => _file.File.CloseAsync(cancellationToken);

        /// <summary>Gives up the share in what the vault knows about the open file, when the storage closes the handle itself.</summary>
        internal void LeaveOpenFile() => _file.File.Leave();

        /// <exception cref="IOException">What the streams still held could not be written.</exception>
        public void Dispose()
        {
            try
            {
                CloseStreamsAsync(CallMode.Blocking).GetAwaiter().GetResult();
            }
            finally
            {
                if (_file.IsClosed)
                {
                    FreeContext();
                }
            }
        }

        /// <summary>
        /// Frees the number of the handle. The next handle can get the same one at once, so nobody may find this handle by
        /// its number any more.
        /// </summary>
        internal void FreeContext()
        {
            lock (_file)
            {
                if (_gcHandle.IsAllocated)
                {
                    _gcHandle.Free();
                }
            }
        }
    }
}
