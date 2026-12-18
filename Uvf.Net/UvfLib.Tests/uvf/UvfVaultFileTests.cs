using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>Creating and writing vault.uvf.</summary>
[TestClass]
public class UvfVaultFileTests
{
    private const string VectorPassword = "password";
    private const string VectorKeyId = "com.example.vaultpassword";

    [TestMethod]
    public void Create_Defaults_Version2WithOneSeed()
    {
        using UvfVaultFile vault = Create();
        byte[] content = vault.Save();

        using UvfVaultFile read = Open(content);
        UvfPayload payload = read.Payload;
        Assert.AreEqual(2, read.SpecVersion);
        Assert.AreEqual("AES-256-GCM-32k", payload.FileFormat);
        Assert.AreEqual("AES-SIV-512-B64URL", payload.NameFormat);
        Assert.AreEqual("HKDF-SHA512", payload.Kdf);
        Assert.AreEqual(220, payload.NameShorteningThreshold);
        Assert.AreEqual(1, payload.Seeds.Count);
        Assert.AreEqual(payload.InitialSeed, payload.LatestSeed);
        Assert.AreEqual(32, Base64Url.Decode(payload.KdfSalt).Length);
        CollectionAssert.AreEqual(new[] { AdminKeyId }, KeyIdsOf(content));
        Assert.AreEqual(0, read.Users.Count);
        CollectionAssert.AreEqual(vault.SeedDigests.Single(), read.SeedDigests.Single());
    }

    [TestMethod]
    public void Dispose_SeedsOfPayload_Wiped()
    {
        UvfVaultFile vault = Open(Create().Save());
        byte[] seed = vault.Payload.Seeds.Values.Single();

        vault.Dispose();

        CollectionAssert.AreEqual(new byte[seed.Length], seed);
    }

    [TestMethod]
    public void Save_SeedsOfReplacedPayload_Wiped()
    {
        using UvfVaultFile vault = Create();
        vault.Save();
        byte[] before = vault.Payload.Seeds.Values.Single();
        byte[] copy = (byte[])before.Clone();

        vault.Save();

        CollectionAssert.AreEqual(new byte[before.Length], before);
        CollectionAssert.AreEqual(copy, vault.Payload.Seeds.Values.Single());
    }

    [TestMethod]
    public void Create_TwoVaults_ShareNoSeedOrSalt()
    {
        using UvfVaultFile first = Create();
        using UvfVaultFile second = Create();

        Assert.AreNotEqual(SeedTexts(first.Payload).Values.Single(), SeedTexts(second.Payload).Values.Single());
        Assert.AreNotEqual(first.Payload.KdfSalt, second.Payload.KdfSalt);
    }

    [TestMethod]
    public void Create_Version1_WrittenAndRead()
    {
        using UvfVaultFile vault = UvfVaultFile.Create(
            Options with { SpecVersion = 1, NameShorteningThreshold = null }, AdminPassword.ToCharArray(), Settings);

        using UvfVaultFile read = Open(vault.Save());

        Assert.AreEqual(1, read.SpecVersion);
        Assert.IsNull(read.Payload.NameShorteningThreshold);
    }

    [TestMethod]
    [DataRow(0, null)]
    [DataRow(3, null)]
    [DataRow(1, 220)]
    [DataRow(2, 45)]
    [DataRow(2, 0)]
    public void Create_InvalidOptions_Throws(int version, int? threshold)
    {
        UvfVaultOptions options = Options with { SpecVersion = version, NameShorteningThreshold = threshold };

        try
        {
            UvfVaultFile.Create(options, AdminPassword.ToCharArray(), Settings);
        }
        catch (ArgumentException)
        {
            return;
        }

        Assert.Fail("The options were accepted.");
    }

