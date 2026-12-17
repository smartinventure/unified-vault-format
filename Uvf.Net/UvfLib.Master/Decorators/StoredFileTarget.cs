namespace UvfLib.Master.Decorators
{
    /// <summary>A place in the storage where a file is opened or created.</summary>
    /// <param name="path">The path in the storage.</param>
    /// <param name="file">The reserved file. Is disposed with this object.</param>
    /// <param name="gate">Keeps the directory from being removed. Is disposed with this object.</param>
    internal sealed class StoredFileTarget(string path, FileReservation file, IDisposable? gate = null) : IDisposable
    {
        private IDisposable? _change;

        public string Path => path;

        public OpenFileState File => file.At(path);

        /// <summary>
        /// Takes over the change lock, which is released with this object. Only for a file that does not exist and that no
        /// handle has open, as opening another one can wait for its readers.
        /// </summary>
        public void Hold(IDisposable change) => _change = change;

        public void Dispose()
        {
            _change?.Dispose();
            gate?.Dispose();
            file.Dispose();
        }
    }
}
