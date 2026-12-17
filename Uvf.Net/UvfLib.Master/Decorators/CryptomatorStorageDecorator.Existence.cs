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
                    string root = _inspector.ContentPathOf(_vault.GetRootDirectoryMetadata());
                    return await _underlyingStorage.DirectoryExistsAsync(root, cancellationToken).ConfigureAwait(false);
                }

                string reference = (await _cryptomatorTranslator.TranslateToStoragePathAsync(path).ConfigureAwait(false)).StoragePath;
                DirectoryMetadata? metadata = await TryReadDirectoryIdAsync(reference, cancellationToken).ConfigureAwait(false);
                return metadata is not null
                    && await _underlyingStorage.DirectoryExistsAsync(_inspector.ContentPathOf(metadata), cancellationToken).ConfigureAwait(false);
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

                // A shortened file is a .c9s folder with contents.c9r.
                string stored = (await FindStoredFileAsync(path).ConfigureAwait(false)).File;
                return await _underlyingStorage.FileExistsAsync(stored, cancellationToken).ConfigureAwait(false);
            }, filePath);

        /// <summary>
        /// The ID in a directory's dir.c9r, or null if there is none or it is damaged (see <see cref="CryptomatorDirectoryFile"/>):
        /// such a directory can't be entered.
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
                return await _inspector.TryReadDirectoryIdAsync(Path.Combine(reference, CryptomatorFolderFiles.Directory), cancellationToken).ConfigureAwait(false);
            }
            catch (ArgumentException)
            {
                return null; // not an ID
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
    }
}
