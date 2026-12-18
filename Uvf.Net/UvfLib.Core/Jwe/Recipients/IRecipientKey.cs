using UvfLib.Core.Api;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>A vault key, i.e. the secret with which a recipient unwraps the content encryption key.</summary>
public interface IRecipientKey
{
    /// <summary>Whether the recipient is of the kind this key is for. This runs no key derivation.</summary>
    bool CanUnwrap(JweRecipientEntry entry);

    /// <summary>
    /// What <see cref="TryUnwrap"/> costs for this recipient, in PBKDF2-SHA512 iterations; 0 without password-based key
    /// derivation. A file can contain any number of expensive recipients, so the search for the right one is limited.
    /// </summary>
    /// <exception cref="InvalidVaultFileException">
    /// The wrapped key or a parameter of the key derivation is malformed or out of bounds, which is no reason to derive a key.
    /// </exception>
    long GetCost(JweRecipientEntry entry);

    /// <summary>
    /// Unwraps the content encryption key, which the caller wipes. Returns null if the key belongs to somebody else,
    /// for instance because the password is wrong.
    /// </summary>
    /// <exception cref="InvalidVaultFileException">The entry is malformed, or its parameters are out of bounds.</exception>
    byte[]? TryUnwrap(JweRecipientEntry entry);
}
