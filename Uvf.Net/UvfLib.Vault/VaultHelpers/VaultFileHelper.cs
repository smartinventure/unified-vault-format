// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.


using System;
using System.IO;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;
using UvfLib.Core.Api;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Provides helper methods for file operations within a vault, including size calculations
    /// and other file-related utilities.
    /// </summary>
    internal static class VaultFileHelper
    {
        /// <summary>
        /// Calculates the cleartext size to show for an encrypted file of the given size.
        /// </summary>
        /// <param name="encryptedFileSize">The size of the encrypted file in bytes</param>
        /// <param name="layout">The block layout of the vault's format</param>
        /// <returns>The cleartext size in bytes</returns>
        /// <exception cref="ArgumentException">Cryptomator v8 only: no file has this size</exception>
        public static long CalculateExpectedDecryptedSize(long encryptedFileSize, BlockLayout layout)
        {
            if (layout.HasEofBlock)
            {
                // A truncated file must stay visible, so that it can be overwritten or deleted.
                return layout.CleartextLengthForListing(encryptedFileSize);
            }

            // An empty cleartext file is stored either as a 0-byte file (header not yet written) or as the header alone.
            if (encryptedFileSize == 0 || encryptedFileSize == BlockLayout.FileHeaderSize)
            {
                return 0;
            }

            long body = encryptedFileSize - BlockLayout.FileHeaderSize;
            if (body < 0)
            {
                throw new ArgumentException("Encrypted file size is too small to be valid", nameof(encryptedFileSize));
            }

            long chunks = (body + layout.CiphertextSize - 1) / layout.CiphertextSize;
            long expectedSize = body - chunks * BlockLayout.BlockOverhead;
            if (expectedSize < 0)
            {
                throw new ArgumentException("Invalid encrypted file size or corrupted file", nameof(encryptedFileSize));
            }

            return expectedSize;
        }

        /// <summary>
        /// Checks if a file exists in the vault by traversing the encrypted directory structure.
        /// </summary>
        /// <param name="cryptor">The cryptor instance</param>
        /// <param name="vaultBasePath">The base path of the vault</param>
        /// <param name="plaintextFilePath">The plaintext file path to check (e.g., "/myFolder/file.txt")</param>
        /// <returns>True if the file exists, false otherwise</returns>
        public static bool FileExists(Cryptor cryptor, string vaultBasePath, string plaintextFilePath)
        {
            if (cryptor?.DirectoryContentCryptor() == null) throw new InvalidOperationException("Directory cryptor not available.");
            if (string.IsNullOrEmpty(vaultBasePath)) throw new ArgumentException("Vault base path cannot be null or empty", nameof(vaultBasePath));
            if (string.IsNullOrEmpty(plaintextFilePath)) throw new ArgumentException("File path cannot be null or empty", nameof(plaintextFilePath));

            try
            {
                // Normalize the path - remove leading/trailing slashes
                string normalizedPath = plaintextFilePath.Trim('/');
                if (string.IsNullOrEmpty(normalizedPath))
                {
                    // Empty path is not a valid file
                    return false;
                }

                // Split into directory path and filename
                string directoryPath;
                string fileName;
                
                int lastSlashIndex = normalizedPath.LastIndexOf('/');
                if (lastSlashIndex == -1)
                {
                    // File is in the root directory
                    directoryPath = "";
                    fileName = normalizedPath;
                }
                else
                {
                    directoryPath = normalizedPath.Substring(0, lastSlashIndex);
                    fileName = normalizedPath.Substring(lastSlashIndex + 1);
                }

                // Traverse to the parent directory
                var directoryResult = VaultDirectoryHelper.TraverseToDirectory(cryptor, vaultBasePath, "/" + directoryPath);
                if (!directoryResult.HasValue)
                {
                    // Parent directory doesn't exist
                    return false;
                }

                var (directoryMetadata, directoryPhysicalPath) = directoryResult.Value;

                // Encrypt the filename using the parent directory's metadata
                string encryptedFileName = VaultDirectoryHelper.EncryptFilenameInternal(cryptor, directoryMetadata, fileName);
                string encryptedFilePath = Path.Combine(directoryPhysicalPath, encryptedFileName);

                // Check if the encrypted file exists and is actually a file (not a directory)
                return File.Exists(encryptedFilePath);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
} 