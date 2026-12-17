namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// How a call waits and works. A synchronous call does both on the thread of the caller, so that it needs no thread of
    /// the pool. An asynchronous one waits without a thread and works on the pool, as the crypto streams are synchronous.
    /// </summary>
    internal readonly record struct CallMode
    {
        /// <summary>A synchronous call. It cannot be cancelled.</summary>
        public static readonly CallMode Blocking = new() { IsBlocking = true };

        public bool IsBlocking { get; private init; }

        public CancellationToken Token { get; private init; }

        /// <summary>An asynchronous call. Cancelling ends its waiting, but not the work once it has begun.</summary>
        public static CallMode Async(CancellationToken token) => new() { Token = token };

        public ValueTask<T> RunAsync<T>(Func<T> work) => IsBlocking ? new(work()) : new(Task.Run(work));

        public ValueTask RunAsync(Action work)
        {
            if (!IsBlocking)
            {
                return new(Task.Run(work));
            }

            work();
            return ValueTask.CompletedTask;
        }
    }
}
