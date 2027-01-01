// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using UvfLib.Core.Uvf;
using UvfLib.Core.V3;
using UvfLib.Master.Decorators;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        // For programs that work on the encrypted files below the vault, such as a cache or a sync tool.

        /// <summary>
        /// Whether a file in the storage holds the content of a file in a vault, judged by its name alone. Everything else is
        /// part of the structure: the key files, the files that describe directories and links, and those with long names.
        /// There must never be a second version of one of these beside it, and a file below them is unreachable without them.
        /// </summary>
        /// <param name="storedPath">A path in the storage below the vault.</param>
        public static bool IsStoredFileContent(string storedPath)
        {
            ArgumentNullException.ThrowIfNull(storedPath);
            string name = storedPath[(storedPath.LastIndexOf('/') + 1)..];
            return name.EndsWith(Constants.UVF_FILE_EXT, StringComparison.Ordinal)
                ? name is not (UvfVaultFileName or UvfFolderFiles.Directory or UvfFolderFiles.Symlink) && !NameShortening.IsSidecar(name)
                : name.EndsWith(CryptomatorFolderFiles.EncryptedSuffix, StringComparison.Ordinal)
                    && name is not (CryptomatorFolderFiles.Directory or CryptomatorFolderFiles.DirectoryIdBackup or CryptomatorFolderFiles.Symlink);
        }

        /// <summary>
        /// Finds the place in the storage for another version of a file, in the same directory of the vault and under another
        /// name. Encrypted names are bound to their directory and cannot be changed in the storage: a renamed file would be
        /// left out of every listing. If the new name is long, what makes it readable is written. The file itself is not
        /// touched, and whether the new name is taken is not checked.
        /// </summary>
        /// <param name="storedPath">The path of a file in the storage below the vault; see <see cref="IsStoredFileContent"/>.</param>
        /// <param name="newName">Gets the name of the file in the vault and returns the other one.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <returns>The path in the storage to copy or move the other version to; null if the path is no file of this vault.</returns>
        /// <exception cref="InvalidOperationException">No vault is open.</exception>
        /// <exception cref="IOException">The storage failed.</exception>
        public Task<string?> PrepareSiblingAsync(string storedPath, Func<string, string> newName, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(storedPath);
            ArgumentNullException.ThrowIfNull(newName);
            if (_vaultStorage is not CryptorStorageDecoratorBase storage)
            {
                throw new InvalidOperationException("No vault is open.");
            }

            return IsStoredFileContent(storedPath)
                ? storage.PrepareSiblingAsync(storedPath, newName, cancellationToken)
                : Task.FromResult<string?>(null);
        }
    }
}
