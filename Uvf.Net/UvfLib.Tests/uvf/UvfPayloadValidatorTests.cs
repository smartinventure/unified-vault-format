using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;

namespace UvfLib.Tests.Uvf;

/// <summary>The rules of implementation-notes.md, "Validation on Unlock". Each test checks that the right rule rejects.</summary>
[TestClass]
public class UvfPayloadValidatorTests
{
    private static readonly SpecVectors Vectors = SpecVectors.Load(2);

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void Validate_ConformingFile_Accepted(int version)
    {
        new VaultFileSample(version).Open();
    }

    [TestMethod]
    [DataRow("enc", "\"A128GCM\"", "'enc'")]
    [DataRow("enc", null, "'enc'")]
    [DataRow("cty", "\"application/json\"", "'cty'")]
    [DataRow("cty", null, "'cty'")]
    [DataRow("crit", null, "'crit'")]
    [DataRow("crit", "[]", "'crit'")]
    [DataRow("crit", "[1]", "'crit'")]
    [DataRow("crit", "\"uvf.spec.version\"", "'crit'")]
    [DataRow("crit", "[\"com.example.other\"]", "'crit'")]
    [DataRow("crit", "[\"uvf.spec.version\",\"com.example.other\"]", "'crit'")]
    [DataRow("uvf.spec.version", "0", "'uvf.spec.version'")]
    [DataRow("uvf.spec.version", "3", "'uvf.spec.version'")]
    [DataRow("uvf.spec.version", "\"2\"", "'uvf.spec.version'")]
    [DataRow("uvf.spec.version", "2.5", "'uvf.spec.version'")]
    [DataRow("uvf.spec.version", null, "'uvf.spec.version'")]
    [DataRow("zip", "\"DEF\"", "'zip'")]
    [DataRow("zip", "null", "'zip'")]
    [DataRow("alg", "\"PBES2-HS512+A256KW\"", "'alg'")]
    [DataRow("kid", "\"com.example.vaultpassword\"", "'kid'")]
    public void Validate_ProtectedHeader_Rejected(string name, string? value, string reason)
    {
        var sample = new VaultFileSample();
        sample.ProtectedHeader.Remove(name);
        if (value is not null)
        {
            sample.ProtectedHeader.Add(name, JsonNode.Parse(value));
        }

        JweFile file = JweFile.Parse(sample.ToText());
        UvfPayload payload = UvfPayload.Parse(System.Text.Encoding.UTF8.GetBytes(sample.Payload.ToJsonString()), 2);

        AssertRejected(() => UvfPayloadValidator.Validate(file, payload, SeedPins.None), reason);
        AssertRejected(() => file.Decrypt(sample.Cek), reason);
    }

    [TestMethod]
    public void Validate_DuplicateKeyId_Rejected() => AssertRejected(
        sample => sample.Recipients.Add(sample.Recipients[0]!.DeepClone()), "same kid");

    [TestMethod]
    public void Validate_RecipientWithoutDetails_Rejected() => AssertRejected(
        sample => sample.Payload["recipientDetails"]!.AsObject().Remove(VaultFileSample.PublicKeyId), "no recipientDetails");

    [TestMethod]
    public void Validate_DetailsWithoutRecipient_Rejected() => AssertRejected(
        sample => sample.Recipients.RemoveAt(1), "without a recipient");

    [TestMethod]
    public void Validate_AlgorithmDiffersFromDetails_Rejected() => AssertRejected(
        sample => sample.DetailsOf(VaultFileSample.PasswordKeyId)["alg"] = "A256KW", "alg of a recipient");

    [TestMethod]
    public void Validate_DetailsWithoutAlgorithm_Rejected() => AssertRejected(
        sample => sample.DetailsOf(VaultFileSample.PasswordKeyId).Remove("alg"), "alg of a recipient");

    [TestMethod]
    public void Validate_PublicKeyOfSymmetricRecipient_Rejected() => AssertRejected(
        sample => sample.DetailsOf(VaultFileSample.PasswordKeyId)["jwk"] = new JsonObject { ["kty"] = "oct" },
        "symmetric recipient");

    [TestMethod]
    public void Validate_PublicKeyRecipientWithoutKey_Rejected() => AssertRejected(
        sample => sample.DetailsOf(VaultFileSample.PublicKeyId).Remove("jwk"), "no jwk");

