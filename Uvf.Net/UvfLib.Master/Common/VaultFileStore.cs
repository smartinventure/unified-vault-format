// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;
using StorageLib.Abstractions;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Reads and writes the vault's own files (<c>vault.uvf</c>, <c>masterkey.cryptomator</c>,
    /// <c>vault.cryptomator</c>) through the vault's storage, so a vault works on any backend
    /// (local folder, SFTP, rclone, S3) and not only on this computer's disk.
    /// </summary>
    internal sealed class VaultFileStore
    {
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

            byte[] content = new byte[info.Size];
            IntPtr fileHandle = await _storage.OpenAsync(path, OpenFlags.ReadOnly, cancellationToken).ConfigureAwait(false);
            GCHandle pin = GCHandle.Alloc(content, GCHandleType.Pinned);
            try
            {
                int total = 0;
                while (total < content.Length)
                {
                    int read = await _storage.ReadAsync(path, fileHandle, total, content.Length - total, pin.AddrOfPinnedObject() + total, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    total += read;
                }

                if (total != content.Length)
                {
                    throw new IOException($"Vault file '{fileName}' ended after {total} of {content.Length} bytes.");
                }

                return content;
            }
            finally
            {
                pin.Free();
                await _storage.CloseAsync(path, fileHandle, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task WriteAllBytesAsync(string fileName, byte[] content, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);

            string path = PathOf(fileName);
            IntPtr fileHandle = await _storage.OpenAsync(path, OpenFlags.Create | OpenFlags.WriteOnly | OpenFlags.Truncate, cancellationToken).ConfigureAwait(false);
            GCHandle pin = GCHandle.Alloc(content, GCHandleType.Pinned);
            try
            {
                if (content.Length > 0)
                {
                    await _storage.WriteAsync(path, fileHandle, 0, content.Length, pin.AddrOfPinnedObject(), cancellationToken).ConfigureAwait(false);
                }

                await _storage.FlushToDiskAsync(path, fileHandle, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                pin.Free();
                await _storage.CloseAsync(path, fileHandle, cancellationToken).ConfigureAwait(false);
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
