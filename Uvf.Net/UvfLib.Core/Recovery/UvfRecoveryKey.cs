// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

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
    /// password, so it must be kept as safely as the files themselves. Every change of a password, every
    /// removed user and every recovery adds a seed, so the recovery key has to be created again afterwards.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Binary layout before word encoding, numbers big-endian: format version (1 byte, 2), spec version (1 byte),
    /// <c>nameShorteningThreshold</c> (signed, 4 bytes; 0 if the payload has none), KDF salt (32 bytes), seed count (2 bytes),
    /// seeds (32 bytes each, initial seed first, latest seed last; their IDs are derived), and the first 4 bytes of the
    /// SHA-256 of everything before. The bytes are written as 11-bit words of the BIP-0039 English list, padded with zero bits.
    /// </para>
    /// <para>
    /// Members of the payload that the specification doesn't define are not contained. If a payload names the initial seed
    /// as the latest although there are others, one of the others is last here. A recovery adds a new latest seed anyway.
    /// </para>
    /// </remarks>
    public sealed class UvfRecoveryKey : IDisposable
    {
        private readonly int _specVersion;
        private readonly int? _nameShorteningThreshold;
        private readonly byte[] _kdfSalt;
        private readonly IReadOnlyList<byte[]> _seeds;
        private bool _disposed;

        // Takes over the arrays and wipes them in the end.
        internal UvfRecoveryKey(int specVersion, int? nameShorteningThreshold, byte[] kdfSalt, IReadOnlyList<byte[]> seeds)
        {
            _specVersion = specVersion;
            _nameShorteningThreshold = nameShorteningThreshold;
            _kdfSalt = kdfSalt;
            _seeds = seeds;
        }

        /// <summary>The number of seeds (1 plus one per key rotation).</summary>
        public int SeedCount => _seeds.Count;

        /// <summary>Takes the recovery material from the validated payload of a vault file.</summary>
        /// <param name="payload">The payload.</param>
        /// <param name="specVersion">The spec version of the vault file.</param>
        /// <exception cref="ArgumentException">The payload is for another spec version.</exception>
        /// <exception cref="NotSupportedException">The vault has too many seeds.</exception>
        /// <exception cref="InvalidVaultFileException">The payload is malformed.</exception>
        public static UvfRecoveryKey FromPayload(UvfPayload payload, int specVersion)
        {
            ArgumentNullException.ThrowIfNull(payload);
            if (payload.SpecVersion != specVersion)
            {
                throw new ArgumentException("The payload is for another spec version than that of the file.", nameof(specVersion));
            }

            if (payload.Seeds.Count > UvfRecoveryKeyFormat.MaxSeeds)
            {
                throw new NotSupportedException("The vault has too many seeds for a recovery key.");
            }

            if (!UvfSpec.SupportedVersions.Contains(specVersion)
                || !UvfPayloadValidator.IsNameShorteningThresholdAllowed(specVersion, payload.NameShorteningThreshold)
                || !payload.Seeds.ContainsKey(payload.InitialSeed)
                || !payload.Seeds.ContainsKey(payload.LatestSeed))
            {
                throw new InvalidVaultFileException("The payload is not valid.");
            }

            var seeds = new List<byte[]>(payload.Seeds.Count);
            var recoveryKey = new UvfRecoveryKey(
                specVersion, payload.NameShorteningThreshold, Decode(payload.KdfSalt, "kdfSalt", UvfSpec.KdfSaltLength), seeds);
            try
            {
                foreach (string id in OrderSeedIds(payload))
                {
                    seeds.Add(Copy(payload.Seeds[id], "seed", UvfSpec.SeedLength));
                }

                return recoveryKey;
            }
            catch
            {
                recoveryKey.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Reads a recovery key from its words. Separators (spaces, line breaks, commas) and list
        /// numbers such as "7." are ignored, case does not matter, and a word may be shortened to its
        /// first four letters.
        /// </summary>
        /// <exception cref="FormatException">
        /// The text is not a complete, valid recovery key, or one that was made before version 2.0.
        /// </exception>
        public static UvfRecoveryKey Parse(string words)
        {
            ArgumentNullException.ThrowIfNull(words);
            byte[] data = RecoveryWordCode.Decode(words);
            try
            {
                return UvfRecoveryKeyFormat.Read(data);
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
            byte[] data = UvfRecoveryKeyFormat.Write(_specVersion, _nameShorteningThreshold, _kdfSalt, _seeds);
            try
            {
                return RecoveryWordCode.Encode(data);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }

        /// <summary>
        /// Builds a vault payload without recipients from the recovery key. The spec version, threshold for name
        /// shortening, seeds, salt and root directory are the original ones, so every existing file stays readable. The
        /// caller disposes it.
        /// </summary>
        public UvfPayload ToPayload()
        {
            ThrowIfDisposed();
            string[] ids = SeedIds();
            var payload = new UvfPayload
            {
                SpecVersion = _specVersion,
                FileFormat = UvfSpec.FileFormat,
                NameFormat = UvfSpec.NameFormat,
                Kdf = UvfSpec.KdfName,
                KdfSalt = Base64Url.Encode(_kdfSalt),
                InitialSeed = ids[0],
                LatestSeed = ids[^1],
                NameShorteningThreshold = _nameShorteningThreshold,
            };
            for (int i = 0; i < ids.Length; i++)
            {
                payload.Seeds[ids[i]] = (byte[])_seeds[i].Clone();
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
            foreach (byte[] seed in _seeds)
            {
                CryptographicOperations.ZeroMemory(seed);
            }

            _disposed = true;
        }

        /// <summary>Whether a payload can hold all seeds.</summary>
        internal bool HasDistinctSeedIds() => SeedIds().Distinct(StringComparer.Ordinal).Count() == _seeds.Count;

        private string[] SeedIds()
            => _seeds.Select(seed => SeedId.ToText(SeedId.FromDigest(SeedId.Digest(seed, _kdfSalt)))).ToArray();

        // Initial seed first, latest seed last.
        private static IEnumerable<string> OrderSeedIds(UvfPayload payload)
            => payload.Seeds.Keys
                .OrderBy(id => id == payload.InitialSeed ? 0 : id == payload.LatestSeed ? 2 : 1)
                .ThenBy(id => id, StringComparer.Ordinal);

        private static byte[] Decode(string text, string name, int length)
        {
            byte[] value = JsonMembers.DecodeBytes(text, name);
            if (value.Length == length)
            {
                return value;
            }

            CryptographicOperations.ZeroMemory(value);
            throw new InvalidVaultFileException($"The {name} does not have {length} bytes.");
        }

        private static byte[] Copy(byte[] value, string name, int length)
            => value.Length == length
                ? (byte[])value.Clone()
                : throw new InvalidVaultFileException($"The {name} does not have {length} bytes.");

        private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
