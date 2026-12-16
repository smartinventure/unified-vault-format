using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// The committed cost of the key derivation. Every recipient can change it in the payload, so it counts only if the
/// administrator's entry was really made with it.
/// </summary>
[TestClass]
public class UvfVaultFileCostTests
{
    private const string NewPassword = "new admin password";
    private const string DavePassword = "dave's password";
    private const string DaveKeyId = "io.speedbits.uvf.user.dave";
    private const string ForeignKeyId = "com.example.admin";
    private const string Pbes2Member = "io.speedbits.uvf.pbes2";
    private const string ScryptMember = "io.speedbits.uvf.scrypt";
    private const int GenuineIterations = 2_000;
    private const int DefaultIterations = 210_000;

    private static readonly int MinIterations = Settings.MinIterations;
    private static readonly byte[] Pbes2Content = CreateWithBob(KeyDerivationParameters.Pbkdf2(GenuineIterations));
    private static readonly byte[] ScryptContent = CreateWithBob(KeyDerivationParameters.Scrypt(1 << 16, 8, 1));

    [TestMethod]
    [DataRow(AdminKeyId, "3000")]
    [DataRow(AdminKeyId, "5000000")]
    [DataRow(AdminKeyId, "1999")]
    [DataRow(AdminKeyId, "1")]
    [DataRow(AdminKeyId, "-1")]
    [DataRow(AdminKeyId, "99999999999")]
    [DataRow(AdminKeyId, "\"text\"")]
    [DataRow(AdminKeyId, "null")]
    [DataRow(AdminKeyId, null)]
    [DataRow(ForeignKeyId, "3000")]
    [DataRow(ForeignKeyId, null)]
    public void Edit_CommittedIterationsChanged_DefaultUsed(string adminKeyId, string? iterations)
    {
        VaultFileSample sample = LoadAsBob(Pbes2Content, adminKeyId);
        Change(sample.DetailsOf(adminKeyId), Pbes2Member, "p2c", iterations);

        foreach (byte[] saved in EditInEveryWay(sample.ToBytes()))
        {
            Assert.AreEqual(MinIterations, IterationsOf(saved, adminKeyId));
            Assert.AreEqual(MinIterations, IterationsOf(saved, DaveKeyId));
        }
    }

    [TestMethod]
    [DataRow(AdminKeyId, "n", "131072")]
    [DataRow(AdminKeyId, "n", "16384")]
    [DataRow(AdminKeyId, "n", "5")]
    [DataRow(AdminKeyId, "r", "16")]
    [DataRow(AdminKeyId, "r", "1")]
    [DataRow(AdminKeyId, "p", "2")]
    [DataRow(AdminKeyId, "p", "\"text\"")]
    [DataRow(AdminKeyId, "n", null)]
    [DataRow(ForeignKeyId, "n", "131072")]
    public void Edit_CommittedScryptCostChanged_DefaultUsed(string adminKeyId, string name, string? value)
    {
        VaultFileSample sample = LoadAsBob(ScryptContent, adminKeyId);
        Change(sample.DetailsOf(adminKeyId), ScryptMember, name, value);

        foreach (byte[] saved in EditInEveryWay(sample.ToBytes()))
        {
            AssertScrypt(saved, adminKeyId, 32_768);
            Assert.AreEqual(DefaultIterations, IterationsOf(saved, DaveKeyId));
        }
    }

    [TestMethod]
    [DataRow(AdminKeyId)]
    [DataRow(ForeignKeyId)]
    public void Edit_GenuineHigherCost_Kept(string adminKeyId)
    {
        foreach (byte[] saved in EditInEveryWay(LoadAsBob(Pbes2Content, adminKeyId).ToBytes()))
        {
            Assert.AreEqual(GenuineIterations, IterationsOf(saved, adminKeyId));
            Assert.AreEqual(GenuineIterations, IterationsOf(saved, DaveKeyId));
        }

        foreach (byte[] saved in EditInEveryWay(LoadAsBob(ScryptContent, adminKeyId).ToBytes()))
        {
            AssertScrypt(saved, adminKeyId, 65_536);
        }
    }

