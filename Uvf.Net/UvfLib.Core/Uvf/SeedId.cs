using System.Buffers.Binary;
using System.Security.Cryptography;

namespace UvfLib.Core.Uvf;

/// <summary>
/// Seed ID: the first 4 bytes of kdf(seed, 32, "seedDigest"). As an int it is those bytes read big-endian,
/// as text their unpadded base64url form (6 characters).
/// </summary>
public static class SeedId
{
    private const int TextLength = 6;

    /// <summary>The 32-byte seed digest. Safe to store outside the vault (seed pinning); reveals nothing about the seed.</summary>
    public static byte[] Digest(ReadOnlySpan<byte> seed, ReadOnlySpan<byte> kdfSalt)
        => UvfKdf.Derive(seed, kdfSalt, UvfSpec.SeedDigestContext, UvfSpec.Key32Length);

    /// <summary>The ID: the first 4 bytes of the digest, read big-endian.</summary>
    public static int FromDigest(ReadOnlySpan<byte> digest)
    {
        if (digest.Length < UvfSpec.SeedIdLength)
        {
            throw new ArgumentException($"A digest has at least {UvfSpec.SeedIdLength} bytes.", nameof(digest));
        }

        return BinaryPrimitives.ReadInt32BigEndian(digest);
    }

    /// <summary>The ID as in vault.uvf: unpadded base64url of the 4 bytes.</summary>
    public static string ToText(int id)
    {
        Span<byte> bytes = stackalloc byte[UvfSpec.SeedIdLength];
        BinaryPrimitives.WriteInt32BigEndian(bytes, id);
        return Base64UrlEncode(bytes);
    }

    /// <summary>Parses the text form; accepts exactly the canonical 6-character unpadded base64url.</summary>
    /// <exception cref="FormatException">The text is not a canonical seed ID.</exception>
    public static int Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length != TextLength)
        {
            throw new FormatException($"A seed ID has {TextLength} characters.");
        }

        Span<byte> bytes = stackalloc byte[UvfSpec.SeedIdLength];
        string standard = text.Replace('-', '+').Replace('_', '/') + "==";
        if (!Convert.TryFromBase64String(standard, bytes, out int written) || written != UvfSpec.SeedIdLength)
        {
            throw new FormatException("A seed ID is canonical unpadded base64url.");
        }

        int id = BinaryPrimitives.ReadInt32BigEndian(bytes);

        // Rejects '+', '/' and non-zero trailing bits, which the lenient decoder above would accept.
        if (!string.Equals(ToText(id), text, StringComparison.Ordinal))
        {
            throw new FormatException("A seed ID is canonical unpadded base64url.");
        }

        return id;
    }

    private static string Base64UrlEncode(ReadOnlySpan<byte> bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
