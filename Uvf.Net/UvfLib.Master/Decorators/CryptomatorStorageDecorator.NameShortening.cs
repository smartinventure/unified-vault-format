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
    public partial class CryptomatorStorageDecorator
    {
        #region Name Shortening Support

        /// <summary>
        /// As in cryptofs (LongFileNameProvider, MAX_FILENAME_BUFFER_SIZE): a larger name.c9s is not read. "No sane person
        /// gives a file a 10kb long name", and a hostile one must not fill the memory.
        /// </summary>
        private const int MaxInflatedNameSize = 10 * 1024;

        /// <summary>
        /// Reads the original encrypted filename from a shortened directory's name.c9s file: all of it, at most
        /// <see cref="MaxInflatedNameSize"/> bytes, as plain UTF-8 text.
        /// </summary>
        /// <param name="contentDirectoryPath">The content directory path where the shortened directory is located</param>
        /// <param name="shortenedDirectoryName">The shortened directory name (e.g., "ABC123.c9s")</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>The original long encrypted filename</returns>
        /// <exception cref="FileNotFoundException">There is no name.c9s.</exception>
        /// <exception cref="InvalidDataException">The name.c9s is empty, holds only white space, or is too large.</exception>
        private async Task<string> ReadOriginalFilenameFromShortenedDirectoryAsync(
            string contentDirectoryPath,
            string shortenedDirectoryName,
            CancellationToken cancellationToken)
        {
            string nameFilePath = Path.Combine(contentDirectoryPath, shortenedDirectoryName, CryptomatorFolderFiles.InflatedName);
            FileObject info = await _underlyingStorage.TryGetFileInfoAsync(nameFilePath, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException($"Name file not found in shortened directory: {nameFilePath}");
            if (info.IsDirectory || info.Size <= 0 || info.Size > MaxInflatedNameSize)
            {
                throw new InvalidDataException($"Name file is empty or larger than {MaxInflatedNameSize} bytes: {nameFilePath}");
            }

            byte[] content = await StorageFileContent.ReadAtMostAsync(_underlyingStorage, nameFilePath, (int)info.Size, cancellationToken).ConfigureAwait(false);
            string originalFilename = Encoding.UTF8.GetString(content).Trim();
            if (originalFilename.Length == 0)
            {
                throw new InvalidDataException($"Name file contains empty filename: {nameFilePath}");
            }

            return originalFilename;
        }

        /// <summary>
        /// Decrypts a shortened filename using the original encrypted filename.
        /// </summary>
        /// <param name="shortenedDirectoryName">The shortened directory name</param>
        /// <param name="originalEncryptedFilename">The original long encrypted filename</param>
        /// <param name="directoryMetadata">The directory metadata for decryption context</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>The decrypted filename</returns>
        private async Task<string> DecryptShortenedFilenameAsync(
            string shortenedDirectoryName,
            string originalEncryptedFilename,
            UvfLib.Core.Api.DirectoryMetadata directoryMetadata,
            CancellationToken cancellationToken)
        {
            // Note: We don't validate the shortened name against the original filename
            // because Cryptomator's shortening algorithm uses a hash/truncation method
            // that doesn't allow for simple reverse validation

            // The originalEncryptedFilename should include the .c9r extension
            if (!originalEncryptedFilename.EndsWith(CryptomatorFolderFiles.EncryptedSuffix, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Original encrypted filename should end with .c9r extension: '{originalEncryptedFilename}'");
            }

            // Decrypt the original filename - the VaultHandler should properly handle the .c9r extension
            return _vault.DecryptFilename(originalEncryptedFilename, directoryMetadata);
        }

        /// <summary>
        /// Writes the original encrypted filename to a shortened directory's name.c9s file.
        /// </summary>
        /// <param name="contentDirectoryPath">The content directory path</param>
        /// <param name="shortenedDirectoryName">The shortened directory name</param>
        /// <param name="originalEncryptedFilename">The original long encrypted filename to store</param>
        /// <param name="cancellationToken">Cancellation token</param>
        private async Task WriteOriginalFilenameToShortenedDirectoryAsync(
            string contentDirectoryPath,
            string shortenedDirectoryName,
            string originalEncryptedFilename,
            CancellationToken cancellationToken)
        {
            string shortenedDirectoryPath = Path.Combine(contentDirectoryPath, shortenedDirectoryName);
            
            // Ensure the shortened directory exists
            if (!await _underlyingStorage.DirectoryExistsAsync(shortenedDirectoryPath, cancellationToken).ConfigureAwait(false))
            {
                await _underlyingStorage.CreateDirectoryAsync(shortenedDirectoryPath, cancellationToken).ConfigureAwait(false);
            }

            string nameFilePath = NameShorteningHelper.GetInflatedNameFilePath(shortenedDirectoryName);
            string fullNameFilePath = Path.Combine(contentDirectoryPath, nameFilePath);

            // Write the original filename to the name.c9s file
            byte[] filenameBytes = Encoding.UTF8.GetBytes(originalEncryptedFilename);
            
            IntPtr fileHandle = await _underlyingStorage.OpenAsync(fullNameFilePath, OpenFlags.Create | OpenFlags.WriteOnly, cancellationToken).ConfigureAwait(false);
            try
            {
                IntPtr dataPtr = System.Runtime.InteropServices.Marshal.AllocHGlobal(filenameBytes.Length);
                try
                {
                    System.Runtime.InteropServices.Marshal.Copy(filenameBytes, 0, dataPtr, filenameBytes.Length);
                    await _underlyingStorage.WriteAsync(nameFilePath, fileHandle, 0, filenameBytes.Length, dataPtr, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(dataPtr);
                }
            }
            finally
            {
                await _underlyingStorage.CloseAsync(fullNameFilePath, fileHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Extracts the directory ID from directory metadata for use with DirectoryContentCryptor methods.
        /// </summary>
        /// <param name="directoryMetadata">The directory metadata</param>
        /// <returns>The Base64Url encoded directory ID</returns>
        private string GetDirectoryIdFromMetadata(UvfLib.Core.Api.DirectoryMetadata directoryMetadata)
        {
            // For Cryptomator V8, we need to extract the directory ID
            // This is implementation-specific and may need adjustment based on the actual metadata structure
            if (directoryMetadata is UvfLib.Core.CryptomatorV8.DirectoryMetadataImpl cryptomatorMetadata)
            {
                return Convert.ToBase64String(cryptomatorMetadata.DirIdBytes())
                    .Replace('+', '-')
                    .Replace('/', '_')
                    .TrimEnd('=');
            }
            
            throw new NotSupportedException("Directory metadata type not supported for name shortening");
        }

        #endregion
    }
}
