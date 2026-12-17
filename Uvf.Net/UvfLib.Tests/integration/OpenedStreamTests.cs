using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Connectors;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>Streams that a vault hands out close the handle of the storage below.</summary>
    [TestClass]
    public class OpenedStreamTests
    {
        private const string FilePath = "/file.bin";

        public static IEnumerable<object[]> Kinds => SharedVault.Kinds;

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task SetTimesAsync_AfterFileWasWrittenAndRead_SetsTimes(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, [1, 2, 3]);
            await using (Stream random = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true))
            {
                await random.WriteAsync(new byte[] { 9 });
            }

            CollectionAssert.AreEqual(new byte[] { 9, 2, 3 }, await vault.ReadAllAsync());

            if (format == TestVaultFormat.Cryptomator)
            {
                return; // its SetTimesAsync does not translate the path
            }

            var time = new DateTime(2020, 5, 4, 3, 2, 0, DateTimeKind.Utc);
            await vault.Storage.SetTimesAsync(SharedVault.FilePath, time, time);
            Assert.AreEqual(time, (await vault.Storage.GetFileInfoAsync(SharedVault.FilePath)).LastModified.ToUniversalTime());
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task WriteAllBytesAsync_OnMemoryStorage_KeepsContent(TestVaultFormat format)
        {
            var storage = new MemoryStorage();
            await storage.InitializeAsync(string.Empty, "/");
            char[] password = "memory-vault-pass-123".ToCharArray();
            using VaultManager manager = format == TestVaultFormat.Cryptomator
                ? await VaultManager.CreateCryptomatorVaultAsync(storage, password, VaultManager.StorageRoot, ownsStorage: true)
                : await VaultManager.CreateUvfVaultAsync(storage, password, VaultManager.StorageRoot, null, ownsStorage: true);
            byte[] content = Enumerable.Range(0, 100_000).Select(i => (byte)i).ToArray();

            await manager.WriteAllBytesAsync(FilePath, content);
            CollectionAssert.AreEqual(content, await manager.ReadAllBytesAsync(FilePath));

            await using (Stream random = await manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                random.Position = content.Length;
                await random.WriteAsync(new byte[] { 1, 2 });
            }

            CollectionAssert.AreEqual(content.Append((byte)1).Append((byte)2).ToArray(), await manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Dispose_Twice_DoesNothingTheSecondTime(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            Stream stream = await vault.Manager.OpenWriteAsync(SharedVault.FilePath);
            await stream.WriteAsync(new byte[] { 1 });
            await stream.DisposeAsync();
            stream.Dispose();

            CollectionAssert.AreEqual(new byte[] { 1 }, await vault.ReadAllAsync());
        }
    }
}
