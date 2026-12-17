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
    public class CryptomatorPathTranslator : IVaultPathTranslator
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
            _vaultBasePath = vaultBasePath ?? throw new ArgumentNullException(nameof(vaultBasePath));
            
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
                string rootDirPath = PathNormalizer.NormalizeVaultDirectoryPath(_vault.GetRootDirectoryPath());
                string rootStoragePath = PathNormalizer.CombineWithMountPoint(_vaultBasePath, rootDirPath);
                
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
                // Check if the final directory name needs shortening
                string actualFinalDirectoryName;
                if (NameShorteningHelper.NeedsShortening(encryptedFinalName))
                {
                    actualFinalDirectoryName = NameShorteningHelper.CreateShortenedDirectoryName(encryptedFinalName);
                }
                else
                {
                    actualFinalDirectoryName = encryptedFinalName;
                }
                
                // It's a directory - its <name>.c9r reference entry lives in the parent's CONTENT dir.
                string finalDirReferencePath = Path.Combine(ContentDirOf(currentDirMetadata), actualFinalDirectoryName);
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
                string normalizedVaultDirPath = PathNormalizer.NormalizeVaultDirectoryPath(vaultDirectoryPath);
                string contentDir = PathNormalizer.CombineWithMountPoint(_vaultBasePath, normalizedVaultDirPath);
                
                // The encryptedFinalName already includes the .c9r extension from VaultHandler.EncryptFilename
                // Check if the file name needs shortening
                string actualFileName;
                bool isShortened = false;
                
                if (NameShorteningHelper.NeedsShortening(encryptedFinalName))
                {
                    // For files, we create a shortened directory structure with contents.c9r
                    actualFileName = NameShorteningHelper.CreateShortenedDirectoryName(encryptedFinalName);
                    isShortened = true;
                }
                else
                {
                    actualFileName = encryptedFinalName;
                }
                
                return new VaultPathResult
                {
                    // For shortened files, StoragePath points to the .c9s directory, not the contents.c9r file
                    // The OpenWriteAsync/OpenReadAsync methods will handle accessing contents.c9r inside this directory
                    StoragePath = Path.Combine(contentDir, actualFileName),
                    ContentDirectoryPath = contentDir,
                    EncryptedFilename = actualFileName,
                    ParentMetadata = currentDirMetadata,
                    RequiresDirectoryCreation = isShortened // Shortened files need directory creation
                };
            }
        }

        /// <summary>The content directories of the root and of every directory above the entry at a path.</summary>
        /// <exception cref="DirectoryNotFoundException">A directory on the way is missing.</exception>
        internal async Task<List<string>> FindParentContentsAsync(string virtualPath)
        {
            var passed = new List<string>();
            await ResolveParentAsync(CryptomatorPath.Split(virtualPath), passed).ConfigureAwait(false);
            return passed;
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
                
                // Check if name shortening is needed and get the actual directory name
                string actualDirectoryName;
                if (NameShorteningHelper.NeedsShortening(encryptedDirName))
                {
                    actualDirectoryName = NameShorteningHelper.CreateShortenedDirectoryName(encryptedDirName);
                }
                else
                {
                    actualDirectoryName = encryptedDirName;
                }
                
                // The subdirectory's <name>.c9r reference entry lives in the CURRENT directory's CONTENT
                // directory (not in the previous reference directory). Resolving it from the content
                // directory each step is what lets nested paths (a/b/c) hop between content directories.
                string currentReferenceDir = Path.Combine(ContentDirOf(currentDirMetadata), actualDirectoryName);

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
            return ".c9r";
        }

        public string GetMetadataFileName()
        {
            return "dir.c9r";
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// Returns the on-disk CONTENT directory (d/XX/YYYY…) for a directory's metadata, where that
        /// directory's child entries (&lt;name&gt;.c9r files and subdir references) are stored.
        /// </summary>
        private string ContentDirOf(DirectoryMetadata metadata)
        {
            string vaultDirPath = PathNormalizer.NormalizeVaultDirectoryPath(_vault.GetDirectoryPath(metadata));
            return PathNormalizer.CombineWithMountPoint(_vaultBasePath, vaultDirPath);
        }

        private bool IsDirectory(string virtualPath)
        {
            // Simple heuristic - directories typically don't have extensions
            // This might need refinement based on your specific use case
            return !Path.HasExtension(virtualPath);
        }

        /// <summary>
        /// Loads directory metadata from a dir.c9r file in a reference directory.
        /// Follows the exact pattern from Program.cs ProcessDirectory.
        /// </summary>
        public async Task<DirectoryMetadata> LoadDirectoryMetadataFromDirC9rAsync(string referenceDir, CancellationToken cancellationToken)
        {
            string dirC9rPath = Path.Combine(referenceDir, "dir.c9r");
            
            if (!await _underlyingStorage.FileExistsAsync(dirC9rPath, cancellationToken).ConfigureAwait(false))
            {
                throw new DirectoryNotFoundException($"dir.c9r file not found at {dirC9rPath}");
            }

            // Read the UUID from dir.c9r (plaintext) using IStorage interface
            // Since dir.c9r is plaintext, we can read it directly through the underlying storage
            IntPtr fileHandle = await _underlyingStorage.OpenAsync(dirC9rPath, OpenFlags.ReadOnly, cancellationToken).ConfigureAwait(false);
            try
            {
                // Get file size
                var fileInfo = await _underlyingStorage.GetFileInfoAsync(dirC9rPath, cancellationToken).ConfigureAwait(false);
                long fileSize = fileInfo.Size;
                
                if (fileSize <= 0)
                {
                    throw new InvalidDataException($"dir.c9r file is empty at {dirC9rPath}");
                }
                
                // Read file content
                IntPtr dataPtr = Marshal.AllocHGlobal((int)fileSize);
                try
                {
                    await _underlyingStorage.ReadAsync(dirC9rPath, fileHandle, 0, fileSize, dataPtr, cancellationToken).ConfigureAwait(false);
                    
                    // Copy to managed array
                    byte[] fileBytes = new byte[fileSize];
                    Marshal.Copy(dataPtr, fileBytes, 0, (int)fileSize);
                    
                    // Convert to string and trim
                    string uuidString = System.Text.Encoding.UTF8.GetString(fileBytes).Trim();
                    
                    // Create directory metadata from the UUID
                    return _vault.CreateCryptomatorV8DirectoryMetadataFromUuid(uuidString);
                }
                finally
                {
                    Marshal.FreeHGlobal(dataPtr);
                }
            }
            finally
            {
                await _underlyingStorage.CloseAsync(dirC9rPath, fileHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Creates a new directory in the Cryptomator V8 structure.
        /// This follows the exact Program.cs CreateDirectory pattern.
        /// </summary>
        public async Task CreateDirectoryAsync(string virtualDirPath, CancellationToken cancellationToken = default)
        {
            string[] pathParts = CryptomatorPath.Split(virtualDirPath);
            
            DirectoryMetadata currentDirMetadata = _vault.GetRootDirectoryMetadata();

            // Navigate through the path, creating directories as needed
            foreach (string dirName in pathParts)
            {
                // 1. Create new directory metadata (UUID)
                DirectoryMetadata subDirMetadata = _vault.CreateNewDirectoryMetadata();
                
                // 2. Encrypt directory name
                string encryptedSubDirName = _vault.EncryptFilename(dirName, currentDirMetadata);
                
                // 3. Check if name shortening is needed
                string actualDirectoryName;
                bool needsShortening = NameShorteningHelper.NeedsShortening(encryptedSubDirName);
                
                if (needsShortening)
                {
                    // Create shortened directory name
                    actualDirectoryName = NameShorteningHelper.CreateShortenedDirectoryName(encryptedSubDirName);
                }
                else
                {
                    actualDirectoryName = encryptedSubDirName;
                }
                
                // 4. Create reference directory IN THE PARENT'S CONTENT directory (where its children
                //    live), not under the previous reference directory — otherwise nested dirs (a/b/c)
                //    are placed wrongly.
                string subDirReferenceDir = Path.Combine(ContentDirOf(currentDirMetadata), actualDirectoryName);

                // If it already exists (mkdir -p over an existing parent), navigate into it instead of
                // recreating it with a new id (which would orphan the parent's existing contents).
                if (await _underlyingStorage.FileExistsAsync(Path.Combine(subDirReferenceDir, "dir.c9r"), cancellationToken).ConfigureAwait(false))
                {
                    currentDirMetadata = await LoadDirectoryMetadataFromDirC9rAsync(subDirReferenceDir, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await _underlyingStorage.CreateDirectoryAsync(subDirReferenceDir, cancellationToken).ConfigureAwait(false);
                
                // 5. If name shortening was used, create the name.c9s file
                if (needsShortening)
                {
                    await CreateNameFileForShortenedDirectoryAsync(
                        ContentDirOf(currentDirMetadata), actualDirectoryName, encryptedSubDirName, cancellationToken).ConfigureAwait(false);
                }
                
                // 4. Create dir.c9r file (plaintext UUID) using IStorage interface
                byte[] decodedDirIdBytes = Convert.FromBase64String(subDirMetadata.DirId);
                string rawUuidString = System.Text.Encoding.ASCII.GetString(decodedDirIdBytes);
                string dirC9rPath = Path.Combine(subDirReferenceDir, "dir.c9r");
                
                // Write dir.c9r file using IStorage interface for consistency
                byte[] uuidBytes = System.Text.Encoding.UTF8.GetBytes(rawUuidString);
                IntPtr dataPtr = Marshal.AllocHGlobal(uuidBytes.Length);
                try
                {
                    Marshal.Copy(uuidBytes, 0, dataPtr, uuidBytes.Length);
                    
                    // Use IStorage interface to create and write the file
                    IntPtr fileHandle = await _underlyingStorage.OpenAsync(dirC9rPath, 
                        OpenFlags.Create | OpenFlags.WriteOnly | OpenFlags.Truncate, cancellationToken).ConfigureAwait(false);
                    try
                    {
                        await _underlyingStorage.WriteAsync(dirC9rPath, fileHandle, 0, uuidBytes.Length, dataPtr, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        await _underlyingStorage.CloseAsync(dirC9rPath, fileHandle, cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(dataPtr);
                }
                
                // 5. Create actual content directory
                string vaultDirPath = _vault.GetDirectoryPath(subDirMetadata);
                // Use PathNormalizer for consistent path handling
                string normalizedVaultDirPath = PathNormalizer.NormalizeVaultDirectoryPath(vaultDirPath);
                string actualContentPath = PathNormalizer.CombineWithMountPoint(_vaultBasePath, normalizedVaultDirPath);
                await StorageDirectory.CreateWithParentsAsync(_underlyingStorage, actualContentPath, cancellationToken).ConfigureAwait(false);
                
                // 6. Create dirid.c9r in content directory (encrypted own UUID)
                // CRITICAL: Root directory has empty dirid.c9r, subdirectories have their own UUID
                string diridFilePath = Path.Combine(actualContentPath, "dirid.c9r");
                
                // Ensure parent directory exists using IStorage
                string? diridParentDir = Path.GetDirectoryName(diridFilePath);
                if (!string.IsNullOrEmpty(diridParentDir) && !await _underlyingStorage.DirectoryExistsAsync(diridParentDir, cancellationToken).ConfigureAwait(false))
                {
                    await _underlyingStorage.CreateDirectoryAsync(diridParentDir, cancellationToken).ConfigureAwait(false);
                }

                // Check if this is effectively a root directory
                // Note: In our case, we're creating subdirectories under root, so they're never root
                bool isRootDirectory = false; // This method only creates subdirectories

                // Create dirid.c9r file using IStorage
                string actualDirIdToEncrypt;
                if (isRootDirectory)
                {
                    actualDirIdToEncrypt = ""; // Root directory ID is empty string for Cryptomator
                }
                else
                {
                    // For CryptomatorV8 subdirectories: dirid.c9r should contain raw UUID string (36 bytes)
                    if (string.IsNullOrEmpty(subDirMetadata.DirId))
                    {
                        actualDirIdToEncrypt = "";
                    }
                    else
                    {
                        // Decode Base64 DirId to get raw UUID string
                        byte[] dirIdDecodedBytes = Convert.FromBase64String(subDirMetadata.DirId);
                        actualDirIdToEncrypt = System.Text.Encoding.ASCII.GetString(dirIdDecodedBytes);
                    }
                }

                // Write dirid.c9r using IStorage - create encrypted file
                byte[] dirIdBytes = System.Text.Encoding.ASCII.GetBytes(actualDirIdToEncrypt);
                
                // Create encrypted content in memory first
                byte[] encryptedData;
                using (var memoryStream = new MemoryStream())
                {
                    using (var encryptingStream = _vault.GetEncryptingStream(memoryStream))
                    {
                        await encryptingStream.WriteAsync(dirIdBytes, 0, dirIdBytes.Length, cancellationToken).ConfigureAwait(false);
                        await encryptingStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }
                    encryptedData = memoryStream.ToArray();
                }
                
                // Write the encrypted data to storage using OpenAsync
                var diridHandle = await _underlyingStorage.OpenAsync(diridFilePath, OpenFlags.Create | OpenFlags.WriteOnly, cancellationToken).ConfigureAwait(false);
                try
                {
                    // Write the encrypted data using Marshal to convert byte array to IntPtr
                    IntPtr diridDataPtr = Marshal.AllocHGlobal(encryptedData.Length);
                    try
                    {
                        Marshal.Copy(encryptedData, 0, diridDataPtr, encryptedData.Length);
                        await _underlyingStorage.WriteAsync(diridFilePath, diridHandle, 0, encryptedData.Length, diridDataPtr, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(diridDataPtr);
                    }
                }
                finally
                {
                    await _underlyingStorage.CloseAsync(diridFilePath, diridHandle, cancellationToken).ConfigureAwait(false);
                }
                
                // Move to the next level
                currentDirMetadata = subDirMetadata;
            }
        }

        /// <summary>
        /// Deletes a directory in the Cryptomator V8 structure.
        /// This deletes both the content directory (recursively) and the reference directory.
        /// </summary>
        public async Task DeleteDirectoryAsync(string virtualDirPath, CancellationToken cancellationToken = default)
        {
            (string targetReferenceDir, string targetContentDir) = await FindDirectoryAsync(virtualDirPath, cancellationToken).ConfigureAwait(false);
            await DeleteDirectoryAsync(virtualDirPath, targetReferenceDir, targetContentDir, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The reference folder and the content folder of a directory other than the root.</summary>
        internal async Task<(string Reference, string Content)> FindDirectoryAsync(string virtualDirPath, CancellationToken cancellationToken)
        {
            // Normalize the virtual path
            virtualDirPath = CryptomatorPath.Normalize(virtualDirPath);
            
            if (virtualDirPath == CryptomatorPath.Root)
            {
                throw new ArgumentException("Cannot delete root directory", nameof(virtualDirPath));
            }

            // Resolve the reference folder the same way every other lookup does: a subdirectory's entry lives
            // in its parent's CONTENT directory (and may be a shortened <hash>.c9s), not under the parent's
            // reference folder.
            string targetReferenceDir = (await TranslateToStoragePathAsync(virtualDirPath).ConfigureAwait(false)).StoragePath;

            // Get the target directory's metadata to find its content directory
            DirectoryMetadata targetDirMetadata = await LoadDirectoryMetadataFromDirC9rAsync(targetReferenceDir, cancellationToken).ConfigureAwait(false);
            
            // Content directory path
            string targetVaultDirPath = _vault.GetDirectoryPath(targetDirMetadata);
            // Use PathNormalizer for consistent path handling
            string normalizedTargetVaultDirPath = PathNormalizer.NormalizeVaultDirectoryPath(targetVaultDirPath);
            return (targetReferenceDir, PathNormalizer.CombineWithMountPoint(_vaultBasePath, normalizedTargetVaultDirPath));
        }

        /// <summary>Deletes the folders that <see cref="FindDirectoryAsync"/> has found.</summary>
        internal async Task DeleteDirectoryAsync(
            string virtualDirPath, string targetReferenceDir, string targetContentDir, CancellationToken cancellationToken)
        {
            try
            {
                // Step 1: Delete content directory recursively (this contains all files and subdirectories)
                if (await _underlyingStorage.DirectoryExistsAsync(targetContentDir, cancellationToken).ConfigureAwait(false))
                {
                    await _underlyingStorage.DeleteDirectoryAsync(targetContentDir, cancellationToken).ConfigureAwait(false);
                }

                // Step 2: Delete reference directory (this contains dir.c9r file)
                if (await _underlyingStorage.DirectoryExistsAsync(targetReferenceDir, cancellationToken).ConfigureAwait(false))
                {
                    await _underlyingStorage.DeleteDirectoryAsync(targetReferenceDir, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to delete directory {virtualDirPath}: {ex.Message}", ex);
            }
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
                string parentContentDirectory = Path.GetDirectoryName(destination.StoragePath)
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
            string fullNameFilePath = Path.Combine(parentDirectoryPath, nameFilePath);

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
            string shortenedDirectoryPath = Path.Combine(contentDirectoryPath, shortenedFileName);
            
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