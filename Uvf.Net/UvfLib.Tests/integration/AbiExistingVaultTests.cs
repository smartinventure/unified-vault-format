using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>Creating a vault in a folder that has one, of either format, gives VAULT_EXISTS and changes no file.</summary>
    [TestClass]
    public class AbiExistingVaultTests : AbiVaultFolder
    {
        private const string OtherPassword = "abi-other-password";

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf, TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Uvf, TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Cryptomator, TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator, TestVaultFormat.Cryptomator)]
        public void CreateVault_ExistingVault_FailsAndKeepsIt(TestVaultFormat existing, TestVaultFormat created)
        {
            Assert.AreEqual(TITAN_VAULT_SUCCESS, Create(existing, AdminPassword));
            string before = Snapshot();

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_EXISTS, Create(created, OtherPassword));

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_EXISTS, AbiCalls.LastErrorCode());
            Assert.AreEqual(before, Snapshot());
        }

        [DataTestMethod]
        [DataRow("masterkey.cryptomator")]
        [DataRow("vault.cryptomator")]
        public void CreateVault_OneCryptomatorFileLeft_FailsAndKeepsIt(string lost)
        {
            Assert.AreEqual(TITAN_VAULT_SUCCESS, Create(TestVaultFormat.Cryptomator, AdminPassword));
            File.Delete(Path.Combine(VaultPath, lost));
            string before = Snapshot();

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_EXISTS, Create(TestVaultFormat.Cryptomator, OtherPassword));

            Assert.AreEqual(before, Snapshot());
        }

        [TestMethod]
        public void CreateUvfVault_LeftoverOfASave_ReturnsVaultFileMissing()
        {
            Assert.AreEqual(TITAN_VAULT_SUCCESS, Create(TestVaultFormat.Uvf, AdminPassword));
            File.Move(VaultFile, VaultFile + "." + new string('a', 32) + ".tmp");
            string before = Snapshot();

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_FILE_MISSING, Create(TestVaultFormat.Uvf, OtherPassword));

            Assert.AreEqual(before, Snapshot());
        }

        private int Create(TestVaultFormat format, string password)
            => format == TestVaultFormat.Uvf
                ? AbiCalls.CreateUvfVault(VaultPath, password, 0)
                : AbiEntryCalls.CreateCryptomatorVault(VaultPath, password);

        private string Snapshot()
            => string.Join("\n", Directory.EnumerateFileSystemEntries(VaultPath, "*", SearchOption.AllDirectories)
                .Order()
                .Select(path => path + " " + (File.Exists(path) ? System.Convert.ToBase64String(File.ReadAllBytes(path)) : "folder")));
    }
}
