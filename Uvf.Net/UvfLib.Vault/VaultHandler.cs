// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.


using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;
using UvfLib.Core.CryptomatorV8;
using UvfLib.Vault.VaultHelpers; // Added for VaultKeyHelper
using System.Buffers.Binary; // Added for BinaryPrimitives
using CryptoOps = UvfLib.Core.Common.CryptographicOperations;
using JwtBase64Url = Jose.Base64Url; // Alias for JWT Base64Url operations

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("UvfLib.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TitanVault")]

namespace UvfLib.Vault
{
    /// <summary>
    /// Main entry point for vault operations.
    /// Provides high-level methods for creating, loading, and managing encrypted vaults.
    /// Handles both UVF and Cryptomator V8 vault formats.
    /// </summary>
    public sealed partial class VaultHandler : IDisposable
    {
        private readonly UvfLib.Core.Api.Cryptor _cryptor;
        private readonly UvfLib.Core.Common.PerpetualMasterkey? _perpetualMasterkey; // Cryptomator only
        private readonly UVFMasterkeyImpl? _uvfMasterkey; // UVF only
        private static readonly RandomNumberGenerator CsPrng = RandomNumberGenerator.Create(); // Static instance for loading
        private bool _disposed = false;

        /// <summary>How long to wait for another handle's unfinished write when a UVF file is opened.</summary>
        internal FileChangeTiming FileChangeTiming { get; set; } = FileChangeTiming.Default;

        /// <summary>
        /// Gets the file content cryptor.
        /// </summary>
        /// <exception cref="InvalidOperationException">If the cryptor or file content cryptor is not available.</exception>
        public IFileContentCryptor FileContentCryptor
        {
            get
            {
                if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
                if (_cryptor == null) throw new InvalidOperationException("Cryptor not initialized.");
                var fcCryptor = _cryptor.FileContentCryptor();
                if (fcCryptor == null) throw new InvalidOperationException("File content cryptor not available.");
                return fcCryptor;
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="VaultHandler"/> class.
        /// Private constructor to force usage of static factory methods like Load.
        /// </summary>
        /// <param name="cryptor">The initialized cryptor for this vault.</param>
        /// <param name="masterkey">The underlying masterkey.</param>
        private VaultHandler(UvfLib.Core.Api.Cryptor cryptor, UvfLib.Core.Common.PerpetualMasterkey masterkey)
        {
            _cryptor = cryptor ?? throw new ArgumentNullException(nameof(cryptor));
            _perpetualMasterkey = masterkey ?? throw new ArgumentNullException(nameof(masterkey));
        }

        private VaultHandler(UvfLib.Core.V3.CryptorImpl cryptor, UVFMasterkeyImpl masterkey)
        {
            _cryptor = cryptor;
            _uvfMasterkey = masterkey;
        }

        private UVFMasterkeyImpl UvfMasterkey
            => _uvfMasterkey ?? throw new InvalidOperationException("This is only supported for UVF vaults.");

        /// <summary>
        /// Releases all resources used by the Vault.
        /// </summary>
        public void Dispose()
        {
            if (!_disposed)
            {
                // Dispose the masterkeys
                _perpetualMasterkey?.Dispose();
                _uvfMasterkey?.Dispose();

                // Dispose the cryptor if it implements IDisposable
                if (_cryptor is IDisposable cryptorDisposable)
                {
                    cryptorDisposable.Dispose();
                }

                _disposed = true;
            }
        }


        /// <summary>
        /// Returns a Stream that encrypts data as it is written to the underlying output stream.
        /// Handles file header creation and chunk encryption automatically.
        /// </summary>
        /// <param name="outputStream">The stream to write the encrypted data (header + content) to.</param>
        /// <param name="leaveOpen">Whether to leave the underlying outputStream open when the encrypting stream is disposed.</param>
        /// <returns>A Stream wrapper that performs encryption.</returns>
        /// <exception cref="ArgumentNullException">If outputStream is null.</exception>
        /// <exception cref="ArgumentException">If outputStream is not writable.</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly.</exception>
        public Stream GetEncryptingStream(Stream outputStream, bool leaveOpen = false)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            return new VaultHelpers.EncryptingStream(_cryptor, outputStream, leaveOpen);
        }

        public Stream GetEncryptingStreamWithExistingHeader(Stream outputStream, bool leaveOpen = false)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (outputStream == null) throw new ArgumentNullException(nameof(outputStream));
            if (!outputStream.CanWrite) throw new ArgumentException("Output stream must be writable", nameof(outputStream));

            // CRITICAL FIX: Always read header from the beginning of the stream
            long originalPosition = outputStream.CanSeek ? outputStream.Position : 0;
            if (outputStream.CanSeek)
            {
                outputStream.Position = 0;
            }

            // Read the existing header from the stream
            byte[] encryptedHeader = new byte[UvfLib.Core.V3.FileHeaderImpl.SIZE];
            int bytesRead = outputStream.Read(encryptedHeader, 0, encryptedHeader.Length);
            if (bytesRead < encryptedHeader.Length)
            {
                throw new InvalidOperationException("Stream ended before header could be fully read.");
            }
            
            var existingHeader = _cryptor.FileHeaderCryptor().DecryptHeader(encryptedHeader);
            
            // CRITICAL FIX: Restore original position after reading header
            // This ensures WriteOnly streams continue from their original position
            if (outputStream.CanSeek)
            {
                outputStream.Position = originalPosition;
            }
            
            // Create encrypting stream with existing header to preserve the header nonce
            return new VaultHelpers.EncryptingStream(_cryptor, outputStream, leaveOpen, existingHeader);
        }