    // The entry proves its cost only to somebody whose password opens it.
    [TestMethod]
    public void AddPasswordUser_OpenedByUser_CommittedCostNotUsed()
    {
        VaultFileSample sample = LoadAsBob(Pbes2Content, AdminKeyId);
        sample.DetailsOf(AdminKeyId)[Pbes2Member]!["p2c"] = 300_000;
        sample.HeaderOf(AdminKeyId)["p2c"] = 300_000;
        using UvfVaultFile vault = Open(sample.ToBytes(), BobPassword);
        vault.AddPasswordUser("dave", DavePassword.ToCharArray());
        vault.ChangeUserPassword("bob", NewPassword.ToCharArray());
        sample.HeaderOf(AdminKeyId)["p2c"] = GenuineIterations;

        using UvfVaultFile genuineHeader = Open(sample.ToBytes(), BobPassword);
        genuineHeader.AddPasswordUser("dave", DavePassword.ToCharArray());

        Assert.AreEqual(DefaultIterations, IterationsOf(genuineHeader.Save(), DaveKeyId));
        Assert.ThrowsException<InvalidCredentialException>(() => vault.Save());
    }

    [TestMethod]
    public void Edit_CostBelowDefaultButGenuine_Raised()
    {
        using var key = new PasswordKey(AdminPassword.ToCharArray());
        using UvfVaultFile vault = UvfVaultFile.Open(Pbes2Content, key, SeedPins.None);
        vault.AddPasswordUser("dave", DavePassword.ToCharArray());

        byte[] saved = vault.Save();

        Assert.AreEqual(DefaultIterations, IterationsOf(saved, AdminKeyId));
        Assert.AreEqual(DefaultIterations, IterationsOf(saved, DaveKeyId));
    }

    [TestMethod]
    public void Edit_HighestCost_Kept()
    {
        using var key = new PasswordKey(AdminPassword.ToCharArray());
        using UvfVaultFile created = UvfVaultFile.Create(
            UvfVaultOptions.Default with { Kdf = KeyDerivationParameters.Pbkdf2(1_000_000) }, AdminPassword.ToCharArray());
        using UvfVaultFile vault = UvfVaultFile.Open(created.Save(), key, SeedPins.None);
        vault.AddPasswordUser("dave", DavePassword.ToCharArray());
        byte[] saved = vault.Save();

        Assert.AreEqual(1_000_000, IterationsOf(saved, AdminKeyId));
        Assert.AreEqual(1_000_000, IterationsOf(saved, DaveKeyId));
        AssertScrypt(
            Edit(CreateWithBob(KeyDerivationParameters.HighSecurityScrypt()), _ => { }), AdminKeyId, 131_072);
    }

    // Somebody who administers another vault, in which the administrator of this one is a user with the same password,
    // can take the key from there: a real entry, opened by the admin password, with any cost.
    [TestMethod]
    [DataRow(1_000_001, 1_000)]
    [DataRow(5_000_000, 1_000)]
    [DataRow(1_000_000, 1_000_000)] // within the range this remains possible
    public void Edit_EntryMadeWithReusedPassword_CostLimited(int iterations, int expected)
    {
        VaultFileSample sample = LoadAsBob(Pbes2Content, AdminKeyId);
        using var reused = new PasswordKey(AdminPassword.ToCharArray());
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(iterations);
        Replace(sample, PasswordRecipient.Wrap(AdminKeyId, parameters, reused.DeriveKek(parameters), sample.Cek));
        sample.DetailsOf(AdminKeyId)[Pbes2Member]!["p2c"] = iterations;
        sample.Remove(BobKeyId); // his key is in the escrow of the replaced entry, which would stop the save

        byte[] saved = Edit(sample.ToBytes(), vault => vault.AddPasswordUser("dave", DavePassword.ToCharArray()));

        Assert.AreEqual(expected, IterationsOf(saved, AdminKeyId));
        Assert.AreEqual(expected, IterationsOf(saved, DaveKeyId));
    }

