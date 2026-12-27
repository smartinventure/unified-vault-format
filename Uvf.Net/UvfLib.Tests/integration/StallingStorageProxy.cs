using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Forwards every <see cref="IStorage"/> call, but can hang the reads of one file the way a network mount does whose
    /// server lost it (the read never returns until <see cref="Release"/>), or end them early with 0 bytes.
    /// </summary>
    public class StallingStorageProxy : DispatchProxy
    {
        private readonly ManualResetEventSlim _released = new(false);
        private IStorage _target = null!;

        /// <summary>Reads of encrypted files whose path contains this hang (null: none).</summary>
        public string? StallPathPart { get; set; }

        /// <summary>Reads at a position above 0 of files whose path contains this return 0 bytes (null: none).</summary>
        public string? EndEarlyPathPart { get; set; }

        /// <summary>The encrypted file read last.</summary>
        public string? LastReadPath { get; private set; }

        /// <summary>How many reads hang right now.</summary>
        public int Hanging => Volatile.Read(ref _hanging);

        /// <summary>The path of every file opened in the storage, in order.</summary>
        public ConcurrentQueue<string> Opened { get; } = new();

        private int _hanging;

        public static IStorage Wrap(IStorage target, out StallingStorageProxy proxy)
        {
            ArgumentNullException.ThrowIfNull(target);
            IStorage storage = Create<IStorage, StallingStorageProxy>();
            proxy = (StallingStorageProxy)(object)storage;
            proxy._target = target;
            return storage;
        }

        /// <summary>Lets every hanging read go on.</summary>
        public void Release() => _released.Set();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IStorage.OpenAsync) && args![0] is string opened)
            {
                Opened.Enqueue(opened);
            }

            if (targetMethod.Name == nameof(IStorage.ReadAsync) && args![0] is string path)
            {
                LastReadPath = path;
                if (EndEarlyPathPart is { } early && path.Contains(early, StringComparison.Ordinal) && (long)args[2]! > 0)
                {
                    return Task.FromResult(0);
                }

                if (StallPathPart is { } stall && path.Contains(stall, StringComparison.Ordinal))
                {
                    return HangThenRead(targetMethod, args);
                }
            }

            return Forward(targetMethod, args);
        }

        /// <summary>Blocks a thread like a read stuck in the kernel, then reads into the buffer it was given.</summary>
        private Task<int> HangThenRead(MethodInfo targetMethod, object?[] args) => Task.Run(() =>
        {
            Interlocked.Increment(ref _hanging);
            _released.Wait();
            Interlocked.Decrement(ref _hanging);
            return ((Task<int>)Forward(targetMethod, args)!).GetAwaiter().GetResult();
        });

        private object? Forward(MethodInfo targetMethod, object?[]? args)
        {
            try
            {
                return targetMethod.Invoke(_target, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Throw(exception.InnerException);
                throw;
            }
        }
    }
}
