using StorageLib.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>One handle's share in an <see cref="OpenFileState"/>. Disposed when the handle is closed.</summary>
    internal sealed class OpenFileReference(OpenFileRegistry registry, OpenFileState file, bool isWriter) : IDisposable
    {
        private bool _isOpening = true;
        private bool _isDisposed;

        public OpenFileState File => file;

        public bool IsWriter => isWriter;

        /// <summary>From now on a handle that can write does not ask the storage for the length any more.</summary>
        public void CompleteOpening() => _isOpening = false;

        /// <summary>Asks the storage for the length, if it can know better.</summary>
        public async Task LookUpLengthAsync(IStorage storage, CancellationToken cancellationToken)
        {
            bool mayAsk = _isOpening || !isWriter;
            if (mayAsk && file.CanLookUp(isWriter, out string path, out int changes))
            {
                FileObject info = await storage.GetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
                file.SetLookedUpLength(info.Size, changes);
            }
        }

        public void Dispose()
        {
            if (!_isDisposed)
            {
                _isDisposed = true;
                registry.Release(this);
            }
        }
    }
}
