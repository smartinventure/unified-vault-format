using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Jwe;
using UvfLib.Tests.Uvf;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>Creating and opening UVF vaults through the C ABI: name shortening, seed pins and error codes.</summary>
    [TestClass]
    public class UvfAbiTests : AbiVaultFolder
    {
        [DataTestMethod]
        [DataRow(1)]
        [DataRow(45)]
        [DataRow(-2)]
        public void CreateUvfVault_ThresholdNotAllowed_ReturnsInvalidParameterAndWritesNothing(int threshold)
        {
            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, AbiCalls.CreateUvfVault(VaultPath, AdminPassword, threshold));

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, AbiCalls.LastErrorCode());
            Assert.IsFalse(File.Exists(VaultFile));
        }

        [DataTestMethod]
        [DataRow(0, 220)]
        [DataRow(-1, -1)]
        [DataRow(46, 46)]
        public void CreateUvfVault_Threshold_IsWrittenToThePayload(int threshold, int expected)
        {
            Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiCalls.CreateUvfVault(VaultPath, AdminPassword, threshold));

            using UvfVaultFile file = VaultFiles.Open(File.ReadAllBytes(VaultFile), AdminPassword);
            Assert.AreEqual(expected, file.Payload.NameShorteningThreshold);
            Assert.AreEqual(2, file.SpecVersion);
        }

        [TestMethod]
        public void CreateUvfVault_UnknownKdfMethod_ReturnsInvalidParameter()
        {
            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, AbiCalls.CreateUvfVault(VaultPath, AdminPassword, 0, kdfMethod: 7));
            Assert.IsFalse(File.Exists(VaultFile));
        }

        [TestMethod]
        public void GetSeedDigests_NoBuffer_ReturnsInsufficientBufferAndTheCount()
        {
            IntPtr vault = CreateAndLoad();
            try
            {
                (int code, int count, _) = AbiCalls.GetSeedDigests(vault, 0);

                Assert.AreEqual(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, code);
                Assert.AreEqual(1, count);
            }
            finally
            {
                AbiCalls.CloseVault(vault);
            }
        }

        [TestMethod]
        public void GetSeedDigests_AsPinsOfTheNextLoad_OpensTheVault()
        {
            byte[] pins = PinsOfNewVault();

            IntPtr again = AbiCalls.LoadUvfVault(VaultPath, AdminPassword, null, pins);

            Assert.AreNotEqual(IntPtr.Zero, again, AbiCalls.LastErrorCode().ToString());
            CollectionAssert.AreEqual(pins, AbiCalls.DigestsOf(again));
            AbiCalls.CloseVault(again);
        }

        [TestMethod]
        public void LoadUvfVault_OlderFileWithPins_FailsWithRolledBack()
        {
            byte[] pins = PinsOfNewVault();
            byte[] older = File.ReadAllBytes(VaultFile);
            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.RotateKeys, pins, VaultPath, AdminPassword);
            Assert.AreEqual(TITAN_VAULT_SUCCESS, code);
            Assert.AreEqual(2, AbiCalls.CountOf(newPins));
            File.WriteAllBytes(VaultFile, older);

            Assert.AreEqual(IntPtr.Zero, AbiCalls.LoadUvfVault(VaultPath, AdminPassword, null, newPins));

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_ROLLED_BACK, AbiCalls.LastErrorCode());
        }

        [TestMethod]
        public void LoadUvfVault_WrongPasswordWithPins_FailsWithInvalidPassword()
        {
            byte[] pins = PinsOfNewVault();

            Assert.AreEqual(IntPtr.Zero, AbiCalls.LoadUvfVault(VaultPath, "wrong password", null, pins));

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, AbiCalls.LastErrorCode());
        }

        [DataTestMethod]
        [DataRow(-1)]
        [DataRow(2)]
        public void LoadUvfVault_PinCountDoesNotFitTheBuffer_ReturnsInvalidParameter(int pinCount)
        {
            byte[] pins = PinsOfNewVault();

            Assert.AreEqual(IntPtr.Zero, AbiCalls.LoadUvfVault(VaultPath, AdminPassword, null, pinCount < 0 ? pins : null, pinCount));

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, AbiCalls.LastErrorCode());
        }

        [DataTestMethod]
        [DataRow("", DisplayName = "valid pointer, length 0")]
        [DataRow(null, DisplayName = "NULL")]
        public void LoadUvfVault_NoUserId_OpensAsAdmin(string? userId)
        {
            PinsOfNewVault();

            IntPtr vault = AbiCalls.LoadUvfVault(VaultPath, AdminPassword, userId, null);

            Assert.AreNotEqual(IntPtr.Zero, vault, AbiCalls.LastErrorCode().ToString());
            AbiCalls.CloseVault(vault);
        }

        [TestMethod]
        public void LoadUvfVault_TwoLeftoversOfInterruptedSaves_FailsWithVaultFileMissing()
        {
            byte[] pins = PinsOfNewVault();
            File.Copy(VaultFile, VaultFile + ".00000000000000000000000000000001.tmp");
            Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiCalls.Edit(AbiEdits.RotateKeys, pins, VaultPath, AdminPassword).Code);
            File.Move(VaultFile, VaultFile + ".00000000000000000000000000000002.tmp");

            Assert.AreEqual(IntPtr.Zero, AbiCalls.LoadUvfVault(VaultPath, AdminPassword, null, null));

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_FILE_MISSING, AbiCalls.LastErrorCode());
            Assert.AreEqual(TITAN_VAULT_FORMAT_UVF, AbiQueries.DetectVaultFormat(VaultPath));
        }

        [TestMethod]
        public void LoadUvfVaultWithKey_OlderFileWithPins_FailsWithRolledBack()
        {
            byte[] pins = PinsOfNewVault();
            (byte[] publicKey, byte[] privateKey) = Master.VaultManager.GenerateUserKeyPair("key password".ToCharArray());
            (int code, byte[]? withBob) = AbiCalls.Edit(
                AbiEdits.AddUserByPublicKey, pins, new[] { AbiCalls.Utf8(VaultPath)!, AbiCalls.Utf8(AdminPassword)!, AbiCalls.Utf8("bob")!, publicKey });
            Assert.AreEqual(TITAN_VAULT_SUCCESS, code);
            byte[] older = File.ReadAllBytes(VaultFile);
            byte[] newPins = AbiCalls.Edit(AbiEdits.RotateKeys, withBob, VaultPath, AdminPassword).Digests!;
            IntPtr bob = AbiCalls.LoadUvfVaultWithKey(VaultPath, privateKey, "key password", "bob", newPins);
            Assert.AreNotEqual(IntPtr.Zero, bob, AbiCalls.LastErrorCode().ToString());
            AbiCalls.CloseVault(bob);
            File.WriteAllBytes(VaultFile, older);

            Assert.AreEqual(IntPtr.Zero, AbiCalls.LoadUvfVaultWithKey(VaultPath, privateKey, "key password", "bob", newPins));

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_ROLLED_BACK, AbiCalls.LastErrorCode());
        }
    }
}
