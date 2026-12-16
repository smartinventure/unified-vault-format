using System.Runtime.InteropServices;
using System.Security.Cryptography;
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

            Check(utf8Json.Span, description);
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

    // Reads the text a second time instead of the document, which would create a string of every value.
    private static void Check(ReadOnlySpan<byte> utf8Json, string description)
    {
        char[] buffer = new char[utf8Json.Length]; // UTF-8 never has fewer bytes than UTF-16 has characters
        try
        {
            var scopes = new Stack<HashSet<string>>();
            var reader = new Utf8JsonReader(utf8Json);
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        scopes.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;
                    case JsonTokenType.EndObject:
                        scopes.Pop();
                        break;
                    case JsonTokenType.PropertyName when !scopes.Peek().Add(reader.GetString()!):
                        throw new InvalidVaultFileException($"The {description} contains a duplicate member name.");
                    case JsonTokenType.String:
                        // Throws InvalidOperationException for invalid UTF-8 and unpaired surrogates.
                        reader.CopyString(buffer);
                        break;
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(buffer.AsSpan()));
        }
    }
}
