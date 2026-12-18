using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <summary>
/// Reads and writes the <c>seeds</c> member of the payload: seed IDs to seeds, both as base64url in JSON. The seeds are
/// decoded straight from the UTF-8 of the JSON into byte arrays, and encoded from them, so no seed ever exists as a
/// string. Every intermediate buffer is wiped.
/// </summary>
internal sealed class SeedMapConverter : JsonConverter<SortedDictionary<string, byte[]>>
{
    private const string SeedName = "seed";
    private const int Base64GroupLength = 4;
    private const int BytesPerBase64Group = 3;

    /// <exception cref="InvalidVaultFileException">A seed is not canonical unpadded base64url.</exception>
    public override SortedDictionary<string, byte[]> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException();
        }

        var seeds = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                // The ID is public: every file header contains it.
                string id = reader.GetString()!;
                if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                {
                    throw new JsonException();
                }

                byte[] seed = DecodeSeed(ref reader);
                SeedReads.Add(seed);
                seeds[id] = seed;
            }

            return reader.TokenType == JsonTokenType.EndObject ? seeds : throw new JsonException();
        }
        catch
        {
            Wipe(seeds);
            throw;
        }
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, SortedDictionary<string, byte[]> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach ((string id, byte[] seed) in value)
        {
            writer.WritePropertyName(id);
            WriteSeed(writer, seed);
        }

        writer.WriteEndObject();
    }

    /// <summary>Wipes every seed and empties the map.</summary>
    public static void Wipe(SortedDictionary<string, byte[]> seeds)
    {
        foreach (byte[] seed in seeds.Values)
        {
            ZeroingOperations.ZeroMemory(seed);
        }

        seeds.Clear();
    }

    private static byte[] DecodeSeed(ref Utf8JsonReader reader)
    {
        // The payload is parsed from one contiguous buffer, so there is no value sequence.
        int length = reader.ValueSpan.Length;
        byte[] utf8 = ArrayPool<byte>.Shared.Rent(length);
        char[] text = ArrayPool<char>.Shared.Rent(length);
        try
        {
            // Unescapes, if the value has escapes; it gets only shorter by that.
            int written = reader.CopyString(utf8);
            for (int i = 0; i < written; i++)
            {
                // Bytes outside ASCII never form canonical base64url; NUL is rejected as well.
                text[i] = utf8[i] < 0x80 ? (char)utf8[i] : '\0';
            }

            return UvfName.DecodeCanonicalBase64Url(text.AsSpan(0, written));
        }
        catch (FormatException)
        {
            throw new InvalidVaultFileException($"'{SeedName}' is not canonical unpadded base64url.");
        }
        finally
        {
            ZeroingOperations.ZeroMemory(utf8.AsSpan(0, length));
            ZeroingOperations.ZeroMemory(MemoryMarshal.AsBytes(text.AsSpan(0, length)));
            ArrayPool<byte>.Shared.Return(utf8);
            ArrayPool<char>.Shared.Return(text);
        }
    }

    private static void WriteSeed(Utf8JsonWriter writer, byte[] seed)
    {
        char[] text = new char[(seed.Length + BytesPerBase64Group - 1) / BytesPerBase64Group * Base64GroupLength];
        try
        {
            if (!Convert.TryToBase64Chars(seed, text, out int written))
            {
                throw new InvalidOperationException("The buffer for a seed is too small.");
            }

            int length = written;
            while (length > 0 && text[length - 1] == '=')
            {
                length--;
            }

            for (int i = 0; i < length; i++)
            {
                text[i] = text[i] switch { '+' => '-', '/' => '_', char c => c };
            }

            writer.WriteStringValue(text.AsSpan(0, length));
        }
        finally
        {
            ZeroingOperations.ZeroMemory(MemoryMarshal.AsBytes(text.AsSpan()));
        }
    }
}
