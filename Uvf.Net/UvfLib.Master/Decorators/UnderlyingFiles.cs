using StorageLib.Abstractions;
using StorageLib.Connectors;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Opens, moves and deletes the encrypted files in the storage below a vault, and keeps track of those that are
    /// open meanwhile. The caller reserves the files first.
    /// </summary>
    internal sealed class UnderlyingFiles
    {
        private readonly IStorage _storage;
        private readonly OpenFileRegistry _openFiles;
        private readonly FailedMoveFollower _failedMoves;

        public UnderlyingFiles(IStorage storage)
        {
            _storage = storage;
            Guard = new StorageCallGuard();
            _openFiles = new OpenFileRegistry(Guard);
            _failedMoves = new FailedMoveFollower(storage, _openFiles);
        }

        /// <summary>For all locks of the vault.</summary>
        public StorageCallGuard Guard { get; }

        /// <summary>
        /// Waits until nobody opens, writes, moves or deletes these files, and keeps it so. A path whose file is moved away
        /// meanwhile is looked at again. Comes before the <see cref="ChangeLock"/>.
        /// </summary>
        public async Task<FileReservation> ReserveAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken)
        {
            while (true)
            {
                Dictionary<string, OpenFileReference> files = Acquire(paths);
                await EnterAllAsync(files.Values, cancellationToken).ConfigureAwait(false);
                if (CompleteReservation(files) is FileReservation reservation)
                {
                    return reservation;
                }
            }
        }

        /// <summary>Like <see cref="ReserveAsync"/>, but returns null instead of waiting.</summary>
        public FileReservation? TryReserve(IReadOnlyCollection<string> paths)
        {
            Dictionary<string, OpenFileReference> files = Acquire(paths);
            List<OpenFileReference> entered = files.Values.TakeWhile(file => file.File.Turns.TryEnter()).ToList();
            if (entered.Count == files.Count)
            {
                return CompleteReservation(files);
            }

            Release(entered, files.Values);
            return null;
        }

        /// <summary>
        /// Opens a file and gives the crypto streams a <see cref="Stream"/> over its handle.
        /// Only <see cref="LocalStorage"/> and <see cref="MemoryStorage"/> hand out <see cref="FileHandle"/>
        /// contexts. The handle of any other storage is just a number and must never be turned back into an object,
        /// so those files are reached through the storage's own handle operations.
        /// </summary>
        /// <param name="path">The file in the storage.</param>
        /// <param name="flags">How to open it.</param>
        /// <param name="file">The reserved file, which the handle joins.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        public async Task<OpenedFile> OpenAsync(string path, OpenFlags flags, OpenFileState file, CancellationToken cancellationToken)
        {
            bool isTruncated = (flags & OpenFlags.Truncate) != 0;
            bool isSaved = !isTruncated || await PrepareTruncationAsync(file, cancellationToken).ConfigureAwait(false);
            IntPtr handle;
            try
            {
                using IDisposable call = Guard.Begin();
                handle = await _storage.OpenAsync(path, flags, cancellationToken).ConfigureAwait(false);
            }
            catch when (isTruncated && isSaved)
            {
                file.Content.Replace(); // the file may be truncated all the same
                throw;
            }

            OpenFileReference reference = Join(path, flags, file);
            OpenFileReference presence = _storage is MemoryStorage ? _openFiles.Join(file, isWriter: false) : reference;
            try
            {
                if (isTruncated)
                {
                    file.Content.Replace();
                }

                var opened = new UnderlyingFile(_storage, path, handle);
                Stream stream = await GetStreamAsync(opened, reference, isTruncated, cancellationToken).ConfigureAwait(false);
                return new OpenedFile(opened, stream, reference, presence, DetachedHandleRules.For(_storage, stream, CloseAwayAsync));
            }
            catch
            {
                reference.Dispose();
                presence.Dispose();
                await _storage.CloseAsync(path, handle, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Writes what the handles of a file hold, as some storages copy the content when it is moved. Waits for readers, so it
        /// comes after the reservation and before the <see cref="ChangeLock"/>.
        /// </summary>
        public Task SaveBeforeMoveAsync(string source, CancellationToken cancellationToken)
            => SaveAsync(_openFiles.FilesAtOrBelow(source), cancellationToken);

        /// <summary>The caller has reserved both files and called <see cref="SaveBeforeMoveAsync"/>.</summary>
        public async Task MoveAsync(string source, string destination, bool overwrite, CancellationToken cancellationToken)
        {
            ReplacedFile? replaced = overwrite ? await _failedMoves.LookAtAsync(source, destination).ConfigureAwait(false) : null;
            try
            {
                using IDisposable call = Guard.Begin();
                await _storage.MoveAsync(source, destination, overwrite, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await _failedMoves.FollowAsync(source, destination, replaced, overwrite).ConfigureAwait(false);
                throw;
            }

            _openFiles.Move(source, destination);
        }

        public Task DeleteAsync(string path, CancellationToken cancellationToken)
            => DeleteAsync(path, () => _storage.DeleteAsync(path, cancellationToken));

        public Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken)
            => DeleteAsync(path, () => _storage.DeleteDirectoryAsync(path, cancellationToken));

        /// <summary>
        /// Deletes a file or folder in a way of the caller's, e.g. without following links. Afterwards a new file at the path,
        /// or below it, is another one than those open now. The caller has reserved the files.
        /// </summary>
        public async Task DeleteAsync(string path, Func<Task> delete)
        {
            try
            {
                using IDisposable call = Guard.Begin();
                await delete().ConfigureAwait(false);
            }
            catch
            {
                await _failedMoves.DetachMissingAsync(path).ConfigureAwait(false);
                throw;
            }

            _openFiles.Detach(path, isGone: true);
        }

        /// <summary>
        /// Closes a handle whose file is no longer at the path it was opened with, but only while nothing else is there: the
        /// storage would copy the handle's content to it. Otherwise the handle stays open, see <see cref="DetachedHandleRules"/>.
        /// </summary>
        private async Task CloseAwayAsync(UnderlyingFile file, CancellationToken cancellationToken)
        {
            using FileReservation? reserved = TryReserve([file.Path]);
            if (reserved is null
                || await _storage.FileExistsAsync(file.Path, cancellationToken).ConfigureAwait(false)
                || await _storage.DirectoryExistsAsync(file.Path, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await _storage.CloseAsync(file.Path, file.Handle, cancellationToken).ConfigureAwait(false);
        }

        private static async Task EnterAllAsync(IReadOnlyCollection<OpenFileReference> files, CancellationToken cancellationToken)
        {
            var entered = new List<OpenFileReference>(files.Count);
            try
            {
                foreach (OpenFileReference file in files.OrderBy(file => file.File.Id))
                {
                    await file.File.Turns.EnterAsync(CallMode.Async(cancellationToken)).ConfigureAwait(false);
                    entered.Add(file);
                }
            }
            catch
            {
                Release(entered, files);
                throw;
            }
        }

        private static void Release(List<OpenFileReference> entered, IEnumerable<OpenFileReference> files)
        {
            entered.ForEach(file => file.File.Turns.Exit());
            foreach (OpenFileReference file in files)
            {
                file.Dispose();
            }
        }

        private Dictionary<string, OpenFileReference> Acquire(IReadOnlyCollection<string> paths) =>
            paths.Select(OpenFileRegistry.KeyOf).Distinct(StringComparer.Ordinal)
                .ToDictionary(path => path, path => _openFiles.Acquire(path, isWriter: false), StringComparer.Ordinal);

        /// <summary>Returns null if one of the files has been moved or deleted while its turn was waited for.</summary>
        private FileReservation? CompleteReservation(Dictionary<string, OpenFileReference> files)
        {
            var reservation = new FileReservation(files);
            if (files.All(file => _openFiles.IsAt(file.Value, file.Key)))
            {
                return reservation;
            }

            reservation.Dispose();
            return null;
        }

        /// <summary>
        /// Lets no reader into the file. Saves what its handles have, in case the file cannot be opened; returns whether
        /// that worked.
        /// </summary>
        private static async Task<bool> PrepareTruncationAsync(OpenFileState file, CancellationToken cancellationToken)
        {
            bool isSaved = await SaveAsync([file], cancellationToken).ConfigureAwait(false);
            await CallMode.Async(cancellationToken).RunAsync(
                () => file.Turns.Close(Vault.VaultHelpers.BlockRange.All, cancellationToken)).ConfigureAwait(false);
            return isSaved;
        }

        /// <summary>An error is not thrown: the handle that has the content reports it when it is flushed or closed.</summary>
        private static async Task<bool> SaveAsync(IReadOnlyList<OpenFileState> files, CancellationToken cancellationToken)
        {
            bool areSaved = true;
            foreach (IUnsavedContent content in files.Select(file => file.Content.UnsavedOfOthers(null)).OfType<IUnsavedContent>())
            {
                try
                {
                    await CallMode.Async(cancellationToken).RunAsync(() => content.Save(cancellationToken)).ConfigureAwait(false);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    areSaved = false;
                }
            }

            return areSaved;
        }

        /// <summary>In a <see cref="MemoryStorage"/>, every handle works on a copy of its own.</summary>
        private OpenFileReference Join(string path, OpenFlags flags, OpenFileState file)
        {
            bool isWriter = (flags & OpenFlags.AccessMode) != OpenFlags.ReadOnly;
            return _storage is MemoryStorage ? _openFiles.AcquireAlone(path, isWriter) : _openFiles.Join(file, isWriter);
        }

        private async Task<Stream> GetStreamAsync(
            UnderlyingFile file, OpenFileReference reference, bool isTruncated, CancellationToken cancellationToken)
        {
            if (_storage is LocalStorage or MemoryStorage)
            {
                return FileHandle.FromContext(file.Handle)?.Stream
                    ?? throw new InvalidOperationException("Could not retrieve stream from underlying storage handle");
            }

            // The length is found out now, not when it is needed first: by then the file may have been moved or deleted.
            if (isTruncated && reference.IsWriter)
            {
                reference.File.SetLength(0);
            }
            else
            {
                await reference.LookUpLengthAsync(_storage, cancellationToken).ConfigureAwait(false);
            }

            return new StorageHandleStream(file, reference, Guard, DetachedHandleRules.RefusesWritesWhenGoneOn(_storage));
        }
    }
}
