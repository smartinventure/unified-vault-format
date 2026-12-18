namespace UvfLib.Tests.Uvf;

/// <summary>One encrypted name of the upstream test vectors. <paramref name="Input"/> need not be in NFC.</summary>
public sealed record SpecName(
    int SeedId,
    byte[] ParentDirId,
    string Input,
    string CleartextName,
    string CiphertextName);
