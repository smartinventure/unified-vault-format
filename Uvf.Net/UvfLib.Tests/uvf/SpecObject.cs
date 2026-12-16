namespace UvfLib.Tests.Uvf;

/// <summary>One encrypted object (file, dir.uvf or symlink.uvf) of the upstream test vectors.</summary>
public sealed record SpecObject(
    string CleartextPath,
    int SeedId,
    string HeaderContext,
    byte[] Header,
    byte[] HeaderNonce,
    byte[] FileContentKey,
    byte[] Cleartext,
    byte[] CleartextSha256,
    byte[] Ciphertext,
    IReadOnlyList<SpecBlock> Blocks);
