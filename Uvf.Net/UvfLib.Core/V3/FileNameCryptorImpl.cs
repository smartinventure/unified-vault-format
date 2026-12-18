// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;
using System.Security.Cryptography;
using System.Text;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;
using CryptographicOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.V3
{
    /// <summary>
    /// Implementation of the FileNameCryptor interface for v3 format.
    /// </summary>
    public sealed class FileNameCryptorImpl : FileNameCryptor
    {
        private static readonly byte[] SIV_KDF_CONTEXT = Encoding.ASCII.GetBytes("siv");
        private static readonly byte[] HMAC_KDF_CONTEXT = Encoding.ASCII.GetBytes("hmac");
        private static readonly byte[] DIR_HASH_KDF_CONTEXT = Encoding.ASCII.GetBytes("dirHash");

        // The synthetic IV that AES-SIV puts in front of the ciphertext.
        private const int SIV_SIZE = 16;

        private readonly RevolvingMasterkey _masterkey;
        private readonly RandomNumberGenerator _random;
        private readonly int _seedId;
        private readonly DestroyableSecretKey _sivKey;
        private readonly DestroyableSecretKey _hmacKey;

        /// <summary>
        /// Creates a new file name cryptor.
        /// </summary>
        /// <param name="masterkey">The revolving masterkey</param>
        /// <param name="random">The random number generator</param>
        /// <param name="seedId">The seed ID to use</param>
        public FileNameCryptorImpl(RevolvingMasterkey masterkey, RandomNumberGenerator random, int seedId)
        {
            _masterkey = masterkey ?? throw new ArgumentNullException(nameof(masterkey));
            _random = random ?? throw new ArgumentNullException(nameof(random));
            _seedId = seedId;

            // Derive keys from masterkey
            _sivKey = masterkey.SubKey(seedId, 64, SIV_KDF_CONTEXT, "AES");
            _hmacKey = masterkey.SubKey(seedId, 64, HMAC_KDF_CONTEXT, "HMAC");
        }

        /// <summary>
        /// Creates a new file name cryptor using the current seed ID.
        /// </summary>
        /// <param name="masterkey">The revolving masterkey</param>
        /// <param name="random">The random number generator</param>
        public FileNameCryptorImpl(RevolvingMasterkey masterkey, RandomNumberGenerator random)
            : this(masterkey, random, masterkey.GetCurrentRevision())
        {
        }

        /// <summary>
        /// Hashes a directory ID for use in path construction.
        /// </summary>
        /// <param name="dirId">The directory ID to hash</param>
        /// <returns>The hashed directory ID as a Base32 string</returns>
        public string HashDirectoryId(byte[] dirId)
        {
            if (dirId == null)
                throw new ArgumentNullException(nameof(dirId));
            if (dirId.Length == 0)
                throw new ArgumentException("Directory ID must not be empty", nameof(dirId));

            byte[] hmacKeyBytes = _hmacKey.GetEncoded();
           
            // Use HMAC-SHA256 for hashing with the HMAC key derived from the master key
            using var hmac = new HMACSHA256(hmacKeyBytes);
            byte[] hash = hmac.ComputeHash(dirId);

            // Only use the first 20 bytes (160 bits) for compatibility with Java implementation
            byte[] truncatedHash = new byte[20];
            Array.Copy(hash, truncatedHash, 20);

            // Convert to uppercase Base32 string
            string base32Hash = Base32Encoding.ToString(truncatedHash);
            string finalResult = base32Hash.ToUpperInvariant();
            return finalResult;
        }

        /// <summary>
        /// Encrypts a name for a specific directory. All Unicode normalization forms of a name give the same result.
        /// </summary>
        /// <param name="cleartextName">The cleartext name</param>
        /// <param name="dirId">The ID of the directory the name is in</param>
        /// <returns>The encrypted name with the .uvf extension</returns>
        /// <exception cref="InvalidNameException">If the name is not allowed, see <see cref="UvfName.EnsureValid"/></exception>
        public string EncryptFilename(string cleartextName, byte[] dirId)
        {
            ArgumentNullException.ThrowIfNull(cleartextName);
            EnsureDirectoryId(dirId);

            byte[] cleartext = UvfName.ToCleartextBytes(cleartextName);
            byte[] sivKey = _sivKey.GetEncoded();
            try
            {
                byte[] ciphertext = AesSivHelper.Encrypt(sivKey, cleartext, dirId);
                return Jose.Base64Url.Encode(ciphertext) + Constants.UVF_FILE_EXT;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(sivKey);
            }
        }

        /// <summary>
        /// Decrypts a name from a specific directory.
        /// </summary>
        /// <param name="ciphertextName">The encrypted name with the .uvf extension</param>
        /// <param name="dirId">The ID of the directory the name is in</param>
        /// <returns>The cleartext name, in Normalization Form C</returns>
        /// <exception cref="ArgumentException">If the name does not end in exactly .uvf</exception>
        /// <exception cref="InvalidCiphertextException">If the name is not canonical base64url or too short</exception>
        /// <exception cref="AuthenticationFailedException">If the name was not encrypted for this directory</exception>
        /// <exception cref="InvalidNameException">If the decrypted name is not allowed, see <see cref="UvfName.EnsureValid"/></exception>
        public string DecryptFilename(string ciphertextName, byte[] dirId)
        {
            ArgumentNullException.ThrowIfNull(ciphertextName);
            EnsureDirectoryId(dirId);
            if (!ciphertextName.EndsWith(Constants.UVF_FILE_EXT, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Not a {Constants.UVF_FILE_EXT} file: {ciphertextName}", nameof(ciphertextName));
            }

            byte[] ciphertext = DecodeName(ciphertextName[..^Constants.UVF_FILE_EXT.Length]);
            byte[] sivKey = _sivKey.GetEncoded();
            try
            {
                return UvfName.FromCleartextBytes(AesSivHelper.Decrypt(sivKey, ciphertext, dirId));
            }
            catch (CryptographicException ex)
            {
                throw new AuthenticationFailedException("Failed to authenticate file name", ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(sivKey);
            }
        }

        // The interface is shared with Cryptomator. A UVF name is always bound to its directory.

        string FileNameCryptor.EncryptFilename(string cleartextName) => throw DirectoryIdRequired(nameof(EncryptFilename));

        string FileNameCryptor.EncryptFilename(string cleartextName, string prefix) => throw DirectoryIdRequired(nameof(EncryptFilename));

        string FileNameCryptor.DecryptFilename(string ciphertextName) => throw DirectoryIdRequired(nameof(DecryptFilename));

        private static NotSupportedException DirectoryIdRequired(string method) =>
            new($"UVF names are bound to their directory. Use {nameof(FileNameCryptorImpl)}.{method}(string, byte[] dirId).");

        private static void EnsureDirectoryId(byte[] dirId)
        {
            ArgumentNullException.ThrowIfNull(dirId);
            if (dirId.Length == 0)
            {
                throw new ArgumentException("Directory ID must not be empty", nameof(dirId));
            }
        }

        private static byte[] DecodeName(string encodedName)
        {
            byte[] ciphertext;
            try
            {
                ciphertext = UvfName.DecodeCanonicalBase64Url(encodedName);
            }
            catch (FormatException ex)
            {
                throw new InvalidCiphertextException("The encrypted name is not canonical base64url", ex);
            }

            if (ciphertext.Length < SIV_SIZE)
            {
                throw new InvalidCiphertextException($"An encrypted name has at least {SIV_SIZE} bytes");
            }

            return ciphertext;
        }
    }

    /// <summary>
    /// Base32 Encoding Implementation (RFC 4648)
    /// </summary>
    internal static class Base32Encoding
    {
        private static readonly char[] DIGITS = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".ToCharArray();

        /// <summary>
        /// Converts a byte array to a Base32 string
        /// </summary>
        /// <param name="data">The data to encode</param>
        /// <returns>The Base32 encoded string</returns>
        public static string ToString(byte[] data)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));

            StringBuilder result = new StringBuilder((data.Length * 8 + 4) / 5);

            int buffer = 0;
            int next = 0;
            int bitsLeft = 0;

            foreach (byte b in data)
            {
                buffer <<= 8;
                buffer |= b & 0xFF;
                bitsLeft += 8;

                while (bitsLeft >= 5)
                {
                    bitsLeft -= 5;
                    result.Append(DIGITS[(buffer >> bitsLeft) & 0x1F]);
                }
            }

            if (bitsLeft > 0)
            {
                buffer <<= (5 - bitsLeft);
                result.Append(DIGITS[buffer & 0x1F]);
            }

            return result.ToString();
        }
    }
}
