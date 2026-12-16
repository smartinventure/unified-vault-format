namespace UvfLib.Core.Api;

/// <summary>
/// vault.uvf is missing, but the folder contains files of saves that were interrupted, and it can't be decided
/// automatically which of them is the vault file. Nothing was changed.
/// </summary>
/// <remarks>
/// The administrator has to decide which file is the current one, normally the most recently written, and rename it to
/// <c>vault.uvf</c>. Choosing an older file can bring back a user who was removed, or an old password. Keep the other
/// files until the vault opens.
/// </remarks>
public sealed class VaultFileMissingException : IOException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="fileNames">The names of the files.</param>
    public VaultFileMissingException(IReadOnlyList<string> fileNames)
        : base(
            $"vault.uvf is missing, and saving it was interrupted before. These files are left: {string.Join(", ", fileNames)}. " +
            "The administrator has to decide which one is the current vault file, normally the most recently written, " +
            "and rename it to vault.uvf.")
    {
        FileNames = fileNames;
    }

    /// <summary>The names of the files in the vault's folder.</summary>
    public IReadOnlyList<string> FileNames { get; }
}
