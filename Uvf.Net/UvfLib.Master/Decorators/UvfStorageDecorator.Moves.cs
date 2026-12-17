using Microsoft.Extensions.Logging;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class UvfStorageDecorator
    {
        /// <summary>
        /// Moves or renames a file, directory or symlink. With <paramref name="overwrite"/>, a file replaces a file, a
        /// symlink a symlink, and a directory an empty directory.
        /// </summary>
        /// <remarks>
        /// If this fails, the source is still there and complete, or it is at the destination. What was to be replaced can be
        /// gone already: not every storage replaces in one step.
        /// </remarks>
        /// <exception cref="FileNotFoundException">The source does not exist.</exception>
        /// <exception cref="IOException">The destination is in use, or the storage failed.</exception>
        public override async Task MoveAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken = default)
        {
            try
            {
                if (IsRoot(sourceFilePath))
                {
                    throw new ArgumentException("Cannot move root directory or empty source path", nameof(sourceFilePath));
                }

                if (IsRoot(destinationFilePath))
                {
                    throw new ArgumentException("Cannot move to root directory or empty destination path", nameof(destinationFilePath));
                }

                await MoveEntryAsync(
                    UvfPath.Normalize(sourceFilePath), UvfPath.Normalize(destinationFilePath), overwrite, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not (ArgumentException or IOException or OperationCanceledException))
            {
                _logger?.LogError(ex, "Error moving UVF item");
                throw new IOException($"Failed to move '{sourceFilePath}' to '{destinationFilePath}': {ex.Message}", ex);
            }
        }

        private async Task MoveEntryAsync(string sourcePath, string targetPath, bool overwrite, CancellationToken cancellationToken)
        {
            using IDisposable entered = await _changes.EnterAsync(cancellationToken).ConfigureAwait(false);
            (UvfNode source, UvfEntry moved) = await FindSourceAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            if (moved.Kind != UvfEntryKind.File && UvfPath.IsBelow(targetPath, sourcePath))
            {
                throw new IOException($"Cannot move directory '{sourcePath}' into itself");
            }

            var passed = new HashSet<string>(StringComparer.Ordinal);
            (UvfNode target, UvfEntry existing) = await FindAsync(targetPath, cancellationToken, passed).ConfigureAwait(false);
            if (!existing.IsFree && !overwrite)
            {
                throw new IOException($"Destination already exists and overwrite is false: {targetPath}");
            }

            if (string.Equals(sourcePath, targetPath, StringComparison.Ordinal))
            {
                return;
            }

            _resolver.EnsureStorable(target);
            if (moved.Metadata is not null)
            {
                passed.Add(_resolver.ContentPath(moved.Metadata));
            }

            await EnsureNoLinksAsync(source, moved, target, existing, cancellationToken).ConfigureAwait(false);
            await ClearTargetAsync(target, existing, moved.Kind, passed, cancellationToken).ConfigureAwait(false);

            // In this order a node never lacks its name: target sidecar, node, source sidecar.
            await _longNames.WriteSidecarAsync(target, cancellationToken).ConfigureAwait(false);
            if (moved.Kind == UvfEntryKind.File)
            {
                if (!_shortening.IsLong(source.CiphertextName) && !_shortening.IsLong(target.CiphertextName))
                {
                    entered.Dispose(); // some storages copy the content, and there is no sidecar to protect
                }

                await _mover.MoveFileAsync(source.StoredPath, target.StoredPath, overwrite, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await MoveFolderAsync(source, moved, target, overwrite, cancellationToken).ConfigureAwait(false);
                await TidyUpAsync(() => _remover.DeleteFolderWithoutContentAsync(
                    source.StoredPath, UvfEntryKind.Leftover, passed, CancellationToken.None)).ConfigureAwait(false);
            }

            await DeleteSidecarAsync(source).ConfigureAwait(false);
        }

        /// <summary>The files of a folder are moved one by one; those behind a link of the file system stay where they are.</summary>
        private async Task EnsureNoLinksAsync(
            UvfNode source, UvfEntry moved, UvfNode target, UvfEntry existing, CancellationToken cancellationToken)
        {
            if (moved.Stored is { IsDirectory: true })
            {
                await _links.EnsureNoLinkedFolderAsync(source.StoredPath, cancellationToken).ConfigureAwait(false);
            }

            if (existing.Stored is { IsDirectory: true })
            {
                await _links.EnsureNoLinkedFolderAsync(target.StoredPath, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Moves the folder of a directory or symlink. If a storage that moves by copying fails to delete the source, the
        /// directory has two entries, and deleting one of them would delete the content of both. So the copy is removed.
        /// </summary>
        private async Task MoveFolderAsync(UvfNode source, UvfEntry moved, UvfNode target, bool overwrite, CancellationToken cancellationToken)
        {
            try
            {
                await _mover.MoveFolderAsync(source.StoredPath, target.StoredPath, overwrite, cancellationToken).ConfigureAwait(false);
            }
            catch when (moved.Metadata is not null)
            {
                await TidyUpAsync(() => DeleteCopyOfAsync(source, moved.Metadata, target)).ConfigureAwait(false);
                throw;
            }
        }

        private async Task DeleteCopyOfAsync(UvfNode source, DirectoryMetadata directory, UvfNode target)
        {
            string content = _resolver.ContentPath(directory);
            foreach (UvfNode node in new[] { source, target })
            {
                UvfEntry entry = await _inspector.FindAsync(node, CancellationToken.None).ConfigureAwait(false);
                if (entry.Metadata is null || _resolver.ContentPath(entry.Metadata) != content)
                {
                    return; // only one of them leads to the directory
                }
            }

            await _underlyingStorage.DeleteAsync(Path.Combine(target.StoredPath, UvfFolderFiles.Directory), CancellationToken.None).ConfigureAwait(false);
        }

        private async Task<(UvfNode Node, UvfEntry Entry)> FindSourceAsync(string path, CancellationToken cancellationToken)
        {
            try
            {
                (UvfNode node, UvfEntry entry) = await FindAsync(path, cancellationToken).ConfigureAwait(false);
                if (entry is { IsFree: false, Kind: not UvfEntryKind.Ambiguous })
                {
                    return (node, entry);
                }
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or InvalidNameException)
            {
                // Reported like any other missing source.
            }

            throw new FileNotFoundException($"Source not found: {path}");
        }

        /// <summary>
        /// Removes what the moved entry takes the place of, except a file or symlink: that one is replaced by the move. A
        /// directory must be empty, also of entries that a listing leaves out.
        /// </summary>
        private async Task ClearTargetAsync(
            UvfNode target, UvfEntry existing, UvfEntryKind moved, ISet<string> passed, CancellationToken cancellationToken)
        {
            switch (existing.Kind)
            {
                case UvfEntryKind.None:
                case UvfEntryKind.File or UvfEntryKind.Symlink when existing.Kind == moved:
                    return;
                case UvfEntryKind.Leftover:
                    await _leftovers.DeleteLeftoverAsync(target.StoredPath, passed, cancellationToken).ConfigureAwait(false);
                    return;
                case UvfEntryKind.Directory when moved is UvfEntryKind.Directory or UvfEntryKind.DamagedDirectory:
                    // Both have the same ID if a storage copies and then deletes, and was interrupted. Then the content stays.
                    bool isSameDirectory = passed.Contains(_resolver.ContentPath(existing.Metadata!));
                    if (!isSameDirectory && !await _leftovers.IsOwnAndEmptyAsync(existing.Metadata!, cancellationToken).ConfigureAwait(false))
                    {
                        throw new IOException("The destination directory is not empty, or its content directory belongs to another one.");
                    }

                    await _remover.DeleteEmptyAsync(target.StoredPath, existing.Metadata!, passed, cancellationToken).ConfigureAwait(false);
                    return;
                default:
                    throw new IOException($"Cannot replace the destination ({existing.Kind}) with the source ({moved}).");
            }
        }
    }
}
