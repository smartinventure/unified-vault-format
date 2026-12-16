namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Lets one change of the directory structure run at a time: looking for what exists and creating, moving or deleting
    /// it belong together, also a node and its sidecar. Not reentrant. Other processes are not kept out.
    /// </summary>
    internal sealed class ChangeLock
    {
        private readonly SemaphoreSlim _semaphore = new(1, 1);

        /// <summary>Waits for other changes. Disposing the result lets the next one run.</summary>
        public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new Entered(_semaphore);
        }

        private sealed class Entered(SemaphoreSlim semaphore) : IDisposable
        {
            private SemaphoreSlim? _semaphore = semaphore;

            public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
        }
    }
}
