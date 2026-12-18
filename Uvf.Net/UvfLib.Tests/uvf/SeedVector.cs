namespace UvfLib.Tests.Uvf;

/// <summary>One seed of the upstream test vectors with every value derived from it.</summary>
public sealed record SeedVector(
    byte[] Seed,
    byte[] SeedDigest,
    string SeedIdBase64Url,
    IReadOnlyDictionary<string, byte[]> Subkeys);
