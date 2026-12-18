namespace UvfLib.Master.Decorators
{
    /// <summary>The files one vault instance has open, by their current path in the storage below the vault.</summary>
    internal sealed class OpenFileRegistry(StorageCallGuard guard)
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, OpenFileState> _files = new(StringComparer.Ordinal);

        /// <summary>
        /// Open files that were detached after a move or deletion failed and the storage did not tell whether they are still
        /// at their path. Whatever the vault does at that path next ends the doubt: they are taken for gone from then on.
        /// Each one stays only until its last handle is closed.
        /// </summary>
        private readonly List<OpenFileState> _uncertain = [];

        /// <summary>Joins the other handles of the file at <paramref name="path"/>.</summary>
        public OpenFileReference Acquire(string path, bool isWriter)
        {
            lock (_lock)
            {
                string key = KeyOf(path);
                if (!_files.TryGetValue(key, out OpenFileState? file))
                {
                    MarkUncertainGone(key); // a new file there, or one about to be moved or deleted
                    file = new OpenFileState(path, guard);
                    _files.Add(key, file);
                }

                file.AddHandle(isWriter);
                return new OpenFileReference(this, file, isWriter);
            }
        }

        /// <summary>
        /// For a storage that gives every handle a content of its own. Such a handle shares nothing, and what the others
        /// do is not its concern.
        /// </summary>
        public OpenFileReference AcquireAlone(string path, bool isWriter)
        {
            var file = new OpenFileState(path, guard);
            file.Detach(isGone: false);
            file.AddHandle(isWriter);
            return new OpenFileReference(this, file, isWriter);
        }

        /// <summary>Whether the reference is still the one for the file at this path.</summary>
        public bool IsAt(OpenFileReference reference, string path)
        {
            lock (_lock)
            {
                return _files.TryGetValue(KeyOf(path), out OpenFileState? file) && file == reference.File;
            }
        }

        public void Release(OpenFileReference reference)
        {
            lock (_lock)
            {
                OpenFileState file = reference.File;
                if (!file.RemoveHandle(reference.IsWriter))
                {
                    return;
                }

                if (file.IsDetached)
                {
                    _uncertain.Remove(file);
                }
                else
                {
                    _files.Remove(KeyOf(file.Path));
                }
            }
        }

        /// <summary>
        /// Follows the move of a file, or of a folder with everything in it. Files that were at the destination were
        /// replaced. Uncertain files at the source or the destination are taken for gone.
        /// </summary>
        public void Move(string source, string destination)
        {
            string sourceKey = KeyOf(source);
            string destinationKey = KeyOf(destination);
            if (sourceKey == destinationKey)
            {
                return;
            }

            lock (_lock)
            {
                Detach(destination, isGone: true);
                MarkUncertainGone(sourceKey);
                foreach (string key in KeysAtOrBelow(sourceKey))
                {
                    _files.Remove(key, out OpenFileState? file);
                    string newKey = destinationKey + key[sourceKey.Length..];
                    file!.MoveTo(newKey);
                    _files.Add(newKey, file);
                }
            }
        }

        /// <summary>Adds a handle to a file that somebody has reserved. It may have been deleted meanwhile.</summary>
        public OpenFileReference Join(OpenFileState file, bool isWriter)
        {
            lock (_lock)
            {
                file.AddHandle(isWriter);
                return new OpenFileReference(this, file, isWriter);
            }
        }

        /// <summary>The open or reserved files at <paramref name="path"/> or, if it is a folder, in it.</summary>
        public IReadOnlyList<OpenFileState> FilesAtOrBelow(string path)
        {
            lock (_lock)
            {
                return KeysAtOrBelow(KeyOf(path)).ConvertAll(key => _files[key]);
            }
        }

        /// <summary>The paths of the open files at <paramref name="path"/> or, if it is a folder, in it.</summary>
        public IReadOnlyList<string> PathsAtOrBelow(string path)
        {
            lock (_lock)
            {
                return KeysAtOrBelow(KeyOf(path));
            }
        }

        /// <summary>
        /// The file, or the folder with everything in it, was deleted, or may have been. A new file at its path is another one.
        /// One that may have been deleted stays uncertain until the vault does something at its path; one that was deleted
        /// takes the uncertain files at or below the path with it.
        /// </summary>
        /// <param name="path">The file or folder.</param>
        /// <param name="isGone">Whether it is known to be gone, see <see cref="OpenFileState.IsGone"/>.</param>
        public void Detach(string path, bool isGone)
        {
            lock (_lock)
            {
                if (isGone)
                {
                    MarkUncertainGone(KeyOf(path));
                }

                foreach (string key in KeysAtOrBelow(KeyOf(path)))
                {
                    _files.Remove(key, out OpenFileState? file);
                    file!.Detach(isGone);
                    if (!isGone)
                    {
                        _uncertain.Add(file);
                    }
                }
            }
        }

        /// <summary>The uncertain files at <paramref name="key"/> or below it are gone. The caller holds the lock.</summary>
        private void MarkUncertainGone(string key)
        {
            foreach (OpenFileState file in _uncertain.Where(file => IsAtOrBelow(KeyOf(file.Path), key)).ToList())
            {
                file.Detach(isGone: true);
                _uncertain.Remove(file);
            }
        }

        private static bool IsAtOrBelow(string path, string key) => path == key || path.StartsWith(key + "/", StringComparison.Ordinal);

        private List<string> KeysAtOrBelow(string key) =>
            _files.Keys.Where(k => IsAtOrBelow(k, key)).ToList();

        public static string KeyOf(string path) => path.Replace('\\', '/');
    }
}
