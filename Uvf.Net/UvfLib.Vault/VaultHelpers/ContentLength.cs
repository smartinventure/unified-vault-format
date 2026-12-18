namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>How long the cleartext of a file is.</summary>
    /// <param name="Stored">What the stored blocks hold.</param>
    /// <param name="Visible">
    /// The length every handle sees. It is larger if a handle extended the file and the zeros are not written yet, or if
    /// a handle has not saved what it appended.
    /// </param>
    internal readonly record struct ContentLength(long Stored, long Visible);
}
