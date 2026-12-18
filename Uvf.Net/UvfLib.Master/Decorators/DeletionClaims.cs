namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// The content directories whose entries are being deleted. Such a directory cannot be moved, as it would arrive without
    /// its content, nor be deleted a second time. Used with the <see cref="ChangeLock"/>.
    /// </summary>
    internal sealed class DeletionClaims
    {
        private readonly object _lock = new();
        private readonly HashSet<string> _claimed = new(StringComparer.Ordinal);

        /// <summary>Disposing the result ends the claim, which needs no lock.</summary>
        /// <exception cref="IOException">Somebody is deleting the directory.</exception>
        public IDisposable Claim(string contentPath)
        {
            lock (_lock)
            {
                return _claimed.Add(contentPath) ? new Claimed(this, contentPath) : throw IsBeingDeleted();
            }
        }

        /// <exception cref="IOException">Somebody is deleting the directory.</exception>
        public void EnsureFree(string contentPath)
        {
            lock (_lock)
            {
                if (_claimed.Contains(contentPath))
                {
                    throw IsBeingDeleted();
                }
            }
        }

        private static IOException IsBeingDeleted() => new("The directory is being deleted.");

        private sealed class Claimed(DeletionClaims claims, string contentPath) : IDisposable
        {
            public void Dispose()
            {
                lock (claims._lock)
                {
                    claims._claimed.Remove(contentPath);
                }
            }
        }
    }
}
