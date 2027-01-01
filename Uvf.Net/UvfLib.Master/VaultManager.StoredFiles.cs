// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using UvfLib.Core.Uvf;
using UvfLib.Core.V3;
using UvfLib.Master.Common;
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
            CryptorStorageDecoratorBase storage = OpenVaultStorage();
            return IsStoredFileContent(storedPath)
                ? storage.PrepareSiblingAsync(storedPath, newName, cancellationToken)
                : Task.FromResult<string?>(null);
        }

        /// <summary>
        /// The same for a directory: the place for a file that makes a directory reachable under another name in the same
        /// parent. For putting a directory back whose name another one has taken.
        /// </summary>
        /// <param name="directoryFile">See <see cref="StoredFolderPlace.DirectoryFile"/>. It does not have to exist.</param>
        /// <param name="newName">Gets the name of the directory in the vault and returns the other one.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <returns>The path for the directory file; null if the path is none of this vault.</returns>
        /// <exception cref="InvalidOperationException">No vault is open.</exception>
        /// <exception cref="IOException">The storage failed.</exception>
        public Task<string?> PrepareSiblingDirectoryAsync(string directoryFile, Func<string, string> newName, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(directoryFile);
            ArgumentNullException.ThrowIfNull(newName);
            CryptorStorageDecoratorBase storage = OpenVaultStorage();
            return Path.GetFileName(directoryFile) is UvfFolderFiles.Directory or CryptomatorFolderFiles.Directory
                && StoragePaths.DirectoryOf(directoryFile) is { } entry && StoragePaths.DirectoryOf(entry) is not null
                    ? storage.PrepareSiblingDirectoryAsync(entry, newName, cancellationToken)
                    : Task.FromResult<string?>(null);
        }

        /// <summary>
        /// Where a file is stored, whether or not it exists, and which files lead to it. Whoever keeps a changed file for a
        /// later upload can keep those as well: if the directory is deleted in the meantime, the uploaded file would
        /// otherwise be in the storage but in no listing of the vault.
        /// </summary>
        /// <param name="virtualPath">The path of the file in the vault.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="ArgumentException">The path is the root.</exception>
        /// <exception cref="DirectoryNotFoundException">A directory in the path does not exist.</exception>
        /// <exception cref="InvalidOperationException">No vault is open.</exception>
        /// <exception cref="IOException">The storage failed.</exception>
        public Task<StoredFilePlace> FindStoredFileAsync(string virtualPath, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(virtualPath);
            return OpenVaultStorage().FindStoredFileAsync(virtualPath, cancellationToken);
        }

        /// <summary>
        /// The files that a stored file needs beside it, from its path alone. No vault has to be open. For a program that
        /// has a changed file left to upload but no <see cref="StoredFilePlace"/> of it, and must not upload it to where
        /// nobody would find it.
        /// </summary>
        /// <param name="storedPath">The path of a file in the storage below the vault; see <see cref="IsStoredFileContent"/>.</param>
        /// <returns>Null if the path is not one of a file with content.</returns>
        public static StoredFileSurroundings? SurroundingsOf(string storedPath)
        {
            if (!IsStoredFileContent(storedPath) || StoragePaths.DirectoryOf(storedPath) is not { } directory)
            {
                return null;
            }

            string name = storedPath[(storedPath.LastIndexOf('/') + 1)..];
            if (name.EndsWith(Constants.UVF_FILE_EXT, StringComparison.Ordinal))
            {
                return new StoredFileSurroundings(
                    directory,
                    StoragePaths.Combine(directory, UvfFolderFiles.Directory),
                    NameShortening.TryParseShortened(name, out string? hash, out _)
                        ? StoragePaths.Combine(directory, NameShortening.SidecarNameOfHash(hash))
                        : null);
            }

            bool isShortened = name == CryptomatorFolderFiles.Contents && StoragePaths.DirectoryOf(directory) is not null;
            string content = isShortened ? StoragePaths.DirectoryOf(directory)! : directory;
            return new StoredFileSurroundings(
                content,
                StoragePaths.Combine(content, CryptomatorFolderFiles.DirectoryIdBackup),
                isShortened ? StoragePaths.Combine(directory, CryptomatorFolderFiles.InflatedName) : null);
        }

        private CryptorStorageDecoratorBase OpenVaultStorage() =>
            _vaultStorage as CryptorStorageDecoratorBase ?? throw new InvalidOperationException("No vault is open.");
    }
}
