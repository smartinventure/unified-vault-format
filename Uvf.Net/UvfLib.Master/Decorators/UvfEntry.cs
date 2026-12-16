using UvfLib.Core.Api;

namespace UvfLib.Master.Decorators
{
    /// <summary>An entry of a UVF vault as found in the storage.</summary>
    /// <param name="Kind">What it is.</param>
    /// <param name="Metadata">The directory's ID, if it is a directory.</param>
    internal readonly record struct UvfEntry(UvfEntryKind Kind, DirectoryMetadata? Metadata = null);
}
