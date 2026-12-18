using StorageLib.Abstractions;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Moves a directory's reference folder: the small folder, named after the directory's (encrypted) name, that
    /// holds the file pointing at the directory's content. The content itself lives under a path derived from the
    /// directory id, so it does not move. Only file operations of <see cref="IStorage"/> are used, which every
    /// connector supports, including those that cannot move directories.
    /// </summary>
    internal static class ReferenceDirectoryMover
    {
        /// <summary>
        /// Creates <paramref name="destinationReference"/>, moves the entries of <paramref name="sourceReference"/>
        /// into it, deletes the entries named in <paramref name="entriesToDiscard"/> and removes the source folder.
        /// </summary>
        public static async Task MoveAsync(
            IStorage storage,
            string sourceReference,
            string destinationReference,
            IReadOnlySet<string> entriesToDiscard,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentNullException.ThrowIfNull(entriesToDiscard);

            await storage.CreateDirectoryAsync(destinationReference, cancellationToken).ConfigureAwait(false);
            var entries = await storage.ReadDirAsync(sourceReference, readOnly: true, cancellationToken).ConfigureAwait(false);
            foreach (var entry in entries.Where(e => !e.IsDirectory))
            {
                // MemoryStorage lists a file that it created by its whole path.
                string name = Path.GetFileName(entry.Filename);
                string sourceEntry = StoragePaths.Combine(sourceReference, name);
                if (entriesToDiscard.Contains(name))
                {
                    await storage.DeleteAsync(sourceEntry, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                string destinationEntry = StoragePaths.Combine(destinationReference, name);
                await storage.MoveAsync(sourceEntry, destinationEntry, overwrite: false, cancellationToken).ConfigureAwait(false);
            }

            await storage.DeleteDirectoryAsync(sourceReference, cancellationToken).ConfigureAwait(false);
        }
    }
}
