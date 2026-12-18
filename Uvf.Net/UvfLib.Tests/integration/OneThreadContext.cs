using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace UvfLib.Tests.integration
{
    /// <summary>A thread that runs everything that was awaited on it, as the one of a user interface does.</summary>
    internal sealed class OneThreadContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        /// <summary>What comes after the thread has ended is never run, as with a closed window.</summary>
        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _queue.Add((d, state));
            }
            catch (InvalidOperationException)
            {
            }
        }

        /// <summary>Runs the code on a new thread with this context.</summary>
        public static Task RunAsync(Func<Task> main)
        {
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    new OneThreadContext().Run(main);
                    ended.SetResult();
                }
                catch (Exception ex)
                {
                    ended.SetException(ex);
                }
            }) { IsBackground = true };
            thread.Start();
            return ended.Task;
        }

        private void Run(Func<Task> main)
        {
            SetSynchronizationContext(this);
            Task task = main();
            task.ContinueWith(_ => _queue.CompleteAdding(), TaskScheduler.Default);
            foreach ((SendOrPostCallback callback, object? state) in _queue.GetConsumingEnumerable())
            {
                callback(state);
            }

            task.GetAwaiter().GetResult();
        }
    }
}
