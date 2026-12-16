using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Forwards every <see cref="IStorage"/> call to a real storage and records the member names, so a test
    /// can see which storage operations a vault decorator asks of the storage below it.
    /// </summary>
    public class RecordingStorageProxy : DispatchProxy
    {
        private readonly ConcurrentQueue<string> _calls = new();
        private IStorage _target = null!;

        public List<string> Calls => _calls.ToList();

        /// <summary>Runs before each call, with the name of the member.</summary>
        public Action<string>? BeforeCall { get; set; }

        /// <summary>Runs after each call has taken effect, with the name of the member. An exception looks like a lost reply.</summary>
        public Action<string>? AfterCall { get; set; }

        private long _bytesWritten;

        /// <summary>Bytes passed to <see cref="IStorage.WriteAsync"/> on the underlying storage.</summary>
        public long BytesWritten => Interlocked.Read(ref _bytesWritten);

        public static IStorage Wrap(IStorage target, out RecordingStorageProxy recorder)
        {
            ArgumentNullException.ThrowIfNull(target);

            IStorage proxy = Create<IStorage, RecordingStorageProxy>();
            recorder = (RecordingStorageProxy)(object)proxy;
            recorder._target = target;
            return proxy;
        }

        public void ClearCalls()
        {
            _calls.Clear();
            Interlocked.Exchange(ref _bytesWritten, 0);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);

            _calls.Enqueue(targetMethod.Name);
            BeforeCall?.Invoke(targetMethod.Name);
            if (targetMethod.Name == nameof(IStorage.WriteAsync) && args is { Length: > 3 } && args[3] is long size)
            {
                Interlocked.Add(ref _bytesWritten, size);
            }

            try
            {
                object? result = targetMethod.Invoke(_target, args);
                if (AfterCall != null)
                {
                    (result as Task)?.GetAwaiter().GetResult();
                    AfterCall(targetMethod.Name);
                }

                return result;
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Throw(exception.InnerException);
                throw;
            }
        }
    }
}
