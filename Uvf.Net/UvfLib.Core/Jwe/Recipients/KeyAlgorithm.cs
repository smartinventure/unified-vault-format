namespace UvfLib.Core.Jwe.Recipients;

/// <summary>Key management algorithms (alg) of JWE recipients.</summary>
public static class KeyAlgorithm
{
    /// <summary>Password (RFC 7518, section 4.8).</summary>
    public const string Pbes2 = "PBES2-HS512+A256KW";

    /// <summary>A symmetric key from elsewhere (RFC 7518, section 4.4). This library uses it with scrypt.</summary>
    public const string AesKeyWrap = "A256KW";

    /// <summary>Public key on an elliptic curve (RFC 7518, section 4.6).</summary>
    public const string EcdhEs = "ECDH-ES+A256KW";

    private static readonly string[] PublicKeyPrefixes = { "ECDH-", "RSA", "HPKE-" };

    private static readonly HashSet<string> SymmetricAlgorithms = new(StringComparer.Ordinal)
    {
        "dir", "A128KW", "A192KW", AesKeyWrap, "A128GCMKW", "A192GCMKW", "A256GCMKW",
        "PBES2-HS256+A128KW", "PBES2-HS384+A192KW", Pbes2,
    };

    /// <summary>Sorts the registered algorithms. Files may contain recipients of other applications with any algorithm.</summary>
    internal static KeyAlgorithmKind KindOf(string algorithm)
    {
        if (SymmetricAlgorithms.Contains(algorithm))
        {
            return KeyAlgorithmKind.Symmetric;
        }

        return PublicKeyPrefixes.Any(prefix => algorithm.StartsWith(prefix, StringComparison.Ordinal))
            ? KeyAlgorithmKind.PublicKey
            : KeyAlgorithmKind.Unknown;
    }
}
