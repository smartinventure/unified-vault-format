using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Deletes Cryptomator v8 directories with everything below them, depth first.
    /// <para>
    /// The entries go first, so an interruption leaves a directory that works and contains less. When it is empty, its
    /// dir.c9r gets a temporary name. That one step takes the directory out of the vault: it is no longer listed and does
    /// not exist. Its content directory and its folder are deleted afterwards. If that is interrupted, the retired
    /// dir.c9r still tells where the content directory is: deleting the directory again, creating one or moving something
    /// to its name, or deleting its parent finishes the work.
    /// </para>
    /// <para>
    /// Cryptomator itself deletes the content directory first. After an interruption there, the dir.c9r points to nothing;
    /// Cryptomator hides such a directory, this library would list it without being able to enter it.
    /// </para>
    /// </summary>
    /// <remarks>
    /// The callers hold the change lock of the vault for the whole deletion. Files that may be open are deleted through
    /// <see cref="UnderlyingFiles"/>, so that a new file at the same path is another one than the open one. They are
    /// reserved without waiting: the change lock comes last in the order of locks, and whoever has it waits for no file.
    /// A file that a call is using at the moment stops the deletion.
    /// </remarks>
    internal sealed class CryptomatorDirectoryRemover(
        IStorage storage,
        StorageLinks links,
        CryptomatorEntryInspector inspector,
        CryptomatorDeletionPlanner planner,
        UnderlyingFiles files,
        StructureLocks structure,
        ILogger? logger)
    {
        /// <summary>Deletes a directory and everything below it.</summary>
        /// <param name="folder">The folder with its dir.c9r, which is no link.</param>
        /// <param name="metadata">The ID in it.</param>
        /// <param name="parents">The content directories of the directories above, which stay.</param>
        /// <param name="cancellationToken">Stops the deletion as long as the directory itself is still there.</param>
        /// <exception cref="IOException">Something can't be deleted safely, or the storage failed.</exception>
        public async Task DeleteAsync(string folder, DirectoryMetadata metadata, IEnumerable<string> parents, CancellationToken cancellationToken)
        {
            CryptomatorDeletionPlan plan = await planner.CreateAsync(folder, metadata, parents, cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(plan, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Takes an empty directory out of the vault, then deletes its content directory and its folder. The caller has
        /// closed the content directory and found nothing in it but the ID backup.
        /// </summary>
        /// <param name="folder">The folder with its dir.c9r.</param>
        /// <param name="content">Its content directory, which may be missing.</param>
        /// <param name="cancellationToken">Only stops the first step; later it would only leave garbage.</param>
        public async Task RetireAsync(string folder, string content, CancellationToken cancellationToken)
        {
            string dirFile = StoragePaths.Combine(folder, CryptomatorFolderFiles.Directory);
            string retired = StoragePaths.Combine(folder, CryptomatorFolderFiles.NewRetiredName());
            await storage.MoveAsync(dirFile, retired, overwrite: false, cancellationToken).ConfigureAwait(false);
            await DeleteRetiredContentAsync(content).ConfigureAwait(false);
            await links.DeleteFolderAsync(folder, CryptomatorFolderFiles.IsOwn, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Finishes interrupted changes in a folder at the place of an entry: deletes the content directories that its
        /// retired dir.c9r files point to if they hold only their ID backup, then the folder. A file with a shortened name
        /// that is being created or moved there at the same moment keeps its folder.
        /// </summary>
        /// <returns>False if the folder holds an entry, or something else, or is in use, and stays.</returns>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<bool> TryFinishLeftoverAsync(string folder, IEnumerable<string> parents, CancellationToken cancellationToken)
        {
            if (!await storage.DirectoryExistsAsync(folder, cancellationToken).ConfigureAwait(false)
                || await links.IsLinkedFolderAsync(folder, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            using FileReservation? reserved = files.TryReserve([folder, StoragePaths.Combine(folder, CryptomatorFolderFiles.Contents)]);
            CryptomatorEntry entry = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            if (reserved is null || entry.Kind != CryptomatorEntryKind.Leftover || entry.HoldsData)
            {
                return false;
            }

            foreach (string retired in entry.Retired)
            {
                if (await FindRetiredContentAsync(retired, parents, cancellationToken).ConfigureAwait(false) is string content)
                {
                    await DeleteRetiredContentAsync(content).ConfigureAwait(false);
                }
            }

            await files.DeleteAsync(folder, () => links.DeleteFolderAsync(folder, CryptomatorFolderFiles.IsOwn, cancellationToken)).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// The content directory that a retired dir.c9r points to, if it is there to be deleted: not one of those that stay,
        /// reached through no link, and its dirid.c9r names no other directory.
        /// </summary>
        private async Task<string?> FindRetiredContentAsync(string retired, IEnumerable<string> parents, CancellationToken cancellationToken)
        {
            DirectoryMetadata? metadata = await inspector.TryReadDirectoryIdAsync(retired, cancellationToken).ConfigureAwait(false);
            string? content = metadata is null ? null : inspector.ContentPathOf(metadata);
            bool isThere = content is not null && !parents.Contains(content)
                && await storage.DirectoryExistsAsync(content, cancellationToken).ConfigureAwait(false)
                && !await links.HasLinkInContentPathAsync(content, cancellationToken).ConfigureAwait(false)
                && !await inspector.BelongsToAnotherAsync(content, metadata!, cancellationToken).ConfigureAwait(false);
            return isThere ? content : null;
        }

        /// <summary>
        /// Deletes what the plan found, then the directory. Its content directory is closed to new files first, so that no
        /// file is being created in what is deleted.
        /// </summary>
        private async Task ExecuteAsync(CryptomatorDeletionPlan plan, CancellationToken cancellationToken)
        {
            using IDisposable closed = structure.Gates.CloseToRemove(plan.Content);
            foreach (CryptomatorDeletionPlan directory in plan.Directories)
            {
                await ExecuteAsync(directory, cancellationToken).ConfigureAwait(false);
            }

            foreach (string content in plan.RetiredContents)
            {
                await DeleteRetiredContentAsync(content).ConfigureAwait(false);
            }

            foreach (string folder in plan.Folders)
            {
                await DeleteEntryFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            }

            foreach ((string path, FileObject listed) in plan.Files)
            {
                using FileReservation reserved = Reserve([path]);
                await links.EnsureFileCanBeDeletedAsync(path, listed, cancellationToken).ConfigureAwait(false);
                await files.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }

            await DeleteRejectedAsync(plan, cancellationToken).ConfigureAwait(false);
            if (await storage.DirectoryExistsAsync(plan.Content, cancellationToken).ConfigureAwait(false)
                && !await inspector.HoldsOnlyIdBackupAsync(plan.Content, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException("The directory is still not empty. Something was created in it meanwhile, or could not be deleted.");
            }

            await RetireAsync(plan.Folder, plan.Content, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Rejected folders and links go last: they may lead to entries that are deleted above.</summary>
        private async Task DeleteRejectedAsync(CryptomatorDeletionPlan plan, CancellationToken cancellationToken)
        {
            foreach (string folder in plan.Rejected)
            {
                logger?.LogWarning("A folder that the listing does not accept is deleted, what it points to stays: {CiphertextName}", Path.GetFileName(folder));
                await DeleteEntryFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            }

            foreach (string link in plan.Links)
            {
                logger?.LogWarning("A link of the file system is deleted, what it points to stays: {CiphertextName}", Path.GetFileName(link));
                await files.DeleteAsync(link, () => links.DeleteLinkedFolderAsync(link, cancellationToken)).ConfigureAwait(false);
            }
        }

        /// <summary>The folder of an entry that is no directory, e.g. a file with a shortened name and its contents.c9r.</summary>
        private async Task DeleteEntryFolderAsync(string folder, CancellationToken cancellationToken)
        {
            using FileReservation reserved = Reserve([folder, StoragePaths.Combine(folder, CryptomatorFolderFiles.Contents)]);
            await files.DeleteAsync(folder, () => links.DeleteFolderAsync(folder, CryptomatorFolderFiles.IsOwn, cancellationToken)).ConfigureAwait(false);
        }

        /// <exception cref="FileBusyException">A call is using one of the files.</exception>
        private FileReservation Reserve(IReadOnlyCollection<string> paths)
            => files.TryReserve(paths) ?? throw new FileBusyException("A file in the directory is being read or written at the moment.");

        /// <summary>Deletes the content directory of a directory that is out of the vault, if it holds nothing but its ID backup.</summary>
        private async Task DeleteRetiredContentAsync(string content)
        {
            if (!await storage.DirectoryExistsAsync(content, CancellationToken.None).ConfigureAwait(false))
            {
                return;
            }

            if (!await inspector.HoldsOnlyIdBackupAsync(content, CancellationToken.None).ConfigureAwait(false))
            {
                logger?.LogWarning("The content directory of a deleted directory is not empty and stays: {Content}", Path.GetFileName(content));
                return;
            }

            await links.DeleteFolderAsync(content, name => name == CryptomatorFolderFiles.DirectoryIdBackup, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
