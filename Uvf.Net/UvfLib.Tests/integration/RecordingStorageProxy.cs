using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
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
        private const string MoveArrow = " -> ";

        private readonly ConcurrentQueue<string> _calls = new();
        private readonly ConcurrentQueue<string> _changes = new();
        private readonly ReaderWriterLockSlim _handleTable = new();
        private IStorage _target = null!;

        public List<string> Calls => _calls.ToList();

        /// <summary>
        /// The calls that created, moved or deleted something, with the paths below the vault, e.g.
        /// <c>MoveAsync /d/a -> /d/b</c>. An OpenAsync counts if it can create the file.
        /// </summary>
        public List<string> Changes => _changes.ToList();

        /// <summary>Runs before each call that has a path, with the name of the member and the (first) path.</summary>
        public Action<string, string>? BeforePath { get; set; }

        /// <summary>Runs before each MoveAsync, with the source and the target.</summary>
        public Action<string, string>? BeforeMove { get; set; }

        /// <summary>Runs before each ReadAsync, with the path and the number of bytes that are asked for.</summary>
        public Action<string, long>? BeforeRead { get; set; }

        /// <summary>
        /// Gets the path and the number of bytes a ReadAsync asks for, and returns how many to ask the storage for: a storage
        /// may read fewer bytes than asked for.
        /// </summary>
        public Func<string, long, long>? LimitRead { get; set; }

        /// <summary>Runs before each call, with the name of the member.</summary>
        public Action<string>? BeforeCall { get; set; }

        /// <summary>Runs after each call has taken effect, with the name of the member. An exception looks like a lost reply.</summary>
        public Action<string>? AfterCall { get; set; }

        /// <summary>Whether calls end through the synchronization context of the caller, as in a storage without ConfigureAwait(false).</summary>
        public bool ReturnsToCaller { get; set; }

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
            _changes.Clear();
            Interlocked.Exchange(ref _bytesWritten, 0);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);

            _calls.Enqueue(targetMethod.Name);
            BeforeCall?.Invoke(targetMethod.Name);
            if (args is { Length: > 0 } && args[0] is string path)
            {
                BeforePath?.Invoke(targetMethod.Name, path);
                RecordChange(targetMethod.Name, path, args);
                if (targetMethod.Name == nameof(IStorage.ReadAsync))
                {
                    BeforeRead?.Invoke(path, (long)args[3]!);
                    if (LimitRead != null)
                    {
                        args[3] = LimitRead(path, (long)args[3]!);
                    }
                }

                if (targetMethod.Name == nameof(IStorage.MoveAsync))
                {
                    BeforeMove?.Invoke(path, (string)args[1]!);
                }
            }

            if (targetMethod.Name == nameof(IStorage.WriteAsync) && args is { Length: > 3 } && args[3] is long size)
            {
                Interlocked.Add(ref _bytesWritten, size);
            }

            try
            {
                object? result = InvokeTarget(targetMethod, args);
                if (AfterCall != null)
                {
                    (result as Task)?.GetAwaiter().GetResult();
                    AfterCall(targetMethod.Name);
                }

                return ReturnsToCaller ? ReturnToCaller(result) : result;
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Throw(exception.InnerException);
                throw;
            }
        }

        /// <summary>
        /// LocalStorage of StorageLib 2.2.1 looks up handles in a dictionary without a lock, so a call can miss its handle
        /// while another file is opened or closed. It does so before its first await; opening and closing stay away meanwhile.
        /// </summary>
        private object? InvokeTarget(MethodInfo method, object?[]? args)
        {
            if (method.Name is not (nameof(IStorage.OpenAsync) or nameof(IStorage.CloseAsync)))
            {
                _handleTable.EnterReadLock();
                try
                {
                    return method.Invoke(_target, args);
                }
                finally
                {
                    _handleTable.ExitReadLock();
                }
            }

            _handleTable.EnterWriteLock();
            try
            {
                object? result = method.Invoke(_target, args);
                (result as Task)?.ContinueWith(_ => { }, TaskScheduler.Default).Wait(); // the caller gets the error
                return result;
            }
            finally
            {
                _handleTable.ExitWriteLock();
            }
        }

        private static object? ReturnToCaller(object? result)
        {
            if (result is not Task task)
            {
                return result;
            }

            Type type = task.GetType();
            while (type != typeof(Task) && !(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)))
            {
                type = type.BaseType!;
            }

            return type == typeof(Task) || type.GetGenericArguments()[0].Name == "VoidTaskResult"
                ? EndInContextAsync(task)
                : typeof(RecordingStorageProxy).GetMethod(nameof(EndWithResultInContextAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(type.GetGenericArguments()).Invoke(null, [task]);
        }

        private static async Task EndInContextAsync(Task task)
        {
            await Task.Yield();
            await task;
        }

        private static async Task<T> EndWithResultInContextAsync<T>(Task<T> task)
        {
            await Task.Yield();
            return await task;
        }

        private void RecordChange(string member, string path, object?[] args)
        {
            bool isChange = member switch
            {
                nameof(IStorage.OpenAsync) => args[1] is OpenFlags flags && (flags & OpenFlags.Create) != 0,
                nameof(IStorage.CreateDirectoryAsync) or nameof(IStorage.DeleteAsync) => true,
                nameof(IStorage.DeleteDirectoryAsync) or nameof(IStorage.MoveAsync) => true,
                _ => false,
            };
            if (isChange)
            {
                _changes.Enqueue($"{member} {path}" + (member == nameof(IStorage.MoveAsync) ? MoveArrow + args[1] : string.Empty));
            }
        }
    }
}
