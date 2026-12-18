using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe;

/// <summary>The protected JOSE header of vault.uvf (vault-metadata/README.md, "JOSE Header").</summary>
public static class UvfProtectedHeader
{
    private const string EncryptionMember = "enc";
    private const string Encryption = "A256GCM";
    private const string ContentTypeMember = "cty";
    private const string ContentType = "json";
    private const string CriticalMember = "crit";
    private const string VersionMember = "uvf.spec.version";
    private const string CompressionMember = "zip";

    /// <summary>Creates the header for a new vault, with the member order of the specification's example.</summary>
    public static JsonObject Create(int specVersion)
    {
        if (!UvfSpec.SupportedVersions.Contains(specVersion))
        {
            throw new ArgumentOutOfRangeException(nameof(specVersion), "This spec version is not supported.");
        }

        return new JsonObject
        {
            [EncryptionMember] = Encryption,
            [ContentTypeMember] = ContentType,
            [CriticalMember] = new JsonArray(JsonValue.Create(VersionMember)),
            [VersionMember] = specVersion,
        };
    }

    /// <summary>Checks every parameter the specification defines, ignores all others and returns the spec version.</summary>
    /// <exception cref="InvalidVaultFileException">A parameter is missing or has another value than the specification allows.</exception>
    public static int Validate(JsonObject header)
    {
        ArgumentNullException.ThrowIfNull(header);
        EnsureValue(header, EncryptionMember, Encryption);
        EnsureValue(header, ContentTypeMember, ContentType);
        EnsureAbsent(header, CompressionMember);
        EnsureAbsent(header, JweRecipientEntry.AlgorithmMember);
        EnsureAbsent(header, JweRecipientEntry.KeyIdMember);

        if (header[CriticalMember] is not JsonArray { Count: 1 } critical
            || critical[0] is not JsonValue name
            || !name.TryGetValue(out string? criticalName)
            || criticalName != VersionMember)
        {
            throw new InvalidVaultFileException($"The header parameter '{CriticalMember}' is not [\"{VersionMember}\"].");
        }

        int version = JsonMembers.GetInt32(header, VersionMember);
        return UvfSpec.SupportedVersions.Contains(version)
            ? version
            : throw new InvalidVaultFileException($"'{VersionMember}' is not supported.");
    }

    private static void EnsureValue(JsonObject header, string name, string expected)
    {
        if (JsonMembers.GetString(header, name) != expected)
        {
            throw new InvalidVaultFileException($"The header parameter '{name}' is not '{expected}'.");
        }
    }

    private static void EnsureAbsent(JsonObject header, string name)
    {
        if (header.ContainsKey(name))
        {
            throw new InvalidVaultFileException($"The protected header must not contain '{name}'.");
        }
    }
}
