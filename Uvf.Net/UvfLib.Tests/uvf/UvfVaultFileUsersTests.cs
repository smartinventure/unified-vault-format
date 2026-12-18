using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>Adding and removing users, changing their passwords, and the seeds this adds.</summary>
[TestClass]
public class UvfVaultFileUsersTests
{
    private const string NewPassword = "new password";

    private static readonly byte[] Content = WithUsers();

    [TestMethod]
    public void AddUsers_ToExistingFile_AllOpen()
    {
        using var erinKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        byte[] saved = Edit(Content, vault =>
        {
            vault.AddPasswordUser("dave", NewPassword.ToCharArray());
            vault.AddPublicKeyUser("erin", erinKey.ExportSubjectPublicKeyInfo());
        });

        AssertOpens(saved, NewPassword);
        AssertOpens(saved, BobPassword);
        AssertOpens(saved, AnnaPassword);
        using UvfVaultFile carol = OpenAsCarol(saved);
        using UvfVaultFile erin = UvfVaultFile.Open(saved, new EcdhPrivateKey(erinKey), SeedPins.None);
        CollectionAssert.AreEquivalent(
            new[] { "bob", "anna", "carol", "dave", "erin" }, erin.Users.Select(user => user.UserId).ToArray());
        Assert.AreEqual(1, carol.SeedDigests.Count, "Adding a user needs no new seed.");
    }

    [TestMethod]
    public void AddUser_ExistingId_Throws()
    {
        using UvfVaultFile vault = Open(Content);
        vault.AddPasswordUser("café", NewPassword.ToCharArray());

        foreach (string id in new[] { "bob", "carol", "café" })
        {
            Assert.ThrowsException<InvalidOperationException>(() => vault.AddPasswordUser(id, NewPassword.ToCharArray()));
            Assert.ThrowsException<InvalidOperationException>(
                () => vault.AddPublicKeyUser(id, CarolKey.ExportSubjectPublicKeyInfo()));
        }

        Assert.AreEqual(4, vault.Users.Count);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("two\nlines")]
    [DataRow("nul\0")]
    [DataRow("c1\u0085")]
    public void AddUser_InvalidId_Throws(string id) => AssertIdRefused(id);

    [TestMethod]
    [DataRow("admin")]
    [DataRow("Admin")]
    [DataRow("ADMIN")]
    [DataRow("kid:x")]
    [DataRow("KID:admin")]
    public void AddUser_ReservedId_Throws(string id) => AssertIdRefused(id);

    [TestMethod]
    public void Users_EntryOfAReservedId_HasNoUserId()
    {
        VaultFileSample sample = VaultFileSample.Load(Content, BobKeyId, BobPassword);
        sample.Rename(BobKeyId, "io.speedbits.uvf.user.admin");

        using UvfVaultFile vault = OpenWithAnyPassword(sample.ToBytes());

        VaultRecipient renamed = vault.Users.Single(user => user.KeyId == "io.speedbits.uvf.user.admin");
        Assert.IsNull(renamed.UserId);
        Assert.AreEqual("kid:io.speedbits.uvf.user.admin", renamed.Name);
        Assert.AreEqual("anna", vault.Users.Single(user => user.KeyId == AnnaKeyId).Name);
    }

    // Not a data row: an attribute can't hold an unpaired surrogate.
    [TestMethod]
    public void AddUser_IdNotUnicode_Throws() => AssertIdRefused("\ud800");

    private static void AssertIdRefused(string id)
    {
        using UvfVaultFile vault = Open(Content);

        Assert.ThrowsException<ArgumentException>(() => vault.AddPasswordUser(id, NewPassword.ToCharArray()));
        Assert.ThrowsException<ArgumentException>(() => vault.AddPublicKeyUser(id, CarolKey.ExportSubjectPublicKeyInfo()));
    }

