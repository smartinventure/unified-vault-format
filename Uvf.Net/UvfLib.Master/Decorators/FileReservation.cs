namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// The turns of one or several files, open or not, for opening, moving or deleting them: nobody else opens or writes them
    /// until this is disposed. See <see cref="UnderlyingFiles.ReserveAsync"/>.
    /// </summary>
    internal sealed class FileReservation(IReadOnlyDictionary<string, OpenFileReference> files) : IDisposable
    {
        private bool _isDisposed;

        /// <summary>The file that was at one of the reserved paths.</summary>
        public OpenFileState At(string path) => files[OpenFileRegistry.KeyOf(path)].File;

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            foreach (OpenFileReference file in files.Values)
            {
                file.File.Turns.Exit();
                file.Dispose();
            }
        }
    }
}
