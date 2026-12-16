// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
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
        private const byte Flags = 0x01; // file names are encrypted, as in every UVF vault
        private const int HeaderLength = 3;
        private const int SeedIdLength = 4;
        private const int SeedLength = 32;
        private const int ChecksumLength = 4;
        private const int BitsPerByte = 8;
        private const int WordMask = (1 << RecoveryWordList.BitsPerWord) - 1;

        private readonly byte[] _kdfSalt;
        private readonly List<KeyValuePair<int, byte[]>> _seeds;
        private bool _disposed;

        private UvfRecoveryKey(byte[] kdfSalt, List<KeyValuePair<int, byte[]>> seeds)
        {
            _kdfSalt = kdfSalt;
            _seeds = seeds;
        }

        /// <summary>The number of seeds (1 plus one per key rotation).</summary>
        public int SeedCount => _seeds.Count;

        /// <summary>Takes the recovery material from the validated payload of a vault file.</summary>
        /// <exception cref="NotSupportedException">The vault has too many seeds.</exception>
        /// <exception cref="InvalidVaultFileException">A seed or the salt is malformed.</exception>
        public static UvfRecoveryKey FromPayload(UvfPayload payload)
        {
            ArgumentNullException.ThrowIfNull(payload);
            if (payload.Seeds.Count > byte.MaxValue)
            {
                throw new NotSupportedException("The vault's seeds cannot be written as a recovery key.");
            }

            return new UvfRecoveryKey(JsonMembers.DecodeBytes(payload.KdfSalt, "kdfSalt"), OrderSeeds(payload));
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
        /// Builds a vault payload without recipients from the recovery key. The seeds, salt and root directory are the
        /// original ones, so every existing file stays readable. The recovery key contains neither the spec version nor
        /// the threshold for name shortening; the payload has those of new vaults.
        /// </summary>
        public UvfPayload ToPayload()
        {
            ThrowIfDisposed();
            var payload = new UvfPayload
            {
                SpecVersion = UvfSpec.DefaultVersion,
                FileFormat = UvfSpec.FileFormat,
                NameFormat = UvfSpec.NameFormat,
                Kdf = UvfSpec.KdfName,
                KdfSalt = Base64Url.Encode(_kdfSalt),
                InitialSeed = SeedId.ToText(_seeds[0].Key),
                LatestSeed = SeedId.ToText(_seeds[^1].Key),
                NameShorteningThreshold = UvfSpec.DefaultNameShorteningThreshold,
            };
            foreach ((int id, byte[] seed) in _seeds)
            {
                payload.Seeds[SeedId.ToText(id)] = Base64Url.Encode(seed);
            }

            return payload;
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

        // Initial seed first, latest seed last.
        private static List<KeyValuePair<int, byte[]>> OrderSeeds(UvfPayload payload)
            => payload.Seeds
                .OrderBy(entry => entry.Key == payload.InitialSeed ? 0 : entry.Key == payload.LatestSeed ? 2 : 1)
                .ThenBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => KeyValuePair.Create(SeedId.Parse(entry.Key), JsonMembers.DecodeBytes(entry.Value, "seed")))
                .ToList();

        private byte[] Serialize()
        {
            int bodyLength = HeaderLength + _kdfSalt.Length + 1 + (_seeds.Count * (SeedIdLength + SeedLength));
            byte[] data = new byte[bodyLength + ChecksumLength];
            int offset = 0;
            data[offset++] = FormatVersion;
            data[offset++] = Flags;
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

            bool hasKnownFlags = reader.ReadByte() == Flags;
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
            var recoveryKey = new UvfRecoveryKey(salt, seeds);
            if (salt.Length == 0 || seedCount == 0 || !hasOnlyPadding
                || !CryptographicOperations.FixedTimeEquals(checksum, Checksum(data.AsSpan(0, bodyLength))))
            {
                recoveryKey.Dispose();
                throw new FormatException("The recovery key is incomplete or contains a wrong word.");
            }

            if (!hasKnownFlags)
            {
                recoveryKey.Dispose();
                throw new FormatException("This recovery key belongs to a vault of an unsupported kind.");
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
