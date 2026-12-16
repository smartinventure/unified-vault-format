using System.Text.Json;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// Key derivation and cost for the admin password, committed in the administrator's recipientDetails: for PBES2 as p2c
/// in io.speedbits.uvf.pbes2, for scrypt as <see cref="ScryptRecipient.CreateDetails"/> writes it. The unprotected
/// header must not be used for this (implementation-notes.md, "Key Derivation Parameters").
/// </summary>
internal static class AdminKeyCost
{
    /// <summary>The vendor-specific member in the recipientDetails of a PBES2 administrator.</summary>
    public const string Pbes2Member = UvfSpec.VendorPrefix + "pbes2";

    private const string IterationsMember = "p2c";

    /// <summary>
    /// Reads the cost. Every recipient can write the payload, so a cost that is missing, unusable or lower than the
    /// default is replaced by the default: the admin password must not become easier to guess.
    /// </summary>
    public static KeyDerivationParameters Read(RecipientDetails details, int minIterations)
    {
        if (details.Alg == KeyAlgorithm.AesKeyWrap)
        {
            return ReadScrypt(details) is { } scrypt
                ? KeyDerivationParameters.Scrypt(scrypt.Cost, scrypt.BlockSize, scrypt.Parallelization)
                : KeyDerivationParameters.Scrypt();
        }

        int committed = TryGetMember(details, Pbes2Member) is { } members
            && members[IterationsMember] is JsonValue value
            && value.TryGetValue(out int iterations)
            && iterations <= Pbes2Parameters.MaxIterations
                ? iterations
                : 0;
        return KeyDerivationParameters.Pbkdf2(Math.Max(committed, minIterations));
    }

    /// <summary>Stores the cost and leaves the other members alone.</summary>
    public static void Write(RecipientDetails details, Pbes2Parameters parameters)
        => details.Other[Pbes2Member] = StrictJson.ToElement(new JsonObject { [IterationsMember] = parameters.Iterations });

    private static ScryptParameters? ReadScrypt(RecipientDetails details)
    {
        if (TryGetMember(details, ScryptRecipient.ParametersMember) is not { } members)
        {
            return null;
        }

        try
        {
            ScryptParameters committed = ScryptParameters.ReadCost(members);
            bool isWeaker = (long)committed.Cost * committed.BlockSize
                < (long)ScryptParameters.DefaultCost * ScryptParameters.DefaultBlockSize;
            return isWeaker ? null : committed;
        }
        catch (Exception e) when (e is InvalidVaultFileException or ArgumentException)
        {
            return null;
        }
    }

    private static JsonObject? TryGetMember(RecipientDetails details, string name)
        => details.Other.TryGetValue(name, out JsonElement member) && member.ValueKind == JsonValueKind.Object
            ? JsonObject.Create(member)
            : null;
}
