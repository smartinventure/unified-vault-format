using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Abstractions;
using UvfLib.Master.Common;
using UvfLib.Master.Decorators;
using UvfLib.Vault;
using System.Runtime.InteropServices;
using DirectoryMetadata = UvfLib.Core.Api.DirectoryMetadata;
using UvfLib.Core.CryptomatorV8;
using System.Text;

namespace UvfLib.Master.PathTranslators
{
    /// <summary>
    /// Path translator for Cryptomator V8 format.
    /// 
    /// Cryptomator V8 structure:
    /// - Reference directories: /vault/root/encrypted_dirname/
    /// - Dir files: /vault/root/encrypted_dirname/dir.c9r (contains UUID in plaintext)
    /// - Content directories: /vault/d/XX/YYYYYYYY/ (based on UUID)
    /// - Content files: /vault/d/XX/YYYYYYYY/encrypted_filename.c9r
    /// </summary>
    public partial class CryptomatorPathTranslator : IVaultPathTranslator
    {
        private readonly VaultHandler _vault;
        private readonly IStorage _underlyingStorage;
        private readonly string _vaultBasePath;
        private bool _disposed;

        public CryptomatorPathTranslator(VaultHandler vault, IStorage underlyingStorage, string? vaultBasePath)
        {
            _vault = vault ?? throw new ArgumentNullException(nameof(vault));
            _underlyingStorage = underlyingStorage ?? throw new ArgumentNullException(nameof(underlyingStorage));
            
            // vaultBasePath is required when LocalStorage is initialized with root path
            _vaultBasePath = StoragePaths.BaseOf(vaultBasePath ?? throw new ArgumentNullException(nameof(vaultBasePath)));
            
            if (!_vault.IsCryptomatorV8())
            {
                throw new ArgumentException("VaultHandler must be configured for Cryptomator V8 format", nameof(vault));
            }
        }

        #region IVaultPathTranslator Properties

        public UvfLib.Master.Abstractions.VaultFormat Format => UvfLib.Master.Abstractions.VaultFormat.CryptomatorV8;
        public string BaseStoragePath => _vaultBasePath;

        #endregion

        #region Path Translation

        public async Task<VaultPathResult> TranslateToStoragePathAsync(string virtualPath)
        {
            // Normalize the virtual path first
            virtualPath = CryptomatorPath.Normalize(virtualPath);
            
            if (virtualPath == CryptomatorPath.Root)
            {
                // Root directory - return the root directory path
                string rootDirPath = _vault.GetRootDirectoryPath();
                string rootStoragePath = StoragePaths.Combine(_vaultBasePath, rootDirPath);
                
                return new VaultPathResult
                {
                    StoragePath = rootStoragePath,
                    ContentDirectoryPath = rootStoragePath,
                    RequiresDirectoryCreation = false
                };
            }

            // Split path into components
            string[] pathParts = CryptomatorPath.Split(virtualPath);
            
            DirectoryMetadata currentDirMetadata = await ResolveParentAsync(pathParts, passed: null).ConfigureAwait(false);

            // Handle the final path component (could be file or directory)
            string finalName = pathParts[pathParts.Length - 1];
            string encryptedFinalName = _vault.EncryptFilename(finalName, currentDirMetadata);
            
            if (IsDirectory(virtualPath))
            {
                string actualFinalDirectoryName = await StoredNameAsync(ContentDirOf(currentDirMetadata), encryptedFinalName).ConfigureAwait(false);

                // It's a directory - its <name>.c9r reference entry lives in the parent's CONTENT dir.
                string finalDirReferencePath = StoragePaths.Combine(ContentDirOf(currentDirMetadata), actualFinalDirectoryName);
                return new VaultPathResult
                {
                    StoragePath = finalDirReferencePath,
                    ContentDirectoryPath = finalDirReferencePath,
                    EncryptedFilename = actualFinalDirectoryName,
                    ParentMetadata = currentDirMetadata,
                    RequiresDirectoryCreation = true
                };
            }
            else
            {
                // It's a file - files are stored in the CONTENT directory, not the reference directory
                // The currentDirMetadata tells us which content directory to use
                string vaultDirectoryPath = _vault.GetDirectoryPath(currentDirMetadata);
                string contentDir = StoragePaths.Combine(_vaultBasePath, vaultDirectoryPath);
                
                // The encryptedFinalName already includes the .c9r extension from VaultHandler.EncryptFilename
                // For a shortened file name, it is a folder with contents.c9r
                bool isShortened = NameShorteningHelper.NeedsShortening(encryptedFinalName);
                string actualFileName = await StoredNameAsync(contentDir, encryptedFinalName).ConfigureAwait(false);

                return new VaultPathResult
                {
                    // For shortened files, StoragePath points to the .c9s directory, not the contents.c9r file
                    // The OpenWriteAsync/OpenReadAsync methods will handle accessing contents.c9r inside this directory
                    StoragePath = StoragePaths.Combine(contentDir, actualFileName),
                    ContentDirectoryPath = contentDir,
                    EncryptedFilename = actualFileName,
                    ParentMetadata = currentDirMetadata,
                    RequiresDirectoryCreation = isShortened // Shortened files need directory creation
                };
            }
        }

