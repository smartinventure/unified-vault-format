using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>The lock that both the calls of a handle and the turns of a file use.</summary>
    [TestClass]
    public class TurnLockTests
    {
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(15);

        [TestMethod]
        public async Task EnterAsync_CancelledWhileItWaits_NextOneGetsTheLock()
        {
            var turn = new TurnLock(new StorageCallGuard());
            turn.Enter();
            using var cancellation = new CancellationTokenSource();
            Task cancelled = turn.EnterAsync(CallMode.Async(cancellation.Token)).AsTask();
            Task next = turn.EnterAsync(CallMode.Async(CancellationToken.None)).AsTask();

            cancellation.Cancel();

            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => cancelled);
            Assert.IsFalse(next.IsCompleted);
            turn.Exit();
            await next.WaitAsync(Soon);
            Assert.IsTrue(turn.IsTaken);
            turn.Exit();
            Assert.IsFalse(turn.IsTaken);
        }

        [TestMethod]
        public async Task EnterAsync_CancelledAtTheMomentOfTheHandOver_LockIsNeitherLostNorDoubled()
        {
            const int Callers = 6;
            const int Rounds = 4000;
            var turn = new TurnLock(new StorageCallGuard());
            int inside = 0;
            int errors = 0;

            async Task EnterOftenAsync(int caller)
            {
                var random = new Random(caller);
                for (int i = 0; i < Rounds; i++)
                {
                    using var cancellation = new CancellationTokenSource();
                    ValueTask entering = turn.EnterAsync(CallMode.Async(cancellation.Token));
                    if (random.Next(2) == 0)
                    {
                        Thread.SpinWait(random.Next(50));
                        cancellation.Cancel();
                    }

                    try
                    {
                        await entering;
                    }
                    catch (OperationCanceledException)
                    {
                        continue;
                    }

                    errors += Interlocked.Increment(ref inside) == 1 ? 0 : 1;
                    Thread.SpinWait(random.Next(50));
                    Interlocked.Decrement(ref inside);
                    turn.Exit();
                }
            }

            await Task.WhenAll(Enumerable.Range(0, Callers).Select(i => Task.Run(() => EnterOftenAsync(i)))).WaitAsync(Soon);

            Assert.AreEqual(0, errors);
            Assert.IsFalse(turn.IsTaken);
        }
    }
}
