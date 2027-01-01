using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class UvfStorageDecorator
    {
        /// <inheritdoc/>
        internal override async Task<string?> PrepareSiblingAsync(string storedPath, Func<string, string> newName, CancellationToken cancellationToken)
        {
            string contentPath = StoragePaths.DirectoryOf(storedPath)!;
            if (await FindDirectoryOfContentAsync(contentPath, cancellationToken).ConfigureAwait(false) is not { } directory
                || await _reader.TryReadNameAsync(directory, storedPath[(contentPath.Length + 1)..], cancellationToken).ConfigureAwait(false) is not { } name)
            {
                return null;
            }

            UvfNode sibling = _resolver.NodeOf(directory, _vault.EncryptFilename(newName(name), directory));
            if (!_shortening.CanStore(sibling.CiphertextName))
            {
                return null;
            }

            await _longNames.WriteSidecarAsync(sibling, cancellationToken).ConfigureAwait(false);
            return sibling.StoredPath;
        }

        /// <inheritdoc/>
        internal override async Task<string?> PrepareSiblingDirectoryAsync(string storedFolder, Func<string, string> newName, CancellationToken cancellationToken)
            => await PrepareSiblingAsync(storedFolder, newName, cancellationToken).ConfigureAwait(false) is { } sibling
                ? StoragePaths.Combine(sibling, UvfFolderFiles.Directory)
                : null;

        /// <inheritdoc/>
        internal override async Task<StoredFilePlace> FindStoredFileAsync(string virtualPath, CancellationToken cancellationToken)
        {
            string[] names = UvfPath.Split(virtualPath);
            if (names.Length == 0)
            {
                throw new ArgumentException("The root is no file.", nameof(virtualPath));
            }

            var folders = new List<StoredFolderPlace>();
            DirectoryMetadata current = _vault.GetRootDirectoryMetadata();
            foreach (string name in names[..^1])
            {
                UvfNode node = _resolver.NodeOf(current, _vault.EncryptFilename(name, current));
                current = await _inspector.TryReadDirectoryAsync(node, cancellationToken).ConfigureAwait(false)
                    ?? throw new DirectoryNotFoundException($"There is no directory at {node.StoredPath}");
                string content = _resolver.ContentPath(current);
                folders.Add(new StoredFolderPlace(
                    content,
                    StoragePaths.Combine(content, UvfFolderFiles.Directory),
                    _longNames.SidecarOf(node),
                    StoragePaths.Combine(node.StoredPath, UvfFolderFiles.Directory)));
            }

            UvfNode file = _resolver.NodeOf(current, _vault.EncryptFilename(names[^1], current));
            return new StoredFilePlace(file.StoredPath, _longNames.SidecarOf(file), folders);
        }

        /// <summary>The directory with this content directory, from the copy of its dir.uvf there.</summary>
        private async Task<DirectoryMetadata?> FindDirectoryOfContentAsync(string contentPath, CancellationToken cancellationToken)
        {
            DirectoryMetadata root = _vault.GetRootDirectoryMetadata();
            if (_resolver.ContentPath(root) == contentPath)
            {
                return root;
            }

            string copy = StoragePaths.Combine(contentPath, UvfFolderFiles.Directory);
            FileObject? found = await _underlyingStorage.TryGetFileInfoAsync(copy, cancellationToken).ConfigureAwait(false);
            DirectoryMetadata? directory = found is null ? null : await _inspector.TryReadMetadataAsync(copy, found, cancellationToken).ConfigureAwait(false);
            return directory is not null && _resolver.ContentPath(directory) == contentPath ? directory : null;
        }
    }
}
