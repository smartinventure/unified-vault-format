using StorageLib.Abstractions;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>Deletes the files in the content directory of a directory that is being deleted.</summary>
    internal sealed class UvfStoredFileRemover(StorageLinks links, UvfEntryInspector inspector, UnderlyingFiles files, ChangeLock changes)
    {
        /// <summary>A file that somebody has open may be moved at this moment, so it is reserved.</summary>
        public async Task DeleteFileAsync(string path, FileObject listed, CancellationToken cancellationToken)
        {
            using FileReservation reserved = await files.ReserveAsync([path], cancellationToken).ConfigureAwait(false);
            await DeleteUnusedFileAsync(path, listed, cancellationToken).ConfigureAwait(false);
        }

        private async Task DeleteUnusedFileAsync(string path, FileObject listed, CancellationToken cancellationToken)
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

        /// <summary>Somebody may have created a new node with the name meanwhile. Without its sidecar it would have no name.</summary>
        /// <param name="contentPath">The content directory.</param>
        /// <param name="node">The stored name of the node that the sidecar belongs to.</param>
        /// <param name="listed">The sidecar.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        public async Task DeleteSidecarAsync(string contentPath, string node, FileObject listed, CancellationToken cancellationToken)
        {
            using IDisposable entered = await changes.EnterAsync(cancellationToken).ConfigureAwait(false);
            if (!await inspector.ExistsAsync(StoragePaths.Combine(contentPath, node), cancellationToken).ConfigureAwait(false))
            {
                await DeleteUnusedFileAsync(StoragePaths.Combine(contentPath, listed.Filename), listed, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
