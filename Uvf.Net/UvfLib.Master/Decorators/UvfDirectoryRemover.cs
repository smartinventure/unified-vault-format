using StorageLib.Abstractions;
using UvfLib.Core.Api;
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
        UvfLeftoverCleaner leftovers,
        UnderlyingFiles files,
        ChangeLock changes)
    {
        /// <summary>Deletes the folder of a directory and its content, but not its sidecar.</summary>
        /// <param name="folder">The folder with the directory's dir.uvf, which is no link. A listing must accept its name.</param>
        /// <param name="metadata">The content of that file.</param>
        /// <param name="passed">
        /// Content directories that must stay: those of the parents. Somebody may have copied the dir.uvf of one of them to
        /// here. Gets those that are deleted, so that a circle has an end.
        /// </param>
        /// <param name="cancellationToken">Stops the deletion as long as the directory itself is still there.</param>
        public async Task DeleteAsync(string folder, DirectoryMetadata metadata, ISet<string> passed, CancellationToken cancellationToken)
        {
            bool isContentOwned = passed.Add(resolver.ContentPath(metadata));
            if (isContentOwned)
            {
                await DeleteEntriesAsync(metadata, passed, cancellationToken).ConfigureAwait(false);
            }

            using (await changes.EnterAsync(cancellationToken).ConfigureAwait(false))
            {
                if (isContentOwned && !await leftovers.IsEmptyAsync(metadata, cancellationToken).ConfigureAwait(false))
                {
                    throw new IOException("Something was created in the directory while it was deleted.");
                }

                await RetireAsync(folder, isContentOwned ? metadata : null, passed, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Deletes a directory for which <see cref="UvfLeftoverCleaner.IsEmptyAsync"/> is true. The caller has the change lock.</summary>
        public Task DeleteEmptyAsync(string folder, DirectoryMetadata metadata, ISet<string> passed, CancellationToken cancellationToken)
            => RetireAsync(folder, passed.Add(resolver.ContentPath(metadata)) ? metadata : null, passed, cancellationToken);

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
            string dirFile = Path.Combine(folder, UvfFolderFiles.Directory);
            string retired = Path.Combine(folder, UvfFolderFiles.NewTemporaryName(UvfFolderFiles.Directory));
            await storage.MoveAsync(dirFile, retired, overwrite: false, cancellationToken).ConfigureAwait(false);
            if (metadata is not null)
            {
                await leftovers.DeleteContentAsync(metadata, passed, CancellationToken.None).ConfigureAwait(false);
            }

            await links.DeleteFolderAsync(folder, UvfFolderFiles.IsOwn, CancellationToken.None).ConfigureAwait(false);
        }

        private async Task DeleteEntriesAsync(DirectoryMetadata directory, ISet<string> passed, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(directory);
            FileObject[] found = await leftovers.ReadContentAsync(content, cancellationToken).ConfigureAwait(false);
            Array.ForEach(found, item => StorageLinks.EnsureAddressable(content, item));
            if (!links.AreRecognized && found.Any(item => item.IsDirectory || !leftovers.IsOwnFile(item.Filename)))
            {
                await EnsureContentBelongsToAsync(directory, found, cancellationToken).ConfigureAwait(false);
            }

            // Sidecars after the nodes they belong to, so that what is left keeps its name. Folders first: without its sidecar,
            // one with a long name would be rejected (MemoryStorage does not list the sidecars under their names).
            Dictionary<string, FileObject> sidecars = reader.FindSidecars(found);
            foreach (FileObject item in found.Where(item => item.Filename != UvfFolderFiles.Directory)
                .OrderBy(item => item.IsDirectory ? 0 : 1).ThenBy(item => sidecars.ContainsKey(item.Filename)))
            {
                string path = Path.Combine(content, item.Filename);
                if (!item.IsDirectory)
                {
                    await DeleteFileAsync(path, item, cancellationToken).ConfigureAwait(false);
                }
                else if (await links.IsLinkAsync(path, item, cancellationToken).ConfigureAwait(false))
                {
                    await DeleteLinkAsync(path, cancellationToken).ConfigureAwait(false);
                }
                else if (await reader.IsNameAcceptedAsync(directory, item, sidecars, cancellationToken).ConfigureAwait(false))
                {
                    await DeleteFolderAsync(path, passed, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await leftovers.DeleteRejectedFolderAsync(path, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Where a link looks like a folder, the dir.uvf in the content directory must prove that it is the one of this
        /// directory, before anything in it is deleted.
        /// </summary>
        private async Task EnsureContentBelongsToAsync(DirectoryMetadata directory, FileObject[] found, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(directory);
            DirectoryMetadata? stored = found.FirstOrDefault(item => item.Filename == UvfFolderFiles.Directory) is { } copy
                ? await inspector.TryReadMetadataAsync(Path.Combine(content, UvfFolderFiles.Directory), copy, cancellationToken).ConfigureAwait(false)
                : null;
            if (stored is null || resolver.ContentPath(stored) != content)
            {
                throw new IOException($"It cannot be verified that the content directory belongs to this directory: {content}");
            }
        }

        private async Task DeleteFolderAsync(string folder, ISet<string> passed, CancellationToken cancellationToken)
        {
            UvfEntry entry = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            await (entry.Metadata is not null
                ? DeleteAsync(folder, entry.Metadata, passed, cancellationToken)
                : DeleteListedFolderAsync(folder, entry.Kind, passed, cancellationToken)).ConfigureAwait(false);
        }

        private async Task DeleteFileAsync(string path, FileObject listed, CancellationToken cancellationToken)
        {
            await links.EnsureFileCanBeDeletedAsync(path, listed, cancellationToken).ConfigureAwait(false);
            try
            {
                await files.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                // Somebody else deleted it.
            }
        }
    }
}
