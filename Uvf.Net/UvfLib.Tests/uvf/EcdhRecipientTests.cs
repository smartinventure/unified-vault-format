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
public class EcdhRecipientTests
{
    private const string KeyId = "com.example.userkey.42";

    private static readonly byte[] Cek = PasswordRecipientTests.ContentKey;

    [TestMethod]
    public void TryUnwrap_RightKey_GivesKey()
    {
        using ECDiffieHellman alice = CreateKey();
        JweRecipientEntry entry = EcdhRecipient.Wrap(KeyId, P384Jwk.FromKey(alice), Cek);

        CollectionAssert.AreEqual(Cek, new EcdhPrivateKey(alice).TryUnwrap(entry));
        CollectionAssert.AreEqual(new[] { "alg", "kid", "epk" }, entry.Header.Select(member => member.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "kty", "crv", "x", "y" }, EphemeralKeyOf(entry.Header).Select(m => m.Key).ToArray());
    }

    [TestMethod]
    public void TryUnwrap_OtherKeyOrRecipient_ReturnsNull()
    {
        using ECDiffieHellman alice = CreateKey();
        using ECDiffieHellman bob = CreateKey();
        var key = new EcdhPrivateKey(bob);
        var password = new JweRecipientEntry(new JsonObject { ["alg"] = "PBES2-HS512+A256KW", ["kid"] = KeyId }, new byte[40]);

        Assert.IsNull(key.TryUnwrap(EcdhRecipient.Wrap(KeyId, P384Jwk.FromKey(alice), Cek)));
        Assert.IsFalse(key.CanUnwrap(password));
        Assert.IsNull(key.TryUnwrap(password));
    }

    [TestMethod]
    public void Wrap_Twice_UsesFreshEphemeralKey()
    {
        using ECDiffieHellman alice = CreateKey();
        P384Jwk publicKey = P384Jwk.FromKey(alice);

        Assert.AreNotEqual(
            EphemeralKeyOf(EcdhRecipient.Wrap(KeyId, publicKey, Cek).Header)["x"]!.GetValue<string>(),
            EphemeralKeyOf(EcdhRecipient.Wrap(KeyId, publicKey, Cek).Header)["x"]!.GetValue<string>());
    }