        /// <summary>
        /// Returns a Stream that decrypts data as it is read from the underlying input stream.
        /// Handles file header reading/decryption and chunk decryption automatically.
        /// </summary>
        /// <param name="inputStream">The stream to read the encrypted data (header + content) from.</param>
        /// <param name="leaveOpen">Whether to leave the underlying inputStream open when the decrypting stream is disposed.</param>
        /// <returns>A Stream wrapper that performs decryption.</returns>
        /// <exception cref="ArgumentNullException">If inputStream is null.</exception>
        /// <exception cref="ArgumentException">If inputStream is not readable.</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly.</exception>
        /// <exception cref="InvalidCiphertextException">If the header or content ciphertext is invalid/corrupt.</exception>
        /// <exception cref="AuthenticationFailedException">If header or content authentication fails.</exception>
        public Stream GetDecryptingStream(Stream inputStream, bool leaveOpen = false)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            return new VaultHelpers.DecryptingStream(_cryptor, inputStream, leaveOpen, FileChangeTiming);
        }

        /// <summary>
        /// Opens an encrypted file for reading and returns a stream that decrypts data automatically.
        /// </summary>
        /// <param name="encryptedFilePath">Path to the encrypted file in the vault</param>
        /// <returns>A stream for reading decrypted content</returns>
        /// <exception cref="ArgumentNullException">If encryptedFilePath is null</exception>
        /// <exception cref="FileNotFoundException">If the encrypted file doesn't exist</exception>
        /// <exception cref="ObjectDisposedException">If the vault has been disposed</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly</exception>
        public Stream GetReadStream(string encryptedFilePath)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (string.IsNullOrEmpty(encryptedFilePath)) throw new ArgumentNullException(nameof(encryptedFilePath));
            
            if (!File.Exists(encryptedFilePath))
            {
                throw new FileNotFoundException($"Encrypted file not found: {encryptedFilePath}");
            }

