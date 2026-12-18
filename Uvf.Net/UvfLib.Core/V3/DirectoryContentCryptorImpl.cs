using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.V3
{
    /// <summary>
    /// Implementation of the DirectoryContentCryptor interface for v3 format.
    /// Handles encryption and decryption of directory metadata (dir.uvf files)
    /// and provides access to directory path generation and filename cryptors.
    /// </summary>
    public sealed class DirectoryContentCryptorImpl : DirectoryContentCryptor
    {
        private readonly RevolvingMasterkey _masterkey;
        private readonly RandomNumberGenerator _random;
        private readonly CryptorImpl _cryptor;

        /// <summary>
        /// Creates a new directory content cryptor.
        /// </summary>
        /// <param name="masterkey">The masterkey</param>
        /// <param name="random">The random number generator</param>
        /// <param name="cryptor">The cryptor</param>
        public DirectoryContentCryptorImpl(RevolvingMasterkey masterkey, RandomNumberGenerator random, CryptorImpl cryptor)
        {
            _masterkey = masterkey ?? throw new ArgumentNullException(nameof(masterkey));
            _random = random ?? throw new ArgumentNullException(nameof(random));
            _cryptor = cryptor ?? throw new ArgumentNullException(nameof(cryptor));
        }

        // DIRECTORY METADATA

        /// <summary>
        /// Gets the root directory metadata.
        /// </summary>
        /// <returns>The root directory metadata</returns>
        public DirectoryMetadata RootDirectoryMetadata()
        {
            byte[] dirId = _masterkey.GetRootDirId();
            return new DirectoryMetadataImpl(_masterkey.GetFirstRevision(), dirId);
        }

        /// <summary>
        /// Creates a new directory metadata object, typically for a new subdirectory.
        /// </summary>
        /// <returns>The new directory metadata</returns>
        public DirectoryMetadata NewDirectoryMetadata()
        {
            byte[] dirId = new byte[Constants.DIR_ID_SIZE]; // Use defined constant
            _random.GetBytes(dirId);
            return new DirectoryMetadataImpl(_masterkey.GetCurrentRevision(), dirId);
        }

        /// <summary>
        /// Decrypts the given directory metadata (content of a dir.uvf file).
        /// According to the UVF spec, dir.uvf contains only the 32-byte directory ID.
        /// </summary>
        /// <param name="ciphertext">The encrypted directory metadata (full content of dir.uvf, including its header).</param>
        /// <returns>The decrypted directory metadata.</returns>
        /// <exception cref="AuthenticationFailedException">If the ciphertext is unauthentic.</exception>
        /// <exception cref="InvalidCiphertextException">If the content is not exactly a directory ID, or the spec version or the seed is unknown.</exception>
        /// <exception cref="ArgumentException">If the ciphertext does not start like a UVF file.</exception>
        public DirectoryMetadata DecryptDirectoryMetadata(byte[] ciphertext)
        {
            ArgumentNullException.ThrowIfNull(ciphertext);
            if (BlockLayout.Uvf.CleartextLength(ciphertext.Length) != Constants.DIR_ID_SIZE)
            {
                throw new InvalidCiphertextException($"The content of dir.uvf is not a directory ID of {Constants.DIR_ID_SIZE} bytes.");
            }

            byte[] dirId = UvfSmallFile.Decrypt(UvfNodeType.Directory, _cryptor, ciphertext, out int seedId);
            return new DirectoryMetadataImpl(seedId, dirId);
        }

        // Keep the old method for backward compatibility but mark it obsolete
        [Obsolete("Use DecryptDirectoryMetadata(byte[] ciphertext) instead. The dirId parameter is not used.")]
        public DirectoryMetadata DecryptDirectoryMetadata(byte[] ciphertext, byte[] directorysOwnDirIdBytes)
        {
            return DecryptDirectoryMetadata(ciphertext);
        }

        /// <summary>
        /// Encrypts the given DirectoryMetadata to produce the content of a dir.uvf file.
        /// According to the UVF spec, dir.uvf contains only the 32-byte directory ID.
        /// </summary>
        /// <param name="directoryMetadata">The directory metadata to encrypt.</param>
        /// <returns>The encrypted binary content for a dir.uvf file. Every call uses a new header, so that two copies differ.</returns>
        public byte[] EncryptDirectoryMetadata(DirectoryMetadata directoryMetadata)
        {
            DirectoryMetadataImpl metadataImpl = DirectoryMetadataImpl.Cast(directoryMetadata);
            return UvfSmallFile.Encrypt(UvfNodeType.Directory, _cryptor, metadataImpl.GetDirIdBytes(), metadataImpl.SeedId);
        }

        // DIR PATH

        /// <summary>
        /// Gets the directory path for the given directory metadata.
        /// </summary>
        /// <param name="directoryMetadata">The directory metadata</param>
        /// <returns>The directory path</returns>
        public string DirPath(DirectoryMetadata directoryMetadata)
        {
            DirectoryMetadataImpl metadataImpl = DirectoryMetadataImpl.Cast(directoryMetadata);
            // Get the FileNameCryptor for the SeedId specified in the directory's metadata
            FileNameCryptorImpl fileNameCryptor = (FileNameCryptorImpl)_cryptor.FileNameCryptor(metadataImpl.SeedId);
            // Use the raw DirId bytes from the metadata
            string dirIdStr = fileNameCryptor.HashDirectoryId(metadataImpl.GetDirIdBytes());

            return Constants.VAULT_DIR_PREFIX + dirIdStr.Substring(0, 2) + "/" + dirIdStr.Substring(2);
        }

        // FILE NAMES

        /// <summary>
        /// Gets a file name decryptor for the given directory.
        /// </summary>
        /// <param name="directoryMetadata">The directory metadata</param>
        /// <returns>A file name decryptor</returns>
        public Api.IDirectoryContentCryptor.Decrypting FileNameDecryptor(DirectoryMetadata directoryMetadata)
        {
            DirectoryMetadataImpl metadataImpl = DirectoryMetadataImpl.Cast(directoryMetadata);
            byte[] dirIdBytes = metadataImpl.GetDirIdBytes();
            // Get the FileNameCryptor for the SeedId specified in the directory's metadata
            FileNameCryptorImpl fileNameCryptor = (FileNameCryptorImpl)_cryptor.FileNameCryptor(metadataImpl.SeedId);

            return new NameDecryptor(fileNameCryptor, dirIdBytes);
        }

        /// <summary>
        /// Gets a file name encryptor for the given directory.
        /// </summary>
        /// <param name="directoryMetadata">The directory metadata</param>
        /// <returns>A file name encryptor</returns>
        public Api.IDirectoryContentCryptor.Encrypting FileNameEncryptor(DirectoryMetadata directoryMetadata)
        {
            DirectoryMetadataImpl metadataImpl = DirectoryMetadataImpl.Cast(directoryMetadata);
            byte[] dirIdBytes = metadataImpl.GetDirIdBytes();
            // Get the FileNameCryptor for the SeedId specified in the directory's metadata
            FileNameCryptorImpl fileNameCryptor = (FileNameCryptorImpl)_cryptor.FileNameCryptor(metadataImpl.SeedId);

            return new NameEncryptor(fileNameCryptor, dirIdBytes);
        }
        
        // Private helper classes for name encryption/decryption context
        private class NameDecryptor : Api.IDirectoryContentCryptor.Decrypting
        {
            private readonly FileNameCryptorImpl _fileNameCryptor;
            private readonly byte[] _dirIdBytes;

            public NameDecryptor(FileNameCryptorImpl fileNameCryptor, byte[] dirIdBytes)
            {
                _fileNameCryptor = fileNameCryptor;
                _dirIdBytes = dirIdBytes;
            }

            public string Decrypt(string ciphertextName)
            {
                // The DirId bytes are used as Associated Data in filename decryption
                return _fileNameCryptor.DecryptFilename(ciphertextName, _dirIdBytes);
            }
        }

        private class NameEncryptor : Api.IDirectoryContentCryptor.Encrypting
        {
            private readonly FileNameCryptorImpl _fileNameCryptor;
            private readonly byte[] _dirIdBytes;

            public NameEncryptor(FileNameCryptorImpl fileNameCryptor, byte[] dirIdBytes)
            {
                _fileNameCryptor = fileNameCryptor;
                _dirIdBytes = dirIdBytes;
            }

            public string Encrypt(string plaintextName)
            {
                // The DirId bytes are used as Associated Data in filename encryption
                return _fileNameCryptor.EncryptFilename(plaintextName, _dirIdBytes);
            }
        }

        // These explicit interface methods are now less relevant if using the contextual encryptor/decryptor above.
        // They could be removed or marked obsolete if the contextual approach is preferred.
        public string EncryptFilename(string cleartextName, string directoryId)
        {
            throw new NotSupportedException("Use contextual FileNameEncryptor obtained via DirectoryMetadata.");
        }

        public string EncryptFilename(string cleartextName, string directoryId, Dictionary<string, string> associatedData)
        {
            throw new NotSupportedException("Use contextual FileNameEncryptor obtained via DirectoryMetadata.");
        }

        public string DecryptFilename(string ciphertextName, string directoryId)
        {
            throw new NotSupportedException("Use contextual FileNameDecryptor obtained via DirectoryMetadata.");
        }

        public string DecryptFilename(string ciphertextName, string directoryId, Dictionary<string, string> associatedData)
        {
            throw new NotSupportedException("Use contextual FileNameDecryptor obtained via DirectoryMetadata.");
        }
    }
}
