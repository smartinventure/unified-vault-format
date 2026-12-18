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
    /// A move replaces an existing directory only if it is empty, also counting entries that a listing hides: name
    /// shortening sidecars that hold no name, sync copies of them, and files that are no entry.
    /// </summary>
    [TestClass]
    public class MoveOverHiddenContentTests
    {
        private const string Source = "/src";
        private const string Destination = "/dst";
        private const string Hash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf, Hash + ".original.uvf")]
        [DataRow(TestVaultFormat.Uvf, Hash + ".original (1).uvf")]
        [DataRow(TestVaultFormat.Uvf, "not-an-encrypted-name")]
        [DataRow(TestVaultFormat.Cryptomator, "not-an-encrypted-name")]
        public async Task MoveAsync_DestinationWithHiddenFile_ThrowsAndKeepsIt(TestVaultFormat format, string storedName)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync(Source);
            string[] before = vault.PhysicalFolders();
            await vault.Manager.CreateDirectoryAsync(Destination);
            string hidden = Path.Combine(ContentFolderOfNewDirectory(vault, before), storedName);
            File.WriteAllText(hidden, "something a listing does not show");
            Assert.AreEqual(0, (await vault.Manager.ListDirectoryAsync(Destination)).Count(), "the entry must be one a listing hides");

            Exception? thrown = await CatchAsync(() => vault.Manager.MoveAsync(Source, Destination, overwrite: true));

            Assert.IsInstanceOfType(thrown, typeof(DirectoryNotEmptyException));
            Assert.IsTrue(File.Exists(hidden), "the hidden file must stay");
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(Source));
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(Destination));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task MoveAsync_EmptyDestination_ReplacesIt(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync(Source);
            await vault.Manager.WriteAllBytesAsync(Source + "/f", Data(10));
            await vault.Manager.CreateDirectoryAsync(Destination);

            await vault.Manager.MoveAsync(Source, Destination, overwrite: true);

            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync(Source));
            CollectionAssert.AreEqual(Data(10), await vault.Manager.ReadAllBytesAsync(Destination + "/f"));
        }

        private static async Task<Exception?> CatchAsync(Func<Task> action)
        {
            try
            {
                await action();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        private static string ContentFolderOfNewDirectory(RecordedVault vault, string[] before)
        {
            string dataFolder = Path.Combine(vault.DirectoryPath, "d");
            return vault.PhysicalFolders()
                .Except(before)
                .Single(folder => Path.GetDirectoryName(Path.GetDirectoryName(folder)) == dataFolder);
        }
    }
}
