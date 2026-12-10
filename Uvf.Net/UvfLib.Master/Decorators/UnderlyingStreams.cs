using StorageLib.Abstractions;
using StorageLib.Connectors;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Gives the crypto streams a <see cref="Stream"/> over a handle of the storage below a vault.
    /// </summary>
    internal static class UnderlyingStreams
    {
        /// <summary>
        /// Only <see cref="LocalStorage"/> and <see cref="MemoryStorage"/> hand out <see cref="FileHandle"/>
        /// contexts. The handle of any other storage is just a number and must never be turned back into an object,
        /// so those files are reached through the storage's own handle operations.
        /// </summary>
        public static Stream Open(UnderlyingFile file, StorageHandleOwnership ownership)
        {
            if (file.Storage is LocalStorage or MemoryStorage)
            {
                return FileHandle.FromContext(file.Handle)?.Stream
                    ?? throw new InvalidOperationException("Could not retrieve stream from underlying storage handle");
            }

            return new StorageHandleStream(file, ownership);
        }
    }
}
