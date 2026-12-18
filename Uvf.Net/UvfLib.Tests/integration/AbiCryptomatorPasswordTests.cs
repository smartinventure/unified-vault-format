using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The exports that unlock a Cryptomator vault tell a wrong password (INVALID_PASSWORD) from a key file that cannot be
    /// read (ACCESS_DENIED) and one that is damaged (VAULT_CORRUPTED).
    /// </summary>
    [TestClass]
    public class AbiCryptomatorPasswordTests : AbiVaultFolder
    {
        private const string WrongPassword = "not-the-password";
        private const string NewPassword = "abi-new-password";

        private string KeyFile => Path.Combine(VaultPath, "masterkey.cryptomator");

        [TestInitialize]
        public void CreateVault()
            => Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateCryptomatorVault(VaultPath, AdminPassword));

        [TestMethod]
        public void LoadCryptomatorVault_WrongPassword_ReturnsInvalidPassword()
            => Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, Load(WrongPassword));

        [TestMethod]
        public void CreateRecoveryKey_CryptomatorWrongPassword_ReturnsInvalidPassword()
            => Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, CreateRecoveryKey(WrongPassword));

        [TestMethod]
        public void ChangeCryptomatorPassword_WrongOldPassword_ReturnsInvalidPassword()
        {
            byte[] before = File.ReadAllBytes(KeyFile);

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, AbiEntryCalls.ChangeCryptomatorPassword(VaultPath, WrongPassword, NewPassword));

            CollectionAssert.AreEqual(before, File.ReadAllBytes(KeyFile));
        }

        [TestMethod]
        public void ChangeCryptomatorPassword_RightPassword_OnlyNewOneLoads()
        {
            Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.ChangeCryptomatorPassword(VaultPath, AdminPassword, NewPassword));

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, Load(AdminPassword));
            Assert.AreEqual(TITAN_VAULT_SUCCESS, Load(NewPassword));
        }

        [TestMethod]
        public void AllCalls_KeyFileNotReadable_ReturnAccessDenied()
        {
            if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            {
                Assert.Inconclusive("Needs Unix permissions that apply to this user.");
                return;
            }

            File.SetUnixFileMode(KeyFile, UnixFileMode.None);

            AssertAll(TITAN_VAULT_ERROR_ACCESS_DENIED);
        }

        [TestMethod]
        public void AllCalls_KeyFileMissing_ReturnNotFound()
        {
            File.Delete(KeyFile);

            AssertAll(TITAN_VAULT_ERROR_VAULT_NOT_FOUND);
        }

        [DataTestMethod]
        [DataRow("")]
        [DataRow("not json")]
        [DataRow("{}")]
        [DataRow("""{"scryptSalt":"AAAAAAAAAAA=","scryptCostParam":3,"scryptBlockSize":8,"primaryMasterKey":"AAAA","hmacMasterKey":"AAAA"}""")]
        public void AllCalls_KeyFileDamaged_ReturnCorrupted(string content)
        {
            File.WriteAllText(KeyFile, content);

            AssertAll(TITAN_VAULT_ERROR_VAULT_CORRUPTED);
        }

        private void AssertAll(int expected)
        {
            Assert.AreEqual(expected, Load(AdminPassword), "load");
            Assert.AreEqual(expected, CreateRecoveryKey(AdminPassword), "recovery key");
            Assert.AreEqual(expected, AbiEntryCalls.ChangeCryptomatorPassword(VaultPath, AdminPassword, NewPassword), "change");
        }

        private int Load(string password)
        {
            IntPtr vault = AbiEntryCalls.LoadCryptomatorVault(VaultPath, password);
            return vault == IntPtr.Zero ? AbiCalls.LastErrorCode() : AbiCalls.CloseVault(vault);
        }

        private int CreateRecoveryKey(string password)
            => AbiQueries.CreateRecoveryKey(VaultPath, password, null) is null ? AbiCalls.LastErrorCode() : TITAN_VAULT_SUCCESS;
    }
}
