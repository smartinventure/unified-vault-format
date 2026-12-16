using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Forwards every <see cref="IStorage"/> call, but lets the garbage collector move all unpinned memory before a
    /// read or write touches the caller's buffer, and reuses the memory it moved away from. An address of a buffer
    /// that is not pinned then no longer points to the buffer.
    /// </summary>
    public class RelocatingStorageProxy : DispatchProxy
    {
        private const int FillerArrays = 20_000;
        private const int FillerSize = 256;

        private IStorage _target = null!;

        /// <summary>The most bytes one read delivers.</summary>
        public long MaxReadSize { get; set; } = long.MaxValue;

        /// <summary>Whether reads report the end of the file right after their first part.</summary>
        public bool EndsAfterFirstRead { get; set; }

        public static IStorage Wrap(IStorage target, out RelocatingStorageProxy relocator)
        {
            ArgumentNullException.ThrowIfNull(target);

            IStorage proxy = Create<IStorage, RelocatingStorageProxy>();
            relocator = (RelocatingStorageProxy)(object)proxy;
            relocator._target = target;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);

            bool isRead = targetMethod.Name == nameof(IStorage.ReadAsync);
            if (isRead || targetMethod.Name == nameof(IStorage.WriteAsync))
            {
                MoveUnpinnedMemory();
            }

            if (isRead)
            {
                if (EndsAfterFirstRead && (long)args![2]! > 0)
                {
                    return System.Threading.Tasks.Task.FromResult(0);
                }

                args![3] = Math.Min((long)args[3]!, MaxReadSize);
            }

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

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MoveUnpinnedMemory()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

            var filler = new byte[FillerArrays][];
            for (int i = 0; i < filler.Length; i++)
            {
                filler[i] = new byte[FillerSize];
                Array.Fill(filler[i], (byte)0xEE);
            }

            GC.KeepAlive(filler);
        }
    }
}
