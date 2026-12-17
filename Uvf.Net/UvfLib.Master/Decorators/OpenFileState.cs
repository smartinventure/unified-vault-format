namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// What all handles and streams that one vault instance has open on the same file share: the file's path, which
    /// changes when it is moved, and its current length. A storage can tell a length only by path, which may by then
    /// name another file, and some storages report writes late. So every write and cut is recorded here, and the
    /// storage is asked only while a handle is opened or where nobody writes.
    /// Writers in other processes or in other instances of the vault are not seen: they must not write a file that this
    /// instance has open for writing.
    /// </summary>
    /// <remarks>
    /// The locks of a vault are taken in this order, so that no two calls can wait for each other:
    /// 1. the lock of a handle, for one call at a time (<see cref="VaultFileAccess"/>);
    /// 2. <see cref="Turns"/> of the file; whoever needs several files takes them in the order of <see cref="Id"/>;
    /// 3. blocks of that file, closed by the one who has the turn, or registered by a reader that has no turn;
    /// 4. the <see cref="ChangeLock"/>. Content is saved and blocks are closed before it is taken.
    /// The objects used with the lock statement are held for a few instructions and never while something is awaited. While
    /// the storage is called, locks may be held; if it calls back, <see cref="StorageCallGuard"/> forbids to wait. Whoever has
    /// a lock does not need the thread of the caller to go on, see <see cref="CallerContext"/>.
    /// </remarks>
    internal sealed class OpenFileState(string path, StorageCallGuard guard)
    {
        private static long s_lastId;

        private readonly object _lock = new();
        private long? _length;
        private int _changes;
        private int _handles;
        private int _writers;

        /// <summary>Never changes, unlike the path.</summary>
        public long Id { get; } = Interlocked.Increment(ref s_lastId);

        public FileTurns Turns { get; } = new(guard);

        public SharedContent Content { get; } = new();

        /// <summary>Where the file is now. Not valid once it is detached.</summary>
        public string Path { get; private set; } = path;

        /// <summary>
        /// The file was deleted or replaced, or it is unclear where it is after a move or deletion failed: its handles keep
        /// it, but never share it with a file opened later.
        /// </summary>
        public bool IsDetached { get; private set; }

        /// <summary>
        /// The file is known to be gone: a deletion or a replacing move succeeded, or after a failed deletion the storage
        /// said it is no longer there. After a failed move it is not set, even if the storage says the file left its path,
        /// as it may be at the destination. A file that stays unclear is taken for gone as soon as the vault does something
        /// at its path again (see <see cref="OpenFileRegistry"/>).
        /// </summary>
        public bool IsGone { get; private set; }

        /// <summary>The length in bytes of the encrypted file.</summary>
        /// <exception cref="IOException">The file was deleted or replaced while it was being opened.</exception>
        public long Length
        {
            get
            {
                lock (_lock)
                {
                    return _length ?? throw new IOException("The file was deleted or replaced while it was being opened.");
                }
            }
        }

        public void AddHandle(bool isWriter)
        {
            lock (_lock)
            {
                _handles++;
                _writers += isWriter ? 1 : 0;
            }
        }

        /// <summary>Returns whether this was the last handle.</summary>
        public bool RemoveHandle(bool isWriter)
        {
            lock (_lock)
            {
                _writers -= isWriter ? 1 : 0;
                return --_handles == 0;
            }
        }

        public void MoveTo(string path)
        {
            lock (_lock)
            {
                Path = path;
            }
        }

        /// <param name="isGone">Whether the file is known to be gone, see <see cref="IsGone"/>.</param>
        public void Detach(bool isGone)
        {
            lock (_lock)
            {
                IsDetached = true;
                IsGone |= isGone;
            }
        }

        /// <summary>Records a write that ended at <paramref name="end"/>.</summary>
        public void ExtendTo(long end)
        {
            lock (_lock)
            {
                _length = Math.Max(_length ?? 0, end);
                _changes++;
            }
        }

        /// <summary>Records that the file was cut or extended to <paramref name="length"/>.</summary>
        public void SetLength(long length)
        {
            lock (_lock)
            {
                _length = length;
                _changes++;
            }
        }

        /// <summary>
        /// Whether the storage knows the length better than this object, and by which path it can be asked. It does
        /// not if the file has no path any more, or if a handle other than the asking one may have written.
        /// </summary>
        public bool CanLookUp(bool isAskedByWriter, out string path, out int changes)
        {
            lock (_lock)
            {
                path = Path;
                changes = _changes;
                bool hasOtherWriter = _writers > (isAskedByWriter ? 1 : 0);
                return !IsDetached && (_length == null || !hasOtherWriter);
            }
        }

        /// <summary>Takes over a length the storage reported, unless the file was written since it was asked.</summary>
        public void SetLookedUpLength(long length, int changesBefore)
        {
            lock (_lock)
            {
                if (_changes == changesBefore)
                {
                    _length = length;
                }
            }
        }
    }
}
