using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Deletes UVF directories with everything below them.
    /// <para>
    /// The entries go first, so an interruption leaves a directory that works and contains less. When it is empty, its
    /// dir.uvf gets a temporary name. That one step takes the directory out of the vault. What is still stored afterwards
    /// belongs to no entry, and the temporary file tells the next attempt where the content directory is.
    /// </para>
    /// <para>
    /// A content directory is deleted only through an entry that a listing accepts, because a dir.uvf also works where
    /// somebody copied it to, and then leads to a directory that is in use elsewhere. Of any other entry only its own file
    /// or folder is deleted. Links of the file system are never followed.
    /// </para>
    /// </summary>
    /// <remarks>
    /// Two accepted entries with the same directory ID are not detected: that would take a search of the whole vault.
    /// Deleting one of them deletes the content of both. They can be made by somebody who has the keys, or stay behind if
    /// a storage that moves by copying is interrupted before it deletes the source.
    /// </remarks>
    internal sealed class UvfDirectoryRemover(
        IStorage storage,
        StorageLinks links,
        UvfNodeResolver resolver,
        UvfEntryInspector inspector,
        UvfDirectoryReader reader,
        UvfDeletionPlanner planner,
        UvfLeftoverCleaner leftovers,
        UnderlyingFiles files,
        StructureLocks structure)
    {
        /// <summary>No <see cref="ChangeLock.Version"/>: the folder has to be looked at again.</summary>
        private const long NeverSeen = -1;

        private readonly UvfStoredFileRemover _files = new(links, inspector, files, structure.Changes);

        /// <summary>Deletes the folder of a directory and its content, but not its sidecar.</summary>
        /// <param name="folder">The folder with the directory's dir.uvf, which is no link. A listing must accept its name.</param>
        /// <param name="metadata">The content of that file.</param>
        /// <param name="version">The <see cref="ChangeLock.Version"/> before the folder was looked at.</param>
        /// <param name="passed">
        /// Content directories that must stay: those of the parents. Somebody may have copied the dir.uvf of one of them to
        /// here. Gets those that are deleted, so that a circle has an end.
        /// </param>
        /// <param name="cancellationToken">Stops the deletion as long as the directory itself is still there.</param>
        /// <exception cref="DirectoryNotFoundException">The directory has been moved or deleted since it was looked at.</exception>
        /// <exception cref="IOException">Something cannot be deleted safely, or the storage failed.</exception>
        public async Task DeleteAsync(
            string folder, DirectoryMetadata metadata, long version, ISet<string> passed, CancellationToken cancellationToken)
        {
            UvfDeletionPlan? plan = links.AreRecognized
                ? null
                : await planner.CreateAsync(folder, metadata, passed, cancellationToken).ConfigureAwait(false);
            if (!await TryDeleteAsync(folder, metadata, version, passed, plan, cancellationToken).ConfigureAwait(false))
            {
                throw new DirectoryNotFoundException("The directory was moved or deleted by somebody else.");
            }
        }

        /// <summary>
        /// Returns false if the directory is not in this folder any more. While its entries are deleted, it cannot be moved:
        /// otherwise it would arrive elsewhere with a part of its content.
        /// </summary>
        private async Task<bool> TryDeleteAsync(
            string folder, DirectoryMetadata metadata, long version, ISet<string> passed, UvfDeletionPlan? plan, CancellationToken cancellationToken)
        {
            bool isContentOwned = passed.Add(resolver.ContentPath(metadata));
            using IDisposable? claim = isContentOwned
                ? await TryClaimAsync(folder, metadata, version, cancellationToken).ConfigureAwait(false)
                : null;
            if (isContentOwned && claim is null)
            {
                return false;
            }

            // Before the content is touched, as a folder that cannot be deleted would stay behind without it.
            await links.EnsureFolderCanBeDeletedAsync(folder, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
            if (isContentOwned)
            {
                await DeleteEntriesAsync(metadata, passed, plan, cancellationToken).ConfigureAwait(false);
            }

            using (await structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false))
            {
                using IDisposable? closed = isContentOwned ? structure.Gates.CloseToRemove(resolver.ContentPath(metadata)) : null;
                if (isContentOwned && !await leftovers.IsEmptyAsync(metadata, cancellationToken).ConfigureAwait(false))
                {
                    throw new IOException("The directory is still not empty. Something was created in it meanwhile, or could not be deleted.");
                }

                await RetireAsync(folder, isContentOwned ? metadata : null, passed, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }

        private async Task<IDisposable?> TryClaimAsync(string folder, DirectoryMetadata metadata, long version, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            using IDisposable entered = await structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
            if (structure.Changes.Version != version)
            {
                UvfEntry now = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
                if (now.Metadata is null || resolver.ContentPath(now.Metadata) != content)
                {
                    return null;
                }
            }

            return structure.Claims.Claim(content);
        }

        /// <summary>
        /// Deletes a directory for which <see cref="UvfLeftoverCleaner.IsEmptyAsync"/> is true. The caller has the change lock
        /// and has closed the directory.
        /// </summary>
        public async Task DeleteEmptyAsync(string folder, DirectoryMetadata metadata, ISet<string> passed, CancellationToken cancellationToken)
        {
            await links.EnsureFolderCanBeDeletedAsync(folder, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
            DirectoryMetadata? owned = passed.Add(resolver.ContentPath(metadata)) ? metadata : null;
            await RetireAsync(folder, owned, passed, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes the folder of anything but a directory that can be entered. If it is a link, only the link.
        /// </summary>
        /// <param name="folder">The folder. A listing must accept its name.</param>
        /// <param name="kind">What it is.</param>
        /// <param name="passed">See <see cref="DeleteAsync"/>.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        public async Task DeleteFolderWithoutContentAsync(
            string folder, UvfEntryKind kind, ISet<string> passed, CancellationToken cancellationToken)
        {
            if (await links.IsLinkedFolderAsync(folder, cancellationToken).ConfigureAwait(false))
            {
                await DeleteLinkAsync(folder, cancellationToken).ConfigureAwait(false);
                return;
            }

            await DeleteListedFolderAsync(folder, kind, passed, cancellationToken).ConfigureAwait(false);
        }

        private async Task DeleteListedFolderAsync(
            string folder, UvfEntryKind kind, ISet<string> passed, CancellationToken cancellationToken)
        {
            if (kind is UvfEntryKind.DamagedDirectory or UvfEntryKind.Ambiguous)
            {
                leftovers.LogContentStays(folder, kind.ToString());
            }

            await leftovers.DeleteTemporaryFilesAsync(folder, passed, cancellationToken).ConfigureAwait(false);
            await links.DeleteFolderAsync(folder, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
        }

        private async Task DeleteLinkAsync(string path, CancellationToken cancellationToken)
        {
            await links.DeleteLinkedFolderAsync(path, cancellationToken).ConfigureAwait(false);
            leftovers.LogContentStays(path, "Link");
        }

        /// <summary>Takes an empty directory out of the vault, then deletes what is left of it.</summary>
        /// <param name="folder">The folder with its dir.uvf.</param>
        /// <param name="metadata">The directory, or null if its content directory must stay.</param>
        /// <param name="passed">See <see cref="DeleteAsync"/>.</param>
        /// <param name="cancellationToken">Only stops the first step; later it would only leave garbage.</param>
        private async Task RetireAsync(string folder, DirectoryMetadata? metadata, ISet<string> passed, CancellationToken cancellationToken)
        {
            string dirFile = StoragePaths.Combine(folder, UvfFolderFiles.Directory);
            string retired = StoragePaths.Combine(folder, UvfFolderFiles.NewTemporaryName(UvfFolderFiles.Directory));
            await storage.MoveAsync(dirFile, retired, overwrite: false, cancellationToken).ConfigureAwait(false);
            if (metadata is not null)
            {
                await leftovers.DeleteContentAsync(metadata, passed, CancellationToken.None).ConfigureAwait(false);
            }

            await links.DeleteFolderAsync(folder, UvfFolderFiles.IsOwn, CancellationToken.None).ConfigureAwait(false);
        }

        private async Task DeleteEntriesAsync(
            DirectoryMetadata directory, ISet<string> passed, UvfDeletionPlan? plan, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(directory);
            FileObject[] found = await leftovers.ReadContentAsync(content, cancellationToken).ConfigureAwait(false);
            await leftovers.EnsureContentBelongsToAsync(directory, found, cancellationToken).ConfigureAwait(false);

            // Folders first: without its sidecar, one with a long name would be rejected (MemoryStorage does not list the
            // sidecars under their names). Of these, the rejected ones last, as they may be links to others.
            Dictionary<string, FileObject> sidecars = reader.FindSidecars(found);
            var rejected = new List<string>();
            foreach (FileObject item in found.Where(item => item.IsDirectory))
            {
                string path = StoragePaths.Combine(content, item.Filename);
                if (await links.IsLinkAsync(path, item, cancellationToken).ConfigureAwait(false))
                {
                    await DeleteLinkAsync(path, cancellationToken).ConfigureAwait(false);
                }
                else if (await reader.IsNameAcceptedAsync(directory, item, sidecars, cancellationToken).ConfigureAwait(false))
                {
                    await DeleteFolderAsync(path, passed, plan, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    rejected.Add(path);
                }
            }

            await DeleteRejectedAsync(rejected, passed, plan, cancellationToken).ConfigureAwait(false);

            // Sidecars after the nodes they belong to, so that what is left keeps its name.
            foreach (FileObject item in found.Where(item => !item.IsDirectory && item.Filename != UvfFolderFiles.Directory)
                .OrderBy(item => sidecars.ContainsKey(item.Filename)))
            {
                await (sidecars.ContainsKey(item.Filename) && NameShortening.NodeOfSidecar(item.Filename) is string node
                    ? _files.DeleteSidecarAsync(content, node, item, cancellationToken)
                    : _files.DeleteFileAsync(StoragePaths.Combine(content, item.Filename), item, cancellationToken)).ConfigureAwait(false);
            }
        }

        private async Task DeleteRejectedAsync(
            IEnumerable<string> folders, ISet<string> passed, UvfDeletionPlan? plan, CancellationToken cancellationToken)
        {
            foreach (string folder in folders)
            {
                if (plan is null || await MayDeleteRejectedAsync(folder, passed, plan, cancellationToken).ConfigureAwait(false))
                {
                    await leftovers.DeleteRejectedFolderAsync(folder, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Looks at a rejected folder once more. If it leads to a directory that is deleted later, that is done now: the folder
        /// may be a link to the one of that directory, and without the dir.uvf nobody would find its content any more.
        /// </summary>
        /// <returns>False if the folder is gone.</returns>
        /// <exception cref="IOException">It may be in use.</exception>
        private async Task<bool> MayDeleteRejectedAsync(
            string folder, ISet<string> passed, UvfDeletionPlan plan, CancellationToken cancellationToken)
        {
            UvfEntry entry = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            string? content = entry.Metadata is null ? null : resolver.ContentPath(entry.Metadata);
            if (content is not null && !passed.Contains(content))
            {
                if (plan.Directories.TryGetValue(content, out var planned))
                {
                    await TryDeleteAsync(planned.Folder, planned.Metadata, NeverSeen, passed, plan, cancellationToken).ConfigureAwait(false);
                }
                else if (plan.Retired.TryGetValue(content, out string? retired))
                {
                    await DeleteListedFolderAsync(retired, UvfEntryKind.Leftover, passed, cancellationToken).ConfigureAwait(false);
                }
            }

            if (!plan.Rejected.Contains(folder)
                || (content is not null && await inspector.ExistsAsync(content, cancellationToken).ConfigureAwait(false)))
            {
                throw UvfLeftoverCleaner.MayBeInUse(folder);
            }

            return await inspector.IsFolderAsync(folder, cancellationToken).ConfigureAwait(false);
        }

        private async Task DeleteFolderAsync(string folder, ISet<string> passed, UvfDeletionPlan? plan, CancellationToken cancellationToken)
        {
            if (plan is not null && !await inspector.IsFolderAsync(folder, cancellationToken).ConfigureAwait(false))
            {
                return; // deleted earlier, see MayDeleteRejectedAsync
            }

            while (true)
            {
                long version = structure.Changes.Version;
                UvfEntry entry = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
                if (entry.Metadata is not null)
                {
                    await TryDeleteAsync(folder, entry.Metadata, version, passed, plan, cancellationToken).ConfigureAwait(false);
                    return; // also if somebody has moved it out of the directory that is deleted
                }

                using IDisposable entered = await structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                if (structure.Changes.Version != version)
                {
                    continue; // it may be another entry by now
                }

                if (await inspector.IsFolderAsync(folder, cancellationToken).ConfigureAwait(false))
                {
                    await DeleteListedFolderAsync(folder, entry.Kind, passed, cancellationToken).ConfigureAwait(false);
                }

                return;
            }
        }
    }
}
