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
            await CallerContext.LeaveAsync();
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
            while (true)
            {
                long version = _changes.Version;
                UvfMove move = await ResolveMoveAsync(sourcePath, targetPath, cancellationToken).ConfigureAwait(false);

                // Nobody writes, opens or creates one of the files until the move has ended.
                using FileReservation reserved = await _underlyingFiles.ReserveAsync(
                    [move.Source.StoredPath, move.Target.StoredPath], cancellationToken).ConfigureAwait(false);
                await _underlyingFiles.SaveBeforeMoveAsync(move.Source.StoredPath, cancellationToken).ConfigureAwait(false);
                using IDisposable entered = await _changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                if (_changes.Version != version)
                {
                    UvfMove now = await ResolveMoveAsync(sourcePath, targetPath, cancellationToken).ConfigureAwait(false);
                    if (!now.HasSamePlaces(move))
                    {
                        continue; // a parent directory was replaced by another one meanwhile
                    }
                }

                await MoveNodeAsync(move, overwrite, entered, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        private async Task<UvfMove> ResolveMoveAsync(string sourcePath, string targetPath, CancellationToken cancellationToken)
        {
            UvfNode source = await ResolveSourceAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            try
            {
                var passed = new HashSet<string>(StringComparer.Ordinal);
                UvfNode target = await _resolver.ResolveAsync(targetPath, cancellationToken, passed).ConfigureAwait(false);
                return new UvfMove(sourcePath, source, targetPath, target, passed);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or InvalidNameException)
            {
                await FindSourceAsync(sourcePath, source, cancellationToken).ConfigureAwait(false); // a missing source is reported first
                throw;
            }
        }

        /// <summary>Moves what is stored at the source. Both files are reserved, and the caller has the change lock.</summary>
        private async Task MoveNodeAsync(UvfMove move, bool overwrite, IDisposable entered, CancellationToken cancellationToken)
        {
            (string sourcePath, UvfNode source, string targetPath, UvfNode target, ISet<string> passed) = move;
            UvfEntry moved = await FindSourceAsync(sourcePath, source, cancellationToken).ConfigureAwait(false);
            if (moved.Kind != UvfEntryKind.File && UvfPath.IsBelow(targetPath, sourcePath))
            {
                throw new IOException($"Cannot move directory '{sourcePath}' into itself");
            }

            UvfEntry existing = await _inspector.FindAsync(target, cancellationToken).ConfigureAwait(false);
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
                _structure.Claims.EnsureFree(_resolver.ContentPath(moved.Metadata));
                passed.Add(_resolver.ContentPath(moved.Metadata));
            }

            await EnsureNoLinksAsync(source, moved, target, existing, cancellationToken).ConfigureAwait(false);
            await ClearTargetAsync(target, existing, moved.Kind, passed, cancellationToken).ConfigureAwait(false);

            // The change lock may be released before the file is at its target.
            using IDisposable entry = _structure.Gates.EnterToCreate(target.ParentContentPath);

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

            await _underlyingStorage.DeleteAsync(StoragePaths.Combine(target.StoredPath, UvfFolderFiles.Directory), CancellationToken.None).ConfigureAwait(false);
        }

        private async Task<UvfEntry> FindSourceAsync(string path, UvfNode node, CancellationToken cancellationToken)
        {
            UvfEntry entry = await _inspector.FindAsync(node, cancellationToken).ConfigureAwait(false);
            return entry is { IsFree: false, Kind: not UvfEntryKind.Ambiguous }
                ? entry
                : throw new FileNotFoundException($"Source not found: {path}");
        }

        private async Task<UvfNode> ResolveSourceAsync(string path, CancellationToken cancellationToken)
        {
            try
            {
                return await _resolver.ResolveAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or InvalidNameException)
            {
                throw new FileNotFoundException($"Source not found: {path}"); // like any other missing source
            }
        }

        /// <summary>
        /// Removes what the moved entry takes the place of, except a file or symlink: that one is replaced by the move. A
        /// directory must be empty, also of entries that a listing leaves out, such as sync copies of name sidecars (see
        /// <see cref="UvfLeftoverCleaner.HoldsNothingToLoseAsync"/>).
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
                    string content = _resolver.ContentPath(existing.Metadata!);
                    _structure.Claims.EnsureFree(content);
                    bool isSameDirectory = passed.Contains(content);
                    using (IDisposable? closed = isSameDirectory ? null : _structure.Gates.CloseToRemoveEmpty(content))
                    {
                        if (!isSameDirectory && !await _leftovers.HoldsNothingToLoseAsync(existing.Metadata!, cancellationToken).ConfigureAwait(false))
                        {
                            throw new DirectoryNotEmptyException("The destination directory is not empty, or its content directory belongs to another one.");
                        }

                        await _remover.DeleteEmptyAsync(target.StoredPath, existing.Metadata!, passed, cancellationToken).ConfigureAwait(false);
                    }

                    return;
                default:
                    throw new IOException($"Cannot replace the destination ({existing.Kind}) with the source ({moved}).");
            }
        }
    }
}
