using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>Files in which the password of somebody else could pass for the admin's.</summary>
[TestClass]
public class UvfVaultFileFalseAdminTests
{
    private const string NewPassword = "new password";
    private const string ForeignKeyId = "com.example.other";
    private const string OtherForeignKeyId = "com.example.second";

    private static readonly byte[] Content = WithUsers();

    // Bob writes a file in which his own entry is copied to the place of the admin's. He knows his key, so he can also
    // write an escrow for himself that fits it. Only the same key in two entries gives him away.
    [TestMethod]
    [DataRow(AdminKeyId, false)]
    [DataRow(AdminKeyId, true)]
    [DataRow(ForeignKeyId, true)]
    public void Save_UserEntryCopiedToAdmin_ThrowsNamingTheKid(string keyId, bool isMemberRemoved)
    {
        VaultFileSample sample = LoadAsBob();
        sample.Remove(AdminKeyId);
        sample.Remove(AnnaKeyId); // her key, which bob can't recover, would stop him too
        sample.Recipients.Add(sample.RecipientOf(BobKeyId).DeepClone());
        sample.Recipients[^1]!["header"]!["kid"] = keyId;
        sample.Payload["recipientDetails"]![keyId] = sample.DetailsOf(BobKeyId).DeepClone();
        if (isMemberRemoved)
        {
            sample.DetailsOf(keyId).Remove(PasswordUserDetails.MemberName);
        }

        using var bob = new PasswordKey(BobPassword.ToCharArray());
        bob.TryUnwrap(EntryOf(Content, BobKeyId), out byte[]? bobsKek);
        using var escrow = new UserKekEscrow(bobsKek);
        JsonObject member = sample.DetailsOf(BobKeyId)[PasswordUserDetails.MemberName]!.AsObject();
        byte[] wrappedKek = escrow.Wrap(BobKeyId, Pbes2Parameters.Read(member), bobsKek!);
        member["wrappedKek"] = UvfLib.Core.Common.Base64Url.Encode(wrappedKek);

        using UvfVaultFile vault = Open(sample.ToBytes(), BobPassword);

        RecipientNotRewrappableException e = Assert.ThrowsException<RecipientNotRewrappableException>(() => vault.Save(BobPassword));
        Assert.AreEqual(BobKeyId, e.KeyId);
    }

    // Without our admin kid, entries of our users are never taken for the administrator's.
    [TestMethod]
    [DataRow(BobKeyId, false)]
    [DataRow(BobKeyId, true)]
    [DataRow(ForeignKeyId, false)]
    public void Save_NoAdminButUserEntry_Throws(string keyId, bool isMemberRemoved)
    {
        VaultFileSample sample = LoadAsBob();
        sample.Remove(AdminKeyId);
        sample.Remove(AnnaKeyId);
        if (keyId != BobKeyId)
        {
            sample.Rename(BobKeyId, keyId);
        }

        if (isMemberRemoved)
        {
            sample.DetailsOf(keyId).Remove(PasswordUserDetails.MemberName);
        }

        using UvfVaultFile vault = Open(sample.ToBytes(), BobPassword);

        Assert.ThrowsException<InvalidVaultFileException>(() => vault.Save(BobPassword));
    }

