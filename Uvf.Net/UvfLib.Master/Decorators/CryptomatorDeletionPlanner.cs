using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Reads the whole tree of a Cryptomator v8 directory before it is deleted, and refuses before the first change if
    /// something in it can't be deleted safely.
    /// <para>
    /// A dir.c9r is followed only from a folder whose name the listing accepts, and never to a content directory that
    /// stays (one of the parents) or that was reached already: a dir.c9r also works where somebody copied it to, and would
    /// then lead to a directory that is in use elsewhere. Of every other folder only the folder goes. Links of the file
    /// system are never followed. Where the storage can't tell a link from its target, a rejected folder that may lead to
    /// something in use stops the deletion.
    /// </para>
    /// </summary>
    internal sealed class CryptomatorDeletionPlanner(IStorage storage, StorageLinks links, CryptomatorEntryInspector inspector, ILogger? logger)
    {
        /// <param name="folder">The folder with the directory's dir.c9r.</param>
        /// <param name="metadata">The ID in it.</param>
        /// <param name="parents">The content directories of the directories above, which stay.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">Something can't be deleted safely, or the storage failed.</exception>
        public async Task<CryptomatorDeletionPlan> CreateAsync(
            string folder, DirectoryMetadata metadata, IEnumerable<string> parents, CancellationToken cancellationToken)
        {
            var survey = new Survey(parents);
            CryptomatorEntry entry = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            CryptomatorDeletionPlan plan = await PlanDirectoryAsync(entry, metadata, survey, cancellationToken).ConfigureAwait(false);
            if (!links.AreRecognized)
            {
                foreach (string rejected in survey.Rejected)
                {
                    await EnsureNotInUseAsync(rejected, cancellationToken).ConfigureAwait(false);
                }
            }

            return plan;
        }

        private async Task<CryptomatorDeletionPlan> PlanDirectoryAsync(
            CryptomatorEntry entry, DirectoryMetadata metadata, Survey survey, CancellationToken cancellationToken)
        {
            string content = inspector.ContentPathOf(metadata);
            survey.Reached.Add(content);
            var plan = new CryptomatorDeletionPlan(entry.Folder, content);
            await PlanFolderAsync(entry, plan, survey, cancellationToken).ConfigureAwait(false);
            if (!await storage.DirectoryExistsAsync(content, cancellationToken).ConfigureAwait(false))
            {
                return plan;
            }

            if (await links.HasLinkInContentPathAsync(content, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"A content directory is a link of the file system, or lies behind one: {content}");
            }

            if (await inspector.BelongsToAnotherAsync(content, metadata, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException($"A content directory holds the ID of another directory: {content}");
            }

            foreach (FileObject item in await storage.ReadDirAsync(content, readOnly: true, cancellationToken).ConfigureAwait(false))
            {
                await PlanItemAsync(metadata, plan, item, survey, cancellationToken).ConfigureAwait(false);
            }

            return plan;
        }

        private async Task PlanItemAsync(
            DirectoryMetadata directory, CryptomatorDeletionPlan plan, FileObject item, Survey survey, CancellationToken cancellationToken)
        {
            StorageLinks.EnsureAddressable(plan.Content, item);
            string name = CryptomatorFolderFiles.NameOf(item);
            string path = StoragePaths.Combine(plan.Content, name);
            if (!item.IsDirectory)
            {
                if (name != CryptomatorFolderFiles.DirectoryIdBackup)
                {
                    plan.Files.Add((path, item));
                }

                return;
            }

            if (await links.IsLinkAsync(path, item, cancellationToken).ConfigureAwait(false))
            {
                plan.Links.Add(path);
                return;
            }

            if (!await inspector.IsAcceptedAsync(directory, path, cancellationToken).ConfigureAwait(false))
            {
                await links.EnsureFolderCanBeDeletedAsync(path, CryptomatorFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
                plan.Rejected.Add(path);
                survey.Rejected.Add(path);
                return;
            }

            CryptomatorEntry entry = await inspector.LookIntoFolderAsync(path, cancellationToken).ConfigureAwait(false);
            if (entry.Metadata is not null && survey.IsNew(inspector.ContentPathOf(entry.Metadata)))
            {
                plan.Directories.Add(await PlanDirectoryAsync(entry, entry.Metadata, survey, cancellationToken).ConfigureAwait(false));
                return;
            }

            if (entry.Metadata is not null)
            {
                logger?.LogWarning("A copied dir.c9r leads to a directory that is not deleted through it: {CiphertextName}", name);
            }

            await PlanFolderAsync(entry, plan, survey, cancellationToken).ConfigureAwait(false);
            plan.Folders.Add(path);
        }

        /// <summary>Checks that the folder of an entry can be deleted, and finds the content of interrupted deletions in it.</summary>
        private async Task PlanFolderAsync(CryptomatorEntry entry, CryptomatorDeletionPlan plan, Survey survey, CancellationToken cancellationToken)
        {
            await links.EnsureFolderCanBeDeletedAsync(entry.Folder, CryptomatorFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
            foreach (string retired in entry.Retired)
            {
                DirectoryMetadata? metadata = await inspector.TryReadDirectoryIdAsync(retired, cancellationToken).ConfigureAwait(false);
                string? content = metadata is null ? null : inspector.ContentPathOf(metadata);
                if (content is not null && survey.IsNew(content) && await IsRetiredContentAsync(content, metadata!, cancellationToken).ConfigureAwait(false))
                {
                    survey.Reached.Add(content);
                    plan.RetiredContents.Add(content);
                }
            }
        }

        /// <summary>
        /// Whether the content directory of a retired dir.c9r is still there, holding only its ID backup, which names no
        /// other directory.
        /// </summary>
        private async Task<bool> IsRetiredContentAsync(string content, DirectoryMetadata metadata, CancellationToken cancellationToken)
            => await storage.DirectoryExistsAsync(content, cancellationToken).ConfigureAwait(false)
                && !await links.HasLinkInContentPathAsync(content, cancellationToken).ConfigureAwait(false)
                && await inspector.HoldsOnlyIdBackupAsync(content, cancellationToken).ConfigureAwait(false)
                && !await inspector.BelongsToAnotherAsync(content, metadata, cancellationToken).ConfigureAwait(false);

        /// <summary>
        /// Where links can't be recognized, a rejected folder may be a link to the folder of an entry in use, and deleting
        /// the files in it would delete that entry. It may be deleted only if it leads to nothing that exists.
        /// </summary>
        /// <exception cref="IOException">It may be in use.</exception>
        private async Task EnsureNotInUseAsync(string folder, CancellationToken cancellationToken)
        {
            CryptomatorEntry entry = await inspector.LookIntoFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            bool isUnused = entry.Kind switch
            {
                CryptomatorEntryKind.Directory => !await storage.DirectoryExistsAsync(inspector.ContentPathOf(entry.Metadata!), cancellationToken).ConfigureAwait(false),
                _ => !entry.HoldsData,
            };
            if (!isUnused)
            {
                throw UvfLeftoverCleaner.MayBeInUse(folder);
            }
        }

        /// <param name="parents">The content directories that stay.</param>
        private sealed class Survey(IEnumerable<string> parents)
        {
            private readonly HashSet<string> _parents = new(parents, StringComparer.Ordinal);

            /// <summary>The content directories that are deleted.</summary>
            public HashSet<string> Reached { get; } = new(StringComparer.Ordinal);

            public List<string> Rejected { get; } = [];

            /// <summary>Whether a content directory neither stays nor was reached already.</summary>
            public bool IsNew(string content) => !_parents.Contains(content) && !Reached.Contains(content);
        }
    }
}
