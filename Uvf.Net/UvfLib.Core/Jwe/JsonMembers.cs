using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe;

/// <summary>Reads typed members of untrusted JSON objects. Messages contain the member name, never the value.</summary>
internal static class JsonMembers
{
    /// <exception cref="InvalidVaultFileException">The member is missing or not a string.</exception>
    public static string GetString(JsonObject members, string name)
        => members[name] is JsonValue value && value.TryGetValue(out string? text)
            ? text
            : throw new InvalidVaultFileException($"'{name}' is missing or not a string.");

    /// <exception cref="InvalidVaultFileException">The member is missing or not a 32-bit integer.</exception>
    public static int GetInt32(JsonObject members, string name)
        => members[name] is JsonValue value && value.TryGetValue(out int number)
            ? number
            : throw new InvalidVaultFileException($"'{name}' is missing or not an integer in the supported range.");

    /// <exception cref="InvalidVaultFileException">The member is missing or not canonical base64url.</exception>
    public static byte[] GetBytes(JsonObject members, string name) => DecodeBytes(GetString(members, name), name);

    /// <exception cref="InvalidVaultFileException">The member is missing or not an object.</exception>
    public static JsonObject GetObject(JsonObject members, string name)
        => members[name] as JsonObject
            ?? throw new InvalidVaultFileException($"'{name}' is missing or not a JSON object.");

    /// <exception cref="InvalidVaultFileException">The text is not canonical base64url.</exception>
    public static byte[] DecodeBytes(string text, string name)
    {
        try
        {
            return UvfName.DecodeCanonicalBase64Url(text);
        }
        catch (FormatException)
        {
            throw new InvalidVaultFileException($"'{name}' is not canonical unpadded base64url.");
        }
    }
}
