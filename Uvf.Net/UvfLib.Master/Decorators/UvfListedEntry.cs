using StorageLib.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>An entry that a listing of a UVF directory shows.</summary>
    /// <param name="Name">The decrypted name.</param>
    /// <param name="Kind">File, directory or symlink.</param>
    /// <param name="Stored">The file or folder in the storage, as it was found.</param>
    /// <param name="StoredName">Its name there now; differs from the one found if a sync conflict was resolved.</param>
    internal readonly record struct UvfListedEntry(string Name, UvfEntryKind Kind, FileObject Stored, string StoredName);
}
