using StorageLib.Abstractions;
using StorageLib.Utilities;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Deletes folders and files without following links of the file system (symbolic links, junctions). What a link points
    /// to does not belong to the vault, wherever the link came from.
    /// <para>
    /// <see cref="IStorage"/> knows no links, so what can be done depends on the connector. Local: a link to a folder is
    /// listed as a folder; the connector deletes a link as such and does not follow those inside a folder. SFTP: a listing
    /// shows a link as a file, but every other call, also the deletion, goes to the target, so a link is recognized but
    /// cannot be deleted. Memory: there are none. All others, e.g. rclone, may show the target in place of a link.
    /// </para>
    /// </summary>
    /// <param name="storage">The storage.</param>
    /// <param name="vaultBasePath">The folder of the vault in it. Links above it are part of the way to the vault and do not count.</param>
    internal sealed class StorageLinks(IStorage storage, string vaultBasePath)
    {
        private string? _resolvedBasePath;

        // The size that SFTP lists for a link is the length of its target, which is a path.
        private const long MaxLinkSize = 4096;

        // d/XX/YYYY
        private const int ContentPathDepth = 3;

        /// <summary>Whether a link is never mistaken for the folder it points to.</summary>
        public bool AreRecognized => IsLocal || IsSftp || storage.Type is EnumStorageType.Memory or EnumStorageType.WindowsMetaMemory;

        private bool IsLocal => storage.Type == EnumStorageType.Local;

        private bool IsSftp => storage.Type == EnumStorageType.SSH;

        /// <summary>Whether an entry of a listing is a link.</summary>
        /// <param name="path">Its path.</param>
        /// <param name="listed">The entry as it was listed.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        public async Task<bool> IsLinkAsync(string path, FileObject listed, CancellationToken cancellationToken)
        {
            if (IsLocal)
            {
                return IsLocalLink(path);
            }

            if (!IsSftp || listed.IsDirectory || listed.Size > MaxLinkSize)
            {
                return false;
            }

            // The listing describes the link itself, this call what it points to. A link is missed if its target is a file
            // that is exactly as long as the path in the link and was changed in the same second as the link.
            FileObject? target = await storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
            return target is null || target.IsDirectory || target.Size != listed.Size || target.LastModified != listed.LastModified;
        }

        /// <summary>Whether there is a link, and not a folder, at a path at which the storage reports a folder.</summary>
        public async Task<bool> IsLinkedFolderAsync(string path, CancellationToken cancellationToken)
        {
            if (!IsSftp)
            {
                return IsLocal && IsLocalLink(path);
            }

            string name = Path.GetFileName(path);
            var siblings = await storage.ReadDirAsync(StoragePaths.DirectoryOf(path)!, readOnly: true, cancellationToken).ConfigureAwait(false);
            FileObject? listed = siblings.FirstOrDefault(item => item.Filename == name);

            // The listed path has all links resolved, so it also tells about the folders between this one and the base.
            return listed is not { IsDirectory: true }
                || Normalize(listed.RealPath) != await ResolveBelowBaseAsync(path, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The path as a listing shows it if there is no link below the base.</summary>
        /// <exception cref="IOException">The storage does not tell where the base is.</exception>
        private async Task<string> ResolveBelowBaseAsync(string path, CancellationToken cancellationToken)
        {
            if (_resolvedBasePath is null)
            {
                var found = await storage.ReadDirAsync(vaultBasePath, readOnly: true, cancellationToken).ConfigureAwait(false);
                FileObject item = found.FirstOrDefault()
                    ?? throw new IOException($"The folder of the vault cannot be listed, so links cannot be recognized: {vaultBasePath}");
                _resolvedBasePath = Normalize(StoragePaths.DirectoryOf(item.RealPath)!);
            }

            return Normalize(_resolvedBasePath + "/" + Normalize(path)[Normalize(vaultBasePath).Length..]);
        }

        /// <summary>Whether a content directory that exists, or one of the folders above it up to "d", is a link.</summary>
        public async Task<bool> HasLinkInContentPathAsync(string contentPath, CancellationToken cancellationToken)
        {
            bool isLink = await IsLinkedFolderAsync(contentPath, cancellationToken).ConfigureAwait(false);
            string folder = contentPath;
            for (int i = 1; i < ContentPathDepth && !isLink; i++)
            {
                folder = StoragePaths.DirectoryOf(folder)!;

                // Servers that do not resolve links in a listed path describe the link itself here.
                isLink = IsSftp
                    ? await storage.TryGetFileInfoAsync(folder, cancellationToken).ConfigureAwait(false) is not { IsDirectory: true }
                    : await IsLinkedFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            }

            return isLink;
        }

        /// <exception cref="IOException">There is a link.</exception>
        public async Task EnsureNoLinkedFolderAsync(string path, CancellationToken cancellationToken)
        {
            if (await IsLinkedFolderAsync(path, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"An entry is a link of the file system: {path}");
            }
        }

        /// <summary>
        /// Checks that the storage means the same entry by a listed name. A backslash, e.g., is a separator for the
        /// connectors, so a deletion would hit something else, maybe behind a link.
        /// </summary>
        /// <exception cref="IOException">It does not.</exception>
        public static void EnsureAddressable(string folder, FileObject listed)
        {
            string path = StoragePaths.Combine(folder, listed.Filename);

            // MemoryStorage calls a file by its whole path.
            if (!PathHelper.NormalizePath(path).EndsWith('/' + listed.Filename.TrimStart('/'), StringComparison.Ordinal))
            {
                throw new IOException($"The storage cannot access an entry with this name: {path}");
            }
        }

        /// <summary>Deletes a link to a folder, but nothing in the folder.</summary>
        /// <exception cref="IOException">The storage cannot do that.</exception>
        public Task DeleteLinkedFolderAsync(string path, CancellationToken cancellationToken) => IsLocal
            ? storage.DeleteDirectoryAsync(path, cancellationToken)
            : throw new IOException($"This storage cannot delete a link without following it: {path}");

        /// <summary>Checks that deleting a listed file would not delete the target of a link instead.</summary>
        /// <exception cref="IOException">It would.</exception>
        public async Task EnsureFileCanBeDeletedAsync(string path, FileObject listed, CancellationToken cancellationToken)
        {
            if (!IsLocal && await IsLinkAsync(path, listed, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"This storage cannot delete a link without following it: {path}");
            }
        }

        /// <summary>
        /// Deletes a folder with everything in it. If links cannot be recognized, only files are deleted that this library
        /// may have written.
        /// </summary>
        /// <param name="folder">The folder, which is no link.</param>
        /// <param name="isOwnFile">Whether a file can be from this library, judged by its name.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">Something in the folder cannot be deleted safely.</exception>
        public async Task DeleteFolderAsync(string folder, Func<string, bool> isOwnFile, CancellationToken cancellationToken)
        {
            if (!IsLocal)
            {
                await DeleteContentAsync(folder, isOwnFile, cancellationToken).ConfigureAwait(false);
            }

            await storage.DeleteDirectoryAsync(folder, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Checks in advance that <see cref="DeleteFolderAsync"/> will not refuse to delete a folder.</summary>
        /// <param name="folder">The folder, which is no link.</param>
        /// <param name="isOwnFile">Whether a file can be from this library, judged by its name.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">Something in the folder cannot be deleted safely.</exception>
        public async Task EnsureFolderCanBeDeletedAsync(string folder, Func<string, bool> isOwnFile, CancellationToken cancellationToken)
        {
            if (AreRecognized && !IsSftp)
            {
                return;
            }

            foreach (FileObject item in await ReadDeletableAsync(folder, isOwnFile, cancellationToken).ConfigureAwait(false))
            {
                string path = StoragePaths.Combine(folder, item.Filename);
                await (item.IsDirectory
                    ? EnsureFolderCanBeDeletedAsync(path, isOwnFile, cancellationToken)
                    : EnsureFileCanBeDeletedAsync(path, item, cancellationToken)).ConfigureAwait(false);
            }
        }

        private async Task<FileObject[]> ReadDeletableAsync(string folder, Func<string, bool> isOwnFile, CancellationToken cancellationToken)
        {
            FileObject[] found = (await storage.ReadDirAsync(folder, readOnly: true, cancellationToken).ConfigureAwait(false)).ToArray();
            if (!AreRecognized && found.Any(item => item.IsDirectory || !isOwnFile(item.Filename)))
            {
                throw new IOException($"The folder contains something that does not belong there: {folder}");
            }

            Array.ForEach(found, item => EnsureAddressable(folder, item));
            return found;
        }

        private async Task DeleteContentAsync(string folder, Func<string, bool> isOwnFile, CancellationToken cancellationToken)
        {
            FileObject[] found = await ReadDeletableAsync(folder, isOwnFile, cancellationToken).ConfigureAwait(false);

            foreach (FileObject item in found)
            {
                string path = StoragePaths.Combine(folder, item.Filename);
                if (item.IsDirectory)
                {
                    await DeleteFolderAsync(path, isOwnFile, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await EnsureFileCanBeDeletedAsync(path, item, cancellationToken).ConfigureAwait(false);
                await storage.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }
        }

        private bool IsLocalLink(string path)
        {
            string realPath = Path.Combine(storage.BaseFolderOrContainer, PathHelper.NormalizePath(path).TrimStart('/'));
            return new DirectoryInfo(Path.TrimEndingDirectorySeparator(realPath)).LinkTarget is not null;
        }

        private static string Normalize(string path) => PathHelper.NormalizePath(path).Trim('/');
    }
}
