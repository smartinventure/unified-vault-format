// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

namespace UvfLib.Master
{
    /// <summary>Where the storage holds the content of a file of a vault, and what it cannot be found without.</summary>
    /// <param name="StoredPath">The file with the content.</param>
    /// <param name="NameFile">The file with the whole encrypted name, if that is long; otherwise null.</param>
    /// <param name="Folders">The directories above, the topmost first. The root is not among them.</param>
    public sealed record StoredFilePlace(string StoredPath, string? NameFile, IReadOnlyList<StoredFolderPlace> Folders);
}
