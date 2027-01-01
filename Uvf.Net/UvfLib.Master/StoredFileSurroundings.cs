// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

namespace UvfLib.Master
{
    /// <summary>
    /// What has to be in the storage beside a file for the vault to list it, as far as its path alone tells. It says nothing
    /// about the directories further up; see <see cref="StoredFilePlace"/> for those.
    /// </summary>
    /// <param name="ContentPath">The content directory that the file is in.</param>
    /// <param name="BackupFile">The copy of the directory's ID there. If it is missing, the directory was most likely deleted.
    /// The root of a Cryptomator vault and directories of older Cryptomator versions never had one.</param>
    /// <param name="NameFile">The file that holds the long name of the file; null if the name is not long.</param>
    public sealed record StoredFileSurroundings(string ContentPath, string BackupFile, string? NameFile);
}
