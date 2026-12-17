using System.Runtime.InteropServices;
using StorageLib.Abstractions;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Reads and writes whole small files through the handle operations of any <see cref="IStorage"/>. These take the
    /// address of a buffer, so the buffer is pinned until the storage is done with it.
    /// </summary>
    internal static class StorageFileContent
    {
        /// <summary>Reads the whole file.</summary>
        /// <exception cref="IOException">The file ended before the size the storage reports for it.</exception>
        public static async Task<byte[]> ReadAsync(IStorage storage, string path, CancellationToken cancellationToken = default)
        {
            FileObject info = await storage.GetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
            return await ReadAsync(storage, path, info.Size, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Reads the whole file, for a caller that already knows its size and has checked it.</summary>
        /// <exception cref="IOException">The file ended before that size.</exception>
        public static async Task<byte[]> ReadAsync(IStorage storage, string path, long size, CancellationToken cancellationToken)
        {
            byte[] content = new byte[size];
            IntPtr fileHandle = await storage.OpenAsync(path, OpenFlags.ReadOnly, cancellationToken).ConfigureAwait(false);
            GCHandle pin = GCHandle.Alloc(content, GCHandleType.Pinned);
            try
            {
                int total = 0;
                while (total < content.Length)
                {
                    int read = await storage.ReadAsync(path, fileHandle, total, content.Length - total, pin.AddrOfPinnedObject() + total, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        throw new IOException($"File '{path}' ended after {total} of {content.Length} bytes.");
                    }

                    total += read;
                }

                return content;
            }
            finally
            {
                pin.Free();
                await storage.CloseAsync(path, fileHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Reads a file from its start until its end, but at most <paramref name="limit"/> bytes, also from a storage that
        /// reads fewer bytes per call than asked for. Returns only the bytes that were read.
        /// </summary>
        public static async Task<byte[]> ReadAtMostAsync(IStorage storage, string path, int limit, CancellationToken cancellationToken)
        {
            byte[] content = new byte[limit];
            IntPtr fileHandle = await storage.OpenAsync(path, OpenFlags.ReadOnly, cancellationToken).ConfigureAwait(false);
            GCHandle pin = GCHandle.Alloc(content, GCHandleType.Pinned);
            try
            {
                int total = 0;
                while (total < content.Length)
                {
                    int read = await storage.ReadAsync(path, fileHandle, total, content.Length - total, pin.AddrOfPinnedObject() + total, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    total += read;
                }

                return content[..total];
            }
            finally
            {
                pin.Free();
                await storage.CloseAsync(path, fileHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Creates the file, or replaces its content.</summary>
        public static Task WriteAsync(IStorage storage, string path, byte[] content, CancellationToken cancellationToken = default) =>
            WriteAsync(storage, path, content, static (_, _) => Task.CompletedTask, cancellationToken);

        /// <summary>Creates the file, or replaces its content, and waits until it is on the physical disk.</summary>
        public static Task WriteToDiskAsync(IStorage storage, string path, byte[] content, CancellationToken cancellationToken = default) =>
            WriteAsync(storage, path, content, (handle, token) => storage.FlushToDiskAsync(path, handle, token), cancellationToken);

        /// <summary>
        /// Creates the file with this content. It appears complete or not at all, and an existing file is never
        /// replaced: the content is written next to it, flushed to the disk and then moved. Without the flush, a power
        /// failure soon afterwards could leave an empty file under the final name.
        /// </summary>
        /// <exception cref="IOException">The file exists, or the storage failed.</exception>
        public static async Task WriteNewAsync(IStorage storage, string path, byte[] content, CancellationToken cancellationToken = default)
        {
            string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await WriteToDiskAsync(storage, temporaryPath, content, cancellationToken).ConfigureAwait(false);
                await storage.MoveAsync(temporaryPath, path, overwrite: false, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await TryDeleteAsync(storage, temporaryPath).ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>Deletes a file if that is possible.</summary>
        public static async Task TryDeleteAsync(IStorage storage, string path)
        {
            try
            {
                await storage.DeleteAsync(path, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The caller reports why the write failed. A temporary file that stays behind is not read, except those of
                // vault.uvf while that is missing, see VaultFileReader.
            }
        }

        private static async Task WriteAsync(
            IStorage storage, string path, byte[] content, Func<IntPtr, CancellationToken, Task> beforeClose, CancellationToken cancellationToken)
        {
            IntPtr fileHandle = await storage.OpenAsync(path, OpenFlags.Create | OpenFlags.WriteOnly | OpenFlags.Truncate, cancellationToken).ConfigureAwait(false);
            GCHandle pin = GCHandle.Alloc(content, GCHandleType.Pinned);
            try
            {
                int total = 0;
                while (total < content.Length)
                {
                    int written = await storage.WriteAsync(path, fileHandle, total, content.Length - total, pin.AddrOfPinnedObject() + total, cancellationToken).ConfigureAwait(false);
                    if (written <= 0)
                    {
                        throw new IOException($"The storage accepted no bytes for '{path}'.");
                    }

                    total += written;
                }

                await beforeClose(fileHandle, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                pin.Free();
                await storage.CloseAsync(path, fileHandle, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
