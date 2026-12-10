// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Text.RegularExpressions;
using UvfLib.Core.Common;
using CryptographicOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Recovery
{
    /// <summary>
    /// The recovery key of a Cryptomator vault, in Cryptomator's own format: the same 44 words
    /// Cryptomator shows, so a key made here works in Cryptomator's "Recover vault" and the other
    /// way round. With it the vault can be given a new password when the password is lost or when
    /// <c>masterkey.cryptomator</c> is damaged or deleted. Whoever holds it can read the vault.
    /// </summary>
    /// <remarks>
    /// Layout before word encoding: the 64-byte masterkey (encryption key, then MAC key) and the
    /// low 16 bits of its CRC-32, least significant byte first; every 3 bytes become two 12-bit
    /// words of <see cref="CryptomatorRecoveryWordList"/>.
    /// </remarks>
    public sealed partial class CryptomatorRecoveryKey : IDisposable
    {
        /// <summary>The number of words of a Cryptomator recovery key.</summary>
        public const int WordCount = 44;

        private const int RawKeyLength = PerpetualMasterkey.SUBKEY_LEN_BYTES * 2;
        private const int ChecksumLength = 2;
        private const int EncodedLength = RawKeyLength + ChecksumLength;
        private const int BytesPerWordPair = 3;
        private const int WordMask = (1 << CryptomatorRecoveryWordList.BitsPerWord) - 1;
        private const uint Crc32Polynomial = 0xEDB88320;
        private const int BitsPerByte = 8;

        private readonly byte[] _rawKey;
        private bool _disposed;

        private CryptomatorRecoveryKey(byte[] rawKey)
        {
            _rawKey = rawKey;
        }

        /// <summary>Takes the recovery material from an unlocked Cryptomator masterkey.</summary>
        public static CryptomatorRecoveryKey FromMasterkey(PerpetualMasterkey masterkey)
        {
            ArgumentNullException.ThrowIfNull(masterkey);
            return new CryptomatorRecoveryKey(masterkey.GetRaw());
        }

        /// <summary>
        /// Reads a recovery key from its words. Separators (spaces, line breaks, commas) and list
        /// numbers such as "7." are ignored, and case does not matter.
        /// </summary>
        /// <exception cref="FormatException">The text is not a complete, valid recovery key.</exception>
        public static CryptomatorRecoveryKey Parse(string words)
        {
            ArgumentNullException.ThrowIfNull(words);
            byte[] encoded = DecodeWords(words);
            try
            {
                byte[] rawKey = encoded[..RawKeyLength];
                if (!CryptographicOperations.FixedTimeEquals(Checksum(rawKey), encoded.AsSpan(RawKeyLength)))
                {
                    CryptographicOperations.ZeroMemory(rawKey);
                    throw new FormatException("The recovery key is incomplete or contains a wrong word.");
                }

                return new CryptomatorRecoveryKey(rawKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encoded);
            }
        }

        /// <summary>Like <see cref="Parse"/>, but returns false instead of throwing.</summary>
        public static bool TryParse(string? words, out CryptomatorRecoveryKey? recoveryKey)
        {
            recoveryKey = null;
            if (string.IsNullOrWhiteSpace(words))
            {
                return false;
            }

            try
            {
                recoveryKey = Parse(words);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        /// <summary>The recovery key as words separated by single spaces.</summary>
        public string ToWords()
        {
            ThrowIfDisposed();
            byte[] encoded = new byte[EncodedLength];
            try
            {
                _rawKey.CopyTo(encoded, 0);
                Checksum(_rawKey).CopyTo(encoded.AsSpan(RawKeyLength));
                var words = new List<string>(WordCount);
                for (int i = 0; i < encoded.Length; i += BytesPerWordPair)
                {
                    int bits = (encoded[i] << (2 * BitsPerByte)) | (encoded[i + 1] << BitsPerByte) | encoded[i + 2];
                    words.Add(CryptomatorRecoveryWordList.WordAt(bits >> CryptomatorRecoveryWordList.BitsPerWord));
                    words.Add(CryptomatorRecoveryWordList.WordAt(bits & WordMask));
                }

                return string.Join(' ', words);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encoded);
            }
        }

        /// <summary>The masterkey the recovery key stands for. The caller disposes it.</summary>
        public PerpetualMasterkey ToMasterkey()
        {
            ThrowIfDisposed();
            return new PerpetualMasterkey(_rawKey);
        }

        /// <summary>Wipes the key material from memory.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            CryptographicOperations.ZeroMemory(_rawKey);
            _disposed = true;
        }

        private static byte[] DecodeWords(string text)
        {
            string[] tokens = WordSeparator().Split(text.Trim())
                .Where(token => token.Length > 0 && !ListNumber().IsMatch(token))
                .ToArray();
            if (tokens.Length != WordCount)
            {
                throw new FormatException($"A recovery key has {WordCount} words, this one has {tokens.Length}.");
            }

            byte[] encoded = new byte[EncodedLength];
            for (int i = 0; i < tokens.Length; i += 2)
            {
                if (!CryptomatorRecoveryWordList.TryIndexOf(tokens[i], out int first))
                {
                    throw new FormatException($"Word {i + 1} of the recovery key is not a recovery key word.");
                }

                if (!CryptomatorRecoveryWordList.TryIndexOf(tokens[i + 1], out int second))
                {
                    throw new FormatException($"Word {i + 2} of the recovery key is not a recovery key word.");
                }

                int bits = (first << CryptomatorRecoveryWordList.BitsPerWord) | second;
                int offset = i / 2 * BytesPerWordPair;
                encoded[offset] = (byte)(bits >> (2 * BitsPerByte));
                encoded[offset + 1] = (byte)(bits >> BitsPerByte);
                encoded[offset + 2] = (byte)bits;
            }

            return encoded;
        }

        private static byte[] Checksum(ReadOnlySpan<byte> rawKey)
        {
            uint crc = uint.MaxValue;
            foreach (byte value in rawKey)
            {
                crc ^= value;
                for (int bit = 0; bit < BitsPerByte; bit++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ Crc32Polynomial : crc >> 1;
                }
            }

            crc = ~crc;
            return new[] { (byte)crc, (byte)(crc >> BitsPerByte) };
        }

        private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

        [GeneratedRegex(@"[\s,;]+")]
        private static partial Regex WordSeparator();

        [GeneratedRegex(@"^\d+[.):]?$")]
        private static partial Regex ListNumber();
    }
}