    // Any password recipient can be the administrator of a file of another application, but not beside ours.
    [TestMethod]
    public void Save_PasswordOfForeignRecipientBesideAdmin_Refused()
    {
        VaultFileSample sample = LoadAsBob();
        AddPasswordRecipient(sample, ForeignKeyId, NewPassword);
        sample.Remove(BobKeyId);
        sample.Remove(AnnaKeyId);

        using UvfVaultFile vault = Open(sample.ToBytes(), NewPassword);

        CollectionAssert.AreEquivalent(new[] { CarolKeyId, ForeignKeyId }, vault.Users.Select(user => user.KeyId).ToArray());
        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save(NewPassword));
    }

    [TestMethod]
    public void Save_AdminOfOtherApplicationUnknown_PasswordDecides()
    {
        VaultFileSample sample = LoadAsBob();
        sample.Rename(AdminKeyId, ForeignKeyId);
        using UvfVaultFile vault = OpenAsCarol(sample.ToBytes());
        Assert.IsTrue(vault.Users.Any(user => user.KeyId == ForeignKeyId));
        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save(BobPassword));

        byte[] saved = vault.Save();

        Assert.IsFalse(vault.Users.Any(user => user.KeyId == ForeignKeyId));
        Assert.ThrowsException<InvalidOperationException>(() => vault.RemoveRecipient(ForeignKeyId));
        AssertOpens(saved, AdminPassword);
        AssertOpens(saved, BobPassword);
    }

    // Two password recipients of another application, opened with a key pair: either could be the administrator. A
    // password that turns out to be the wrong one must not settle it.
    [TestMethod]
    public void Save_FailedWithOtherForeignPassword_AdministratorStaysOpen()
    {
        using UvfVaultFile vault = OpenAsCarol(WithTwoForeignPasswordRecipients());
        RecipientNotRewrappableException e = Assert.ThrowsException<RecipientNotRewrappableException>(() => vault.Save(NewPassword));
        Assert.AreEqual(ForeignKeyId, e.KeyId);
        Assert.IsTrue(vault.Users.Any(user => user.KeyId == OtherForeignKeyId), "The failed password settled the administrator.");

        vault.RemoveRecipient(OtherForeignKeyId);
        byte[] saved = vault.Save();

        AssertOpens(saved, AdminPassword);
        AssertDoesNotOpen(saved, NewPassword);
    }

    [TestMethod]
    public void ChangeAdminPassword_AdministratorUnknown_SettledOnlyIfAccepted()
    {
        using UvfVaultFile vault = OpenAsCarol(WithTwoForeignPasswordRecipients());

        Assert.ThrowsException<InvalidCredentialException>(
            () => vault.ChangeAdminPassword("wrong".ToCharArray(), "next".ToCharArray()));
        Assert.IsTrue(vault.Users.Any(user => user.KeyId == ForeignKeyId));

        vault.RemoveRecipient(OtherForeignKeyId);
        vault.ChangeAdminPassword(AdminPassword.ToCharArray(), "next".ToCharArray());

        Assert.IsFalse(vault.Users.Any(user => user.KeyId == ForeignKeyId));
        Assert.ThrowsException<InvalidOperationException>(() => vault.RemoveRecipient(ForeignKeyId));
        AssertOpens(vault.Save("next"), "next");
    }

    [TestMethod]
    public void Save_UserEntryInPlaceOfAdmin_OtherUsersStopIt()
    {
        VaultFileSample sample = LoadAsBob();
        sample.Remove(AdminKeyId);
        sample.Rename(BobKeyId, AdminKeyId);
        sample.DetailsOf(AdminKeyId).Remove("io.speedbits.uvf.password");
        using UvfVaultFile vault = Open(sample.ToBytes(), BobPassword);

        RecipientNotRewrappableException e = Assert.ThrowsException<RecipientNotRewrappableException>(() => vault.Save(BobPassword));
        Assert.AreEqual(AnnaKeyId, e.KeyId);
    }

    // Without keys, an older entry of the administrator can be put into a newer file.
    [TestMethod]
    public void Save_AdminEntryOfOlderFile_OldPasswordRefused()
    {
        using UvfVaultFile vault = Open(Content);
        vault.ReplaceCompromisedAdminPassword(AdminPassword.ToCharArray(), NewPassword.ToCharArray());
        JsonObject newer = JsonNode.Parse(vault.Save(NewPassword))!.AsObject();
        JsonArray recipients = newer["recipients"]!.AsArray();
        recipients.RemoveAt(0);
        recipients.Insert(0, JsonNode.Parse(Content)!["recipients"]![0]!.DeepClone());
        byte[] content = System.Text.Encoding.UTF8.GetBytes(newer.ToJsonString());

        using UvfVaultFile carol = OpenAsCarol(content);

        Assert.ThrowsException<InvalidVaultFileException>(() => carol.Save(AdminPassword));
    }

    // The admin under a foreign kid, carol, and a second recipient whose password is NewPassword.
    private static byte[] WithTwoForeignPasswordRecipients()
    {
        VaultFileSample sample = LoadAsBob();
        sample.Remove(BobKeyId);
        sample.Remove(AnnaKeyId);
        sample.Rename(AdminKeyId, ForeignKeyId);
        AddPasswordRecipient(sample, OtherForeignKeyId, NewPassword);
        return sample.ToBytes();
    }

    private static void AddPasswordRecipient(VaultFileSample sample, string keyId, string password)
    {
        using var key = new PasswordKey(password.ToCharArray());
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(1_000);
        JweRecipientEntry entry = PasswordRecipient.Wrap(keyId, parameters, key.DeriveKek(parameters), sample.Cek);
        sample.Recipients.Add((JsonNode)new JsonObject
        {
            ["header"] = entry.Header,
            ["encrypted_key"] = UvfLib.Core.Common.Base64Url.Encode(entry.EncryptedKey),
        });
        sample.Payload["recipientDetails"]![keyId] = new JsonObject { ["alg"] = entry.Algorithm };
    }

    private static VaultFileSample LoadAsBob() => VaultFileSample.Load(Content, BobKeyId, BobPassword);
}
