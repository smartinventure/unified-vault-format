using Microsoft.Extensions.Logging;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>
        /// Deletes a file. One with a long name leaves the vault with its contents.c9r; its .c9s folder goes afterwards
        /// with everything in it, as Cryptomator deletes it. If that is interrupted, deleting the file again, or creating
        /// or moving something to its name, removes the folder.
        /// </summary>
        /// <exception cref="FileNotFoundException">There is no such file, and nothing left of an interrupted deletion.</exception>
        /// <exception cref="IOException">The storage failed, or the folder holds something that can't be deleted safely.</exception>
        public override async Task DeleteAsync(string filePath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            try
            {
                filePath = CryptomatorPath.Normalize(filePath);
                CryptomatorStoredFile file = await FindStoredFileAsync(filePath).ConfigureAwait(false);
                if (await TryDeleteStoredFileAsync(file, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                // A deletion that was interrupted after the file left the vault is finished.
                if (!await ClearLeftoverForFileAsync(filePath, file.Entry, cancellationToken).ConfigureAwait(false))
                {
                    throw new FileNotFoundException($"File not found: {filePath}");
                }
            }
            catch (Exception ex) when (ex is not (FileNotFoundException or ArgumentException))
            {
                _logger?.LogError(ex, "Error deleting a Cryptomator file");
                throw new IOException($"Failed to delete file '{filePath}': {ex.Message}", ex);
            }
        }

        /// <summary>Deletes the file if it exists; returns false if not.</summary>
        private async Task<bool> TryDeleteStoredFileAsync(CryptomatorStoredFile file, CancellationToken cancellationToken)
        {
            using FileReservation reserved = await _underlyingFiles.ReserveAsync(file.Keys, cancellationToken).ConfigureAwait(false);
            if (!await _underlyingStorage.FileExistsAsync(file.File, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            await _fileFolders.DeleteAsync(file, cancellationToken).ConfigureAwait(false);
            return true;
        }
    }
}
