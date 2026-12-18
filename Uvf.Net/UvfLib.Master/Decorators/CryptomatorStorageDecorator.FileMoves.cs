using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>
        /// Moves a file as Cryptomator does: only the file with the ciphertext moves, into a new .c9s folder with its
        /// name.c9s if the new name is shortened; the old .c9s folder goes afterwards. Open handles follow the file.
        /// </summary>
        private async Task MoveFileAsync(string sourceFilePath, string destinationFilePath, bool overwrite, CancellationToken cancellationToken)
        {
            long removals = _structure.Gates.Removals;
            CryptomatorStoredFile source = await FindStoredFileAsync(sourceFilePath).ConfigureAwait(false);
            CryptomatorStoredFile destination = await FindStoredFileAsync(destinationFilePath).ConfigureAwait(false);
            if (source.Entry == destination.Entry)
            {
                return; // as a rename to the same name
            }

            await ClearLeftoverForFileAsync(destinationFilePath, destination.Entry, cancellationToken).ConfigureAwait(false);
            using FileReservation reserved = await _underlyingFiles.ReserveAsync(
                [.. source.Keys, .. destination.Keys], cancellationToken).ConfigureAwait(false);
            using IDisposable gate = await KeepParentAsync(destinationFilePath, destination.Entry, removals, cancellationToken).ConfigureAwait(false);
            await _underlyingFiles.SaveBeforeMoveAsync(source.Entry, cancellationToken).ConfigureAwait(false);
            await _fileFolders.MoveAsync(source, destination, overwrite, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Keeps the directory of a new file from being removed until the result is disposed.</summary>
        /// <param name="virtualPath">The new file.</param>
        /// <param name="storedEntry">The .c9r file or .c9s folder where it was found to belong.</param>
        /// <param name="removals">The <see cref="DirectoryGates.Removals"/> before that.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">The directory has been deleted meanwhile.</exception>
        private async Task<IDisposable> KeepParentAsync(string virtualPath, string storedEntry, long removals, CancellationToken cancellationToken)
        {
            IDisposable gate = _structure.Gates.EnterToCreate(StoragePaths.DirectoryOf(storedEntry)!);
            try
            {
                if (_structure.Gates.Removals != removals
                    && (await FindStoredFileAsync(virtualPath).ConfigureAwait(false)).Entry != storedEntry)
                {
                    throw new DirectoryNotFoundException("The directory was deleted by somebody else.");
                }

                return gate;
            }
            catch
            {
                gate.Dispose();
                throw;
            }
        }
    }
}
