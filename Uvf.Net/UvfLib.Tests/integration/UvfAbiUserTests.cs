using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>Users, passwords and fingerprints of a UVF vault through the C ABI.</summary>
    [TestClass]
    public class UvfAbiUserTests : AbiVaultFolder
    {
        private const string Alice = "alice";
        private const string AlicePassword = "alice-password";

        [TestMethod]
        public void AddUser_ReturnedDigests_OpenTheVaultForTheUser()
        {
            byte[] pins = PinsOfNewVault();

            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword);

            Assert.AreEqual(TITAN_VAULT_SUCCESS, code);
            IntPtr alice = AbiCalls.LoadUvfVault(VaultPath, AlicePassword, Alice, newPins);
            Assert.AreNotEqual(IntPtr.Zero, alice, AbiCalls.LastErrorCode().ToString());
            CollectionAssert.AreEqual(newPins, AbiCalls.DigestsOf(alice));
            AbiCalls.CloseVault(alice);
        }

        [TestMethod]
        public void RemoveUser_AddsASeedAndLocksTheUserOut()
        {
            byte[] pins = PinsOfNewVault();
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;

            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.RemoveUser, pins, VaultPath, AdminPassword, Alice);

            Assert.AreEqual(TITAN_VAULT_SUCCESS, code);
            Assert.AreEqual(AbiCalls.CountOf(pins) + 1, AbiCalls.CountOf(newPins));
            Assert.AreEqual(IntPtr.Zero, AbiCalls.LoadUvfVault(VaultPath, AlicePassword, Alice, newPins));
            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, AbiCalls.LastErrorCode());
        }

        [TestMethod]
        public void Edit_NoDigestsWanted_Succeeds()
        {
            PinsOfNewVault();

            Assert.AreEqual(TITAN_VAULT_SUCCESS, NoDigests(AbiEdits.RotateKeys, VaultPath, AdminPassword));
        }

        [TestMethod]
        public void RotateKeys_WrongPassword_ReturnsInvalidPassword()
        {
            byte[] pins = PinsOfNewVault();

            (int code, byte[]? digests) = AbiCalls.Edit(AbiEdits.RotateKeys, pins, VaultPath, "wrong password");

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, code);
            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PASSWORD, AbiCalls.LastErrorCode());
            Assert.IsNull(digests);
        }

        [TestMethod]
        public void ChangeUvfAdminPassword_KeepsUsers()
        {
            byte[] pins = PinsOfNewVault();
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;

            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.ChangeAdminPassword, pins, VaultPath, AdminPassword, "new admin password");

            Assert.AreEqual(TITAN_VAULT_SUCCESS, code);
            CollectionAssert.AreEqual(new[] { "admin", Alice }, AbiQueries.GetVaultUsers(VaultPath, "new admin password", newPins).Users);
        }

        [TestMethod]
        public void ReplaceCompromisedUvfAdminPassword_RemovesPasswordUsersAndKeepsKeyUsers()
        {
            byte[] pins = PinsOfNewVault();
            (byte[] publicKey, _) = VaultManager.GenerateUserKeyPair("key password".ToCharArray());
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;
            pins = AbiCalls.Edit(AbiEdits.AddUserByPublicKey, pins, new[]
            {
                AbiCalls.Utf8(VaultPath)!, AbiCalls.Utf8(AdminPassword)!, AbiCalls.Utf8("bob")!, publicKey,
            }).Digests!;

            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.ReplaceCompromisedAdminPassword, pins, VaultPath, AdminPassword, "new admin password");

            Assert.AreEqual(TITAN_VAULT_SUCCESS, code);
            CollectionAssert.AreEqual(new[] { "admin", "bob" }, AbiQueries.GetVaultUsers(VaultPath, "new admin password", newPins).Users);
            Assert.AreEqual(IntPtr.Zero, AbiCalls.LoadUvfVault(VaultPath, AlicePassword, Alice, newPins));
        }

        [TestMethod]
        public void ChangeUvfUserPassword_NewPasswordOpens()
        {
            byte[] pins = PinsOfNewVault();
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;

            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.ChangeUserPassword, pins, VaultPath, AdminPassword, Alice, "alice new");

            Assert.AreEqual(TITAN_VAULT_SUCCESS, code);
            IntPtr alice = AbiCalls.LoadUvfVault(VaultPath, "alice new", Alice, newPins);
            Assert.AreNotEqual(IntPtr.Zero, alice);
            AbiCalls.CloseVault(alice);
        }

        [TestMethod]
        public void GetVaultUsers_PublicKeyUser_HasTheFingerprintOfItsKey()
        {
            byte[] pins = PinsOfNewVault();
            (byte[] publicKey, _) = VaultManager.GenerateUserKeyPair("key password".ToCharArray());
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;
            pins = AbiCalls.Edit(AbiEdits.AddUserByPublicKey, pins, new[]
            {
                AbiCalls.Utf8(VaultPath)!, AbiCalls.Utf8(AdminPassword)!, AbiCalls.Utf8("bob")!, publicKey,
            }).Digests!;

            (int count, string?[] users, string?[] fingerprints) = AbiQueries.GetVaultUsers(VaultPath, AdminPassword, pins);

            Assert.AreEqual(3, count);
            CollectionAssert.AreEqual(new[] { "admin", Alice, "bob" }, users);
            string? expected = AbiQueries.PublicKeyFingerprint(publicKey);
            Assert.AreEqual(64, expected?.Length);
            CollectionAssert.AreEqual(new[] { null, null, expected }, fingerprints);
        }

        [TestMethod]
        [DataRow("admin")]
        [DataRow("Admin")]
        [DataRow("kid:alice")]
        public void AddUser_ReservedUserId_ReturnsInvalidParameter(string userId)
        {
            byte[] pins = PinsOfNewVault();
            (byte[] publicKey, _) = VaultManager.GenerateUserKeyPair("key password".ToCharArray());

            int password = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, userId, AlicePassword).Code;
            int key = AbiCalls.Edit(AbiEdits.AddUserByPublicKey, pins, new[]
            {
                AbiCalls.Utf8(VaultPath)!, AbiCalls.Utf8(AdminPassword)!, AbiCalls.Utf8(userId)!, publicKey,
            }).Code;

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, password);
            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, key);
        }

        // Any user can write vault.uvf. Alice renames her entry to look like the admin; the list must still tell them apart.
        [TestMethod]
        [DataRow("io.speedbits.uvf.user.admin")]
        [DataRow("admin")]
        public void GetVaultUsers_RecipientNamedAdmin_IsDistinguishable(string keyId)
        {
            byte[] pins = PinsOfNewVault();
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;
            var sample = Uvf.VaultFileSample.Load(System.IO.File.ReadAllBytes(VaultFile), "io.speedbits.uvf.user.alice", AlicePassword);
            sample.Rename("io.speedbits.uvf.user.alice", keyId);
            System.IO.File.WriteAllBytes(VaultFile, sample.ToBytes());

            (int count, string?[] users, _) = AbiQueries.GetVaultUsers(VaultPath, AdminPassword, pins);

            Assert.AreEqual(2, count, AbiCalls.LastErrorCode().ToString());
            CollectionAssert.AreEqual(new[] { "admin", "kid:" + keyId }, users);
        }

        [TestMethod]
        [DataRow("user", "pubkey")]
        [DataRow("pubkey", "user")]
        public void GetVaultUsers_TwoWithOneUserId_EachRemovedByItsName(string removed, string kept)
        {
            byte[] pins = PinsOfNewVault();
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;
            using var key = System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP384);
            VaultManager.AddPublicKeyUserAsync(VaultPath, AdminPassword.ToCharArray(), "mallory", key.ExportSubjectPublicKeyInfo()).GetAwaiter().GetResult();
            AlterKid("io.speedbits.uvf.pubkey.mallory", "io.speedbits.uvf.pubkey.alice");

            string?[] users = AbiQueries.GetVaultUsers(VaultPath, AdminPassword, pins).Users;
            CollectionAssert.AreEquivalent(
                new[] { "admin", "kid:io.speedbits.uvf.user.alice", "kid:io.speedbits.uvf.pubkey.alice" }, users);

            (int code, byte[]? newPins) = AbiCalls.Edit(
                AbiEdits.RemoveUser, pins, VaultPath, AdminPassword, $"kid:io.speedbits.uvf.{removed}.alice");

            Assert.AreEqual(TITAN_VAULT_SUCCESS, code, AbiCalls.LastError());
            CollectionAssert.AreEqual(new[] { "admin", Alice }, AbiQueries.GetVaultUsers(VaultPath, AdminPassword, newPins).Users);
            StringAssert.Contains(System.IO.File.ReadAllText(VaultFile), $"io.speedbits.uvf.{kept}.alice");
        }

        // After the first removal the other entry is listed as "alice" again, but a list from before still names it by kid.
        [TestMethod]
        public void RemoveUser_BothNamesOfOneOldList_EachRemovesItsEntryOnly()
        {
            byte[] pins = PinsOfNewVault();
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;
            using var key = System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP384);
            VaultManager.AddPublicKeyUserAsync(VaultPath, AdminPassword.ToCharArray(), "mallory", key.ExportSubjectPublicKeyInfo()).GetAwaiter().GetResult();
            AlterKid("io.speedbits.uvf.pubkey.mallory", "io.speedbits.uvf.pubkey.alice");
            string[] names = AbiQueries.GetVaultUsers(VaultPath, AdminPassword, pins).Users[1..]!;
            Assert.AreEqual(2, names.Length);

            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.RemoveUser, pins, VaultPath, AdminPassword, names[0]);
            Assert.AreEqual(TITAN_VAULT_SUCCESS, code, AbiCalls.LastError());

            // Removed already: the name must not select the other entry.
            Assert.AreNotEqual(TITAN_VAULT_SUCCESS, AbiCalls.Edit(AbiEdits.RemoveUser, newPins, VaultPath, AdminPassword, names[0]).Code);
            CollectionAssert.AreEqual(new[] { "admin", Alice }, AbiQueries.GetVaultUsers(VaultPath, AdminPassword, newPins).Users);

            (code, newPins) = AbiCalls.Edit(AbiEdits.RemoveUser, newPins, VaultPath, AdminPassword, names[1]);
            Assert.AreEqual(TITAN_VAULT_SUCCESS, code, AbiCalls.LastError());
            CollectionAssert.AreEqual(new[] { "admin" }, AbiQueries.GetVaultUsers(VaultPath, AdminPassword, newPins).Users);
        }

        [TestMethod]
        public async System.Threading.Tasks.Task RemoveListedUser_UnknownKid_ThrowsKeyNotFound()
        {
            PinsOfNewVault();

            await Assert.ThrowsExceptionAsync<System.Collections.Generic.KeyNotFoundException>(
                () => VaultManager.RemoveListedUserFromVaultAsync(VaultPath, AdminPassword.ToCharArray(), "kid:nobody"));
        }

        // In C, a string ends at the first NUL.
        [TestMethod]
        public void GetVaultUsers_KidsDifferOnlyAfterANul_AreDistinguishableAndRemovable()
        {
            byte[] pins = PinsWithTwoMoreUsers();
            string[] names = AbiQueries.GetVaultUsers(VaultPath, AdminPassword, pins).Users[1..]!;
            AlterKid("io.speedbits.uvf.user." + names[0], "x\0a");
            AlterKid("io.speedbits.uvf.user." + names[1], "x\0b");

            string?[] users = AbiQueries.GetVaultUsers(VaultPath, AdminPassword, pins).Users;
            Assert.AreEqual(3, users.Distinct().Count(), string.Join(", ", users));

            // A password user under a foreign kid can't be kept in a new file, so only the removed one has such a kid.
            AlterKid("x\0b", "io.speedbits.uvf.user." + names[1]);
            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.RemoveUser, pins, VaultPath, AdminPassword, users[1]!);

            Assert.AreEqual(TITAN_VAULT_SUCCESS, code, AbiCalls.LastError());
            CollectionAssert.AreEqual(new[] { "admin", names[1] }, AbiQueries.GetVaultUsers(VaultPath, AdminPassword, newPins).Users);
        }

        private void AlterKid(string keyId, string newKeyId)
        {
            var sample = Uvf.VaultFileSample.Load(System.IO.File.ReadAllBytes(VaultFile), "io.speedbits.uvf.admin", AdminPassword);
            sample.Rename(keyId, newKeyId);
            System.IO.File.WriteAllBytes(VaultFile, sample.ToBytes());
        }

        [TestMethod]
        public void RemoveUser_NameOfARecipientWithoutUserId_RemovesIt()
        {
            byte[] pins = PinsOfNewVault();
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;
            var sample = Uvf.VaultFileSample.Load(System.IO.File.ReadAllBytes(VaultFile), "io.speedbits.uvf.user.alice", AlicePassword);
            sample.Rename("io.speedbits.uvf.user.alice", "io.speedbits.uvf.user.admin");
            System.IO.File.WriteAllBytes(VaultFile, sample.ToBytes());

            (int code, byte[]? newPins) = AbiCalls.Edit(AbiEdits.RemoveUser, pins, VaultPath, AdminPassword, "kid:io.speedbits.uvf.user.admin");

            Assert.AreEqual(TITAN_VAULT_SUCCESS, code, AbiCalls.LastError());
            CollectionAssert.AreEqual(new[] { "admin" }, AbiQueries.GetVaultUsers(VaultPath, AdminPassword, newPins).Users);
        }

        [TestMethod]
        public void GetVaultUsers_CapacityTooSmall_ReturnsInsufficientBufferWithTotal()
        {
            byte[] pins = PinsWithTwoMoreUsers();

            (int code, int max, bool written) = AbiQueries.GetVaultUsersSize(VaultPath, AdminPassword, pins, 1, nullBuffers: false);

            Assert.AreEqual(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, code);
            Assert.AreEqual(3, max);
            Assert.IsFalse(written);
        }

        [TestMethod]
        public void GetVaultUsers_NullBuffers_ReturnsInsufficientBufferWithTotal()
        {
            byte[] pins = PinsWithTwoMoreUsers();

            (int code, int max, bool written) = AbiQueries.GetVaultUsersSize(VaultPath, AdminPassword, pins, 0, nullBuffers: true);

            Assert.AreEqual(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, code);
            Assert.AreEqual(3, max);
            Assert.IsFalse(written);
        }

        [TestMethod]
        public void GetVaultUsers_ExactCapacity_ReturnsAllUsersAndTotal()
        {
            byte[] pins = PinsWithTwoMoreUsers();

            (int code, int max, bool written) = AbiQueries.GetVaultUsersSize(VaultPath, AdminPassword, pins, 3, nullBuffers: false);

            Assert.AreEqual(3, code);
            Assert.AreEqual(3, max);
            Assert.IsTrue(written);
        }

        [TestMethod]
        public void GetVaultUsers_OlderFileWithPins_ReturnsRolledBack()
        {
            byte[] pins = PinsOfNewVault();
            byte[] older = System.IO.File.ReadAllBytes(VaultFile);
            pins = AbiCalls.Edit(AbiEdits.RotateKeys, pins, VaultPath, AdminPassword).Digests!;
            System.IO.File.WriteAllBytes(VaultFile, older);

            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_ROLLED_BACK, AbiQueries.GetVaultUsers(VaultPath, AdminPassword, pins).Count);
        }

        [TestMethod]
        public void GetPublicKeyFingerprint_NotAKey_ReturnsNullWithInvalidParameter()
        {
            Assert.IsNull(AbiQueries.PublicKeyFingerprint(Enumerable.Repeat((byte)7, 40).ToArray()));

            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, AbiCalls.LastErrorCode());
        }

        private byte[] PinsWithTwoMoreUsers()
        {
            byte[] pins = PinsOfNewVault();
            pins = AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, Alice, AlicePassword).Digests!;
            return AbiCalls.Edit(AbiEdits.AddUser, pins, VaultPath, AdminPassword, "bob", "bob-password").Digests!;
        }

        private static unsafe int NoDigests(AbiCalls.EditFunction function, params string[] texts)
        {
            byte[][] arguments = texts.Select(text => AbiCalls.Utf8(text)!).ToArray();
            fixed (byte* a = arguments[0], b = arguments[1])
            {
                return function(new[] { a, b }, new[] { arguments[0].Length, arguments[1].Length }, null, 0, null, null);
            }
        }
    }
}