    // Saving would replace such a cost by the default.
    [TestMethod]
    public void Create_CostOutOfRange_Throws()
    {
        foreach (KeyDerivationParameters kdf in new[]
        {
            KeyDerivationParameters.Pbkdf2(209_999),
            KeyDerivationParameters.Pbkdf2(1_000_001),
            KeyDerivationParameters.Scrypt(16_384, 8, 1),
            KeyDerivationParameters.Scrypt(262_144, 8, 1),
            KeyDerivationParameters.Scrypt(65_535, 8, 1),
            KeyDerivationParameters.Scrypt(32_768, 16, 1),
            KeyDerivationParameters.Scrypt(32_768, 8, 2),
        })
        {
            Assert.ThrowsException<ArgumentException>(
                () => UvfVaultFile.Create(UvfVaultOptions.Default with { Kdf = kdf }, AdminPassword.ToCharArray()));
        }
    }

    [TestMethod]
    public void CreateAndOpen_PublicMethods_210000Iterations()
    {
        using UvfVaultFile vault = UvfVaultFile.Create(UvfVaultOptions.Default, AdminPassword.ToCharArray());
        byte[] content = vault.Save();
        using var key = new PasswordKey(AdminPassword.ToCharArray());
        using UvfVaultFile read = UvfVaultFile.Open(content, key, new SeedPins(vault.SeedDigests));

        Assert.AreEqual(210_000, EntryOf(content, AdminKeyId).Header["p2c"]!.GetValue<int>());
        Assert.AreEqual(1, read.SeedDigests.Count);
    }

    [TestMethod]
    public void Save_Always_FreshCekAndIv()
    {
        byte[] original = WithUsers();
        using UvfVaultFile vault = Open(original);

        byte[][] files = { original, vault.Save(), vault.Save() };

        JsonNode[] parsed = files.Select(file => JsonNode.Parse(file)!).ToArray();
        AssertAllDifferent(parsed.Select(file => file["iv"]!.ToString()));
        AssertAllDifferent(parsed.Select(file => file["ciphertext"]!.ToString()));
        AssertAllDifferent(parsed.SelectMany(file => file["recipients"]!.AsArray()).Select(item => item!["encrypted_key"]!.ToString()));
        AssertAllDifferent(files.Select(file => Convert.ToHexString(VaultFileSample.Load(file, BobKeyId, BobPassword).Cek)));
    }

    [TestMethod]
    public void Save_NothingChanged_SameSeedsAndUsers()
    {
        byte[] original = WithUsers();
        byte[] saved = Edit(original, _ => { });

        using UvfVaultFile before = Open(original);
        using UvfVaultFile after = Open(saved, pins: new SeedPins(before.SeedDigests));
        CollectionAssert.AreEqual(SeedTexts(before.Payload).ToArray(), SeedTexts(after.Payload).ToArray());
        Assert.AreEqual(before.Payload.LatestSeed, after.Payload.LatestSeed);
        CollectionAssert.AreEqual(before.Users.ToArray(), after.Users.ToArray());
    }

    [TestMethod]
    public void PasswordUser_StandardJweReader_Opens()
    {
        byte[] content = Edit(WithUsers(), _ => { });
        JsonObject onlyBob = JsonNode.Parse(content)!.AsObject();
        JsonNode bob = onlyBob["recipients"]!.AsArray().Single(item => item!["header"]!["kid"]!.ToString() == BobKeyId)!;
        onlyBob["recipients"] = new JsonArray(bob.DeepClone());

        string payload = Jose.JWE.Decrypt(onlyBob.ToJsonString(), BobPassword).Plaintext;

        CollectionAssert.AreEqual(
            new[] { "alg", "kid", "p2s", "p2c" }, bob["header"]!.AsObject().Select(member => member.Key).ToArray());
        Assert.AreEqual("PBES2-HS512+A256KW", bob["header"]!["alg"]!.ToString());
        Assert.AreEqual(1, JsonNode.Parse(payload)!["seeds"]!.AsObject().Count);
    }

    [TestMethod]
    public void PublicKeyUser_StandardJweReader_Opens()
    {
        JsonObject onlyCarol = JsonNode.Parse(Edit(WithUsers(), _ => { }))!.AsObject();
        JsonNode carol = onlyCarol["recipients"]!.AsArray().Single(item => item!["header"]!["kid"]!.ToString() == CarolKeyId)!;
        onlyCarol["recipients"] = new JsonArray(carol.DeepClone());

        Assert.IsTrue(Jose.JWE.Decrypt(onlyCarol.ToJsonString(), CarolKey).Plaintext.Contains("\"seeds\""));
    }

