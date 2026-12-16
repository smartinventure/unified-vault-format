using System.Security.Cryptography;
using System.Text;

namespace UvfLib.Core.Uvf;

/// <summary>The spec's kdf(secret, len, context), instantiated as HKDF-SHA512 salted with the vault's kdfSalt.</summary>
public static class UvfKdf
{
    private static readonly IReadOnlyDictionary<string, int> ContextLengths = new Dictionary<string, int>
    {
        [UvfSpec.SeedDigestContext] = UvfSpec.Key32Length,
        [UvfSpec.RootDirIdContext] = UvfSpec.Key32Length,
        [UvfSpec.FileHeaderContext] = UvfSpec.Key32Length,
        [UvfSpec.DirHeaderContext] = UvfSpec.Key32Length,
        [UvfSpec.SymlinkHeaderContext] = UvfSpec.Key32Length,
        [UvfSpec.SivContext] = UvfSpec.Key64Length,
        [UvfSpec.HmacContext] = UvfSpec.Key64Length,
    };

    /// <summary>Derives a subkey. A context has exactly one output length (spec kdf/README.md).</summary>
    /// <exception cref="ArgumentException">The seed is not 32 bytes, the context is unknown, or the length does not belong to the context.</exception>
    public static byte[] Derive(ReadOnlySpan<byte> seed, ReadOnlySpan<byte> kdfSalt, string context, int length)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (seed.Length != UvfSpec.SeedLength)
        {
            throw new ArgumentException($"A seed is {UvfSpec.SeedLength} bytes.", nameof(seed));
        }

        if (!ContextLengths.TryGetValue(context, out int expectedLength))
        {
            throw new ArgumentException($"Unknown KDF context '{context}'.", nameof(context));
        }

        if (length != expectedLength)
        {
            throw new ArgumentException($"Context '{context}' has an output length of {expectedLength} bytes.", nameof(length));
        }

        byte[] output = new byte[length];
        HKDF.DeriveKey(HashAlgorithmName.SHA512, seed, output, kdfSalt, Encoding.UTF8.GetBytes(context));
        return output;
    }
}
