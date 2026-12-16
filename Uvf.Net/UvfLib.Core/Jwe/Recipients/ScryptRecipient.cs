using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Generators;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// Password recipients with scrypt: algorithm A256KW and the scrypt parameters in a vendor-specific header member.
/// Only applications that know this member can open them.
/// </summary>
public static class ScryptRecipient
{
    /// <summary>The vendor-specific member in the unprotected header and in the recipientDetails.</summary>
    public const string ParametersMember = UvfSpec.VendorPrefix + "scrypt";

    /// <summary>Derives the key encryption key from a password in UTF-8. The caller wipes the result.</summary>
    public static byte[] DeriveKek(byte[] password, ScryptParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(parameters);
        return SCrypt.Generate(
            password,
            parameters.Salt,
            parameters.Cost,
            parameters.BlockSize,
            parameters.Parallelization,
            KeyWrapping.KeyLength);
    }

    /// <summary>Creates the recipient for a key encryption key derived with exactly these parameters.</summary>
    public static JweRecipientEntry Wrap(string keyId, ScryptParameters parameters, byte[] kek, byte[] cek)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentNullException.ThrowIfNull(parameters);
        var header = new JsonObject
        {
            [JweRecipientEntry.AlgorithmMember] = KeyAlgorithm.AesKeyWrap,
            [JweRecipientEntry.KeyIdMember] = keyId,
            [ParametersMember] = parameters.ToJson(),
        };
        return new JweRecipientEntry(header, KeyWrapping.Wrap(kek, cek));
    }

    /// <summary>The recipientDetails of such a recipient, which commit to the cost.</summary>
    public static RecipientDetails CreateDetails(ScryptParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return new RecipientDetails
        {
            Alg = KeyAlgorithm.AesKeyWrap,
            Other = { [ParametersMember] = StrictJson.ToElement(parameters.CostToJson()) },
        };
    }

    internal static bool Matches(JweRecipientEntry entry)
        => entry.Algorithm == KeyAlgorithm.AesKeyWrap && entry.Members.ContainsKey(ParametersMember);

    internal static ScryptParameters ReadParameters(JweRecipientEntry entry)
        => ScryptParameters.Read(JsonMembers.GetObject(entry.Members, ParametersMember));

    /// <exception cref="InvalidVaultFileException">It is a recipient of this kind, and its parameters are unusable.</exception>
    internal static void EnsureParametersInBounds(JweRecipientEntry entry)
    {
        if (Matches(entry))
        {
            _ = ReadParameters(entry);
        }
    }
}
