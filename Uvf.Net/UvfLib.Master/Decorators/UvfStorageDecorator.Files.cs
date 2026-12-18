using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class UvfStorageDecorator
    {
        /// <summary>Whether there is a file. Directories and symlinks are none.</summary>
        /// <exception cref="IOException">The storage failed, so it is unknown.</exception>
        public override Task<bool> FileExistsAsync(string filePath, CancellationToken cancellationToken = default)
            => IsKnownAsync(filePath, UvfEntryKind.File, cancellationToken);

        /// <summary>Deletes a file or a symlink.</summary>
        /// <exception cref="FileNotFoundException">There is neither.</exception>
        public override async Task DeleteAsync(string filePath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            try
            {
                if (IsRoot(filePath))
                {
                    throw new ArgumentException("Cannot delete root directory or empty path", nameof(filePath));
                }

                (UvfNode node, UvfEntry entry) = await FindAsync(filePath, cancellationToken).ConfigureAwait(false);
                if (entry.Kind is not (UvfEntryKind.File or UvfEntryKind.Symlink))
                {
                    throw new FileNotFoundException($"File not found: {filePath}");
                }

                if (entry.Kind == UvfEntryKind.File && !_shortening.IsLong(node.CiphertextName))
                {
                    using FileReservation reserved = await _underlyingFiles.ReserveAsync([node.StoredPath], cancellationToken).ConfigureAwait(false);
                    await _underlyingFiles.DeleteAsync(node.StoredPath, cancellationToken).ConfigureAwait(false);
                    return;
                }

                using (await _underlyingFiles.ReserveAsync([node.StoredPath], cancellationToken).ConfigureAwait(false))
                using (await _changes.EnterAsync(cancellationToken).ConfigureAwait(false))
                {
                    await DeleteNodeAsync(node, entry.Kind, cancellationToken).ConfigureAwait(false);
                    await DeleteSidecarAsync(node).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not (FileNotFoundException or ArgumentException or OperationCanceledException))
            {
                _logger?.LogError(ex, "Error deleting UVF file");
                throw new IOException($"Failed to delete file '{filePath}': {ex.Message}", ex);
            }
        }

        /// <summary>What is known about a file, directory or symlink; null if there is none.</summary>
        /// <exception cref="IOException">The storage failed, so it is unknown.</exception>
        public override async Task<FileObject?> TryGetFileInfoAsync(string filePath, CancellationToken cancellationToken = default)
        {
            try
            {
                string path = UvfPath.Normalize(filePath);
                if (path == UvfPath.Root)
                {
                    return CreateFileObject(path, UvfEntryKind.Directory, stored: null);
                }

                UvfEntry entry = (await FindAsync(path, cancellationToken).ConfigureAwait(false)).Entry;
                return entry.Kind switch
                {
                    UvfEntryKind.File or UvfEntryKind.Symlink or UvfEntryKind.DamagedDirectory => CreateFileObject(path, entry.Kind, entry.Stored),
                    UvfEntryKind.Directory when await HasContentAsync(entry, cancellationToken).ConfigureAwait(false)
                        => CreateFileObject(path, entry.Kind, entry.Stored),
                    _ => null,
                };
            }
            // A missing parent directory is still "not found", which a FUSE caller must map to ENOENT, not EIO. So is a
            // name that no entry can have.
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidNameException)
            {
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "Error getting UVF file info");
                throw new IOException($"Failed to get file info for '{filePath}': {ex.Message}", ex);
            }
        }

        /// <inheritdoc/>
        private protected override async Task<string> GetStoredEntryPathAsync(string virtualPath, CancellationToken cancellationToken)
        {
            if (IsRoot(virtualPath))
            {
                return _resolver.ContentPath(_vault.GetRootDirectoryMetadata());
            }

            (UvfNode node, UvfEntry entry) = await FindAsync(virtualPath, cancellationToken).ConfigureAwait(false);
            return entry.IsFree ? throw new FileNotFoundException($"Not found: {virtualPath}") : node.StoredPath;
        }

        /// <inheritdoc/>
        private protected override async Task<string> GetStoredPathAsync(string virtualPath, CancellationToken cancellationToken)
        {
            UvfNode node = await _resolver.ResolveAsync(virtualPath, cancellationToken).ConfigureAwait(false);
            _resolver.EnsureStorable(node);
            return node.StoredPath;
        }

        /// <summary>
        /// Writes the sidecar of a long name and removes the folder of an interrupted operation. For a new file with a long
        /// name, the change lock is kept, as no other change may delete the sidecar until the file exists.
        /// </summary>
        private protected override async Task<StoredFileTarget> PrepareFileCreationAsync(string virtualPath, CancellationToken cancellationToken)
        {
            UvfNode? node = null;
            var passed = new HashSet<string>(StringComparer.Ordinal);
            StoredFileTarget target = await ReserveNewFileAsync(async () =>
            {
                passed.Clear();
                node = await _resolver.ResolveAsync(virtualPath, cancellationToken, passed).ConfigureAwait(false);
                _resolver.EnsureStorable(node);
                return node.StoredPath;
            }, cancellationToken).ConfigureAwait(false);
            return await PrepareNodeAsync(node!, passed, target, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Disposes the target if this fails.</summary>
        private async Task<StoredFileTarget> PrepareNodeAsync(UvfNode node, ISet<string> passed, StoredFileTarget target, CancellationToken cancellationToken)
        {
            try
            {
                if (!_shortening.IsLong(node.CiphertextName)
                    && !await _inspector.IsFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false))
                {
                    return target;
                }

                await PrepareNameAsync(node, passed, target, cancellationToken).ConfigureAwait(false);
                return target;
            }
            catch
            {
                target.Dispose();
                throw;
            }
        }

        /// <summary>
        /// The target takes the change lock only if opening the file cannot wait any more. For a file that exists or is still
        /// open, it waits for readers and saves content. That needs no lock: nobody deletes the sidecar of an existing file,
        /// and the file itself is reserved.
        /// </summary>
        private async Task PrepareNameAsync(UvfNode node, ISet<string> passed, StoredFileTarget target, CancellationToken cancellationToken)
        {
            IDisposable change = await _changes.EnterAsync(cancellationToken).ConfigureAwait(false);
            bool isHeld = false;
            try
            {
                UvfEntry existing = await _inspector.FindAsync(node, cancellationToken).ConfigureAwait(false);
                if (existing.Kind == UvfEntryKind.Leftover)
                {
                    await _leftovers.DeleteLeftoverAsync(node.StoredPath, passed, cancellationToken).ConfigureAwait(false);
                }
                else if (existing.Kind is not (UvfEntryKind.None or UvfEntryKind.File))
                {
                    throw new IOException($"The name is already in use ({existing.Kind}).");
                }

                await _longNames.WriteSidecarAsync(node, cancellationToken).ConfigureAwait(false);
                if (existing.Kind != UvfEntryKind.File && !target.File.Content.HasHandles)
                {
                    target.Hold(change);
                    isHeld = true;
                }
            }
            finally
            {
                if (!isHeld)
                {
                    change.Dispose();
                }
            }
        }

        /// <inheritdoc/>
        private protected override void EnsureCanBeCreated(string virtualPath) => _resolver.EnsureStorable(virtualPath);

        /// <inheritdoc/>
        protected override Task<bool> StoredFileExistsAsync(string physicalPath, CancellationToken cancellationToken)
            => _inspector.IsFileAsync(physicalPath, cancellationToken);

        /// <summary>Whether an entry of this kind exists. An error is thrown, never taken for "no".</summary>
        private async Task<bool> IsKnownAsync(string virtualPath, UvfEntryKind kind, CancellationToken cancellationToken)
        {
            try
            {
                return !IsRoot(virtualPath)
                    && (await FindAsync(virtualPath, cancellationToken).ConfigureAwait(false)).Entry.Kind == kind;
            }
            catch (InvalidNameException)
            {
                return false; // no entry can have the name
            }
            catch (DirectoryNotFoundException)
            {
                await EnsureParentMissingAsync(virtualPath, cancellationToken).ConfigureAwait(false);
                return false;
            }
            catch (Exception ex) when (ex is not (IOException or OperationCanceledException))
            {
                throw new IOException("Cannot find out what exists.", ex);
            }
        }

        /// <summary>
        /// Looks a second time, so that a moment in which the storage did not show a directory is not taken for "the file
        /// does not exist": the caller might create it then.
        /// </summary>
        private async Task EnsureParentMissingAsync(string virtualPath, CancellationToken cancellationToken)
        {
            try
            {
                await _resolver.ResolveDirectoryAsync(UvfPath.ParentOf(UvfPath.Normalize(virtualPath)), cancellationToken).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }

            throw new IOException("The storage did not find a parent directory that exists.");
        }

        /// <summary>Deletes a file, or the folder of a symlink. The caller has the change lock.</summary>
        private async Task DeleteNodeAsync(UvfNode node, UvfEntryKind kind, CancellationToken cancellationToken)
        {
            if (kind == UvfEntryKind.File)
            {
                await _underlyingFiles.DeleteAsync(node.StoredPath, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (await _links.IsLinkedFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false))
            {
                await _links.DeleteLinkedFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false);
                return;
            }

            // Without its symlink.uvf the folder is no entry any more.
            await _underlyingStorage.DeleteAsync(StoragePaths.Combine(node.StoredPath, UvfFolderFiles.Symlink), cancellationToken).ConfigureAwait(false);
            await TidyUpAsync(() => _links.DeleteFolderAsync(node.StoredPath, UvfFolderFiles.IsOwn, CancellationToken.None)).ConfigureAwait(false);
        }

        private FileObject CreateFileObject(string virtualPath, UvfEntryKind kind, FileObject? stored)
        {
            var result = new FileObject(virtualPath)
            {
                IsDirectory = kind is UvfEntryKind.Directory or UvfEntryKind.DamagedDirectory,
                Filename = virtualPath == UvfPath.Root ? virtualPath : UvfPath.NameOf(virtualPath),
                RealPath = virtualPath,
                VirtualPath = virtualPath,
                Size = kind == UvfEntryKind.File ? _vault.CalculateExpectedDecryptedSize(stored!.Size) : 0,
                SC = this,
            };
            if (stored is not null)
            {
                result.CreationTime = stored.CreationTime;
                result.LastModified = stored.LastModified;
                result.LastAccessTime = stored.LastAccessTime;
            }

            return result;
        }
    }
}
