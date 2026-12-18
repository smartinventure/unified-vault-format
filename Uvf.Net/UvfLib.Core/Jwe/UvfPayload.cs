using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <summary>
/// The decrypted content of vault.uvf (vault-metadata/README.md, "Encrypted Payload"). It holds every seed of the vault:
/// never log it. The seeds are byte arrays, decoded straight from the JSON; <see cref="Dispose"/> wipes them.
/// </summary>
public sealed class UvfPayload : IDisposable
{
    private const string Description = "payload";
    private const string FileFormatMember = "fileFormat";
    private const string NameFormatMember = "nameFormat";
    private const string SeedsMember = "seeds";
    private const string InitialSeedMember = "initialSeed";
    private const string LatestSeedMember = "latestSeed";
    private const string KdfMember = "kdf";
    private const string KdfSaltMember = "kdfSalt";
    private const string RecipientDetailsMember = "recipientDetails";

    private static readonly string[] RequiredMembers =
    {
        FileFormatMember, NameFormatMember, SeedsMember, InitialSeedMember, LatestSeedMember, KdfMember, KdfSaltMember,
        RecipientDetailsMember,
    };

    private static readonly string[] DefinedRecipientMembers =
    {
        Jwe.RecipientDetails.AlgorithmMember, Jwe.RecipientDetails.JwkMember,
    };

    /// <summary>The spec version of the file this payload is for. It decides which members are defined.</summary>
    [JsonIgnore]
    public int SpecVersion { get; internal set; } = UvfSpec.DefaultVersion;

    /// <summary>The content encryption format.</summary>
    [JsonPropertyName(FileFormatMember)]
    public string FileFormat { get; set; } = "";

    /// <summary>The name encryption format.</summary>
    [JsonPropertyName(NameFormatMember)]
    public string NameFormat { get; set; } = "";

    /// <summary>
    /// Seeds by their ID. The IDs are base64url, as in JSON; the seeds are the decoded bytes, which <see cref="Dispose"/>
    /// wipes. A seed put in here belongs to the payload from then on.
    /// </summary>
    [JsonPropertyName(SeedsMember)]
    [JsonInclude]
    [JsonConverter(typeof(SeedMapConverter))] // keeps the ordinal comparer, and the seeds out of strings
    public SortedDictionary<string, byte[]> Seeds { get; internal set; } = new(StringComparer.Ordinal);

    /// <summary>ID of the first seed, from which the root directory ID is derived.</summary>
    [JsonPropertyName(InitialSeedMember)]
    public string InitialSeed { get; set; } = "";

    /// <summary>ID of the seed for new files and directories.</summary>
    [JsonPropertyName(LatestSeedMember)]
    public string LatestSeed { get; set; } = "";

    /// <summary>The key derivation function for subkeys.</summary>
    [JsonPropertyName(KdfMember)]
    public string Kdf { get; set; } = "";

    /// <summary>The salt of the key derivation function as base64url.</summary>
    [JsonPropertyName(KdfSaltMember)]
    public string KdfSalt { get; set; } = "";

