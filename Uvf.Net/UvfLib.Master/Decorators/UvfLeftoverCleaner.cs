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
                string path = Path.Combine(folder, item.Filename);
                if (UvfFolderFiles.IsTemporaryOf(item.Filename, UvfFolderFiles.Directory)
                    && await inspector.TryReadMetadataAsync(path, item, cancellationToken).ConfigureAwait(false) is { } metadata)
                {
                    await DeleteRetiredContentAsync(metadata, passed, cancellationToken).ConfigureAwait(false);
                }

                await links.EnsureFileCanBeDeletedAsync(path, item, cancellationToken).ConfigureAwait(false);
                await storage.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }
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

                string path = Path.Combine(content, item.Filename);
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
                || !await IsEmptyAsync(metadata, cancellationToken).ConfigureAwait(false))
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
            string path = Path.Combine(content, folder.Filename);
            return !await links.IsLinkAsync(path, folder, cancellationToken).ConfigureAwait(false)
                && (await storage.ReadDirAsync(path, readOnly: true, cancellationToken).ConfigureAwait(false))
                    .All(item => !item.IsDirectory && UvfFolderFiles.IsTemporary(item.Filename));
        }

        /// <summary>Whether a file in a content directory is no entry, but one that this library puts there.</summary>
        public bool IsOwnFile(string storedName)
            => storedName == UvfFolderFiles.Directory
                || UvfFolderFiles.IsTemporary(storedName)
                || (shortening.IsEnabled && NameShortening.IsSidecar(storedName));

        public void LogContentStays(string path, string reason) => logger?.LogWarning(
            "The content of a directory stays in the vault: {CiphertextName} ({Reason})", Path.GetFileName(path), reason);
    }
}
