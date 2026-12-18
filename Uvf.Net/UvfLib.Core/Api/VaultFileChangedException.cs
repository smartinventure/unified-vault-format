namespace UvfLib.Core.Api;

/// <summary>
/// Somebody else has changed the stored vault file since it was opened, or an earlier save went through although the
/// storage reported an error. Nothing was written: the older list of users would have won, and a user who was removed
/// would be back. Close the vault, open it again and repeat the change.
/// </summary>
public sealed class VaultFileChangedException : IOException
{
    /// <summary>Creates the exception.</summary>
    public VaultFileChangedException()
        : base("The vault file has changed since it was opened. Open the vault again and repeat the change.")
    {
    }
}
