using System.Text.Json;
using System.Text.Json.Serialization;

namespace UvfLib.Core.Jwe;

/// <summary>What the encrypted payload commits to about one recipient (vault-metadata/README.md, "Recipient Details").</summary>
public sealed class RecipientDetails
{
    /// <summary>The key management algorithm, equal to the one in the recipient's unprotected header.</summary>
    [JsonPropertyName("alg")]
    public string Alg { get; set; } = "";

    /// <summary>The public key of a public-key recipient; absent for symmetric algorithms.</summary>
    [JsonPropertyName("jwk")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Jwk { get; set; }

    /// <summary>Members the specification doesn't define. They are preserved when the file is written.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Other { get; set; } = new();
}
