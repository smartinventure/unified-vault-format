using System;
using System.IO;
using System.Linq;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// During the first lookup the storage below a vault gets, one stored file is hidden, or its folder cannot be
    /// searched. Everything is back before the next call.
    /// </summary>
    internal sealed class MomentaryFault : IDisposable
    {
        private readonly RecordedVault _vault;
        private Action? _undo;
        private bool _done;

        public MomentaryFault(RecordedVault vault, string file, bool hide)
        {
            _vault = vault;
            vault.Recorder.BeforeCall = name =>
            {
                Undo();
                if (!_done && StoredEntries.Lookups.Contains(name))
                {
                    _done = true;
                    _undo = hide ? Hide(file) : Lock(Path.GetDirectoryName(file)!);
                }
            };
        }

        public void Dispose()
        {
            _vault.Recorder.BeforeCall = null;
            Undo();
        }

        private void Undo()
        {
            _undo?.Invoke();
            _undo = null;
        }

        private static Action Hide(string file)
        {
            string hidden = file + ".hidden";
            File.Move(file, hidden);
            return () => File.Move(hidden, file);
        }

        private static Action Lock(string folder)
        {
            if (OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException();
            }

            UnixFileMode mode = File.GetUnixFileMode(folder);
            File.SetUnixFileMode(folder, UnixFileMode.None);
            return () => Restore(folder, mode);
        }

        private static void Restore(string folder, UnixFileMode mode)
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(folder, mode);
            }
        }
    }
}
