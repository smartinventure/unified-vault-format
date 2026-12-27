using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using StorageLib.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// How long one read of an encrypted file in the storage below a vault may take. Off by default. A storage on a network
    /// mount can block a read for good (an rclone mount whose server lost a file loops forever, seen 2026-12-26), and then
    /// the caller hangs and, with it, every caller after it. With a limit, a read that does not return in time fails with an
    /// <see cref="IOException"/> and the file is marked stalled, so its later reads fail at once; other files go on.
    /// </summary>
    /// <remarks>
    /// The storage cannot be interrupted, so the late read goes on in the background until the storage returns. It reads
    /// into its own native buffer, freed only when it returns, never into the caller's memory, which may be reused by then.
    /// </remarks>
    internal sealed class BackingReadLimit
    {
        /// <summary>Why a read failed that did not return in time.</summary>
        public const string TimedOutMessage = "The storage did not deliver a part of the encrypted file in time.";

        private readonly ConcurrentDictionary<string, bool> _stalled = new(StringComparer.Ordinal);
        private long _timeoutTicks;

        /// <summary>
        /// Whether a read of the encrypted file at <paramref name="path"/> did not return in time. The storage may still be
        /// stuck in it, so the file is not read again while the vault is open; other files are.
        /// </summary>
        public bool IsStalled(string path) => _stalled.ContainsKey(path);

        /// <summary>The longest one read may take; null for no limit.</summary>
        public TimeSpan? Timeout
        {
            get
            {
                long ticks = Interlocked.Read(ref _timeoutTicks);
                return ticks > 0 ? TimeSpan.FromTicks(ticks) : null;
            }
            set
            {
                if (value is { } limit)
                {
                    ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);
                }

                Interlocked.Exchange(ref _timeoutTicks, value?.Ticks ?? 0);
            }
        }

        /// <summary>Reads like <see cref="IStorage.ReadAsync"/>, within the limit.</summary>
        /// <exception cref="TimeoutException">The read did not return in time.</exception>
        public async Task<int> ReadAsync(UnderlyingFile file, long offset, int count, IntPtr destination, CancellationToken cancellationToken)
        {
            if (Timeout is not { } limit)
            {
                return await file.Storage.ReadAsync(file.Path, file.Handle, offset, count, destination, cancellationToken).ConfigureAwait(false);
            }

            IntPtr own = Marshal.AllocHGlobal(count);
            Task<int> reading;
            try
            {
                reading = Task.Run(() => file.Storage.ReadAsync(file.Path, file.Handle, offset, count, own, CancellationToken.None), CancellationToken.None);
            }
            catch
            {
                Marshal.FreeHGlobal(own);
                throw;
            }

            Task finished = await Task.WhenAny(reading, Task.Delay(limit, cancellationToken)).ConfigureAwait(false);
            if (finished != reading)
            {
                _stalled[file.Path] = true;
                _ = reading.ContinueWith(_ => Marshal.FreeHGlobal(own), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException(TimedOutMessage);
            }

            try
            {
                int read = await reading.ConfigureAwait(false);
                CopyRead(own, destination, read, count);
                return read;
            }
            finally
            {
                Marshal.FreeHGlobal(own);
            }
        }

        /// <summary>
        /// Reads <paramref name="destination"/>.Length bytes with <paramref name="readInto"/>, which reads into the buffer it
        /// is given, within the limit, for a caller that cannot wait asynchronously. The limit must be set.
        /// </summary>
        /// <exception cref="TimeoutException">The read did not return in time; <paramref name="path"/> is stalled now.</exception>
        public int Read(string path, Span<byte> destination, Func<IntPtr, int, int> readInto)
        {
            TimeSpan limit = Timeout ?? throw new InvalidOperationException("No read limit is set.");
            int count = destination.Length;
            IntPtr own = Marshal.AllocHGlobal(Math.Max(count, 1));
            Task<int> reading;
            try
            {
                reading = Task.Run(() => readInto(own, count), CancellationToken.None);
            }
            catch
            {
                Marshal.FreeHGlobal(own);
                throw;
            }

            if (!HasEnded(reading, limit))
            {
                _stalled[path] = true;
                _ = reading.ContinueWith(_ => Marshal.FreeHGlobal(own), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw new TimeoutException(TimedOutMessage);
            }

            try
            {
                int read = reading.GetAwaiter().GetResult();
                CopyRead(own, destination, read);
                return read;
            }
            finally
            {
                Marshal.FreeHGlobal(own);
            }
        }

        private static bool HasEnded(Task reading, TimeSpan limit)
        {
            try
            {
                return reading.Wait(limit);
            }
            catch (AggregateException)
            {
                return true; // failed in time; GetResult throws the storage's own exception
            }
        }

        private static unsafe void CopyRead(IntPtr from, Span<byte> to, int read)
        {
            if (read > 0)
            {
                new ReadOnlySpan<byte>((void*)from, Math.Min(read, to.Length)).CopyTo(to);
            }
        }

        private static unsafe void CopyRead(IntPtr from, IntPtr to, int read, int count)
        {
            if (read <= 0)
            {
                return;
            }

            int length = Math.Min(read, count);
            Buffer.MemoryCopy((void*)from, (void*)to, count, length);
        }
    }
}
