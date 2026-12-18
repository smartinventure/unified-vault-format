// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Text;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.V3
{
    /// <summary>
    /// The seeds and the KDF salt of an unlocked UVF vault, from which all keys are derived. Reading is safe while
    /// another thread calls <see cref="AdoptSeeds"/>.
    /// </summary>
    public sealed class UVFMasterkeyImpl : UVFMasterkey
    {
        private readonly object _changes = new();
        private readonly byte[] _kdfSalt;

        // Never modified, only replaced. Null once the key is destroyed.
        private volatile SeedSet? _seeds;

        /// <summary>Takes the seeds and the salt from the payload of vault.uvf.</summary>
        /// <param name="payload">A validated payload.</param>
        /// <param name="specVersion">The spec version of the vault.</param>
        /// <exception cref="InvalidVaultFileException">A seed or the salt is malformed.</exception>
        public UVFMasterkeyImpl(UvfPayload payload, int specVersion)
        {
            ArgumentNullException.ThrowIfNull(payload);
            SpecVersion = specVersion;
            _kdfSalt = JsonMembers.DecodeBytes(payload.KdfSalt, "kdfSalt");
            _seeds = CopySeeds(ReadSeedIds(payload), payload, new Dictionary<int, byte[]>());
        }

        /// <summary>Creates a master key from single values, which are copied.</summary>
        /// <param name="seeds">The seeds by their ID.</param>
        /// <param name="kdfSalt">The KDF salt.</param>
        /// <param name="initialSeed">ID of the first seed.</param>
        /// <param name="latestSeed">ID of the seed for new files and directories.</param>
        /// <param name="specVersion">The spec version of the vault.</param>
        public UVFMasterkeyImpl(
            Dictionary<int, byte[]> seeds, byte[] kdfSalt, int initialSeed, int latestSeed, int specVersion = UvfSpec.DefaultVersion)
        {
            ArgumentNullException.ThrowIfNull(seeds);
            ArgumentNullException.ThrowIfNull(kdfSalt);
            SpecVersion = specVersion;
            _kdfSalt = (byte[])kdfSalt.Clone();
            _seeds = new SeedSet(seeds.ToDictionary(entry => entry.Key, entry => (byte[])entry.Value.Clone()), initialSeed, latestSeed);
        }

        /// <inheritdoc/>
        public int SpecVersion { get; }

        /// <inheritdoc/>
        public int InitialSeed => Seeds.Initial;

        /// <inheritdoc/>
        public int LatestSeed => Seeds.Latest;

        private SeedSet Seeds => _seeds ?? throw new ObjectDisposedException(GetType().FullName, "Masterkey has been destroyed");

        /// <summary>
        /// Takes over seeds that were added to vault.uvf while the vault is open. What is created from now on uses the
        /// latest seed of <paramref name="payload"/>.
        /// </summary>
        /// <param name="payload">The validated payload of a later version of the same vault file.</param>
        /// <exception cref="ArgumentException">The payload lacks a seed of this key, so it is not a later version.</exception>
        /// <exception cref="InvalidVaultFileException">A seed ID is malformed.</exception>
        public void AdoptSeeds(UvfPayload payload)
        {
            ArgumentNullException.ThrowIfNull(payload);
            lock (_changes)
            {
                SeedSet current = Seeds;

                // Checked on the IDs alone, so that a refused payload leaves no copy of a seed behind.
                SeedIds ids = ReadSeedIds(payload);
                if (ids.Initial != current.Initial || !current.ById.Keys.All(ids.ById.ContainsKey))
                {
                    throw new ArgumentException("The payload lacks a seed of this vault.", nameof(payload));
                }

                _seeds = CopySeeds(ids, payload, current.ById);
            }
        }

        /// <inheritdoc/>
        public int GetCurrentRevision() => LatestSeed;

        /// <inheritdoc/>
        public int GetInitialRevision() => InitialSeed;

        /// <inheritdoc/>
        public int GetFirstRevision() => InitialSeed;

        /// <inheritdoc/>
        public bool HasRevision(int revision) => Seeds.ById.ContainsKey(revision);

        /// <inheritdoc/>
        public byte[] GetRootDirId()
        {
            SeedSet seeds = Seeds;
            return UvfKdf.Derive(seeds.ById[seeds.Initial], _kdfSalt, UvfSpec.RootDirIdContext, UvfSpec.Key32Length);
        }

        /// <inheritdoc/>
        public DestroyableSecretKey SubKey(int seedId, int size, byte[] context, string algorithm)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentException.ThrowIfNullOrEmpty(algorithm);
            if (!Seeds.ById.TryGetValue(seedId, out byte[]? seed))
            {
                throw new ArgumentException($"No seed for revision {seedId}", nameof(seedId));
            }

            // UvfKdf holds every context to its one length (kdf/README.md).
            byte[] subkey = UvfKdf.Derive(seed, _kdfSalt, Encoding.UTF8.GetString(context), size);
            try
            {
                return new DestroyableSecretKey(subkey, algorithm);
            }
            finally
            {
                ZeroingOperations.ZeroMemory(subkey);
            }
        }

        /// <inheritdoc/>
        public bool IsDestroyed() => _seeds is null;

        /// <inheritdoc/>
        public void Destroy()
        {
            lock (_changes)
            {
                SeedSet? seeds = _seeds;
                _seeds = null;
                foreach (byte[] seed in seeds?.ById.Values ?? Enumerable.Empty<byte[]>())
                {
                    ZeroingOperations.ZeroMemory(seed);
                }
            }
        }

        /// <inheritdoc/>
        public void Dispose() => Destroy();

        // The seed IDs of the payload by their number. No seed is copied.
        private static SeedIds ReadSeedIds(UvfPayload payload)
        {
            try
            {
                return new SeedIds(
                    payload.Seeds.Keys.ToDictionary(SeedId.Parse, id => id),
                    SeedId.Parse(payload.InitialSeed),
                    SeedId.Parse(payload.LatestSeed));
            }
            catch (FormatException)
            {
                throw new InvalidVaultFileException("A seed ID is malformed.");
            }
        }

        // The payload keeps its own arrays, which its owner wipes. Seeds that are known already keep their array, as
        // another thread may be deriving a key from it.
        private static SeedSet CopySeeds(SeedIds ids, UvfPayload payload, IReadOnlyDictionary<int, byte[]> known)
            => new(
                ids.ById.ToDictionary(
                    entry => entry.Key,
                    entry => known.TryGetValue(entry.Key, out byte[]? seed) ? seed : (byte[])payload.Seeds[entry.Value].Clone()),
                ids.Initial,
                ids.Latest);

        private sealed record SeedIds(IReadOnlyDictionary<int, string> ById, int Initial, int Latest);

        private sealed record SeedSet(IReadOnlyDictionary<int, byte[]> ById, int Initial, int Latest);
    }
}
