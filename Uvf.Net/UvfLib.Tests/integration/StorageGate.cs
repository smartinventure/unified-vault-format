using System;
using System.Threading;
using System.Threading.Tasks;

namespace UvfLib.Tests.integration
{
    /// <summary>Holds the next call of one kind back, as a storage that hangs does, until the test lets it go on.</summary>
    internal sealed class StorageGate
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _opened = new();
        private int _calls;

        /// <param name="recorder">The storage.</param>
        /// <param name="member">The method of IStorage to hold back, once.</param>
        public StorageGate(RecordingStorageProxy recorder, string member)
        {
            recorder.BeforeCall = name => Pass(name == member);
        }

        /// <param name="recorder">The storage.</param>
        /// <param name="member">The method of IStorage to hold back, once.</param>
        /// <param name="isMeant">Chooses the path.</param>
        public StorageGate(RecordingStorageProxy recorder, string member, Predicate<string> isMeant)
        {
            recorder.BeforePath = (name, path) => Pass(name == member && isMeant(path));
        }

        /// <summary>The call has arrived at the storage.</summary>
        public Task Reached => _reached.Task.WaitAsync(Limit);

        public void Open() => _opened.Set();

        private void Pass(bool isMeant)
        {
            if (isMeant && Interlocked.Increment(ref _calls) == 1)
            {
                _reached.TrySetResult();
                if (!_opened.Wait(Limit))
                {
                    throw new TimeoutException("The test did not open the gate.");
                }
            }
        }
    }
}
