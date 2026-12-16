namespace UvfLib.Core.Jwe.Recipients;

/// <summary>How a key management algorithm wraps the content encryption key.</summary>
internal enum KeyAlgorithmKind
{
    /// <summary>An algorithm this library doesn't know. Nothing can be said about its recipientDetails.</summary>
    Unknown,

    /// <summary>With a key that the writer has to know too, such as one derived from a password.</summary>
    Symmetric,

    /// <summary>With the recipient's public key.</summary>
    PublicKey,
}
