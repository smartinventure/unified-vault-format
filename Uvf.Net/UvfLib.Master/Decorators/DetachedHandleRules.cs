using StorageLib.Abstractions;
using StorageLib.Connectors;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// What a storage's handle may still do once its file was deleted, replaced or moved while it was open. A new file may
    /// get the old path, and whatever the old handle does must never reach it.
    /// <list type="bullet">
    /// <item>A <see cref="LocalStorage"/> works on the file itself, as POSIX does: the handle keeps reading and writing the
    /// file that has no path any more.</item>
    /// <item>A <see cref="MemoryStorage"/> handle has a copy of its own, which refers to the file it opened (StorageLib
    /// 2.3.1): it follows a move, and after a deletion or replacement nothing it does reaches the file now at the path.
    /// Its writes stay in its copy.</item>
    /// <item>Any other storage is reached through its handle operations, which name the path as well. A handle whose file
    /// is known to be gone (<see cref="OpenFileState.IsGone"/>) writes nothing any more: writes fail with an
    /// <see cref="IOException"/>, and what it still holds is given up when it is closed, as the file is gone; closing then
    /// throws if that was anything the handle had accepted. Reading goes on. A handle whose file was moved, or whose file
    /// may still be there after a move or deletion failed, keeps working; the latter only until the vault does something
    /// at its path again.</item>
    /// </list>
    /// </summary>
    internal static class DetachedHandleRules
    {
        /// <summary>Whether a handle that is reached through the storage's handle operations stops writing once its file is gone.</summary>
        public static bool RefusesWritesWhenGoneOn(IStorage storage) => storage.Type != EnumStorageType.Local;

        /// <summary>Whether the handle reached through <paramref name="stream"/> stops writing once its file is gone.</summary>
        public static bool RefusesWritesWhenGone(IStorage storage, Stream stream) =>
            stream is StorageHandleStream && RefusesWritesWhenGoneOn(storage);
    }
}
