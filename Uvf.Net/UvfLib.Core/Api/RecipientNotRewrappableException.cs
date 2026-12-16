namespace UvfLib.Core.Api;

/// <summary>
/// The vault file can't be written, because the new content encryption key can't be wrapped for one of its recipients.
/// Such a recipient is never dropped silently: remove it, or give the user a new password, and save again.
/// </summary>
public sealed class RecipientNotRewrappableException : CryptoException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="keyId">The kid of the recipient.</param>
    /// <param name="reason">Why its key can't be wrapped, as a sentence without any secret.</param>
    public RecipientNotRewrappableException(string keyId, string reason)
        : base($"The vault file can't be written for the recipient '{keyId}'. {reason}")
    {
        KeyId = keyId;
    }

    /// <summary>The kid of the recipient.</summary>
    public string KeyId { get; }
}
