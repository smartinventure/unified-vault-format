namespace UvfLib.Core.Api;

/// <summary>
/// The vault file (vault.uvf) is damaged, was tampered with or does not conform to the specification, so the vault
/// must not be unlocked. A wrong password or key is not reported this way. The message names the rule that is broken
/// and never contains secrets or payload content, so that it can be logged.
/// </summary>
public class InvalidVaultFileException : CryptoException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reason">The rule the file breaks, without any value from the payload.</param>
    public InvalidVaultFileException(string reason) : base(reason) { }
}
