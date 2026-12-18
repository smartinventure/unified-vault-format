namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Lets one change of the directory structure run at a time: looking for what exists and creating, moving or deleting
    /// it belong together, also a node and its sidecar. Not reentrant. Other processes are not kept out.
    /// It comes last in the order of locks: whoever has it waits for no other one, nor for a reader, and does not save what a
    /// handle holds. It does wait for the storage, and is kept while that creates or moves a file with a long name.
    /// </summary>
    internal sealed class ChangeLock(StorageCallGuard guard)
    {
        private readonly TurnLock _turn = new(guard);
        private long _version;

        /// <summary>
        /// Changes when a change ends. If it is the same before looking at the structure without the lock and after entering,
        /// what was seen is still right.
        /// </summary>
        public long Version => Interlocked.Read(ref _version);

        /// <summary>Waits for other changes. Disposing the result lets the next one run.</summary>
        public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
        {
            await _turn.EnterAsync(CallMode.Async(cancellationToken)).ConfigureAwait(false);
            return new Entered(this);
        }

        private void Exit()
        {
            Interlocked.Increment(ref _version);
            _turn.Exit();
        }

        private sealed class Entered(ChangeLock changes) : IDisposable
        {
            private ChangeLock? _changes = changes;

            public void Dispose() => Interlocked.Exchange(ref _changes, null)?.Exit();
        }
    }
}
