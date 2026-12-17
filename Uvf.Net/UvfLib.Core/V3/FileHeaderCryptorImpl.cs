// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;
using System.Buffers.Binary;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.V3
{
    /// <summary>
    /// Implementation of the FileHeaderCryptor interface for v3 format.
    /// </summary>
    public sealed class FileHeaderCryptorImpl : FileHeaderCryptor
    {
        private readonly RevolvingMasterkey _masterkey;
        private readonly RandomNumberGenerator _random;
        private readonly int _seedId;
        private readonly byte _specVersion;
        private readonly byte[] _kdfContext;

        /// <summary>
        /// Creates a new file header cryptor.
        /// </summary>
        /// <param name="masterkey">The masterkey</param>
        /// <param name="random">The random number generator</param>
        /// <param name="seedId">The seed that new headers refer to</param>
        /// <param name="specVersion">The spec version of the vault, written to every header</param>
        /// <param name="nodeType">What the headers belong to; selects the header key</param>
        /// <exception cref="ArgumentOutOfRangeException">The spec version is not supported</exception>
        public FileHeaderCryptorImpl(RevolvingMasterkey masterkey, RandomNumberGenerator random, int seedId, int specVersion, UvfNodeType nodeType)
        {
            _masterkey = masterkey ?? throw new ArgumentNullException(nameof(masterkey));
            _random = random ?? throw new ArgumentNullException(nameof(random));
            if (!UvfSpec.SupportedVersions.Contains(specVersion))
            {
                throw new ArgumentOutOfRangeException(nameof(specVersion), specVersion, "Unsupported UVF spec version.");
            }

            _seedId = seedId;
            _specVersion = (byte)specVersion;
            _kdfContext = Encoding.ASCII.GetBytes(HeaderContext(nodeType));
        }

        /// <summary>
        /// Creates a new file header with random content.
        /// </summary>
        /// <returns>A new file header</returns>
        public FileHeader Create()
        {
            // Generate random nonce
            byte[] nonce = new byte[FileHeaderImpl.NONCE_LEN];
            _random.GetBytes(nonce);

            // Generate random content key
            byte[] contentKeyBytes = new byte[FileHeaderImpl.CONTENT_KEY_LEN];
            _random.GetBytes(contentKeyBytes);

            try
            {
                // Create content key
                DestroyableSecretKey contentKey = new DestroyableSecretKey(contentKeyBytes, Constants.CONTENT_ENC_ALG);

                return new FileHeaderImpl(_seedId, nonce, contentKey);
            }
            finally
            {
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(contentKeyBytes);
            }
        }

        /// <summary>
        /// Gets the size of an encrypted header in bytes.
        /// </summary>
        /// <returns>The number of bytes of an encrypted header</returns>
        public int HeaderSize()
        {
            return FileHeaderImpl.SIZE;
        }

        /// <summary>
        /// Gets the size of a v3 file header.
        /// </summary>
        /// <returns>The header size in bytes</returns>
        public int GetHeaderSize()
        {
            return FileHeaderImpl.SIZE;
        }

        /// <summary>
        /// Encrypts a file header.
        /// </summary>
        /// <param name="header">The header to encrypt</param>
        /// <returns>The encrypted header</returns>
        public Memory<byte> EncryptHeader(FileHeader header)
        {
            if (header == null)
            {
                throw new ArgumentNullException(nameof(header));
            }

            FileHeaderImpl headerImpl = FileHeaderImpl.Cast(header);
            byte[] nonce = headerImpl.GetNonce();
            byte[] result = new byte[FileHeaderImpl.SIZE];

            Constants.UVF_MAGIC_BYTES.CopyTo(result, 0);
            result[FileHeaderImpl.SPEC_VERSION_POS] = _specVersion;
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(FileHeaderImpl.SEED_ID_POS), headerImpl.GetSeedId());
            nonce.CopyTo(result, FileHeaderImpl.NONCE_POS);

            using AesGcm aesGcm = CreateHeaderCipher(headerImpl.GetSeedId());
            byte[] contentKey = headerImpl.GetContentKey().GetEncoded();
            try
            {
                aesGcm.Encrypt(
                    nonce,
                    contentKey,
                    result.AsSpan(FileHeaderImpl.CONTENT_KEY_POS, FileHeaderImpl.CONTENT_KEY_LEN),
                    result.AsSpan(FileHeaderImpl.CONTENT_KEY_POS + FileHeaderImpl.CONTENT_KEY_LEN, FileHeaderImpl.TAG_LEN),
                    result.AsSpan(0, FileHeaderImpl.UVF_GENERAL_HEADERS_LEN));
                return result;
            }
            catch (CryptographicException ex)
            {
                throw new CryptoException("Error encrypting file header", ex);
            }
            finally
            {
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(contentKey);
            }
        }

        /// <summary>
        /// Decrypts a file header.
        /// </summary>
        /// <param name="ciphertextHeader">The encrypted header</param>
        /// <returns>The decrypted header</returns>
        /// <exception cref="ArgumentException">If the header is too short or does not start with the UVF signature</exception>
        /// <exception cref="InvalidCiphertextException">If the spec version is not supported or the vault has no such seed</exception>
        /// <exception cref="InvalidCiphertextException">If the header is too short, does not start with the UVF signature, or names an unknown version or seed</exception>
        /// <exception cref="AuthenticationFailedException">If the header cannot be authenticated, e.g. because it belongs to another node type</exception>
        public FileHeader DecryptHeader(ReadOnlyMemory<byte> ciphertextHeader)
        {
            if (ciphertextHeader.Length < FileHeaderImpl.SIZE)
            {
                throw new InvalidCiphertextException("Malformed ciphertext header: it is shorter than a header.");
            }

            ReadOnlySpan<byte> bytes = ciphertextHeader.Span[..FileHeaderImpl.SIZE];
            if (!bytes.StartsWith(Constants.UVF_MAGIC_BYTES))
            {
                throw new InvalidCiphertextException("Not a UVF file: the header does not start with the UVF signature.");
            }

            int specVersion = bytes[FileHeaderImpl.SPEC_VERSION_POS];
            if (!UvfSpec.SupportedVersions.Contains(specVersion))
            {
                throw new InvalidCiphertextException($"The file header has the unsupported UVF spec version {specVersion}.");
            }

            int seedId = BinaryPrimitives.ReadInt32BigEndian(bytes[FileHeaderImpl.SEED_ID_POS..]);
            if (!_masterkey.HasRevision(seedId))
            {
                throw new InvalidCiphertextException($"The file header refers to the seed {SeedId.ToText(seedId)}, which the vault does not have.");
            }

            ReadOnlySpan<byte> nonce = bytes.Slice(FileHeaderImpl.NONCE_POS, FileHeaderImpl.NONCE_LEN);
            using AesGcm aesGcm = CreateHeaderCipher(seedId);
            byte[] contentKeyBytes = new byte[FileHeaderImpl.CONTENT_KEY_LEN];
            try
            {
                aesGcm.Decrypt(
                    nonce,
                    bytes.Slice(FileHeaderImpl.CONTENT_KEY_POS, FileHeaderImpl.CONTENT_KEY_LEN),
                    bytes.Slice(FileHeaderImpl.CONTENT_KEY_POS + FileHeaderImpl.CONTENT_KEY_LEN, FileHeaderImpl.TAG_LEN),
                    contentKeyBytes,
                    bytes[..FileHeaderImpl.UVF_GENERAL_HEADERS_LEN]);
                return new FileHeaderImpl(
                    seedId, nonce.ToArray(), new DestroyableSecretKey(contentKeyBytes, Constants.CONTENT_ENC_ALG));
            }
            catch (AuthenticationTagMismatchException ex)
            {
                throw new AuthenticationFailedException("Header authentication failed", ex);
            }
            finally
            {
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(contentKeyBytes);
            }
        }

        /// <summary>AES-GCM with the header key of a seed. No copy of the key is left outside of it.</summary>
        private AesGcm CreateHeaderCipher(int seedId)
        {
            using DestroyableSecretKey headerKey =
                _masterkey.SubKey(seedId, UvfSpec.Key32Length, _kdfContext, Constants.CONTENT_ENC_ALG);
            byte[] keyBytes = headerKey.GetEncoded();
            try
            {
                return new AesGcm(keyBytes, FileHeaderImpl.TAG_LEN);
            }
            finally
            {
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(keyBytes);
            }
        }

        private static string HeaderContext(UvfNodeType nodeType) => nodeType switch
        {
            UvfNodeType.File => UvfSpec.FileHeaderContext,
            UvfNodeType.Directory => UvfSpec.DirHeaderContext,
            UvfNodeType.Symlink => UvfSpec.SymlinkHeaderContext,
            _ => throw new ArgumentOutOfRangeException(nameof(nodeType), nodeType, "Unknown node type."),
        };
    }
}
