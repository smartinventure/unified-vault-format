using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Connectors;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Recovery;
using UvfLib.Master;
using UvfLib.Master.Decorators;
using UvfLib.Tests.Uvf;

namespace UvfLib.Tests.integration
{
    /// <summary>What recovering a UVF vault results in, and that an outdated key is refused before anything is written.</summary>
    [TestClass]
    public class UvfVaultRecoveryTests
    {
        private const string OutdatedMessage = "This recovery key was created before the last key change.";

        [TestMethod]
        public async Task Recover_VaultFileMissing_Works()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            File.Delete(scene.Folder.VaultFile);

            await scene.RecoverAsync();

            using VaultManager recovered = await scene.LoadRecoveredAsync();
            Assert.AreEqual(RecoveryScene.FileContent, await recovered.ReadAllTextAsync(RecoveryScene.FilePath));
            Assert.AreEqual(0, Directory.GetFiles(scene.Folder.Path, "*.bak").Length);
        }

        [TestMethod]
        public async Task Recover_WithPins_AddsASeedAndRemovesAllUsers()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            byte[] previous = File.ReadAllBytes(scene.Folder.VaultFile);

            string newKey = await scene.RecoverAsync(pins: new SeedPins(scene.Vault.SeedDigests));

            using VaultManager recovered = await scene.LoadRecoveredAsync();
            Assert.AreEqual(0, recovered.Users.Count);
            CollectionAssert.IsSubsetOf(Hex(scene.Vault.SeedDigests), Hex(recovered.SeedDigests));
            Assert.AreEqual(scene.Vault.SeedDigests.Count + 1, recovered.SeedDigests.Count);
            Assert.AreEqual(RecoveryScene.FileContent, await recovered.ReadAllTextAsync(RecoveryScene.FilePath));
            foreach (char[] old in new[] { VaultFolder.Admin, VaultFolder.Bob })
            {
                await Assert.ThrowsExceptionAsync<InvalidCredentialException>(() => scene.Folder.LoadAsync(old));
            }

