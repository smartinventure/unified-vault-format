// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using StorageLib.Abstractions;
using UvfLib.Core.Api;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Reads and writes the vault's own files (<c>vault.uvf</c>, <c>masterkey.cryptomator</c>,
    /// <c>vault.cryptomator</c>) through the vault's storage, so a vault works on any backend
    /// (local folder, SFTP, rclone, S3) and not only on this computer's disk.
    /// </summary>
    internal sealed class VaultFileStore
    {
        private const string TemporarySuffix = ".tmp";

        private readonly IStorage _storage;
        private readonly string _vaultBasePath;

        public VaultFileStore(IStorage storage, string vaultBasePath)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            _storage = storage;
            _vaultBasePath = vaultBasePath;
        }

        public string PathOf(string fileName) => PathNormalizer.CombineWithMountPoint(_vaultBasePath, fileName);

        public async Task<bool> ExistsAsync(string fileName, CancellationToken cancellationToken = default)
        {
            FileObject? info = await _storage.TryGetFileInfoAsync(PathOf(fileName), cancellationToken).ConfigureAwait(false);
            return info != null && !info.IsDirectory;
        }

        public async Task<byte[]> ReadAllBytesAsync(string fileName, CancellationToken cancellationToken = default)
        {
            string path = PathOf(fileName);
            FileObject? info = await _storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
            if (info == null || info.IsDirectory)
            {
                throw new FileNotFoundException($"Vault file not found: {fileName}", fileName);
            }

            return await StorageFileContent.ReadAsync(_storage, path, cancellationToken).ConfigureAwait(false);
        }

        public async Task WriteAllBytesAsync(string fileName, byte[] content, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);

            await StorageFileContent.WriteToDiskAsync(_storage, PathOf(fileName), content, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Fails if the file exists, and also if that can't be determined.</summary>
        /// <exception cref="IOException">The file exists, or the storage failed.</exception>
        public async Task EnsureMissingAsync(string fileName, CancellationToken cancellationToken = default)
        {
            if (await _storage.TryGetFileInfoAsync(PathOf(fileName), cancellationToken).ConfigureAwait(false) is not null)
            {
                throw new IOException($"The folder already contains a vault: {fileName} exists.");
            }
        }

        /// <summary>Creates the file and waits until it is on the disk. An existing file is never replaced.</summary>
        /// <exception cref="IOException">The file exists, or the storage failed.</exception>
        public async Task CreateAsync(string fileName, byte[] content, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            await EnsureMissingAsync(fileName, cancellationToken).ConfigureAwait(false);
            await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);
            await StorageFileContent.WriteNewToDiskAsync(_storage, PathOf(fileName), content, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Replaces the file, or creates it. The content is written to a file next to it, flushed to the disk and then
        /// moved over the old one, so there is always a complete file.
        /// </summary>
        /// <exception cref="IOException">The storage failed. The old file is still there.</exception>
        public Task ReplaceAsync(string fileName, byte[] content, CancellationToken cancellationToken)
            => ReplaceAsync(fileName, content, static () => Task.CompletedTask, cancellationToken);

        /// <summary>
        /// Like <see cref="ReplaceAsync(string, byte[], CancellationToken)"/>, but only if the file still has the
        /// expected content.
        /// </summary>
        /// <remarks>
        /// Storages can't compare and replace in one step. The comparison is the last thing before the move, so what
        /// remains is the time of one move: if somebody else replaces the file exactly then, their change is lost.
        /// </remarks>
        /// <exception cref="VaultFileChangedException">The file has another content. Nothing was replaced.</exception>
        /// <exception cref="IOException">
        /// The storage failed. Normally the old file is still there. If the storage can't be read either, the new one may
        /// have taken its place.
        /// </exception>
        public async Task ReplaceAsync(string fileName, byte[] expected, byte[] content, CancellationToken cancellationToken)
        {
            try
            {
                await ReplaceAsync(fileName, content, EnsureExpectedAsync, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not VaultFileChangedException)
            {
                // The move may have taken effect although the reply got lost.
                if (!await HasContentAsync(fileName, content).ConfigureAwait(false))
                {
                    throw;
                }
            }

            async Task EnsureExpectedAsync()
            {
                byte[] current = await ReadAllBytesAsync(fileName, cancellationToken).ConfigureAwait(false);
                if (!current.AsSpan().SequenceEqual(expected))
                {
                    throw new VaultFileChangedException();
                }
            }
        }

        private async Task ReplaceAsync(string fileName, byte[] content, Func<Task> beforeMove, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(content);
            string temporaryPath = PathOf(fileName + TemporarySuffix);
            try
            {
                await StorageFileContent.WriteToDiskAsync(_storage, temporaryPath, content, cancellationToken).ConfigureAwait(false);

                // The name is always the same, so another process may have written to the file as well.
                byte[] written = await StorageFileContent.ReadAsync(_storage, temporaryPath, cancellationToken).ConfigureAwait(false);
                if (!written.AsSpan().SequenceEqual(content))
                {
                    throw new IOException($"The storage did not keep the new content of {fileName}.");
                }

                await beforeMove().ConfigureAwait(false);
                await _storage.MoveAsync(temporaryPath, PathOf(fileName), overwrite: true, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await StorageFileContent.TryDeleteAsync(_storage, temporaryPath).ConfigureAwait(false);
                throw;
            }
        }

        private async Task<bool> HasContentAsync(string fileName, byte[] content)
        {
            try
            {
                byte[] current = await ReadAllBytesAsync(fileName, CancellationToken.None).ConfigureAwait(false);
                return current.AsSpan().SequenceEqual(content);
            }
            catch (Exception)
            {
                return false; // the caller reports the first error
            }
        }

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
