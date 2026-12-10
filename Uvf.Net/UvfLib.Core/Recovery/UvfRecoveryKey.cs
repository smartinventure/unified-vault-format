// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using CryptographicOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Recovery
{
    /// <summary>
    /// The recovery key of a UVF vault: the vault's secret seeds and KDF salt, written as a list of
    /// words. With it a vault can be given a new password when the password is lost or when
    /// <c>vault.uvf</c> is damaged or deleted. Whoever holds it can read the vault without the
    /// password, so it must be kept as safely as the files themselves. A key rotation adds a seed,
    /// so the recovery key has to be created again afterwards.
    /// </summary>
    /// <remarks>
    /// Binary layout before word encoding: format version, flags, salt length, salt, seed count,
    /// seeds (4-byte big-endian id + 32-byte value, initial seed first, latest seed last), and the
    /// first 4 bytes of the SHA-256 of everything before. The bytes are written as 11-bit words of
    /// the BIP-0039 English list, padded with zero bits.
    /// </remarks>
    public sealed partial class UvfRecoveryKey : IDisposable
    {
        private const byte FormatVersion = 1;
        private const byte EncryptFilenamesFlag = 0x01;
        private const int HeaderLength = 3;
        private const int SeedIdLength = 4;
        private const int SeedLength = 32;
        private const int ChecksumLength = 4;
        private const int RootDirIdLength = 32;
        private const int RawKeyLength = 32;
        private const int BitsPerByte = 8;
        private const int WordMask = (1 << RecoveryWordList.BitsPerWord) - 1;
        private const string KdfType = "HKDF-SHA512";
        private const string CreatedFormat = "yyyy-MM-ddTHH:mm:ssZ";
        private static readonly byte[] RootDirIdContext = Encoding.ASCII.GetBytes("rootDirId");

        private readonly byte[] _kdfSalt;
        private readonly List<KeyValuePair<int, byte[]>> _seeds;
        private bool _disposed;

        private UvfRecoveryKey(byte[] kdfSalt, List<KeyValuePair<int, byte[]>> seeds, bool encryptFilenames)
        {
            _kdfSalt = kdfSalt;
            _seeds = seeds;
            EncryptFilenames = encryptFilenames;
        }

        /// <summary>Whether the vault encrypts file names.</summary>
        public bool EncryptFilenames { get; }

        /// <summary>The number of seeds (1 plus one per key rotation).</summary>
        public int SeedCount => _seeds.Count;

        /// <summary>
        /// Takes the recovery material from a decrypted vault payload.
        /// </summary>
        /// <exception cref="NotSupportedException">The vault does not use HKDF-SHA512 seeds of 32 bytes.</exception>
        public static UvfRecoveryKey FromPayload(UvfMasterkeyPayload payload)
        {
            ArgumentNullException.ThrowIfNull(payload);
            if (!string.Equals(payload.Kdf?.Type, KdfType, StringComparison.OrdinalIgnoreCase))
            {
                throw new NotSupportedException($"A recovery key needs a vault whose seeds use {KdfType}.");
            }

            string json = JsonSerializer.Serialize(payload, UvfJsonContext.Default.UvfMasterkeyPayload);
            UVFMasterkey masterkey = UVFMasterkey.FromDecryptedPayload(json);
            try
            {
                byte[] salt = masterkey.KdfSalt;
                if (salt.Length == 0 || salt.Length > byte.MaxValue)
                {
                    throw new NotSupportedException("The vault's KDF salt has an unsupported length.");
                }

                return new UvfRecoveryKey(salt, OrderSeeds(masterkey), payload.Config?.EncryptFilenames ?? true);
            }
            finally
            {
                (masterkey as IDisposable)?.Dispose();
            }
        }

        /// <summary>
        /// Reads a recovery key from its words. Separators (spaces, line breaks, commas) and list
        /// numbers such as "7." are ignored, case does not matter, and a word may be shortened to its
        /// first four letters.
        /// </summary>
        /// <exception cref="FormatException">The text is not a complete, valid recovery key.</exception>
        public static UvfRecoveryKey Parse(string words)
        {
            ArgumentNullException.ThrowIfNull(words);
            byte[] data = DecodeWords(words);
            try
            {
                return Deserialize(data);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }

        /// <summary>Like <see cref="Parse"/>, but returns false instead of throwing.</summary>
        public static bool TryParse(string? words, out UvfRecoveryKey? recoveryKey)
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
            byte[] data = Serialize();
            try
            {
                return EncodeWords(data);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }

        /// <summary>
        /// Builds a vault payload from the recovery key. The seeds, salt and root directory are the
        /// original ones, so every existing file stays readable; the payload can then be wrapped
        /// for a new password.
        /// </summary>
        public UvfMasterkeyPayload ToPayload()
        {
            ThrowIfDisposed();
            DateTime firstCreated = DateTime.UtcNow.AddSeconds(-_seeds.Count);
            var seeds = new List<PayloadSeed>(_seeds.Count);
            for (int i = 0; i < _seeds.Count; i++)
            {
                byte[] seedId = new byte[SeedIdLength];
                BinaryPrimitives.WriteInt32BigEndian(seedId, _seeds[i].Key);
                seeds.Add(new PayloadSeed
                {
                    Id = Jose.Base64Url.Encode(seedId),
                    Value = Jose.Base64Url.Encode(_seeds[i].Value),
                    Created = firstCreated.AddSeconds(i).ToString(CreatedFormat, CultureInfo.InvariantCulture),
                });
            }

            byte[] rootDirId = HKDF.DeriveKey(HashAlgorithmName.SHA512, _seeds[0].Value, RootDirIdLength, _kdfSalt, RootDirIdContext);
            return new UvfMasterkeyPayload
            {
                UvfSpecVersion = 1,
                Keys = new List<PayloadKey>
                {
                    new() { Id = "1", Purpose = "org.cryptomator.masterkey", Alg = "AES-256-RAW", Value = Jose.Base64Url.Encode(RandomNumberGenerator.GetBytes(RawKeyLength)) },
                    new() { Id = "2", Purpose = "org.cryptomator.hmacMasterkey", Alg = "HMAC-SHA256-RAW", Value = Jose.Base64Url.Encode(RandomNumberGenerator.GetBytes(RawKeyLength)) },
                },
                Kdf = new PayloadKdf { Type = KdfType, Salt = Jose.Base64Url.Encode(_kdfSalt) },
                Seeds = seeds,
                RootDirId = Jose.Base64Url.Encode(rootDirId),
                Config = new UvfLibNetConfig { EncryptFilenames = EncryptFilenames },
            };
        }

        /// <summary>Wipes the key material from memory.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            CryptographicOperations.ZeroMemory(_kdfSalt);
            foreach (var seed in _seeds)
            {
                CryptographicOperations.ZeroMemory(seed.Value);
            }

            _disposed = true;
        }

        private static List<KeyValuePair<int, byte[]>> OrderSeeds(UVFMasterkey masterkey)
        {
            int initial = masterkey.InitialSeed;
            int latest = masterkey.LatestSeed;
            var orderedIds = masterkey.Seeds.Keys
                .OrderBy(id => id == initial ? 0 : id == latest ? 2 : 1)
                .ThenBy(id => id)
                .ToList();
            if (orderedIds.Count == 0 || orderedIds.Count > byte.MaxValue || !masterkey.Seeds.ContainsKey(initial))
            {
                throw new NotSupportedException("The vault's seeds cannot be written as a recovery key.");
            }

            var seeds = new List<KeyValuePair<int, byte[]>>(orderedIds.Count);
            foreach (int id in orderedIds)
            {
                byte[] value = masterkey.Seeds[id];
                if (value.Length != SeedLength)
                {
                    throw new NotSupportedException("The vault has a seed of an unsupported length.");
                }

                seeds.Add(new KeyValuePair<int, byte[]>(id, (byte[])value.Clone()));
            }

            return seeds;
        }

        private byte[] Serialize()
        {
            int bodyLength = HeaderLength + _kdfSalt.Length + 1 + (_seeds.Count * (SeedIdLength + SeedLength));
            byte[] data = new byte[bodyLength + ChecksumLength];
            int offset = 0;
            data[offset++] = FormatVersion;
            data[offset++] = EncryptFilenames ? EncryptFilenamesFlag : (byte)0;
            data[offset++] = (byte)_kdfSalt.Length;
            _kdfSalt.CopyTo(data, offset);
            offset += _kdfSalt.Length;
            data[offset++] = (byte)_seeds.Count;
            foreach (var seed in _seeds)
            {
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), seed.Key);
                offset += SeedIdLength;
                seed.Value.CopyTo(data, offset);
                offset += SeedLength;
            }

            Checksum(data.AsSpan(0, bodyLength)).CopyTo(data.AsSpan(bodyLength));
            return data;
        }

        private static UvfRecoveryKey Deserialize(byte[] data)
        {
            var reader = new SpanReader(data);
            if (reader.ReadByte() != FormatVersion)
            {
                throw new FormatException("This recovery key was made by a newer version or is not a recovery key.");
            }

            bool encryptFilenames = (reader.ReadByte() & EncryptFilenamesFlag) != 0;
            byte[] salt = reader.ReadBytes(reader.ReadByte());
            int seedCount = reader.ReadByte();
            var seeds = new List<KeyValuePair<int, byte[]>>(seedCount);
            for (int i = 0; i < seedCount; i++)
            {
                int id = BinaryPrimitives.ReadInt32BigEndian(reader.ReadBytes(SeedIdLength));
                seeds.Add(new KeyValuePair<int, byte[]>(id, reader.ReadBytes(SeedLength)));
            }

            int bodyLength = reader.Position;
            byte[] checksum = reader.ReadBytes(ChecksumLength);
            bool hasOnlyPadding = data.AsSpan(reader.Position).IndexOfAnyExcept((byte)0) < 0 && data.Length - reader.Position <= 1;
            var recoveryKey = new UvfRecoveryKey(salt, seeds, encryptFilenames);
            if (salt.Length == 0 || seedCount == 0 || !hasOnlyPadding
                || !CryptographicOperations.FixedTimeEquals(checksum, Checksum(data.AsSpan(0, bodyLength))))
            {
                recoveryKey.Dispose();
                throw new FormatException("The recovery key is incomplete or contains a wrong word.");
            }

            return recoveryKey;
        }

        private static byte[] Checksum(ReadOnlySpan<byte> body) => SHA256.HashData(body)[..ChecksumLength];

        private static string EncodeWords(byte[] data)
        {
            var words = new List<string>((data.Length * BitsPerByte / RecoveryWordList.BitsPerWord) + 1);
            int accumulator = 0;
            int bitCount = 0;
            foreach (byte value in data)
            {
                accumulator = (accumulator << BitsPerByte) | value;
                bitCount += BitsPerByte;
                while (bitCount >= RecoveryWordList.BitsPerWord)
                {
                    bitCount -= RecoveryWordList.BitsPerWord;
                    words.Add(RecoveryWordList.WordAt((accumulator >> bitCount) & WordMask));
                    accumulator &= (1 << bitCount) - 1;
                }
            }

            if (bitCount > 0)
            {
                words.Add(RecoveryWordList.WordAt((accumulator << (RecoveryWordList.BitsPerWord - bitCount)) & WordMask));
            }

            return string.Join(' ', words);
        }

        private static byte[] DecodeWords(string text)
        {
            string[] tokens = WordSeparator().Split(text.Trim())
                .Where(token => token.Length > 0 && !ListNumber().IsMatch(token))
                .ToArray();
            if (tokens.Length == 0)
            {
                throw new FormatException("The recovery key is empty.");
            }

            var bytes = new List<byte>(tokens.Length * RecoveryWordList.BitsPerWord / BitsPerByte);
            int accumulator = 0;
            int bitCount = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (!RecoveryWordList.TryIndexOf(tokens[i], out int index))
                {
                    throw new FormatException($"Word {i + 1} of the recovery key is not a recovery key word.");
                }

                accumulator = (accumulator << RecoveryWordList.BitsPerWord) | index;
                bitCount += RecoveryWordList.BitsPerWord;
                while (bitCount >= BitsPerByte)
                {
                    bitCount -= BitsPerByte;
                    bytes.Add((byte)(accumulator >> bitCount));
                    accumulator &= (1 << bitCount) - 1;
                }
            }

            if (accumulator != 0)
            {
                throw new FormatException("The recovery key is incomplete or contains a wrong word.");
            }

            return bytes.ToArray();
        }

        private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

        [GeneratedRegex(@"[\s,;]+")]
        private static partial Regex WordSeparator();

        [GeneratedRegex(@"^\d+[.):]?$")]
        private static partial Regex ListNumber();

        private ref struct SpanReader
        {
            private readonly ReadOnlySpan<byte> _data;

            public SpanReader(ReadOnlySpan<byte> data)
            {
                _data = data;
                Position = 0;
            }

            public int Position { get; private set; }

            public byte ReadByte() => ReadBytes(1)[0];

            public byte[] ReadBytes(int count)
            {
                if (Position + count > _data.Length)
                {
                    throw new FormatException("The recovery key is incomplete or contains a wrong word.");
                }

                byte[] result = _data.Slice(Position, count).ToArray();
                Position += count;
                return result;
            }
        }
    }
}
