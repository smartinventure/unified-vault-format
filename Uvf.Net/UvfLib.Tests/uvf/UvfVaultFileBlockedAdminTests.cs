using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// Whatever a recipient writes into the payload, the administrator can still edit the file and remove that recipient, as
/// long as the admin password opens the file.
/// </summary>
[TestClass]
public class UvfVaultFileBlockedAdminTests
{
    private const string NewPassword = "new admin password";
    private const string ForeignKeyId = "com.example.other";
    private const string PasswordMember = "io.speedbits.uvf.password";

    private static readonly byte[] Content = WithUsers();

    [TestMethod]
    [DataRow("1")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow(null)] // bob's own
    public void Edit_PasswordMemberInAdminEntry_IgnoredAndDropped(string? member)
    {
        VaultFileSample sample = LoadAsBob();
        sample.DetailsOf(AdminKeyId)[PasswordMember] = member is null
            ? sample.DetailsOf(BobKeyId)[PasswordMember]!.DeepClone()
            : JsonNode.Parse(member);

        AssertAdminCanEdit(sample);
    }

    [TestMethod]
    [DataRow("kdfSalt of other length in vendor member")]
    [DataRow("other names")]
    [DataRow("null members")]
    [DataRow("deeply nested members")]
    [DataRow("deeply nested header")]
    [DataRow("cost members")]
    [DataRow("latest seed and threshold")]
    [DataRow("version 1")]
    public void Edit_OtherFieldsChanged_AdminNotBlocked(string change)
    {
        VaultFileSample sample = LoadAsBob();
        switch (change)
        {
            case "kdfSalt of other length in vendor member":
                sample.Payload["com.example.kdfSalt"] = "AA";
                break;
            case "other names":
                sample.Payload["FileFormat"] = 1;
                sample.Payload["SpecVersion"] = "x";
                sample.DetailsOf(AdminKeyId)["Alg"] = 1;
                break;
            case "null members":
                sample.Payload["com.example.null"] = null;
                sample.DetailsOf(AdminKeyId)["com.example.null"] = null;
                sample.ProtectedHeader["com.example.null"] = null;
                break;
            case "deeply nested members":
                sample.Payload["com.example.deep"] = Nested(63);
                sample.DetailsOf(AdminKeyId)["com.example.deep"] = Nested(61);
                break;
            case "deeply nested header":
                sample.ProtectedHeader["com.example.deep"] = Nested(63);
                break;
            case "cost members":
                sample.DetailsOf(AdminKeyId)["io.speedbits.uvf.pbes2"] = "x";
                sample.DetailsOf(AdminKeyId)["io.speedbits.uvf.scrypt"] = new JsonArray();
                break;
            case "latest seed and threshold":
                sample.Payload["latestSeed"] = sample.Payload["initialSeed"]!.DeepClone();
                sample.Payload["nameShorteningThreshold"] = int.MaxValue;
                break;
            case "version 1":
                sample.ProtectedHeader["uvf.spec.version"] = 1;
                break;
        }

        AssertAdminCanEdit(sample);
    }

    // A user who knows an old seed can make new files use it again.
    [TestMethod]
    public void RotateSeed_LatestSeedPointsAtOldSeed_Repaired()
    {
        using UvfVaultFile rotated = Create();
        rotated.RotateSeed();
        VaultFileSample sample = VaultFileSample.Load(rotated.Save(), AdminKeyId, AdminPassword);
        string oldSeed = rotated.Payload.InitialSeed;
        Assert.AreNotEqual(oldSeed, rotated.Payload.LatestSeed);
        sample.Payload["latestSeed"] = oldSeed;

        using UvfVaultFile vault = Open(sample.ToBytes());
        vault.Save();
        Assert.AreEqual(oldSeed, vault.Payload.LatestSeed, "An ordinary save is not expected to change it.");
        vault.RotateSeed();
        using UvfVaultFile repaired = Open(vault.Save());

        Assert.AreEqual(3, repaired.Payload.Seeds.Count);
        Assert.IsFalse(rotated.Payload.Seeds.ContainsKey(repaired.Payload.LatestSeed), "The latest seed is not the new one.");
    }

    // With this copy, the key of the administrator opens two entries, as if a user's entry were posing as the admin's.
    [TestMethod]
    [DataRow(ForeignKeyId)]
    [DataRow("io.speedbits.uvf.user.eve")]
    public void Save_AdminEntryCopiedToOtherKeyId_NamedAndRemovable(string keyId)
    {
        VaultFileSample sample = LoadAsBob();
        sample.Recipients.Add(sample.RecipientOf(AdminKeyId).DeepClone());
        sample.Recipients[^1]!["header"]!["kid"] = keyId;
        sample.Payload["recipientDetails"]![keyId] = sample.DetailsOf(AdminKeyId).DeepClone();
        using UvfVaultFile vault = Open(sample.ToBytes());

        AssertNotRewrappable(vault, keyId);
        Assert.ThrowsException<RecipientNotRewrappableException>(
            () => vault.ChangeAdminPassword(AdminPassword.ToCharArray(), NewPassword.ToCharArray()));
        vault.RemoveRecipient(keyId);
        vault.ChangeAdminPassword(AdminPassword.ToCharArray(), NewPassword.ToCharArray());

        AssertOpens(vault.Save(NewPassword), NewPassword);
    }

