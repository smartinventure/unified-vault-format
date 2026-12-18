using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Common;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>Fingerprints of public keys in recipientDetails, as described at <see cref="VaultRecipient"/>.</summary>
internal static class PublicKeyFingerprint
{
    private const string KeyTypeMember = "kty";
    private const string CurveMember = "crv";
    private const string P384Curve = "P-384";

    // RFC 7638, section 3.2, and RFC 8037, section 2: the members that count, in lexicographic order.
    private static readonly Dictionary<string, string[]> ThumbprintMembers = new(StringComparer.Ordinal)
    {
        ["EC"] = new[] { CurveMember, KeyTypeMember, "x", "y" },
        ["OKP"] = new[] { CurveMember, KeyTypeMember, "x" },
        ["RSA"] = new[] { "e", KeyTypeMember, "n" },
    };

    /// <summary>Returns null without a key, or if the key is malformed or of another type. Never throws for that.</summary>
    public static string? TryCreate(JsonElement? jwk)
    {
        if (jwk is not { ValueKind: JsonValueKind.Object } element)
        {
            return null;
        }

        JsonObject members = JsonObject.Create(element)!;
        return TryGetText(members, KeyTypeMember) == "EC" && TryGetText(members, CurveMember) == P384Curve
            ? TryHashPublicKeyInfo(members)
            : TryCreateThumbprint(members);
    }

    /// <summary>The fingerprint of a P-384 public key in DER, the same that <see cref="TryCreate"/> gives for its JWK.</summary>
    /// <exception cref="ArgumentException">This is no public key on P-384.</exception>
    public static string OfPublicKeyInfo(byte[] subjectPublicKeyInfo)
    {
        ArgumentNullException.ThrowIfNull(subjectPublicKeyInfo);
        try
        {
            using ECDiffieHellman imported = EcdhKeyMaterial.ImportPublicKey(subjectPublicKeyInfo);
            using ECDiffieHellman key = P384Jwk.FromKey(imported).ToPublicKey();
            return Hash(key);
        }
        catch (CryptographicException)
        {
            throw new ArgumentException("The public key is not a valid SubjectPublicKeyInfo.", nameof(subjectPublicKeyInfo));
        }
    }

    private static string Hash(ECDiffieHellman key)
        => Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant();

    private static string? TryHashPublicKeyInfo(JsonObject jwk)
    {
        try
        {
            using ECDiffieHellman key = P384Jwk.Parse(jwk).ToPublicKey();
            return Hash(key);
        }
        catch (InvalidVaultFileException)
        {
            return null;
        }
    }

    private static string? TryCreateThumbprint(JsonObject jwk)
    {
        if (TryGetText(jwk, KeyTypeMember) is not { } keyType || !ThumbprintMembers.TryGetValue(keyType, out string[]? names))
        {
            return null;
        }

        // Valid values need no escaping in JSON, so the text can be put together without a serializer.
        string?[] values = names.Select(name => TryGetText(jwk, name)).ToArray();
        if (values.Any(value => value is null || !value.All(IsPlain)))
        {
            return null;
        }

        string json = "{" + string.Join(",", names.Zip(values, (name, value) => $"\"{name}\":\"{value}\"")) + "}";
        return Base64Url.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static bool IsPlain(char character) => char.IsAsciiLetterOrDigit(character) || character is '-' or '_';

    private static string? TryGetText(JsonObject jwk, string name)
        => jwk[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