        /// <summary>
        /// Where the entry at a path other than the root is stored: the folder of a directory, or the file or folder of a
        /// file. Also the content directories of the root and of every directory above it.
        /// </summary>
        /// <exception cref="DirectoryNotFoundException">A directory on the way is missing.</exception>
        internal async Task<(string Stored, List<string> Parents)> FindEntryAsync(string virtualPath)
        {
            string[] pathParts = CryptomatorPath.Split(virtualPath);
            var passed = new List<string>();
            DirectoryMetadata parent = await ResolveParentAsync(pathParts, passed).ConfigureAwait(false);
            string encrypted = _vault.EncryptFilename(pathParts[^1], parent);
            string stored = await StoredNameAsync(ContentDirOf(parent), encrypted).ConfigureAwait(false);
            return (StoragePaths.Combine(ContentDirOf(parent), stored), passed);
        }

        /// <summary>Where a file with a name in a directory is stored, whether or not it exists.</summary>
        internal async Task<CryptomatorStoredFile> StoredFileOfAsync(DirectoryMetadata directory, string name, CancellationToken cancellationToken)
        {
            string encrypted = _vault.EncryptFilename(name, directory);
            string stored = await StoredNameAsync(ContentDirOf(directory), encrypted, cancellationToken).ConfigureAwait(false);
            return new CryptomatorStoredFile(StoragePaths.Combine(ContentDirOf(directory), stored), stored == encrypted ? null : encrypted);
        }

        /// <summary>
        /// The name under which an entry is stored: its encrypted name, or for a long one the folder named after its hash.
        /// If only the folder that an earlier version made for it exists, that one.
        /// </summary>
        private async Task<string> StoredNameAsync(string contentDirectory, string encryptedName, CancellationToken cancellationToken = default)
        {
            if (!NameShorteningHelper.NeedsShortening(encryptedName))
            {
                return encryptedName;
            }

            string shortened = NameShorteningHelper.CreateShortenedDirectoryName(encryptedName);
            if (await _underlyingStorage.DirectoryExistsAsync(StoragePaths.Combine(contentDirectory, shortened), cancellationToken).ConfigureAwait(false))
            {
                return shortened;
            }

            string earlier = NameShorteningHelper.WithoutPadding(shortened);
            bool isEarlier = await _underlyingStorage.DirectoryExistsAsync(StoragePaths.Combine(contentDirectory, earlier), cancellationToken).ConfigureAwait(false);
            return isEarlier ? earlier : shortened;
        }

