using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>The directory ID backup that Cryptomator keeps in every content directory. It is not an entry.</summary>
        private const string DirectoryIdBackupFileName = "dirid.c9r";

        /// <summary>
        /// Deletes a directory only if its content directory holds nothing but the directory ID backup: everything else,
        /// also what a listing leaves out (names that don't decrypt, conflict copies), counts as content. The check and the
        /// deletion happen under the change lock with the directory closed to new files.
        /// </summary>
        /// <exception cref="DirectoryNotEmptyException">It is not empty. Nothing was deleted.</exception>
        /// <exception cref="DirectoryNotFoundException">There is no such directory.</exception>
        /// <exception cref="ArgumentException">The path is the root.</exception>
        /// <exception cref="IOException">The storage failed.</exception>
        public override async Task DeleteEmptyDirectoryAsync(string path, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            string directoryPath = PathNormalizer.NormalizeVirtualPath(path);
            if (directoryPath == PathNormalizer.VirtualRoot)
            {
                throw new ArgumentException("Cannot delete the root directory", nameof(path));
            }

            try
            {
                using IDisposable entered = await _structure.Changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                if (!await DirectoryExistsAsync(directoryPath, cancellationToken).ConfigureAwait(false))
                {
                    throw new DirectoryNotFoundException("There is no such directory.");
                }

                (string reference, string content) = await _cryptomatorTranslator.FindDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
                using IDisposable closed = _structure.Gates.CloseToRemoveEmpty(content);
                if (!await IsContentEmptyAsync(content, cancellationToken).ConfigureAwait(false))
                {
                    throw new DirectoryNotEmptyException("The directory is not empty, also counting entries that a listing leaves out.");
                }

                await _cryptomatorTranslator.DeleteDirectoryAsync(directoryPath, reference, content, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not (DirectoryNotEmptyException or DirectoryNotFoundException or OperationCanceledException))
            {
                _logger?.LogError(ex, "Error deleting empty Cryptomator directory");
                throw new IOException($"Failed to delete directory '{path}': {ex.Message}", ex);
            }
        }

        private async Task<bool> IsContentEmptyAsync(string content, CancellationToken cancellationToken)
        {
            if (!await _underlyingStorage.DirectoryExistsAsync(content, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            IEnumerable<FileObject> entries = await _underlyingStorage.ReadDirAsync(content, true, cancellationToken).ConfigureAwait(false);
            return entries.All(entry => !entry.IsDirectory && entry.Filename == DirectoryIdBackupFileName);
        }
    }
}