            var fileStream = new FileStream(encryptedFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                return VaultHelpers.VaultStreamHelper.GetDecryptingStreamInternal(_cryptor, fileStream, leaveOpen: false);
            }
            catch
            {
                fileStream.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Creates or overwrites an encrypted file and returns a stream that encrypts data automatically.
        /// </summary>
        /// <param name="encryptedFilePath">Path where the encrypted file will be created/overwritten</param>
        /// <returns>A stream for writing content that gets encrypted</returns>
        /// <exception cref="ArgumentNullException">If encryptedFilePath is null</exception>
        /// <exception cref="ObjectDisposedException">If the vault has been disposed</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly</exception>
        public Stream GetWriteStream(string encryptedFilePath)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (string.IsNullOrEmpty(encryptedFilePath)) throw new ArgumentNullException(nameof(encryptedFilePath));
            
            // Ensure the directory exists
            var directory = Path.GetDirectoryName(encryptedFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var fileStream = new FileStream(encryptedFilePath, FileMode.Create, FileAccess.Write, FileShare.None);
            try
            {
                return VaultHelpers.VaultStreamHelper.GetEncryptingStreamInternal(_cryptor, fileStream, leaveOpen: false);
            }
            catch
            {
                fileStream.Dispose();
                throw;
            }
        }

        // --- Directory Metadata Operations ---

        /// <summary>
        /// Creates a new DirectoryMetadata object containing a unique directory ID.
        /// This object is needed before encrypting its content for a dir.uvf file.
        /// </summary>
        /// <returns>A new DirectoryMetadata instance.</returns>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly.</exception>
        public UvfLib.Core.Api.DirectoryMetadata CreateNewDirectoryMetadata()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            var dirCryptor = _cryptor.DirectoryContentCryptor();
            if (dirCryptor == null) throw new InvalidOperationException("Directory cryptor not available.");
            return dirCryptor.NewDirectoryMetadata();
        }

