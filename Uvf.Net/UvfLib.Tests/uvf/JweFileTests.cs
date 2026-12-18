using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Tests.Uvf;

[TestClass]
public class JweFileTests
{
    private const string HeaderVersion1 = "eyJlbmMiOiJBMjU2R0NNIiwiY3R5IjoianNvbiIsImNyaXQiOlsidXZmLnNwZWMudmVyc2lvbiJdLCJ1dmYuc3BlYy52ZXJzaW9uIjoxfQ";
    private const string HeaderVersion2 = "eyJlbmMiOiJBMjU2R0NNIiwiY3R5IjoianNvbiIsImNyaXQiOlsidXZmLnNwZWMudmVyc2lvbiJdLCJ1dmYuc3BlYy52ZXJzaW9uIjoyfQ";

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void Decrypt_SpecVectorVault_GivesListedPayload(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        JweFile file = JweFile.Parse(File.ReadAllText(Path.Combine(vectors.Directory, "vault", "vault.uvf")));
        using var key = new PasswordKey("password".ToCharArray());

        byte[] cek = key.TryUnwrap(file.Recipients.Single())!;
        UvfPayload payload = UvfPayload.Parse(file.Decrypt(cek), file.SpecVersion);
        UvfPayloadValidator.Validate(file, payload, new SeedPins(vectors.Seeds.Select(seed => seed.SeedDigest)));

        Assert.AreEqual(version, file.SpecVersion);
        Assert.AreEqual("AES-256-GCM-32k", payload.FileFormat);
        Assert.AreEqual("AES-SIV-512-B64URL", payload.NameFormat);
        Assert.AreEqual("HKDF-SHA512", payload.Kdf);
        Assert.AreEqual(Base64Url.Encode(vectors.KdfSalt), payload.KdfSalt);
        Assert.AreEqual(vectors.Seeds[0].SeedIdBase64Url, payload.InitialSeed);
        Assert.AreEqual(vectors.Seeds[^1].SeedIdBase64Url, payload.LatestSeed);
        CollectionAssert.AreEquivalent(
            vectors.Seeds.ToDictionary(seed => seed.SeedIdBase64Url, seed => Base64Url.Encode(seed.Seed)),
            VaultFiles.SeedTexts(payload));
        Assert.AreEqual(version == 2 ? 100 : null, payload.NameShorteningThreshold);
        Assert.AreEqual("PBES2-HS512+A256KW", payload.RecipientDetails["com.example.vaultpassword"].Alg);
        Assert.AreEqual(42, payload.Other["org.example.customfield"].GetInt32());
    }

    [TestMethod]
    [DataRow(1, HeaderVersion1)]
    [DataRow(2, HeaderVersion2)]
    public void Encrypt_NewHeader_EqualsHeaderInSpecification(int version, string expected)
    {
        JsonObject written = Write(UvfProtectedHeader.Create(version));

        Assert.AreEqual(expected, written["protected"]!.GetValue<string>());
    }

    [TestMethod]
    public void Encrypt_VendorParameterInHeader_PreservedByRoundTrip()
    {
        JsonObject header = JsonNode.Parse(
            "{\"uvf.spec.version\":2,\"com.example.n\":123456789012345678901234567890,\"crit\":[\"uvf.spec.version\"],"
            + "\"cty\":\"json\",\"com.example.o\":{\"a\":[1.50,null]},\"enc\":\"A256GCM\"}")!.AsObject();

        JsonObject read = JweFile.Parse(Write(header).ToJsonString()).ProtectedHeader;

        Assert.AreEqual(header.ToJsonString(), read.ToJsonString());
    }

    [TestMethod]
    public void Encrypt_HeaderNotConforming_Throws()
    {
        JsonObject header = UvfProtectedHeader.Create(2);
        header["zip"] = "DEF";

        Assert.ThrowsException<InvalidVaultFileException>(() => Write(header));
    }

    [TestMethod]
    public void Encrypt_Twice_UsesFreshIv()
    {
        Assert.AreNotEqual(Write()["iv"]!.GetValue<string>(), Write()["iv"]!.GetValue<string>());
    }

