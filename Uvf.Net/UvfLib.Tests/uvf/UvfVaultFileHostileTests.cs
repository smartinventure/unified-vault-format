using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// Saving files that were changed by somebody who can write to the storage, or by a recipient, who knows the key of the
/// file and can write any payload.
/// </summary>
[TestClass]
public class UvfVaultFileHostileTests
{
    private const string NewPassword = "new password";
    private const string ForeignKeyId = "com.example.other";

    private static readonly byte[] Content = WithUsers();

    [TestMethod]
    public void Save_TamperedUserSalt_UsesCommittedParameters()
    {
        byte[] saved = EditRecipient(BobKeyId, header =>
        {
            header["p2s"] = "AAAAAAAAAAAAAAAAAAAAAA";
            header["p2c"] = 4_999_999;
        });

        JsonObject header = EntryOf(saved, BobKeyId).Header;
        Assert.AreEqual(UvfVaultFileUsersTests.SaltOf(Content, BobKeyId), header["p2s"]!.ToString());
        Assert.AreEqual(1_000, header["p2c"]!.GetValue<int>());
        AssertOpens(saved, BobPassword);
    }

    [TestMethod]
    public void Save_TamperedRecipientHeader_UsesCommittedKey()
    {
        using var mallory = System.Security.Cryptography.ECDiffieHellman.Create(
            System.Security.Cryptography.ECCurve.NamedCurves.nistP384);
        byte[] saved = EditRecipient(CarolKeyId, header =>
        {
            header["epk"] = P384Jwk.FromKey(mallory).ToJson();
            header["jwk"] = P384Jwk.FromKey(mallory).ToJson();
        });

        Assert.IsFalse(EntryOf(saved, CarolKeyId).Header.ContainsKey("jwk"));
        OpenAsCarol(saved).Dispose();
        Assert.ThrowsException<InvalidCredentialException>(
            () => UvfVaultFile.Open(saved, new EcdhPrivateKey(mallory), SeedPins.None));
    }

    [TestMethod]
    public void Open_TamperedAlgorithm_Rejected()
    {
        VaultFileSample sample = LoadAsBob();
        sample.HeaderOf(CarolKeyId)["alg"] = "ECDH-ES+A128KW";

        Assert.ThrowsException<InvalidVaultFileException>(() => Open(sample.ToBytes()));
    }

    [TestMethod]
    [DataRow("moved")]
    [DataRow("salt")]
    [DataRow("count")]
    [DataRow("member missing")]
    [DataRow("member malformed")]
    [DataRow("public key")]
    public void Save_UserEntryMovedOrAltered_ThrowsNamingTheKid(string change)
    {
        VaultFileSample sample = LoadAsBob();
        JsonObject anna = sample.DetailsOf(AnnaKeyId);
        switch (change)
        {
            case "moved":
                anna["io.speedbits.uvf.password"] = sample.DetailsOf(BobKeyId)["io.speedbits.uvf.password"]!.DeepClone();
                break;
            case "salt":
                anna["io.speedbits.uvf.password"]!["p2s"] = "AAAAAAAAAAAAAAAAAAAAAA";
                break;
            case "count":
                anna["io.speedbits.uvf.password"]!["p2c"] = 1_001;
                break;
            case "member missing":
                anna.Remove("io.speedbits.uvf.password");
                break;
            case "member malformed":
                anna["io.speedbits.uvf.password"] = 1;
                break;
            case "public key": // would open for whoever put it there, under the name of anna
                sample.HeaderOf(AnnaKeyId)["alg"] = "ECDH-ES+A256KW";
                anna["alg"] = "ECDH-ES+A256KW";
                anna["jwk"] = P384Jwk.FromKey(CarolKey).ToJson();
                break;
        }

        byte[] content = sample.ToBytes();
        using UvfVaultFile removing = Open(content);
        AssertNotRewrappable(removing, AnnaKeyId);
        removing.RemoveUser("anna");
        AssertOpens(removing.Save(), BobPassword);

        using UvfVaultFile changing = Open(content);
        AssertNotRewrappable(changing, AnnaKeyId);
        changing.ChangeUserPassword("anna", NewPassword.ToCharArray());
        byte[] saved = changing.Save();
        AssertOpens(saved, NewPassword);
        AssertOpens(saved, BobPassword);
        Assert.AreEqual(VaultRecipientKind.Password, changing.Users.Single(user => user.UserId == "anna").Kind);
    }