    [TestMethod]
    [DataRow("\"ECDH-ES\"")]
    [DataRow("1")]
    public void Validate_AlgorithmOfKeyDiffers_Rejected(string algorithm) => AssertRejected(
        sample => sample.DetailsOf(VaultFileSample.PublicKeyId)["jwk"]!["alg"] = JsonNode.Parse(algorithm), "alg of a jwk");

    [TestMethod]
    public void Validate_KeyIsNoObject_Rejected() => AssertRejected(
        sample => sample.DetailsOf(VaultFileSample.PublicKeyId)["jwk"] = "AA", "jwk is not");

    [TestMethod]
    public void Validate_NoSeeds_Rejected() => AssertRejected(sample => sample.Payload["seeds"] = new JsonObject(), "no seeds");

    [TestMethod]
    public void Validate_SeedsMissing_Rejected() => AssertRejected(sample => sample.Payload.Remove("seeds"), "no seeds");

    [TestMethod]
    [DataRow(31)]
    [DataRow(33)]
    public void Validate_SeedOfWrongLength_Rejected(int length) => AssertRejected(
        sample => sample.Payload["seeds"]!["AAAAAA"] = Base64Url.Encode(new byte[length]), "seed does not have 32");

    [TestMethod]
    [DataRow("AAAAAA")]
    [DataRow("HDZU2w==")] // the right ID, but padded
    [DataRow("HDZU2x")] // the right ID with trailing bits set
    public void Validate_SeedIdDoesNotMatch_Rejected(string id) => AssertRejected(
        sample => sample.Payload["seeds"]![id] = Base64Url.Encode(Vectors.Seeds[2].Seed), "seed ID");

    [TestMethod]
    [DataRow("initialSeed")]
    [DataRow("latestSeed")]
    public void Validate_UnknownSeedReferenced_Rejected(string member)
    {
        AssertRejected(sample => sample.Payload[member] = "HDZU2w", member);
        AssertRejected(sample => sample.Payload.Remove(member), member);
    }

    [TestMethod]
    [DataRow(16)]
    [DataRow(0)]
    [DataRow(33)]
    public void Validate_SaltOfWrongLength_Rejected(int length) => AssertRejected(
        sample => sample.Payload["kdfSalt"] = Base64Url.Encode(new byte[length]), "kdfSalt");

    [TestMethod]
    [DataRow("fileFormat")]
    [DataRow("nameFormat")]
    [DataRow("kdf")]
    public void Validate_UnknownFormat_Rejected(string member)
    {
        AssertRejected(sample => sample.Payload[member] = "AES-512", member);
        AssertRejected(sample => sample.Payload.Remove(member), member);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(45)]
    [DataRow(-2)]
    public void Validate_ThresholdOutOfBounds_Rejected(int threshold) => AssertRejected(
        sample => sample.Payload["nameShorteningThreshold"] = threshold, "nameShorteningThreshold");

    [TestMethod]
    public void Validate_PinnedSeedMissing_Rejected()
    {
        var pins = new SeedPins(new[] { Vectors.Seeds[0].SeedDigest, Vectors.Seeds[2].SeedDigest });

        Assert.ThrowsException<VaultFileRolledBackException>(() => new VaultFileSample().Open(pins));
    }

    [TestMethod]
    public void Validate_PinWithSameIdButOtherDigest_Rejected()
    {
        byte[] digest = (byte[])Vectors.Seeds[1].SeedDigest.Clone();
        digest[^1] ^= 1;

        Assert.ThrowsException<VaultFileRolledBackException>(() => new VaultFileSample().Open(new SeedPins(new[] { digest })));
    }

    [TestMethod]
    public void Validate_AllPinnedSeedsPresent_Accepted()
    {
        UvfPayload payload = new VaultFileSample().Open(new SeedPins(new[] { Vectors.Seeds[0].SeedDigest }));

        new VaultFileSample().Open(new SeedPins(SeedPins.DigestsOf(payload)));
    }

    [TestMethod]
    [DataRow("p2c", "999")]
    [DataRow("p2c", "5000001")]
    [DataRow("p2c", "\"1000\"")]
    [DataRow("p2s", "\"AAAA\"")]
    public void Validate_UnusablePasswordRecipient_Accepted(string parameter, string value)
    {
        var sample = new VaultFileSample();
        sample.PasswordHeader[parameter] = JsonNode.Parse(value);

        sample.Open();
    }

