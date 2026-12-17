using StorageLib.Abstractions;
using UvfLib.Master.PathTranslators;
using UvfLib.Master.Common;
using UvfLib.Vault;
using Microsoft.Extensions.Logging;
using System.IO;
using UvfLib.Core.CryptomatorV8;
using System.Text;
using UvfLib.Master.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Cryptomator V8 Storage Decorator - implements IStorage for Cryptomator vault operations.
    /// 
    /// Key principle: This decorator handles the complex Cryptomator vault logic while delegating
    /// actual file system operations to the underlying storage connector (e.g., LocalStorage).
    /// 
    /// Cryptomator vault structure:
    /// - Reference directories: contain dir.c9r files with UUID references
    /// - Content directories: d/XX/XXXXXXXX/ structure based on directory UUID
    /// - Encrypted files: stored as .c9r files in content directories
    /// - Directory metadata: dirid.c9r files in content directories
    /// </summary>
    public partial class CryptomatorStorageDecorator : CryptorStorageDecoratorBase
    {
        private readonly CryptomatorPathTranslator _cryptomatorTranslator;
        private readonly Microsoft.Extensions.Logging.ILogger? _logger;

        public CryptomatorStorageDecorator(
            IStorage underlyingStorage,
            VaultHandler vault,
            string? vaultBasePath = null,
            ILogger? logger = null)
            : base(underlyingStorage, vault, 
                   vaultBasePath ?? underlyingStorage.BaseFolderOrContainer)
        {
            if (!_vault.IsCryptomatorV8())
            {
                throw new ArgumentException("VaultHandler must be configured for Cryptomator V8 format", nameof(vault));
            }
            
            _cryptomatorTranslator = new CryptomatorPathTranslator(vault, underlyingStorage, _vaultBasePath);
            _logger = logger;
        }

        /// <inheritdoc/>
        private protected override async Task<string> GetStoredPathAsync(string virtualPath, CancellationToken cancellationToken)
            => (await _cryptomatorTranslator.TranslateToStoragePathAsync(virtualPath).ConfigureAwait(false)).StoragePath;

        #region Directory Operations

        /// <summary>
        /// Creates Cryptomator directory structure:
        /// 1. Reference directory with encrypted name in parent
        /// 2. dir.c9r file containing UUID  
        /// 3. Content directory in d/XX/XXXXXXXX/ structure
        /// 4. dirid.c9r file in content directory
        /// </summary>
        public override async Task CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();

            // Normalize virtual path
            directoryPath = PathNormalizer.NormalizeVirtualPath(directoryPath);
            
            try
            {
                using IDisposable entered = await _structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                await _cryptomatorTranslator.CreateDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to create directory '{directoryPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Deletes Cryptomator directory structure:
        /// 1. Delete all files in content directory
        /// 2. Delete content directory  
        /// 3. Delete dir.c9r file
        /// 4. Delete reference directory
        /// </summary>
        public override async Task DeleteDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();

            // Normalize virtual path
            directoryPath = PathNormalizer.NormalizeVirtualPath(directoryPath);
            
            try
            {
                using IDisposable entered = await _structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                (string reference, string content) = await _cryptomatorTranslator.FindDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);

                // Everything in the content folder is deleted at once, so nobody may be creating a file there.
                using IDisposable closed = _structure.Gates.CloseToRemove(content);
                await _cryptomatorTranslator.DeleteDirectoryAsync(directoryPath, reference, content, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error deleting Cryptomator directory: {DirectoryPath}", directoryPath);
                throw new IOException($"Failed to delete directory '{directoryPath}': {ex.Message}", ex);
            }
        }

        /// <inheritdoc/>
        private protected override async Task DeleteEmptyMoveDestinationAsync(string directoryPath, CancellationToken cancellationToken)
        {
            (string reference, string content) = await _cryptomatorTranslator.FindDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
            using IDisposable closed = _structure.Gates.CloseToRemove(content);
            // The raw content folder, not the listing: the folder is deleted with everything in it, so a file that the
            // listing hides (a name it cannot decrypt, a conflict copy, a stray file) must stop the move.
            if (!await IsContentEmptyAsync(content, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"Destination directory is not empty, also counting entries that a listing leaves out: {directoryPath}");
            }

            await _cryptomatorTranslator.DeleteDirectoryAsync(directoryPath, reference, content, cancellationToken).ConfigureAwait(false);
        }

        public override async Task<bool> DirectoryExistsAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            // Normalize virtual path
            directoryPath = PathNormalizer.NormalizeVirtualPath(directoryPath);
            
            try
            {
                // Handle root directory - it should always exist if vault is initialized
                if (directoryPath == PathNormalizer.VirtualRoot)
                {
                    string rootDirPath = PathNormalizer.NormalizeVaultDirectoryPath(_vault.GetRootDirectoryPath());
                    string rootDirectory = PathNormalizer.CombineWithMountPoint(_vaultBasePath, rootDirPath);
                    return await _underlyingStorage.DirectoryExistsAsync(rootDirectory, cancellationToken).ConfigureAwait(false);
                }

                // For other directories, check if the reference directory exists and contains dir.c9r
                var pathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(directoryPath).ConfigureAwait(false);
                string referenceDirectory = pathResult.StoragePath;
                
                // Check if reference directory exists
                if (!await _underlyingStorage.DirectoryExistsAsync(referenceDirectory, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
                
                // Check if dir.c9r file exists in the reference directory
                string dirC9rPath = Path.Combine(referenceDirectory, "dir.c9r");
                if (!await _underlyingStorage.FileExistsAsync(dirC9rPath, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
                
                // Optionally verify that the content directory also exists
                try
                {
                    var directoryMetadata = await _cryptomatorTranslator.LoadDirectoryMetadataFromDirC9rAsync(referenceDirectory, cancellationToken).ConfigureAwait(false);
                    string vaultDirPath = _vault.GetDirectoryPath(directoryMetadata);
                    string normalizedVaultDirPath = PathNormalizer.NormalizeVaultDirectoryPath(vaultDirPath);
                    string contentDirectory = PathNormalizer.CombineWithMountPoint(_vaultBasePath, normalizedVaultDirPath);
                    
                    return await _underlyingStorage.DirectoryExistsAsync(contentDirectory, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // If we can't load metadata, assume directory doesn't exist properly
                    return false;
                }
            }
            catch (Exception ex) when (!(ex is ArgumentException))
            {
                _logger?.LogError(ex, "Error checking Cryptomator directory existence: {DirectoryPath}", directoryPath);
                return false;
            }
        }

        /// <summary>
        /// Reads directory contents and returns decrypted file/directory names.
        /// This method translates virtual vault paths to storage paths and decrypts the contents.
        /// </summary>
        public override async Task<IEnumerable<FileObject>> ReadDirAsync(string virtualPath, bool readOnly = true, CancellationToken cancellationToken = default)
        {
            // Normalize the virtual path
            virtualPath = PathNormalizer.NormalizeVirtualPath(virtualPath);
            
            try
            {
                // Translate virtual path to storage path
                var pathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(virtualPath).ConfigureAwait(false);
                
                // For directories, we need to read from the content directory, not the reference directory
                // The pathResult.StoragePath for directories points to the reference directory
                // But we need to read the actual content from the content directory
                string contentDirectoryPath;
                UvfLib.Core.Api.DirectoryMetadata directoryMetadata;
                
                if (virtualPath == PathNormalizer.VirtualRoot)
                {
                    // Root directory - use the root content directory directly
                    contentDirectoryPath = pathResult.ContentDirectoryPath;
                    directoryMetadata = _vault.GetRootDirectoryMetadata();
                }
                else
                {
                    // For subdirectories, we need to load the directory metadata from dir.c9r
                    // and then get the actual content directory
                    string referenceDirectory = pathResult.StoragePath;
                    directoryMetadata = await _cryptomatorTranslator.LoadDirectoryMetadataFromDirC9rAsync(referenceDirectory, cancellationToken).ConfigureAwait(false);
                    
                    // Get the actual content directory where files are stored
                    string vaultDirPath = _vault.GetDirectoryPath(directoryMetadata);
                    string normalizedVaultDirPath = PathNormalizer.NormalizeVaultDirectoryPath(vaultDirPath);
                    contentDirectoryPath = PathNormalizer.CombineWithMountPoint(_vaultBasePath, normalizedVaultDirPath);
                }

                // Check if the content directory exists
                if (!await _underlyingStorage.DirectoryExistsAsync(contentDirectoryPath, cancellationToken).ConfigureAwait(false))
                {
                    throw new DirectoryNotFoundException($"Content directory not found: {contentDirectoryPath}");
                }

                // Read the encrypted directory contents using IStorage
                var encryptedItems = await _underlyingStorage.ReadDirAsync(contentDirectoryPath, readOnly, cancellationToken).ConfigureAwait(false);
                
                var fileObjects = new List<FileObject>();

                // Process each encrypted item
                foreach (var encryptedItem in encryptedItems)
                {
                    // Skip metadata files
                    if (IsMetadataFile(encryptedItem.Filename))
                    {
                        continue;
                    }

                    // For Cryptomator V8, process .c9r files/directories and .c9s shortened directories
                    if (!encryptedItem.Filename.EndsWith(".c9r") && 
                        !encryptedItem.Filename.EndsWith(".c9s"))
                    {
                        continue;
                    }

                    // Decrypt the filename based on filesystem type and extension
                    string decryptedName;
                    bool isDirectory = false;
                    
                    if (encryptedItem.IsDirectory && encryptedItem.Filename.EndsWith(".c9s"))
                    {
                        // This is a shortened item - need to determine if it's a file or directory
                        // by checking what's inside the .c9s directory
                        try
                        {
                            string originalEncryptedFilename = await ReadOriginalFilenameFromShortenedDirectoryAsync(
                                contentDirectoryPath, encryptedItem.Filename, cancellationToken).ConfigureAwait(false);
                            
                            decryptedName = await DecryptShortenedFilenameAsync(
                                encryptedItem.Filename, originalEncryptedFilename, directoryMetadata, cancellationToken).ConfigureAwait(false);
                            
                            // Determine if this shortened item is a file or directory
                            string shortenedDirPath = Path.Combine(contentDirectoryPath, encryptedItem.Filename);
                            string contentsFilePath = Path.Combine(shortenedDirPath, "contents.c9r");
                            string dirFilePath = Path.Combine(shortenedDirPath, "dir.c9r");
                            
                            if (await _underlyingStorage.FileExistsAsync(contentsFilePath, cancellationToken).ConfigureAwait(false))
                            {
                                // Contains contents.c9r -> it's a shortened file
                                isDirectory = false;
                            }
                            else if (await _underlyingStorage.FileExistsAsync(dirFilePath, cancellationToken).ConfigureAwait(false))
                            {
                                // Contains dir.c9r -> it's a shortened directory
                                isDirectory = true;
                            }
                            else
                            {
                                _logger?.LogWarning("Shortened directory {ShortenedName} contains neither contents.c9r nor dir.c9r", encryptedItem.Filename);
                                continue; // Skip malformed shortened item
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogWarning(ex, "Failed to decrypt shortened item name: {ShortenedName}", encryptedItem.Filename);
                            continue; // Skip this item if we can't decrypt it
                        }
                    }
                    else if (encryptedItem.Filename.EndsWith(".c9r"))
                    {
                        // This is a regular encrypted item - decrypt normally
                        decryptedName = _vault.DecryptFilename(encryptedItem.Filename, directoryMetadata);
                        isDirectory = encryptedItem.IsDirectory;
                    }
                    else
                    {
                        // Should not happen due to the filter above, but safety check
                        continue;
                    }
                    
                    string decryptedVirtualPath = PathNormalizer.JoinVirtualPath(virtualPath, decryptedName);

                    if (isDirectory)
                    {
                        // This is an encrypted subdirectory (reference directory or shortened directory)
                        var dirObject = new FileObject(decryptedVirtualPath)
                        {
                            IsDirectory = true,
                            Filename = decryptedName,
                            RealPath = decryptedVirtualPath,
                            VirtualPath = decryptedVirtualPath,
                            Size = 0,
                            CreationTime = encryptedItem.CreationTime,
                            LastModified = encryptedItem.LastModified,
                            LastAccessTime = encryptedItem.LastAccessTime,
                            SC = this
                        };
                        
                        fileObjects.Add(dirObject);
                        
                    }
                    else
                    {
                        // This is an encrypted file (regular or shortened)
                        long expectedDecryptedSize;
                        
                        if (encryptedItem.Filename.EndsWith(".c9s"))
                        {
                            // For shortened files, get size from contents.c9r
                            string shortenedDirPath = Path.Combine(contentDirectoryPath, encryptedItem.Filename);
                            string contentsFilePath = Path.Combine(shortenedDirPath, "contents.c9r");
                            var contentsFileInfo = await _underlyingStorage.GetFileInfoAsync(contentsFilePath, cancellationToken).ConfigureAwait(false);
                            expectedDecryptedSize = _vault.CalculateExpectedDecryptedSize(contentsFileInfo.Size);
                        }
                        else
                        {
                            // Regular file
                            expectedDecryptedSize = _vault.CalculateExpectedDecryptedSize(encryptedItem.Size);
                        }
                        
                        var fileObject = new FileObject(decryptedVirtualPath)
                        {
                            IsDirectory = false,
                            Filename = decryptedName,
                            RealPath = decryptedVirtualPath,
                            VirtualPath = decryptedVirtualPath,
                            Size = expectedDecryptedSize, // Show decrypted size to user
                            CreationTime = encryptedItem.CreationTime,
                            LastModified = encryptedItem.LastModified,
                            LastAccessTime = encryptedItem.LastAccessTime,
                            SC = this
                        };
                        
                        fileObjects.Add(fileObject);
                        
                    }

                }


                return fileObjects;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to read directory: {VirtualPath}", virtualPath);
                throw;
            }
        }

        /// <summary>
        /// Checks if a filename is a metadata file that should be skipped during directory enumeration.
        /// </summary>
        private bool IsMetadataFile(string filename)
        {
            return filename == "dirid.c9r" || filename == "dir.c9r" || filename == _vault.GetDirectoryMetadataFilename();
        }

        #endregion

        #region File Operations

        public override async Task<bool> FileExistsAsync(string filePath, CancellationToken cancellationToken = default)
        {
            // Normalize virtual path
            filePath = PathNormalizer.NormalizeVirtualPath(filePath);
            
            try
            {
                // Translate the virtual file path to the physical encrypted file path
                var pathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(filePath).ConfigureAwait(false);
                string encryptedFilePath = pathResult.StoragePath;
                
                // Check if this is a shortened file (stored as directory with contents.c9r)
                if (encryptedFilePath.EndsWith(".c9s"))
                {
                    // For shortened files, check if the .c9s directory exists and contains contents.c9r
                    if (!await _underlyingStorage.DirectoryExistsAsync(encryptedFilePath, cancellationToken).ConfigureAwait(false))
                    {
                        return false;
                    }
                    
                    string contentsFilePath = Path.Combine(encryptedFilePath, "contents.c9r");
                    return await _underlyingStorage.FileExistsAsync(contentsFilePath, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // Regular file - check if the encrypted file exists in underlying storage
                    return await _underlyingStorage.FileExistsAsync(encryptedFilePath, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!(ex is ArgumentException))
            {
                _logger?.LogError(ex, "Error checking Cryptomator file existence: {FilePath}", filePath);
                return false;
            }
        }

        public override async Task DeleteAsync(string filePath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();

            // Normalize virtual path
            filePath = PathNormalizer.NormalizeVirtualPath(filePath);
            
            try
            {
                // Translate the virtual file path to the physical encrypted file path
                var pathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(filePath).ConfigureAwait(false);
                string encryptedFilePath = pathResult.StoragePath;
                
                // Check if this is a shortened file
                using FileReservation reserved = await _underlyingFiles.ReserveAsync(FilesOf(encryptedFilePath), cancellationToken).ConfigureAwait(false);
                if (encryptedFilePath.EndsWith(".c9s"))
                {
                    // For shortened files, delete the entire .c9s directory
                    if (!await _underlyingStorage.DirectoryExistsAsync(encryptedFilePath, cancellationToken).ConfigureAwait(false))
                    {
                        throw new FileNotFoundException($"File not found: {filePath}");
                    }
                    
                    // Delete the entire shortened directory structure
                    await _underlyingFiles.DeleteDirectoryAsync(encryptedFilePath, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // Regular file - verify the file exists before attempting deletion
                    if (!await _underlyingStorage.FileExistsAsync(encryptedFilePath, cancellationToken).ConfigureAwait(false))
                    {
                        throw new FileNotFoundException($"File not found: {filePath}");
                    }
                    
                    // Delete the encrypted .c9r file
                    await _underlyingFiles.DeleteAsync(encryptedFilePath, cancellationToken).ConfigureAwait(false);
                }
                
            }
            catch (Exception ex) when (!(ex is FileNotFoundException || ex is ArgumentException))
            {
                _logger?.LogError(ex, "Error deleting Cryptomator file: {FilePath}", filePath);
                throw new IOException($"Failed to delete file '{filePath}': {ex.Message}", ex);
            }
        }

        public override async Task<FileObject?> TryGetFileInfoAsync(string filePath, CancellationToken cancellationToken = default)
        {
            // Normalize virtual path
            filePath = PathNormalizer.NormalizeVirtualPath(filePath);
            
            try
            {
                // Directories (incl. root) must report as a directory — the rest of this method is
                // file-oriented and would otherwise treat a directory as a missing file.
                if (filePath == PathNormalizer.VirtualRoot || await DirectoryExistsAsync(filePath, cancellationToken).ConfigureAwait(false))
                {
                    return new FileObject(filePath)
                    {
                        IsDirectory = true,
                        Filename = filePath == PathNormalizer.VirtualRoot ? "/" : Path.GetFileName(filePath),
                        RealPath = filePath,
                        VirtualPath = filePath,
                        Size = 0,
                        SC = this
                    };
                }

                // Translate the virtual file path to the physical encrypted file path
                var pathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(filePath).ConfigureAwait(false);
                string encryptedFilePath = pathResult.StoragePath;

                // A shortened file keeps its ciphertext in contents.c9r inside the .c9s directory.
                string ciphertextFilePath = encryptedFilePath.EndsWith(".c9s")
                    ? Path.Combine(encryptedFilePath, "contents.c9r")
                    : encryptedFilePath;
                var encryptedFileInfo = await _underlyingStorage.TryGetFileInfoAsync(ciphertextFilePath, cancellationToken).ConfigureAwait(false);
                if (encryptedFileInfo is null)
                {
                    return null;
                }

                // Calculate the decrypted size using VaultHandler
                long decryptedSize = _vault.CalculateExpectedDecryptedSize(encryptedFileInfo.Size);

                // Create virtual file object with decrypted information
                var virtualFileInfo = new FileObject(filePath)
                {
                    IsDirectory = false,
                    Filename = Path.GetFileName(filePath),
                    RealPath = filePath,
                    VirtualPath = filePath,
                    Size = decryptedSize,
                    CreationTime = encryptedFileInfo.CreationTime,
                    LastModified = encryptedFileInfo.LastModified,
                    LastAccessTime = encryptedFileInfo.LastAccessTime,
                    SC = this
                };
               return virtualFileInfo;
            }
            // A missing parent directory surfaces from path translation. It is still "not found": a wrapped
            // IOException here would make a FUSE layer report EIO, which fails "stat a not-yet-existing path".
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (!(ex is ArgumentException))
            {
                _logger?.LogError(ex, "Error getting Cryptomator file info: {FilePath}", filePath);
                throw new IOException($"Failed to get file info for '{filePath}': {ex.Message}", ex);
            }
        }

        public override async Task MoveAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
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

                // Check if source exists (could be file or directory)
                bool sourceIsFile = await FileExistsAsync(sourceFilePath, cancellationToken).ConfigureAwait(false);
                bool sourceIsDirectory = !sourceIsFile && await DirectoryExistsAsync(sourceFilePath, cancellationToken).ConfigureAwait(false);
                
                if (!sourceIsFile && !sourceIsDirectory)
                {
                    throw new FileNotFoundException($"Source not found: {sourceFilePath}");
                }

                // Check if destination already exists
                bool destIsFile = await FileExistsAsync(destinationFilePath, cancellationToken).ConfigureAwait(false);
                bool destIsDirectory = !destIsFile && await DirectoryExistsAsync(destinationFilePath, cancellationToken).ConfigureAwait(false);
                
                if ((destIsFile || destIsDirectory) && !overwrite)
                {
                    throw new IOException($"Destination already exists and overwrite is false: {destinationFilePath}");
                }

                if (sourceIsFile)
                {
                    // Moving a file
                    await MoveFileAsync(sourceFilePath, destinationFilePath, overwrite, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // Moving a directory - this is complex for Cryptomator due to the 4-component structure
                    await MoveDirectoryAsync(sourceFilePath, destinationFilePath, overwrite, cancellationToken).ConfigureAwait(false);
                }
                
            }
            catch (Exception ex) when (!(ex is ArgumentException || ex is FileNotFoundException || ex is IOException))
            {
                _logger?.LogError(ex, "Error moving Cryptomator item: {SourcePath} -> {DestinationPath}", sourceFilePath, destinationFilePath);
                throw new IOException($"Failed to move '{sourceFilePath}' to '{destinationFilePath}': {ex.Message}", ex);
            }
        }

        /// <summary>Keeps the directory of a new file from being removed until the result is disposed.</summary>
        /// <param name="virtualPath">The new file.</param>
        /// <param name="storedPath">Where it was found to belong.</param>
        /// <param name="removals">The <see cref="DirectoryGates.Removals"/> before that.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">The directory has been deleted meanwhile.</exception>
        private async Task<IDisposable> KeepParentAsync(string virtualPath, string storedPath, long removals, CancellationToken cancellationToken)
        {
            IDisposable gate = _structure.Gates.EnterToCreate(Path.GetDirectoryName(storedPath)!);
            try
            {
                if (_structure.Gates.Removals != removals
                    && await GetStoredPathAsync(virtualPath, cancellationToken).ConfigureAwait(false) != storedPath)
                {
                    throw new DirectoryNotFoundException("The directory was deleted by somebody else.");
                }

                return gate;
            }
            catch
            {
                gate.Dispose();
                throw;
            }
        }

        /// <summary>What an open file can be known by: its own path, and for a shortened name the file in its folder.</summary>
        private static string[] FilesOf(string storedPath) => storedPath.EndsWith(".c9s", StringComparison.Ordinal)
            ? [storedPath, Path.Combine(storedPath, "contents.c9r")]
            : [storedPath];

        private async Task MoveFileAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken)
        {
            // Translate both paths to encrypted storage paths
            long removals = _structure.Gates.Removals;
            var sourcePathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(sourceFilePath).ConfigureAwait(false);
            var destPathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(destinationFilePath).ConfigureAwait(false);
            
            string sourceEncryptedPath = sourcePathResult.StoragePath;
            string destEncryptedPath = destPathResult.StoragePath;
            
            // Use underlying storage to move the encrypted file
            using FileReservation reserved = await _underlyingFiles.ReserveAsync(
                [.. FilesOf(sourceEncryptedPath), .. FilesOf(destEncryptedPath)], cancellationToken).ConfigureAwait(false);
            using IDisposable gate = await KeepParentAsync(destinationFilePath, destEncryptedPath, removals, cancellationToken).ConfigureAwait(false);
            await _underlyingFiles.SaveBeforeMoveAsync(sourceEncryptedPath, cancellationToken).ConfigureAwait(false);
            await _underlyingFiles.MoveAsync(sourceEncryptedPath, destEncryptedPath, overwrite, cancellationToken).ConfigureAwait(false);
        }

        private async Task MoveDirectoryAsync(string sourceDirectoryPath, string destinationDirectoryPath, bool overwrite, CancellationToken cancellationToken)
        {
            using IDisposable entered = await _structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
            if (!await DirectoryExistsAsync(sourceDirectoryPath, cancellationToken).ConfigureAwait(false))
            {
                throw new FileNotFoundException($"Source not found: {sourceDirectoryPath}"); // moved or deleted meanwhile
            }

            // A Cryptomator directory is a reference folder (<encrypted name>.c9r or <hash>.c9s, holding dir.c9r)
            // in the parent's content directory, plus a content directory d/XX/YYYY derived from its id. Only the
            // reference folder depends on the name and parent, so only it moves; the content stays where it is.
            if (!await PrepareDirectoryMoveAsync(sourceDirectoryPath, destinationDirectoryPath, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await _cryptomatorTranslator.MoveDirectoryReferenceAsync(sourceDirectoryPath, destinationDirectoryPath, cancellationToken).ConfigureAwait(false);
        }

        #endregion

        #region Stream Operations Override

        /// <summary>
        /// Opens a file for writing, handling Cryptomator's shortened filename structure
        /// </summary>
        public override async Task<Stream> OpenWriteAsync(string virtualPath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            if (_disposed) throw new ObjectDisposedException(nameof(CryptomatorStorageDecorator));
            
            try
            {
                // 1. Ensure parent directory exists for the virtual path
                string? parentDir = Path.GetDirectoryName(virtualPath);
                if (!string.IsNullOrEmpty(parentDir) && parentDir != "/" && !await DirectoryExistsAsync(parentDir, cancellationToken).ConfigureAwait(false))
                {
                    await CreateDirectoryAsync(parentDir, cancellationToken).ConfigureAwait(false);
                }
                
                // 2. Translate virtual path to physical path
                long removals = _structure.Gates.Removals;
                var pathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(virtualPath).ConfigureAwait(false);
                string physicalPath = pathResult.StoragePath;
                
                // 3. Check if this is a shortened filename (path ends with .c9s and requires directory creation)
                if (physicalPath.EndsWith(".c9s") && pathResult.RequiresDirectoryCreation)
                {
                    // This is a shortened filename - create the proper directory structure
                    using IDisposable gate = await KeepParentAsync(virtualPath, physicalPath, removals, cancellationToken).ConfigureAwait(false);
                    return await CreateShortenedFileStreamAsync(virtualPath, physicalPath, pathResult, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // Regular file - use base implementation
                    return await base.OpenWriteAsync(virtualPath, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error opening Cryptomator file for writing: {VirtualPath}", virtualPath);
                throw new IOException($"Failed to open file '{virtualPath}' for writing: {ex.Message}", ex);
            }
        }

        /// <inheritdoc/>
        private protected override async Task CreateFileAsync(string virtualPath, CancellationToken cancellationToken)
        {
            string path = await GetStoredPathAsync(virtualPath, cancellationToken).ConfigureAwait(false);
            if (!path.EndsWith(".c9s", StringComparison.Ordinal))
            {
                await base.CreateFileAsync(virtualPath, cancellationToken).ConfigureAwait(false);
                return;
            }

            // Only this method makes the folder of a shortened name.
            await using Stream created = await OpenWriteAsync(virtualPath, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Opens a file for reading, handling Cryptomator's shortened filename structure
        /// </summary>
        public override async Task<Stream> OpenReadAsync(string virtualPath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            if (_disposed) throw new ObjectDisposedException(nameof(CryptomatorStorageDecorator));
            
            try
            {
                // 1. Translate virtual path to physical path
                var pathResult = await _cryptomatorTranslator.TranslateToStoragePathAsync(virtualPath).ConfigureAwait(false);
                string physicalPath = pathResult.StoragePath;
                
                // 2. Check if this is a shortened filename (path ends with .c9s and requires directory creation)
                if (physicalPath.EndsWith(".c9s") && pathResult.RequiresDirectoryCreation)
                {
                    // This is a shortened filename - read from the contents.c9r file
                    return await OpenShortenedFileStreamAsync(physicalPath, pathResult, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // Regular file - use base implementation
                    return await base.OpenReadAsync(virtualPath, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error opening Cryptomator file for reading: {VirtualPath}", virtualPath);
                throw new IOException($"Failed to open file '{virtualPath}' for reading: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Opens a stream for reading from a shortened filename structure
        /// </summary>
        private async Task<Stream> OpenShortenedFileStreamAsync(
            string shortenedDirectoryPath, 
            VaultPathResult pathResult, 
            CancellationToken cancellationToken)
        {
            // The shortenedDirectoryPath already points to the .c9s directory
            // No need to remove extension - it's already the directory path
            
            // Open the contents.c9r file for reading
            string contentsFilePath = Path.Combine(shortenedDirectoryPath, "contents.c9r");
            using StoredFileTarget target = await ReserveShortenedFileAsync(contentsFilePath, cancellationToken).ConfigureAwait(false);
            
            if (!await _underlyingStorage.FileExistsAsync(contentsFilePath, cancellationToken).ConfigureAwait(false))
            {
                throw new FileNotFoundException($"Shortened file contents not found: {contentsFilePath}");
            }
            
            // Get underlying stream and wrap with decryption
            return await OpenStreamAsync(target, OpenFlags.ReadOnly, VaultFileUse.Read, cancellationToken).ConfigureAwait(false);
        }

        private async Task<StoredFileTarget> ReserveShortenedFileAsync(string contentsFilePath, CancellationToken cancellationToken)
            => new(contentsFilePath, await _underlyingFiles.ReserveAsync([contentsFilePath], cancellationToken).ConfigureAwait(false));

        /// <summary>
        /// Creates a stream for writing to a shortened filename structure
        /// </summary>
        private async Task<Stream> CreateShortenedFileStreamAsync(
            string virtualPath, 
            string shortenedDirectoryPath, 
            VaultPathResult pathResult, 
            CancellationToken cancellationToken)
        {
            // The shortenedDirectoryPath already points to the .c9s directory
            // No need to remove extension - it's already the directory path
            string contentsFilePath = Path.Combine(shortenedDirectoryPath, "contents.c9r");
            using StoredFileTarget target = await ReserveShortenedFileAsync(contentsFilePath, cancellationToken).ConfigureAwait(false);
            
            // 1. Create the shortened directory (.c9s directory)
            if (!await _underlyingStorage.DirectoryExistsAsync(shortenedDirectoryPath, cancellationToken).ConfigureAwait(false))
            {
                await _underlyingStorage.CreateDirectoryAsync(shortenedDirectoryPath, cancellationToken).ConfigureAwait(false);
            }
            
            // 2. Create the name.c9s file with the original encrypted filename
            string nameFilePath = Path.Combine(shortenedDirectoryPath, "name.c9s");
            if (!await _underlyingStorage.FileExistsAsync(nameFilePath, cancellationToken).ConfigureAwait(false))
            {
                // Get the original encrypted filename from the path translator
                string originalEncryptedFilename = await GetOriginalEncryptedFilenameAsync(virtualPath, pathResult, cancellationToken).ConfigureAwait(false);
                await WriteOriginalFilenameToNameFileAsync(nameFilePath, originalEncryptedFilename, cancellationToken).ConfigureAwait(false);
            }
            
            // 3. Open the contents.c9r file for writing. It replaces an existing one, whose blocks have another key.
            return await OpenStreamAsync(target, OpenFlags.Create | OpenFlags.WriteOnly | OpenFlags.Truncate, VaultFileUse.WriteSequential, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Gets the full encrypted filename for a virtual path (the complete encrypted filename that would be used without shortening)
        /// This is used for storing in name.c9s files
        /// </summary>
        private async Task<string> GetFullEncryptedFilenameAsync(
            string virtualPath, 
            VaultPathResult pathResult, 
            CancellationToken cancellationToken)
        {
            // Extract the filename from the virtual path
            string filename = Path.GetFileName(virtualPath);
            
            // Encrypt the filename using the parent directory metadata
            if (pathResult.ParentMetadata == null)
            {
                throw new InvalidOperationException($"Parent metadata not available for path: {virtualPath}");
            }
            
            // Get the encrypted filename from the vault
            string encryptedFilename = _vault.EncryptFilename(filename, pathResult.ParentMetadata);
            
            // The vault should return the encrypted filename with .c9r extension
            // If it returns .c9s, it means the vault is applying shortening, but we want the full name
            if (encryptedFilename.EndsWith(".c9s"))
            {
                // Convert back to what the .c9r filename would have been
                // This is a workaround for the vault applying shortening internally
                string baseEncrypted = encryptedFilename.Substring(0, encryptedFilename.Length - 4);
                return baseEncrypted + ".c9r";
            }
            
            // If it already ends with .c9r, return as-is
            if (encryptedFilename.EndsWith(".c9r"))
            {
                return encryptedFilename;
            }
            
            // If it doesn't have an extension, add .c9r
            return encryptedFilename + ".c9r";
        }

        /// <summary>
        /// Determines if a filename needs shortening according to Cryptomator specification
        /// </summary>
        private bool NeedsShortening(string encryptedFilenameWithExtension)
        {
            return encryptedFilenameWithExtension.Length > 220;
        }

        /// <summary>
        /// Creates a shortened directory name from a long encrypted filename
        /// </summary>
        private string CreateShortenedDirectoryName(string longEncryptedFilename)
        {
            // Use the NameShorteningHelper from the Core library
            return NameShorteningHelper.CreateShortenedDirectoryName(longEncryptedFilename);
        }

        /// <summary>
        /// Gets the shortened encrypted filename for a virtual path (for use as directory names)
        /// This is used for creating .c9s directory names
        /// </summary>
        private async Task<string> GetShortenedEncryptedFilenameAsync(
            string virtualPath, 
            VaultPathResult pathResult, 
            CancellationToken cancellationToken)
        {
            // For shortened filenames, we can use the vault's method which applies shortening
            string filename = Path.GetFileName(virtualPath);
            
            if (pathResult.ParentMetadata == null)
            {
                throw new InvalidOperationException($"Parent metadata not available for path: {virtualPath}");
            }
            
            string encryptedFilename = _vault.EncryptFilename(filename, pathResult.ParentMetadata);
            
            // Convert .c9r to .c9s for shortened directory names
            if (encryptedFilename.EndsWith(".c9r"))
            {
                encryptedFilename = encryptedFilename.Substring(0, encryptedFilename.Length - 4) + ".c9s";
            }
            
            return encryptedFilename;
        }

        /// <summary>
        /// Gets the original encrypted filename for a virtual path (legacy method)
        /// </summary>
        private async Task<string> GetOriginalEncryptedFilenameAsync(
            string virtualPath, 
            VaultPathResult pathResult, 
            CancellationToken cancellationToken)
        {
            // Use the full encrypted filename method
            return await GetFullEncryptedFilenameAsync(virtualPath, pathResult, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Writes the original encrypted filename to the name.c9s file
        /// </summary>
        private async Task WriteOriginalFilenameToNameFileAsync(
            string nameFilePath, 
            string originalEncryptedFilename, 
            CancellationToken cancellationToken)
        {
            // The name.c9s file contains the original encrypted filename as PLAINTEXT
            // The originalEncryptedFilename is already encrypted, so we just store it as-is
            byte[] originalFilenameBytes = System.Text.Encoding.UTF8.GetBytes(originalEncryptedFilename);
            
            // Open the name.c9s file for writing and write as plaintext
            var nameFileHandle = await _underlyingStorage.OpenAsync(nameFilePath, OpenFlags.Create | OpenFlags.WriteOnly, cancellationToken).ConfigureAwait(false);
            
            try
            {
                // Write the encrypted filename as plaintext (no additional encryption)
                IntPtr dataPtr = System.Runtime.InteropServices.Marshal.AllocHGlobal(originalFilenameBytes.Length);
                try
                {
                    System.Runtime.InteropServices.Marshal.Copy(originalFilenameBytes, 0, dataPtr, originalFilenameBytes.Length);
                    await _underlyingStorage.WriteAsync(nameFilePath, nameFileHandle, 0, originalFilenameBytes.Length, dataPtr, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(dataPtr);
                }
            }
            finally
            {
                await _underlyingStorage.CloseAsync(nameFilePath, nameFileHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        #endregion

    }
} 