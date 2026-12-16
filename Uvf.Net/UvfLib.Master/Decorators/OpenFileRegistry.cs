namespace UvfLib.Master.Decorators
{
    /// <summary>The files one vault instance has open, by their current path in the storage below the vault.</summary>
    internal sealed class OpenFileRegistry
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, OpenFileState> _files = new(StringComparer.Ordinal);

        /// <summary>Joins the other handles of the file at <paramref name="path"/>.</summary>
        public OpenFileReference Acquire(string path, bool isWriter)
        {
            lock (_lock)
            {
                string key = KeyOf(path);
                if (!_files.TryGetValue(key, out OpenFileState? file))
                {
                    file = new OpenFileState(path);
                    _files.Add(key, file);
                }

                file.AddHandle(isWriter);
                return new OpenFileReference(this, file, isWriter);
            }
        }

        public void Release(OpenFileReference reference)
        {
            lock (_lock)
            {
                OpenFileState file = reference.File;
                if (file.RemoveHandle(reference.IsWriter) && !file.IsDetached)
                {
                    _files.Remove(KeyOf(file.Path));
                }
            }
        }

        /// <summary>
        /// Follows the move of a file, or of a folder with everything in it. Files that were at the destination were
        /// replaced.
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
                Detach(destination);
                foreach (string key in KeysAtOrBelow(sourceKey))
                {
                    _files.Remove(key, out OpenFileState? file);
                    string newKey = destinationKey + key[sourceKey.Length..];
                    file!.MoveTo(newKey);
                    _files.Add(newKey, file);
                }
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

        /// <summary>The file, or the folder with everything in it, was deleted. A new file at its path is another one.</summary>
        public void Detach(string path)
        {
            lock (_lock)
            {
                foreach (string key in KeysAtOrBelow(KeyOf(path)))
                {
                    _files.Remove(key, out OpenFileState? file);
                    file!.Detach();
                }
            }
        }

        private List<string> KeysAtOrBelow(string key) =>
            _files.Keys.Where(k => k == key || k.StartsWith(key + "/", StringComparison.Ordinal)).ToList();

        private static string KeyOf(string path) => path.Replace('\\', '/');
    }
}
