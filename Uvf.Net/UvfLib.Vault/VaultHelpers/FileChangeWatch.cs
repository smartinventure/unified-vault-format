using System.Diagnostics;
using System.Security.Cryptography;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Decides how long to wait for a UVF file that is invalid right now. Another handle may be in the middle of a
    /// write, so waiting goes on while the file changes. A file that stays the same is damaged.
    /// </summary>
    internal sealed class FileChangeWatch
    {
        /// <summary>How long a single write may stall. This is also what opening a damaged file costs.</summary>
        private const int MAX_UNCHANGED_MS = 250;
        private const int MAX_TOTAL_MS = 2000;
        private const int FIRST_DELAY_MS = 1;
        private const int MAX_DELAY_MS = 5;

        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private long _lastChangeMs;
        private long _lastLength = -1;
        private byte[]? _lastHash;
        private int _delayMs = FIRST_DELAY_MS;

        /// <summary>
        /// Takes what was just seen of the file (ciphertext). Returns true after a short wait if it is worth looking
        /// again, false if it is time to give up.
        /// </summary>
        public bool WaitForChange(long fileLength, ReadOnlySpan<byte> seen)
        {
            byte[] hash = SHA256.HashData(seen);
            long now = _elapsed.ElapsedMilliseconds;
            if (fileLength != _lastLength || _lastHash == null || !hash.AsSpan().SequenceEqual(_lastHash))
            {
                _lastLength = fileLength;
                _lastHash = hash;
                _lastChangeMs = now;
            }

            if (now - _lastChangeMs >= MAX_UNCHANGED_MS || now >= MAX_TOTAL_MS)
            {
                return false;
            }

            Thread.Sleep(_delayMs);
            _delayMs = Math.Min(_delayMs * 2, MAX_DELAY_MS);
            return true;
        }
    }
}