    [TestMethod]
    [DataRow("PBES2-HS512+A256KW", null)]
    [DataRow("A256KW", null)]
    [DataRow("dir", null)]
    [DataRow("com.example.alg", null)]
    [DataRow("HPKE-9-KE", "{\"kty\":\"OKP\",\"crv\":\"X25519\",\"x\":\"AA\"}")]
    [DataRow("ECDH-ES+A256KW", "{\"kty\":\"OKP\",\"crv\":\"X25519\",\"x\":\"AA\"}")]
    [DataRow("ECDH-ES+A256KW", "{\"kty\":\"EC\",\"crv\":\"P-384\",\"x\":\"AA\",\"y\":\"AA\"}")]
    public void Save_ForeignSymmetricRecipient_Throws(string algorithm, string? jwk)
    {
        VaultFileSample sample = LoadAsBob();
        sample.Recipients.Add(VaultFileSample.Recipient(algorithm, ForeignKeyId));
        sample.Payload["recipientDetails"]![ForeignKeyId] = jwk is null
            ? new JsonObject { ["alg"] = algorithm }
            : new JsonObject { ["alg"] = algorithm, ["jwk"] = JsonNode.Parse(jwk) };
        using UvfVaultFile vault = Open(sample.ToBytes());
        vault.RotateSeed();

        AssertNotRewrappable(vault, ForeignKeyId);
        AssertNotRewrappable(vault, ForeignKeyId); // the first attempt changed nothing
        Assert.AreEqual(1, vault.SeedDigests.Count);
        vault.RemoveRecipient(ForeignKeyId);
        byte[] saved = vault.Save();

        UvfVaultFileUsersTests.AssertOneSeedMore(Content, saved);
        CollectionAssert.DoesNotContain(KeyIdsOf(saved), ForeignKeyId);
    }

    [TestMethod]
    public void Save_FailedAfterAdminPasswordChange_CanBeRepeated()
    {
        VaultFileSample sample = LoadAsBob();
        sample.DetailsOf(AnnaKeyId).Remove("io.speedbits.uvf.password");
        using UvfVaultFile vault = Open(sample.ToBytes());
        vault.ChangeAdminPassword(AdminPassword.ToCharArray(), NewPassword.ToCharArray());
        Assert.ThrowsException<RecipientNotRewrappableException>(() => vault.Save(NewPassword));

        vault.RemoveUser("anna");

        byte[] saved = vault.Save(NewPassword);
        AssertOpens(saved, BobPassword);
        AssertOpens(saved, NewPassword);
    }

    [TestMethod]
    public void Save_ForeignRecipientWithP384Key_Kept()
    {
        VaultFileSample sample = LoadAsBob();
        sample.Rename(CarolKeyId, ForeignKeyId);

        byte[] saved = Edit(sample.ToBytes(), _ => { });

        Assert.AreEqual(VaultRecipientKind.Foreign, OpenAsCarol(saved).Users.Single(user => user.KeyId == ForeignKeyId).Kind);
    }

    // An administrator who removes anna must not leave a second entry with her name behind.
    [TestMethod]
    public void RemoveUser_PasswordAndPublicKeyEntry_BothRemoved()
    {
        VaultFileSample sample = LoadAsBob();
        sample.Rename(CarolKeyId, "io.speedbits.uvf.pubkey.anna");

        byte[] saved = Edit(sample.ToBytes(), vault => vault.RemoveUser("anna"));

        CollectionAssert.AreEquivalent(new[] { AdminKeyId, BobKeyId }, KeyIdsOf(saved));
    }

    // An older copy of a user's entry was wrapped for another admin salt and is worthless in a newer file.
    [TestMethod]
    public void Save_OlderUserEntryReplayed_Throws()
    {
        byte[] newer = Edit(Content, vault => vault.ChangeUserPassword("anna", NewPassword.ToCharArray()));
        VaultFileSample sample = VaultFileSample.Load(newer, BobKeyId, BobPassword);
        sample.DetailsOf(AnnaKeyId)["io.speedbits.uvf.password"] =
            LoadAsBob().DetailsOf(AnnaKeyId)["io.speedbits.uvf.password"]!.DeepClone();

        using UvfVaultFile vault = Open(sample.ToBytes());

        AssertNotRewrappable(vault, AnnaKeyId);
    }

    private static VaultFileSample LoadAsBob() => VaultFileSample.Load(Content, BobKeyId, BobPassword);

    // Changes an unprotected header, which needs no key, and lets the administrator save the file.
    private static byte[] EditRecipient(string keyId, Action<JsonObject> change)
    {
        JsonObject file = JsonNode.Parse(Content)!.AsObject();
        change(file["recipients"]!.AsArray().Single(item => item!["header"]!["kid"]!.ToString() == keyId)!["header"]!.AsObject());
        return Edit(System.Text.Encoding.UTF8.GetBytes(file.ToJsonString()), _ => { });
    }
}
