using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>Recovery keys and deleting empty directories through the C ABI.</summary>
    [TestClass]
    public class UvfAbiRecoveryTests : AbiVaultFolder
    {
        private const string NewPassword = "recovered admin password";

        [TestMethod]
        public void RecoverUvfVault_KeyOfThisVault_ReturnsANewKeyAndTheNewPasswordOpens()
        {
            byte[] pins = PinsOfNewVault();
            string? key = AbiQueries.CreateRecoveryKey(VaultPath, AdminPassword, pins);
            Assert.IsNotNull(key, AbiCalls.LastErrorCode().ToString());
            File.Delete(VaultFile);

            string? newKey = AbiQueries.RecoverUvfVault(VaultPath, key, NewPassword, pins);

            Assert.IsNotNull(newKey, AbiCalls.LastErrorCode().ToString());
            Assert.AreNotEqual(key, newKey);
            IntPtr vault = AbiCalls.LoadUvfVault(VaultPath, NewPassword, null, pins);
            Assert.AreNotEqual(IntPtr.Zero, vault, AbiCalls.LastErrorCode().ToString());
            AbiCalls.CloseVault(vault);
            Assert.AreEqual(newKey, AbiQueries.CreateRecoveryKey(VaultPath, NewPassword, null));
        }

        [TestMethod]
        public void RecoverUvfVault_KeyOlderThanThePins_ReturnsRecoveryKeyOutdated()
        {
            byte[] pins = PinsOfNewVault();
            string key = AbiQueries.CreateRecoveryKey(VaultPath, AdminPassword, pins)!;
            pins = AbiCalls.Edit(AbiEdits.RotateKeys, pins, VaultPath, AdminPassword).Digests!;

            Assert.IsNull(AbiQueries.RecoverUvfVault(VaultPath, key, NewPassword, pins));

            Assert.AreEqual(TITAN_VAULT_ERROR_RECOVERY_KEY_OUTDATED, AbiCalls.LastErrorCode());
        }

        [TestMethod]
        public void RecoverUvfVault_MistypedWord_ReturnsInvalidRecoveryKey()
        {
            byte[] pins = PinsOfNewVault();
            string key = AbiQueries.CreateRecoveryKey(VaultPath, AdminPassword, pins)!;

            Assert.IsNull(AbiQueries.RecoverUvfVault(VaultPath, "xyzzy " + key[(key.IndexOf(' ') + 1)..], NewPassword, pins));

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_RECOVERY_KEY, AbiCalls.LastErrorCode());
        }

        [TestMethod]
        public void CreateRecoveryKey_WrongPassword_ReturnsInvalidPassword()
        {
            byte[] pins = PinsOfNewVault();

            Assert.IsNull(AbiQueries.CreateRecoveryKey(VaultPath, "wrong password", pins));

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, AbiCalls.LastErrorCode());
        }

        [TestMethod]
        public void DeleteEmptyDirectory_EmptyThenNotEmpty_DeletesOnlyTheEmptyOne()
        {
            PinsOfNewVault();
            using (var manager = Master.VaultManager.LoadUvfVaultAsync(VaultPath, AdminPassword.ToCharArray()).Result)
            {
                manager.CreateDirectoryAsync("/empty").Wait();
                manager.CreateDirectoryAsync("/full").Wait();
                manager.WriteAllTextAsync("/full/f", "x").Wait();
            }

            IntPtr vault = AbiCalls.LoadUvfVault(VaultPath, AdminPassword, null, null);
            try
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiQueries.DeleteEmptyDirectory(vault, "/empty"));
                Assert.AreEqual(TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY, AbiQueries.DeleteEmptyDirectory(vault, "/full"));
                Assert.AreEqual(TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY, AbiCalls.LastErrorCode());
                Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, AbiQueries.DeleteEmptyDirectory(vault, "/missing"));
            }
            finally
            {
                AbiCalls.CloseVault(vault);
            }

            using var check = Master.VaultManager.LoadUvfVaultAsync(VaultPath, AdminPassword.ToCharArray()).Result;
            Assert.IsFalse(check.DirectoryExistsAsync("/empty").Result);
            Assert.AreEqual("x", check.ReadAllTextAsync("/full/f").Result);
        }
    }
}
