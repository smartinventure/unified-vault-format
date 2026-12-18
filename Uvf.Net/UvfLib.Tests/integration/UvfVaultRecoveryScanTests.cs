using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>The search for files with a newer seed: what it looks at, and that it never passes over an error.</summary>
    [TestClass]
    public class UvfVaultRecoveryScanTests
    {
        private const int GeneralHeaderLength = 8;

        [TestMethod]
        public async Task Recover_FilesWithoutAHeader_AreIgnored()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            byte[] unknown = RecoveryScene.UnknownHeader();
            string root = scene.RootContent;
            File.WriteAllBytes(Path.Combine(root, new string('A', 32) + ".original.uvf"), unknown); // a sidecar
            File.WriteAllBytes(Path.Combine(root, new string('A', 32) + ".original (copy).uvf"), unknown);
            File.WriteAllBytes(Path.Combine(root, "other.txt"), unknown);
            File.WriteAllBytes(Path.Combine(root, "short.uvf"), unknown[..(GeneralHeaderLength - 1)]);
            File.WriteAllBytes(Path.Combine(root, "empty.uvf"), Array.Empty<byte>());
            File.WriteAllBytes(Path.Combine(root, "text.uvf"), Encoding.UTF8.GetBytes("this is something else"));

            Assert.AreNotEqual("", await scene.RecoverAsync());
        }

        [TestMethod]
        [DataRow(8)]
        [DataRow(67)]
        public async Task Recover_OnlyTheGeneralHeaderIsThere_Counts(int length)
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            File.WriteAllBytes(Path.Combine(scene.RootContent, "cut.uvf"), RecoveryScene.UnknownHeader()[..length]);

            await Assert.ThrowsExceptionAsync<RecoveryKeyOutdatedException>(() => scene.RecoverAsync());
        }

        [TestMethod]
        public async Task Recover_LargeFile_ReadsOnlyItsGeneralHeader()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            await scene.Vault.WriteAllTextAsync("/large.txt", new string('x', 200_000));
            int files = Directory.GetFiles(Path.Combine(scene.Folder.Path, "d"), "*.uvf", SearchOption.AllDirectories).Length;
            long bytes = 0;
            scene.Folder.Recorder.BeforeRead = (path, size) => bytes += path.StartsWith("/d/", StringComparison.Ordinal) ? size : 0;

            await scene.RecoverAsync();

            Assert.AreEqual(files * GeneralHeaderLength, bytes);
        }

        [TestMethod]
        [DataRow(nameof(IStorage.ReadDirAsync))]
        [DataRow(nameof(IStorage.OpenAsync))]
        [DataRow(nameof(IStorage.ReadAsync))]
        public async Task Recover_StorageErrorAtAnyPlace_StopsAndWritesNothing(string operation)
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            await scene.Vault.CreateDirectoryAsync("/dir");
            string[] before = scene.Snapshot().ToArray();
            int failAt = 0;
            int calls;
            do
            {
                failAt++;
                calls = 0;
                scene.Folder.Recorder.BeforePath = (member, path) =>
                {
                    if (member == operation && (path == "/d" || path.StartsWith("/d/", StringComparison.Ordinal)) && ++calls == failAt)
                    {
                        throw new IOException("The storage does not answer.");
                    }
                };
                if (failAt > 4)
                {
                    break; // every kind of folder and file was hit
                }

                await AssertThrowsIOExceptionAsync(() => scene.RecoverAsync());
                CollectionAssert.AreEqual(before, scene.Snapshot().ToArray(), $"call {failAt}");
            }
            while (calls >= failAt);

            Assert.AreEqual(5, failAt);
        }

        [TestMethod]
        [DataRow(EnumStorageType.Local, "shard")]
        [DataRow(EnumStorageType.Local, "folder.uvf")]
        [DataRow(EnumStorageType.Local, "file.uvf")]
        [DataRow(EnumStorageType.Local, "dangling.uvf")]
        [DataRow(EnumStorageType.Local, "loop")]
        [DataRow(EnumStorageType.SSH, "shard")]
        [DataRow(EnumStorageType.SSH, "folder.uvf")]
        [DataRow(EnumStorageType.SSH, "file.uvf")]
        [DataRow(EnumStorageType.SSH, "dangling.uvf")]
        [DataRow(EnumStorageType.SSH, "loop")]
        public async Task Recover_LinkInTheVault_ThrowsNamingItAndWritesNothing(EnumStorageType type, string kind)
        {
            RequireUnix();
            using RecoveryScene scene = await RecoveryScene.CreateAsync();

            // SFTP refuses to list what is outside of the storage.
            string outside = Path.Combine(scene.Folder.Path, "outside");
            Directory.CreateDirectory(outside);
            string file = Path.Combine(outside, "unknown.uvf");
            File.WriteAllBytes(file, RecoveryScene.UnknownHeader());

            // SFTP tells a link from its target only by size and time, and the length of the path can equal the size.
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-1));
            string link = kind == "shard" ? Path.Combine(scene.Folder.Path, "d", "ZZ") : Path.Combine(scene.RootContent, kind);
            _ = kind switch
            {
                "file.uvf" => File.CreateSymbolicLink(link, file),
                "dangling.uvf" => File.CreateSymbolicLink(link, Path.Combine(outside, "missing")),
                "loop" => Directory.CreateSymbolicLink(link, scene.RootContent),
                _ => (FileSystemInfo)Directory.CreateSymbolicLink(link, outside),
            };
            await UseStorageAsync(scene, type);
            string[] before = scene.Snapshot().ToArray();

            var error = await Assert.ThrowsExceptionAsync<IOException>(() => scene.RecoverAsync());

            StringAssert.Contains(error.Message, Path.GetRelativePath(scene.Folder.Path, link));
            CollectionAssert.AreEqual(before, scene.Snapshot().ToArray());
        }

        [TestMethod]
        public async Task Recover_LinkLoopOnAStorageThatHidesLinks_Ends()
        {
            RequireUnix();
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            Directory.CreateSymbolicLink(Path.Combine(scene.RootContent, "loop"), Path.Combine(scene.Folder.Path, "d"));
            await UseStorageAsync(scene, EnumStorageType.Rclone);
            scene.RecoveryStorage = RecordingStorageProxy.Wrap(scene.RecoveryStorage!, out RecordingStorageProxy recorder);

            Assert.AreNotEqual("", await scene.RecoverAsync());

            int folders = recorder.Calls.Count(call => call == nameof(IStorage.ReadDirAsync));
            Assert.IsTrue(folders < 10, $"{folders} folders were listed.");
        }

        [TestMethod]
        [DataRow(EnumStorageType.Local)]
        [DataRow(EnumStorageType.SSH)]
        public async Task Recover_WholeDataFolderIsALink_ThrowsInsteadOfFindingNothing(EnumStorageType type)
        {
            RequireUnix();
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            string data = Path.Combine(scene.Folder.Path, "d");
            string elsewhere = Path.Combine(scene.Folder.Path, "elsewhere");
            Directory.Move(data, elsewhere);
            Directory.CreateSymbolicLink(data, elsewhere);
            await UseStorageAsync(scene, type);
            byte[] before = File.ReadAllBytes(scene.Folder.VaultFile);

            await AssertThrowsIOExceptionAsync(() => scene.RecoverAsync());

            CollectionAssert.AreEqual(before, File.ReadAllBytes(scene.Folder.VaultFile));
        }

        private static async Task UseStorageAsync(RecoveryScene scene, EnumStorageType type)
        {
            IStorage local = await StorageFactory.CreateInitializedLocalStorageAsync(scene.Folder.Path);
            scene.RecoveryStorage = type == EnumStorageType.Local ? local : LinkFollowingStorage.Wrap(local, type);
        }

        private static void RequireUnix()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Creating links needs Unix.");
            }
        }
    }
}
