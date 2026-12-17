using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>The name of the file with the ciphertext of a file whose name is shortened, in its .c9s folder.</summary>
        private const string ShortenedContentsFileName = "contents.c9r";

        /// <inheritdoc/>
        private protected override string? ParentPathOf(string virtualPath) => CryptomatorPath.ParentOf(CryptomatorPath.Normalize(virtualPath));

        /// <summary>
        /// What has the times and the owner of an entry: for a file the file with its ciphertext, for a directory the folder
        /// that a listing reports it by, for the root its content directory.
        /// </summary>
        /// <exception cref="FileNotFoundException">There is no such entry.</exception>
        private protected override async Task<string> GetStoredEntryPathAsync(string virtualPath, CancellationToken cancellationToken)
        {
            string path = CryptomatorPath.Normalize(virtualPath);
            string stored = (await _cryptomatorTranslator.TranslateToStoragePathAsync(path).ConfigureAwait(false)).StoragePath;
            if (path == CryptomatorPath.Root || await DirectoryExistsAsync(path, cancellationToken).ConfigureAwait(false))
            {
                return stored;
            }

            if (!await FileExistsAsync(path, cancellationToken).ConfigureAwait(false))
            {
                throw new FileNotFoundException($"Not found: {virtualPath}");
            }

            return stored.EndsWith(".c9s", StringComparison.Ordinal) ? Path.Combine(stored, ShortenedContentsFileName) : stored;
        }
    }
}
