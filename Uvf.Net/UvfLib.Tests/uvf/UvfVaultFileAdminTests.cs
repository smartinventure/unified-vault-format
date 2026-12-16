using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using static UvfLib.Tests.Uvf.UvfVaultFileUsersTests;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>What only the administrator can do: save, and change the admin password.</summary>
[TestClass]
public class UvfVaultFileAdminTests
{
    internal const string NewAdminPassword = "new admin password";

    private static readonly byte[] Content = WithUsers();

    [TestMethod]
    public void Save_WithUserPassword_Throws()
    {
        using UvfVaultFile vault = Open(Content, BobPassword);
        vault.RemoveUser("anna");

        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save(BobPassword));
        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save("wrong"));

        byte[] saved = vault.Save(); // with the right password the same object can still be saved
        AssertDoesNotOpen(saved, AnnaPassword);
        AssertOpens(saved, BobPassword);
    }

    [TestMethod]
    public void Save_OpenedByPublicKeyUser_NeedsAdminPassword()
    {
        using UvfVaultFile vault = OpenAsCarol(Content);

        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save(AnnaPassword));
        AssertOpens(vault.Save(), AnnaPassword);
    }

    [TestMethod]
    public void ChangeAdminPassword_WithUsers_KeepsThem()
    {
        byte[] saved = ChangeAdminPassword(Content);

        AssertOneSeedMore(Content, saved);
        AssertOpens(saved, NewAdminPassword);
        AssertOpens(saved, BobPassword);
        AssertOpens(saved, AnnaPassword);
        OpenAsCarol(saved).Dispose();
        AssertDoesNotOpen(saved, AdminPassword);
        using UvfVaultFile vault = Open(saved, BobPassword);
        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save(AdminPassword));
    }

    [TestMethod]
    public void Save_WithoutUserPasswords_UsersStillOpen()
    {
        using UvfVaultFile vault = Open(Content);
        byte[][] files = { Content, vault.Save(), vault.Save(), ChangeAdminPassword(vault), vault.Save(NewAdminPassword) };

        foreach (byte[] file in files)
        {
            AssertOpens(file, BobPassword);
            Assert.AreEqual(SaltOf(Content, BobKeyId), SaltOf(file, BobKeyId));
        }

        CollectionAssert.AllItemsAreUnique(files.Select(file => SaltOf(file, AdminKeyId)).ToArray());
    }

    [TestMethod]
    public void ChangeAdminPassword_WrongCurrentPassword_Throws()
    {
        using UvfVaultFile vault = Open(Content, BobPassword);

        foreach (string password in new[] { BobPassword, NewAdminPassword })
        {
            Assert.ThrowsException<InvalidCredentialException>(
                () => vault.ChangeAdminPassword(password.ToCharArray(), NewAdminPassword.ToCharArray()));
            Assert.ThrowsException<InvalidCredentialException>(
                () => vault.ReplaceCompromisedAdminPassword(password.ToCharArray(), NewAdminPassword.ToCharArray()));
        }

        Assert.AreEqual(3, vault.Users.Count);
        using UvfVaultFile read = Open(vault.Save());
        Assert.AreEqual(1, read.SeedDigests.Count);
    }

    [TestMethod]
    public void ChangeAdminPassword_ThenSave_OnlyNewPasswordAccepted()
    {
        using UvfVaultFile vault = Open(Content);
        vault.ChangeAdminPassword(AdminPassword.ToCharArray(), NewAdminPassword.ToCharArray());

        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save(AdminPassword));
        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save(BobPassword));
        AssertOpens(vault.Save(NewAdminPassword), BobPassword);
    }

    [TestMethod]
    public void ChangeAdminPassword_TwiceBeforeSave_LastOneCounts()
    {
        using UvfVaultFile vault = Open(Content);
        vault.ChangeAdminPassword(AdminPassword.ToCharArray(), "in between".ToCharArray());
        Assert.ThrowsException<InvalidCredentialException>(
            () => vault.ChangeAdminPassword(AdminPassword.ToCharArray(), NewAdminPassword.ToCharArray()));
        vault.ChangeAdminPassword("in between".ToCharArray(), NewAdminPassword.ToCharArray());

        byte[] saved = vault.Save(NewAdminPassword);

        AssertOpens(saved, BobPassword);
        AssertDoesNotOpen(saved, "in between");
        AssertOneSeedMore(Content, saved);
    }

    [TestMethod]
    public void ChangeAdminPassword_BeforeFirstSave_OldPasswordRefused()
    {
        using UvfVaultFile vault = Create();
        vault.AddPasswordUser("bob", BobPassword.ToCharArray());
        byte[] saved = ChangeAdminPassword(vault);

        AssertDoesNotOpen(saved, AdminPassword);
        AssertOpens(Edit(saved, NewAdminPassword), BobPassword);
    }

    // The key of bob from the old file stands for a copy that whoever held the admin password could have made.
    [TestMethod]
    public void ReplaceCompromisedAdminPassword_RemovesPasswordUsers()
    {
        using var bob = new PasswordKey(BobPassword.ToCharArray());
        bob.TryUnwrap(EntryOf(Content, BobKeyId), out byte[]? copiedKek);
        using UvfVaultFile vault = Open(Content);
        vault.AddPasswordUser("dave", "dave's password".ToCharArray()); // not saved yet, removed all the same
        vault.ReplaceCompromisedAdminPassword(AdminPassword.ToCharArray(), NewAdminPassword.ToCharArray());
        byte[] saved = vault.Save(NewAdminPassword);

        AssertOneSeedMore(Content, saved);
        CollectionAssert.AreEquivalent(new[] { AdminKeyId, CarolKeyId }, KeyIdsOf(saved));
        foreach (JweRecipientEntry entry in Parse(saved).Recipients)
        {
            Assert.IsNull(KeyWrapping.TryUnwrap(copiedKek!, entry.EncryptedKey));
        }

        AssertDoesNotOpen(saved, BobPassword);
        AssertDoesNotOpen(saved, AdminPassword);
        OpenAsCarol(saved).Dispose();
        vault.AddPasswordUser("bob", "another password".ToCharArray());
        AssertOpens(vault.Save(NewAdminPassword), "another password");
    }

    [TestMethod]
    public void WrappedKek_OpenedByUser_NotRecoverable()
    {
        VaultFileSample seenByBob = VaultFileSample.Load(Content, BobKeyId, BobPassword);
        using var bob = new PasswordKey(BobPassword.ToCharArray());
        bob.TryUnwrap(EntryOf(Content, BobKeyId), out byte[]? bobsKek);
        using var escrow = new UserKekEscrow(bobsKek);
        RecipientDetails anna = UvfPayload.Parse(
            System.Text.Encoding.UTF8.GetBytes(seenByBob.Payload.ToJsonString()), 2).RecipientDetails[AnnaKeyId];
        PasswordUserDetails user = PasswordUserDetails.TryRead(anna)!;

        Assert.IsNull(escrow.TryUnwrap(AnnaKeyId, user.Parameters, user.WrappedKek));
        Assert.IsNull(KeyWrapping.TryUnwrap(bobsKek!, user.WrappedKek));
        Assert.IsNull(KeyWrapping.TryUnwrap(seenByBob.Cek, user.WrappedKek));
    }

    [TestMethod]
    [DataRow(KeyDerivationMethod.PBKDF2_HMAC_SHA512)]
    [DataRow(KeyDerivationMethod.Scrypt)]
    public void Save_Always_NewAdminSalt(KeyDerivationMethod method)
    {
        using UvfVaultFile vault = CreateWithBob(method == KeyDerivationMethod.Scrypt
            ? KeyDerivationParameters.Scrypt(1 << 16, 8, 1)
            : KeyDerivationParameters.Pbkdf2(1_234));
        byte[] first = vault.Save();
        byte[] second = vault.Save();
        byte[] third = Edit(second, AdminPassword);

        string[] headers = new[] { first, second, third }.Select(file => EntryOf(file, AdminKeyId).Header.ToJsonString()).ToArray();
        CollectionAssert.AllItemsAreUnique(headers);
        foreach (string header in headers)
        {
            StringAssert.Contains(header, method == KeyDerivationMethod.Scrypt ? "\"n\":65536" : "\"p2c\":1234");
        }

        AssertOpens(third, BobPassword);
    }

    // Every recipient can write the payload, so a lower count there must not make guessing the admin password easier.
    [TestMethod]
    [DataRow("1")]
    [DataRow("1000")]
    [DataRow("\"text\"")]
    [DataRow("99999999999")]
    public void Save_CommittedCostChanged_NotBelowMinimum(string iterations)
    {
        VaultFileSample sample = VaultFileSample.Load(Content, BobKeyId, BobPassword);
        sample.DetailsOf(AdminKeyId)["io.speedbits.uvf.pbes2"]!["p2c"] = System.Text.Json.Nodes.JsonNode.Parse(iterations);
        using var key = new PasswordKey(AdminPassword.ToCharArray());
        using UvfVaultFile vault = UvfVaultFile.Open(sample.ToBytes(), key, SeedPins.None);

        Assert.AreEqual(210_000, EntryOf(vault.Save(), AdminKeyId).Header["p2c"]!.GetValue<int>());
    }

    [TestMethod]
    [DataRow("n", 16384)]
    [DataRow("n", 5)]
    [DataRow("r", 1)]
    public void Save_CommittedScryptCostChanged_NotBelowDefault(string name, int value)
    {
        using UvfVaultFile vault = CreateWithBob(KeyDerivationParameters.Scrypt());
        VaultFileSample sample = VaultFileSample.Load(vault.Save(), BobKeyId, BobPassword);
        sample.DetailsOf(AdminKeyId)["io.speedbits.uvf.scrypt"]![name] = value;

        byte[] saved = Edit(sample.ToBytes(), AdminPassword);

        var parameters = EntryOf(saved, AdminKeyId).Header["io.speedbits.uvf.scrypt"]!;
        Assert.AreEqual(32768, parameters["n"]!.GetValue<int>());
        Assert.AreEqual(8, parameters["r"]!.GetValue<int>());
    }

    private static UvfVaultFile CreateWithBob(KeyDerivationParameters kdf)
    {
        UvfVaultFile vault = UvfVaultFile.Create(Options with { Kdf = kdf }, AdminPassword.ToCharArray(), Settings);
        vault.AddPasswordUser("bob", BobPassword.ToCharArray());
        return vault;
    }

    private static byte[] ChangeAdminPassword(byte[] content)
    {
        using UvfVaultFile vault = Open(content);
        return ChangeAdminPassword(vault);
    }

    private static byte[] ChangeAdminPassword(UvfVaultFile vault)
    {
        vault.ChangeAdminPassword(AdminPassword.ToCharArray(), NewAdminPassword.ToCharArray());
        return vault.Save(NewAdminPassword);
    }

    private static byte[] Edit(byte[] content, string adminPassword)
    {
        using UvfVaultFile vault = Open(content, adminPassword);
        return vault.Save(adminPassword);
    }
}