    [TestMethod]
    public void Serialize_ParsedFile_KeepsEveryPart()
    {
        var sample = new VaultFileSample();
        // Another member order and whitespace than the library would write.
        string text = sample.ToText(rawHeader:
            "{ \"uvf.spec.version\": 2, \"crit\": [\"uvf.spec.version\"], \"cty\": \"json\", \"enc\": \"A256GCM\" }");

        string written = JweFile.Parse(text).Serialize();

        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(text), JsonNode.Parse(written)));
        CollectionAssert.AreEqual(
            Encoding.UTF8.GetBytes(sample.Payload.ToJsonString()), JweFile.Parse(written).Decrypt(sample.Cek));
    }

    [TestMethod]
    public void Decrypt_ProtectedHeaderChanged_Throws()
    {
        // The same parameters, only encoded differently.
        var sample = new VaultFileSample();
        JsonObject file = JsonNode.Parse(sample.ToText())!.AsObject();
        file["protected"] = Base64Url.EncodeString(" " + sample.ProtectedHeader.ToJsonString());

        AssertIntegrityFailure(file.ToJsonString(), sample.Cek);
    }

    [TestMethod]
    [DataRow("iv")]
    [DataRow("ciphertext")]
    [DataRow("tag")]
    public void Decrypt_PartChanged_Throws(string member)
    {
        var sample = new VaultFileSample();
        JsonObject file = JsonNode.Parse(sample.ToText())!.AsObject();
        byte[] part = Base64Url.Decode(file[member]!.GetValue<string>());
        part[0] ^= 1;
        file[member] = Base64Url.Encode(part);

        AssertIntegrityFailure(file.ToJsonString(), sample.Cek);
    }

    [TestMethod]
    public void Decrypt_OtherKey_Throws()
        => AssertIntegrityFailure(new VaultFileSample().ToText(), RandomNumberGenerator.GetBytes(32));

    [TestMethod]
    [DataRow("protected", null)]
    [DataRow("protected", "\"e30=\"")]
    [DataRow("protected", "\"W10\"")] // []
    [DataRow("protected", "{}")]
    [DataRow("recipients", null)]
    [DataRow("recipients", "[]")]
    [DataRow("recipients", "{}")]
    [DataRow("recipients", "[null]")]
    [DataRow("recipients", "[{\"encrypted_key\":\"AAAA\"}]")]
    [DataRow("recipients", "[{\"header\":{\"kid\":\"a\"}}]")]
    [DataRow("recipients", "[{\"header\":{\"alg\":\"dir\"}}]")]
    [DataRow("recipients", "[{\"header\":{\"alg\":\"dir\",\"kid\":1}}]")]
    [DataRow("recipients", "[{\"header\":{\"alg\":\"dir\",\"kid\":\"a\"},\"encrypted_key\":\"A\"}]")]
    [DataRow("recipients", "[{\"header\":{\"alg\":\"dir\",\"kid\":\"a\"},\"encrypted_key\":null}]")]
    [DataRow("unprotected", "1")]
    [DataRow("aad", "\"AAAA\"")]
    [DataRow("iv", null)]
    [DataRow("iv", "\"AAAAAAAAAAAAAAA\"")] // 11 bytes
    [DataRow("ciphertext", null)]
    [DataRow("ciphertext", "\"AA==\"")]
    [DataRow("ciphertext", "\"AB\"")] // trailing bits set
    [DataRow("tag", "\"AAAAAAAAAAAAAAAA\"")] // 12 bytes
    public void Parse_MalformedMember_Rejected(string name, string? value)
    {
        JsonObject file = JsonNode.Parse(new VaultFileSample().ToText())!.AsObject();
        file.Remove(name);
        if (value is not null)
        {
            file.Add(name, JsonNode.Parse(value));
        }

        Assert.ThrowsException<InvalidVaultFileException>(() => JweFile.Parse(file.ToJsonString()));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("[]")]
    [DataRow("a.b.c.d.e")]
    [DataRow("{\"a\":\"\ud800\"}")]
    [DataRow("{\"iv\":\"AA\",\"iv\":\"AA\"}")]
    [DataRow("{\"unprotected\":{\"a\":{\"b\":1,\"b\":1}}}")]
    public void Parse_NotAStrictJsonObject_Rejected(string text)
        => Assert.ThrowsException<InvalidVaultFileException>(() => JweFile.Parse(text));

    [TestMethod]
    public void Parse_DuplicateInProtectedHeader_Rejected()
    {
        string text = new VaultFileSample().ToText(rawHeader: "{\"enc\":\"A256GCM\",\"enc\":\"A256GCM\"}");

        StringAssert.Contains(
            Assert.ThrowsException<InvalidVaultFileException>(() => JweFile.Parse(text)).Message, "duplicate");
    }

    private static JsonObject Write(JsonObject? header = null)
    {
        var recipient = new JweRecipientEntry(new JsonObject { ["alg"] = "dir", ["kid"] = "com.example.key" }, Array.Empty<byte>());
        JweFile file = JweFile.Encrypt(
            header ?? UvfProtectedHeader.Create(2), "{}"u8.ToArray(), RandomNumberGenerator.GetBytes(32), new[] { recipient });
        return JsonNode.Parse(file.Serialize())!.AsObject();
    }

    private static void AssertIntegrityFailure(string file, byte[] cek)
        => StringAssert.Contains(
            Assert.ThrowsException<InvalidVaultFileException>(() => JweFile.Parse(file).Decrypt(cek)).Message, "integrity");
}
