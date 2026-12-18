using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;
using UvfLib.Master.Decorators;
using UvfLib.Tests.Uvf;

namespace UvfLib.Tests.integration
{
    /// <summary>A link on the way to the vault, e.g. /home, is not a link in the vault.</summary>
    [TestClass]
    public class UvfSftpBaseLinkTests
    {
        private static readonly byte[] Content = { 1, 2, 3 };

        [TestMethod]
        [DataRow("/home/vault")]
        [DataRow("/home/vault/")]
        [DataRow("/real/vault")]
        public async Task CreateMoveDelete_LinkAboveTheVault_Work(string vaultPath)
        {
            using TempDirectory root = CreateRoot(hasLink: vaultPath.StartsWith("/home", StringComparison.Ordinal));
            using VaultManager vault = await OpenAsync(root, vaultPath);

            await vault.CreateDirectoryAsync("/a");
            await vault.CreateDirectoryAsync("/a/in");
            await vault.WriteAllBytesAsync("/a/in/file", Content);
            await vault.CreateDirectoryAsync("/empty");
            await vault.MoveAsync("/a", "/b", overwrite: false);
            await vault.MoveAsync("/b", "/empty", overwrite: true);
            CollectionAssert.AreEqual(Content, await vault.ReadAllBytesAsync("/empty/in/file"));
            var storage = (UvfStorageDecorator)vault.EncryptingStorage;
            await storage.CreateSymlinkAsync("/link", "target");
            await storage.DeleteAsync("/link");
            await vault.DeleteDirectoryAsync("/empty");

            Assert.AreEqual(0, (await vault.ListDirectoryAsync("/")).Count());
            string[] files = Directory.GetFiles(Path.Combine(root.Path, "real"), "*", SearchOption.AllDirectories);
            Assert.AreEqual(2, files.Length, "vault.uvf and the dir.uvf of the root");
        }

        [TestMethod]
        public async Task DeleteDirectory_LinkAboveAndInTheVault_Throws()
        {
            using TempDirectory root = CreateRoot(hasLink: true);
            using VaultManager vault = await OpenAsync(root, "/home/vault");
            await vault.CreateDirectoryAsync("/a");
            await vault.WriteAllBytesAsync("/a/file", Content);
            string shards = Path.Combine(root.Path, "real", "vault", "d");
            Directory.Move(shards, Path.Combine(root.Path, "elsewhere"));
            Directory.CreateSymbolicLink(shards, Path.Combine(root.Path, "elsewhere"));
            string[] before = Directory.GetFiles(Path.Combine(root.Path, "elsewhere"), "*", SearchOption.AllDirectories);

            await StoredEntries.AssertThrowsIOExceptionAsync(() => vault.DeleteDirectoryAsync("/a"));

            CollectionAssert.AreEquivalent(
                before, Directory.GetFiles(Path.Combine(root.Path, "elsewhere"), "*", SearchOption.AllDirectories));
        }

        private static TempDirectory CreateRoot(bool hasLink)
        {
            if (hasLink)
            {
                SymbolicLinks.Require();
            }

            var root = new TempDirectory();
            Directory.CreateDirectory(Path.Combine(root.Path, "real", "vault"));
            if (hasLink)
            {
                Directory.CreateSymbolicLink(Path.Combine(root.Path, "home"), Path.Combine(root.Path, "real"));
            }

            return root;
        }

        private static async Task<VaultManager> OpenAsync(TempDirectory root, string vaultPath)
        {
            IStorage local = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(root.Path);
            return await VaultManager.CreateUvfVaultAsync(
                LinkFollowingStorage.Wrap(local, EnumStorageType.SSH), "base-link-pass-123".ToCharArray(), vaultPath, ownsStorage: true);
        }
    }
}
