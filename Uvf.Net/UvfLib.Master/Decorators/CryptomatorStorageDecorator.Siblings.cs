using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <inheritdoc/>
        internal override async Task<string?> PrepareSiblingAsync(string storedPath, Func<string, string> newName, CancellationToken cancellationToken)
        {
            string contentPath = CryptomatorStoredFile.ContentDirectoryOf(storedPath);
            if (await FindDirectoryOfContentAsync(contentPath, cancellationToken).ConfigureAwait(false) is not { } directory)
            {
                return null;
            }

            string entry = storedPath[(contentPath.Length + 1)..].Split('/')[0];
            if (await _inspector.TryReadNameAsync(directory, StoragePaths.Combine(contentPath, entry), cancellationToken).ConfigureAwait(false) is not { } name)
            {
                return null;
            }

            CryptomatorStoredFile sibling = await _cryptomatorTranslator.StoredFileOfAsync(directory, newName(name), cancellationToken).ConfigureAwait(false);
            await _fileFolders.EnsureFolderAsync(sibling, cancellationToken).ConfigureAwait(false);
            return sibling.File;
        }

        /// <summary>
        /// The directory with this content directory: from the ID backup there, or by looking through the vault, because
        /// older versions of Cryptomator wrote no backup.
        /// </summary>
        private async Task<DirectoryMetadata?> FindDirectoryOfContentAsync(string contentPath, CancellationToken cancellationToken)
        {
            DirectoryMetadata root = _vault.GetRootDirectoryMetadata();
            string rootContent = _inspector.ContentPathOf(root);
            if (rootContent == contentPath)
            {
                return root;
            }

            if (!contentPath.StartsWith(StoragePaths.DirectoryOf(StoragePaths.DirectoryOf(rootContent)!)!, StringComparison.Ordinal))
            {
                return null;
            }

            if (await _inspector.TryReadIdBackupAsync(contentPath, cancellationToken).ConfigureAwait(false) is { } directory)
            {
                return directory;
            }

            var unread = new Queue<string>([rootContent]);
            var seen = new HashSet<string>(StringComparer.Ordinal) { rootContent };
            while (unread.TryDequeue(out string? content))
            {
                foreach (DirectoryMetadata child in await _inspector.ReadDirectoriesAsync(content, cancellationToken).ConfigureAwait(false))
                {
                    string childContent = _inspector.ContentPathOf(child);
                    if (childContent == contentPath)
                    {
                        return child;
                    }

                    if (seen.Add(childContent))
                    {
                        unread.Enqueue(childContent);
                    }
                }
            }

            return null;
        }
    }
}