    [TestMethod]
    [DataRow(1 << 18, 8, 1)]
    [DataRow(1 << 15, 16, 1)]
    [DataRow(1 << 15, 8, 2)]
    public void Edit_ScryptEntryMadeWithReusedPassword_DefaultUsed(int cost, int blockSize, int parallelization)
    {
        VaultFileSample sample = LoadAsBob(ScryptContent, AdminKeyId);
        using var reused = new PasswordKey(AdminPassword.ToCharArray());
        var parameters = new ScryptParameters(cost, blockSize, parallelization);
        Replace(sample, ScryptRecipient.Wrap(AdminKeyId, parameters, reused.DeriveKek(parameters), sample.Cek));
        sample.DetailsOf(AdminKeyId)[ScryptMember] = JsonNode.Parse(
            ScryptRecipient.CreateDetails(parameters).Other[ScryptMember].GetRawText());
        sample.Remove(BobKeyId);

        AssertScrypt(Edit(sample.ToBytes(), _ => { }), AdminKeyId, 32_768);
    }

    private static void Replace(VaultFileSample sample, JweRecipientEntry entry)
    {
        JsonObject recipient = sample.RecipientOf(entry.KeyId);
        recipient["header"] = entry.Header;
        recipient["encrypted_key"] = UvfLib.Core.Common.Base64Url.Encode(entry.EncryptedKey);
    }

    // A user is added before and after the password is proven, and after a save.
    private static IEnumerable<byte[]> EditInEveryWay(byte[] content)
    {
        yield return Edit(content, vault => vault.AddPasswordUser("dave", DavePassword.ToCharArray()));
        yield return Edit(content, vault =>
        {
            vault.AddPasswordUser("dave", DavePassword.ToCharArray());
            vault.ChangeAdminPassword(AdminPassword.ToCharArray(), NewPassword.ToCharArray());
        }, NewPassword);
        yield return Edit(content, vault =>
        {
            vault.ReplaceCompromisedAdminPassword(AdminPassword.ToCharArray(), NewPassword.ToCharArray());
            vault.AddPasswordUser("dave", DavePassword.ToCharArray());
        }, NewPassword);

        using UvfVaultFile savedFirst = Open(content);
        savedFirst.Save();
        savedFirst.AddPasswordUser("dave", DavePassword.ToCharArray());
        byte[] saved = savedFirst.Save();
        AssertOpens(saved, DavePassword);
        yield return saved;
    }

    private static byte[] CreateWithBob(KeyDerivationParameters kdf)
    {
        using UvfVaultFile vault = UvfVaultFile.Create(Options with { Kdf = kdf }, AdminPassword.ToCharArray(), Settings);
        vault.AddPasswordUser("bob", BobPassword.ToCharArray());
        return vault.Save();
    }

    private static VaultFileSample LoadAsBob(byte[] content, string adminKeyId)
    {
        VaultFileSample sample = VaultFileSample.Load(content, BobKeyId, BobPassword);
        if (adminKeyId != AdminKeyId)
        {
            sample.Rename(AdminKeyId, adminKeyId);
        }

        return sample;
    }

    private static void Change(JsonObject details, string member, string name, string? value)
    {
        if (value is null)
        {
            details.Remove(member);
        }
        else
        {
            details[member]![name] = JsonNode.Parse(value);
        }
    }

    private static int IterationsOf(byte[] content, string keyId) => EntryOf(content, keyId).Header["p2c"]!.GetValue<int>();

    private static void AssertScrypt(byte[] content, string keyId, int cost)
    {
        JsonNode parameters = EntryOf(content, keyId).Header[ScryptMember]!;
        Assert.AreEqual(cost, parameters["n"]!.GetValue<int>());
        Assert.AreEqual(8, parameters["r"]!.GetValue<int>());
        Assert.AreEqual(1, parameters["p"]!.GetValue<int>());
    }
}