        /// <summary>
        /// Encrypts the given DirectoryMetadata.
        /// The result is the binary content to be written to a dir.uvf file.
        /// </summary>
        /// <param name="metadata">The directory metadata to encrypt.</param>
        /// <returns>The encrypted binary content for a dir.uvf file.</returns>
        /// <exception cref="ArgumentNullException">If metadata is null.</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly.</exception>
        /// <exception cref="CryptoException">If encryption fails.</exception>
        public byte[] EncryptDirectoryMetadata(UvfLib.Core.Api.DirectoryMetadata metadata)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            var dirCryptor = _cryptor.DirectoryContentCryptor();
            if (dirCryptor == null) throw new InvalidOperationException("Directory cryptor not available.");
            return dirCryptor.EncryptDirectoryMetadata(metadata);
        }

        /// <summary>
        /// Decrypts directory metadata (dir.uvf content).
        /// </summary>
        /// <param name="encryptedMetadataBytes">The encrypted metadata bytes (full content of dir.uvf).</param>
        /// <returns>The decrypted directory metadata.</returns>
        /// <exception cref="AuthenticationFailedException">If decryption fails due to authentication issues.</exception>
        public UvfLib.Core.Api.DirectoryMetadata DecryptDirectoryMetadata(byte[] encryptedMetadataBytes)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            var dirCryptor = _cryptor.DirectoryContentCryptor();
            return ((UvfLib.Core.Api.DirectoryContentCryptor)dirCryptor).DecryptDirectoryMetadata(encryptedMetadataBytes);
        }

        /// <summary>
        /// Decrypts directory metadata (dir.uvf content).
        /// </summary>
        /// <param name="encryptedMetadataBytes">The encrypted metadata bytes (full content of dir.uvf).</param>
        /// <param name="directorysOwnDirId">The Base64Url encoded DirId of the directory. (Not used in v3)</param>
        /// <returns>The decrypted directory metadata.</returns>
        /// <exception cref="AuthenticationFailedException">If decryption fails due to authentication issues.</exception>
        [Obsolete("Use DecryptDirectoryMetadata(byte[] encryptedMetadataBytes) instead. The dirId parameter is not used in v3.")]
        public UvfLib.Core.Api.DirectoryMetadata DecryptDirectoryMetadata(byte[] encryptedMetadataBytes, string directorysOwnDirId)
        {
            throw new NotSupportedException("Use DecryptDirectoryMetadata(byte[] encryptedMetadataBytes) instead. The dirId parameter is not used in v3.");
        }

        // --- Contextual Filename/Path Operations ---

        /// <summary>
        /// Encrypts a filename using the context of a specific directory.
        /// </summary>
        /// <param name="plaintextFilename">The original filename.</param>
        /// <param name="directoryMetadata">The DirectoryMetadata of the parent directory.</param>
        /// <returns>The encrypted filename (Base64URL encoded + .uvf extension).</returns>
        /// <exception cref="ArgumentNullException">If plaintextFilename or directoryMetadata is null.</exception>
        /// <exception cref="InvalidNameException">UVF only: if the name is not allowed.</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly.</exception>
        /// <exception cref="CryptoException">If encryption fails.</exception>
        public string EncryptFilename(string plaintextFilename, UvfLib.Core.Api.DirectoryMetadata directoryMetadata)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            return VaultDirectoryHelper.EncryptFilenameInternal(_cryptor, directoryMetadata, plaintextFilename);
        }

        /// <summary>
        /// Decrypts a filename using the context of a specific directory.
        /// </summary>
        /// <param name="encryptedFilename">The encrypted filename (including .uvf extension).</param>
        /// <param name="directoryMetadata">The DirectoryMetadata of the parent directory.</param>
        /// <returns>The original plaintext filename.</returns>
        /// <exception cref="ArgumentNullException">If encryptedFilename or directoryMetadata is null.</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly.</exception>
        /// <exception cref="ArgumentException">If the encryptedFilename format is invalid.</exception>
        /// <exception cref="AuthenticationFailedException">If the filename authentication fails.</exception>
        /// <exception cref="InvalidNameException">UVF only: if the decrypted name is not allowed.</exception>
        /// <exception cref="CryptoException">If decryption fails.</exception>
        public string DecryptFilename(string encryptedFilename, UvfLib.Core.Api.DirectoryMetadata directoryMetadata)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            return VaultDirectoryHelper.DecryptFilenameInternal(_cryptor, directoryMetadata, encryptedFilename);
        }

        /// <summary>
        /// Gets the encrypted directory path for a specific directory.
        /// </summary>
        /// <param name="directoryMetadata">The DirectoryMetadata of the directory.</param>
        /// <returns>The encrypted path (e.g., "d/XX/YYYY...").</returns>
        /// <exception cref="ArgumentNullException">If directoryMetadata is null.</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly.</exception>
        public string GetDirectoryPath(UvfLib.Core.Api.DirectoryMetadata directoryMetadata)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            return VaultDirectoryHelper.GetDirectoryPathInternal(_cryptor, directoryMetadata);
        }

        /// <summary>
        /// Gets the physical vault path for a directory based on its DirId string (Base64Url encoded).
        /// Useful for finding a child directory's physical path when its DirId is known from parent metadata.
        /// </summary>
        /// <param name="dirIdBase64Url">The Base64Url encoded DirId of the directory.</param>
        /// <param name="seedId">The seed ID associated with this directory (e.g., from parent or vault default).</param>
        /// <returns>The relative physical path (e.g., "d/XX/YYYY...").</returns>
        public string GetDirectoryPathByDirIdString(string dirIdBase64Url, int seedId)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (string.IsNullOrEmpty(dirIdBase64Url)) throw new ArgumentNullException(nameof(dirIdBase64Url));

            var dirCryptor = _cryptor.DirectoryContentCryptor();
            if (dirCryptor == null) throw new InvalidOperationException("Directory cryptor not available.");

            byte[] dirIdBytes = Base64Url.Decode(dirIdBase64Url);
            // Create a temporary DirectoryMetadata instance to pass to the existing DirPath method.
            // The children list can be empty as it's not used by DirPath itself.
            // Use the factory method instead of the internal constructor
            var tempMetadata = dirCryptor.NewDirectoryMetadata(); // Use factory method
            return dirCryptor.DirPath(tempMetadata);
        }

        /// <summary>
        /// Gets the vault-specific physical path for a directory based on its Base64Url encoded DirId.
        /// Example: "d/AB/CDEFG..."
        /// </summary>
        /// <param name="dirIdBase64Url">The Base64Url encoded DirId of the directory.</param>
        /// <returns>The relative physical path within the vault.</returns>
        /// <exception cref="ArgumentNullException">If dirIdBase64Url is null.</exception>
        /// <exception cref="ArgumentException">If dirIdBase64Url is empty or invalid Base64Url, or if the DirId length is incorrect after decoding.</exception>
        public string GetDirectoryPathByDirId(string dirIdBase64Url)
        {
            if (string.IsNullOrEmpty(dirIdBase64Url))
            {
                throw new ArgumentException("DirId (Base64Url) cannot be null or empty.", nameof(dirIdBase64Url));
            }

            byte[] dirIdBytes;
            try
            {
                dirIdBytes = Base64Url.Decode(dirIdBase64Url);
            }
            catch (FormatException ex)
            {
                throw new ArgumentException("Invalid Base64Url format for DirId.", nameof(dirIdBase64Url), ex);
            }

            if (dirIdBytes.Length != UvfLib.Core.V3.Constants.DIR_ID_SIZE)
            {
                throw new ArgumentException($"Decoded DirId must be {UvfLib.Core.V3.Constants.DIR_ID_SIZE} bytes long.", nameof(dirIdBase64Url));
            }

            FileNameCryptor fileNameCryptor = _cryptor.FileNameCryptor(UvfMasterkey.GetCurrentRevision());
            if (!(fileNameCryptor is FileNameCryptorImpl fileNameCryptorImpl))
            {
                throw new InvalidOperationException("Unable to get FileNameCryptorImpl instance for hashing DirId.");
            }
            string hashedDirId = fileNameCryptorImpl.HashDirectoryId(dirIdBytes);
            return UvfLib.Core.V3.Constants.VAULT_DIR_PREFIX + hashedDirId.Substring(0, 2) + "/" + hashedDirId.Substring(2);
        }

        /// <summary>
        /// Calculates the expected size of an encrypted file based on its original size.
        /// </summary>
        /// <param name="sourceFileSize">The size of the source file in bytes</param>
        /// <returns>The expected size of the encrypted file in bytes</returns>
        public long CalculateExpectedEncryptedSize(long sourceFileSize)
        {
            return ContentLayout.CiphertextLength(sourceFileSize);
        }

        /// <summary>
        /// Calculates the cleartext size to show for a file, based on its encrypted size. A UVF file of an impossible
        /// size (truncated or damaged) counts its whole blocks only; opening such a file fails.
        /// </summary>
        /// <param name="encryptedFileSize">The size of the encrypted file in bytes</param>
        /// <returns>The expected size of the decrypted file in bytes</returns>
        /// <exception cref="ArgumentException">Cryptomator v8 only: thrown when the encrypted file size is invalid</exception>
        public long CalculateExpectedDecryptedSize(long encryptedFileSize)
        {
            return VaultFileHelper.CalculateExpectedDecryptedSize(encryptedFileSize, ContentLayout);
        }

        /// <summary>How this vault's format cuts file contents into blocks.</summary>
        public BlockLayout ContentLayout => IsCryptomatorV8() ? BlockLayout.CryptomatorV8 : BlockLayout.Uvf;

        /// <summary>
        /// Provides access to the underlying Cryptor instance.
        /// Primarily for advanced use cases or when direct access to cryptor sub-components is needed.
        /// </summary>
        /// <exception cref="InvalidOperationException">If the cryptor is not initialized.</exception>
        /// <exception cref="ObjectDisposedException">If the Vault has been disposed.</exception>
        internal UvfLib.Core.Api.Cryptor Cryptor // Made internal for helpers like VaultStreamHelper
        {
            get
            {
                if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
                if (_cryptor == null) throw new InvalidOperationException("Cryptor not initialized.");
                return _cryptor;
            }
        }

        // These explicit interface methods are now less relevant if using the contextual encryptor/decryptor above.
        // They could be removed or marked obsolete if the contextual approach is preferred.
        public string EncryptFilename(string cleartextName, string directoryId)
        {
            throw new NotSupportedException("Use contextual FileNameEncryptor obtained via DirectoryMetadata.");
        }

        /// <summary>
        /// Checks if this vault is using Cryptomator v8 format.
        /// </summary>
        /// <returns>True if this is a Cryptomator v8 vault, false otherwise</returns>
        public bool IsCryptomatorV8()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (_cryptor?.DirectoryContentCryptor() == null) return false;
            return _cryptor.DirectoryContentCryptor().GetType().FullName?.Contains("CryptomatorV8") == true;
        }

        /// <summary>
        /// Gets the directory metadata filename for this vault format and directory type.
        /// </summary>
        /// <param name="directoryMetadata">The directory metadata (optional, used to determine if it's root directory)</param>
        /// <returns>The directory metadata filename</returns>
        public string GetDirectoryMetadataFilename(UvfLib.Core.Api.DirectoryMetadata directoryMetadata = null)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            return VaultDirectoryHelper.GetDirectoryMetadataFilename(_cryptor, directoryMetadata);
        }

        /// <summary>
        /// Gets the directory metadata filename for this vault format.
        /// For backwards compatibility, this assumes non-root directory for Cryptomator v8.
        /// </summary>
        /// <returns>The directory metadata filename</returns>
        public string GetDirectoryMetadataFilename()
        {
            return GetDirectoryMetadataFilename(null);
        }

        /// <summary>
        /// Gets the directory path for a CryptomatorV8 vault based on a UUID string.
        /// This method converts a UUID string to the corresponding directory path in the vault.
        /// </summary>
        /// <param name="uuidString">The UUID string (e.g., "12345678-1234-1234-1234-123456789abc")</param>
        /// <returns>The directory path (e.g., "d/XX/YYYYYYYY")</returns>
        /// <exception cref="ArgumentNullException">If uuidString is null</exception>
        /// <exception cref="ArgumentException">If uuidString is invalid</exception>
        /// <exception cref="InvalidOperationException">If this is not a CryptomatorV8 vault</exception>
        public string GetCryptomatorV8DirectoryPathByUuid(string uuidString)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (string.IsNullOrEmpty(uuidString)) throw new ArgumentNullException(nameof(uuidString));
            if (!IsCryptomatorV8()) throw new InvalidOperationException("This method is only available for CryptomatorV8 vaults");

            // Convert UUID string to bytes for DirectoryMetadata
            // CryptomatorV8 DirectoryMetadataImpl stores DirId as byte[] internally
            byte[] uuidBytes = System.Text.Encoding.ASCII.GetBytes(uuidString);
            
            // Create DirectoryMetadata directly instead of using reflection (AOT-compatible)
            var coreMetadata = new UvfLib.Core.CryptomatorV8.DirectoryMetadataImpl(uuidBytes);

            // Use the existing directory path calculation
            return VaultDirectoryHelper.GetDirectoryPathInternal(_cryptor, coreMetadata);
        }

        /// <summary>
        /// Creates a DirectoryMetadata instance from a UUID string for CryptomatorV8 vaults.
        /// This method creates metadata that can be used for directory operations.
        /// </summary>
        /// <param name="uuidString">The UUID string (e.g., "12345678-1234-1234-1234-123456789abc")</param>
        /// <returns>DirectoryMetadata instance for the given UUID</returns>
        /// <exception cref="ArgumentNullException">If uuidString is null</exception>
        /// <exception cref="ArgumentException">If uuidString is invalid</exception>
        /// <exception cref="InvalidOperationException">If this is not a CryptomatorV8 vault</exception>
        public UvfLib.Core.Api.DirectoryMetadata CreateCryptomatorV8DirectoryMetadataFromUuid(string uuidString)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (string.IsNullOrEmpty(uuidString)) throw new ArgumentNullException(nameof(uuidString));
            if (!IsCryptomatorV8()) throw new InvalidOperationException("This method is only available for CryptomatorV8 vaults");

            // Convert UUID string to bytes for DirectoryMetadata
            // CryptomatorV8 DirectoryMetadataImpl stores DirId as byte[] internally
            byte[] uuidBytes = System.Text.Encoding.ASCII.GetBytes(uuidString);

            // Create DirectoryMetadata directly instead of using reflection (AOT-compatible)
            return new UvfLib.Core.CryptomatorV8.DirectoryMetadataImpl(uuidBytes);
        }

        // --- Symlink Operations (UVF only) ---

        /// <summary>
        /// Encrypts a symlink target for storage in a symlink.uvf file.
        /// The target is encrypted as file content using the file content cryptor.
        /// </summary>
        /// <param name="symlinkTarget">The plaintext symlink target path</param>
        /// <returns>Encrypted bytes suitable for writing to symlink.uvf</returns>
        /// <exception cref="ArgumentNullException">If symlinkTarget is null</exception>
        /// <exception cref="InvalidOperationException">If this is not a UVF vault or the cryptor is not available</exception>
        /// <exception cref="CryptoException">If encryption fails</exception>
        public byte[] EncryptSymlinkTarget(string symlinkTarget)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (symlinkTarget == null) throw new ArgumentNullException(nameof(symlinkTarget));
            if (IsCryptomatorV8()) throw new InvalidOperationException("Symlinks are only supported in UVF format");

            byte[]? targetBytes = null;
            try
            {
                // Convert symlink target to UTF-8 bytes (Normalization Form C as per UVF spec)
                targetBytes = System.Text.Encoding.UTF8.GetBytes(symlinkTarget.Normalize(System.Text.NormalizationForm.FormC));
                return UvfSmallFile.Encrypt(UvfNodeType.Symlink, (UvfLib.Core.V3.CryptorImpl)_cryptor, targetBytes);
            }
            catch (Exception ex) when (!(ex is ArgumentNullException || ex is InvalidOperationException))
            {
                throw new CryptoException("Failed to encrypt symlink target", ex);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(targetBytes);
            }
        }

        /// <summary>
        /// Decrypts a symlink target from encrypted bytes read from a symlink.uvf file.
        /// </summary>
        /// <param name="encryptedSymlinkBytes">Encrypted bytes from symlink.uvf file</param>
        /// <returns>The plaintext symlink target path</returns>
        /// <exception cref="ArgumentNullException">If encryptedSymlinkBytes is null</exception>
        /// <exception cref="InvalidOperationException">If this is not a UVF vault or the cryptor is not available</exception>
        /// <exception cref="AuthenticationFailedException">If the encrypted data authentication fails</exception>
        /// <exception cref="InvalidCiphertextException">If the file is truncated, or its spec version or seed is unknown</exception>
        /// <exception cref="CryptoException">If decryption fails for another reason</exception>
        public string DecryptSymlinkTarget(byte[] encryptedSymlinkBytes)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (encryptedSymlinkBytes == null) throw new ArgumentNullException(nameof(encryptedSymlinkBytes));
            if (IsCryptomatorV8()) throw new InvalidOperationException("Symlinks are only supported in UVF format");

            byte[]? targetBytes = null;
            try
            {
                targetBytes = UvfSmallFile.Decrypt(
                    UvfNodeType.Symlink, (UvfLib.Core.V3.CryptorImpl)_cryptor, encryptedSymlinkBytes, out _);

                // Convert back to string (UTF-8 Normalization Form C)
                return System.Text.Encoding.UTF8.GetString(targetBytes);
            }
            catch (Exception ex) when (ex is not (CryptoException or InvalidOperationException))
            {
                throw new CryptoException("Failed to decrypt symlink target", ex);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(targetBytes);
            }
        }

        /// <summary>
        /// Gets the symlink metadata filename for UVF format.
        /// </summary>
        /// <returns>The symlink metadata filename ("symlink.uvf")</returns>
        /// <exception cref="InvalidOperationException">If this is not a UVF vault</exception>
        public string GetSymlinkMetadataFilename()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (IsCryptomatorV8()) throw new InvalidOperationException("Symlinks are only supported in UVF format");
            
            return UvfLib.Core.V3.Constants.SYMLINK_FILE;
        }

        /// <summary>
        /// Returns a Stream that encrypts data with support for random writes and read-modify-write operations.
        /// This stream supports seeking and writing to any position within the file, making it suitable
        /// for scenarios that require random access to encrypted files.
        /// </summary>
        /// <param name="outputStream">The stream to write encrypted data to.</param>
        /// <param name="leaveOpen">Whether to leave the underlying outputStream open when the encrypting stream is disposed.</param>
        /// <returns>A Stream wrapper that performs encryption with random write support.</returns>
        /// <exception cref="ArgumentNullException">If outputStream is null.</exception>
        /// <exception cref="ArgumentException">If outputStream is not writable.</exception>
        /// <exception cref="InvalidOperationException">If the vault is not initialized correctly.</exception>
        /// <exception cref="CryptoException">UVF only: the existing file is truncated or damaged. It is left unchanged.</exception>
        public Stream GetRandomWriteEncryptingStream(Stream outputStream, bool leaveOpen = false)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));
            if (outputStream == null) throw new ArgumentNullException(nameof(outputStream));
            if (!outputStream.CanWrite) throw new ArgumentException("Output stream must be writable", nameof(outputStream));

            bool isExistingFile = outputStream.CanSeek && outputStream.Length > 0;
            if (ContentLayout.HasEofBlock && isExistingFile)
            {
                return OpenForRandomWrite(outputStream, UvfFileOpener.Open(_cryptor, outputStream, FileChangeTiming), leaveOpen);
            }

            FileHeader fileHeader;
            if (isExistingFile)
            {
                // The existing chunks are encrypted under this header's content key. A header that cannot be
                // read must fail the open: a new header would make every existing chunk unreadable.
                long originalPosition = outputStream.Position;
                outputStream.Position = 0;

                try
                {
                    byte[] encryptedHeader = new byte[UvfLib.Core.V3.FileHeaderImpl.SIZE];
                    outputStream.ReadExactly(encryptedHeader, 0, encryptedHeader.Length);
                    fileHeader = _cryptor.FileHeaderCryptor().DecryptHeader(encryptedHeader);
                }
                catch (EndOfStreamException ex)
                {
                    throw new InvalidOperationException("Stream ended before header could be fully read.", ex);
                }
                finally
                {
                    outputStream.Position = originalPosition;
                }
            }
            else
            {
                // Create new header for new files
                fileHeader = _cryptor.FileHeaderCryptor().Create();
            }

            return new RandomWriteEncryptingStream(outputStream, (ICryptor)_cryptor, fileHeader, existingLength: null, leaveOpen);
        }

        private RandomWriteEncryptingStream OpenForRandomWrite(Stream file, OpenedUvfFile opened, bool leaveOpen) =>
            new(file, (ICryptor)_cryptor, opened.Header, opened.CleartextLength, leaveOpen);

        /// <summary>
        /// The stream for the first write of a handle, which stays the owner of <paramref name="file"/>. Writing an
        /// empty file from its start on uses the sequential stream. The file is looked at now, not when the handle was
        /// opened, as another handle may have written to it since.
        /// </summary>
        internal Stream GetFirstWriteStream(Stream file, bool startsAtBeginning, out bool isSequential)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));

            if (ContentLayout.HasEofBlock)
            {
                UvfFileOpener.DropReadAhead(file);
            }

            if (file.Length == 0 && startsAtBeginning)
            {
                isSequential = true;
                file.Position = 0;
                return GetEncryptingStream(file, leaveOpen: true);
            }

            if (!ContentLayout.HasEofBlock || file.Length == 0)
            {
                isSequential = false;
                return GetRandomWriteEncryptingStream(file, leaveOpen: true);
            }

            OpenedUvfFile opened = UvfFileOpener.Open(_cryptor, file, FileChangeTiming);
            isSequential = opened.CleartextLength == 0 && startsAtBeginning;
            return isSequential
                ? new EncryptingStream(_cryptor, file, leaveOpen: true, opened.Header, isBodyEmpty: true)
                : OpenForRandomWrite(file, opened, leaveOpen: true);
        }

        /// <summary>Makes a file of 0 bytes a valid empty UVF file.</summary>
        internal void WriteEmptyUvfFile(Stream file)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VaultHandler));

            using FileHeader header = _cryptor.FileHeaderCryptor().Create();
            using ChunkCipher cipher = ChunkCipher.For(header);
            EmptyUvfFile.Write(file, _cryptor.FileHeaderCryptor().EncryptHeader(header), cipher);
        }

    }
}