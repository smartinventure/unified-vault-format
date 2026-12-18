using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class UvfStorageDecorator
    {
        /// <summary>
        /// Creates a directory in an existing one. A directory that exists keeps its ID and its content; only a missing
        /// content directory is restored. For the root, only that is done.
        /// </summary>
        /// <exception cref="IOException">
        /// A file or symlink has the name, or it is unclear what is there. Nothing was written then.
        /// </exception>
        public override async Task CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            try
            {
                using IDisposable entered = await _changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                if (IsRoot(directoryPath))
                {
                    await RestoreContentDirectoryAsync(_vault.GetRootDirectoryMetadata(), cancellationToken).ConfigureAwait(false);
                    return;
                }

                var passed = new HashSet<string>(StringComparer.Ordinal);
                (UvfNode node, UvfEntry existing) = await FindAsync(directoryPath, cancellationToken, passed).ConfigureAwait(false);
                if (existing.Metadata is not null)
                {
                    await RestoreContentDirectoryAsync(existing.Metadata, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await PrepareFolderAsync(node, existing, passed, cancellationToken).ConfigureAwait(false);

                // The dir.uvf in the folder makes the directory exist, so it comes last: an interrupted creation can be
                // repeated and never leaves a directory without content directory.
                DirectoryMetadata metadata = _vault.CreateNewDirectoryMetadata();
                await _longNames.WriteSidecarAsync(node, cancellationToken).ConfigureAwait(false);
                await CreateContentDirectoryAsync(metadata, cancellationToken).ConfigureAwait(false);
                await _underlyingStorage.CreateDirectoryAsync(node.StoredPath, cancellationToken).ConfigureAwait(false);
                await WriteNewAsync(node.StoredPath, UvfFolderFiles.Directory, _vault.EncryptDirectoryMetadata(metadata), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "Error creating UVF directory");
                throw new IOException($"Failed to create directory '{directoryPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Deletes a directory with everything below it. Of an entry that a listing leaves out, only the file or folder is
        /// deleted: the content of a directory stays if nothing proves that it belonged to this one. The target of a link of
        /// the file system stays, too. If the deletion fails, the directory either still exists with fewer entries, or only
        /// unused files are left; the call can be repeated.
        /// </summary>
        public override async Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            try
            {
                if (IsRoot(path))
                {
                    throw new ArgumentException("Cannot delete root directory", nameof(path));
                }

                var passed = new HashSet<string>(StringComparer.Ordinal);
                long version = _changes.Version;
                (UvfNode node, UvfEntry entry) = await FindAsync(path, cancellationToken, passed).ConfigureAwait(false);
                bool isLink = entry.Stored is { IsDirectory: true }
                    && await _links.IsLinkedFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false);
                switch (entry.Kind)
                {
                    case UvfEntryKind.Directory when !isLink:
                        await _remover.DeleteAsync(node.StoredPath, entry.Metadata!, version, passed, cancellationToken).ConfigureAwait(false);
                        break;
                    case UvfEntryKind.Directory or UvfEntryKind.Leftover or UvfEntryKind.DamagedDirectory or UvfEntryKind.Ambiguous:
                        using (await _changes.EnterAsync(cancellationToken).ConfigureAwait(false))
                        {
                            await _remover.DeleteFolderWithoutContentAsync(node.StoredPath, entry.Kind, passed, cancellationToken).ConfigureAwait(false);
                        }

                        break;
                    default:
                        throw new DirectoryNotFoundException("There is no such directory.");
                }

                using (await _changes.EnterAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    await DeleteSidecarAsync(node).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "Error deleting UVF directory");
                throw new IOException($"Failed to delete directory '{path}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Whether there is a directory that can be used. One whose content directory is missing does not count;
        /// <see cref="CreateDirectoryAsync"/> restores it.
        /// </summary>
        /// <exception cref="IOException">The storage failed, so it is unknown.</exception>
        public override async Task<bool> DirectoryExistsAsync(string directoryPath, CancellationToken cancellationToken = default)
            => await TryGetFileInfoAsync(directoryPath, cancellationToken).ConfigureAwait(false) is { IsDirectory: true }
                && (!IsRoot(directoryPath)
                    || await _inspector.IsFolderAsync(_resolver.ContentPath(_vault.GetRootDirectoryMetadata()), cancellationToken).ConfigureAwait(false));

        /// <summary>Lists a directory. Entries that break the specification are left out and logged.</summary>
        /// <exception cref="DirectoryNotFoundException">There is no such directory.</exception>
        /// <exception cref="IOException">The storage failed. There is no incomplete listing.</exception>
        public override async Task<IEnumerable<FileObject>> ReadDirAsync(string directoryPath, bool readOnly = true, CancellationToken cancellationToken = default)
        {
            try
            {
                string path = UvfPath.Normalize(directoryPath);
                DirectoryMetadata directory = await _resolver.ResolveDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
                List<UvfListedEntry> entries = await _reader.ReadAsync(directory, cancellationToken).ConfigureAwait(false);
                return entries.ConvertAll(entry => CreateFileObject(UvfPath.Combine(path, entry.Name), entry.Kind, entry.Stored));
            }
            catch (InvalidNameException ex)
            {
                throw new DirectoryNotFoundException("No directory can have this name.", ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "Error enumerating UVF directory");
                if (ex is IOException)
                {
                    throw;
                }

                throw new IOException($"Failed to list directory '{directoryPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Makes the name of a new directory or symlink usable: it may be unused, or the folder of an interrupted operation.
        /// The caller has the change lock.
        /// </summary>
        private async Task PrepareFolderAsync(UvfNode node, UvfEntry existing, ISet<string> passed, CancellationToken cancellationToken)
        {
            _resolver.EnsureStorable(node);
            if (!existing.IsFree)
            {
                throw new IOException($"The name is already in use ({existing.Kind}).");
            }

            if (existing.Kind == UvfEntryKind.Leftover)
            {
                await _links.EnsureNoLinkedFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false);
                await _leftovers.DeleteTemporaryFilesAsync(node.StoredPath, passed, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The dir.uvf in the content directory allows recovery if the parent directory is lost. It holds the same
        /// directory ID as the one in the parent, but is encrypted on its own. The root only has this one.
        /// </summary>
        private async Task CreateContentDirectoryAsync(DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string content = _resolver.ContentPath(metadata);
            await StorageDirectory.CreateWithParentsAsync(_underlyingStorage, content, cancellationToken).ConfigureAwait(false);
            await WriteNewAsync(content, UvfFolderFiles.Directory, _vault.EncryptDirectoryMetadata(metadata), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The dir.uvf in it is written last, so it also tells whether an earlier attempt was completed.</summary>
        private async Task RestoreContentDirectoryAsync(DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string copy = StoragePaths.Combine(_resolver.ContentPath(metadata), UvfFolderFiles.Directory);
            if (!await _inspector.ExistsAsync(copy, cancellationToken).ConfigureAwait(false))
            {
                await CreateContentDirectoryAsync(metadata, cancellationToken).ConfigureAwait(false);
            }
        }

        private Task WriteNewAsync(string folder, string fileName, byte[] content, CancellationToken cancellationToken)
            => StorageFileContent.WriteNewAsync(_underlyingStorage, StoragePaths.Combine(folder, fileName), content, cancellationToken);

        private Task<bool> HasContentAsync(UvfEntry directory, CancellationToken cancellationToken)
            => _inspector.IsFolderAsync(_resolver.ContentPath(directory.Metadata!), cancellationToken);
    }
}
