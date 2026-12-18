using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>A temporary folder for a vault that tests of the C ABI create, and the steps they share.</summary>
    public abstract class AbiVaultFolder
    {
        internal const string AdminPassword = "abi-admin-password";
        private string _folder = string.Empty;

        internal string VaultPath => Path.Combine(_folder, "vault");

        internal string VaultFile => Path.Combine(VaultPath, "vault.uvf");

        [TestInitialize]
        public void CreateFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), $"uvf-abi-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_folder);
        }

        [TestCleanup]
        public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

        /// <summary>Creates the vault and returns the digests of its first load.</summary>
        internal byte[] PinsOfNewVault()
        {
            IntPtr vault = CreateAndLoad();
            try
            {
                return AbiCalls.DigestsOf(vault);
            }
            finally
            {
                AbiCalls.CloseVault(vault);
            }
        }

        internal IntPtr CreateAndLoad()
        {
            Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiCalls.CreateUvfVault(VaultPath, AdminPassword, 0));
            IntPtr vault = AbiCalls.LoadUvfVault(VaultPath, AdminPassword, null, null);
            Assert.AreNotEqual(IntPtr.Zero, vault, AbiCalls.LastErrorCode().ToString());
            return vault;
        }
    }
}
