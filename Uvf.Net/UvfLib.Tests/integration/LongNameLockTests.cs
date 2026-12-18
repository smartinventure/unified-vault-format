using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Decorators;
using static UvfLib.Tests.integration.FileTurnScene;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Creating, moving and deleting a file with a long name are changes of the structure. A call on the content of one that
    /// hangs must not hold up the changes elsewhere all the same.
    /// </summary>
    [TestClass]
    public class LongNameLockTests
    {
        private const string ShortPath = "/short";
        private static readonly string LongPath = "/" + new string('n', 180);

        public static IEnumerable<object[]> Cases =>
            from format in new[] { TestVaultFormat.Uvf, TestVaultFormat.Cryptomator }
            from isLong in new[] { false, true }
            select new object[] { format, isLong };

        private static string PathFor(bool isLong) => isLong ? LongPath : ShortPath;

        private static async Task<SharedVault> CreateAsync(TestVaultFormat format, string path)
        {
            SharedVault vault = await SharedVault.CreateAsync(format, TestStorageKind.Numbered);
            await vault.Manager.WriteAllBytesAsync(path, TestContent.Filled(4 * 32768, 9));
            return vault;
        }

        private static async Task<bool> CanChangeElsewhereAsync(SharedVault vault)
        {
            Task change = vault.Storage.CreateDirectoryAsync("/elsewhere");
            return await Task.WhenAny(change, Task.Delay(TimeSpan.FromSeconds(3))) == change;
        }

        /// <summary>Cryptomator opens files with long names only as streams.</summary>
        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf, false)]
        [DataRow(TestVaultFormat.Uvf, true)]
        [DataRow(TestVaultFormat.Cryptomator, false)]
        public Task OpenAsync_TruncatedWhileAReaderHangs_ChangesElsewhereGoOn(TestVaultFormat format, bool isLong) =>
            OverwriteWhileAReaderHangsAsync(format, PathFor(isLong), async (storage, path) =>
                await storage.CloseAsync(path, await storage.OpenAsync(path, OpenFlags.ReadWrite | OpenFlags.Create | OpenFlags.Truncate)));

        [DataTestMethod]
        [DynamicData(nameof(Cases))]
        public Task WriteAllBytesAsync_WhileAReaderHangs_ChangesElsewhereGoOn(TestVaultFormat format, bool isLong) =>
            OverwriteWhileAReaderHangsAsync(format, PathFor(isLong), (storage, path) =>
                ((CryptorStorageDecoratorBase)storage).WriteAllBytesAsync(path, TestContent.Filled(5, 2)));

        private static async Task OverwriteWhileAReaderHangsAsync(TestVaultFormat format, string path, Func<IStorage, string, Task> overwrite)
        {
            await using SharedVault vault = await CreateAsync(format, path);
            await using Stream reader = await vault.Manager.OpenReadAsync(path);
            reader.Position = 3 * 32768;
            await reader.ReadAsync(new byte[10]);
            reader.Position = 0;
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.ReadAsync));
            Task read = Task.Run(() => reader.ReadAsync(new byte[10]).AsTask());
            await gate.Reached;
            Task overwriting = Task.Run(() => overwrite(vault.Storage, path));
            await AssertWaitsAsync(overwriting);

            bool canChange = await CanChangeElsewhereAsync(vault);

            gate.Open();
            await read.WaitAsync(Soon);
            await overwriting.WaitAsync(Soon);
            Assert.IsTrue(canChange, "a change elsewhere waits for a reader of this file");
        }

        /// <summary>Cryptomator replaces files with long names, but cannot change them.</summary>
        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf, false)]
        [DataRow(TestVaultFormat.Uvf, true)]
        [DataRow(TestVaultFormat.Cryptomator, false)]
        public async Task MoveAsync_SavingTheContentHangs_ChangesElsewhereGoOn(TestVaultFormat format, bool isLong)
        {
            string path = PathFor(isLong);
            await using SharedVault vault = await CreateAsync(format, path);
            Stream writer = await vault.Manager.OpenWriteAsync(path, requestRandomWrite: true);
            await writer.WriteAsync(TestContent.Filled(10, 1));
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task move = Task.Run(() => vault.Storage.MoveAsync(path, path + "2", overwrite: false));
            await gate.Reached;

            bool canChange = await CanChangeElsewhereAsync(vault);

            gate.Open();
            await move.WaitAsync(Soon);
            await writer.DisposeAsync();
            Assert.IsTrue(canChange, "a change elsewhere waits for the content of this file");
            TestContent.AssertContent(
                TestContent.Join(TestContent.Filled(10, 1), TestContent.Filled((4 * 32768) - 10, 9)),
                await vault.Manager.ReadAllBytesAsync(path + "2"));
        }
    }
}
