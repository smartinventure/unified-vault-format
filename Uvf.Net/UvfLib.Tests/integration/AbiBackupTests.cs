using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master.Common;
using UvfLib.Master.Exports;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>The codes of titan_vault_backup_files.</summary>
    [TestClass]
    public unsafe class AbiBackupTests : AbiVaultFolder
    {
        private string BackupPath => VaultPath + "-backup";

        [TestMethod]
        public void BackupFiles_Vault_Copied()
        {
            PinsOfNewVault();

            Assert.AreEqual(TITAN_VAULT_SUCCESS, Backup(), AbiCalls.LastError());

            CollectionAssert.AreEqual(File.ReadAllBytes(VaultFile), File.ReadAllBytes(Path.Combine(BackupPath, "vault.uvf")));
        }

        [TestMethod]
        public void BackupFiles_OversizedKeyFile_ReturnsCorrupted()
        {
            PinsOfNewVault();
            using (FileStream file = File.OpenWrite(VaultFile))
            {
                file.SetLength(VaultFileStore.MaxFileSize + 1L);
            }

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_CORRUPTED, Backup());
        }

        [TestMethod]
        public void BackupFiles_NoSuchFolder_ReturnsNotFound()
            => Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, Backup());

        [TestMethod]
        public void BackupFiles_FolderWithoutVault_ReturnsNotFoundAndWritesNothing()
        {
            Directory.CreateDirectory(VaultPath);
            File.WriteAllText(Path.Combine(VaultPath, "other.txt"), "x");

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, Backup());

            Assert.IsFalse(Directory.Exists(BackupPath));
        }

        [TestMethod]
        public void BackupFiles_BackupExists_FailsAndKeepsIt()
        {
            PinsOfNewVault();
            Directory.CreateDirectory(BackupPath);
            string existing = Path.Combine(BackupPath, "vault.uvf");
            File.WriteAllText(existing, "older");

            Assert.AreEqual(TITAN_VAULT_ERROR_INTERNAL, Backup());

            StringAssert.Contains(AbiCalls.LastError(), "already exists");
            Assert.AreEqual("older", File.ReadAllText(existing));
        }

        private int Backup()
        {
            delegate* unmanaged<System.IntPtr, int, System.IntPtr, int, int, int> function = &TitanVaultExports.BackupVaultFiles;
            byte[] vault = AbiCalls.Utf8(VaultPath)!, backup = AbiCalls.Utf8(BackupPath)!;
            fixed (byte* v = vault, b = backup)
            {
                return function((System.IntPtr)v, vault.Length, (System.IntPtr)b, backup.Length, 0);
            }
        }
    }
}
