// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

namespace UvfLib.Master
{
    /// <summary>What makes a directory of a vault reachable in the storage. Contains no cleartext name.</summary>
    /// <param name="ContentPath">The folder with the entries of the directory.</param>
    /// <param name="BackupFile">The copy of the directory's ID in there. Older Cryptomator vaults may have none.</param>
    /// <param name="NameFile">The file with the whole encrypted name, if that is long; otherwise null.</param>
    /// <param name="DirectoryFile">The file in the parent that points to <paramref name="ContentPath"/>. To put a directory
    /// back, it is written last.</param>
    public sealed record StoredFolderPlace(string ContentPath, string BackupFile, string? NameFile, string DirectoryFile);
}
