using System.Text.Json;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;

namespace UvfLib.Core.Jwe;

/// <summary>
/// Parses the JSON of a vault file. Unlike <see cref="JsonDocument"/> alone it rejects duplicate member names, which
/// two readers could resolve differently, and text that is not valid Unicode.
/// </summary>
internal static class StrictJson
{
    /// <summary>Parses a JSON object. The document refers to <paramref name="utf8Json"/>; dispose it before wiping that.</summary>
    /// <exception cref="InvalidVaultFileException">The text is not such an object.</exception>
    public static JsonDocument ParseObject(ReadOnlyMemory<byte> utf8Json, string description)
    {
        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(utf8Json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidVaultFileException($"The {description} is not a JSON object.");
            }

            Check(document.RootElement, description);
            return document;
        }
        catch (InvalidVaultFileException)
        {
            document?.Dispose();
            throw;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Not passed on as the inner exception: its message can quote the content.
            document?.Dispose();
            throw new InvalidVaultFileException($"The {description} is not valid JSON.");
        }
    }

    /// <summary>Parses a JSON object without secrets into a tree that does not refer to <paramref name="utf8Json"/>.</summary>
    /// <exception cref="InvalidVaultFileException">The text is not such an object.</exception>
    public static JsonObject ParsePublicObject(ReadOnlyMemory<byte> utf8Json, string description)
    {
        using JsonDocument document = ParseObject(utf8Json, description);
        return JsonObject.Create(document.RootElement.Clone())!;
    }

    /// <summary>Converts a tree to an element, the form in which the payload model keeps free-form members.</summary>
    public static JsonElement ToElement(JsonObject node)
    {
        using JsonDocument document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }

    private static void Check(JsonElement element, string description)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty member in element.EnumerateObject())
                {
                    if (!names.Add(member.Name))
                    {
                        throw new InvalidVaultFileException($"The {description} contains a duplicate member name.");
                    }

                    Check(member.Value, description);
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Check(item, description);
                }

                break;
            case JsonValueKind.String:
                // Throws InvalidOperationException for invalid UTF-8 and unpaired surrogates.
                _ = element.GetString();
                break;
        }
    }
}
