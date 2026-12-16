using StorageLib.Abstractions;
using UvfLib.Core.Api;

namespace UvfLib.Master.Decorators
{
    /// <summary>An entry of a UVF vault as found in the storage.</summary>
    /// <param name="Kind">What it is.</param>
    /// <param name="Stored">The file or folder in the storage, if there is one.</param>
    /// <param name="Metadata">The directory's ID, if it is a directory.</param>
    internal readonly record struct UvfEntry(UvfEntryKind Kind, FileObject? Stored = null, DirectoryMetadata? Metadata = null)
    {
        /// <summary>Whether something new can take the name.</summary>
        public bool IsFree => Kind is UvfEntryKind.None or UvfEntryKind.Leftover;
    }
}