    [TestMethod]
    public void Save_PublicKeys_OnlyInEncryptedPayload()
    {
        byte[] content = WithUsers();
        string x = Base64Url.Encode(CarolKey.ExportParameters(false).Q.X!);

        Assert.IsFalse(Encoding.UTF8.GetString(content).Contains(x));
        Assert.AreEqual(x, VaultFileSample.Load(content, BobKeyId, BobPassword).DetailsOf(CarolKeyId)["jwk"]!["x"]!.ToString());
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void Save_UnknownMembers_Preserved(int version)
    {
        byte[] vector = File.ReadAllBytes(Path.Combine(SpecVectors.Load(version).Directory, "vault", "vault.uvf"));
        VaultFileSample changed = VaultFileSample.Load(vector, VectorKeyId, VectorPassword);
        changed.ProtectedHeader["org.example.header"] = JsonNode.Parse("{\"a\":[1.50,null]}");
        changed.DetailsOf(VectorKeyId)["org.example.detail"] = "kept";

        using UvfVaultFile vault = Open(changed.ToBytes(), VectorPassword);
        vault.AddPasswordUser("bob", BobPassword.ToCharArray());
        byte[] saved = vault.Save(VectorPassword);

        VaultFileSample written = VaultFileSample.Load(saved, BobKeyId, BobPassword);
        Assert.AreEqual(42, written.Payload["org.example.customfield"]!.GetValue<int>());
        Assert.AreEqual("{\"a\":[1.50,null]}", written.ProtectedHeader["org.example.header"]!.ToJsonString());
        Assert.AreEqual("kept", written.DetailsOf(VectorKeyId)["org.example.detail"]!.ToString());
        Assert.AreEqual(version, written.ProtectedHeader["uvf.spec.version"]!.GetValue<int>());
        Assert.AreEqual(
            changed.Payload["nameShorteningThreshold"]?.ToJsonString(), written.Payload["nameShorteningThreshold"]?.ToJsonString());
        Assert.AreEqual(3, written.Payload["seeds"]!.AsObject().Count);
        CollectionAssert.AreEqual(new[] { VectorKeyId, BobKeyId }, KeyIdsOf(saved));
        AssertOpens(saved, VectorPassword);
    }

    [TestMethod]
    public void Save_AfterSave_ObjectMatchesFile()
    {
        using UvfVaultFile vault = Open(WithUsers());
        vault.RotateSeed();

        byte[] first = vault.Save();
        using UvfVaultFile read = Open(first);
        CollectionAssert.AreEqual(SeedTexts(read.Payload).ToArray(), SeedTexts(vault.Payload).ToArray());
        Assert.AreEqual(read.Payload.LatestSeed, vault.Payload.LatestSeed);

        vault.RemoveUser("anna");
        byte[] second = vault.Save();
        Assert.AreEqual(3, vault.SeedDigests.Count);
        AssertDoesNotOpen(second, AnnaPassword);
        AssertOpens(second, BobPassword);
    }

    [TestMethod]
    public void Dispose_ThenUsed_Throws()
    {
        char[] password = AdminPassword.ToCharArray();
        UvfVaultFile vault = Open(WithUsers());
        vault.Dispose();
        vault.Dispose();

        Action[] uses =
        {
            () => vault.Save(),
            () => vault.AddPasswordUser("dave", password),
            () => vault.AddPublicKeyUser("dave", CarolKey.ExportSubjectPublicKeyInfo()),
            () => vault.RemoveUser("bob"),
            () => vault.RemoveRecipient(BobKeyId),
            () => vault.ChangeUserPassword("bob", password),
            () => vault.ChangeAdminPassword(password, password),
            () => vault.ReplaceCompromisedAdminPassword(password, password),
            vault.RotateSeed,
            () => _ = vault.Payload,
            () => _ = vault.SpecVersion,
            () => _ = vault.SeedDigests,
            () => _ = vault.Users,
        };
        foreach (Action use in uses)
        {
            Assert.ThrowsException<ObjectDisposedException>(use);
        }
    }

    private static void AssertAllDifferent(IEnumerable<string> values) => CollectionAssert.AllItemsAreUnique(values.ToArray());
}