    [TestMethod]
    public void AddUser_IdAtLimit_CountedInBytes()
    {
        using UvfVaultFile vault = Open(Content);

        vault.AddPublicKeyUser(new string('é', 64), CarolKey.ExportSubjectPublicKeyInfo()); // 128 bytes

        Assert.ThrowsException<ArgumentException>(
            () => vault.AddPublicKeyUser(new string('é', 64) + "a", CarolKey.ExportSubjectPublicKeyInfo()));
    }

    [TestMethod]
    public void AddPublicKeyUser_UnusableKey_Throws()
    {
        using UvfVaultFile vault = Open(Content);
        using var otherCurve = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        Assert.ThrowsException<ArgumentException>(() => vault.AddPublicKeyUser("dave", new byte[] { 1, 2, 3 }));
        Assert.ThrowsException<ArgumentException>(
            () => vault.AddPublicKeyUser("dave", otherCurve.ExportSubjectPublicKeyInfo()));
        Assert.AreEqual(3, vault.Users.Count);
    }

    [TestMethod]
    public void AddPasswordUser_CallersPassword_NotModified()
    {
        char[] password = NewPassword.ToCharArray();
        using UvfVaultFile vault = Open(Content);

        vault.AddPasswordUser("dave", password);

        Assert.AreEqual(NewPassword, new string(password));
    }

    [TestMethod]
    [DataRow("bob", BobPassword)]
    [DataRow("anna", AnnaPassword)]
    public void RemoveUser_AddsSeed(string id, string password)
    {
        byte[] saved = Edit(Content, vault => vault.RemoveUser(id));

        AssertOneSeedMore(Content, saved);
        AssertDoesNotOpen(saved, password);
        CollectionAssert.DoesNotContain(KeyIdsOf(saved), "io.speedbits.uvf.user." + id);
    }

    [TestMethod]
    public void RemoveUser_WithKeyPair_AddsSeed()
    {
        byte[] saved = Edit(Content, vault => vault.RemoveUser("carol"));

        AssertOneSeedMore(Content, saved);
        Assert.ThrowsException<InvalidCredentialException>(() => OpenAsCarol(saved));
    }

    [TestMethod]
    public void RemoveRecipient_AddsSeed_RefusesAdmin()
    {
        using UvfVaultFile vault = Open(Content);

        Assert.ThrowsException<InvalidOperationException>(() => vault.RemoveRecipient(AdminKeyId));
        Assert.ThrowsException<KeyNotFoundException>(() => vault.RemoveRecipient("com.example.nobody"));
        vault.RemoveRecipient(CarolKeyId);
        byte[] saved = vault.Save();

        AssertOneSeedMore(Content, saved);
        Assert.ThrowsException<InvalidCredentialException>(() => OpenAsCarol(saved));
    }

    [TestMethod]
    [DataRow(BobKeyId, CarolKeyId)]
    [DataRow(CarolKeyId, BobKeyId)]
    public void Users_TwoWithOneUserId_ListedByKidAndRemovedOneByOne(string removed, string kept)
    {
        byte[] content = WithTwoBobs();
        kept = kept.Replace("carol", "bob");
        removed = removed.Replace("carol", "bob");
        using UvfVaultFile vault = Open(content);

        CollectionAssert.AreEquivalent(
            new[] { "kid:" + kept, "kid:" + removed, "anna" }, vault.Users.Select(user => user.Name).ToArray());

        vault.RemoveRecipient(vault.Users.Single(user => user.Name == "kid:" + removed).KeyId);

        CollectionAssert.AreEquivalent(new[] { kept, AnnaKeyId }, vault.Users.Select(user => user.KeyId).ToArray());
        CollectionAssert.AreEquivalent(new[] { "bob", "anna" }, vault.Users.Select(user => user.Name).ToArray());
    }

    // A file that a user wrote to hide an own key pair behind the name of somebody else.
    internal static byte[] WithTwoBobs()
    {
        VaultFileSample sample = VaultFileSample.Load(Content, BobKeyId, BobPassword);
        sample.Rename(CarolKeyId, CarolKeyId.Replace("carol", "bob"));
        return sample.ToBytes();
    }

