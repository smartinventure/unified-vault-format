using Microsoft.Extensions.Logging;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class UvfStorageDecorator
    {
        /// <summary>
        /// Deletes a directory only if its content directory holds nothing but its dir.uvf and that file's temporary files:
        /// entries that a listing leaves out (name-shortening sidecars with or without their node, conflict copies of them,
        /// rejected names, folders of any kind) count as content. The check and the deletion
        /// happen under the change lock with the directory closed to new files, so a file that is being created in it at
        /// the same moment either stops the deletion or is not created.
        /// </summary>
        /// <exception cref="DirectoryNotEmptyException">It is not empty. Nothing was deleted.</exception>
        /// <exception cref="DirectoryNotFoundException">There is no such directory.</exception>
        /// <exception cref="ArgumentException">The path is the root.</exception>
        /// <exception cref="IOException">
        /// What is there can't be checked (a link of the file system, a damaged or ambiguous directory), or the storage
        /// failed.
        /// </exception>
        public override async Task DeleteEmptyDirectoryAsync(string path, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            if (IsRoot(path))
            {
                throw new ArgumentException("Cannot delete the root directory", nameof(path));
            }

            try
            {
                using IDisposable entered = await _changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                var passed = new HashSet<string>(StringComparer.Ordinal);
                (UvfNode node, UvfEntry entry) = await FindAsync(path, cancellationToken, passed).ConfigureAwait(false);
                await EnsureCheckableDirectoryAsync(node, entry, cancellationToken).ConfigureAwait(false);
                string content = _resolver.ContentPath(entry.Metadata!);
                _structure.Claims.EnsureFree(content);
                using IDisposable closed = _structure.Gates.CloseToRemoveEmpty(content);
                if (!await _leftovers.HoldsOnlyDirectoryFileAsync(entry.Metadata!, cancellationToken).ConfigureAwait(false))
                {
                    throw new DirectoryNotEmptyException("The directory is not empty, also counting entries that a listing leaves out.");
                }

                await _remover.DeleteEmptyAsync(node.StoredPath, entry.Metadata!, passed, cancellationToken).ConfigureAwait(false);
                await DeleteSidecarAsync(node).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not (DirectoryNotEmptyException or DirectoryNotFoundException or OperationCanceledException))
            {
                _logger?.LogError(ex, "Error deleting empty UVF directory");
                throw new IOException($"Failed to delete directory '{path}': {ex.Message}", ex);
            }
        }

        private async Task EnsureCheckableDirectoryAsync(UvfNode node, UvfEntry entry, CancellationToken cancellationToken)
        {
            switch (entry.Kind)
            {
                case UvfEntryKind.Directory:
                    if (await _links.IsLinkedFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false))
                    {
                        throw new IOException("The directory is a link of the file system; whether it is empty can't be checked.");
                    }

                    return;
                case UvfEntryKind.DamagedDirectory or UvfEntryKind.Ambiguous:
                    throw new IOException($"Whether the directory is empty can't be checked ({entry.Kind}).");
                default:
                    throw new DirectoryNotFoundException("There is no such directory.");
            }
        }
    }
}
