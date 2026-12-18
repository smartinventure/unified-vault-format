using System.Numerics;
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

    /// <summary>Highest PBES2 iteration count that is written.</summary>
    public const int MaxIterations = 1_000_000;

    /// <summary>Highest scrypt cost N that is written, that of <see cref="KeyDerivationParameters.HighSecurityScrypt"/>.</summary>
    public const int MaxScryptCost = 131_072;

    private const string IterationsMember = "p2c";

    /// <summary>
    /// The committed cost, if the administrator's entry was really made with it and <see cref="IsInRange"/> allows it;
    /// otherwise the default.
    /// </summary>
    /// <remarks>
    /// Every recipient can write the payload, and everybody the header. But an entry with another cost that the admin
    /// password opens takes a key derived from that password. So a committed value that equals the one in an entry the
    /// password has opened is normally the administrator's own. The exception is a password that is also used in a vault
    /// that somebody else administers, who can take such a key from there. That is why the range is limited, and why a
    /// value outside of it gives the default and not the limit; within the range, such a person can raise the cost.
    /// </remarks>
    /// <param name="details">The administrator's recipientDetails.</param>
    /// <param name="openedEntry">The administrator's entry, from which the password has just unwrapped the key of the file.</param>
    /// <param name="minIterations">The default for PBES2.</param>
    public static KeyDerivationParameters ReadProven(
        RecipientDetails details,
        JweRecipientEntry openedEntry,
        int minIterations)
    {
        if (details.Alg == KeyAlgorithm.AesKeyWrap)
        {
            ScryptParameters used = ScryptRecipient.ReadParameters(openedEntry);
            KeyDerivationParameters scrypt = KeyDerivationParameters.Scrypt(used.Cost, used.BlockSize, used.Parallelization);
            bool isCommitted = TryGetMember(details, ScryptRecipient.ParametersMember) is { } cost && used.HasCost(cost);
            return isCommitted && IsInRange(scrypt, minIterations) ? scrypt : KeyDerivationParameters.Scrypt();
        }

        KeyDerivationParameters pbes2 = KeyDerivationParameters.Pbkdf2(Pbes2Parameters.Read(openedEntry.Members).Iterations);
        bool isSame = TryGetMember(details, Pbes2Member)?[IterationsMember] is JsonValue value
            && value.TryGetValue(out int committed)
            && committed == pbes2.Pbkdf2Iterations;
        return isSame && IsInRange(pbes2, minIterations) ? pbes2 : KeyDerivationParameters.Pbkdf2(minIterations);
    }

    /// <summary>
    /// Whether files are written with this cost: from the default to the maximum, and for scrypt only with the default r
    /// and p and a power of two as N. Files with other costs can be read.
    /// </summary>
    public static bool IsInRange(KeyDerivationParameters cost, int minIterations)
        => cost.Method == KeyDerivationMethod.Scrypt
            ? cost.ScryptN is >= ScryptParameters.DefaultCost and <= MaxScryptCost
                && BitOperations.IsPow2(cost.ScryptN)
                && cost.ScryptR == ScryptParameters.DefaultBlockSize
                && cost.ScryptP == ScryptParameters.DefaultParallelization
            : cost.Pbkdf2Iterations >= minIterations && cost.Pbkdf2Iterations <= MaxIterations;

    /// <summary>Stores the cost and leaves the other members alone.</summary>
    public static void Write(RecipientDetails details, Pbes2Parameters parameters)
        => details.Other[Pbes2Member] = StrictJson.ToElement(new JsonObject { [IterationsMember] = parameters.Iterations });

    private static JsonObject? TryGetMember(RecipientDetails details, string name)
        => details.Other.TryGetValue(name, out JsonElement member) && member.ValueKind == JsonValueKind.Object
            ? JsonObject.Create(member)
            : null;
}
