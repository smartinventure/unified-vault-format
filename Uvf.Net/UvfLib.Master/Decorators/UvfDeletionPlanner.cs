using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Looks at a whole directory tree before it is deleted, on storages that show the target in place of a link. There, a
    /// folder that a listing does not accept can be a link to the folder of an entry that is in use, and deleting the files
    /// in it would delete that entry. If this cannot be ruled out, nothing is deleted.
    /// </summary>
    internal sealed class UvfDeletionPlanner(
        IStorage storage,
        StorageLinks links,
        UvfNodeResolver resolver,
        UvfEntryInspector inspector,
        UvfDirectoryReader reader,
        UvfLeftoverCleaner leftovers)
    {
        /// <param name="folder">The folder with the directory's dir.uvf.</param>
        /// <param name="metadata">The content of that file.</param>
        /// <param name="passed">The content directories of the parents, which stay.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">Something cannot be deleted safely.</exception>
        public async Task<UvfDeletionPlan> CreateAsync(
            string folder, DirectoryMetadata metadata, IEnumerable<string> passed, CancellationToken cancellationToken)
        {
            var survey = new Survey();
            await LookIntoDirectoryAsync(folder, metadata, passed.ToArray(), survey, cancellationToken).ConfigureAwait(false);
            foreach ((string path, string[] parents) in survey.Rejected)
            {
                await EnsureNotInUseAsync(path, parents, survey, cancellationToken).ConfigureAwait(false);
            }

            return new UvfDeletionPlan(
                survey.Directories, survey.Retired, survey.Rejected.Select(item => item.Path).ToHashSet(StringComparer.Ordinal));
        }

        private async Task LookIntoDirectoryAsync(
            string folder, DirectoryMetadata metadata, string[] parents, Survey survey, CancellationToken cancellationToken)
        {
            await links.EnsureFolderCanBeDeletedAsync(folder, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
            string content = resolver.ContentPath(metadata);
            if (parents.Contains(content) || !survey.Directories.TryAdd(content, (folder, metadata)))
            {
                return; // the dir.uvf of a directory that stays or was seen already; its content is not deleted through this one
            }

            FileObject[] found = await leftovers.ReadContentAsync(content, cancellationToken).ConfigureAwait(false);
            await leftovers.EnsureContentBelongsToAsync(metadata, found, cancellationToken).ConfigureAwait(false);
            string[] path = parents.Append(content).ToArray();
            Dictionary<string, FileObject> sidecars = reader.FindSidecars(found);
            foreach (FileObject item in found.Where(item => item.IsDirectory))
            {
                string entryFolder = StoragePaths.Combine(content, item.Filename);
                if (!await reader.IsNameAcceptedAsync(metadata, item, sidecars, cancellationToken).ConfigureAwait(false))
                {
                    survey.Rejected.Add((entryFolder, path));
                    continue;
                }

                UvfEntry entry = await inspector.LookIntoFolderAsync(entryFolder, cancellationToken).ConfigureAwait(false);
                if (entry.Metadata is not null)
                {
                    await LookIntoDirectoryAsync(entryFolder, entry.Metadata, path, survey, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await links.EnsureFolderCanBeDeletedAsync(entryFolder, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
                if (entry.Kind == UvfEntryKind.Symlink)
                {
                    survey.Symlinks.Add(entryFolder);
                }

                if (entry.Kind == UvfEntryKind.Leftover)
                {
                    foreach (string retired in await leftovers.FindRetiredContentAsync(entryFolder, path, cancellationToken).ConfigureAwait(false))
                    {
                        survey.Retired.TryAdd(retired, entryFolder);
                    }
                }
            }
        }

        /// <summary>
        /// A rejected folder may be deleted if it leads nowhere, or to something that is deleted anyway, but not to one of the
        /// directories it is in: their dir.uvf is still needed then.
        /// </summary>
        private async Task EnsureNotInUseAsync(string folder, string[] parents, Survey survey, CancellationToken cancellationToken)
        {
            await links.EnsureFolderCanBeDeletedAsync(folder, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
            UvfEntry entry = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            bool isUnused = entry.Kind switch
            {
                UvfEntryKind.Leftover => true,
                UvfEntryKind.Symlink => await IsCopyOfAnyAsync(folder, survey.Symlinks, cancellationToken).ConfigureAwait(false),
                UvfEntryKind.Directory => resolver.ContentPath(entry.Metadata!) is var content
                    && (((survey.Directories.ContainsKey(content) || survey.Retired.ContainsKey(content)) && !parents.Contains(content))
                        || !await inspector.ExistsAsync(content, cancellationToken).ConfigureAwait(false)),
                _ => false,
            };
            if (!isUnused)
            {
                throw UvfLeftoverCleaner.MayBeInUse(folder);
            }
        }

        /// <summary>Each symlink.uvf is encrypted with random values, so the same bytes mean that one was copied.</summary>
        private async Task<bool> IsCopyOfAnyAsync(string folder, List<string> symlinks, CancellationToken cancellationToken)
        {
            byte[]? copy = await TryReadSymlinkAsync(folder, cancellationToken).ConfigureAwait(false);
            foreach (string symlink in symlinks)
            {
                if (copy is not null && await TryReadSymlinkAsync(symlink, cancellationToken).ConfigureAwait(false) is { } original
                    && copy.AsSpan().SequenceEqual(original))
                {
                    return true;
                }
            }

            return false;
        }

        private async Task<byte[]?> TryReadSymlinkAsync(string folder, CancellationToken cancellationToken)
        {
            string file = StoragePaths.Combine(folder, UvfFolderFiles.Symlink);
            FileObject? info = await storage.TryGetFileInfoAsync(file, cancellationToken).ConfigureAwait(false);
            return info is { IsDirectory: false } && info.Size > 0 && info.Size <= UvfFolderFiles.MaxSize
                ? await StorageFileContent.ReadAsync(storage, file, info.Size, cancellationToken).ConfigureAwait(false)
                : null;
        }

        private sealed class Survey
        {
            public Dictionary<string, (string Folder, DirectoryMetadata Metadata)> Directories { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, string> Retired { get; } = new(StringComparer.Ordinal);

            public List<(string Path, string[] Parents)> Rejected { get; } = new();

            public List<string> Symlinks { get; } = new();
        }
    }
}
