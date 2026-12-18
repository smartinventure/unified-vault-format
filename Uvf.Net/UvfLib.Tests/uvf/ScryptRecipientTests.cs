using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Tests.Uvf;

[TestClass]
public class ScryptRecipientTests
{
    private const string KeyId = "com.example.user";

    private static readonly byte[] Cek = PasswordRecipientTests.ContentKey;

    [TestMethod]
    public void TryUnwrap_WrongPassword_ReturnsNull()
    {
        using var key = new PasswordKey("Secret".ToCharArray());

        Assert.IsNull(key.TryUnwrap(CreateScrypt("secret")));
    }

    [TestMethod]
    public void TryUnwrap_ScryptRecipient_GivesKey()
    {
        JweRecipientEntry entry = CreateScrypt("secret");
        using var key = new PasswordKey("secret".ToCharArray());

        CollectionAssert.AreEqual(Cek, key.TryUnwrap(entry));
        JsonObject parameters = entry.Header["io.speedbits.uvf.scrypt"]!.AsObject();
        CollectionAssert.AreEqual(new[] { "alg", "kid", "io.speedbits.uvf.scrypt" }, entry.Header.Select(m => m.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "n", "r", "p", "salt" }, parameters.Select(m => m.Key).ToArray());
        Assert.AreEqual("A256KW", entry.Algorithm);
    }

    // The KEK comes from Python's hashlib.scrypt(b"password", salt=bytes(range(16)), n=16384, r=8, p=2, dklen=32). It was
    // used to wrap the bytes 80 to 9f with AES key wrap (RFC 3394) written in Python over the openssl command's AES.
    [TestMethod]
    public void TryUnwrap_ScryptRecipientFromOtherImplementation_GivesKeys()
    {
        JsonObject header = JsonNode.Parse("""
            {"alg":"A256KW","kid":"a","io.speedbits.uvf.scrypt":{"n":16384,"r":8,"p":2,"salt":"AAECAwQFBgcICQoLDA0ODw"}}
            """)!.AsObject();
        var entry = new JweRecipientEntry(
            header, Base64Url.Decode("j0NztRJd79TFX6zk5f-c-HmN1ZENnAz8sGyA8vgq4RaMuQqTBq-FUw"));
        using var key = new PasswordKey("password".ToCharArray());

        byte[] cek = key.TryUnwrap(entry, out byte[]? kek)!;

        Assert.AreEqual("9FEE16461AFA33C4BEBD51F27AB7B30B134E1E5D93EFF36C4A6D25CA782F061A", Convert.ToHexString(kek!));
        CollectionAssert.AreEqual(Enumerable.Range(0x80, 32).Select(value => (byte)value).ToArray(), cek);
    }

    [TestMethod]
    public void Wrap_ScryptParameters_WrittenUnderTheirNames()
    {
        var parameters = new ScryptParameters(cost: 16_384, blockSize: 8, parallelization: 2);

        JsonObject written = ScryptRecipient.Wrap(KeyId, parameters, kek: new byte[32], Cek)
            .Header["io.speedbits.uvf.scrypt"]!.AsObject();

        written.Remove("salt");
        Assert.AreEqual("{\"n\":16384,\"r\":8,\"p\":2}", written.ToJsonString());
    }

    [TestMethod]
    public void CreateDetails_Scrypt_CommitsToCost()
    {
        RecipientDetails details = ScryptRecipient.CreateDetails(new ScryptParameters());

        Assert.AreEqual("A256KW", details.Alg);
        Assert.AreEqual("{\"n\":32768,\"r\":8,\"p\":1}", details.Other["io.speedbits.uvf.scrypt"].GetRawText());
    }

    [TestMethod]
    [DataRow("n", "32767")]
    [DataRow("n", "8192")]
    [DataRow("n", "0")]
    [DataRow("n", "-2147483648")]
    [DataRow("n", "524288")] // 512 MiB with r = 8
    [DataRow("r", "0")]
    [DataRow("r", "65")] // just above 256 MiB
    [DataRow("r", "2147483647")]
    [DataRow("p", "0")]
    [DataRow("p", "5")]
    [DataRow("salt", "\"AAAA\"")]
    [DataRow("salt", null)]
    public void TryUnwrap_ScryptParametersUnusable_Throws(string name, string? value)
    {
        JsonObject header = ScryptRecipient.Wrap(KeyId, new ScryptParameters(), kek: new byte[32], Cek).Header;
        PasswordRecipientTests.AssertRejectedWithoutKeyDerivation(header, header["io.speedbits.uvf.scrypt"]!.AsObject(), name, value);
    }

    private static JweRecipientEntry CreateScrypt(string password)
    {
        using var key = new PasswordKey(password.ToCharArray());
        var parameters = new ScryptParameters(cost: 1 << 14); // the lowest, for 16 MiB of memory
        return ScryptRecipient.Wrap(KeyId, parameters, key.DeriveKek(parameters), Cek);
    }
}
