using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// A valid vault file with a password recipient and a public-key recipient, or an existing file, whose parts a test can
/// change. It is encoded and encrypted here, not by the library, which refuses to write most of the changed files.
/// </summary>
internal sealed class VaultFileSample
{
    public const string PasswordKeyId = "com.example.vaultpassword";
    public const string PublicKeyId = "com.example.userkey.42";

    private static readonly SpecVectors Vectors = SpecVectors.Load(2);

    public VaultFileSample(int version = 2)
    {
        ProtectedHeader = JsonNode.Parse(
            "{\"enc\":\"A256GCM\",\"cty\":\"json\",\"crit\":[\"uvf.spec.version\"],\"uvf.spec.version\":" + version + "}")!.AsObject();
    }

    // What somebody who knows the CEK, like every recipient, can make of a file.
    private VaultFileSample(byte[] content, byte[] cek)
    {
        File = JsonNode.Parse(content)!.AsObject();
        Cek = cek;
        JweFile file = JweFile.Parse(Encoding.UTF8.GetString(content));
        ProtectedHeader = file.ProtectedHeader;
        Payload = JsonNode.Parse(file.Decrypt(cek))!.AsObject();
    }

    public byte[] Cek { get; } = RandomNumberGenerator.GetBytes(32);

    public JsonObject ProtectedHeader { get; }

    public JsonObject File { get; } = new()
    {
        ["recipients"] = new JsonArray(
            Recipient("PBES2-HS512+A256KW", PasswordKeyId, "\"p2s\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"p2c\":1000"),
            Recipient("ECDH-ES+A256KW", PublicKeyId, "\"epk\":{\"kty\":\"OKP\",\"crv\":\"X25519\",\"x\":\"AA\"}")),
    };

    public JsonObject Payload { get; } = JsonNode.Parse($$"""
        {
            "fileFormat": "AES-256-GCM-32k",
            "nameFormat": "AES-SIV-512-B64URL",
            "seeds": {
                "{{Vectors.Seeds[0].SeedIdBase64Url}}": "{{Base64Url.Encode(Vectors.Seeds[0].Seed)}}",
                "{{Vectors.Seeds[1].SeedIdBase64Url}}": "{{Base64Url.Encode(Vectors.Seeds[1].Seed)}}"
            },
            "initialSeed": "{{Vectors.Seeds[0].SeedIdBase64Url}}",
            "latestSeed": "{{Vectors.Seeds[1].SeedIdBase64Url}}",
            "kdf": "HKDF-SHA512",
            "kdfSalt": "{{Base64Url.Encode(Vectors.KdfSalt)}}",
            "recipientDetails": {
                "{{PasswordKeyId}}": { "alg": "PBES2-HS512+A256KW" },
                "{{PublicKeyId}}": { "alg": "ECDH-ES+A256KW", "jwk": { "kty": "OKP", "crv": "X25519", "x": "AA" } }
            }
        }
        """)!.AsObject();

    public JsonArray Recipients => File["recipients"]!.AsArray();

    public JsonObject PasswordHeader => Recipients[0]!["header"]!.AsObject();

    public JsonObject DetailsOf(string keyId) => Payload["recipientDetails"]![keyId]!.AsObject();

    /// <summary>Opens an existing file with the password of one of its recipients.</summary>
    public static VaultFileSample Load(byte[] content, string keyId, string password)
    {
        using var key = new PasswordKey(password.ToCharArray());
        JweRecipientEntry entry = JweFile.Parse(Encoding.UTF8.GetString(content)).Recipients.Single(item => item.KeyId == keyId);
        return new VaultFileSample(content, key.TryUnwrap(entry)!);
    }

    /// <summary>The element of the recipients array with this kid.</summary>
    public JsonObject RecipientOf(string keyId)
        => Recipients.Single(item => item!["header"]!["kid"]!.GetValue<string>() == keyId)!.AsObject();

    public JsonObject HeaderOf(string keyId) => RecipientOf(keyId)["header"]!.AsObject();

    /// <summary>Renames a recipient in the recipients array and in the payload.</summary>
    public void Rename(string keyId, string newKeyId)
    {
        HeaderOf(keyId)["kid"] = newKeyId;
        JsonObject details = DetailsOf(keyId);
        Payload["recipientDetails"]!.AsObject().Remove(keyId);
        Payload["recipientDetails"]![newKeyId] = details;
    }

    /// <summary>Removes a recipient from the recipients array and from the payload.</summary>
    public void Remove(string keyId)
    {
        Recipients.Remove(RecipientOf(keyId));
        Payload["recipientDetails"]!.AsObject().Remove(keyId);
    }

    /// <summary>The file after the changes, encrypted with the same key.</summary>
    public byte[] ToBytes() => Encoding.UTF8.GetBytes(ToText());

    public static JsonNode Recipient(string algorithm, string keyId, string parameters = "\"x\":1") => JsonNode.Parse(
        $$"""{"header":{"alg":"{{algorithm}}","kid":"{{keyId}}",{{parameters}}},"encrypted_key":"AAAA"}""")!;

    /// <summary>The text of the file. The raw texts replace the JSON of the header and the payload, if given.</summary>
    public string ToText(string? rawHeader = null, string? rawPayload = null)
    {
        string encodedHeader = Base64Url.EncodeString(rawHeader ?? ProtectedHeader.ToJsonString());
        byte[] payload = Encoding.UTF8.GetBytes(rawPayload ?? Payload.ToJsonString());
        byte[] iv = RandomNumberGenerator.GetBytes(12);
        byte[] ciphertext = new byte[payload.Length];
        byte[] tag = new byte[16];
        using var gcm = new AesGcm(Cek, tag.Length);
        gcm.Encrypt(iv, payload, ciphertext, tag, Encoding.ASCII.GetBytes(encodedHeader));

        File["protected"] = encodedHeader;
        File["iv"] = Base64Url.Encode(iv);
        File["ciphertext"] = Base64Url.Encode(ciphertext);
        File["tag"] = Base64Url.Encode(tag);
        return File.ToJsonString();
    }

    /// <summary>Parses, decrypts and validates like an application that unlocks the vault.</summary>
    public UvfPayload Open(SeedPins? pins = null, string? rawPayload = null)
    {
        JweFile file = JweFile.Parse(ToText(rawPayload: rawPayload));
        UvfPayload payload = UvfPayload.Parse(file.Decrypt(Cek), file.SpecVersion);
        UvfPayloadValidator.Validate(file, payload, pins ?? SeedPins.None);
        return payload;
    }
}
