using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;
using UvfLib.Master.PathTranslators;
using UvfLib.Vault;
using Microsoft.Extensions.Logging;
using System.IO;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// UVF Storage Decorator - implements IStorage for UVF vault operations.
    /// 
    /// UVF vault structure (simpler than Cryptomator):
    /// - Reference directories: contain dir.uvf files with encrypted metadata
    /// - Content directories: calculated from DirId, contain actual encrypted files
    /// - Encrypted files: stored with encrypted names (no .uvf extension for files)
    /// - Directory metadata: dir.uvf files contain encrypted DirectoryMetadata
    /// </summary>
    public class UvfStorageDecorator : CryptorStorageDecoratorBase
    {
        private readonly UvfPathTranslator _uvfTranslator;
        private readonly Microsoft.Extensions.Logging.ILogger? _logger;
        private readonly bool _encryptFilenames;
        private readonly UvfEntryInspector _inspector;

        // Looking for an existing entry and creating the new one belong together.
        private readonly SemaphoreSlim _creation = new(1, 1);

        public UvfStorageDecorator(
            IStorage underlyingStorage, 
            VaultHandler vault, 
            bool encryptFilenames = true,  // UVF encrypts filenames by default for security
            string? vaultBasePath = null,
            ILogger? logger = null)
            : base(underlyingStorage, vault, 
                   new UvfPathTranslator(vault, underlyingStorage, vaultBasePath ?? underlyingStorage.BaseFolderOrContainer, encryptFilenames),
                   vaultBasePath ?? underlyingStorage.BaseFolderOrContainer)
        {
            // Validate that this is for UVF format (not Cryptomator)
            if (_vault.IsCryptomatorV8())
            {
                throw new ArgumentException("VaultHandler must be configured for UVF format, not Cryptomator V8", nameof(vault));
            }
            
            _uvfTranslator = (UvfPathTranslator)_pathTranslator;
            _logger = logger;
            _encryptFilenames = encryptFilenames;
            _inspector = new UvfEntryInspector(underlyingStorage, vault);
        }

        #region Directory Operations

        /// <summary>
        /// Creates UVF directory structure:
        /// 1. Reference directory with encrypted name in parent
        /// 2. dir.uvf file containing encrypted metadata
        /// 3. Content directory calculated from DirId
        /// An existing directory keeps its ID and its content. Only a missing content directory is restored, as it is
        /// after an interrupted deletion.
        /// </summary>
        /// <exception cref="IOException">
        /// A file or symlink has the name, or it is unclear what is there. Nothing was written then.
        /// </exception>
        public override async Task CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            try
            {
                // Handle root directory - it should already exist
                if (string.IsNullOrEmpty(directoryPath) || directoryPath == "/")
                {
                    string rootDirectory = Path.Combine(_vaultBasePath, _vault.GetRootDirectoryPath());
                    if (!await _underlyingStorage.DirectoryExistsAsync(rootDirectory, cancellationToken))
                    {
                        await Common.StorageDirectory.CreateWithParentsAsync(_underlyingStorage, rootDirectory, cancellationToken);
                    }
                    return;
                }

                // Additional safety check - if Path.GetFileName returns empty, treat as root
                string dirName = Path.GetFileName(directoryPath);
                if (string.IsNullOrEmpty(dirName))
                {
                    // This is effectively the root directory
                    string rootDirectory = Path.Combine(_vaultBasePath, _vault.GetRootDirectoryPath());
                    if (!await _underlyingStorage.DirectoryExistsAsync(rootDirectory, cancellationToken))
                    {
                        await Common.StorageDirectory.CreateWithParentsAsync(_underlyingStorage, rootDirectory, cancellationToken);
                    }
                    return;
                }

                await _creation.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    UvfEntryLocation location = await LocateEntryAsync(directoryPath).ConfigureAwait(false);
                    UvfEntry existing = await _inspector.FindAsync(location, cancellationToken).ConfigureAwait(false);
                    if (existing.Metadata is not null)
                    {
                        await RestoreContentDirectoryAsync(existing.Metadata, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    EnsureFree(existing.Kind, location);
                    await CreateDirectoryEntryAsync(location.ReferenceFolder, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _creation.Release();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error creating UVF directory");
                throw new IOException($"Failed to create directory '{directoryPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// The dir.uvf in the reference folder makes the directory exist, so it comes last: an interrupted creation
        /// can be repeated, and never leaves a directory without content directory.
        /// </summary>
        private async Task CreateDirectoryEntryAsync(string referenceDirectory, CancellationToken cancellationToken)
        {
            var metadata = _vault.CreateNewDirectoryMetadata();

            await CreateContentDirectoryAsync(metadata, cancellationToken).ConfigureAwait(false);

            await _underlyingStorage.CreateDirectoryAsync(referenceDirectory, cancellationToken).ConfigureAwait(false);
            string dirUvfPath = Path.Combine(referenceDirectory, _vault.GetDirectoryMetadataFilename());
            await Common.StorageFileContent.WriteNewAsync(
                _underlyingStorage, dirUvfPath, _vault.EncryptDirectoryMetadata(metadata), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// The dir.uvf in the content directory allows recovery if the parent directory is lost. It holds the same
        /// directory ID as the one in the reference folder, but is encrypted on its own.
        /// </summary>
        private async Task CreateContentDirectoryAsync(DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string contentDirectory = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(metadata));
            await Common.StorageDirectory.CreateWithParentsAsync(_underlyingStorage, contentDirectory, cancellationToken).ConfigureAwait(false);
            await Common.StorageFileContent.WriteNewAsync(
                _underlyingStorage,
                Path.Combine(contentDirectory, _vault.GetDirectoryMetadataFilename()),
                _vault.EncryptDirectoryMetadata(metadata),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The dir.uvf in it is written last, so it also tells whether an earlier attempt was completed.</summary>
        private async Task RestoreContentDirectoryAsync(DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string copy = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(metadata), _vault.GetDirectoryMetadataFilename());
            if (!await _inspector.ExistsAsync(copy, cancellationToken).ConfigureAwait(false))
            {
                await CreateContentDirectoryAsync(metadata, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Where an entry other than the root is stored, if it exists.</summary>
        /// <exception cref="DirectoryNotFoundException">The parent directory does not exist.</exception>
        private async Task<UvfEntryLocation> LocateEntryAsync(string virtualPath)
        {
            string normalized = PathNormalizer.NormalizeVirtualPath(virtualPath);
            string referenceFolder;
            try
            {
                referenceFolder = await GetReferenceDirectoryPathAsync(normalized).ConfigureAwait(false);
            }
            catch (FileNotFoundException ex)
            {
                throw new DirectoryNotFoundException(ex.Message, ex);
            }

            if (!_encryptFilenames)
            {
                var pathResult = await _uvfTranslator.TranslateToStoragePathAsync(normalized).ConfigureAwait(false);
                return new UvfEntryLocation(pathResult.StoragePath, referenceFolder);
            }

            string fileName = _uvfTranslator.GetStoredName(normalized, Path.GetFileName(referenceFolder));
            return new UvfEntryLocation(Path.Combine(Path.GetDirectoryName(referenceFolder)!, fileName), referenceFolder);
        }

        /// <summary>What is stored under the name of a virtual path other than the root. Errors are thrown.</summary>
        private async Task<UvfEntry> FindEntryAsync(string virtualPath, CancellationToken cancellationToken)
        {
            UvfEntryLocation location = await LocateEntryAsync(virtualPath).ConfigureAwait(false);
            return await _inspector.FindAsync(location, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>A new entry may take an unused name, or the folder an interrupted creation left behind.</summary>
        private static void EnsureFree(UvfEntryKind existing, UvfEntryLocation? newFolder = null)
        {
            if (existing is not (UvfEntryKind.None or UvfEntryKind.Leftover))
            {
                throw new IOException($"The name is already in use ({existing}).");
            }

            if (newFolder is { CanBeFolder: false })
            {
                throw new PathTooLongException("The encrypted name is too long for a folder.");
            }
        }

        /// <summary>
        /// Deletes UVF directory structure:
        /// 1. Delete all files in content directory
        /// 2. Delete content directory
        /// 3. Delete dir.uvf file
        /// 4. Delete reference directory
        /// </summary>
        public override async Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken = default)
        {
            try
            {
                // Handle root directory - cannot delete
                if (string.IsNullOrEmpty(path) || path == "/")
                {
                    throw new ArgumentException("Cannot delete root directory", nameof(path));
                }

                // Get directory metadata
                var dirMetadata = await GetDirectoryMetadataAsync(path);
                
                // Get content directory path
                string contentDirectory = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(dirMetadata));
                
                // Delete content directory and all its contents
                if (await _underlyingStorage.DirectoryExistsAsync(contentDirectory, cancellationToken))
                {
                    await _underlyingFiles.DeleteDirectoryAsync(contentDirectory, cancellationToken);
                }
                
                // Get reference directory path
                string referenceDirectory = await GetReferenceDirectoryPathAsync(path);
                
                // Delete reference directory and its contents (including dir.uvf)
                if (await _underlyingStorage.DirectoryExistsAsync(referenceDirectory, cancellationToken))
                {
                    await _underlyingStorage.DeleteDirectoryAsync(referenceDirectory, cancellationToken);
                }

            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error deleting UVF directory");
                throw new IOException($"Failed to delete directory '{path}': {ex.Message}", ex);
            }
        }

        public override async Task<bool> DirectoryExistsAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            try
            {
                // Handle root directory - it should always exist if vault is initialized
                if (string.IsNullOrEmpty(directoryPath) || directoryPath == "/")
                {
                    string rootDirectory = Path.Combine(_vaultBasePath, _vault.GetRootDirectoryPath());
                    return await _underlyingStorage.DirectoryExistsAsync(rootDirectory, cancellationToken);
                }

                if (_encryptFilenames)
                {
                    // Encrypted mode: use path translator and check reference directory structure
                    var pathResult = await _uvfTranslator.TranslateToStoragePathAsync(directoryPath);
                    string referenceDirectory = pathResult.StoragePath;
                    
                    // Check if reference directory exists
                    if (!await _underlyingStorage.DirectoryExistsAsync(referenceDirectory, cancellationToken))
                    {
                        return false;
                    }
                    
                    // Check if dir.uvf file exists in the reference directory
                    string dirUvfPath = Path.Combine(referenceDirectory, _vault.GetDirectoryMetadataFilename());
                    if (!await _underlyingStorage.FileExistsAsync(dirUvfPath, cancellationToken))
                    {
                        return false;
                    }
                    
                    // Optionally verify that the content directory also exists
                    try
                    {
                        var directoryMetadata = await LoadDirectoryMetadataFromDirUvfAsync(referenceDirectory, cancellationToken);
                        string contentDirectory = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(directoryMetadata));
                        return await _underlyingStorage.DirectoryExistsAsync(contentDirectory, cancellationToken);
                    }
                    catch
                    {
                        // If we can't load the directory metadata, the directory is invalid
                        return false;
                    }
                }
                else
                {
                    // Simple mode: directories exist directly in the vault content structure
                    try
                    {
                        var directoryMetadata = await GetDirectoryMetadataAsync(directoryPath);
                        string contentDirectory = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(directoryMetadata));
                        return await _underlyingStorage.DirectoryExistsAsync(contentDirectory, cancellationToken);
                    }
                    catch
                    {
                        // If we can't get directory metadata, the directory doesn't exist
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Error checking directory existence");
                return false;
            }
        }

        public override async Task<IEnumerable<FileObject>> ReadDirAsync(string directoryPath, bool readOnly = true, CancellationToken cancellationToken = default)
        {
            return await ReadDirInternalAsync(directoryPath, readOnly, cancellationToken);
        }

        #endregion

        #region File Operations

        public override async Task<bool> FileExistsAsync(string filePath, CancellationToken cancellationToken = default)
        {
            try
            {
                // Handle empty or root path - files can't exist at root level
                if (string.IsNullOrEmpty(filePath) || filePath == "/")
                {
                    return false;
                }

                // Translate the virtual file path to the physical encrypted file path
                var pathResult = await _uvfTranslator.TranslateToStoragePathAsync(filePath);
                string encryptedFilePath = pathResult.StoragePath;
                
                // Check if the encrypted file exists in the content directory
                return await _underlyingStorage.FileExistsAsync(encryptedFilePath, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Error checking file existence");
                return false;
            }
        }

        /// <inheritdoc/>
        protected override async Task<bool> FileExistsOrThrowAsync(string path, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(path) || path == "/")
            {
                return false;
            }

            try
            {
                return await StoredFileExistsAtAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidNameException)
            {
                return false; // no entry can have the name
            }
            catch (Exception ex) when (ex is not (IOException or OperationCanceledException))
            {
                throw new IOException("Cannot find out whether the file exists.", ex);
            }
        }

        private async Task<bool> StoredFileExistsAtAsync(string path, CancellationToken cancellationToken)
        {
            string storagePath;
            try
            {
                storagePath = (await _uvfTranslator.TranslateToStoragePathAsync(path).ConfigureAwait(false)).StoragePath;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                await EnsureMissingAsync(GetParentPath(path), cancellationToken).ConfigureAwait(false);
                EnsureFileNameFits(path);
                return false;
            }

            return await _inspector.IsFileAsync(storagePath, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Confirms that a directory which was not found is not there, so that a moment in which the storage did not
        /// show it is not taken for "the file does not exist".
        /// </summary>
        private async Task EnsureMissingAsync(string directoryPath, CancellationToken cancellationToken)
        {
            if (directoryPath == PathNormalizer.VirtualRoot)
            {
                return;
            }

            UvfEntry entry;
            try
            {
                entry = await FindEntryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException)
            {
                await EnsureMissingAsync(GetParentPath(directoryPath), cancellationToken).ConfigureAwait(false);
                return;
            }

            if (entry.Kind == UvfEntryKind.Directory)
            {
                throw new IOException("The storage did not find a parent directory that exists.");
            }
        }

        /// <summary>For a file in a new directory, so that the directory is not created in vain.</summary>
        private void EnsureFileNameFits(string path)
        {
            string normalized = PathNormalizer.NormalizeVirtualPath(path);
            string name = Path.GetFileName(normalized);

            // The length of an encrypted name does not depend on the directory.
            string stored = _encryptFilenames
                ? _uvfTranslator.GetStoredName(normalized, _vault.EncryptFilename(name, _vault.GetRootDirectoryMetadata()))
                : name + _uvfTranslator.GetEncryptedFileExtension();
            if (!UvfEntryLocation.IsStorableName(stored))
            {
                throw new PathTooLongException("The encrypted name is too long for a file.");
            }
        }

        private static string GetParentPath(string virtualPath)
            => PathNormalizer.NormalizeVirtualPath(Path.GetDirectoryName(PathNormalizer.NormalizeVirtualPath(virtualPath)) ?? string.Empty);

        /// <inheritdoc/>
        protected override Task<bool> StoredFileExistsAsync(string physicalPath, CancellationToken cancellationToken)
            => _inspector.IsFileAsync(physicalPath, cancellationToken);

        public override async Task DeleteAsync(string filePath, CancellationToken cancellationToken = default)
        {
            try
            {
                // Handle empty or root path - can't delete at root level
                if (string.IsNullOrEmpty(filePath) || filePath == "/")
                {
                    throw new ArgumentException("Cannot delete root directory or empty path", nameof(filePath));
                }

                // Translate the virtual file path to the physical encrypted file path
                var pathResult = await _uvfTranslator.TranslateToStoragePathAsync(filePath);
                string encryptedFilePath = pathResult.StoragePath;
                
                // Verify the file exists before attempting deletion
                if (!await _underlyingStorage.FileExistsAsync(encryptedFilePath, cancellationToken))
                {
                    throw new FileNotFoundException($"File not found: {filePath}");
                }
                
                // Delete the encrypted file
                await _underlyingFiles.DeleteAsync(encryptedFilePath, cancellationToken);
                
            }
            catch (Exception ex) when (!(ex is FileNotFoundException || ex is ArgumentException))
            {
                _logger?.LogError(ex, "Error deleting UVF file");
                throw new IOException($"Failed to delete file '{filePath}': {ex.Message}", ex);
            }
        }

        public override async Task<FileObject?> TryGetFileInfoAsync(string filePath, CancellationToken cancellationToken = default)
        {
            try
            {
                // Reported the way a listing does, whatever form the caller uses.
                filePath = UvfName.Normalize(filePath ?? string.Empty);

                // Directories (incl. root) must report as a directory — the rest of this method is
                // file-oriented and would otherwise treat a directory as a missing file.
                if (string.IsNullOrEmpty(filePath) || filePath == "/" || await DirectoryExistsAsync(filePath, cancellationToken))
                {
                    string dirPath = string.IsNullOrEmpty(filePath) ? "/" : filePath.Replace('\\', '/');
                    return new FileObject(dirPath)
                    {
                        IsDirectory = true,
                        Filename = dirPath == "/" ? "/" : Path.GetFileName(dirPath),
                        RealPath = dirPath,
                        VirtualPath = dirPath,
                        Size = 0,
                        SC = this
                    };
                }

                // Translate the virtual file path to the physical encrypted file path
                var pathResult = await _uvfTranslator.TranslateToStoragePathAsync(filePath);
                string encryptedFilePath = pathResult.StoragePath;

                var encryptedFileInfo = await _underlyingStorage.TryGetFileInfoAsync(encryptedFilePath, cancellationToken).ConfigureAwait(false);
                if (encryptedFileInfo is null)
                {
                    return null;
                }
                
                // Calculate the decrypted size using VaultHandler
                long decryptedSize = _vault.CalculateExpectedDecryptedSize(encryptedFileInfo.Size);
                
                // Create virtual file object with decrypted information
                var virtualFileInfo = new FileObject(filePath.Replace('\\', '/'))
                {
                    IsDirectory = false,
                    Filename = Path.GetFileName(filePath),
                    RealPath = filePath.Replace('\\', '/'),
                    VirtualPath = filePath.Replace('\\', '/'),
                    Size = decryptedSize,
                    CreationTime = encryptedFileInfo.CreationTime,
                    LastModified = encryptedFileInfo.LastModified,
                    LastAccessTime = encryptedFileInfo.LastAccessTime,
                    SC = this
                };

                
                return virtualFileInfo;
            }
            // A missing parent directory surfaces from path translation. It is still "not found", which a FUSE
            // caller must map to ENOENT, not EIO. So is a name that no entry can have.
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidNameException)
            {
                return null;
            }
            catch (Exception ex) when (!(ex is ArgumentException))
            {
                _logger?.LogError(ex, "Error getting UVF file info");
                throw new IOException($"Failed to get file info for '{filePath}': {ex.Message}", ex);
            }
        }

        public override async Task MoveAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken = default)
        {
            try
            {
                // Validate input paths
                if (string.IsNullOrEmpty(sourceFilePath) || sourceFilePath == "/")
                {
                    throw new ArgumentException("Cannot move root directory or empty source path", nameof(sourceFilePath));
                }
                
                if (string.IsNullOrEmpty(destinationFilePath) || destinationFilePath == "/")
                {
                    throw new ArgumentException("Cannot move to root directory or empty destination path", nameof(destinationFilePath));
                }

                // Compared below as paths, where two forms of the same name must not look like two entries.
                sourceFilePath = PathNormalizer.NormalizeVirtualPath(UvfName.Normalize(sourceFilePath));
                destinationFilePath = PathNormalizer.NormalizeVirtualPath(UvfName.Normalize(destinationFilePath));

                // Check if source exists (could be file or directory)
                bool sourceIsFile = await FileExistsAsync(sourceFilePath, cancellationToken);
                bool sourceIsDirectory = !sourceIsFile && await DirectoryExistsAsync(sourceFilePath, cancellationToken);
                
                if (!sourceIsFile && !sourceIsDirectory)
                {
                    throw new FileNotFoundException($"Source not found: {sourceFilePath}");
                }

                // Check if destination already exists
                UvfEntryKind existing = (await FindEntryAsync(destinationFilePath, cancellationToken)).Kind;
                
                if (existing is not (UvfEntryKind.None or UvfEntryKind.Leftover) && !overwrite)
                {
                    throw new IOException($"Destination already exists and overwrite is false: {destinationFilePath}");
                }

                if (string.Equals(sourceFilePath, destinationFilePath, StringComparison.Ordinal))
                {
                    return;
                }

                if (sourceIsFile)
                {
                    // Moving a file
                    if (existing is not (UvfEntryKind.None or UvfEntryKind.File))
                    {
                        throw new IOException($"Cannot replace '{destinationFilePath}' ({existing}) with a file");
                    }

                    await MoveFileAsync(sourceFilePath, destinationFilePath, overwrite, cancellationToken);
                }
                else
                {
                    // Moving a directory - complex for UVF due to the 2-component structure
                    await MoveDirectoryAsync(sourceFilePath, destinationFilePath, overwrite, cancellationToken);
                }
                
            }
            catch (Exception ex) when (!(ex is ArgumentException || ex is FileNotFoundException || ex is IOException))
            {
                _logger?.LogError(ex, "Error moving UVF item");
                throw new IOException($"Failed to move '{sourceFilePath}' to '{destinationFilePath}': {ex.Message}", ex);
            }
        }

        private async Task MoveFileAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken)
        {
            // Translate both paths to encrypted storage paths
            var sourcePathResult = await _uvfTranslator.TranslateToStoragePathAsync(sourceFilePath);
            var destPathResult = await _uvfTranslator.TranslateToStoragePathAsync(destinationFilePath);
            
            string sourceEncryptedPath = sourcePathResult.StoragePath;
            string destEncryptedPath = destPathResult.StoragePath;
            
            // Use underlying storage to move the encrypted file
            await _underlyingFiles.MoveAsync(sourceEncryptedPath, destEncryptedPath, overwrite, cancellationToken);
        }

        private async Task MoveDirectoryAsync(string sourceDirectoryPath, string destinationDirectoryPath, bool overwrite, CancellationToken cancellationToken)
        {
            // A UVF directory is a reference folder (named after its encrypted name, holding dir.uvf) in the parent's
            // content directory, plus a content directory derived from its id. Only the reference folder depends on
            // the name and parent, so only it moves; the content stays where it is.
            if (!await PrepareDirectoryMoveAsync(sourceDirectoryPath, destinationDirectoryPath, cancellationToken))
            {
                return;
            }

            string sourceReference = await GetReferenceDirectoryPathAsync(sourceDirectoryPath);
            string destinationReference = await GetReferenceDirectoryPathAsync(destinationDirectoryPath);
            await ReferenceDirectoryMover.MoveAsync(
                _underlyingStorage, sourceReference, destinationReference, NoDiscardedEntries, cancellationToken);
        }

        /// <summary>
        /// Looks at the stored content itself: a listing of the vault leaves out entries it cannot read, and they
        /// would be deleted with the directory.
        /// </summary>
        protected override async Task ClearDirectoryMoveDestinationAsync(string destination, CancellationToken cancellationToken)
        {
            UvfEntryLocation location = await LocateEntryAsync(destination).ConfigureAwait(false);
            UvfEntry existing = await _inspector.FindAsync(location, cancellationToken).ConfigureAwait(false);
            if (existing.Metadata is null)
            {
                EnsureFree(existing.Kind, location);
                return;
            }

            string contentDirectory = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(existing.Metadata));
            var entries = await _underlyingStorage.ReadDirAsync(contentDirectory, readOnly: true, cancellationToken).ConfigureAwait(false);
            if (entries.Any(entry => Path.GetFileName(entry.Filename) != _vault.GetDirectoryMetadataFilename()))
            {
                throw new IOException($"Destination directory is not empty: {destination}");
            }

            await DeleteDirectoryAsync(destination, cancellationToken).ConfigureAwait(false);
        }

        private static readonly IReadOnlySet<string> NoDiscardedEntries = new HashSet<string>();

        /// <summary>
        /// The reference folder of a directory: its (encrypted) name inside the parent's content directory, as
        /// <see cref="CreateDirectoryAsync"/> lays it out.
        /// </summary>
        private async Task<string> GetReferenceDirectoryPathAsync(string virtualPath)
        {
            string normalized = PathNormalizer.NormalizeVirtualPath(virtualPath);
            string parentPath = GetParentPath(normalized);
            string name = Path.GetFileName(normalized);
            var parentMetadata = await GetDirectoryMetadataAsync(parentPath);
            string referenceName = _encryptFilenames ? _vault.EncryptFilename(name, parentMetadata) : name;
            string parentContentDirectory = parentPath == "/"
                ? Path.Combine(_vaultBasePath, _vault.GetRootDirectoryPath())
                : Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(parentMetadata));
            return Path.Combine(parentContentDirectory, referenceName);
        }

        #endregion

        #region Directory Enumeration

        private async Task<IEnumerable<FileObject>> ReadDirInternalAsync(string realPath, bool readOnly = true, CancellationToken cancellationToken = default)
        {
            var fileObjects = new List<FileObject>();
            
            try
            {
                realPath = UvfName.Normalize(realPath ?? string.Empty);
                if (_encryptFilenames)
                {
                    // Complex encrypted mode: use directory metadata system
                    var directoryMetadata = await GetDirectoryMetadataAsync(realPath);
                    string contentDirectory = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(directoryMetadata));
                    
                    if (await _underlyingStorage.DirectoryExistsAsync(contentDirectory, cancellationToken))
                    {
                        var allContentItems = await _underlyingStorage.ReadDirAsync(contentDirectory, true, cancellationToken);
                        
                        // Process subdirectories and files using encrypted approach
                        foreach (var item in allContentItems)
                        {
                            // Skip the dir.uvf metadata file itself
                            if (item.Filename.Equals(_vault.GetDirectoryMetadataFilename(), StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            
                            if (item.IsDirectory)
                            {
                                // This is a subdirectory reference - decrypt the directory name
                                try
                                {
                                    string decryptedDirName = _vault.DecryptFilename(item.Filename, directoryMetadata);
                                    string virtualDirPath = string.IsNullOrEmpty(realPath) || realPath == "/" 
                                        ? $"/{decryptedDirName}" 
                                        : $"{realPath}/{decryptedDirName}";
                                    
                                    // Check if this directory contains symlink.uvf (making it a symlink)
                                    string symlinkUvfPath = Path.Combine(item.RealPath ?? item.Filename, _vault.GetSymlinkMetadataFilename());
                                    bool isSymlink = await _underlyingStorage.FileExistsAsync(symlinkUvfPath, cancellationToken);
                                    
                                    var dirObject = new FileObject(virtualDirPath)
                                    {
                                        IsDirectory = !isSymlink, // If it's a symlink, it's not a directory
                                        Filename = decryptedDirName,
                                        RealPath = virtualDirPath,
                                        VirtualPath = virtualDirPath,
                                        Size = 0,
                                        CreationTime = item.CreationTime,
                                        LastModified = item.LastModified,
                                        LastAccessTime = item.LastAccessTime,
                                        SC = this
                                    };
                                    
                                    // Note: FileObject doesn't have Properties collection, so symlink metadata
                                    // needs to be determined by calling IsSymlinkAsync() when needed
                                    if (isSymlink)
                                    {
                                        _logger?.LogDebug("Detected symlink in directory listing: {CiphertextName}", item.Filename);
                                    }
                                    
                                    fileObjects.Add(dirObject);
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException)
                                {
                                    LogSkippedEntry(item.Filename, ex);
                                }
                            }
                            else
                            {
                                // This is an encrypted file - decrypt the filename
                                // Files in UVF have .uvf extension, but directories can also have .uvf extensions
                                // We need to check if this is actually a file or a directory reference
                                try
                                {
                                    string decryptedFileName = _vault.DecryptFilename(item.Filename, directoryMetadata);
                                    string virtualFilePath = string.IsNullOrEmpty(realPath) || realPath == "/" 
                                        ? $"/{decryptedFileName}" 
                                        : $"{realPath}/{decryptedFileName}";
                                    
                                    var fileObject = new FileObject(virtualFilePath)
                                    {
                                        IsDirectory = false,
                                        Filename = decryptedFileName,
                                        RealPath = virtualFilePath,
                                        VirtualPath = virtualFilePath,
                                        Size = _vault.CalculateExpectedDecryptedSize(item.Size),
                                        CreationTime = item.CreationTime,
                                        LastModified = item.LastModified,
                                        LastAccessTime = item.LastAccessTime,
                                        SC = this
                                    };
                                    
                                    fileObjects.Add(fileObject);
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException)
                                {
                                    LogSkippedEntry(item.Filename, ex);
                                }
                            }
                        }
                    }
                }
                else
                {
                    // Simple mode: files are stored directly with .uvf extensions
                    string physicalPath = string.IsNullOrEmpty(realPath) || realPath == "/" 
                        ? _vaultBasePath 
                        : Path.Combine(_vaultBasePath, realPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                    
                    if (await _underlyingStorage.DirectoryExistsAsync(physicalPath, cancellationToken))
                    {
                        var allItems = await _underlyingStorage.ReadDirAsync(physicalPath, true, cancellationToken);
                        
                        // Process subdirectories (these are normal directories)
                        var dirs = allItems.Where(item => item.IsDirectory && 
                            !item.Filename.Equals("d", StringComparison.OrdinalIgnoreCase) && // Skip UVF internal directory
                            !item.Filename.EndsWith(".uvf", StringComparison.OrdinalIgnoreCase)); // Skip .uvf files
                        
                        foreach (var dir in dirs)
                        {
                            string dirName = dir.Filename;
                            string virtualPath = string.IsNullOrEmpty(realPath) || realPath == "/" 
                                ? $"/{dirName}" 
                                : $"{realPath}/{dirName}";
                            
                            // Check if this directory contains symlink.uvf (making it a symlink)
                            string symlinkUvfPath = Path.Combine(dir.RealPath ?? Path.Combine(physicalPath, dir.Filename), _vault.GetSymlinkMetadataFilename());
                            bool isSymlink = await _underlyingStorage.FileExistsAsync(symlinkUvfPath, cancellationToken);
                            
                            var dirObject = new FileObject(virtualPath)
                            {
                                IsDirectory = !isSymlink, // If it's a symlink, it's not a directory
                                Filename = dirName,
                                RealPath = virtualPath,
                                VirtualPath = virtualPath,
                                Size = 0,
                                CreationTime = dir.CreationTime,
                                LastModified = dir.LastModified,
                                LastAccessTime = dir.LastAccessTime,
                                SC = this
                            };
                            
                            fileObjects.Add(dirObject);
                        }
                        
                        // Process files (these have .uvf extensions)
                        var files = allItems.Where(item => !item.IsDirectory && 
                            item.Filename.EndsWith(".uvf", StringComparison.OrdinalIgnoreCase) &&
                            !item.Filename.Equals("vault.uvf", StringComparison.OrdinalIgnoreCase)); // Skip vault file
                        
                        foreach (var file in files)
                        {
                            string encryptedFileName = file.Filename;
                            string decryptedFileName = encryptedFileName.Substring(0, encryptedFileName.Length - 4); // Remove .uvf extension
                            string virtualPath = string.IsNullOrEmpty(realPath) || realPath == "/" 
                                ? $"/{decryptedFileName}" 
                                : $"{realPath}/{decryptedFileName}";
                            
                            var fileObject = new FileObject(virtualPath)
                            {
                                IsDirectory = false,
                                Filename = decryptedFileName,
                                RealPath = virtualPath,
                                VirtualPath = virtualPath,
                                Size = _vault.CalculateExpectedDecryptedSize(file.Size), // Calculate decrypted size
                                CreationTime = file.CreationTime,
                                LastModified = file.LastModified,
                                LastAccessTime = file.LastAccessTime,
                                SC = this
                            };
                            
                            fileObjects.Add(fileObject);
                        }
                    }
                }
                
                return fileObjects.AsEnumerable();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "Error enumerating UVF directory");
                // Return empty list if directory can't be read
                return new List<FileObject>();
            }
        }

        /// <summary>
        /// An entry with an invalid or undecryptable name only affects itself. The log gets the ciphertext name and
        /// the type of the error, but not its message, which could describe the cleartext name.
        /// </summary>
        private void LogSkippedEntry(string ciphertextName, Exception error) =>
            _logger?.LogWarning(
                "Skipped a directory entry that cannot be read: {CiphertextName} ({ErrorType})", ciphertextName, error.GetType().Name);

        /// <summary>
        /// Gets directory metadata for a virtual path by navigating the UVF directory structure
        /// </summary>
        private async Task<DirectoryMetadata> GetDirectoryMetadataAsync(string virtualPath)
        {
            if (string.IsNullOrEmpty(virtualPath) || virtualPath == "/")
            {
                return _vault.GetRootDirectoryMetadata();
            }

            // Navigate through the directory hierarchy to get metadata
            string[] pathParts = virtualPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            DirectoryMetadata currentMetadata = _vault.GetRootDirectoryMetadata();
            string currentContentDir = Path.Combine(_vaultBasePath, _vault.GetRootDirectoryPath());
            
            foreach (string pathPart in pathParts)
            {
                string encryptedDirName;
                if (_encryptFilenames)
                {
                    // Encrypt the directory name using current metadata
                    encryptedDirName = _vault.EncryptFilename(pathPart, currentMetadata);
                }
                else
                {
                    // Simple mode: directory names are not encrypted
                    encryptedDirName = pathPart;
                }
                
                // Move to the reference directory in current content directory
                string referenceDirectory = Path.Combine(currentContentDir, encryptedDirName);
                
                // Load directory metadata from dir.uvf file
                currentMetadata = await LoadDirectoryMetadataFromDirUvfAsync(referenceDirectory, CancellationToken.None);
                
                // Update current content directory for next iteration
                currentContentDir = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(currentMetadata));
            }
            
            return currentMetadata;
        }

        /// <summary>
        /// Loads directory metadata from a dir.uvf file in the reference directory
        /// </summary>
        private async Task<DirectoryMetadata> LoadDirectoryMetadataFromDirUvfAsync(string referenceDirectory, CancellationToken cancellationToken)
        {
            string dirUvfPath = Path.Combine(referenceDirectory, _vault.GetDirectoryMetadataFilename());
            
            // Unlike FileExistsAsync, this does not take an error for a missing file.
            if (!UvfEntryLocation.IsStorableName(referenceDirectory)
                || !await _inspector.ExistsAsync(dirUvfPath, cancellationToken).ConfigureAwait(false))
            {
                throw new FileNotFoundException($"Directory metadata file not found: {dirUvfPath}");
            }
            
            // Read and decrypt the dir.uvf file
            byte[] content = await Common.StorageFileContent.ReadAsync(_underlyingStorage, dirUvfPath, cancellationToken);
            return _vault.DecryptDirectoryMetadata(content);
        }

        #endregion

        #region Symlink Operations (UVF only)

        /// <summary>
        /// Creates a symlink at the specified path pointing to the given target.
        /// UVF symlinks are stored as directories containing symlink.uvf files.
        /// </summary>
        /// <param name="symlinkPath">Virtual path where the symlink should be created</param>
        /// <param name="targetPath">The target path the symlink should point to</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <exception cref="InvalidOperationException">If this is not a UVF vault</exception>
        /// <exception cref="ArgumentException">If paths are invalid</exception>
        /// <exception cref="IOException">If the symlink cannot be created</exception>
        public async Task CreateSymlinkAsync(string symlinkPath, string targetPath, CancellationToken cancellationToken = default)
        {
            if (_vault.IsCryptomatorV8())
            {
                throw new InvalidOperationException("Symlinks are only supported in UVF format");
            }

            if (string.IsNullOrEmpty(symlinkPath)) throw new ArgumentException("Symlink path cannot be null or empty", nameof(symlinkPath));
            if (string.IsNullOrEmpty(targetPath)) throw new ArgumentException("Target path cannot be null or empty", nameof(targetPath));

            try
            {
                await _creation.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    UvfEntryLocation location = await LocateEntryAsync(symlinkPath).ConfigureAwait(false);
                    UvfEntry existing = await _inspector.FindAsync(location, cancellationToken).ConfigureAwait(false);
                    EnsureFree(existing.Kind, location);

                    string symlinkDirectory = location.ReferenceFolder;
                    await _underlyingStorage.CreateDirectoryAsync(symlinkDirectory, cancellationToken).ConfigureAwait(false);

                    string symlinkUvfPath = Path.Combine(symlinkDirectory, _vault.GetSymlinkMetadataFilename());
                    await Common.StorageFileContent.WriteNewAsync(
                        _underlyingStorage, symlinkUvfPath, _vault.EncryptSymlinkTarget(targetPath), cancellationToken).ConfigureAwait(false);

                    _logger?.LogDebug("Created UVF symlink: {CiphertextName}", Path.GetFileName(symlinkDirectory));
                }
                finally
                {
                    _creation.Release();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error creating UVF symlink");
                throw new IOException($"Failed to create symlink '{symlinkPath}' -> '{targetPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Reads the target of a symlink at the specified path.
        /// </summary>
        /// <param name="symlinkPath">Virtual path of the symlink</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>The target path the symlink points to</returns>
        /// <exception cref="InvalidOperationException">If this is not a UVF vault</exception>
        /// <exception cref="ArgumentException">If the path is invalid</exception>
        /// <exception cref="FileNotFoundException">If the symlink does not exist</exception>
        /// <exception cref="IOException">If the symlink cannot be read</exception>
        public async Task<string> ReadSymlinkAsync(string symlinkPath, CancellationToken cancellationToken = default)
        {
            if (_vault.IsCryptomatorV8())
            {
                throw new InvalidOperationException("Symlinks are only supported in UVF format");
            }

            if (string.IsNullOrEmpty(symlinkPath)) throw new ArgumentException("Symlink path cannot be null or empty", nameof(symlinkPath));

            try
            {
                // Get parent directory metadata to encrypt the symlink name
                string parentPath = Path.GetDirectoryName(symlinkPath)?.Replace('\\', '/') ?? "/";
                string symlinkName = Path.GetFileName(symlinkPath);
                
                var parentMetadata = await GetDirectoryMetadataAsync(parentPath);
                
                // Encrypt the symlink name using parent metadata
                string encryptedSymlinkName;
                if (_encryptFilenames)
                {
                    encryptedSymlinkName = _vault.EncryptFilename(symlinkName, parentMetadata);
                }
                else
                {
                    // Simple mode: symlink names are not encrypted
                    encryptedSymlinkName = symlinkName;
                }
                
                // Determine parent content directory
                string parentContentDir;
                if (parentPath == "/")
                {
                    parentContentDir = Path.Combine(_vaultBasePath, _vault.GetRootDirectoryPath());
                }
                else
                {
                    parentContentDir = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(parentMetadata));
                }
                
                // Get symlink directory path
                string symlinkDirectory = Path.Combine(parentContentDir, encryptedSymlinkName);
                string symlinkUvfPath = Path.Combine(symlinkDirectory, _vault.GetSymlinkMetadataFilename());
                
                if (!await _underlyingStorage.FileExistsAsync(symlinkUvfPath, cancellationToken))
                {
                    throw new FileNotFoundException($"Symlink not found: {symlinkPath}");
                }
                
                // Read and decrypt the symlink.uvf file
                byte[] encryptedTarget = await Common.StorageFileContent.ReadAsync(_underlyingStorage, symlinkUvfPath, cancellationToken);
                return _vault.DecryptSymlinkTarget(encryptedTarget);
            }
            catch (Exception ex) when (!(ex is FileNotFoundException || ex is InvalidOperationException || ex is ArgumentException))
            {
                _logger?.LogError(ex, "Error reading UVF symlink");
                throw new IOException($"Failed to read symlink '{symlinkPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Checks if the specified path is a symlink.
        /// </summary>
        /// <param name="path">Virtual path to check</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>True if the path is a symlink, false otherwise</returns>
        /// <exception cref="InvalidOperationException">If this is not a UVF vault</exception>
        public async Task<bool> IsSymlinkAsync(string path, CancellationToken cancellationToken = default)
        {
            if (_vault.IsCryptomatorV8())
            {
                throw new InvalidOperationException("Symlinks are only supported in UVF format");
            }

            if (string.IsNullOrEmpty(path)) return false;

            try
            {
                // Get parent directory metadata to encrypt the path name
                string parentPath = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "/";
                string pathName = Path.GetFileName(path);
                
                var parentMetadata = await GetDirectoryMetadataAsync(parentPath);
                
                // Encrypt the path name using parent metadata
                string encryptedPathName;
                if (_encryptFilenames)
                {
                    encryptedPathName = _vault.EncryptFilename(pathName, parentMetadata);
                }
                else
                {
                    // Simple mode: path names are not encrypted
                    encryptedPathName = pathName;
                }
                
                // Determine parent content directory
                string parentContentDir;
                if (parentPath == "/")
                {
                    parentContentDir = Path.Combine(_vaultBasePath, _vault.GetRootDirectoryPath());
                }
                else
                {
                    parentContentDir = Path.Combine(_vaultBasePath, _vault.GetDirectoryPath(parentMetadata));
                }
                
                // Check if symlink directory exists and contains symlink.uvf
                string symlinkDirectory = Path.Combine(parentContentDir, encryptedPathName);
                string symlinkUvfPath = Path.Combine(symlinkDirectory, _vault.GetSymlinkMetadataFilename());
                
                return await _underlyingStorage.DirectoryExistsAsync(symlinkDirectory, cancellationToken) &&
                       await _underlyingStorage.FileExistsAsync(symlinkUvfPath, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Error checking if path is symlink");
                return false;
            }
        }

        #endregion
    }
} 