    [TestMethod]
    public void Wrap_PublicKeyRecipient_JoseOpensIt()
    {
        using ECDiffieHellman alice = CreateKey();

        PasswordRecipientTests.AssertJoseDecrypts(
            EcdhRecipient.Wrap(KeyId, P384Jwk.FromKey(alice), Cek), new Jose.Jwk(alice, isPrivate: true));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TryUnwrap_WrittenByJose_GivesPayload(bool hasPartyInfo)
    {
        using ECDiffieHellman alice = CreateKey();
        var headers = new Dictionary<string, object> { ["kid"] = KeyId };
        if (hasPartyInfo)
        {
            headers["apu"] = Base64Url.EncodeString("Alice");
            headers["apv"] = Base64Url.EncodeString("Bob");
        }

        JweFile file = PasswordRecipientTests.WriteWithJose(
            new Jose.JweRecipient(Jose.JweAlgorithm.ECDH_ES_A256KW, new Jose.Jwk(alice, isPrivate: false), headers));

        CollectionAssert.AreEqual("{}"u8.ToArray(), file.Decrypt(new EcdhPrivateKey(alice).TryUnwrap(file.Recipients[0])));
    }

    [TestMethod]
    public void DeriveKey_Rfc7518AppendixC_MatchesPublishedKey()
    {
        using ECDiffieHellman alice = ImportP256(
            "gI0GAILBdu7T53akrFmMyGcsF3n5dO7MmwNBHKW5SV0",
            "SLW_xSffzlPWrHEVI30DHM_4egVwt3NQqeUD7nMFpps",
            "0_NxaRPUMQoAJt50Gz8YiTr8gRTwyEaCumd-MToTmIo");
        using ECDiffieHellman bob = ImportP256(
            "weNJy2HscCSM6AEDTDg04biOvhFhyyWvOHQfeF_PxMQ",
            "e8lnCO-AlStT-NJVX-crhB7QRYhiix03illJOVAOyck",
            "VEmDZpDXXK8p8N0Cndsxs924q6nS1RXFASRl6BfUqdw");
        var info = new ConcatKdfInfo("A128GCM", "Alice"u8.ToArray(), "Bob"u8.ToArray(), KeyLength: 16);

        Assert.AreEqual("VqqN6vgjbSBcIijNcacQGg", Base64Url.Encode(ConcatKdf.DeriveKey(alice, bob, info)));
        Assert.AreEqual("VqqN6vgjbSBcIijNcacQGg", Base64Url.Encode(ConcatKdf.DeriveKey(bob, alice, info)));
    }

    [TestMethod]
    public void DeriveKey_AppendixCInputsOnP384_MatchesJose()
    {
        using ECDiffieHellman alice = CreateKey();
        using ECDiffieHellman bob = CreateKey();
        byte[] partyU = "Alice"u8.ToArray();
        byte[] partyV = "Bob"u8.ToArray();

        byte[] expected = Jose.ConcatKDF.DeriveEcdhKey(
            bob, alice, 256, WithLength(Encoding.ASCII.GetBytes("ECDH-ES+A256KW")), WithLength(partyV), WithLength(partyU), new byte[] { 0, 0, 1, 0 });

        CollectionAssert.AreEqual(
            expected, ConcatKdf.DeriveKey(alice, bob, new ConcatKdfInfo("ECDH-ES+A256KW", partyU, partyV, KeyLength: 32)));
    }

    [TestMethod]
    [DataRow("kty", "\"OKP\"")]
    [DataRow("kty", null)]
    [DataRow("crv", "\"P-256\"")]
    [DataRow("crv", "1")]
    [DataRow("x", null)]
    [DataRow("x", "\"AAAA\"")]
    [DataRow("y", "\"AAAA\"")]
    [DataRow("y", "1")]
    public void Parse_MalformedKey_Rejected(string name, string? value)
    {
        using ECDiffieHellman alice = CreateKey();
        JsonObject jwk = P384Jwk.FromKey(alice).ToJson();
        jwk.Remove(name);
        if (value is not null)
        {
            jwk.Add(name, JsonNode.Parse(value));
        }

        AssertRejected(jwk);
    }

    [TestMethod]
    public void Parse_PointNotOnCurve_Rejected()
    {
        using ECDiffieHellman alice = CreateKey();
        JsonObject jwk = P384Jwk.FromKey(alice).ToJson();
        byte[] y = Base64Url.Decode(jwk["y"]!.GetValue<string>());
        y[^1] ^= 1;
        jwk["y"] = Base64Url.Encode(y);
        AssertRejectedEverywhere(jwk);

        jwk["x"] = Base64Url.Encode(new byte[48]);
        jwk["y"] = Base64Url.Encode(new byte[48]);
        AssertRejectedEverywhere(jwk);

        jwk["x"] = Base64Url.Encode(Enumerable.Repeat((byte)0xff, 48).ToArray()); // above the prime
        AssertRejectedEverywhere(jwk);
    }

    [TestMethod]
    public void Parse_OwnDetails_GiveSameKey()
    {
        using ECDiffieHellman alice = CreateKey();
        RecipientDetails details = EcdhRecipient.CreateDetails(P384Jwk.FromKey(alice));

        Assert.AreEqual("ECDH-ES+A256KW", details.Alg);
        Assert.AreEqual(P384Jwk.FromKey(alice).ToJson().ToJsonString(), P384Jwk.Parse(details.Jwk!.Value).ToJson().ToJsonString());
    }

    [TestMethod]
    [DataRow("crv", "P-256")]
    [DataRow("crv", "X25519")]
    [DataRow("kty", "OKP")]
    public void TryUnwrap_KeyOfOtherKind_ReturnsNull(string name, string value)
    {
        using ECDiffieHellman alice = CreateKey();
        JweRecipientEntry entry = EcdhRecipient.Wrap(KeyId, P384Jwk.FromKey(alice), Cek);
        JsonObject header = entry.Header;
        EphemeralKeyOf(header)[name] = value;
        var key = new EcdhPrivateKey(alice);
        var other = new JweRecipientEntry(header, entry.EncryptedKey);

        Assert.IsTrue(key.CanUnwrap(entry));
        Assert.IsFalse(key.CanUnwrap(other));
        Assert.IsNull(key.TryUnwrap(other));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("1")]
    [DataRow("{}")]
    [DataRow("{\"kty\":\"EC\"}")]
    [DataRow("{\"kty\":\"EC\",\"crv\":1}")]
    [DataRow("{\"kty\":\"EC\",\"crv\":\"P-384\",\"x\":\"AAAA\",\"y\":\"AAAA\"}")]
    public void TryUnwrap_MalformedEphemeralKey_Throws(string? ephemeralKey)
    {
        using ECDiffieHellman alice = CreateKey();
        var header = new JsonObject { ["alg"] = "ECDH-ES+A256KW", ["kid"] = KeyId };
        if (ephemeralKey is not null)
        {
            header["epk"] = JsonNode.Parse(ephemeralKey);
        }

        var key = new EcdhPrivateKey(alice);
        var entry = new JweRecipientEntry(header, new byte[40]);

        Assert.IsTrue(key.CanUnwrap(entry));
        Assert.ThrowsException<InvalidVaultFileException>(() => key.TryUnwrap(entry));
    }

    [TestMethod]
    public void EcdhPrivateKey_OtherCurve_Throws()
    {
        using ECDiffieHellman p256 = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using ECDiffieHellman brainpool = ECDiffieHellman.Create(ECCurve.NamedCurves.brainpoolP384r1);

        Assert.ThrowsException<ArgumentException>(() => new EcdhPrivateKey(p256));
        Assert.ThrowsException<ArgumentException>(() => new EcdhPrivateKey(brainpool));
    }

    private static void AssertRejected(JsonObject jwk)
        => Assert.ThrowsException<InvalidVaultFileException>(() => P384Jwk.Parse(jwk));

    // The second way in: as ephemeral key in a header.
    private static void AssertRejectedEverywhere(JsonObject jwk)
    {
        AssertRejected(jwk);
        using ECDiffieHellman alice = CreateKey();
        JweRecipientEntry entry = EcdhRecipient.Wrap(KeyId, P384Jwk.FromKey(alice), Cek);
        JsonObject header = entry.Header;
        header["epk"] = jwk.DeepClone();

        Assert.ThrowsException<InvalidVaultFileException>(
            () => new EcdhPrivateKey(alice).TryUnwrap(new JweRecipientEntry(header, entry.EncryptedKey)));
    }

    private static ECDiffieHellman CreateKey() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);

    private static JsonObject EphemeralKeyOf(JsonObject header) => header["epk"]!.AsObject();

    private static byte[] WithLength(byte[] data) => new byte[] { 0, 0, 0, (byte)data.Length }.Concat(data).ToArray();

    private static ECDiffieHellman ImportP256(string x, string y, string d) => ECDiffieHellman.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint { X = Base64Url.Decode(x), Y = Base64Url.Decode(y) },
        D = Base64Url.Decode(d),
    });
}
