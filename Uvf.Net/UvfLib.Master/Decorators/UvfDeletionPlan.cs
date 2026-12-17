using UvfLib.Core.Api;

namespace UvfLib.Master.Decorators
{
    /// <summary>What a deletion will delete, found out before the first change.</summary>
    /// <param name="Directories">
    /// The directories that a listing accepts: from the content directory to the folder with the dir.uvf.
    /// </param>
    /// <param name="Retired">
    /// The empty content directories of accepted entries whose deletion was interrupted: to the folder with the temporary
    /// dir.uvf.
    /// </param>
    /// <param name="Rejected">The folders below them that a listing does not accept, but that can be deleted.</param>
    internal sealed record UvfDeletionPlan(
        IReadOnlyDictionary<string, (string Folder, DirectoryMetadata Metadata)> Directories,
        IReadOnlyDictionary<string, string> Retired,
        IReadOnlySet<string> Rejected);
}
