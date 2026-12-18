using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Deletes what interrupted operations left behind, and the content directories of directories that are empty and no
    /// longer part of the vault. Never deletes an entry that a listing shows, and never follows a link of the file system.
    /// </summary>
    internal sealed class UvfLeftoverCleaner(
        IStorage storage,
        StorageLinks links,
        NameShortening shortening,
        UvfNodeResolver resolver,
        UvfEntryInspector inspector,
        UvfDirectoryReader reader,
        ILogger? logger)
    {
        /// <summary>
        /// Whether nothing would be lost with the directory. Entries that a listing leaves out count, and so do links, but
        /// not what interrupted operations left behind.
        /// </summary>
        /// <exception cref="IOException">The content directory is a link, or the storage failed.</exception>
        public async Task<bool> IsEmptyAsync(DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            foreach (FileObject item in await ReadContentAsync(content, cancellationToken).ConfigureAwait(false))
            {
                if (item.IsDirectory ? !await IsEmptyLeftoverAsync(content, item, cancellationToken).ConfigureAwait(false) : !IsOwnFile(item.Filename))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Like <see cref="IsEmptyAsync"/>, and not behind a link that the storage does not show. Only for directories that
        /// are already being deleted with everything in them, or are no longer part of the vault: an orphan sidecar counts as
        /// the directory's own here. A deletion that the caller asked for only if the directory is empty uses
        /// <see cref="HoldsNothingToLoseAsync"/>.
        /// </summary>
        /// <exception cref="IOException">The content directory is a link, or the storage failed.</exception>
        public async Task<bool> IsOwnAndEmptyAsync(DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            FileObject[] found = await ReadContentAsync(resolver.ContentPath(metadata), cancellationToken).ConfigureAwait(false);
            return await FindOwnerAsync(metadata, found, cancellationToken).ConfigureAwait(false) != ContentOwner.Other
                && await IsEmptyAsync(metadata, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Whether deleting the directory loses nothing, for a deletion that was asked for only if it is empty. Like
        /// <see cref="IsOwnAndEmptyAsync"/>, but a name sidecar counts as the directory's own only if it is what an
        /// interrupted creation leaves: under its exact name, empty or with a complete name. A sync service's copy of one,
        /// or one with other content, is content.
        /// </summary>
        /// <exception cref="IOException">The content directory is a link, or the storage failed.</exception>
        public async Task<bool> HoldsNothingToLoseAsync(DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            FileObject[] found = await ReadContentAsync(content, cancellationToken).ConfigureAwait(false);
            if (await FindOwnerAsync(metadata, found, cancellationToken).ConfigureAwait(false) == ContentOwner.Other)
            {
                return false;
            }

            foreach (FileObject item in found)
            {
                bool isOwn = item.IsDirectory
                    ? await IsEmptyLeftoverAsync(content, item, cancellationToken).ConfigureAwait(false)
                    : item.Filename == UvfFolderFiles.Directory || UvfFolderFiles.IsTemporary(item.Filename)
                        || await reader.IsSidecarOfInterruptedCreationAsync(content, item, cancellationToken).ConfigureAwait(false);
                if (!isOwn)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Checks with the dir.uvf in a content directory that it is the one of this directory, before anything in it is
        /// deleted. A missing or damaged one is accepted only where links are recognized, or if there is nothing to delete.
        /// </summary>
        /// <param name="metadata">The directory.</param>
        /// <param name="found">What is in its content directory.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">It may belong to another directory.</exception>
        public async Task EnsureContentBelongsToAsync(DirectoryMetadata metadata, FileObject[] found, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            Array.ForEach(found, item => StorageLinks.EnsureAddressable(content, item));
            ContentOwner owner = await FindOwnerAsync(metadata, found, cancellationToken).ConfigureAwait(false);
            bool needsProof = !links.AreRecognized && found.Any(item => item.IsDirectory || !IsOwnFile(item.Filename));
            if (owner == ContentOwner.Other || (owner == ContentOwner.Unknown && needsProof))
            {
                throw new IOException($"It cannot be verified that the content directory belongs to this directory ({owner}): {content}");
            }
        }

        private async Task<ContentOwner> FindOwnerAsync(DirectoryMetadata metadata, FileObject[] found, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            DirectoryMetadata? stored = found.FirstOrDefault(item => item.Filename == UvfFolderFiles.Directory) is { } copy
                ? await TryReadCopyAsync(StoragePaths.Combine(content, UvfFolderFiles.Directory), copy, cancellationToken).ConfigureAwait(false)
                : null;
            return stored is null ? ContentOwner.Unknown
                : resolver.ContentPath(stored) == content ? ContentOwner.This
                : ContentOwner.Other;
        }

        /// <summary>
        /// Reads the dir.uvf in a content directory. Where links are recognized, it proves nothing that is needed, so one
        /// that cannot be read is like a missing one. If the storage is not there at all, the next call to it shows that.
        /// </summary>
        private async Task<DirectoryMetadata?> TryReadCopyAsync(string path, FileObject copy, CancellationToken cancellationToken)
        {
            try
            {
                return await inspector.TryReadMetadataAsync(path, copy, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (links.AreRecognized && ex is not OperationCanceledException)
            {
                logger?.LogWarning(
                    "The dir.uvf in a content directory cannot be read: {CiphertextName} ({ErrorType})",
                    Path.GetFileName(StoragePaths.DirectoryOf(path)), ex.GetType().Name);
                return null;
            }
        }

        /// <summary>
        /// Deletes the folder that an interrupted operation left under a name, and finishes the deletion of a directory.
        /// </summary>
        /// <exception cref="IOException">The folder is a link or holds something that this library did not put there.</exception>
        public async Task DeleteLeftoverAsync(string folder, ISet<string> passed, CancellationToken cancellationToken)
        {
            await links.EnsureNoLinkedFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            await DeleteListedLeftoverAsync(folder, passed, cancellationToken).ConfigureAwait(false);
        }

        private async Task DeleteListedLeftoverAsync(string folder, ISet<string> passed, CancellationToken cancellationToken)
        {
            await DeleteTemporaryFilesAsync(folder, passed, cancellationToken).ConfigureAwait(false);
            if ((await storage.ReadDirAsync(folder, readOnly: true, cancellationToken).ConfigureAwait(false)).Any())
            {
                throw new IOException($"The folder contains files that do not belong there: {folder}");
            }

            await links.DeleteFolderAsync(folder, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes the temporary files in a folder that is no entry, and before them the content directories they point at,
        /// if these are empty.
        /// </summary>
        /// <param name="folder">The folder, which is no link. A listing must accept its name.</param>
        /// <param name="passed">See <see cref="UvfDirectoryRemover.DeleteAsync"/>.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        public async Task DeleteTemporaryFilesAsync(string folder, ISet<string> passed, CancellationToken cancellationToken)
        {
            var found = await storage.ReadDirAsync(folder, readOnly: true, cancellationToken).ConfigureAwait(false);
            foreach (FileObject item in found.Where(item => !item.IsDirectory && UvfFolderFiles.IsTemporary(item.Filename)).ToArray())
            {
                string path = StoragePaths.Combine(folder, item.Filename);
                if (UvfFolderFiles.IsTemporaryOf(item.Filename, UvfFolderFiles.Directory)
                    && await inspector.TryReadMetadataAsync(path, item, cancellationToken).ConfigureAwait(false) is { } metadata)
                {
                    await DeleteRetiredContentAsync(metadata, passed, cancellationToken).ConfigureAwait(false);
                }

                await links.EnsureFileCanBeDeletedAsync(path, item, cancellationToken).ConfigureAwait(false);
                await storage.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The content directories that <see cref="DeleteTemporaryFilesAsync"/> would delete with the temporary files of a folder.
        /// </summary>
        /// <param name="folder">See there.</param>
        /// <param name="parents">Content directories that stay.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        public async Task<List<string>> FindRetiredContentAsync(string folder, string[] parents, CancellationToken cancellationToken)
        {
            var retired = new List<string>();
            var found = await storage.ReadDirAsync(folder, readOnly: true, cancellationToken).ConfigureAwait(false);
            foreach (FileObject item in found.Where(item => !item.IsDirectory && UvfFolderFiles.IsTemporaryOf(item.Filename, UvfFolderFiles.Directory)))
            {
                if (await inspector.TryReadMetadataAsync(StoragePaths.Combine(folder, item.Filename), item, cancellationToken).ConfigureAwait(false) is { } metadata
                    && !parents.Contains(resolver.ContentPath(metadata))
                    && await IsOwnAndEmptyAsync(metadata, cancellationToken).ConfigureAwait(false))
                {
                    retired.Add(resolver.ContentPath(metadata));
                }
            }

            return retired;
        }

        /// <summary>Deletes a folder that a listing does not accept, but not what a dir.uvf in it points at.</summary>
        /// <param name="folder">The folder, which is no link.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        public async Task DeleteRejectedFolderAsync(string folder, CancellationToken cancellationToken)
        {
            LogContentStays(folder, "Rejected");
            await links.DeleteFolderAsync(folder, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes the content directory of a directory that is empty and no longer part of the vault. Does not delete an
        /// entry: if another client has just created one, it stays where it is.
        /// </summary>
        public async Task DeleteContentAsync(DirectoryMetadata metadata, ISet<string> passed, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            FileObject[] found = await ReadContentAsync(content, cancellationToken).ConfigureAwait(false);
            Dictionary<string, FileObject> sidecars = reader.FindSidecars(found);
            foreach (FileObject item in found)
            {
                if (!item.IsDirectory)
                {
                    if (!IsOwnFile(item.Filename))
                    {
                        throw new IOException($"The content directory is not empty: {content}");
                    }

                    continue;
                }

                string path = StoragePaths.Combine(content, item.Filename);
                await (await IsEmptyLeftoverAsync(content, item, cancellationToken).ConfigureAwait(false)
                    ? await reader.IsNameAcceptedAsync(metadata, item, sidecars, cancellationToken).ConfigureAwait(false)
                        ? DeleteListedLeftoverAsync(path, passed, cancellationToken)
                        : DeleteRejectedFolderAsync(path, cancellationToken)
                    : throw new IOException($"The content directory is not empty: {content}")).ConfigureAwait(false);
            }

            if (await inspector.IsFolderAsync(content, cancellationToken).ConfigureAwait(false))
            {
                await links.DeleteFolderAsync(content, IsOwnFile, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Finishes the deletion of a directory whose dir.uvf has a temporary name. If it contains entries, it stays, and only
        /// the log tells where. Keeping the temporary file instead would block the name and the parent for good, and tell no
        /// more: the content directory has its own dir.uvf with the same ID.
        /// </summary>
        private async Task DeleteRetiredContentAsync(DirectoryMetadata metadata, ISet<string> passed, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            if (passed.Contains(content))
            {
                return;
            }

            if ((await inspector.IsFolderAsync(content, cancellationToken).ConfigureAwait(false)
                    && await links.HasLinkInContentPathAsync(content, cancellationToken).ConfigureAwait(false))
                || !await IsOwnAndEmptyAsync(metadata, cancellationToken).ConfigureAwait(false))
            {
                LogContentStays(content, "NotEmpty");
                return;
            }

            passed.Add(content);
            await DeleteContentAsync(metadata, passed, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>What is in a content directory; nothing if it is missing.</summary>
        /// <exception cref="IOException">It is, or is below, a link.</exception>
        public async Task<FileObject[]> ReadContentAsync(string content, CancellationToken cancellationToken)
        {
            if (!await inspector.IsFolderAsync(content, cancellationToken).ConfigureAwait(false))
            {
                return Array.Empty<FileObject>();
            }

            if (await links.HasLinkInContentPathAsync(content, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"The content directory is, or is below, a link of the file system and is not entered: {content}");
            }

            return (await storage.ReadDirAsync(content, readOnly: true, cancellationToken).ConfigureAwait(false)).ToArray();
        }

        private async Task<bool> IsEmptyLeftoverAsync(string content, FileObject folder, CancellationToken cancellationToken)
        {
            string path = StoragePaths.Combine(content, folder.Filename);
            return !await links.IsLinkAsync(path, folder, cancellationToken).ConfigureAwait(false)
                && (await storage.ReadDirAsync(path, readOnly: true, cancellationToken).ConfigureAwait(false))
                    .All(item => !item.IsDirectory && UvfFolderFiles.IsTemporary(item.Filename));
        }

        /// <summary>Whether a file in a content directory is no entry, but one that this library puts there.</summary>
        public bool IsOwnFile(string storedName)
            => storedName == UvfFolderFiles.Directory
                || UvfFolderFiles.IsTemporary(storedName)
                || (shortening.IsEnabled && NameShortening.IsSidecar(storedName));

        public static IOException MayBeInUse(string folder) => new(
            $"The folder {Path.GetFileName(folder)} may be a link to, or a copy of, an entry that is in use. "
                + "This storage cannot tell, so the folder must be checked and deleted there.");

        public void LogContentStays(string path, string reason) => logger?.LogWarning(
            "The content of a directory stays in the vault: {CiphertextName} ({Reason})", Path.GetFileName(path), reason);

        /// <summary>Whose content directory it is, according to the dir.uvf in it.</summary>
        private enum ContentOwner
        {
            Unknown,
            This,
            Other,
        }
    }
}
