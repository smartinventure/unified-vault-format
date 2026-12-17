using System.Runtime.CompilerServices;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// The synchronization context or task scheduler of a caller, such as the one thread of a user interface. A call that has
    /// a lock of the vault must not need it to go on: that thread may be waiting for the same lock, or for the call.
    /// </summary>
    /// <remarks>
    /// ConfigureAwait(false) in this library is not enough for that. The storage below may go back to the context in which it
    /// is called, and while nothing had to be waited for, that is still the one of the caller.
    /// </remarks>
    internal static class CallerContext
    {
        private static bool IsDefault => SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default;

        /// <summary>
        /// Awaited at the beginning of each method that takes a lock: the rest of it runs on the thread pool if the caller has
        /// a context. Otherwise it just goes on.
        /// </summary>
        public static ConfiguredTaskAwaitable LeaveAsync() =>
            Task.CompletedTask.ConfigureAwait(IsDefault ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);

        /// <summary>
        /// Hides the synchronization context from what the calling method calls, for synchronous calls, which stay on their
        /// thread. Only for an async method: the context is back when that returns to its caller.
        /// </summary>
        public static void Hide()
        {
            if (SynchronizationContext.Current is not null)
            {
                SynchronizationContext.SetSynchronizationContext(null);
            }
        }
    }
}
