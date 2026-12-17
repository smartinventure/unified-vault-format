using System.Text;
using StorageLib.Abstractions;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>The .c9s folders of files with shortened names in a Cryptomator v8 vault, written as Cryptomator writes them.</summary>
    /// <param name="storage">The storage below the vault.</param>
    internal sealed class CryptomatorFileFolders(IStorage storage)
    {
        /// <summary>
        /// Makes sure that the folder of a file with a shortened name and its name.c9s exist, before its contents.c9r is
        /// created or moved there. Nothing for a short name. The caller has reserved the file.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task EnsureFolderAsync(CryptomatorStoredFile file, CancellationToken cancellationToken)
        {
            if (!file.IsShortened)
            {
                return;
            }

            if (!await storage.DirectoryExistsAsync(file.Entry, cancellationToken).ConfigureAwait(false))
            {
                await storage.CreateDirectoryAsync(file.Entry, cancellationToken).ConfigureAwait(false);
            }

            if (!await storage.FileExistsAsync(file.InflatedNameFile, cancellationToken).ConfigureAwait(false))
            {
                await StorageFileContent.WriteAsync(storage, file.InflatedNameFile, Encoding.UTF8.GetBytes(file.LongName!), cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