        /// <summary>Walks to the directory that holds the last name of a path, from the root.</summary>
        /// <param name="pathParts">The names in the path.</param>
        /// <param name="passed">Gets the content directories on the way, from the root's.</param>
        private async Task<DirectoryMetadata> ResolveParentAsync(string[] pathParts, ICollection<string>? passed)
        {
            DirectoryMetadata currentDirMetadata = _vault.GetRootDirectoryMetadata();
            passed?.Add(ContentDirOf(currentDirMetadata));

            // Process each directory part except the last (which might be a file)
            for (int i = 0; i < pathParts.Length - 1; i++)
            {
                string dirName = pathParts[i];
                
                // Encrypt directory name using current directory's metadata
                string encryptedDirName = _vault.EncryptFilename(dirName, currentDirMetadata);
                
                string actualDirectoryName = await StoredNameAsync(ContentDirOf(currentDirMetadata), encryptedDirName).ConfigureAwait(false);

                // The subdirectory's <name>.c9r reference entry lives in the CURRENT directory's CONTENT
                // directory (not in the previous reference directory). Resolving it from the content
                // directory each step is what lets nested paths (a/b/c) hop between content directories.
                string currentReferenceDir = StoragePaths.Combine(ContentDirOf(currentDirMetadata), actualDirectoryName);

                // Load the subdirectory metadata from dir.c9r in the REFERENCE directory
                currentDirMetadata = await LoadDirectoryMetadataFromDirC9rAsync(currentReferenceDir, CancellationToken.None).ConfigureAwait(false);
                passed?.Add(ContentDirOf(currentDirMetadata));
            }

            return currentDirMetadata;
        }

        public async Task<string?> TranslateToVirtualPathAsync(string storagePath)
        {
            // This is complex for Cryptomator - would need to reverse the process
            // For now, return a placeholder implementation
            throw new NotImplementedException("Cryptomator physical-to-virtual translation not yet implemented");
        }

        #endregion

        #region Vault Format Methods

        public string GetEncryptedFileExtension()
        {
            return CryptomatorFolderFiles.EncryptedSuffix;
        }

