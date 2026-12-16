namespace UvfLib.Core.Jwe;

/// <summary>Kinds of recipients of a vault file other than the administrator.</summary>
public enum VaultRecipientKind
{
    /// <summary>A user of ours with a password.</summary>
    Password,

    /// <summary>A user of ours with a key pair.</summary>
    PublicKey,

    /// <summary>Any other recipient: added by another application, or with an algorithm that doesn't fit its kid.</summary>
    Foreign,
}
