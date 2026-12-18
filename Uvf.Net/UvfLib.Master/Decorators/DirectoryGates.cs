namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Keeps a content directory from being removed while a file is created in it: the file would be reported as stored but
    /// belong to no directory, as some storages create a missing folder on the way. Nobody waits here. Who comes second
    /// gets an error.
    /// </summary>
    internal sealed class DirectoryGates
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, int> _creators = new(StringComparer.Ordinal);
        private readonly HashSet<string> _closed = new(StringComparer.Ordinal);
        private long _removals;

        /// <summary>
        /// Changes when a removal begins and when it ends. A path that was resolved before and entered afterwards is still
        /// right if this is the same.
        /// </summary>
        public long Removals => Interlocked.Read(ref _removals);

        /// <summary>Until the result is disposed, the directory is not removed.</summary>
        /// <exception cref="DirectoryNotFoundException">It is being removed.</exception>
        public IDisposable EnterToCreate(string contentPath)
        {
            contentPath = Normalize(contentPath);
            lock (_lock)
            {
                if (_closed.Contains(contentPath))
                {
                    throw new DirectoryNotFoundException($"The directory is being deleted: {contentPath}");
                }

                _creators[contentPath] = _creators.GetValueOrDefault(contentPath) + 1;
            }

            return new Entered(() => Leave(contentPath));
        }

        /// <summary>Until the result is disposed, nobody creates a file in the directory.</summary>
        /// <exception cref="IOException">Somebody is doing that.</exception>
        public IDisposable CloseToRemove(string contentPath)
        {
            contentPath = Normalize(contentPath);
            lock (_lock)
            {
                if (_creators.ContainsKey(contentPath) || !_closed.Add(contentPath))
                {
                    throw new IOException("The directory is not empty. Something is being created in it.");
                }

                _removals++;
            }

            return new Entered(() => Open(contentPath));
        }

        /// <summary>
        /// Like <see cref="CloseToRemove"/>, for a directory that is deleted only if it is empty: a file that is being
        /// created in it counts as content.
        /// </summary>
        /// <exception cref="UvfLib.Core.Api.DirectoryNotEmptyException">Somebody is creating a file in it.</exception>
        public IDisposable CloseToRemoveEmpty(string contentPath)
        {
            try
            {
                return CloseToRemove(contentPath);
            }
            catch (IOException ex)
            {
                throw new UvfLib.Core.Api.DirectoryNotEmptyException(ex.Message);
            }
        }

        private static string Normalize(string contentPath) => Path.TrimEndingDirectorySeparator(OpenFileRegistry.KeyOf(contentPath));

        private void Leave(string contentPath)
        {
            lock (_lock)
            {
                int others = _creators[contentPath] - 1;
                if (others > 0)
                {
                    _creators[contentPath] = others;
                }
                else
                {
                    _creators.Remove(contentPath);
                }
            }
        }

        private void Open(string contentPath)
        {
            lock (_lock)
            {
                _closed.Remove(contentPath);
                _removals++; // while the directory was being removed, its path could still be found
            }
        }

        private sealed class Entered(Action leave) : IDisposable
        {
            private Action? _leave = leave;

            public void Dispose() => Interlocked.Exchange(ref _leave, null)?.Invoke();
        }
    }
}
