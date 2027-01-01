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
            _resolver.EnsureStorable(sibling);
            await _longNames.WriteSidecarAsync(sibling, cancellationToken).ConfigureAwait(false);
            return sibling.StoredPath;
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