        public string GetMetadataFileName()
        {
            return CryptomatorFolderFiles.Directory;
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// Returns the on-disk CONTENT directory (d/XX/YYYY…) for a directory's metadata, where that
        /// directory's child entries (&lt;name&gt;.c9r files and subdir references) are stored.
        /// </summary>
        private string ContentDirOf(DirectoryMetadata metadata)
        {
            string vaultDirPath = _vault.GetDirectoryPath(metadata);
            return StoragePaths.Combine(_vaultBasePath, vaultDirPath);
        }

        private bool IsDirectory(string virtualPath)
        {
            // Simple heuristic - directories typically don't have extensions
            // This might need refinement based on your specific use case
            return !Path.HasExtension(virtualPath);
        }

        /// <summary>The directory that the dir.c9r in a folder points to, read by the rule of <see cref="CryptomatorDirectoryFile"/>.</summary>
        /// <exception cref="DirectoryNotFoundException">The dir.c9r is missing or damaged.</exception>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<DirectoryMetadata> LoadDirectoryMetadataFromDirC9rAsync(string referenceDir, CancellationToken cancellationToken)
        {
            string dirC9rPath = StoragePaths.Combine(referenceDir, CryptomatorFolderFiles.Directory);
            return await CryptomatorDirectoryFile.TryReadAsync(_underlyingStorage, _vault, dirC9rPath, cancellationToken).ConfigureAwait(false)
                ?? throw new DirectoryNotFoundException($"No readable dir.c9r at {dirC9rPath}");
        }

        #endregion

        #region Name Shortening Support

        /// <summary>
        /// Creates the name.c9s file for a shortened directory containing the original encrypted filename.
        /// </summary>
        /// <param name="parentDirectoryPath">The parent directory path where the shortened directory is located</param>
        /// <param name="shortenedDirectoryName">The shortened directory name (e.g., "ABC123.c9s")</param>
        /// <param name="originalEncryptedFilename">The original long encrypted filename to store</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <summary>
        /// Moves a directory's reference folder to the place and encrypted name of <paramref name="destinationVirtualPath"/>.
        /// The directory id (dir.c9r) moves with it, so its content directory and everything below stay valid. A
        /// shortened source name file is dropped and a new one written when the destination name needs shortening.
        /// </summary>
        public async Task MoveDirectoryReferenceAsync(string sourceVirtualPath, string destinationVirtualPath, CancellationToken cancellationToken = default)
        {
            var source = await TranslateToStoragePathAsync(sourceVirtualPath).ConfigureAwait(false);
            var destination = await TranslateToStoragePathAsync(destinationVirtualPath).ConfigureAwait(false);
            var destinationParent = destination.ParentMetadata
                ?? throw new IOException($"Cannot resolve the parent of '{destinationVirtualPath}'");

            string destinationName = CryptomatorPath.NameOf(CryptomatorPath.Normalize(destinationVirtualPath));
            string fullEncryptedName = _vault.EncryptFilename(destinationName, destinationParent);

            await ReferenceDirectoryMover.MoveAsync(
                _underlyingStorage, source.StoragePath, destination.StoragePath, InflatedNameFile, cancellationToken).ConfigureAwait(false);

            if (NameShorteningHelper.NeedsShortening(fullEncryptedName))
            {
                string parentContentDirectory = StoragePaths.DirectoryOf(destination.StoragePath)
                    ?? throw new IOException($"Invalid storage path for '{destinationVirtualPath}'");
                await CreateNameFileForShortenedDirectoryAsync(
                    parentContentDirectory, Path.GetFileName(destination.StoragePath), fullEncryptedName, cancellationToken).ConfigureAwait(false);
            }
        }

        private static readonly IReadOnlySet<string> InflatedNameFile = new HashSet<string> { Constants.INFLATED_NAME_FILE };

        private async Task CreateNameFileForShortenedDirectoryAsync(
            string parentDirectoryPath,
            string shortenedDirectoryName,
            string originalEncryptedFilename,
            CancellationToken cancellationToken)
        {
            // Get the path for the name.c9s file
            string nameFilePath = NameShorteningHelper.GetInflatedNameFilePath(shortenedDirectoryName);
            string fullNameFilePath = StoragePaths.Combine(parentDirectoryPath, nameFilePath);

            // Write the original filename to the name.c9s file
            byte[] filenameBytes = Encoding.UTF8.GetBytes(originalEncryptedFilename);
            
            IntPtr fileHandle = await _underlyingStorage.OpenAsync(fullNameFilePath, OpenFlags.Create | OpenFlags.WriteOnly, cancellationToken).ConfigureAwait(false);
            try
            {
                IntPtr dataPtr = Marshal.AllocHGlobal(filenameBytes.Length);
                try
                {
                    Marshal.Copy(filenameBytes, 0, dataPtr, filenameBytes.Length);
                    await _underlyingStorage.WriteAsync(fullNameFilePath, fileHandle, 0, filenameBytes.Length, dataPtr, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    Marshal.FreeHGlobal(dataPtr);
                }
            }
            finally
            {
                await _underlyingStorage.CloseAsync(fullNameFilePath, fileHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Creates the shortened file structure for files that exceed the length threshold.
        /// This creates a .c9s directory with name.c9s and prepares for contents.c9r.
        /// </summary>
        /// <param name="contentDirectoryPath">The content directory path</param>
        /// <param name="shortenedFileName">The shortened file name (e.g., "ABC123.c9s")</param>
        /// <param name="originalEncryptedFilename">The original long encrypted filename</param>
        /// <param name="cancellationToken">Cancellation token</param>
        public async Task CreateShortenedFileStructureAsync(
            string contentDirectoryPath,
            string shortenedFileName,
            string originalEncryptedFilename,
            CancellationToken cancellationToken)
        {
            string shortenedDirectoryPath = StoragePaths.Combine(contentDirectoryPath, shortenedFileName);
            
            // Create the .c9s directory
            await _underlyingStorage.CreateDirectoryAsync(shortenedDirectoryPath, cancellationToken).ConfigureAwait(false);
            
            // Create the name.c9s file with the original filename
            await CreateNameFileForShortenedDirectoryAsync(contentDirectoryPath, shortenedFileName, originalEncryptedFilename, cancellationToken).ConfigureAwait(false);
            
            // Note: contents.c9r will be created when the file content is written
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
            }
        }

        #endregion
    }
} 
