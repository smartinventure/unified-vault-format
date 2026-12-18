using Microsoft.Extensions.Logging;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>
        /// Deletes a directory with everything below it, depth first (see <see cref="CryptomatorDirectoryRemover"/>). If
        /// the deletion fails, the directory still exists with fewer entries, or it is gone and only unused files are left;
        /// the call can be repeated. The target of a link of the file system stays, and so does the directory that a copied
        /// dir.c9r with a name the listing does not accept leads to.
        /// </summary>
        /// <exception cref="FileBusyException">A file below is being read or written at the moment; what is deleted stays deleted.</exception>
        public override async Task DeleteDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();

            try
            {
                directoryPath = CryptomatorPath.Normalize(directoryPath);
                EnsureNotRoot(directoryPath);
                using IDisposable entered = await _structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                CryptomatorStoredDirectory found = await FindStoredDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
                if (found.Metadata is null)
                {
                    // A deletion that was interrupted after the directory left the vault is finished.
                    if (!await _remover.TryFinishLeftoverAsync(found.Folder, found.Parents, cancellationToken).ConfigureAwait(false))
                    {
                        throw new DirectoryNotFoundException("There is no such directory.");
                    }

                    return;
                }

                if (await _links.IsLinkedFolderAsync(found.Folder, cancellationToken).ConfigureAwait(false))
                {
                    await _links.DeleteLinkedFolderAsync(found.Folder, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await _remover.DeleteAsync(found.Folder, found.Metadata, found.Parents, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not FileBusyException)
            {
                _logger?.LogError(ex, "Error deleting Cryptomator directory");
                throw new IOException($"Failed to delete directory '{directoryPath}': {ex.Message}", ex);
            }
        }

        /// <inheritdoc/>
        private protected override Task DeleteEmptyMoveDestinationAsync(string directoryPath, CancellationToken cancellationToken)
            => DeleteIfEmptyAsync(directoryPath, () => new DirectoryNotEmptyException(
                "The destination directory is not empty, also counting entries that a listing leaves out."), cancellationToken);

        /// <summary>
        /// Deletes a directory if its content directory holds nothing but the directory ID backup: everything else, also
        /// what a listing leaves out (names that don't decrypt, conflict copies), counts as content. The caller holds the
        /// change lock; the content directory is closed to new files for the check and the deletion.
        /// </summary>
        /// <exception cref="DirectoryNotFoundException">There is no such directory, or its content directory is missing.</exception>
        private async Task DeleteIfEmptyAsync(string directoryPath, Func<Exception> notEmpty, CancellationToken cancellationToken)
        {
            CryptomatorStoredDirectory found = await FindStoredDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
            if (found.Metadata is null)
            {
                await _remover.TryFinishLeftoverAsync(found.Folder, found.Parents, cancellationToken).ConfigureAwait(false);
                throw new DirectoryNotFoundException("There is no such directory.");
            }

            await _links.EnsureNoLinkedFolderAsync(found.Folder, cancellationToken).ConfigureAwait(false);
            string content = _inspector.ContentPathOf(found.Metadata);
            using IDisposable closed = _structure.Gates.CloseToRemoveEmpty(content);
            if (!await _underlyingStorage.DirectoryExistsAsync(content, cancellationToken).ConfigureAwait(false))
            {
                throw new DirectoryNotFoundException("There is no such directory."); // as the exists check says
            }

            if (!await _inspector.HoldsOnlyIdBackupAsync(content, cancellationToken).ConfigureAwait(false))
            {
                throw notEmpty();
            }

            // Before the first change: a retired directory whose folder cannot be deleted would be left half deleted.
            await _links.EnsureFolderCanBeDeletedAsync(found.Folder, CryptomatorFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
            await _remover.RetireAsync(found.Folder, content, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Finishes a deletion or move that was interrupted after the directory or file at a path left the vault, so that
        /// the name can be used again. Does nothing if there is no such leftover. The caller holds the change lock.
        /// </summary>
        /// <returns>Whether there was a leftover, which is gone now.</returns>
        /// <exception cref="IOException">The storage failed.</exception>
        private async Task<bool> ClearLeftoverAtAsync(string virtualPath, CancellationToken cancellationToken)
        {
            if (virtualPath == CryptomatorPath.Root)
            {
                return false;
            }

            CryptomatorStoredDirectory found;
            try
            {
                found = await FindStoredDirectoryAsync(virtualPath, cancellationToken).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException)
            {
                return false; // a directory on the way is missing; the caller reports that
            }

            return found.Metadata is null
                && await _remover.TryFinishLeftoverAsync(found.Folder, found.Parents, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// For a file that is created, moved or deleted at a path: finishes the interrupted deletion of a directory of the
        /// same name, whose folder would be in the way, or of a file with a long name. Costs one call to the storage if
        /// there is no folder. The caller has reserved nothing.
        /// </summary>
        /// <param name="virtualPath">The path of the file.</param>
        /// <param name="stored">Where it is stored: the .c9r file or the .c9s folder.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <returns>Whether there was a leftover, which is gone now.</returns>
        /// <exception cref="IOException">The storage failed.</exception>
        private async Task<bool> ClearLeftoverForFileAsync(string virtualPath, string stored, CancellationToken cancellationToken)
        {
            if (!await _underlyingStorage.DirectoryExistsAsync(stored, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            using IDisposable entered = await _structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
            return await ClearLeftoverAtAsync(CryptomatorPath.Normalize(virtualPath), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The folder of the entry at a path, the directory ID in its dir.c9r, and the content directories above.</summary>
        /// <exception cref="DirectoryNotFoundException">A directory on the way is missing.</exception>
        private async Task<CryptomatorStoredDirectory> FindStoredDirectoryAsync(string directoryPath, CancellationToken cancellationToken)
        {
            (string folder, List<string> parents) = await _cryptomatorTranslator.FindEntryAsync(directoryPath).ConfigureAwait(false);
            DirectoryMetadata? metadata = await _inspector.TryReadDirectoryIdAsync(
                StoragePaths.Combine(folder, CryptomatorFolderFiles.Directory), cancellationToken).ConfigureAwait(false);
            return new CryptomatorStoredDirectory(folder, metadata, parents);
        }

        private static void EnsureNotRoot(string directoryPath)
        {
            if (directoryPath == CryptomatorPath.Root)
            {
                throw new ArgumentException("Cannot delete the root directory", nameof(directoryPath));
            }
        }
    }
}
