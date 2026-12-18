namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Lets one call run at a time. Not reentrant, and not bound to a thread. See <see cref="OpenFileState"/> for the order
    /// in which the locks of a vault are taken.
    /// </summary>
    /// <remarks>
    /// Every read and write takes two of these, and a small one needs only some microseconds. A free lock therefore costs
    /// one atomic operation; the semaphore is only for waiting. Who leaves the lock hands it to one that waits.
    /// </remarks>
    internal sealed class TurnLock(StorageCallGuard guard)
    {
        private readonly SemaphoreSlim _handedOver = new(0);
        private int _callers; // the one that has the lock and those that wait for it

        public bool IsTaken => Volatile.Read(ref _callers) != 0;

        /// <summary>Takes the lock only if that needs no waiting.</summary>
        public bool TryEnter() => Interlocked.CompareExchange(ref _callers, 1, 0) == 0;

        /// <summary>Waits on the thread of the caller.</summary>
        /// <exception cref="InvalidOperationException">A callback of the storage would have to wait.</exception>
        public void Enter()
        {
            if (TryEnter())
            {
                return;
            }

            guard.EnsureMayWait();
            if (Interlocked.Increment(ref _callers) > 1)
            {
                _handedOver.Wait();
            }
        }

        /// <exception cref="OperationCanceledException">The lock is not taken then.</exception>
        /// <exception cref="InvalidOperationException">A callback of the storage would have to wait.</exception>
        public ValueTask EnterAsync(CallMode call)
        {
            call.Token.ThrowIfCancellationRequested();
            if (call.IsBlocking)
            {
                Enter();
                return ValueTask.CompletedTask;
            }

            if (TryEnter())
            {
                return ValueTask.CompletedTask;
            }

            guard.EnsureMayWait();
            return Interlocked.Increment(ref _callers) > 1 ? new ValueTask(WaitAsync(call.Token)) : ValueTask.CompletedTask;
        }

        public void Exit()
        {
            if (Interlocked.Decrement(ref _callers) > 0)
            {
                _handedOver.Release();
            }
        }

        private async Task WaitAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _handedOver.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await StopWaitingAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Leaves the queue. If nobody else is left in it, the lock is being handed to this caller in this moment: then it
        /// takes the lock and gives it back.
        /// </summary>
        private async Task StopWaitingAsync()
        {
            int callers = Volatile.Read(ref _callers);
            while (callers > 1)
            {
                int seen = Interlocked.CompareExchange(ref _callers, callers - 1, callers);
                if (seen == callers)
                {
                    return;
                }

                callers = seen;
            }

            await _handedOver.WaitAsync().ConfigureAwait(false);
            Exit();
        }
    }
}
