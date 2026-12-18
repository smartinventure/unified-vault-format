using UvfLib.Core.Api;

namespace UvfLib.Master.Decorators
{
    /// <summary>Where the entry at a path of a Cryptomator v8 vault is stored, if it is a directory.</summary>
    /// <param name="Folder">The folder with the dir.c9r.</param>
    /// <param name="Metadata">The ID in it; null if there is none.</param>
    /// <param name="Parents">The content directories of the root and the directories above, which stay.</param>
    internal sealed record CryptomatorStoredDirectory(string Folder, DirectoryMetadata? Metadata, IReadOnlyList<string> Parents);
}
