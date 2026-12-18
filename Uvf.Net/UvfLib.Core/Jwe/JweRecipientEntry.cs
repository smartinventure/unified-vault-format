using System.Text.Json.Nodes;
using UvfLib.Core.Api;

namespace UvfLib.Core.Jwe;

/// <summary>
/// One element of the JWE's recipients array: the per-recipient unprotected header and the wrapped content encryption
/// key. Nothing protects the integrity of the header, so nothing in it may be used to write the file.
/// </summary>
public sealed class JweRecipientEntry
{
    internal const string AlgorithmMember = "alg";
    internal const string KeyIdMember = "kid";

    private readonly byte[] _encryptedKey;

    /// <summary>Creates an entry.</summary>
    /// <param name="header">The unprotected header with at least alg and kid. It is copied.</param>
    /// <param name="encryptedKey">The wrapped key; empty for an algorithm that has none.</param>
    /// <exception cref="InvalidVaultFileException">alg or kid is missing or not a string.</exception>
    public JweRecipientEntry(JsonObject header, byte[] encryptedKey)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(encryptedKey);
        Members = header.DeepClone().AsObject();
        _encryptedKey = (byte[])encryptedKey.Clone();
        Algorithm = JsonMembers.GetString(Members, AlgorithmMember);
        KeyId = JsonMembers.GetString(Members, KeyIdMember);
    }

    /// <summary>The key management algorithm (alg).</summary>
    public string Algorithm { get; }

    /// <summary>The ID of the recipient (kid).</summary>
    public string KeyId { get; }

    /// <summary>A copy of the unprotected header.</summary>
    public JsonObject Header => Members.DeepClone().AsObject();

    /// <summary>A copy of the wrapped content encryption key.</summary>
    public byte[] EncryptedKey => (byte[])_encryptedKey.Clone();

    /// <summary>The header itself, only to be read.</summary>
    internal JsonObject Members { get; }
}
