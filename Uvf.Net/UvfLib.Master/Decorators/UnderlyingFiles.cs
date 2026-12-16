using StorageLib.Abstractions;
using StorageLib.Connectors;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Opens, moves and deletes the encrypted files in the storage below a vault, and keeps track of those that are
    /// open meanwhile.
    /// </summary>
    internal sealed class UnderlyingFiles(IStorage storage)
    {
        private readonly OpenFileRegistry _openFiles = new();

        /// <summary>
        /// Opens a file and gives the crypto streams a <see cref="Stream"/> over its handle.
        /// Only <see cref="LocalStorage"/> and <see cref="MemoryStorage"/> hand out <see cref="FileHandle"/>
        /// contexts. The handle of any other storage is just a number and must never be turned back into an object,
        /// so those files are reached through the storage's own handle operations.
        /// </summary>
        public async Task<OpenedFile> OpenAsync(string path, OpenFlags flags, StorageHandleOwnership ownership, CancellationToken cancellationToken)
        {
            IntPtr handle = await storage.OpenAsync(path, flags, cancellationToken).ConfigureAwait(false);
            try
            {
                Stream stream = storage is LocalStorage or MemoryStorage
                    ? FileHandle.FromContext(handle)?.Stream
                        ?? throw new InvalidOperationException("Could not retrieve stream from underlying storage handle")
                    : new StorageHandleStream(
                        new UnderlyingFile(storage, path, handle),
                        await JoinOpenFileAsync(path, flags, cancellationToken).ConfigureAwait(false),
                        ownership);
                return new OpenedFile(handle, stream);
            }
            catch
            {
                await storage.CloseAsync(path, handle, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        public async Task MoveAsync(string source, string destination, bool overwrite, CancellationToken cancellationToken)
        {
            try
            {
                await storage.MoveAsync(source, destination, overwrite, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await FollowFailedMoveAsync(source, destination, overwrite).ConfigureAwait(false);
                throw;
            }

            _openFiles.Move(source, destination);
        }

        public async Task DeleteAsync(string path, CancellationToken cancellationToken)
        {
            try
            {
                await storage.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await DetachMissingAsync(path).ConfigureAwait(false);
                throw;
            }

            _openFiles.Detach(path);
        }

        public async Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken)
        {
            try
            {
                await storage.DeleteDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await DetachMissingAsync(path).ConfigureAwait(false);
                throw;
            }

            _openFiles.Detach(path);
        }

        /// <summary>
        /// A move that failed may still have moved the file, or only deleted the one it was to replace. Where that stays
        /// unclear, the open file is detached: its handles keep its length, but never share it with another file.
        /// </summary>
        private async Task FollowFailedMoveAsync(string source, string destination, bool overwrite)
        {
            IReadOnlyList<string> sources = _openFiles.PathsAtOrBelow(source);
            foreach (string path in _openFiles.PathsAtOrBelow(destination).Except(sources))
            {
                // With overwrite, a file that is there can be the old one or a copy of the source.
                if (overwrite || await ExistsAsync(path).ConfigureAwait(false) != true)
                {
                    _openFiles.Detach(path);
                }
            }

            foreach (string path in sources)
            {
                bool? isStillThere = await ExistsAsync(path).ConfigureAwait(false);
                if (isStillThere == true)
                {
                    continue;
                }

                string newPath = destination + path[source.Length..];
                if (isStillThere == false && await ExistsAsync(newPath).ConfigureAwait(false) == true)
                {
                    _openFiles.Move(path, newPath);
                }
                else
                {
                    _openFiles.Detach(path);
                }
            }
        }

        /// <summary>A delete that failed may still have deleted the file, or some files of a folder.</summary>
        private async Task DetachMissingAsync(string path)
        {
            foreach (string openPath in _openFiles.PathsAtOrBelow(path))
            {
                if (await ExistsAsync(openPath).ConfigureAwait(false) != true)
                {
                    _openFiles.Detach(openPath);
                }
            }
        }

        /// <summary>
        /// Whether there is a file, or null if the storage does not tell. Runs while another error is reported, so it
        /// throws nothing and ignores that the caller may have cancelled.
        /// </summary>
        private async Task<bool?> ExistsAsync(string path)
        {
            try
            {
                return await storage.FileExistsAsync(path, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The length is found out now, not when it is needed first: by then the file may have been moved or deleted.
        /// </summary>
        private async Task<OpenFileReference> JoinOpenFileAsync(string path, OpenFlags flags, CancellationToken cancellationToken)
        {
            bool isWriter = (flags & OpenFlags.AccessMode) != OpenFlags.ReadOnly;
            OpenFileReference reference = _openFiles.Acquire(path, isWriter);
            try
            {
                if (isWriter && (flags & OpenFlags.Truncate) != 0)
                {
                    reference.File.SetLength(0);
                }
                else
                {
                    await reference.LookUpLengthAsync(storage, cancellationToken).ConfigureAwait(false);
                }

                return reference;
            }
            catch
            {
                reference.Dispose();
                throw;
            }
        }
    }
}
