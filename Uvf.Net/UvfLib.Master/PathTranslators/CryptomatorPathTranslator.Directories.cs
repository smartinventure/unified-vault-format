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
    /// <summary>Creates the folders, dir.c9r and content directories of new Cryptomator v8 directories.</summary>
    public partial class CryptomatorPathTranslator
    {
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
                if (await _underlyingStorage.FileExistsAsync(Path.Combine(subDirReferenceDir, CryptomatorFolderFiles.Directory), cancellationToken).ConfigureAwait(false))
                {
                    currentDirMetadata = await LoadDirectoryMetadataFromDirC9rAsync(subDirReferenceDir, cancellationToken).ConfigureAwait(false);

                    // A directory whose content directory is missing (Cryptomator deletes that first) gets an empty one.
                    if (!await _underlyingStorage.DirectoryExistsAsync(ContentDirOf(currentDirMetadata), cancellationToken).ConfigureAwait(false))
                    {
                        await CreateContentDirectoryAsync(currentDirMetadata, cancellationToken).ConfigureAwait(false);
                    }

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
                string dirC9rPath = Path.Combine(subDirReferenceDir, CryptomatorFolderFiles.Directory);
                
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
                
                await CreateContentDirectoryAsync(subDirMetadata, cancellationToken).ConfigureAwait(false);

                // Move to the next level
                currentDirMetadata = subDirMetadata;
            }
        }

        /// <summary>Creates the content directory of a directory with its dirid.c9r, the encrypted ID backup.</summary>
        private async Task CreateContentDirectoryAsync(DirectoryMetadata subDirMetadata, CancellationToken cancellationToken)
        {
            // 5. Create actual content directory
            string vaultDirPath = _vault.GetDirectoryPath(subDirMetadata);
            // Use PathNormalizer for consistent path handling
            string normalizedVaultDirPath = PathNormalizer.NormalizeVaultDirectoryPath(vaultDirPath);
            string actualContentPath = PathNormalizer.CombineWithMountPoint(_vaultBasePath, normalizedVaultDirPath);
            await StorageDirectory.CreateWithParentsAsync(_underlyingStorage, actualContentPath, cancellationToken).ConfigureAwait(false);
            
            // 6. Create dirid.c9r in content directory (encrypted own UUID)
            // CRITICAL: Root directory has empty dirid.c9r, subdirectories have their own UUID
            string diridFilePath = Path.Combine(actualContentPath, CryptomatorFolderFiles.DirectoryIdBackup);
            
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
        }
    }
}