    /// <summary>
    /// Threshold for file name shortening in bytes. Null or -1: names are not shortened. Always null for a file of a
    /// spec version without shortening; a member with this name is in <see cref="Other"/> then.
    /// </summary>
    [JsonPropertyName(UvfSpec.NameShorteningThresholdMember)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NameShorteningThreshold { get; set; }

    /// <summary>Details of every recipient by its kid.</summary>
    [JsonPropertyName(RecipientDetailsMember)]
    public Dictionary<string, RecipientDetails> RecipientDetails { get; set; } = new();

    /// <summary>Members the specification doesn't define. They are preserved when the file is written.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Other { get; set; } = new();

    /// <summary>
    /// Reads the decrypted payload. This checks only the JSON types; use <see cref="UvfPayloadValidator"/> before
    /// trusting the content. The caller wipes <paramref name="utf8Json"/>.
    /// </summary>
    /// <exception cref="InvalidVaultFileException">The payload is not such a JSON object.</exception>
    public static UvfPayload Parse(ReadOnlyMemory<byte> utf8Json, int specVersion)
    {
        using JsonDocument document = StrictJson.ParseObject(utf8Json, Description);
        JsonElement root = document.RootElement;
        bool hasThreshold = root.TryGetProperty(UvfSpec.NameShorteningThresholdMember, out JsonElement threshold);
        bool isThresholdDefined = specVersion >= UvfSpec.NameShorteningVersion;

        // The serializer would accept null for every member and leave the property null.
        if (DefinedValues(root).Any(IsNull) || (hasThreshold && isThresholdDefined && IsNull(threshold)))
        {
            throw new InvalidVaultFileException("A payload member is null.");
        }

        using SeedReads seeds = SeedReads.Begin();
        bool isParsed = false;
        try
        {
            UvfPayload payload = hasThreshold && !isThresholdDefined
                ? ReadWithUnknownThreshold(root, threshold)
                : JsonSerializer.Deserialize(utf8Json.Span, UvfJsonContext.Default.UvfPayload)!;
            payload.SpecVersion = specVersion;
            isParsed = true;
            return payload;
        }
        catch (JsonException)
        {
            // Not passed on as the inner exception: its message can quote the content.
            throw new InvalidVaultFileException("A payload member has the wrong type.");
        }
        finally
        {
            if (!isParsed)
            {
                seeds.Wipe();
            }
        }
    }

    /// <summary>The payload as JSON, ready to be encrypted. The caller wipes the result.</summary>
    /// <exception cref="InvalidOperationException">
    /// A member with a defined name is in <see cref="Other"/> and could be written twice, or a threshold is set although
    /// the spec version has none.
    /// </exception>
    public byte[] ToUtf8Json()
    {
        bool isThresholdDefined = SpecVersion >= UvfSpec.NameShorteningVersion;
        if (!isThresholdDefined && NameShorteningThreshold is not null)
        {
            throw new InvalidOperationException($"Spec version {SpecVersion} has no {UvfSpec.NameShorteningThresholdMember}.");
        }

        if (RequiredMembers.Any(Other.ContainsKey)
            || (isThresholdDefined && Other.ContainsKey(UvfSpec.NameShorteningThresholdMember))
            || RecipientDetails.Values.Any(details => DefinedRecipientMembers.Any(details.Other.ContainsKey)))
        {
            throw new InvalidOperationException("A member that the specification defines is among the unknown members.");
        }

        return JsonSerializer.SerializeToUtf8Bytes(this, UvfJsonContext.Default.UvfPayload);
    }

    /// <summary>Wipes the seeds and removes them. The payload must not be used any more.</summary>
    public void Dispose() => SeedMapConverter.Wipe(Seeds);

    /// <summary>An independent copy of everything, including unknown members. The caller disposes it.</summary>
    public UvfPayload Clone()
    {
        byte[] utf8Json = ToUtf8Json();
        try
        {
            return Parse(utf8Json, SpecVersion);
        }
        finally
        {
            ZeroingOperations.ZeroMemory(utf8Json);
        }
    }

    // Before spec version 2 the member has no meaning and may have any value, which has to be preserved.
    private static UvfPayload ReadWithUnknownThreshold(JsonElement root, JsonElement threshold)
    {
        JsonObject members = JsonObject.Create(root)!;
        members.Remove(UvfSpec.NameShorteningThresholdMember);
        UvfPayload payload = members.Deserialize(UvfJsonContext.Default.UvfPayload)!;
        payload.Other[UvfSpec.NameShorteningThresholdMember] = threshold.Clone();
        return payload;
    }

    private static bool IsNull(JsonElement value) => value.ValueKind == JsonValueKind.Null;

    // Values of all members the specification defines, except the threshold.
    private static IEnumerable<JsonElement> DefinedValues(JsonElement root)
    {
        foreach (string name in RequiredMembers)
        {
            if (root.TryGetProperty(name, out JsonElement value))
            {
                yield return value;
            }
        }

        foreach (JsonElement seed in ValuesOf(root, SeedsMember))
        {
            yield return seed;
        }

        foreach (JsonElement recipient in ValuesOf(root, RecipientDetailsMember))
        {
            yield return recipient;
            if (recipient.ValueKind == JsonValueKind.Object && recipient.TryGetProperty(Jwe.RecipientDetails.JwkMember, out JsonElement jwk))
            {
                yield return jwk;
            }
        }
    }

    private static IEnumerable<JsonElement> ValuesOf(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().Select(entry => entry.Value)
            : Enumerable.Empty<JsonElement>();
}
