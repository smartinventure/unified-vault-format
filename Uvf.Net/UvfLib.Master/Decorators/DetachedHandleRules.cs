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
    /// <item>A <see cref="MemoryStorage"/> handle has a copy of its own, which it copies to whatever file is at the path it
    /// was opened with, when it is written through the storage and when it is closed. So a handle whose file is no longer
    /// at that path is closed only while nothing else is there; otherwise it stays open until the storage closes all its
    /// handles.</item>
    /// <item>Any other storage is reached through its handle operations, which name the path as well. A handle whose file
    /// is known to be gone (<see cref="OpenFileState.IsGone"/>) writes nothing any more: writes fail with an
    /// <see cref="IOException"/>, and what it still holds is given up when it is closed, as the file is gone; closing then
    /// throws if that was anything the handle had accepted. Reading goes on. A handle whose file was moved, or whose file
    /// may still be there after a move or deletion failed, keeps working; the latter only until the vault does something
    /// at its path again.</item>
    /// </list>
    /// </summary>
    /// <param name="RefusesWritesWhenGone">Writes of a handle whose file is known to be gone fail.</param>
    /// <param name="ClosingWritesByPath">Closing a handle copies its content to the file at its old path.</param>
    /// <param name="CloseAwayAsync">Closes a handle whose file is no longer at its path, if nothing else is there.</param>
    internal sealed record DetachedHandleRules(
        bool RefusesWritesWhenGone,
        bool ClosingWritesByPath,
        Func<UnderlyingFile, CancellationToken, Task> CloseAwayAsync)
    {
        /// <summary>Whether handles of the storage copy their content to the file at the path they were opened with.</summary>
        public static bool WritesByPath(IStorage storage) => storage.Type is EnumStorageType.Memory or EnumStorageType.WindowsMetaMemory;

        /// <summary>Whether a handle that is reached through the storage's handle operations stops writing once its file is gone.</summary>
        public static bool RefusesWritesWhenGoneOn(IStorage storage) => storage.Type != EnumStorageType.Local;

        /// <summary>The rules for a handle that is reached through <paramref name="stream"/>.</summary>
        public static DetachedHandleRules For(
            IStorage storage, Stream stream, Func<UnderlyingFile, CancellationToken, Task> closeAwayAsync) =>
            new(
                RefusesWritesWhenGone: stream is StorageHandleStream && RefusesWritesWhenGoneOn(storage),
                ClosingWritesByPath: WritesByPath(storage),
                closeAwayAsync);
    }
}
