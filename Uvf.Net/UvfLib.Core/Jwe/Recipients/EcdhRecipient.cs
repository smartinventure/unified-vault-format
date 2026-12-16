using System.Security.Cryptography;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>Public-key recipients on P-384 with the algorithm ECDH-ES+A256KW (RFC 7518, section 4.6).</summary>
public static class EcdhRecipient
{
    private const string EphemeralKeyMember = "epk";
    private const string PartyUInfoMember = "apu";
    private const string PartyVInfoMember = "apv";

    /// <summary>
    /// Wraps the content encryption key for a public key, using a new ephemeral key pair. The public key must come
    /// from the encrypted payload or from the user being added, never from an unprotected header.
    /// </summary>
    public static JweRecipientEntry Wrap(string keyId, P384Jwk recipientKey, byte[] cek)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentNullException.ThrowIfNull(recipientKey);
        using ECDiffieHellman ephemeralKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        using ECDiffieHellman publicKey = recipientKey.ToPublicKey();
        byte[] kek = ConcatKdf.DeriveKey(ephemeralKey, publicKey, CreateInfo(Array.Empty<byte>(), Array.Empty<byte>()));
        try
        {
            var header = new JsonObject
            {
                [JweRecipientEntry.AlgorithmMember] = KeyAlgorithm.EcdhEs,
                [JweRecipientEntry.KeyIdMember] = keyId,
                [EphemeralKeyMember] = P384Jwk.FromKey(ephemeralKey).ToJson(),
            };
            return new JweRecipientEntry(header, KeyWrapping.Wrap(kek, cek));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    /// <summary>The recipientDetails of such a recipient, which hold the public key.</summary>
    public static RecipientDetails CreateDetails(P384Jwk recipientKey)
    {
        ArgumentNullException.ThrowIfNull(recipientKey);
        return new RecipientDetails { Alg = KeyAlgorithm.EcdhEs, Jwk = StrictJson.ToElement(recipientKey.ToJson()) };
    }

    /// <summary>
    /// Whether the recipient is of this kind. Those with a key on another curve belong to other applications. One with a
    /// missing or malformed key matches and is reported when it is used.
    /// </summary>
    internal static bool Matches(JweRecipientEntry entry)
        => entry.Algorithm == KeyAlgorithm.EcdhEs
            && !(entry.Members[EphemeralKeyMember] is JsonObject ephemeralKey && P384Jwk.IsOfOtherKind(ephemeralKey));

    /// <exception cref="InvalidVaultFileException">The header is malformed, or its key is not on P-384.</exception>
    internal static byte[] DeriveKek(JweRecipientEntry entry, ECDiffieHellman privateKey)
    {
        P384Jwk ephemeralKey = P384Jwk.Parse(JsonMembers.GetObject(entry.Members, EphemeralKeyMember));
        ConcatKdfInfo info = CreateInfo(ReadOptional(entry, PartyUInfoMember), ReadOptional(entry, PartyVInfoMember));
        using ECDiffieHellman publicKey = ephemeralKey.ToPublicKey();
        return ConcatKdf.DeriveKey(privateKey, publicKey, info);
    }

    private static ConcatKdfInfo CreateInfo(byte[] partyUInfo, byte[] partyVInfo)
        => new(KeyAlgorithm.EcdhEs, partyUInfo, partyVInfo, KeyWrapping.KeyLength);

    private static byte[] ReadOptional(JweRecipientEntry entry, string name)
        => entry.Members.ContainsKey(name) ? JsonMembers.GetBytes(entry.Members, name) : Array.Empty<byte>();
}
