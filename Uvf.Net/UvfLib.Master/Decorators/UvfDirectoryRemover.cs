using Microsoft.Extensions.Logging;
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
    /// </summary>
    internal sealed class UvfDirectoryRemover(
        IStorage storage,
        NameShortening shortening,
        UvfNodeResolver resolver,
        UvfEntryInspector inspector,
        UnderlyingFiles files,
        ChangeLock changes,
        ILogger? logger)
    {
        /// <summary>Deletes the folder of a directory and its content, but not its sidecar.</summary>
        /// <param name="folder">The folder with the directory's dir.uvf.</param>
        /// <param name="metadata">The content of that file.</param>
        /// <param name="passed">
        /// Content directories that must stay: those of the parents. Somebody may have copied the dir.uvf of one of them to
        /// here. Gets those that are deleted, so that a circle has an end.
        /// </param>
        /// <param name="cancellationToken">Stops the deletion as long as the directory itself is still there.</param>
        public async Task DeleteAsync(string folder, DirectoryMetadata metadata, ISet<string> passed, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            bool isContentOwned = passed.Add(content);
            if (isContentOwned)
            {
                await DeleteEntriesAsync(content, passed, cancellationToken).ConfigureAwait(false);
            }

            using (await changes.EnterAsync(cancellationToken).ConfigureAwait(false))
            {
                if (isContentOwned && !await IsEmptyAsync(metadata, cancellationToken).ConfigureAwait(false))
                {
                    throw new IOException("Something was created in the directory while it was deleted.");
                }

                await DeleteEmptyAsync(folder, isContentOwned ? content : null, passed, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Deletes a directory for which <see cref="IsEmptyAsync"/> is true. The caller has the change lock.</summary>
        public Task DeleteEmptyAsync(string folder, DirectoryMetadata metadata, ISet<string> passed, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            return DeleteEmptyAsync(folder, passed.Add(content) ? content : null, passed, cancellationToken);
        }

        /// <summary>
        /// Whether nothing would be lost with the directory. Entries that a listing leaves out count, but not what
        /// interrupted operations left behind.
        /// </summary>
        public async Task<bool> IsEmptyAsync(DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string content = resolver.ContentPath(metadata);
            foreach (FileObject item in await ReadContentAsync(content, cancellationToken).ConfigureAwait(false))
            {
                bool isEntry = item.IsDirectory
                    ? !await IsEmptyLeftoverAsync(Path.Combine(content, item.Filename), cancellationToken).ConfigureAwait(false)
                    : item.Filename != UvfFolderFiles.Directory && !UvfFolderFiles.IsTemporary(item.Filename) && !IsSidecar(item);
                if (isEntry)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Deletes the folder that an interrupted operation left under a name, and finishes the deletion of a directory.
        /// </summary>
        /// <exception cref="IOException">The folder holds something that this library did not put there.</exception>
        public async Task DeleteLeftoverAsync(string folder, ISet<string> passed, CancellationToken cancellationToken)
        {
            await DeleteTemporaryFilesAsync(folder, passed, cancellationToken).ConfigureAwait(false);
            if (!await IsEmptyLeftoverAsync(folder, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"The folder contains files that do not belong there: {folder}");
            }

            await StorageDirectory.DeleteTreeAsync(storage, folder, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes the temporary files in a folder that is no entry, and before them the content directories they point at,
        /// if these are empty.
        /// </summary>
        public async Task DeleteTemporaryFilesAsync(string folder, ISet<string> passed, CancellationToken cancellationToken)
        {
            var found = await storage.ReadDirAsync(folder, readOnly: true, cancellationToken).ConfigureAwait(false);
            foreach (FileObject item in found.Where(item => !item.IsDirectory && UvfFolderFiles.IsTemporary(item.Filename)).ToArray())
            {
                string path = Path.Combine(folder, item.Filename);
                DirectoryMetadata? metadata = UvfFolderFiles.IsTemporaryOf(item.Filename, UvfFolderFiles.Directory)
                    ? await inspector.TryReadMetadataAsync(path, item, cancellationToken).ConfigureAwait(false)
                    : null;
                if (metadata is not null
                    && await IsEmptyAsync(metadata, cancellationToken).ConfigureAwait(false)
                    && passed.Add(resolver.ContentPath(metadata)))
                {
                    await DeleteContentAsync(resolver.ContentPath(metadata), passed, cancellationToken).ConfigureAwait(false);
                }

                await storage.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task DeleteEmptyAsync(string folder, string? content, ISet<string> passed, CancellationToken cancellationToken)
        {
            string dirFile = Path.Combine(folder, UvfFolderFiles.Directory);
            string retired = Path.Combine(folder, UvfFolderFiles.NewTemporaryName(UvfFolderFiles.Directory));
            await storage.MoveAsync(dirFile, retired, overwrite: false, cancellationToken).ConfigureAwait(false);

            // The directory is gone; stopping now would only leave garbage.
            if (content is not null)
            {
                await DeleteContentAsync(content, passed, CancellationToken.None).ConfigureAwait(false);
            }

            await StorageDirectory.DeleteTreeAsync(storage, folder, CancellationToken.None).ConfigureAwait(false);
        }

        private async Task DeleteEntriesAsync(string content, ISet<string> passed, CancellationToken cancellationToken)
        {
            FileObject[] found = await ReadContentAsync(content, cancellationToken).ConfigureAwait(false);

            // Sidecars after the nodes they belong to, so that what is left keeps its name.
            foreach (FileObject item in found.Where(item => item.Filename != UvfFolderFiles.Directory).OrderBy(IsSidecar))
            {
                string path = Path.Combine(content, item.Filename);
                await (item.IsDirectory
                    ? DeleteFolderAsync(path, passed, cancellationToken)
                    : DeleteFileAsync(path, cancellationToken)).ConfigureAwait(false);
            }
        }

        private async Task DeleteFolderAsync(string folder, ISet<string> passed, CancellationToken cancellationToken)
        {
            UvfEntry entry = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            if (entry.Metadata is not null)
            {
                await DeleteAsync(folder, entry.Metadata, passed, cancellationToken).ConfigureAwait(false);
                return;
            }

            await DeleteFolderWithoutContentAsync(folder, entry.Kind, passed, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Deletes the folder of anything but a directory that can be entered.</summary>
        public async Task DeleteFolderWithoutContentAsync(
            string folder, UvfEntryKind kind, ISet<string> passed, CancellationToken cancellationToken)
        {
            if (kind is UvfEntryKind.DamagedDirectory or UvfEntryKind.Ambiguous)
            {
                logger?.LogWarning(
                    "Deleting a directory whose content cannot be found; it stays in the vault: {CiphertextName} ({Kind})",
                    Path.GetFileName(folder),
                    kind);
            }

            await DeleteTemporaryFilesAsync(folder, passed, cancellationToken).ConfigureAwait(false);
            await StorageDirectory.DeleteTreeAsync(storage, folder, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes the content directory of a directory that is empty and no longer part of the vault. Does not delete an
        /// entry: if another client has just created one, it stays where it is.
        /// </summary>
        private async Task DeleteContentAsync(string content, ISet<string> passed, CancellationToken cancellationToken)
        {
            foreach (FileObject item in await ReadContentAsync(content, cancellationToken).ConfigureAwait(false))
            {
                string path = Path.Combine(content, item.Filename);
                if (item.IsDirectory)
                {
                    await DeleteLeftoverAsync(path, passed, cancellationToken).ConfigureAwait(false);
                }
                else if (item.Filename != UvfFolderFiles.Directory && !UvfFolderFiles.IsTemporary(item.Filename) && !IsSidecar(item))
                {
                    throw new IOException($"The content directory is not empty: {content}");
                }
            }

            if (await inspector.IsFolderAsync(content, cancellationToken).ConfigureAwait(false))
            {
                await StorageDirectory.DeleteTreeAsync(storage, content, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task DeleteFileAsync(string path, CancellationToken cancellationToken)
        {
            try
            {
                await files.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                // Somebody else deleted it.
            }
        }

        private async Task<FileObject[]> ReadContentAsync(string content, CancellationToken cancellationToken)
            => await inspector.IsFolderAsync(content, cancellationToken).ConfigureAwait(false)
                ? (await storage.ReadDirAsync(content, readOnly: true, cancellationToken).ConfigureAwait(false)).ToArray()
                : Array.Empty<FileObject>();

        private async Task<bool> IsEmptyLeftoverAsync(string folder, CancellationToken cancellationToken)
        {
            var found = await storage.ReadDirAsync(folder, readOnly: true, cancellationToken).ConfigureAwait(false);
            return found.All(item => !item.IsDirectory && UvfFolderFiles.IsTemporary(item.Filename));
        }

        private bool IsSidecar(FileObject item) => shortening.IsEnabled && NameShortening.IsSidecar(item.Filename);
    }
}
