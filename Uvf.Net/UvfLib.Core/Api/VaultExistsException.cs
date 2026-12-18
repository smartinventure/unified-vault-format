namespace UvfLib.Core.Api;

/// <summary>
/// A vault was to be created in a folder that already has one, of any format. Nothing was changed. Open the vault that is
/// there, or choose another folder.
/// </summary>
public sealed class VaultExistsException : IOException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="fileName">The vault file that was found, such as <c>vault.uvf</c>.</param>
    public VaultExistsException(string fileName)
        : base($"The folder already contains a vault: {fileName} exists.")
    {
    }
}
