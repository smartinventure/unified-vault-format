using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>What a folder in a content directory of a Cryptomator v8 vault holds.</summary>
    /// <param name="Folder">The folder.</param>
    /// <param name="Kind">What it is.</param>
    /// <param name="Metadata">For a directory, the ID in its dir.c9r.</param>
    /// <param name="Files">The names of the files in it.</param>
    internal sealed record CryptomatorEntry(string Folder, CryptomatorEntryKind Kind, DirectoryMetadata? Metadata, IReadOnlyList<string> Files)
    {
        /// <summary>The retired dir.c9r files in the folder, of deletions that were interrupted.</summary>
        public IEnumerable<string> Retired => Files.Where(CryptomatorFolderFiles.IsRetired).Select(name => StoragePaths.Combine(Folder, name));

        /// <summary>Whether it holds what an entry consists of, and not only what an interrupted change left behind.</summary>
        public bool HoldsData => Files.Any(name => name is CryptomatorFolderFiles.Directory or CryptomatorFolderFiles.Contents or CryptomatorFolderFiles.Symlink);
    }
}
