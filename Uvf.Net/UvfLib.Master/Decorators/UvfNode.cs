using UvfLib.Core.Api;

namespace UvfLib.Master.Decorators
{
    /// <summary>Where the storage holds an entry of a UVF vault, whether or not it exists. Contains no cleartext name.</summary>
    /// <param name="ParentContentPath">The content directory of the parent.</param>
    /// <param name="CiphertextName">The encrypted name, also if it is long and not stored as it is.</param>
    /// <param name="StoredPath">The path of the file, or of the folder of a directory or symlink.</param>
    /// <param name="Parent">The parent directory, whose ID and seed encrypt the name.</param>
    internal sealed record UvfNode(string ParentContentPath, string CiphertextName, string StoredPath, DirectoryMetadata Parent);
}