            CollectionAssert.AreEqual(previous, File.ReadAllBytes(Directory.GetFiles(scene.Folder.Path, "*.bak").Single()));
            Assert.AreEqual(await recovered.CreateRecoveryKeyAsync(RecoveryScene.NewPassword.ToCharArray()), newKey);
        }

        [TestMethod]
        public async Task Recover_NewKey_HasTheFreshSeedLastAndReplacesTheOldKey()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();

            string newKey = await scene.RecoverAsync();

            using (VaultManager recovered = await scene.LoadRecoveredAsync())
            {
                await recovered.WriteAllTextAsync("/later.txt", "later");
            }

            using UvfRecoveryKey before = UvfRecoveryKey.Parse(scene.RecoveryKey);
            using UvfRecoveryKey after = UvfRecoveryKey.Parse(newKey);
            Assert.AreEqual(before.ToPayload().InitialSeed, after.ToPayload().InitialSeed);
            Assert.IsFalse(before.ToPayload().Seeds.ContainsKey(after.ToPayload().LatestSeed));
            await Assert.ThrowsExceptionAsync<RecoveryKeyOutdatedException>(() => scene.RecoverAsync());
            await scene.RecoverAsync(newKey);
            using VaultManager again = await scene.LoadRecoveredAsync();
            Assert.AreEqual("later", await again.ReadAllTextAsync("/later.txt"));
            Assert.AreEqual(RecoveryScene.FileContent, await again.ReadAllTextAsync(RecoveryScene.FilePath));
        }

        [TestMethod]
        [DataRow(1, null)]
        [DataRow(2, null)]
        [DataRow(2, -1)]
        [DataRow(2, 60)]
        public async Task Recover_SpecVersionAndThreshold_AreKept(int specVersion, int? threshold)
        {
            string name = "/" + new string('n', 90);
            using RecoveryScene scene = await RecoveryScene.CreateAsync(new UvfVaultOptions(specVersion, threshold, KeyDerivationParameters.Default()));
            await scene.Vault.WriteAllTextAsync(name, "long");

            await scene.RecoverAsync();

            using UvfVaultFile file = VaultFiles.Open(File.ReadAllBytes(scene.Folder.VaultFile), RecoveryScene.NewPassword);
            Assert.AreEqual(specVersion, file.SpecVersion);
            Assert.AreEqual(threshold, file.Payload.NameShorteningThreshold);
            using VaultManager recovered = await scene.LoadRecoveredAsync();
            Assert.AreEqual("long", await recovered.ReadAllTextAsync(name));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Recover_KeyFromBeforeRotation_Throws(bool withPins)
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            await scene.Vault.RotateSeedAsync(VaultFolder.Admin);
            if (!withPins) // pins tell even if no file uses the new seed yet
            {
                await scene.Vault.WriteAllTextAsync("/newer.txt", "newer");
            }

            SortedSet<string> before = scene.Snapshot();

            var error = await Assert.ThrowsExceptionAsync<RecoveryKeyOutdatedException>(
                () => scene.RecoverAsync(pins: withPins ? new SeedPins(scene.Vault.SeedDigests) : null));

            StringAssert.StartsWith(error.Message, OutdatedMessage);
            Assert.AreEqual(withPins ? 0 : 1, error.AffectedFileCount);
            CollectionAssert.AreEqual(before.ToArray(), scene.Snapshot().ToArray());
        }

        [TestMethod]
        [DataRow("file", 8, 1)]
        [DataRow("file", 200, 1)]
        [DataRow("directory", 8, 2)] // two copies of dir.uvf
        [DataRow("directory", 200, 2)]
        [DataRow("symlink", 8, 1)]
        [DataRow("symlink", 200, 1)]
        public async Task Recover_NewerEntryOfAnyKind_ThrowsAndNamesTheCiphertextPaths(string kind, int nameLength, int files)
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            await scene.Vault.RotateSeedAsync(VaultFolder.Admin);
            string path = "/" + new string('z', nameLength);
            await (kind switch
            {
                "file" => scene.Vault.WriteAllTextAsync(path, "newer"),
                "directory" => scene.Vault.CreateDirectoryAsync(path),
                _ => ((UvfStorageDecorator)scene.Vault.EncryptingStorage).CreateSymlinkAsync(path, "target"),
            });

            var error = await Assert.ThrowsExceptionAsync<RecoveryKeyOutdatedException>(() => scene.RecoverAsync());

            Assert.AreEqual(files, error.AffectedFileCount);
            Assert.AreEqual(files, error.ExampleFiles.Count);
            foreach (string example in error.ExampleFiles)
            {
                StringAssert.StartsWith(example, "d/");
                Assert.IsTrue(File.Exists(Path.Combine(scene.Folder.Path, example)), example);
                StringAssert.Contains(error.Message, example);
            }

            Assert.IsFalse(error.Message.Contains("zzzz", StringComparison.Ordinal));
        }

        [TestMethod]
        public async Task Recover_ManyNewerFiles_CountsAllAndNamesAFew()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            for (int i = 0; i < 12; i++)
            {
                File.WriteAllBytes(Path.Combine(scene.RootContent, $"damaged{i}.uvf"), RecoveryScene.UnknownHeader());
            }

            var error = await Assert.ThrowsExceptionAsync<RecoveryKeyOutdatedException>(() => scene.RecoverAsync());

            Assert.AreEqual(12, error.AffectedFileCount);
            Assert.AreEqual(5, error.ExampleFiles.Count);
        }

        [TestMethod]
        public async Task Recover_DamagedFileMovedAway_Works()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            File.WriteAllBytes(Path.Combine(scene.RootContent, "damaged.uvf"), RecoveryScene.UnknownHeader());
            var error = await Assert.ThrowsExceptionAsync<RecoveryKeyOutdatedException>(() => scene.RecoverAsync());

            File.Move(Path.Combine(scene.Folder.Path, error.ExampleFiles.Single()), Path.Combine(scene.Folder.Path, "damaged.uvf"));

            Assert.AreNotEqual("", await scene.RecoverAsync());
        }

        [TestMethod]
        public async Task Recover_MemoryStorage_FindsNewerFilesToo()
        {
            using var storage = new MemoryStorage();
            await storage.InitializeAsync("memory://", "/");
            using VaultManager vault = await VaultManager.CreateUvfVaultAsync(storage, VaultFolder.Admin, "/vault");
            string recoveryKey = await vault.CreateRecoveryKeyAsync(VaultFolder.Admin);
            await vault.RotateSeedAsync(VaultFolder.Admin);
            await vault.CreateDirectoryAsync("/dir");
            await vault.WriteAllTextAsync("/dir/newer.txt", "newer");

            var error = await Assert.ThrowsExceptionAsync<RecoveryKeyOutdatedException>(
                () => VaultManager.RecoverUvfVaultAsync(storage, "/vault", recoveryKey, VaultFolder.Bob));

            Assert.AreEqual(3, error.AffectedFileCount);
            Assert.IsTrue(error.ExampleFiles.All(path => path.StartsWith("d/", StringComparison.Ordinal)), error.Message);
        }

        [TestMethod]
        public async Task Recover_KeyOfAnotherVaultWithPins_SaysThatItIsAnotherVault()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            using RecoveryScene other = await RecoveryScene.CreateAsync();

            await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                () => scene.RecoverAsync(other.RecoveryKey, new SeedPins(scene.Vault.SeedDigests)));
        }

        private static string[] Hex(IEnumerable<byte[]> digests) => digests.Select(Convert.ToHexString).ToArray();
    }
}
