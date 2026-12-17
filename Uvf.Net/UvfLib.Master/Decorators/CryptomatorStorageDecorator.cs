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
        private readonly StorageLinks _links;
        private readonly CryptomatorEntryInspector _inspector;
        private readonly CryptomatorDirectoryRemover _remover;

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
            _links = new StorageLinks(underlyingStorage, _vaultBasePath);
            _inspector = new CryptomatorEntryInspector(underlyingStorage, vault, _vaultBasePath);
            var planner = new CryptomatorDeletionPlanner(underlyingStorage, _links, _inspector, logger);
            _remover = new CryptomatorDirectoryRemover(underlyingStorage, _links, _inspector, planner, _underlyingFiles, _structure, logger);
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

            try
            {
                directoryPath = CryptomatorPath.Normalize(directoryPath);
                using IDisposable entered = await _structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                await ClearLeftoverAtAsync(directoryPath, cancellationToken).ConfigureAwait(false);
                await _cryptomatorTranslator.CreateDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to create directory '{directoryPath}': {ex.Message}", ex);
            }
        }

        #endregion

        #region File Operations

        public override async Task DeleteAsync(string filePath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();

            try
            {
                filePath = CryptomatorPath.Normalize(filePath);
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
            try
            {
                filePath = CryptomatorPath.Normalize(filePath);
                // Directories (incl. root) must report as a directory — the rest of this method is
                // file-oriented and would otherwise treat a directory as a missing file.
                if (filePath == PathNormalizer.VirtualRoot || await DirectoryExistsAsync(filePath, cancellationToken).ConfigureAwait(false))
                {
                    return new FileObject(filePath)
                    {
                        IsDirectory = true,
                        Filename = filePath == PathNormalizer.VirtualRoot ? "/" : CryptomatorPath.NameOf(filePath),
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
                    Filename = CryptomatorPath.NameOf(filePath),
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
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UvfLib.Core.Api.InvalidNameException)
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
                sourceFilePath = CryptomatorPath.Normalize(sourceFilePath);
                destinationFilePath = CryptomatorPath.Normalize(destinationFilePath);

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
            await ClearLeftoverForFileAsync(destinationFilePath, destEncryptedPath, cancellationToken).ConfigureAwait(false);
            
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

            await ClearLeftoverAtAsync(destinationDirectoryPath, cancellationToken).ConfigureAwait(false);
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
                string parentDir = ParentPathOf(virtualPath) ?? CryptomatorPath.Root;
                if (parentDir != CryptomatorPath.Root && !await DirectoryExistsAsync(parentDir, cancellationToken).ConfigureAwait(false))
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
                    await ClearLeftoverForFileAsync(virtualPath, physicalPath, cancellationToken).ConfigureAwait(false);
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
            string filename = CryptomatorPath.NameOf(CryptomatorPath.Normalize(virtualPath));
            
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
            string filename = CryptomatorPath.NameOf(CryptomatorPath.Normalize(virtualPath));
            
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