    [TestMethod]
    public void Validate_UnusableScryptRecipient_Accepted()
    {
        const string keyId = "io.speedbits.uvf.admin";
        var sample = new VaultFileSample();
        sample.Recipients.Add(VaultFileSample.Recipient(
            "A256KW", keyId, "\"io.speedbits.uvf.scrypt\":{\"n\":1024,\"r\":8,\"p\":1,\"salt\":\"AAAAAAAAAAAAAAAAAAAAAA\"}"));
        sample.Payload["recipientDetails"]![keyId] = new JsonObject { ["alg"] = "A256KW" };

        sample.Open();
    }

    [TestMethod]
    [DataRow(2, 1)]
    [DataRow(1, 2)]
    public void Validate_PayloadParsedForOtherVersion_Throws(int fileVersion, int parsedVersion)
    {
        var sample = new VaultFileSample(fileVersion);
        sample.Payload["nameShorteningThreshold"] = 100;
        JweFile file = JweFile.Parse(sample.ToText());
        UvfPayload payload = UvfPayload.Parse(file.Decrypt(sample.Cek), parsedVersion);

        Assert.ThrowsException<ArgumentException>(() => UvfPayloadValidator.Validate(file, payload, SeedPins.None));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(-1)]
    [DataRow(46)]
    public void Validate_ThresholdAllowed_Accepted(int? threshold)
    {
        var sample = new VaultFileSample();
        if (threshold is not null)
        {
            sample.Payload["nameShorteningThreshold"] = threshold;
        }

        Assert.AreEqual(threshold, sample.Open().NameShorteningThreshold);
    }

    [TestMethod]
    [DataRow("100")]
    [DataRow("0")]
    [DataRow("null")]
    [DataRow("\"off\"")]
    [DataRow("123456789012345678901234567890")]
    public void Validate_ThresholdInVersion1_IgnoredAndPreserved(string value)
    {
        var sample = new VaultFileSample(version: 1);
        sample.Payload["nameShorteningThreshold"] = JsonNode.Parse(value);

        UvfPayload payload = sample.Open();

        Assert.IsNull(payload.NameShorteningThreshold);
        JsonObject written = JsonNode.Parse(payload.ToUtf8Json())!.AsObject();
        Assert.AreEqual(value, written["nameShorteningThreshold"]?.ToJsonString() ?? "null");
    }

    [TestMethod]
    public void Validate_UnknownParametersAndMembers_Accepted()
    {
        var sample = new VaultFileSample();
        sample.ProtectedHeader["com.example.other"] = 1;
        sample.PasswordHeader["com.example.other"] = 1;
        sample.File["unprotected"] = new JsonObject { ["alg"] = "dir", ["com.example.other"] = 1 };
        sample.File["com.example.other"] = 1;
        sample.Payload["com.example.other"] = new JsonObject();
        sample.DetailsOf(VaultFileSample.PasswordKeyId)["com.example.other"] = 1;
        sample.DetailsOf(VaultFileSample.PasswordKeyId)[UvfSpec.VendorPrefix + "password"] = "nonsense";

        sample.Open();
    }

    [TestMethod]
    [DataRow("\"dir\"", null)]
    [DataRow("\"com.example.alg\"", null)]
    [DataRow("\"com.example.alg\"", "{}")]
    [DataRow("\"HPKE-9-KE\"", "{}")]
    [DataRow("\"RSA-OAEP-256\"", "{}")]
    public void Validate_RecipientOfOtherApplication_Accepted(string algorithm, string? jwk)
    {
        var sample = new VaultFileSample();
        var details = new JsonObject { ["alg"] = JsonNode.Parse(algorithm) };
        if (jwk is not null)
        {
            details["jwk"] = JsonNode.Parse(jwk);
        }

        sample.Recipients.Add(VaultFileSample.Recipient(algorithm.Trim('"'), "org.example.key"));
        sample.Payload["recipientDetails"]!["org.example.key"] = details;

        sample.Open();
    }

    private static void AssertRejected(Action<VaultFileSample> change, string reason)
    {
        var sample = new VaultFileSample();
        change(sample);
        AssertRejected(() => sample.Open(), reason);
    }

    private static void AssertRejected(Action open, string reason)
        => StringAssert.Contains(Assert.ThrowsException<InvalidVaultFileException>(open).Message, reason);
}
