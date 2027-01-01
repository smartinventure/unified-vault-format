using UvfLib.Core.Api;
using UvfLib.Master.Common;
using UvfLib.Master.Decorators;

namespace UvfLib.Master.PathTranslators
{
    public partial class CryptomatorPathTranslator
    {
        /// <summary>See <see cref="VaultManager.FindStoredFileAsync"/>.</summary>
        internal async Task<StoredFilePlace> FindStoredFileAsync(string virtualPath, CancellationToken cancellationToken)
        {
            string[] names = CryptomatorPath.Split(CryptomatorPath.Normalize(virtualPath));
            if (names.Length == 0)
            {
                throw new ArgumentException("The root is no file.", nameof(virtualPath));
            }

            var folders = new List<StoredFolderPlace>();
            DirectoryMetadata current = _vault.GetRootDirectoryMetadata();
            foreach (string name in names[..^1])
            {
                CryptomatorStoredFile entry = await StoredFileOfAsync(current, name, cancellationToken).ConfigureAwait(false);
                current = await LoadDirectoryMetadataFromDirC9rAsync(entry.Entry, cancellationToken).ConfigureAwait(false);
                string content = ContentDirOf(current);
                folders.Add(new StoredFolderPlace(
                    content,
                    StoragePaths.Combine(content, CryptomatorFolderFiles.DirectoryIdBackup),
                    entry.IsShortened ? entry.InflatedNameFile : null,
                    StoragePaths.Combine(entry.Entry, CryptomatorFolderFiles.Directory)));
            }

            CryptomatorStoredFile file = await StoredFileOfAsync(current, names[^1], cancellationToken).ConfigureAwait(false);
            return new StoredFilePlace(file.File, file.IsShortened ? file.InflatedNameFile : null, folders);
        }
    }
}
