namespace UvfLib.Tests.Uvf;

/// <summary>One ciphertext block of an encrypted object in the upstream test vectors.</summary>
public sealed record SpecBlock(long Index, byte[] Nonce, int CleartextLength, byte[] CiphertextSha256, byte[] Tag);
