namespace UvfLib.Core.Api;

/// <summary>
/// The vault file lacks a seed that this application has seen before: somebody put an older version back or forged one
/// (implementation-notes.md, "Seed Pinning"). The vault must not be unlocked.
/// </summary>
public sealed class VaultFileRolledBackException : InvalidVaultFileException
{
    /// <summary>Creates the exception.</summary>
    public VaultFileRolledBackException()
        : base("A pinned seed is missing: the vault file is an older or forged version.")
    {
    }
}
