namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Knows whether the current code was called by the storage below the vault while the vault waits for that storage. Such
    /// code may use the vault, but not wait for a lock there: the one who has the lock may be waiting for this code.
    /// One instance per vault, as the storage below a vault can be a vault, too.
    /// </summary>
    internal sealed class StorageCallGuard
    {
        private readonly AsyncLocal<Scope?> _current = new();

        /// <summary>
        /// Begins a call to the storage, for the calling method and what it calls. An async method that uses this must do so
        /// itself, as the mark ends with the method. The storage does not see the context of the caller, see
        /// <see cref="CallerContext"/>.
        /// </summary>
        public IDisposable Begin()
        {
            CallerContext.Hide();
            var scope = new Scope();
            _current.Value = scope;
            return scope;
        }

        /// <summary>Called by a lock that is taken, before it waits.</summary>
        /// <exception cref="InvalidOperationException">This is a callback of the storage.</exception>
        public void EnsureMayWait()
        {
            if (_current.Value is { IsActive: true })
            {
                throw new InvalidOperationException("A callback of the storage cannot wait for the vault that called the storage.");
            }
        }

        private sealed class Scope : IDisposable
        {
            private volatile bool _isActive = true;

            public bool IsActive => _isActive;

            public void Dispose() => _isActive = false;
        }
    }
}
