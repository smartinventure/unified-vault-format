using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using StorageLib.Abstractions;
using StorageLib.Connectors;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Lets only one operation of this process at a time replace the vault file of a folder.
    /// </summary>
    /// <remarks>
    /// A folder on this computer is recognized by its full path, whichever storage object leads to it. With other
    /// storages the lock belongs to the storage object and the folder in it. So this does not cover other processes and
    /// computers, two storage objects for the same remote folder or around a local one, or a folder that is reached by
    /// two paths, for instance through a symbolic link. There, <see cref="VaultFileReplacement"/> has a small gap.
    /// </remarks>
    internal static class VaultFileLocks
    {
        // Never removed: one small object for each vault folder that this process has changed.
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> s_byFolder = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConditionalWeakTable<IStorage, ConcurrentDictionary<string, SemaphoreSlim>> s_byStorage = new();

        /// <summary>Waits for the lock. It must not be entered again before it is disposed.</summary>
        /// <param name="storage">The storage.</param>
        /// <param name="folder">The normalized path of the vault's folder in the storage.</param>
        /// <param name="cancellationToken">Cancels waiting.</param>
        public static async Task<IDisposable> EnterAsync(IStorage storage, string folder, CancellationToken cancellationToken)
        {
            SemaphoreSlim semaphore = storage is LocalStorage
                ? s_byFolder.GetOrAdd(FullPath(storage, folder), NewSemaphore)
                : s_byStorage.GetOrCreateValue(storage).GetOrAdd(folder, NewSemaphore);
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new Entered(semaphore);
        }

        private static SemaphoreSlim NewSemaphore(string key) => new(1, 1);

        private static string FullPath(IStorage storage, string folder)
            => Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(Path.Combine(storage.BaseFolderOrContainer, folder.TrimStart('/'))));

        private sealed class Entered(SemaphoreSlim semaphore) : IDisposable
        {
            public void Dispose() => semaphore.Release();
        }
    }
}
