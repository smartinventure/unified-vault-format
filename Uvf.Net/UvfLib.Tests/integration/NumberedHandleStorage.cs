using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StorageLib.Abstractions;
using StorageLib.Connectors;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A <see cref="MemoryStorage"/> that hands out plain numbers as file handles, as SFTP and rclone storages do,
    /// so a vault on top cannot reach the underlying streams through <see cref="FileHandle"/> contexts.
    /// </summary>
    internal sealed class NumberedHandleStorage : IStorage
    {
        private readonly MemoryStorage _inner = new();
        private readonly ConcurrentDictionary<IntPtr, IntPtr> _handles = new();
        private long _nextHandle;
        private bool _hasDeleteFailed;

        /// <summary>
        /// Deletes fail, and once one has failed, so do the exists checks: the connection is lost in the middle of a deletion.
        /// </summary>
        public bool LosesConnectionOnDelete { get; set; }

        /// <summary>Closing a handle throws after the handle is gone, as a storage whose connection broke may do.</summary>
        public bool FailsClose { get; set; }

        public EnumStorageType Type { get => _inner.Type; set => _inner.Type = value; }

        public string BaseFolderOrContainer { get => _inner.BaseFolderOrContainer; set => _inner.BaseFolderOrContainer = value; }

        public string ConnectionString { get => _inner.ConnectionString; set => _inner.ConnectionString = value; }

        public long MaxReadBytesPerSecond { get => _inner.MaxReadBytesPerSecond; set => _inner.MaxReadBytesPerSecond = value; }

        public long MaxWriteBytesPerSecond { get => _inner.MaxWriteBytesPerSecond; set => _inner.MaxWriteBytesPerSecond = value; }

        public Task InitializeAsync(string connectionString, string baseFolderOrContainer, CancellationToken cancellationToken = default) =>
            _inner.InitializeAsync(connectionString, baseFolderOrContainer, cancellationToken);

        public async Task<IntPtr> OpenAsync(string realPath, OpenFlags flags, CancellationToken cancellationToken = default)
        {
            IntPtr innerHandle = await _inner.OpenAsync(realPath, flags, cancellationToken);
            IntPtr number = new(Interlocked.Increment(ref _nextHandle));
            _handles[number] = innerHandle;
            return number;
        }

        public async Task CloseAsync(string path, IntPtr fileHandle, CancellationToken cancellationToken = default)
        {
            if (_handles.TryRemove(fileHandle, out IntPtr innerHandle))
            {
                await _inner.CloseAsync(path, innerHandle, cancellationToken);
            }

            if (FailsClose)
            {
                throw new System.IO.IOException("close failed");
            }
        }

        public Task<int> ReadAsync(string path, IntPtr fileHandle, long offset, long size, IntPtr buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(path, Inner(fileHandle), offset, size, buffer, cancellationToken);

        public Task<int> WriteAsync(string path, IntPtr fileHandle, long offset, long size, IntPtr buffer, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(path, Inner(fileHandle), offset, size, buffer, cancellationToken);

        public Task FlushAsync(string path, IntPtr fileHandle, CancellationToken cancellationToken = default) =>
            _inner.FlushAsync(path, Inner(fileHandle), cancellationToken);

        public Task FAllocateAsync(string path, IntPtr fileHandle, int mode, long offset, long length, CancellationToken cancellationToken = default) =>
            _inner.FAllocateAsync(path, Inner(fileHandle), mode, offset, length, cancellationToken);

        public Task TruncateAsync(string path, IntPtr fileHandle, long size, CancellationToken cancellationToken = default) =>
            _inner.TruncateAsync(path, fileHandle == IntPtr.Zero ? IntPtr.Zero : Inner(fileHandle), size, cancellationToken);

        public Task<IEnumerable<FileObject>> ReadDirAsync(string realPath, bool readOnly = true, CancellationToken cancellationToken = default) =>
            _inner.ReadDirAsync(realPath, readOnly, cancellationToken);

        public Task<bool> TestReadAsync(CancellationToken cancellationToken = default) => _inner.TestReadAsync(cancellationToken);

        public Task<bool> TestWriteAsync(CancellationToken cancellationToken = default) => _inner.TestWriteAsync(cancellationToken);

        public Task<bool> FileExistsAsync(string filePath, CancellationToken cancellationToken = default) =>
            LosesConnectionOnDelete && _hasDeleteFailed
                ? throw new System.IO.IOException("connection lost")
                : _inner.FileExistsAsync(filePath, cancellationToken);

        public Task<bool> DirectoryExistsAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _inner.DirectoryExistsAsync(directoryPath, cancellationToken);

        public Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken = default) =>
            _inner.DeleteDirectoryAsync(path, cancellationToken);

        public Task<FileObject> GetFileInfoAsync(string filePath, CancellationToken cancellationToken = default) =>
            _inner.GetFileInfoAsync(filePath, cancellationToken);

        public Task DeleteAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (LosesConnectionOnDelete)
            {
                _hasDeleteFailed = true;
                throw new System.IO.IOException("connection lost");
            }

            return _inner.DeleteAsync(filePath, cancellationToken);
        }

        public Task MoveAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken = default) =>
            _inner.MoveAsync(sourceFilePath, destinationFilePath, overwrite, cancellationToken);

        public Task CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _inner.CreateDirectoryAsync(directoryPath, cancellationToken);

        public Task ShutdownAsync(CancellationToken cancellationToken = default) => _inner.ShutdownAsync(cancellationToken);

        public Task<long> GetTotalCapacityAsync(CancellationToken cancellationToken = default) => _inner.GetTotalCapacityAsync(cancellationToken);

        public Task<long> GetAvailableFreeSpaceAsync(CancellationToken cancellationToken = default) => _inner.GetAvailableFreeSpaceAsync(cancellationToken);

        public Task CloseAllHandlesAsync(CancellationToken cancellationToken = default)
        {
            _handles.Clear();
            return _inner.CloseAllHandlesAsync(cancellationToken);
        }

        public Task ChownAsync(string path, int uid, int gid, CancellationToken cancellationToken = default) =>
            _inner.ChownAsync(path, uid, gid, cancellationToken);

        public Task SetTimesAsync(string path, DateTime accessTime, DateTime modifiedTime, CancellationToken cancellationToken = default) =>
            _inner.SetTimesAsync(path, accessTime, modifiedTime, cancellationToken);

        public void Dispose() => _inner.Dispose();

        private IntPtr Inner(IntPtr fileHandle) =>
            _handles.TryGetValue(fileHandle, out IntPtr innerHandle)
                ? innerHandle
                : throw new InvalidOperationException("Unknown file handle.");
    }
}