    [TestMethod]
    public void UnknownUser_Throws()
    {
        using UvfVaultFile vault = Open(Content);

        Assert.ThrowsException<KeyNotFoundException>(() => vault.RemoveUser("dave"));
        Assert.ThrowsException<KeyNotFoundException>(() => vault.ChangeUserPassword("dave", NewPassword.ToCharArray()));
        Assert.ThrowsException<KeyNotFoundException>(() => vault.ChangeUserPassword("carol", NewPassword.ToCharArray()));
    }

    [TestMethod]
    public void ChangeUserPassword_AddsSeed_OldPasswordRefused()
    {
        byte[] saved = Edit(Content, vault => vault.ChangeUserPassword("bob", NewPassword.ToCharArray()));

        AssertOneSeedMore(Content, saved);
        AssertOpens(saved, NewPassword);
        AssertDoesNotOpen(saved, BobPassword);
        AssertOpens(Edit(saved, _ => { }), NewPassword);
        Assert.AreNotEqual(SaltOf(Content, BobKeyId), SaltOf(saved, BobKeyId));
    }

    [TestMethod]
    public void RemoveUser_AddedAgain_OnlyNewPasswordOpens()
    {
        byte[] saved = Edit(Content, vault =>
        {
            vault.RemoveUser("bob");
            vault.AddPasswordUser("bob", NewPassword.ToCharArray());
        });

        AssertOneSeedMore(Content, saved);
        AssertOpens(saved, NewPassword);
        AssertDoesNotOpen(saved, BobPassword);
    }

    [TestMethod]
    public void RotateSeed_AddsSeed_KeepsUsers()
    {
        byte[] saved = Edit(Content, vault => vault.RotateSeed());

        AssertOneSeedMore(Content, saved);
        AssertOpens(saved, BobPassword);
    }

    [TestMethod]
    public void Save_SeveralReasonsForSeed_OneSeed()
    {
        byte[] saved = Edit(Content, vault =>
        {
            vault.RemoveUser("bob");
            vault.RemoveUser("carol");
            vault.ChangeUserPassword("anna", NewPassword.ToCharArray());
            vault.RotateSeed();
        });

        AssertOneSeedMore(Content, saved);
        AssertOneSeedMore(saved, Edit(saved, vault => vault.RotateSeed()));
    }

    // A user who was never in a written file knows no seed.
    [TestMethod]
    public void RemoveUser_AddedInSameEdit_NoSeed()
    {
        byte[] saved = Edit(Content, vault =>
        {
            vault.AddPasswordUser("dave", NewPassword.ToCharArray());
            vault.ChangeUserPassword("dave", BobPassword.ToCharArray());
            vault.RemoveUser("dave");
        });

        using UvfVaultFile read = Open(saved);
        Assert.AreEqual(1, read.SeedDigests.Count);
        Assert.AreEqual(3, read.Users.Count);
    }

    internal static void AssertOneSeedMore(byte[] before, byte[] after)
    {
        using UvfVaultFile old = OpenWithAnyPassword(before);
        using UvfVaultFile current = OpenWithAnyPassword(after);
        Assert.AreEqual(old.Payload.Seeds.Count + 1, current.Payload.Seeds.Count);
        Assert.IsFalse(old.Payload.Seeds.ContainsKey(current.Payload.LatestSeed), "The latest seed is not the new one.");
        Assert.AreEqual(old.Payload.InitialSeed, current.Payload.InitialSeed);
        CollectionAssert.IsSubsetOf(SeedTexts(old.Payload).ToArray(), SeedTexts(current.Payload).ToArray());
    }

    internal static string SaltOf(byte[] content, string keyId) => EntryOf(content, keyId).Header["p2s"]!.ToString();

    private static UvfVaultFile OpenWithAnyPassword(byte[] content)
    {
        try
        {
            return Open(content);
        }
        catch (InvalidCredentialException)
        {
            return Open(content, UvfVaultFileAdminTests.NewAdminPassword);
        }
    }
}
