// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Globalization;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Reads and writes the vault's own files (<c>vault.uvf</c>, <c>masterkey.cryptomator</c>,
    /// <c>vault.cryptomator</c>) through the vault's storage, so a vault works on any backend
    /// (local folder, SFTP, rclone, S3) and not only on this computer's disk.
    /// </summary>
    internal sealed class VaultFileStore
    {
        /// <summary>
        /// The largest of these files that is read. They are read whole into memory, so one that a damaged file system or
        /// a crafted stick reports as huge must not be. The spec sets no limit; this library writes at most 1000
        /// recipients (<see cref="JweFile.MaxRecipients"/>) with user IDs of up to 128 characters: measured, 760 bytes for
        /// a password user and 930 for a key-pair user, so up to about 0.9 MiB, plus about 70 bytes per seed. The limit
        /// leaves room above that. A
        /// Cryptomator key or configuration file has well under 1 KiB.
        /// </summary>
        public const int MaxFileSize = 4 * 1024 * 1024;

        /// <summary>The files of which each one shows that the folder has a Cryptomator vault.</summary>
        private static readonly string[] CryptomatorFileNames =
        {
            VaultManager.CryptomatorMasterkeyFileName, VaultManager.CryptomatorVaultConfigFileName,
        };

        private readonly IStorage _storage;
        private readonly string _vaultBasePath;

        public VaultFileStore(IStorage storage, string vaultBasePath)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            _storage = storage;
            _vaultBasePath = StoragePaths.BaseOf(vaultBasePath);
        }

        public string PathOf(string fileName) => StoragePaths.Combine(_vaultBasePath, fileName);

        public async Task<bool> ExistsAsync(string fileName, CancellationToken cancellationToken = default)
        {
            FileObject? info = await _storage.TryGetFileInfoAsync(PathOf(fileName), cancellationToken).ConfigureAwait(false);
            return info != null && !info.IsDirectory;
        }

        /// <exception cref="FileNotFoundException">There is no such file.</exception>
        /// <exception cref="InvalidVaultFileException">The file is larger than <see cref="MaxFileSize"/>.</exception>
        public async Task<byte[]> ReadAllBytesAsync(string fileName, CancellationToken cancellationToken = default)
        {
            string path = PathOf(fileName);
            FileObject? info = await _storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
            if (info == null || info.IsDirectory)
            {
                throw new FileNotFoundException($"Vault file not found: {fileName}", fileName);
            }

            return await ReadCappedAsync(fileName, path, info.Size, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Fails for a file larger than <see cref="MaxFileSize"/>, which is never read.</summary>
        /// <exception cref="InvalidVaultFileException">The file is too large.</exception>
        public static void EnsureNotTooLarge(string fileName, long size)
        {
            if (size > MaxFileSize)
            {
                throw new InvalidVaultFileException(
                    $"{fileName} has {size} bytes, more than the {MaxFileSize} that any such file has. It is not read.");
            }
        }

        private async Task<byte[]> ReadCappedAsync(string fileName, string path, long size, CancellationToken cancellationToken)
        {
            EnsureNotTooLarge(fileName, size);
            return await StorageFileContent.ReadAsync(_storage, path, size, cancellationToken).ConfigureAwait(false);
        }

        public async Task WriteAllBytesAsync(string fileName, byte[] content, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);

            await StorageFileContent.WriteToDiskAsync(_storage, PathOf(fileName), content, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Creates a file of a new vault, see <see cref="StorageFileContent.WriteNewAsync"/>. An existing one is never
        /// replaced, except in the moment between the check and the move of a storage that can't do both in one step.
        /// </summary>
        /// <exception cref="VaultExistsException">Somebody else has created the file.</exception>
        public async Task WriteNewAsync(string fileName, byte[] content)
        {
            ArgumentNullException.ThrowIfNull(content);
            await EnsureBaseDirectoryAsync().ConfigureAwait(false);
            try
            {
                await StorageFileContent.WriteNewAsync(_storage, PathOf(fileName), content).ConfigureAwait(false);
            }
            catch (Exception)
            {
                byte[]? found = await ReadIfPossibleAsync(fileName).ConfigureAwait(false);
                if (found is not null && !found.AsSpan().SequenceEqual(content))
                {
                    throw new VaultExistsException(fileName);
                }

                throw;
            }
        }

        /// <summary>Deletes the file if that is possible, but only if it has this content.</summary>
        public async Task TryDeleteAsync(string fileName, byte[] content)
        {
            byte[]? found = await ReadIfPossibleAsync(fileName).ConfigureAwait(false);
            if (found is not null && found.AsSpan().SequenceEqual(content))
            {
                await TryDeleteAsync(fileName).ConfigureAwait(false);
            }
        }

        // For the handling of an error, which is the one to report.
        private async Task<byte[]?> ReadIfPossibleAsync(string fileName)
        {
            try
            {
                return await TryReadAllBytesAsync(fileName, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The content, or null if the storage says that there is no such file. Other errors are thrown.</summary>
        /// <exception cref="InvalidVaultFileException">The file is larger than <see cref="MaxFileSize"/>.</exception>
        public async Task<byte[]?> TryReadAllBytesAsync(string fileName, CancellationToken cancellationToken)
        {
            string path = PathOf(fileName);
            if (await IsMissingAsync(path, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            try
            {
                FileObject info = await _storage.GetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
                return await ReadCappedAsync(fileName, path, info.Size, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Somebody may have moved it away just now.
                if (await IsMissingAsync(path, cancellationToken).ConfigureAwait(false))
                {
                    return null;
                }

                throw;
            }
        }

        /// <summary>The names of the files that interrupted or running replacements of a file have written.</summary>
        public async Task<IReadOnlyList<string>> ListTemporaryFilesAsync(string fileName, CancellationToken cancellationToken)
        {
            string directory = PathNormalizer.NormalizeVirtualPath(_vaultBasePath);
            try
            {
                IEnumerable<FileObject> entries = await _storage.ReadDirAsync(directory, true, cancellationToken).ConfigureAwait(false);
                return entries
                    .Where(entry => !entry.IsDirectory && VaultTemporaryFile.IsNameFor(fileName, entry.Filename))
                    .Select(entry => entry.Filename)
                    .Order(StringComparer.Ordinal)
                    .ToArray();
            }
            catch (DirectoryNotFoundException)
            {
                return Array.Empty<string>();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (await IsMissingAsync(directory, cancellationToken).ConfigureAwait(false))
                {
                    return Array.Empty<string>();
                }

                throw;
            }
        }

        /// <summary>Creates the file and waits until it is on the disk. An existing file is never replaced.</summary>
        /// <exception cref="IOException">
        /// The file exists, or a file of an interrupted save does, or the storage failed.
        /// </exception>
        public async Task CreateAsync(string fileName, byte[] content, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            await EnsureMissingAsync(fileName, cancellationToken).ConfigureAwait(false);
            await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);
            await new VaultFileReplacement(this, fileName, content).CreateAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Fails if the folder has a vault of any format, or if that can't be determined. Only of vault.uvf, the files of
        /// interrupted saves count: they can hold its only copy. Those of the Cryptomator files never do, because the old
        /// file stays until a complete new one takes its place.
        /// </summary>
        /// <exception cref="VaultExistsException">There is a file of a UVF or Cryptomator vault.</exception>
        /// <exception cref="IOException">There is a file of an interrupted save of vault.uvf, or the storage failed.</exception>
        public async Task EnsureNoVaultAsync(CancellationToken cancellationToken = default)
        {
            await EnsureMissingAsync(VaultManager.UvfVaultFileName, cancellationToken).ConfigureAwait(false);
            foreach (string fileName in CryptomatorFileNames)
            {
                if (!await IsMissingAsync(PathOf(fileName), cancellationToken).ConfigureAwait(false))
                {
                    throw new VaultExistsException(fileName);
                }
            }
        }

        /// <summary>Fails if the file or one of an interrupted save exists, and also if that can't be determined.</summary>
        /// <exception cref="VaultExistsException">The file exists.</exception>
        /// <exception cref="IOException">There is a file of an interrupted save, or the storage failed.</exception>
        public async Task EnsureMissingAsync(string fileName, CancellationToken cancellationToken = default)
        {
            if (!await IsMissingAsync(PathOf(fileName), cancellationToken).ConfigureAwait(false))
            {
                throw new VaultExistsException(fileName);
            }

            IReadOnlyList<string> temporaryFiles = await ListTemporaryFilesAsync(fileName, cancellationToken).ConfigureAwait(false);
            if (temporaryFiles.Count == 0)
            {
                return;
            }

            var incomplete = new List<string>();
            foreach (string name in temporaryFiles)
            {
                try
                {
                    byte[]? content = await TryReadAllBytesAsync(name, cancellationToken).ConfigureAwait(false);
                    if (content is not null && !UvfVaultFile.HasValidForm(content))
                    {
                        incomplete.Add(name);
                    }
                }
                catch (InvalidVaultFileException)
                {
                    incomplete.Add(name); // too large to be one
                }
            }

            var cause = new VaultFileMissingException(temporaryFiles, incomplete);
            throw new IOException($"No vault was created in this folder. {cause.Message}", cause);
        }

        /// <summary>
        /// Replaces or creates the file with one for which no earlier version counts any more. Right before the move, the
        /// previous content is kept in a backup (<see cref="CreateBackupAsync"/>), and files of interrupted saves are renamed
        /// (<see cref="SetAsideTemporaryFilesAsync"/>).
        /// </summary>
        /// <param name="fileName">The name of the file.</param>
        /// <param name="previous">The content that the file must still have, or null if it must be missing.</param>
        /// <param name="content">The new content.</param>
        /// <exception cref="VaultFileChangedException">The file has another content.</exception>
        /// <exception cref="IOException">The storage failed. The message says if the new file has to be kept.</exception>
        public Task RecoverAsync(string fileName, byte[]? previous, byte[] content)
            => new VaultFileReplacement(this, fileName, content).RecoverAsync(previous);

        /// <summary>
        /// Replaces the file, but only if it still has the expected content. See <see cref="VaultFileReplacement"/>.
        /// </summary>
        /// <exception cref="VaultFileChangedException">The file has another content.</exception>
        /// <exception cref="IOException">The storage failed. The message says if the new file has to be kept.</exception>
        public Task ReplaceAsync(string fileName, byte[] expected, byte[] content, CancellationToken cancellationToken)
            => new VaultFileReplacement(this, fileName, content).ReplaceAsync(expected, cancellationToken);

        /// <summary>
        /// Keeps a content in <c>&lt;fileName&gt;.&lt;UTC time&gt;.&lt;32 hex digits&gt;.bak</c>, on the disk. No existing file
        /// is replaced.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public Task CreateBackupAsync(string fileName, byte[] content)
        {
            string time = DateTime.UtcNow.ToString(VaultManager.BackupTimestampFormat, CultureInfo.InvariantCulture);
            return StorageFileContent.WriteNewAsync(_storage, PathOf($"{fileName}.{time}.{Guid.NewGuid():N}.bak"), content, CancellationToken.None);
        }

        /// <summary>
        /// Gives the files of interrupted saves another name, so that none of them is ever put in place of a missing vault
        /// file. They are kept, because deleting can't be undone.
        /// </summary>
        /// <param name="fileName">The name of the vault file.</param>
        /// <param name="except">The name of the temporary file that stays.</param>
        /// <exception cref="IOException">One of them can't be renamed.</exception>
        public async Task SetAsideTemporaryFilesAsync(string fileName, string except)
        {
            foreach (string name in await ListTemporaryFilesAsync(fileName, CancellationToken.None).ConfigureAwait(false))
            {
                if (name == except)
                {
                    continue;
                }

                try
                {
                    await MoveAsync(name, VaultTemporaryFile.SetAsideNameFor(name), overwrite: false).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Its saver may have finished or given up meanwhile.
                    if (!await IsMissingAsync(PathOf(name), CancellationToken.None).ConfigureAwait(false))
                    {
                        throw new IOException($"{name}, a file of an interrupted save, could not be renamed. {fileName} was not changed.", ex);
                    }
                }
            }
        }

        /// <summary>Moves a file within the vault's folder. Not atomic if it overwrites.</summary>
        public Task MoveAsync(string source, string destination, bool overwrite)
            => _storage.MoveAsync(PathOf(source), PathOf(destination), overwrite, CancellationToken.None);

        /// <summary>Deletes a file if that is possible.</summary>
        public Task TryDeleteAsync(string fileName) => StorageFileContent.TryDeleteAsync(_storage, PathOf(fileName));

        /// <summary>See <see cref="VaultFileLocks"/>.</summary>
        public Task<IDisposable> LockAsync(CancellationToken cancellationToken)
            => VaultFileLocks.EnterAsync(_storage, PathNormalizer.NormalizeVirtualPath(_vaultBasePath), cancellationToken);

        private async Task<bool> IsMissingAsync(string path, CancellationToken cancellationToken)
            => await _storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false) is null;

        public async Task EnsureBaseDirectoryAsync(CancellationToken cancellationToken = default)
        {
            string normalized = PathNormalizer.NormalizeVirtualPath(_vaultBasePath);
            if (normalized == PathNormalizer.VirtualRoot
                || await _storage.DirectoryExistsAsync(normalized, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await StorageDirectory.CreateWithParentsAsync(_storage, normalized, cancellationToken).ConfigureAwait(false);
        }
    }
}
