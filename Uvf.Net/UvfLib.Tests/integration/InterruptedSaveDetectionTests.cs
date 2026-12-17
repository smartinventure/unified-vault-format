using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A vault whose save of vault.uvf was interrupted holds only vault.uvf.&lt;32 hex&gt;.tmp. An application that detects the
    /// format first must still get to the repair on load, and a backup must keep that file.
    /// </summary>
    [TestClass]
    public class InterruptedSaveDetectionTests
    {
        private const string LeftoverName = "vault.uvf.0123456789abcdef0123456789abcdef.tmp";
        private static readonly char[] Password = "interrupted-save-pass".ToCharArray();

        [TestMethod]
        public async Task DetectVaultFormat_OnlyLeftoverOfInterruptedSave_ReturnsUvf()
        {
            string vault = await CreateInterruptedVaultAsync();
            try
            {
                Assert.AreEqual(VaultManager.VaultFormat.UvfV3, VaultManager.DetectVaultFormat(vault));
            }
            finally
            {
                Directory.Delete(vault, recursive: true);
            }
        }

        [TestMethod]
        public async Task DetectVaultFormat_OnlyLeftoverOfInterruptedSave_LoadRepairsIt()
        {
            string vault = await CreateInterruptedVaultAsync();
            try
            {
                Assert.AreEqual(VaultManager.VaultFormat.UvfV3, VaultManager.DetectVaultFormat(vault));
                using VaultManager manager = await VaultManager.LoadUvfVaultAsync(vault, Password);

                Assert.IsTrue(File.Exists(Path.Combine(vault, VaultManager.UvfVaultFileName)));
            }
            finally
            {
                Directory.Delete(vault, recursive: true);
            }
        }

        [TestMethod]
        public void DetectVaultFormat_UnrelatedTmpFile_StillThrows()
        {
            string folder = NewFolder();
            try
            {
                File.WriteAllText(Path.Combine(folder, "vault.uvf.tmp"), "x");

                Assert.ThrowsException<InvalidOperationException>(() => VaultManager.DetectVaultFormat(folder));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        [TestMethod]
        public async Task BackupVaultFilesAsync_OnlyLeftoverOfInterruptedSave_CopiesIt()
        {
            string vault = await CreateInterruptedVaultAsync();
            string backup = NewFolder();
            try
            {
                string[] copied = await VaultManager.BackupVaultFilesAsync(vault, backup);

                CollectionAssert.AreEqual(new[] { LeftoverName }, copied.Select(Path.GetFileName).ToArray());
                CollectionAssert.AreEqual(
                    File.ReadAllBytes(Path.Combine(vault, LeftoverName)), File.ReadAllBytes(Path.Combine(backup, LeftoverName)));
            }
            finally
            {
                Directory.Delete(vault, recursive: true);
                Directory.Delete(backup, recursive: true);
            }
        }

        [TestMethod]
        public async Task BackupVaultFilesAsync_VaultFileAndLeftover_CopiesBoth()
        {
            string vault = await CreateInterruptedVaultAsync();
            File.Copy(Path.Combine(vault, LeftoverName), Path.Combine(vault, VaultManager.UvfVaultFileName));
            string backup = NewFolder();
            try
            {
                string[] copied = await VaultManager.BackupVaultFilesAsync(vault, backup);

                CollectionAssert.AreEquivalent(
                    new[] { VaultManager.UvfVaultFileName, LeftoverName }, copied.Select(Path.GetFileName).ToArray());
            }
            finally
            {
                Directory.Delete(vault, recursive: true);
                Directory.Delete(backup, recursive: true);
            }
        }

        /// <summary>A vault in which vault.uvf was moved to the name of an interrupted save, as the move never happened.</summary>
        private static async Task<string> CreateInterruptedVaultAsync()
        {
            string folder = NewFolder();
            using (await VaultManager.CreateUvfVaultAsync(folder, Password))
            {
            }

            File.Move(Path.Combine(folder, VaultManager.UvfVaultFileName), Path.Combine(folder, LeftoverName));
            return folder;
        }

        private static string NewFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), $"uvf-interrupted-{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }
}
