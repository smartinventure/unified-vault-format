using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using StorageLib.Abstractions;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>A vault file open for writing, through the handle API or as a random-write stream.</summary>
    internal sealed class OpenVaultFile
    {
        private readonly IStorage _vault;
        private readonly string _path;
        private readonly IntPtr _handle;
        private readonly Stream? _stream;

        private OpenVaultFile(IStorage vault, string path, IntPtr handle, Stream? stream)
        {
            _vault = vault;
            _path = path;
            _handle = handle;
            _stream = stream;
        }

        /// <summary>Opens the file, which is created if it does not exist.</summary>
        public static async Task<OpenVaultFile> OpenAsync(VaultManager manager, string path, bool asStream)
        {
            IStorage vault = manager.EncryptingStorage;
            if (asStream)
            {
                return new OpenVaultFile(vault, path, IntPtr.Zero, await manager.OpenWriteAsync(path, requestRandomWrite: true));
            }

            return new OpenVaultFile(vault, path, await vault.OpenAsync(path, OpenFlags.ReadWrite | OpenFlags.Create), null);
        }

        public async Task WriteAsync(long offset, byte[] data)
        {
            if (_stream != null)
            {
                _stream.Position = offset;
                await _stream.WriteAsync(data);
                return;
            }

            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                await _vault.WriteAsync(_path, _handle, offset, data.Length, pin.AddrOfPinnedObject());
            }
            finally
            {
                pin.Free();
            }
        }

        public async Task SetLengthAsync(long length)
        {
            if (_stream != null)
            {
                _stream.SetLength(length);
                return;
            }

            await _vault.TruncateAsync(_path, _handle, length);
        }

        public Task FlushAsync() => _stream?.FlushAsync() ?? _vault.FlushToDiskAsync(_path, _handle);

        public Task CloseAsync() => _stream?.DisposeAsync().AsTask() ?? _vault.CloseAsync(_path, _handle);
    }
}