    // A new password gives the copy a key of its own, so it is an ordinary user's entry again.
    [TestMethod]
    public void Save_CopyOfAdminEntryGetsNewPassword_Works()
    {
        VaultFileSample sample = LoadAsBob();
        JsonObject copy = sample.RecipientOf(AdminKeyId).DeepClone().AsObject();
        copy["header"]!["kid"] = BobKeyId;
        sample.Recipients.Remove(sample.RecipientOf(BobKeyId));
        sample.Recipients.Add((JsonNode)copy);
        using UvfVaultFile vault = Open(sample.ToBytes());
        AssertNotRewrappable(vault, BobKeyId);

        vault.ChangeUserPassword("bob", NewPassword.ToCharArray());
        byte[] saved = vault.Save();

        AssertOpens(saved, AdminPassword);
        AssertOpens(saved, NewPassword);
        AssertDoesNotOpen(saved, BobPassword);
    }

    // The right password is not called wrong if the file has no entry it could belong to.
    [TestMethod]
    public void Save_AdminEntryWithPublicKeyAlgorithm_InvalidVaultFile()
    {
        VaultFileSample sample = LoadAsBob();
        sample.HeaderOf(AdminKeyId)["alg"] = "ECDH-ES+A256KW";
        sample.DetailsOf(AdminKeyId)["alg"] = "ECDH-ES+A256KW";
        sample.DetailsOf(AdminKeyId)["jwk"] = P384Jwk.FromKey(CarolKey).ToJson();
        using UvfVaultFile vault = Open(sample.ToBytes(), BobPassword);

        Assert.ThrowsException<InvalidVaultFileException>(() => vault.Save());
    }

    [TestMethod]
    public void Open_MoreRecipientsThanAllowed_InvalidVaultFile()
    {
        VaultFileSample sample = LoadAsBob();
        FillUp(sample, JweFile.MaxRecipients + 1);

        Assert.ThrowsException<InvalidVaultFileException>(() => Open(sample.ToBytes()));
    }

    [TestMethod]
    public void AddUser_FileIsFull_RefusedUntilOneIsRemoved()
    {
        VaultFileSample sample = LoadAsBob();
        FillUp(sample, JweFile.MaxRecipients);
        using UvfVaultFile vault = Open(sample.ToBytes());

        Assert.ThrowsException<InvalidOperationException>(() => vault.AddPasswordUser("dave", NewPassword.ToCharArray()));
        Assert.ThrowsException<InvalidOperationException>(
            () => vault.AddPublicKeyUser("dave", CarolKey.ExportSubjectPublicKeyInfo()));
        vault.RemoveUser("bob");
        vault.AddPasswordUser("dave", NewPassword.ToCharArray());

        AssertOpens(vault.Save(), NewPassword);
    }

    private static void FillUp(VaultFileSample sample, int count)
    {
        JsonObject jwk = P384Jwk.FromKey(CarolKey).ToJson();
        for (int i = sample.Recipients.Count; i < count; i++)
        {
            string keyId = "com.example." + i;
            sample.Recipients.Add(VaultFileSample.Recipient("ECDH-ES+A256KW", keyId));
            sample.Payload["recipientDetails"]![keyId] = new JsonObject { ["alg"] = "ECDH-ES+A256KW", ["jwk"] = jwk.DeepClone() };
        }
    }

    private static void AssertAdminCanEdit(VaultFileSample sample)
    {
        byte[] content = sample.ToBytes();
        byte[] saved = Edit(content, vault => vault.RemoveUser("bob"));
        AssertOpens(saved, AnnaPassword);
        AssertDoesNotOpen(saved, BobPassword);
        Assert.IsFalse(
            VaultFileSample.Load(saved, AdminKeyId, AdminPassword).DetailsOf(AdminKeyId).ContainsKey(PasswordMember));

        byte[] changed = Edit(
            content, vault => vault.ChangeAdminPassword(AdminPassword.ToCharArray(), NewPassword.ToCharArray()), NewPassword);
        AssertOpens(changed, BobPassword);
        AssertDoesNotOpen(changed, AdminPassword);

        byte[] replaced = Edit(
            content,
            vault => vault.ReplaceCompromisedAdminPassword(AdminPassword.ToCharArray(), NewPassword.ToCharArray()),
            NewPassword);
        CollectionAssert.AreEquivalent(new[] { AdminKeyId, CarolKeyId }, KeyIdsOf(replaced));
    }

    // 64 levels are the most that can be read, so these are the deepest members that still open.
    private static JsonNode Nested(int depth)
        => JsonNode.Parse(new string('[', depth) + new string(']', depth))!;

    private static VaultFileSample LoadAsBob() => VaultFileSample.Load(Content, BobKeyId, BobPassword);
}
