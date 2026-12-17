using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Deleting an empty UVF directory: name shortening files that a listing hides count as content, and a long-named
    /// directory leaves nothing behind.
    /// </summary>
    [TestClass]
    public class EmptyUvfDirectoryDeletionTests
    {
        private const string Directory = "/d";
        private const string Hash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

        [DataTestMethod]
        [DataRow(Hash + ".original.uvf")]
        [DataRow(Hash + ".original (1).uvf")]
        [DataRow(Hash + ".shortened.uvf")]
        public async Task DeleteEmptyDirectoryAsync_HiddenShorteningFile_ThrowsAndKeepsIt(string storedName)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            string[] before = vault.PhysicalFolders();
            await vault.Manager.CreateDirectoryAsync(Directory);
            string hidden = Path.Combine(ContentFolderOfNewDirectory(vault, before), storedName);
            File.WriteAllText(hidden, "an encrypted name nobody can list");
            Assert.AreEqual(0, (await vault.Manager.ListDirectoryAsync(Directory)).Count(), "the entry must be one a listing hides");

            await Assert.ThrowsExceptionAsync<DirectoryNotEmptyException>(() => vault.Manager.DeleteEmptyDirectoryAsync(Directory));

            Assert.IsTrue(File.Exists(hidden));
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(Directory));
        }

        [TestMethod]
        public async Task DeleteEmptyDirectoryAsync_LongName_DeletesNodeAndSidecar()
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            string longName = "/" + new string('l', 200);
            await vault.Manager.CreateDirectoryAsync(longName);
            Assert.IsTrue(StoredNames(vault).Any(name => name.EndsWith(".shortened.uvf", StringComparison.Ordinal)), "the name must be shortened");

            await vault.Manager.DeleteEmptyDirectoryAsync(longName);

            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync(longName));
            Assert.AreEqual(0, (await vault.Manager.ListDirectoryAsync("/")).Count());
            CollectionAssert.AreEqual(Array.Empty<string>(), StoredNames(vault).Where(name => name.Contains(".shortened.") || name.Contains(".original")).ToArray());
        }

        private static string[] StoredNames(RecordedVault vault)
            => System.IO.Directory.GetFileSystemEntries(Path.Combine(vault.DirectoryPath, "d"), "*", SearchOption.AllDirectories)
                .Select(Path.GetFileName).Select(name => name!).ToArray();

        private static string ContentFolderOfNewDirectory(RecordedVault vault, string[] before)
        {
            string dataFolder = Path.Combine(vault.DirectoryPath, "d");
            return vault.PhysicalFolders()
                .Except(before)
                .Single(folder => Path.GetDirectoryName(Path.GetDirectoryName(folder)) == dataFolder);
        }
    }
}
