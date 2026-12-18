using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public abstract partial class CryptorStorageDecoratorBase
    {
        /// <summary>
        /// Like <see cref="ReserveFileAsync"/>, for a file that is created there if it does not exist. The result is
        /// disposed as soon as the file exists.
        /// </summary>
        private protected virtual Task<StoredFileTarget> PrepareFileCreationAsync(string virtualPath, CancellationToken cancellationToken)
            => ReserveNewFileAsync(() => GetStoredPathAsync(virtualPath, cancellationToken), cancellationToken);

        /// <summary>
        /// Reserves a file and keeps its directory from being removed until the file exists.
        /// </summary>
        /// <param name="findPath">Finds the path in the storage. Is called again if a directory was removed meanwhile.</param>
        /// <param name="cancellationToken">Ends the waiting for other calls on the file.</param>
        private protected async Task<StoredFileTarget> ReserveNewFileAsync(Func<Task<string>> findPath, CancellationToken cancellationToken)
        {
            while (true)
            {
                long removals = _structure.Gates.Removals;
                string path = await findPath().ConfigureAwait(false);
                FileReservation reserved = await _underlyingFiles.ReserveAsync([path], cancellationToken).ConfigureAwait(false);
                try
                {
                    IDisposable gate = _structure.Gates.EnterToCreate(DirectoryOfStoredFile(path));
                    if (_structure.Gates.Removals == removals)
                    {
                        return new StoredFileTarget(path, reserved, gate);
                    }

                    gate.Dispose(); // the parent directory may have been deleted since it was found
                }
                catch
                {
                    reserved.Dispose();
                    throw;
                }

                reserved.Dispose();
            }
        }

        /// <summary>Finds the place of a file and waits until nobody else opens, writes, moves or deletes it.</summary>
        private protected async Task<StoredFileTarget> ReserveFileAsync(string virtualPath, CancellationToken cancellationToken)
        {
            string path = await GetStoredPathAsync(virtualPath, cancellationToken).ConfigureAwait(false);
            return new StoredFileTarget(path, await _underlyingFiles.ReserveAsync([path], cancellationToken).ConfigureAwait(false));
        }

        /// <summary>
        /// The folder in the storage that stands for the directory a stored file is in: the one that is closed when the
        /// directory is removed. By default the folder the file is in.
        /// </summary>
        private protected virtual string DirectoryOfStoredFile(string storedPath) => StoragePaths.DirectoryOf(storedPath)!;
    }
}
