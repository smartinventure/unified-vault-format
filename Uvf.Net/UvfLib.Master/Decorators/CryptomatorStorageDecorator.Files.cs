using UvfLib.Core.Api;
using UvfLib.Master.Abstractions;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>Where the file at a path is stored, whether or not it exists: the file a handle opens.</summary>
        private protected override async Task<string> GetStoredPathAsync(string virtualPath, CancellationToken cancellationToken)
            => (await FindStoredFileAsync(virtualPath).ConfigureAwait(false)).File;

        /// <inheritdoc/>
        private protected override string DirectoryOfStoredFile(string storedPath) => CryptomatorStoredFile.ContentDirectoryOf(storedPath);

        /// <summary>
        /// Reserves a file that may be created and, for a shortened name, makes sure that its .c9s folder and name.c9s
        /// exist. cryptofs writes name.c9s after it opened contents.c9r; this writes it first, so that an interruption
        /// leaves no contents.c9r that no listing shows. The bytes in the end are the same. A deletion of a directory of the
        /// same name that was interrupted is finished first.
        /// </summary>
        private protected override async Task<StoredFileTarget> PrepareFileCreationAsync(string virtualPath, CancellationToken cancellationToken)
        {
            CryptomatorStoredFile? found = null;
            StoredFileTarget target = await ReserveNewFileAsync(
                async () =>
                {
                    found = await FindStoredFileAsync(virtualPath).ConfigureAwait(false);
                    await ClearLeftoverForFileAsync(virtualPath, found.Entry, cancellationToken).ConfigureAwait(false);
                    return found.File;
                },
                cancellationToken).ConfigureAwait(false);
            try
            {
                await _fileFolders.EnsureFolderAsync(found!, cancellationToken).ConfigureAwait(false);
                return target;
            }
            catch
            {
                target.Dispose();
                throw;
            }
        }

        /// <summary>Where the file at a path is stored, whether or not it exists.</summary>
        /// <exception cref="DirectoryNotFoundException">A directory on the way is missing.</exception>
        private async Task<CryptomatorStoredFile> FindStoredFileAsync(string virtualPath)
        {
            string path = CryptomatorPath.Normalize(virtualPath);
            VaultPathResult found = await _cryptomatorTranslator.TranslateToStoragePathAsync(path).ConfigureAwait(false);
            if (!found.StoragePath.EndsWith(CryptomatorFolderFiles.ShortenedSuffix, StringComparison.Ordinal))
            {
                return new CryptomatorStoredFile(found.StoragePath, null);
            }

            // Without the directory's ID the long name for name.c9s is unknown; a plain .c9s file would be invisible.
            DirectoryMetadata parent = found.ParentMetadata
                ?? throw new InvalidOperationException("The directory of a file with a long name is unknown.");
            return new CryptomatorStoredFile(found.StoragePath, _vault.EncryptFilename(CryptomatorPath.NameOf(path), parent));
        }
    }
}
