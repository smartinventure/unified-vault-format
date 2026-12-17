using Microsoft.Extensions.Logging;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>
        /// Whether there is a directory that can be entered: its folder with dir.c9r and its content directory. An error is
        /// thrown, never taken for "no".
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public override Task<bool> DirectoryExistsAsync(string directoryPath, CancellationToken cancellationToken = default)
            => AnswerAsync(async path =>
            {
                if (path == CryptomatorPath.Root)
                {
                    return await _underlyingStorage.DirectoryExistsAsync(RootContentPath(), cancellationToken).ConfigureAwait(false);
                }

                string reference = (await _cryptomatorTranslator.TranslateToStoragePathAsync(path).ConfigureAwait(false)).StoragePath;
                DirectoryMetadata? metadata = await TryReadDirectoryIdAsync(reference, cancellationToken).ConfigureAwait(false);
                return metadata is not null
                    && await _underlyingStorage.DirectoryExistsAsync(ContentPathOf(metadata), cancellationToken).ConfigureAwait(false);
            }, directoryPath);

        /// <summary>Whether there is a file. An error is thrown, never taken for "no".</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public override Task<bool> FileExistsAsync(string filePath, CancellationToken cancellationToken = default)
            => AnswerAsync(async path =>
            {
                if (path == CryptomatorPath.Root)
                {
                    return false;
                }

                string stored = (await _cryptomatorTranslator.TranslateToStoragePathAsync(path).ConfigureAwait(false)).StoragePath;
                if (!stored.EndsWith(".c9s", StringComparison.Ordinal))
                {
                    return await _underlyingStorage.FileExistsAsync(stored, cancellationToken).ConfigureAwait(false);
                }

                // A shortened file is a .c9s folder with contents.c9r.
                return await _underlyingStorage.DirectoryExistsAsync(stored, cancellationToken).ConfigureAwait(false)
                    && await _underlyingStorage.FileExistsAsync(Path.Combine(stored, ShortenedContentsFileName), cancellationToken).ConfigureAwait(false);
            }, filePath);

        /// <summary>
        /// The ID in a directory's dir.c9r, or null if there is none or it is damaged (empty): such a directory can't be
        /// entered.
        /// </summary>
        /// <param name="reference">The folder of the directory.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">The storage failed.</exception>
        private async Task<DirectoryMetadata?> TryReadDirectoryIdAsync(string reference, CancellationToken cancellationToken)
        {
            if (!await _underlyingStorage.DirectoryExistsAsync(reference, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            try
            {
                return await _cryptomatorTranslator.LoadDirectoryMetadataFromDirC9rAsync(reference, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or InvalidDataException or ArgumentException)
            {
                return null;
            }
        }

        /// <summary>
        /// Runs a check. A name that no entry can have, or a parent directory that is missing or damaged, means "no";
        /// anything else that goes wrong is thrown.
        /// </summary>
        private async Task<bool> AnswerAsync(Func<string, Task<bool>> check, string virtualPath)
        {
            try
            {
                return await check(CryptomatorPath.Normalize(virtualPath)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidNameException or DirectoryNotFoundException or InvalidDataException or ArgumentException)
            {
                return false;
            }
            catch (Exception ex) when (ex is not (IOException or OperationCanceledException))
            {
                _logger?.LogError(ex, "Error checking whether a Cryptomator entry exists");
                throw new IOException($"Cannot find out whether '{virtualPath}' exists: {ex.Message}", ex);
            }
        }

        private string RootContentPath()
            => PathNormalizer.CombineWithMountPoint(_vaultBasePath, PathNormalizer.NormalizeVaultDirectoryPath(_vault.GetRootDirectoryPath()));

        private string ContentPathOf(DirectoryMetadata metadata)
            => PathNormalizer.CombineWithMountPoint(_vaultBasePath, PathNormalizer.NormalizeVaultDirectoryPath(_vault.GetDirectoryPath(metadata)));
    }
}
