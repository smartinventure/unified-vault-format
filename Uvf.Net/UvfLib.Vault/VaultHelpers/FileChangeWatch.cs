using System.Security.Cryptography;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Decides how long to wait for a UVF file that is invalid right now. Another handle may be in the middle of a
    /// write, so waiting goes on while the file changes. A file that stays the same is damaged.
    /// </summary>
    internal sealed class FileChangeWatch
    {
        private readonly FileChangeTiming _timing;
        private TimeSpan _delay;
        private long? _firstSeen;
        private long _lastChange;
        private long _lastLength;
        private byte[]? _lastHash;

        public FileChangeWatch(FileChangeTiming timing)
        {
            ArgumentNullException.ThrowIfNull(timing);
            _timing = timing;
            _delay = timing.FirstDelay;
        }

        /// <summary>
        /// Takes what was just seen of the file (ciphertext). Returns true after a short wait if it is worth looking
        /// again, false if it is time to give up.
        /// </summary>
        public bool WaitForChange(long fileLength, ReadOnlySpan<byte> seen)
        {
            byte[] hash = SHA256.HashData(seen);
            long now = _timing.Clock.GetTimestamp();
            _firstSeen ??= now;
            if (_lastHash == null || fileLength != _lastLength || !hash.AsSpan().SequenceEqual(_lastHash))
            {
                _lastLength = fileLength;
                _lastHash = hash;
                _lastChange = now;
            }

            if (_timing.Clock.GetElapsedTime(_lastChange, now) >= _timing.MaxUnchanged
                || _timing.Clock.GetElapsedTime(_firstSeen.Value, now) >= _timing.MaxTotal)
            {
                return false;
            }

            _timing.Sleep(_delay);
            _delay = _delay * 2 < _timing.MaxDelay ? _delay * 2 : _timing.MaxDelay;
            return true;
        }
    }
}
