using System.Text;
using StorageLib.Abstractions;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// The .c9s folders of files with shortened names in a Cryptomator v8 vault, written, moved and deleted as Cryptomator
    /// does (<c>CryptoFileSystemImpl</c>). Files that may be open go through <see cref="UnderlyingFiles"/>; the caller has
    /// reserved them.
    /// </summary>
    /// <param name="storage">The storage below the vault.</param>
    /// <param name="links">Deletes folders without following links.</param>
    /// <param name="files">The open files of the vault.</param>
    internal sealed class CryptomatorFileFolders(IStorage storage, StorageLinks links, UnderlyingFiles files)
    {
        /// <summary>
        /// Makes sure that the folder of a file with a shortened name and its name.c9s exist, before its contents.c9r is
        /// created or moved there. Nothing for a short name. An existing name.c9s of the right size is left as it is.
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

            // One that an interruption left empty or cut is written again; Cryptomator writes it on every change.
            byte[] longName = Encoding.UTF8.GetBytes(file.LongName!);
            FileObject? found = await storage.TryGetFileInfoAsync(file.InflatedNameFile, cancellationToken).ConfigureAwait(false);
            if (found is null || found.IsDirectory || found.Size != longName.Length)
            {
                await StorageFileContent.WriteAsync(storage, file.InflatedNameFile, longName, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Moves the file with the ciphertext to the other name, into a new .c9s folder if that one is shortened, then
        /// deletes the .c9s folder of a shortened old name. An interruption leaves the file at one of the names, and at
        /// most a .c9s folder without contents.c9r, which no listing shows and the next use of its name removes.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task MoveAsync(CryptomatorStoredFile source, CryptomatorStoredFile destination, bool overwrite, CancellationToken cancellationToken)
        {
            await EnsureFolderAsync(destination, cancellationToken).ConfigureAwait(false);
            await files.MoveAsync(source.File, destination.File, overwrite, cancellationToken).ConfigureAwait(false);
            if (source.IsShortened)
            {
                await DeleteFolderAsync(source.Entry, CancellationToken.None).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Deletes a file that exists. For a shortened name, contents.c9r goes first: that takes the file out of the vault.
        /// Its folder goes afterwards with everything in it, also files of others, as Cryptomator deletes it; where links
        /// can't be recognized, a file there that this library does not write stops the deletion before the first change.
        /// A folder that is a link of the file system is deleted as a link.
        /// </summary>
        /// <exception cref="IOException">The storage failed, or something in the folder can't be deleted safely.</exception>
        public async Task DeleteAsync(CryptomatorStoredFile file, CancellationToken cancellationToken)
        {
            if (!file.IsShortened)
            {
                await files.DeleteAsync(file.Entry, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (await links.IsLinkedFolderAsync(file.Entry, cancellationToken).ConfigureAwait(false))
            {
                await files.DeleteAsync(file.Entry, () => links.DeleteLinkedFolderAsync(file.Entry, cancellationToken)).ConfigureAwait(false);
                return;
            }

            await links.EnsureFolderCanBeDeletedAsync(file.Entry, CryptomatorFolderFiles.IsOwn, cancellationToken).ConfigureAwait(false);
            await files.DeleteAsync(file.File, cancellationToken).ConfigureAwait(false);
            await DeleteFolderAsync(file.Entry, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>Deletes a .c9s folder with everything in it, as Cryptomator does, without following links.</summary>
        private Task DeleteFolderAsync(string folder, CancellationToken cancellationToken)
            => files.DeleteAsync(folder, () => links.DeleteFolderAsync(folder, CryptomatorFolderFiles.IsOwn, cancellationToken));
    }
}
