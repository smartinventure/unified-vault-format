using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Who may work on an open file. One writer at a time has the turn; opening, moving and deleting the file count as
    /// writing. Readers need no turn. They register the blocks they read, in parallel with each other and with the writer,
    /// which closes the blocks it is about to change. So a reader waits only for a write to the same blocks.
    /// </summary>
    /// <remarks>
    /// A reader has only one range at a time and waits for nothing while it has it. Only the one who has the turn closes
    /// blocks. Therefore the writer never waits for a reader that waits for the writer.
    /// </remarks>
    internal sealed class FileTurns(StorageCallGuard guard)
    {
        private readonly TurnLock _turn = new(guard);
        private readonly object _lock = new();
        private readonly List<BlockRange> _reads = [];
        private readonly List<WaitingRead> _waitingReads = [];
        private BlockRange _closed = BlockRange.None;
        private TaskCompletionSource? _drained;

        public bool IsTaken => _turn.IsTaken;

        /// <summary>Takes the turn. Waits on the thread of the caller.</summary>
        public void Enter() => _turn.Enter();

        public ValueTask EnterAsync(CallMode call) => _turn.EnterAsync(call);

        /// <summary>Takes the turn only if that needs no waiting.</summary>
        public bool TryEnter() => _turn.TryEnter();

        public void Exit()
        {
            Reopen();
            _turn.Exit();
        }

        /// <summary>
        /// Keeps new readers out of these blocks and waits for those that are reading there. Only for the one who has the
        /// turn. The waiting blocks the thread, which can only happen once per file.
        /// </summary>
        /// <exception cref="OperationCanceledException">The blocks are open again.</exception>
        public void Close(BlockRange range, CancellationToken cancellationToken)
        {
            Task drained;
            lock (_lock)
            {
                OpenToWaitingReads(range);
                if (!IsBeingRead(range))
                {
                    return;
                }

                _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                drained = _drained.Task;
            }

            try
            {
                guard.EnsureMayWait();
                drained.Wait(cancellationToken);
            }
            catch
            {
                Reopen();
                throw;
            }
        }

        /// <summary>Lets the readers in again, first those that are waiting. Only for the one who has the turn.</summary>
        public void Reopen()
        {
            if (_closed.IsEmpty)
            {
                return; // nobody else closes blocks, and nobody waits for open ones
            }

            lock (_lock)
            {
                _drained = null;
                OpenToWaitingReads(BlockRange.None);
            }
        }

        /// <summary>Registers the blocks for reading. Waits on the thread of the caller.</summary>
        public void EnterRead(BlockRange range) => Register(range)?.Granted.Task.GetAwaiter().GetResult();

        /// <exception cref="OperationCanceledException">The range is not registered then.</exception>
        public ValueTask EnterReadAsync(BlockRange range, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WaitingRead? read = Register(range);
            return read == null ? ValueTask.CompletedTask : new ValueTask(WaitAsync(read, cancellationToken));
        }

        public void ExitRead(BlockRange range)
        {
            lock (_lock)
            {
                _reads.Remove(range);
                if (_drained != null && !IsBeingRead(_closed))
                {
                    _drained.TrySetResult();
                    _drained = null;
                }
            }
        }

        /// <summary>Returns null if the blocks are registered at once.</summary>
        private WaitingRead? Register(BlockRange range)
        {
            lock (_lock)
            {
                if (!_closed.Overlaps(range))
                {
                    _reads.Add(range);
                    return null;
                }

                guard.EnsureMayWait();
                var read = new WaitingRead(range);
                _waitingReads.Add(read);
                return read;
            }
        }

        private async Task WaitAsync(WaitingRead read, CancellationToken cancellationToken)
        {
            using CancellationTokenRegistration registration = cancellationToken.UnsafeRegister(_ => Cancel(read, cancellationToken), null);
            await read.Granted.Task.ConfigureAwait(false);
        }

        private void Cancel(WaitingRead read, CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                if (!_waitingReads.Remove(read))
                {
                    return; // it has its blocks already
                }
            }

            read.Granted.TrySetCanceled(cancellationToken);
        }

        private void OpenToWaitingReads(BlockRange closed)
        {
            _closed = closed;
            for (int i = _waitingReads.Count - 1; i >= 0; i--)
            {
                WaitingRead read = _waitingReads[i];
                if (!closed.Overlaps(read.Range))
                {
                    _waitingReads.RemoveAt(i);
                    _reads.Add(read.Range);
                    read.Granted.TrySetResult();
                }
            }
        }

        private bool IsBeingRead(BlockRange range)
        {
            foreach (BlockRange read in _reads)
            {
                if (read.Overlaps(range))
                {
                    return true;
                }
            }

            return false;
        }

        private sealed record WaitingRead(BlockRange Range)
        {
            public TaskCompletionSource Granted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
