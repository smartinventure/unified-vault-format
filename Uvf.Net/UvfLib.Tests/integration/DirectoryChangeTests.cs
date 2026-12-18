using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Uvf;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>Files are created and directories moved while somebody else deletes the directory.</summary>
    [TestClass]
    public class DirectoryChangeTests
    {
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(15);
        private static readonly byte[] Content = [1, 2, 3];
        private static readonly string LongName = new('n', 180); // is shortened in both formats

        public static IEnumerable<object[]> Formats => [[TestVaultFormat.Uvf], [TestVaultFormat.Cryptomator]];

        public static IEnumerable<object[]> FormatsAndNames =>
        [
            [TestVaultFormat.Uvf, "new.bin"],
            [TestVaultFormat.Uvf, LongName],
            [TestVaultFormat.Cryptomator, "new.bin"],
            [TestVaultFormat.Cryptomator, LongName],
        ];

        /// <summary>Folders of a vault that are written in an unusual way. On Windows, <c>\</c> is a separator too.</summary>
        public static IEnumerable<object[]> FormatsAndBases =>
            from TestVaultFormat format in new[] { TestVaultFormat.Uvf, TestVaultFormat.Cryptomator }
            from string basePath in OperatingSystem.IsWindows() ? new[] { "/vault//", @"vault\", @"\my\vault\" } : ["/vault//", "/my//vault"]
            select new object[] { format, basePath };

        private static Task<RecordedVault> CreateAsync(TestVaultFormat format, params string[] directories)
            => CreateInAsync(VaultManager.StorageRoot, format, directories);

        private static async Task<RecordedVault> CreateInAsync(string basePath, TestVaultFormat format, params string[] directories)
        {
            RecordedVault vault = await RecordedVault.CreateAsync(format, basePath: basePath);
            foreach (string directory in directories)
            {
                await vault.Manager.EncryptingStorage.CreateDirectoryAsync(directory);
            }

            return vault;
        }

        /// <summary>Not one of the small files that are read to find a directory.</summary>
        private static bool IsContent(string path) => Path.GetFileName(path) is not ("dir.uvf" or "dir.c9r" or "name.c9s");

        private static int CountContent(RecordedVault vault)
            => vault.PhysicalFiles().Count(path => IsContent(path) && Path.GetFileName(path) != "dirid.c9r" && !NameShortening.IsSidecar(Path.GetFileName(path)));

        /// <summary>Runs two calls at the same time that cannot both succeed. Returns whether the second one did.</summary>
        private static async Task<bool> FinishAsync(StorageGate gate, Task second)
        {
            bool isFinished = await Task.WhenAny(second, Task.Delay(300)) == second;
            gate.Open();
            try
            {
                await second.WaitAsync(Soon);
                return true;
            }
            catch (IOException) when (isFinished || second.IsFaulted)
            {
                return false;
            }
        }

        [DataTestMethod]
        [DynamicData(nameof(FormatsAndNames))]
        public async Task DeleteDirectoryAsync_WhileAFileIsCreatedInIt_FileIsNotLost(TestVaultFormat format, string name)
        {
            await using RecordedVault vault = await CreateAsync(format, "/d");
            await AssertNotLostWhileDeletedAsync(vault, name);
        }

        /// <summary>Deletes the folder "/d" while a file is created in it.</summary>
        private static async Task AssertNotLostWhileDeletedAsync(RecordedVault vault, string name)
        {
            IStorage storage = vault.Manager.EncryptingStorage;
            int before = CountContent(vault);
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.OpenAsync), IsContent);
            Task create = Task.Run(() => vault.Manager.WriteAllBytesAsync($"/d/{name}", Content));
            await gate.Reached;

            bool isDeleted = await FinishAsync(gate, Task.Run(() => storage.DeleteDirectoryAsync("/d")));
            await create.WaitAsync(Soon);

            Assert.IsFalse(isDeleted && await storage.DirectoryExistsAsync("/d"), "deleted, but still there");
            Assert.AreEqual(isDeleted ? before : before + 1, CountContent(vault), "a file that belongs to no directory");
            if (!isDeleted)
            {
                CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync($"/d/{name}"));
                Assert.AreEqual(1, (await storage.ReadDirAsync("/d")).Count());
            }
        }

        /// <summary>Both must mean the same directory, however the folder of the vault is written.</summary>
        [DataTestMethod]
        [DynamicData(nameof(FormatsAndBases))]
        public async Task DeleteDirectoryAsync_WhileAFileIsCreatedInItInAnUnusualBase_FileIsNotLost(TestVaultFormat format, string basePath)
        {
            await using RecordedVault vault = await CreateInAsync(basePath, format, "/d");
            await AssertNotLostWhileDeletedAsync(vault, "new.bin");
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task WriteAllBytesAsync_WhileTheDirectoryIsRemoved_LeavesNoOrphan(TestVaultFormat format)
        {
            await using RecordedVault vault = await CreateAsync(format);
            int before = vault.PhysicalFiles().Length;
            IStorage storage = vault.Manager.EncryptingStorage;
            await storage.CreateDirectoryAsync("/d");
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.DeleteDirectoryAsync));
            Task delete = Task.Run(() => storage.DeleteDirectoryAsync("/d"));
            await gate.Reached;

            Task create = Task.Run(() => storage.OpenAsync("/d/new.bin", OpenFlags.ReadWrite | OpenFlags.Create));
            Assert.IsFalse(await FinishAsync(gate, create), "created in a directory that is being deleted");
            await delete.WaitAsync(Soon);

            Assert.IsFalse(await storage.DirectoryExistsAsync("/d"));
            Assert.AreEqual(before, vault.PhysicalFiles().Length, string.Join(Environment.NewLine, vault.PhysicalFiles()));
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task DeleteDirectoryAsync_WhileAFileIsMovedIntoIt_FileIsNotLost(TestVaultFormat format)
        {
            await using RecordedVault vault = await CreateAsync(format, "/d");
            IStorage storage = vault.Manager.EncryptingStorage;
            await vault.Manager.WriteAllBytesAsync("/f", Content);
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.MoveAsync));
            Task move = Task.Run(() => storage.MoveAsync("/f", "/d/f", overwrite: false));
            await gate.Reached;

            Assert.IsFalse(await FinishAsync(gate, Task.Run(() => storage.DeleteDirectoryAsync("/d"))));
            await move.WaitAsync(Soon);

            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/d/f"));
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task MoveAsync_OverADirectoryInWhichAFileIsCreated_FileIsNotLost(TestVaultFormat format)
        {
            await using RecordedVault vault = await CreateAsync(format, "/empty", "/source");
            IStorage storage = vault.Manager.EncryptingStorage;
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.OpenAsync), IsContent);
            Task create = Task.Run(() => vault.Manager.WriteAllBytesAsync("/empty/new.bin", Content));
            await gate.Reached;

            Assert.IsFalse(await FinishAsync(gate, Task.Run(() => storage.MoveAsync("/source", "/empty", overwrite: true))));
            await create.WaitAsync(Soon);

            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/empty/new.bin"));
            Assert.IsTrue(await storage.DirectoryExistsAsync("/source"));
        }

        [TestMethod]
        public async Task MoveAsync_OutOfADirectoryThatIsDeleted_MovesAllOrNothing()
        {
            await using RecordedVault vault = await CreateAsync(TestVaultFormat.Uvf, "/d", "/d/a", "/d/b");
            IStorage storage = vault.Manager.EncryptingStorage;
            foreach (string name in new[] { "a", "b" })
            {
                await vault.Manager.WriteAllBytesAsync($"/d/{name}/1", Content);
                await vault.Manager.WriteAllBytesAsync($"/d/{name}/2", Content);
            }

            var gate = new StorageGate(vault.Recorder, nameof(IStorage.DeleteAsync)); // the first file in a or b
            Task delete = Task.Run(() => storage.DeleteDirectoryAsync("/d"));
            await gate.Reached;
            bool[] areMoved = new bool[2];
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    await storage.MoveAsync($"/d/{"ab"[i]}", $"/{"ab"[i]}", overwrite: false).WaitAsync(Soon);
                    areMoved[i] = true;
                }
                catch (IOException)
                {
                    // It is being deleted.
                }
            }

            gate.Open();
            await delete.WaitAsync(Soon);

            Assert.AreEqual(1, areMoved.Count(isMoved => isMoved), "only the one that is not being deleted can be moved");
            string moved = areMoved[0] ? "/a" : "/b";
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync($"{moved}/1"));
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync($"{moved}/2"));
            Assert.IsFalse(await storage.DirectoryExistsAsync("/d"));
            Assert.AreEqual(1, (await storage.ReadDirAsync("/")).Count());
        }

        [TestMethod]
        public async Task CreateFile_WithTheLongNameOfADeletedOne_KeepsItsName()
        {
            await using RecordedVault vault = await CreateAsync(TestVaultFormat.Uvf, "/d");
            IStorage storage = vault.Manager.EncryptingStorage;
            await vault.Manager.WriteAllBytesAsync($"/d/{LongName}", Content);
            Task? create = null;
            vault.Recorder.BeforePath = (member, path) =>
            {
                // The file is deleted, its sidecar is next. Somebody else creates the file again.
                if (create == null && member == nameof(IStorage.DeleteAsync) && path.EndsWith(".original.uvf", StringComparison.Ordinal))
                {
                    using (ExecutionContext.SuppressFlow())
                    {
                        create = Task.Run(() => storage.OpenAsync($"/d/{LongName}", OpenFlags.ReadWrite | OpenFlags.Create));
                        Task.WaitAny([create], TimeSpan.FromSeconds(1));
                    }
                }
            };

            bool isDeleted = true;
            try
            {
                await storage.DeleteDirectoryAsync("/d").WaitAsync(Soon);
            }
            catch (IOException)
            {
                isDeleted = false;
            }

            vault.Recorder.BeforePath = null;
            Assert.IsNotNull(create);
            await Task.WhenAny(create);
            Assert.AreEqual(isDeleted, create.IsFaulted, "either the directory is deleted or the file is created");
            Assert.AreEqual(!isDeleted, await storage.DirectoryExistsAsync("/d"));
            if (!isDeleted)
            {
                Assert.AreEqual(LongName, (await storage.ReadDirAsync("/d")).Single().Filename);
            }
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task CreateAndDelete_ManyTimesInParallel_LeavesNoOrphan(TestVaultFormat format)
        {
            await using RecordedVault vault = await CreateAsync(format);
            IStorage storage = vault.Manager.EncryptingStorage;
            int before = vault.PhysicalFiles().Length;
            var watch = Stopwatch.StartNew();
            int created = 0;

            async Task CreateFilesAsync(int thread)
            {
                for (int i = 0; watch.Elapsed < TimeSpan.FromSeconds(2); i++)
                {
                    try
                    {
                        IntPtr handle = await storage.OpenAsync($"/d/{thread}-{i % 5}", OpenFlags.ReadWrite | OpenFlags.Create);
                        await storage.CloseAsync($"/d/{thread}-{i % 5}", handle);
                        Interlocked.Increment(ref created);
                    }
                    catch (IOException)
                    {
                        // There is no directory at the moment.
                    }
                }
            }

            async Task DeleteDirectoriesAsync()
            {
                while (watch.Elapsed < TimeSpan.FromSeconds(2))
                {
                    await storage.CreateDirectoryAsync("/d");
                    try
                    {
                        await storage.DeleteDirectoryAsync("/d");
                    }
                    catch (IOException)
                    {
                        // Something was created.
                    }
                }
            }

            await Task.WhenAll(Task.Run(() => CreateFilesAsync(1)), Task.Run(() => CreateFilesAsync(2)), Task.Run(DeleteDirectoriesAsync))
                .WaitAsync(TimeSpan.FromSeconds(30));
            if (await storage.DirectoryExistsAsync("/d"))
            {
                await storage.DeleteDirectoryAsync("/d");
            }

            Assert.IsTrue(created > 0);
            Assert.AreEqual(before, vault.PhysicalFiles().Length, string.Join(Environment.NewLine, vault.PhysicalFiles()));
        }
    }
}
