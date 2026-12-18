using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Renames nodes whose stored name no application writes that knows name shortening: conflicting copies of a sync
    /// service, and names that should have been shortened (file-name-shortening/README.md, "Sync Conflicts").
    /// </summary>
    internal sealed class SyncConflictResolver(
        StorageLinks links,
        UvfNodeResolver resolver,
        UvfEntryInspector inspector,
        ShortenedNameStore longNames,
        UvfNodeMover mover,
        UnderlyingFiles files,
        ChangeLock changes)
    {
        /// <summary>Writes the sidecar first, then renames the node. An existing node is never replaced.</summary>
        /// <param name="node">Where the node belongs.</param>
        /// <param name="found">The node as found in the same directory.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="FileBusyException">One of the files is being opened or written.</exception>
        /// <exception cref="IOException">There is another node already, or the storage failed.</exception>
        public async Task StoreAsCanonicalAsync(UvfNode node, FileObject found, CancellationToken cancellationToken)
        {
            await CallerContext.LeaveAsync();
            resolver.EnsureStorable(node);
            string source = StoragePaths.Combine(node.ParentContentPath, found.Filename);

            // The file has a name that cannot be opened, so no handle has content for it. Does not wait, as a listing must not depend on a file that hangs. The next one tries again.
            using FileReservation reserved = files.TryReserve([source, node.StoredPath])
                ?? throw new FileBusyException("The file is being read or written at the moment.");
            using (await changes.EnterAsync(cancellationToken).ConfigureAwait(false))
            {
                UvfEntry existing = await inspector.FindAsync(node, cancellationToken).ConfigureAwait(false);
                bool isFree = existing.Kind == UvfEntryKind.None || (existing.Kind == UvfEntryKind.Leftover && found.IsDirectory);
                if (!isFree)
                {
                    throw new IOException("There is already a node with this name.");
                }

                // The files of a folder are moved one by one; those behind a link belong to somebody else.
                if (await links.IsLinkAsync(source, found, cancellationToken).ConfigureAwait(false)
                    || (existing.Kind == UvfEntryKind.Leftover && await links.IsLinkedFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false)))
                {
                    throw new IOException("The entry is a link of the file system.");
                }

                await longNames.WriteSidecarAsync(node, cancellationToken).ConfigureAwait(false);
                if (found.IsDirectory)
                {
                    await mover.MoveFolderAsync(source, node.StoredPath, overwrite: false, cancellationToken).ConfigureAwait(false);
                    await links.DeleteFolderAsync(source, UvfFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await mover.MoveFileAsync(source, node.StoredPath, overwrite: false, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
