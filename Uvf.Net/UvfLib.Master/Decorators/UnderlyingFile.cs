using StorageLib.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// A file opened on the storage below a vault: the storage, the file's path in that storage, and its handle.
    /// </summary>
    internal readonly record struct UnderlyingFile(IStorage Storage, string Path, IntPtr Handle);
}
