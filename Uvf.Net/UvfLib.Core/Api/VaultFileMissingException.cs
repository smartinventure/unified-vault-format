namespace UvfLib.Core.Api;

/// <summary>
/// vault.uvf is missing, but the folder contains files of saves that were interrupted, and it can't be decided
/// automatically which of them is the vault file. Nothing was changed.
/// </summary>
/// <remarks>
/// <para>
/// The administrator has to decide which file is the current one, normally the most recently written, and rename it to
/// <c>vault.uvf</c>. Choosing an older file can bring back a user who was removed, or an old password. Keep the other
/// files until the vault opens.
/// </para>
/// <para>
/// Incomplete files can't be used. But one of them can be the latest save, and then every other file is an older one. If
/// all are incomplete, they can be deleted only if the vault was just being created. Otherwise a backup of vault.uvf or
/// the recovery key is needed.
/// </para>
/// </remarks>
public sealed class VaultFileMissingException : IOException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="fileNames">The names of all files.</param>
    /// <param name="incompleteFileNames">The names of those that are incomplete.</param>
    public VaultFileMissingException(IReadOnlyList<string> fileNames, IReadOnlyList<string> incompleteFileNames)
        : base(Describe(fileNames, incompleteFileNames))
    {
        FileNames = fileNames;
        IncompleteFileNames = incompleteFileNames;
    }

    /// <summary>The names of the files in the vault's folder, including the incomplete ones.</summary>
    public IReadOnlyList<string> FileNames { get; }

    /// <summary>The names of the files that were not written completely or are damaged.</summary>
    public IReadOnlyList<string> IncompleteFileNames { get; }

    private static string Describe(IReadOnlyList<string> fileNames, IReadOnlyList<string> incompleteFileNames)
    {
        string files = $"vault.uvf is missing, and saving it was interrupted before. These files are left: {string.Join(", ", fileNames)}. ";
        if (incompleteFileNames.Count == fileNames.Count)
        {
            return files + "All of them are incomplete. None of them can be used. If the vault was just being created, they can be deleted. " +
                "Otherwise restore vault.uvf from a backup or with the recovery key.";
        }

        string advice = files +
            "The administrator has to decide which one is the current vault file, normally the most recently written, " +
            "and rename it to vault.uvf.";
        return incompleteFileNames.Count == 0
            ? advice
            : advice + $" Incomplete: {string.Join(", ", incompleteFileNames)}. An incomplete file can't be used, but it can be the " +
                "latest save. Then choosing an older file can bring back a removed user or an old password. Keep the incomplete files.";
    }
}
