using StorageLib.Abstractions;
using StorageLib.Streaming;
using UvfLib.Master.Common;
using UvfLib.Vault;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Base class for storage decorators that use VaultHandler for encryption/decryption.
    /// Provides shared functionality for both handle-based and stream-based file operations while allowing
    /// format-specific implementations of path translation and directory operations.
    /// Implements both IStorage (IntPtr-based) and IStreamStorage (Stream-based) for maximum flexibility.
    /// </summary>
    public abstract partial class CryptorStorageDecoratorBase : IStorage, IStreamStorage
    {
        protected readonly IStorage _underlyingStorage;
        private protected readonly UnderlyingFiles _underlyingFiles;
        private protected readonly StructureLocks _structure;
        protected readonly VaultHandler _vault;
        protected readonly string _vaultBasePath;
        protected bool _disposed;

        /// <summary>FALLOC_FL_KEEP_SIZE of Linux: reserve space, but leave the length as it is.</summary>
        private const int AllocateKeepSize = 1;

        // Track open file handles for proper cleanup
        private readonly Dictionary<IntPtr, CryptoHandle> _openHandles = new();
        private readonly object _handlesLock = new object();

        protected CryptorStorageDecoratorBase(
            IStorage underlyingStorage,
            VaultHandler vault,
            string vaultBasePath)
        {
            _underlyingStorage = underlyingStorage ?? throw new ArgumentNullException(nameof(underlyingStorage));
            _underlyingFiles = new UnderlyingFiles(underlyingStorage);
            _structure = new StructureLocks(_underlyingFiles.Guard);
            _vault = vault ?? throw new ArgumentNullException(nameof(vault));
            _vaultBasePath = StoragePaths.BaseOf(vaultBasePath ?? throw new ArgumentNullException(nameof(vaultBasePath)));
        }

        /// <summary>
        /// How long one read of an encrypted file in the storage below may take; null (the default) for no limit. See
        /// <see cref="BackingReadLimit"/>.
        /// </summary>
        public TimeSpan? BackingReadTimeout
        {
            get => _underlyingFiles.ReadLimit.Timeout;
            set => _underlyingFiles.ReadLimit.Timeout = value;
        }

        #region Property Delegation

        public EnumStorageType Type { get => _underlyingStorage.Type; set => _underlyingStorage.Type = value; }
        public string BaseFolderOrContainer { get => _underlyingStorage.BaseFolderOrContainer; set => _underlyingStorage.BaseFolderOrContainer = value; }
        public string ConnectionString { get => _underlyingStorage.ConnectionString; set => _underlyingStorage.ConnectionString = value; }
        public long MaxReadBytesPerSecond { get => _underlyingStorage.MaxReadBytesPerSecond; set => _underlyingStorage.MaxReadBytesPerSecond = value; }
        public long MaxWriteBytesPerSecond { get => _underlyingStorage.MaxWriteBytesPerSecond; set => _underlyingStorage.MaxWriteBytesPerSecond = value; }

        #endregion

        #region Core Operations - Shared Implementation

        public Task InitializeAsync(string connectionString, string baseFolderOrContainer, CancellationToken cancellationToken = default)
        {
            return _underlyingStorage.InitializeAsync(connectionString, baseFolderOrContainer, cancellationToken);
        }

        /// <summary>
        /// Opens a file with encryption/decryption using VaultHandler streams.
        /// This is the core shared logic that both UVF and Cryptomator formats use.
        /// Streams are created lazily during read/write operations.
        /// </summary>
        public virtual async Task<IntPtr> OpenAsync(string virtualPath, OpenFlags flags, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptorStorageDecoratorBase));
            await CallerContext.LeaveAsync();
            
            try
            {
                // 1. Translate virtual path to physical path. Some storages also create the file for Truncate.
                bool mayCreate = (flags & (OpenFlags.Create | OpenFlags.Truncate)) != 0;
                using StoredFileTarget target = mayCreate
                    ? await PrepareFileCreationAsync(virtualPath, cancellationToken).ConfigureAwait(false)
                    : await ReserveFileAsync(virtualPath, cancellationToken).ConfigureAwait(false);

                // 2. Open underlying file handle. Writing into an existing file needs its header and the
                // chunks around the change, so a write-only handle is opened read-write below. Append is
                // handled by CryptoHandle, which positions every write itself.
                var underlyingFlags = flags & ~OpenFlags.Append;
                if ((underlyingFlags & OpenFlags.AccessMode) == OpenFlags.WriteOnly)
                {
                    underlyingFlags = (underlyingFlags & ~OpenFlags.AccessMode) | OpenFlags.ReadWrite;
                }
                VaultFileAccess file = await OpenReservedFileAsync(target, underlyingFlags, VaultFileUse.OnDemand, cancellationToken).ConfigureAwait(false);
                
                // 3. Create our handle wrapper (no crypto streams yet - created lazily)
                var cryptoHandle = new CryptoHandle(virtualPath, file, flags);
                IntPtr handlePtr = cryptoHandle.CreateContext();
                
                // 4. Track the handle for cleanup
                lock (_handlesLock)
                {
                    _openHandles[handlePtr] = cryptoHandle;
                }
                
                return handlePtr;
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to open file '{virtualPath}': {ex.Message}", ex);
            }
        }

        public virtual async Task CloseAsync(IntPtr fileHandle, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptorStorageDecoratorBase));
            if (fileHandle == IntPtr.Zero) return;

            CryptoHandle? cryptoHandle;
            lock (_handlesLock)
            {
                if (!_openHandles.TryGetValue(fileHandle, out cryptoHandle))
                {
                    return;
                }
            }

            ExceptionDispatchInfo? writeError = null;
            try
            {
                // Writes what the crypto streams still hold. The handle is closed even if that fails, but not if the
                // caller cancels while other calls on the file are running.
                if (!await cryptoHandle.CloseStreamsAsync(CallMode.Async(cancellationToken)).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (Exception ex) when (cryptoHandle.IsClosed)
            {
                writeError = ExceptionDispatchInfo.Capture(ex);
            }

            ForgetHandle(fileHandle, cryptoHandle);

            try
            {
                await cryptoHandle.CloseUnderlyingHandleAsync(cancellationToken).ConfigureAwait(false);
            }
            catch when (writeError != null)
            {
                // The first error is thrown below, as it means lost data.
            }

            writeError?.Throw();
        }

        /// <summary>
        /// Removes a closed handle and then frees its number, in this order: another call may open a file and get the same
        /// number at once. The entry is already that of another handle if all handles were closed meanwhile.
        /// </summary>
        private void ForgetHandle(IntPtr fileHandle, CryptoHandle closed)
        {
            lock (_handlesLock)
            {
                if (_openHandles.TryGetValue(fileHandle, out CryptoHandle? found) && found == closed)
                {
                    _openHandles.Remove(fileHandle);
                }
            }

            closed.FreeContext();
        }

        public virtual Task CloseAsync(string path, IntPtr fileHandle, CancellationToken cancellationToken = default) =>
            CloseAsync(fileHandle, cancellationToken);

        public virtual async Task<int> ReadAsync(IntPtr fileHandle, long offset, long size, IntPtr buffer, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptorStorageDecoratorBase));

            var cryptoHandle = GetCryptoHandle(fileHandle);

            byte[] managedBuffer = new byte[size];
            int bytesRead = await cryptoHandle.ReadAsync(offset, managedBuffer, cancellationToken).ConfigureAwait(false);

            // Copy to unmanaged buffer (only the bytes actually read)
            Marshal.Copy(managedBuffer, 0, buffer, bytesRead);
            return bytesRead;
        }

        public virtual Task<int> ReadAsync(string path, IntPtr fileHandle, long offset, long size, IntPtr buffer, CancellationToken cancellationToken = default)
        {
            return ReadAsync(fileHandle, offset, size, buffer, cancellationToken);
        }

        public virtual async Task<int> WriteAsync(IntPtr fileHandle, long offset, long size, IntPtr buffer, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptorStorageDecoratorBase));

            var cryptoHandle = GetCryptoHandle(fileHandle);

            // Copy from unmanaged buffer
            byte[] managedBuffer = new byte[size];
            Marshal.Copy(buffer, managedBuffer, 0, (int)size);

            await cryptoHandle.WriteAsync(offset, managedBuffer, cancellationToken).ConfigureAwait(false);
            return (int)size;
        }

        public virtual Task<int> WriteAsync(string path, IntPtr fileHandle, long offset, long size, IntPtr buffer, CancellationToken cancellationToken = default)
        {
            return WriteAsync(fileHandle, offset, size, buffer, cancellationToken);
        }

        // Path-based read/write - not implemented as we use handle-based operations
        public Task ReadAsync(string path, long offset, long size, IntPtr buffer, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException("Path-based ReadAsync is not supported - use handle-based operations");
        }

        public Task WriteAsync(string path, long offset, long size, IntPtr buffer, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException("Path-based WriteAsync is not supported - use handle-based operations");
        }

        #endregion

        #region System Operations - Delegated

        public Task<bool> TestReadAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException("TestReadAsync is not implemented for vault storage");
        }

        public Task<bool> TestWriteAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException("TestWriteAsync is not implemented for vault storage");
        }

        public async Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                // Phase 1: Clean up our crypto handles first
                CloseAllCryptoHandles();
            }
            finally
            {
                // Phase 2: Delegate shutdown to underlying storage
                await _underlyingStorage.ShutdownAsync(cancellationToken).ConfigureAwait(false);
                
                // Phase 3: Mark as disposed
                _disposed = true;
            }
        }

        public Task<long> GetTotalCapacityAsync(CancellationToken cancellationToken = default)
        {
            return _underlyingStorage.GetTotalCapacityAsync(cancellationToken);
        }

        public Task<long> GetAvailableFreeSpaceAsync(CancellationToken cancellationToken = default)
        {
            return _underlyingStorage.GetAvailableFreeSpaceAsync(cancellationToken);
        }

        public async Task CloseAllHandlesAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                // Phase 1: Clean up our crypto handles first
                CloseAllCryptoHandles();
            }
            finally
            {
                // Phase 2: Delegate close all to underlying storage
                await _underlyingStorage.CloseAllHandlesAsync(cancellationToken).ConfigureAwait(false);
            }
            
            // Note: Don't mark as disposed - storage still usable for new opens
        }

        public async Task ChownAsync(string path, int uid, int gid, CancellationToken cancellationToken = default)
        {
            string storedPath = await GetStoredEntryPathAsync(path, cancellationToken).ConfigureAwait(false);
            await _underlyingStorage.ChownAsync(storedPath, uid, gid, cancellationToken).ConfigureAwait(false);
        }

        public async Task SetTimesAsync(string path, DateTime accessTime, DateTime modifiedTime, CancellationToken cancellationToken = default)
        {
            string storedPath = await GetStoredEntryPathAsync(path, cancellationToken).ConfigureAwait(false);
            await _underlyingStorage.SetTimesAsync(storedPath, accessTime, modifiedTime, cancellationToken).ConfigureAwait(false);
        }

        public virtual async Task FlushAsync(string path, IntPtr fileHandle, CancellationToken cancellationToken = default)
        {
            // Flush the underlying storage handle so buffered ciphertext reaches the backend.
            var cryptoHandle = FindOpenUnderlyingHandle(fileHandle);
            if (cryptoHandle != null)
            {
                await _underlyingStorage.FlushAsync(cryptoHandle.PhysicalPath, cryptoHandle.UnderlyingHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        public virtual async Task FlushToDiskAsync(string path, IntPtr fileHandle, CancellationToken cancellationToken = default)
        {
            var cryptoHandle = FindOpenUnderlyingHandle(fileHandle);
            if (cryptoHandle != null)
            {
                await cryptoHandle.FlushEncryptingStreamAsync(cancellationToken).ConfigureAwait(false);
                await _underlyingStorage.FlushToDiskAsync(cryptoHandle.PhysicalPath, cryptoHandle.UnderlyingHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        private CryptoHandle? FindOpenUnderlyingHandle(IntPtr fileHandle)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptorStorageDecoratorBase));

            CryptoHandle? cryptoHandle;
            lock (_handlesLock)
            {
                _openHandles.TryGetValue(fileHandle, out cryptoHandle);
            }

            return cryptoHandle != null && cryptoHandle.UnderlyingHandle != IntPtr.Zero ? cryptoHandle : null;
        }

        /// <summary>
        /// Makes the file at least <paramref name="offset"/> + <paramref name="length"/> long, with zeros, unless
        /// <paramref name="mode"/> keeps the size. No space is reserved on the storage below, as its size for the content is
        /// not known before the content is encrypted: a later write can still fail because the storage is full.
        /// </summary>
        /// <exception cref="NotSupportedException">The mode asks for more than that, for example to punch a hole.</exception>
        public async Task FAllocateAsync(string path, IntPtr fileHandle, int mode, long offset, long length, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            if ((mode & ~AllocateKeepSize) != 0)
            {
                throw new NotSupportedException($"Files of a vault do not support the allocation mode {mode}.");
            }

            CryptoHandle cryptoHandle = GetCryptoHandle(fileHandle);
            if (mode != AllocateKeepSize)
            {
                await cryptoHandle.ExtendAsync(checked(offset + length), cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Sets the cleartext length of a file. Bytes past the old end read as zeros. Without a handle, the file is opened
        /// for this call.
        /// </summary>
        public async Task TruncateAsync(string path, IntPtr fileHandle, long size, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(size);
            if (fileHandle != IntPtr.Zero)
            {
                await GetCryptoHandle(fileHandle).SetLengthAsync(size, cancellationToken).ConfigureAwait(false);
                return;
            }

            IntPtr ownHandle = await OpenAsync(path, OpenFlags.ReadWrite, cancellationToken).ConfigureAwait(false);
            try
            {
                await GetCryptoHandle(ownHandle).SetLengthAsync(size, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Not cancelled, or the handle would stay open. Writes what the new length needs, so errors matter.
                await CloseAsync(ownHandle, CancellationToken.None).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Disposes the crypto streams of all open handles, which writes what they still hold. The storage below
        /// closes its own handles in bulk. If writing fails for some, the others are still disposed and the first
        /// error is thrown. A handle with a running call is waited for, but only after all others are closed.
        /// </summary>
        private void CloseAllCryptoHandles()
        {
            List<CryptoHandle> handlesToClose;
            
            // Get all handles and clear tracking immediately to maintain consistent state
            lock (_handlesLock)
            {
                handlesToClose = new List<CryptoHandle>(_openHandles.Values);
                _openHandles.Clear();
            }
            
            ExceptionDispatchInfo? firstError = null;
            foreach (var handle in handlesToClose.OrderBy(handle => handle.IsBusy))
            {
                try
                {
                    handle.Dispose();
                }
                catch (Exception ex)
                {
                    firstError ??= ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    handle.LeaveOpenFile();
                }
            }

            firstError?.Throw();
        }

        #endregion

        #region Abstract Methods - Format Specific

        /// <summary>Where the storage holds the content of a file, whether or not it exists.</summary>
        private protected abstract Task<string> GetStoredPathAsync(string virtualPath, CancellationToken cancellationToken);

        /// <summary>See <see cref="VaultManager.PrepareSiblingAsync"/>.</summary>
        internal abstract Task<string?> PrepareSiblingAsync(string storedPath, Func<string, string> newName, CancellationToken cancellationToken);

        /// <summary>See <see cref="VaultManager.PrepareSiblingDirectoryAsync"/>.</summary>
        /// <param name="storedFolder">The folder with the directory file.</param>
        /// <param name="newName">Gets the name of the directory and returns the other one.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        internal abstract Task<string?> PrepareSiblingDirectoryAsync(string storedFolder, Func<string, string> newName, CancellationToken cancellationToken);

        /// <summary>See <see cref="VaultManager.FindStoredFileAsync"/>.</summary>
        internal abstract Task<StoredFilePlace> FindStoredFileAsync(string virtualPath, CancellationToken cancellationToken);

        /// <summary>
        /// The file or folder in the storage that has the times and the owner of an entry of any kind. The default, the
        /// unchanged path, is what Cryptomator vaults have always used.
        /// </summary>
        /// <exception cref="FileNotFoundException">There is no such entry.</exception>
        private protected virtual Task<string> GetStoredEntryPathAsync(string virtualPath, CancellationToken cancellationToken)
            => Task.FromResult(virtualPath);

        /// <summary>The directory a virtual path is in, by the path rules of the format.</summary>
        private protected virtual string? ParentPathOf(string virtualPath) => Path.GetDirectoryName(virtualPath);

        /// <summary>Throws if no file can have this path. Called before a missing parent directory is created.</summary>
        private protected virtual void EnsureCanBeCreated(string virtualPath)
        {
        }

        // Directory operations - format specific
        public abstract Task CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);
        public abstract Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes a directory only if it is empty, like rmdir. Entries that a listing leaves out count as content, and so
        /// does a file that is being created in it at the same moment.
        /// </summary>
        /// <exception cref="UvfLib.Core.Api.DirectoryNotEmptyException">It is not empty. Nothing was deleted.</exception>
        /// <exception cref="DirectoryNotFoundException">There is no such directory.</exception>
        /// <exception cref="ArgumentException">The path is the root.</exception>
        /// <exception cref="IOException">It can't be checked, or the storage failed.</exception>
        public abstract Task DeleteEmptyDirectoryAsync(string path, CancellationToken cancellationToken = default);
        public abstract Task<bool> DirectoryExistsAsync(string directoryPath, CancellationToken cancellationToken = default);

        // File operations - format specific
        public abstract Task<bool> FileExistsAsync(string filePath, CancellationToken cancellationToken = default);
        public abstract Task DeleteAsync(string filePath, CancellationToken cancellationToken = default);
        public abstract Task<FileObject?> TryGetFileInfoAsync(string filePath, CancellationToken cancellationToken = default);

        public virtual async Task<FileObject> GetFileInfoAsync(string filePath, CancellationToken cancellationToken = default)
        {
            return await TryGetFileInfoAsync(filePath, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException($"File not found: {filePath}");
        }
        public abstract Task MoveAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken = default);

        // Enumeration operations - format specific
        public abstract Task<IEnumerable<FileObject>> ReadDirAsync(string directoryPath, bool readOnly = true, CancellationToken cancellationToken = default);

        #endregion

        #region IStreamStorage Implementation - Optimized Stream Access

        /// <summary>
        /// Gets the underlying IStorage instance that this stream storage wraps
        /// </summary>
        public IStorage UnderlyingStorage => _underlyingStorage;

        /// <summary>
        /// Opens a file for reading as a Stream - optimized to use internal crypto streams directly
        /// </summary>
        public virtual async Task<Stream> OpenReadAsync(string virtualPath, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptorStorageDecoratorBase));
            await CallerContext.LeaveAsync();
            
            try
            {
                // 1. Translate virtual path to physical path
                using StoredFileTarget target = await ReserveFileAsync(virtualPath, cancellationToken).ConfigureAwait(false);
                
                // 2. Open the underlying file and wrap its stream with decryption
                return await OpenStreamAsync(target, OpenFlags.ReadOnly, VaultFileUse.Read, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to open file '{virtualPath}' for reading: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Opens a file for writing as a Stream - optimized to use internal crypto streams directly
        /// </summary>
        public virtual async Task<Stream> OpenWriteAsync(string virtualPath, CancellationToken cancellationToken = default)
        {
            // Default to regular sequential encryption (better performance)
            return await OpenWriteAsync(virtualPath, requestRandomWrite: false, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Opens a file for writing as a Stream with choice of encryption mode
        /// </summary>
        /// <param name="virtualPath">Virtual path to the file</param>
        /// <param name="requestRandomWrite">If true, uses chunk-aware encryption for random write support (higher overhead). If false, uses regular sequential encryption (better performance)</param>
        /// <param name="cancellationToken">Cancellation token</param>
        public virtual async Task<Stream> OpenWriteAsync(string virtualPath, bool requestRandomWrite = false, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptorStorageDecoratorBase));
            await CallerContext.LeaveAsync();
            
            try
            {
                // 1. Ensure parent directory exists for the virtual path
                string? parentDir = ParentPathOf(virtualPath);
                // Normalize empty parent directory to root "/"
                if (string.IsNullOrEmpty(parentDir))
                {
                    parentDir = "/";
                }
                if (parentDir != "/" && !await DirectoryExistsAsync(parentDir, cancellationToken).ConfigureAwait(false))
                {
                    EnsureCanBeCreated(virtualPath);
                    await CreateDirectoryAsync(parentDir, cancellationToken).ConfigureAwait(false);
                }
                
                // 2. Translate virtual path to physical path
                using StoredFileTarget target = await PrepareFileCreationAsync(virtualPath, cancellationToken).ConfigureAwait(false);
                string physicalPath = target.Path;
                
                // 3. Ensure physical parent directory exists
                string? physicalParentDir = StoragePaths.DirectoryOf(physicalPath);
                if (!string.IsNullOrEmpty(physicalParentDir) && !await _underlyingStorage.DirectoryExistsAsync(physicalParentDir, cancellationToken).ConfigureAwait(false))
                {
                    await _underlyingStorage.CreateDirectoryAsync(physicalParentDir, cancellationToken).ConfigureAwait(false);
                }
                
                // 4. Open the underlying file and wrap its stream with encryption. The chunk-aware stream keeps an
                // existing file and needs read access to its header and chunks. The sequential stream replaces the
                // file, as File.Create does: leftover chunks of a longer old file would stay behind under a
                // different file key.
                bool physicalFileExists = await StoredFileExistsAsync(physicalPath, cancellationToken).ConfigureAwait(false);
                OpenFlags underlyingFlags = requestRandomWrite && physicalFileExists
                    ? OpenFlags.ReadWrite
                    : OpenFlags.Create | OpenFlags.WriteOnly | OpenFlags.Truncate;
                
                VaultFileUse use = requestRandomWrite ? VaultFileUse.WriteRandom : VaultFileUse.WriteSequential;
                return await OpenStreamAsync(target, underlyingFlags, use, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to open file '{virtualPath}' for writing: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Opens a file for both reading and writing as a Stream
        /// </summary>
        public virtual async Task<Stream> OpenReadWriteAsync(string virtualPath, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CryptorStorageDecoratorBase));
            await CallerContext.LeaveAsync();
            
            try
            {
                // 1. Translate virtual path to physical path
                using StoredFileTarget target = await ReserveFileAsync(virtualPath, cancellationToken).ConfigureAwait(false);
                
                // 2. Open the underlying file
                // Note: For read/write streams, we might need a more sophisticated wrapper
                // For now, return the decrypting stream (most common use case)
                return await OpenStreamAsync(target, OpenFlags.ReadWrite, VaultFileUse.Read, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to open file '{virtualPath}' for read/write: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Opens a file with specific flags as a Stream
        /// </summary>
        async Task<Stream> IStreamStorage.OpenAsync(string path, OpenFlags flags, CancellationToken cancellationToken)
        {
            // Extract access mode (first 2 bits)
            var accessMode = flags & OpenFlags.AccessMode;
            
            // Check if file should be created
            bool shouldCreate = (flags & OpenFlags.Create) != 0;
            bool shouldTruncate = (flags & OpenFlags.Truncate) != 0;
            bool isExclusive = (flags & OpenFlags.Exclusive) != 0;
            bool isAppend = (flags & OpenFlags.Append) != 0;

            // Validate flag combinations
            if (isExclusive && !shouldCreate)
            {
                throw new ArgumentException("Exclusive flag can only be used with Create flag", nameof(flags));
            }

            if (isAppend && shouldTruncate)
            {
                throw new ArgumentException("Append and Truncate flags cannot be used together", nameof(flags));
            }

            if (shouldTruncate && accessMode == OpenFlags.ReadOnly)
            {
                throw new ArgumentException("Truncate needs write access", nameof(flags));
            }

            // Check file existence
            bool fileExists = await FileExistsOrThrowAsync(path, cancellationToken).ConfigureAwait(false);

            // Handle Create + Exclusive combination
            if (shouldCreate && isExclusive && fileExists)
            {
                throw new IOException($"File already exists and Exclusive flag was specified: {path}");
            }

            // Handle Create flag - create file if it doesn't exist
            if (shouldCreate && !fileExists)
            {
                await CreateFileAsync(path, cancellationToken).ConfigureAwait(false);
            }

            // Handle case where file doesn't exist and Create flag is not set
            if (!fileExists && !shouldCreate)
            {
                throw new FileNotFoundException($"File not found and Create flag was not specified: {path}");
            }

            // Now open with the appropriate access mode. Only a truncating write-only open may use the sequential
            // stream, which replaces the file; every other write keeps the content, so it needs the chunk-aware one.
            bool replaces = accessMode == OpenFlags.WriteOnly && shouldTruncate;
            Stream stream = accessMode switch
            {
                OpenFlags.ReadOnly => await OpenReadAsync(path, cancellationToken).ConfigureAwait(false),
                OpenFlags.WriteOnly or OpenFlags.ReadWrite => await OpenWriteAsync(path, requestRandomWrite: !replaces, cancellationToken).ConfigureAwait(false),
                _ => throw new ArgumentException($"Invalid access mode: {accessMode}", nameof(flags))
            };

            try
            {
                // The sequential stream of a replacing open is empty already.
                if (shouldTruncate && !replaces)
                {
                    stream.SetLength(0);
                    stream.Position = 0;
                }

                if (isAppend && stream.CanSeek && stream.CanWrite)
                {
                    stream.Position = stream.Length;
                }

                return stream;
            }
            catch
            {
                // Nobody else has the stream; an open one would keep the file open.
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>Creates an empty file. If somebody else has created it meanwhile, its content stays.</summary>
        private protected virtual async Task CreateFileAsync(string virtualPath, CancellationToken cancellationToken)
        {
            await using Stream created = await OpenWriteAsync(virtualPath, requestRandomWrite: true, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads all bytes from a file - convenience method
        /// </summary>
        public virtual async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
        {
            using var stream = await OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
            using var memoryStream = new MemoryStream();
            await stream.CopyToAsync(memoryStream, cancellationToken).ConfigureAwait(false);
            return memoryStream.ToArray();
        }

        /// <summary>
        /// Writes all bytes to a file - convenience method
        /// </summary>
        public virtual async Task WriteAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default)
        {
            using var stream = await OpenWriteAsync(path, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(data, 0, data.Length, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads all text from a file with optional encoding - convenience method
        /// </summary>
        public virtual async Task<string> ReadAllTextAsync(string path, Encoding? encoding = null, CancellationToken cancellationToken = default)
        {
            encoding ??= Encoding.UTF8;
            using var stream = await OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream, encoding);
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Writes all text to a file with optional encoding - convenience method
        /// </summary>
        public virtual async Task WriteAllTextAsync(string path, string content, Encoding? encoding = null, CancellationToken cancellationToken = default)
        {
            encoding ??= Encoding.UTF8;
            using var stream = await OpenWriteAsync(path, cancellationToken).ConfigureAwait(false);
            using var writer = new StreamWriter(stream, encoding);
            await writer.WriteAsync(content).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads all lines from a text file - convenience method
        /// </summary>
        public virtual async Task<string[]> ReadAllLinesAsync(string path, Encoding? encoding = null, CancellationToken cancellationToken = default)
        {
            encoding ??= Encoding.UTF8;
            using var stream = await OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream, encoding);
            var lines = new List<string>();
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                lines.Add(line);
            }
            return lines.ToArray();
        }

        /// <summary>
        /// Writes all lines to a text file - convenience method
        /// </summary>
        public virtual async Task WriteAllLinesAsync(string path, IEnumerable<string> lines, Encoding? encoding = null, CancellationToken cancellationToken = default)
        {
            encoding ??= Encoding.UTF8;
            using var stream = await OpenWriteAsync(path, cancellationToken).ConfigureAwait(false);
            using var writer = new StreamWriter(stream, encoding);
            foreach (var line in lines)
            {
                await writer.WriteLineAsync(line).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Appends text to a file - convenience method
        /// </summary>
        public virtual async Task AppendAllTextAsync(string path, string content, Encoding? encoding = null, CancellationToken cancellationToken = default)
        {
            // For encrypted files, we need to read existing content, append, and rewrite
            // This is not as efficient as regular file append, but necessary for encryption
            string existingContent = "";
            if (await FileExistsOrThrowAsync(path).ConfigureAwait(false))
            {
                existingContent = await ReadAllTextAsync(path, encoding, cancellationToken).ConfigureAwait(false);
            }
            await WriteAllTextAsync(path, existingContent + content, encoding, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Copies data from one stream to another through the storage system - convenience method
        /// </summary>
        public virtual async Task CopyFromStreamAsync(string destinationPath, Stream sourceStream, CancellationToken cancellationToken = default)
        {
            using var destinationStream = await OpenWriteAsync(destinationPath, cancellationToken).ConfigureAwait(false);
            await sourceStream.CopyToAsync(destinationStream, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Copies a file to a stream - convenience method
        /// </summary>
        public virtual async Task CopyToStreamAsync(string sourcePath, Stream destinationStream, CancellationToken cancellationToken = default)
        {
            using var sourceStream = await OpenReadAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            await sourceStream.CopyToAsync(destinationStream, cancellationToken).ConfigureAwait(false);
        }

        // Delegate methods - pass through to underlying IStorage (no translation needed)
        // These methods already exist as abstract methods, so we implement them as explicit interface members
        // to avoid conflicts while still delegating to the abstract implementations

        Task<bool> IStreamStorage.FileExistsAsync(string filePath, CancellationToken cancellationToken) 
            => FileExistsAsync(filePath, cancellationToken);

        Task<bool> IStreamStorage.DirectoryExistsAsync(string directoryPath, CancellationToken cancellationToken) 
            => DirectoryExistsAsync(directoryPath, cancellationToken);

        Task IStreamStorage.CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken) 
            => CreateDirectoryAsync(directoryPath, cancellationToken);

        Task IStreamStorage.DeleteAsync(string filePath, CancellationToken cancellationToken) 
            => DeleteAsync(filePath, cancellationToken);

        Task IStreamStorage.DeleteDirectoryAsync(string directoryPath, CancellationToken cancellationToken) 
            => DeleteDirectoryAsync(directoryPath, cancellationToken);

        Task IStreamStorage.MoveAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken) 
            => MoveAsync(sourceFilePath, destinationFilePath, overwrite, cancellationToken);

        Task<IEnumerable<FileObject>> IStreamStorage.ReadDirAsync(string directoryPath, bool readOnly, CancellationToken cancellationToken) 
            => ReadDirAsync(directoryPath, readOnly, cancellationToken);

        Task<FileObject> IStreamStorage.GetFileInfoAsync(string filePath, CancellationToken cancellationToken) 
            => GetFileInfoAsync(filePath, cancellationToken);

        Task IStreamStorage.ChownAsync(string path, int uid, int gid, CancellationToken cancellationToken) 
            => ChownAsync(path, uid, gid, cancellationToken);

        Task IStreamStorage.SetTimesAsync(string path, DateTime accessTime, DateTime modifiedTime, CancellationToken cancellationToken) 
            => SetTimesAsync(path, accessTime, modifiedTime, cancellationToken);

        Task<bool> IStreamStorage.TestReadAsync(CancellationToken cancellationToken) 
            => TestReadAsync(cancellationToken);

        Task<bool> IStreamStorage.TestWriteAsync(CancellationToken cancellationToken) 
            => TestWriteAsync(cancellationToken);

        Task<long> IStreamStorage.GetTotalCapacityAsync(CancellationToken cancellationToken) 
            => GetTotalCapacityAsync(cancellationToken);

        Task<long> IStreamStorage.GetAvailableFreeSpaceAsync(CancellationToken cancellationToken) 
            => GetAvailableFreeSpaceAsync(cancellationToken);

        #endregion

        #region Helper Methods

        /// <summary>
        /// Checks that a directory may be moved to <paramref name="destinationPath"/>, with the rules of a POSIX rename:
        /// not into itself, not over a file, and over an existing directory only when that one is empty (it is
        /// removed). Returns false when both paths are the same, as there is nothing to move.
        /// </summary>
        /// <param name="source">The normalized path of the directory.</param>
        /// <param name="destination">The normalized path it is moved to.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        protected async Task<bool> PrepareDirectoryMoveAsync(string source, string destination, CancellationToken cancellationToken)
        {
            if (string.Equals(source, destination, StringComparison.Ordinal))
            {
                return false;
            }

            if (destination.StartsWith(source + "/", StringComparison.Ordinal))
            {
                throw new IOException($"Cannot move directory '{source}' into itself");
            }

            await ClearDirectoryMoveDestinationAsync(destination, cancellationToken).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Whether the file exists, for callers that create or replace it if not. A format whose
        /// <see cref="FileExistsAsync"/> also says no after an error must throw here.
        /// </summary>
        protected virtual Task<bool> FileExistsOrThrowAsync(string path, CancellationToken cancellationToken = default)
            => FileExistsAsync(path, cancellationToken);

        /// <summary>
        /// Whether the encrypted file exists in the storage below. If not, it is created or replaced, so a format may
        /// use a check here that throws after an error.
        /// </summary>
        protected virtual Task<bool> StoredFileExistsAsync(string physicalPath, CancellationToken cancellationToken)
            => _underlyingStorage.FileExistsAsync(physicalPath, cancellationToken);

        /// <summary>Removes an empty directory that a moved one replaces, and throws when something else is there.</summary>
        private async Task ClearDirectoryMoveDestinationAsync(string destination, CancellationToken cancellationToken)
        {
            if (await FileExistsAsync(destination, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"Cannot replace file '{destination}' with a directory");
            }

            if (await DirectoryExistsAsync(destination, cancellationToken).ConfigureAwait(false))
            {
                await DeleteEmptyMoveDestinationAsync(destination, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Removes a directory that a moved one replaces, if it is empty.</summary>
        /// <exception cref="UvfLib.Core.Api.DirectoryNotEmptyException">It is not empty.</exception>
        private protected virtual async Task DeleteEmptyMoveDestinationAsync(string directoryPath, CancellationToken cancellationToken)
        {
            await EnsureEmptyAsync(directoryPath, cancellationToken).ConfigureAwait(false);
            await DeleteDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
        }

        private protected async Task EnsureEmptyAsync(string directoryPath, CancellationToken cancellationToken)
        {
            if ((await ReadDirAsync(directoryPath, readOnly: true, cancellationToken).ConfigureAwait(false)).Any())
            {
                throw new UvfLib.Core.Api.DirectoryNotEmptyException("The destination directory is not empty.");
            }
        }

        /// <summary>
        /// Opens a reserved file of the storage below as a stream of its cleartext. Disposing the stream closes the file.
        /// </summary>
        private protected async Task<Stream> OpenStreamAsync(StoredFileTarget target, OpenFlags flags, VaultFileUse use, CancellationToken cancellationToken)
            => new VaultFileStream(await OpenReservedFileAsync(target, flags, use, cancellationToken).ConfigureAwait(false), use);

        /// <summary>
        /// Opens a reserved file and its crypto streams. If that fails, e.g. because the file is truncated, the underlying
        /// handle is closed: nobody else knows it, and the file must stay deletable.
        /// </summary>
        private async Task<VaultFileAccess> OpenReservedFileAsync(StoredFileTarget target, OpenFlags flags, VaultFileUse use, CancellationToken cancellationToken)
        {
            OpenedFile file = await _underlyingFiles.OpenAsync(target.Path, flags, target.File, cancellationToken).ConfigureAwait(false);
            var access = new VaultFileAccess(_vault, file, _underlyingFiles.Guard);
            try
            {
                bool canBeNew = use == VaultFileUse.OnDemand
                    && (flags & (OpenFlags.Create | OpenFlags.Truncate)) != 0
                    && (flags & OpenFlags.AccessMode) != OpenFlags.ReadOnly;
                await CallMode.Async(cancellationToken)
                    .RunAsync(() => access.CompleteOpening(use, canBeNew, cancellationToken)).ConfigureAwait(false);
                return access;
            }
            catch (Exception error)
            {
                access.CancelOpening();
                await CloseAfterFailure.RunAsync(() => file.CloseAsync(CancellationToken.None), error).ConfigureAwait(false);
                throw;
            }
        }

        private CryptoHandle GetCryptoHandle(IntPtr fileHandle)
        {
            if (fileHandle == IntPtr.Zero)
                throw new ArgumentException("Invalid file handle", nameof(fileHandle));

            lock (_handlesLock)
            {
                if (_openHandles.TryGetValue(fileHandle, out var cryptoHandle))
                {
                    return cryptoHandle;
                }
            }

            throw new ArgumentException("File handle not found", nameof(fileHandle));
        }

        #endregion

        #region Disposal

        public virtual void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                GC.SuppressFinalize(this);
                CloseAllCryptoHandles();
            }
        }

        #endregion


    }
} 