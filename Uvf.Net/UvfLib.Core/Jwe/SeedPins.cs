using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <summary>
/// Digests of the seeds an application has seen in a vault (implementation-notes.md, "Seed Pinning"). A vault file
/// that lacks one of them is an older or forged version. Digests are not secret, but they have to be stored where
/// nobody with access to the vault's storage can change them.
/// </summary>
public sealed class SeedPins
{
    private readonly byte[][] _digests;

    /// <summary>Creates the set from stored digests.</summary>
    /// <exception cref="ArgumentException">A digest does not have 32 bytes.</exception>
    public SeedPins(IEnumerable<byte[]> digests)
    {
        ArgumentNullException.ThrowIfNull(digests);
        _digests = digests.Select(digest => (byte[])digest.Clone()).ToArray();
        if (_digests.Any(digest => digest.Length != UvfSpec.Key32Length))
        {
            throw new ArgumentException($"A seed digest has {UvfSpec.Key32Length} bytes.", nameof(digests));
        }
    }

    /// <summary>No pins: the vault is opened for the first time, and a rollback can't be detected.</summary>
    public static SeedPins None { get; } = new(Array.Empty<byte[]>());

    /// <summary>The digests of all seeds in a validated payload, to be stored and passed in next time.</summary>
    /// <exception cref="InvalidVaultFileException">A seed or the kdfSalt is malformed.</exception>
    public static IReadOnlyList<byte[]> DigestsOf(UvfPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        byte[] kdfSalt = JsonMembers.DecodeBytes(payload.KdfSalt, "kdfSalt");
        return payload.Seeds.Values.Select(seed => DigestOf(seed, kdfSalt)).ToArray();
    }

    /// <summary>Whether a payload contains every pinned seed.</summary>
    /// <exception cref="InvalidVaultFileException">A seed or the kdfSalt is malformed.</exception>
    public bool AreAllIn(UvfPayload payload) => AreAllIn(DigestsOf(payload));

    /// <summary>The digest of one seed in its text form.</summary>
    internal static byte[] DigestOf(string encodedSeed, byte[] kdfSalt)
    {
        byte[] seed = JsonMembers.DecodeBytes(encodedSeed, "seed");
        try
        {
            return seed.Length == UvfSpec.SeedLength
                ? SeedId.Digest(seed, kdfSalt)
                : throw new InvalidVaultFileException($"A seed does not have {UvfSpec.SeedLength} bytes.");
        }
        finally
        {
            ZeroingOperations.ZeroMemory(seed);
        }
    }

    /// <summary>Whether every pinned digest is among the given ones.</summary>
    internal bool AreAllIn(IReadOnlyCollection<byte[]> digests)
        => _digests.All(pinned => digests.Any(digest => ZeroingOperations.FixedTimeEquals(pinned, digest)));
}
