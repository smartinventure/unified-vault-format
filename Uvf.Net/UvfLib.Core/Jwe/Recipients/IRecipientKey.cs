using UvfLib.Core.Api;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>A vault key, i.e. the secret with which a recipient unwraps the content encryption key.</summary>
public interface IRecipientKey
{
    /// <summary>Whether the recipient is of the kind this key is for. This runs no key derivation.</summary>
    bool CanUnwrap(JweRecipientEntry entry);

    /// <summary>
    /// Unwraps the content encryption key, which the caller wipes. Returns null if the key belongs to somebody else,
    /// for instance because the password is wrong.
    /// </summary>
    /// <exception cref="InvalidVaultFileException">The entry is malformed, or its parameters are out of bounds.</exception>
    byte[]? TryUnwrap(JweRecipientEntry entry);
}
