using System.Text.Json;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe.Recipients;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe;

/// <summary>
/// The checks on unlock: implementation-notes.md, "Validation on Unlock", and the format checks in
/// vault-metadata/README.md, "Encrypted Payload". The parameters of a recipient's key derivation are not checked here but
/// when its key is unwrapped, so that an unusable recipient doesn't keep the others from unlocking the vault.
/// </summary>
public static class UvfPayloadValidator
{
    private const string AlgorithmMember = "alg";

    /// <summary>Has to pass before any key is derived from the payload.</summary>
    /// <exception cref="InvalidVaultFileException">A check failed. The vault must not be unlocked.</exception>
    /// <exception cref="VaultFileRolledBackException">A pinned seed is missing.</exception>
    /// <exception cref="ArgumentException">The payload was parsed for another spec version than that of the file.</exception>
    public static void Validate(JweFile file, UvfPayload payload, SeedPins pins)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(pins);

        int specVersion = file.SpecVersion;
        if (payload.SpecVersion != specVersion)
        {
            throw new ArgumentException("The payload was parsed for another spec version than that of the file.", nameof(payload));
        }

        ValidateFormats(payload);
        if (specVersion >= UvfSpec.NameShorteningVersion)
        {
            ValidateNameShorteningThreshold(specVersion, payload.NameShorteningThreshold);
        }

        ValidateRecipients(file.Recipients, payload.RecipientDetails);
        if (!pins.AreAllIn(ValidateSeeds(payload)))
        {
            throw new VaultFileRolledBackException();
        }
    }

    /// <summary>Whether a file of this spec version can have this threshold; null means that it has none.</summary>
    internal static bool IsNameShorteningThresholdAllowed(int specVersion, int? threshold)
        => threshold is null
            || (specVersion >= UvfSpec.NameShorteningVersion
                && threshold is UvfSpec.NameShorteningDisabled or >= UvfSpec.MinNameShorteningThreshold);

    private static void ValidateFormats(UvfPayload payload)
    {
        if (payload.FileFormat != UvfSpec.FileFormat)
        {
            throw new InvalidVaultFileException("The fileFormat is not supported.");
        }

        if (payload.NameFormat != UvfSpec.NameFormat)
        {
            throw new InvalidVaultFileException("The nameFormat is not supported.");
        }

        if (payload.Kdf != UvfSpec.KdfName)
        {
            throw new InvalidVaultFileException("The kdf is not supported.");
        }
    }

    private static void ValidateNameShorteningThreshold(int specVersion, int? threshold)
    {
        if (!IsNameShorteningThresholdAllowed(specVersion, threshold))
        {
            throw new InvalidVaultFileException(
                $"The {UvfSpec.NameShorteningThresholdMember} is neither {UvfSpec.NameShorteningDisabled} " +
                $"nor at least {UvfSpec.MinNameShorteningThreshold}.");
        }
    }

    private static void ValidateRecipients(
        IReadOnlyList<JweRecipientEntry> recipients,
        Dictionary<string, RecipientDetails> recipientDetails)
    {
        var keyIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (JweRecipientEntry recipient in recipients)
        {
            if (!keyIds.Add(recipient.KeyId))
            {
                throw new InvalidVaultFileException("Two recipients have the same kid.");
            }

            if (!recipientDetails.TryGetValue(recipient.KeyId, out RecipientDetails? details))
            {
                throw new InvalidVaultFileException("A recipient has no recipientDetails.");
            }

            ValidateRecipient(recipient, details);
        }

        if (keyIds.Count != recipientDetails.Count)
        {
            throw new InvalidVaultFileException("The recipientDetails contain an entry without a recipient.");
        }
    }

    private static void ValidateRecipient(JweRecipientEntry recipient, RecipientDetails details)
    {
        if (recipient.Algorithm != details.Alg)
        {
            throw new InvalidVaultFileException("The alg of a recipient differs from its recipientDetails.");
        }

        KeyAlgorithmKind kind = KeyAlgorithm.KindOf(details.Alg);
        if (kind == KeyAlgorithmKind.Symmetric && details.Jwk is not null)
        {
            throw new InvalidVaultFileException("The recipientDetails of a symmetric recipient contain a jwk.");
        }

        if (kind == KeyAlgorithmKind.PublicKey && details.Jwk is null)
        {
            throw new InvalidVaultFileException("The recipientDetails of a public-key recipient contain no jwk.");
        }

        if (details.Jwk is { } jwk)
        {
            ValidateJwk(jwk, details.Alg);
        }
    }

    private static void ValidateJwk(JsonElement jwk, string algorithm)
    {
        if (jwk.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidVaultFileException("A jwk is not a JSON object.");
        }

        if (jwk.TryGetProperty(AlgorithmMember, out JsonElement jwkAlgorithm)
            && (jwkAlgorithm.ValueKind != JsonValueKind.String || jwkAlgorithm.GetString() != algorithm))
        {
            throw new InvalidVaultFileException("The alg of a jwk differs from that of its recipientDetails.");
        }
    }

    // Returns the digests of all seeds.
    private static List<byte[]> ValidateSeeds(UvfPayload payload)
    {
        byte[] kdfSalt = JsonMembers.DecodeBytes(payload.KdfSalt, "kdfSalt");
        if (kdfSalt.Length != UvfSpec.KdfSaltLength)
        {
            throw new InvalidVaultFileException($"The kdfSalt does not have {UvfSpec.KdfSaltLength} bytes.");
        }

        if (payload.Seeds.Count == 0)
        {
            throw new InvalidVaultFileException("The payload contains no seeds.");
        }

        var digests = new List<byte[]>(payload.Seeds.Count);
        foreach ((string id, byte[] seed) in payload.Seeds)
        {
            byte[] digest = SeedPins.DigestOf(seed, kdfSalt);

            // The ID is public: every file header contains it. Comparing the text also rejects other encodings of it.
            if (SeedId.ToText(SeedId.FromDigest(digest)) != id)
            {
                throw new InvalidVaultFileException("A seed ID does not match its seed.");
            }

            digests.Add(digest);
        }

        if (!payload.Seeds.ContainsKey(payload.InitialSeed))
        {
            throw new InvalidVaultFileException("The initialSeed is not among the seeds.");
        }

        if (!payload.Seeds.ContainsKey(payload.LatestSeed))
        {
            throw new InvalidVaultFileException("The latestSeed is not among the seeds.");
        }

        return digests;
    }
}
