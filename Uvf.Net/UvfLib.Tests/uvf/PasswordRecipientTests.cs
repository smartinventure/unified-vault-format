using System.Diagnostics;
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
public class PasswordRecipientTests
{
    private const string KeyId = "com.example.user";
    private const string Composed = "caf\u00e9";
    private const string Decomposed = "cafe\u0301";
    private const int FewIterations = Pbes2Parameters.MinIterations;

    private static readonly byte[] Cek = RandomNumberGenerator.GetBytes(32);

    [TestMethod]
    public void TryUnwrap_RightPassword_GivesKeys()
    {
        using var key = new PasswordKey("secret".ToCharArray());
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(FewIterations);
        byte[] kek = key.DeriveKek(parameters);

        JweRecipientEntry entry = PasswordRecipient.Wrap(KeyId, parameters, kek, Cek);

        CollectionAssert.AreEqual(Cek, key.TryUnwrap(entry));
        CollectionAssert.AreEqual(Cek, key.TryUnwrap(entry, out byte[]? returnedKek));
        CollectionAssert.AreEqual(kek, returnedKek);
    }

    [TestMethod]
    public void TryUnwrap_WrongPassword_ReturnsNull()
    {
        using var key = new PasswordKey("Secret".ToCharArray());

        Assert.IsNull(key.TryUnwrap(CreatePbes2("secret"), out byte[]? kek));
        Assert.IsNull(kek);
        Assert.IsNull(key.TryUnwrap(CreateScrypt("secret")));
    }

    [TestMethod]
    public void TryUnwrap_OtherKindOfRecipient_ReturnsNull()
    {
        using var key = new PasswordKey("secret".ToCharArray());
        var foreign = new JweRecipientEntry(new JsonObject { ["alg"] = "A256KW", ["kid"] = KeyId }, new byte[40]);

        Assert.IsFalse(key.CanUnwrap(foreign));
        Assert.IsNull(key.TryUnwrap(foreign));
    }

    [TestMethod]
    public void Wrap_NewUser_StandardHeaderOnly()
    {
        JsonObject header = CreatePbes2("secret").Header;

        CollectionAssert.AreEqual(new[] { "alg", "kid", "p2s", "p2c" }, header.Select(member => member.Key).ToArray());
        Assert.AreEqual("PBES2-HS512+A256KW", header["alg"]!.GetValue<string>());
        Assert.AreEqual(16, Base64Url.Decode(header["p2s"]!.GetValue<string>()).Length);
        Assert.AreEqual(FewIterations, header["p2c"]!.GetValue<int>());
    }

    [TestMethod]
    public void CreateNew_Defaults_FreshSaltAnd210000Iterations()
    {
        Pbes2Parameters first = Pbes2Parameters.CreateNew();

        Assert.AreEqual(210_000, first.Iterations);
        CollectionAssert.AreNotEqual(first.Salt, Pbes2Parameters.CreateNew().Salt);
    }

    [TestMethod]
    public void Wrap_DefaultParameters_JoseOpensWithPasswordOnly()
    {
        using var key = new PasswordKey(Composed.ToCharArray());
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew();
        JweRecipientEntry entry = PasswordRecipient.Wrap(KeyId, parameters, key.DeriveKek(parameters), Cek);

        AssertJoseDecrypts(entry, Composed);
    }

    [TestMethod]
    public void TryUnwrap_WrittenByJose_GivesPayload()
    {
        JweFile file = WriteWithJose(new Jose.JweRecipient(
            Jose.JweAlgorithm.PBES2_HS512_A256KW, "secret", new Dictionary<string, object> { ["kid"] = KeyId }));
        using var key = new PasswordKey("secret".ToCharArray());

        CollectionAssert.AreEqual("{}"u8.ToArray(), file.Decrypt(key.TryUnwrap(file.Recipients[0])));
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

    [TestMethod]
    public void CreateDetails_Scrypt_CommitsToCost()
    {
        RecipientDetails details = ScryptRecipient.CreateDetails(new ScryptParameters());

        Assert.AreEqual("A256KW", details.Alg);
        Assert.AreEqual("{\"n\":32768,\"r\":8,\"p\":1}", details.Other["io.speedbits.uvf.scrypt"].GetRawText());
    }

    [TestMethod]
    [DataRow("p2c", "999")]
    [DataRow("p2c", "5000001")]
    [DataRow("p2c", "-1")]
    [DataRow("p2c", "99999999999")]
    [DataRow("p2c", "\"1000\"")]
    [DataRow("p2c", null)]
    [DataRow("p2s", "\"AAAAAAAAAA\"")] // 7 bytes
    [DataRow("p2s", "\"AAAAAAAAAAAAAAAAAAAAAA==\"")]
    [DataRow("p2s", null)]
    public void TryUnwrap_Pbes2ParametersUnusable_Throws(string name, string? value)
    {
        JsonObject header = CreatePbes2("secret").Header;
        AssertRejectedWithoutKeyDerivation(header, header, name, value);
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
        AssertRejectedWithoutKeyDerivation(header, header["io.speedbits.uvf.scrypt"]!.AsObject(), name, value);
    }

    [TestMethod]
    public void Constructors_LimitsIncluded_Accepted()
    {
        Assert.AreEqual(5_000_000, Pbes2Parameters.CreateNew(5_000_000).Iterations);
        Assert.AreEqual(1 << 14, new ScryptParameters(cost: 1 << 14).Cost);
        Assert.AreEqual(1 << 18, new ScryptParameters(cost: 1 << 18, blockSize: 8, parallelization: 4).Cost); // 256 MiB
        Assert.ThrowsException<ArgumentException>(() => Pbes2Parameters.CreateNew(999));
        Assert.ThrowsException<ArgumentException>(() => new ScryptParameters(cost: 1 << 16, blockSize: 1));
    }

    [TestMethod]
    public void TryUnwrap_EncryptedKeyOfWrongLength_Throws()
    {
        using var key = new PasswordKey("secret".ToCharArray());
        var entry = new JweRecipientEntry(CreatePbes2("secret").Header, new byte[48]);

        Assert.ThrowsException<InvalidVaultFileException>(() => key.TryUnwrap(entry));
    }

    [TestMethod]
    public void TryUnwrap_PasswordTypedInOtherNormalizationForm_GivesKey()
    {
        using var composed = new PasswordKey(Composed.ToCharArray());
        using var decomposed = new PasswordKey(Decomposed.ToCharArray());

        CollectionAssert.AreEqual(Cek, composed.TryUnwrap(CreatePbes2(Decomposed)));
        CollectionAssert.AreEqual(Cek, decomposed.TryUnwrap(CreatePbes2(Composed)));
    }

    [TestMethod]
    public void TryUnwrap_WrittenWithoutNormalization_OpensAsTyped()
    {
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(FewIterations);
        byte[] kek = PasswordRecipient.DeriveKek(Encoding.UTF8.GetBytes(Decomposed), parameters);
        JweRecipientEntry entry = PasswordRecipient.Wrap(KeyId, parameters, kek, Cek);
        using var asTyped = new PasswordKey(Decomposed.ToCharArray());
        using var composed = new PasswordKey(Composed.ToCharArray());

        CollectionAssert.AreEqual(Cek, asTyped.TryUnwrap(entry, out byte[]? returnedKek));
        CollectionAssert.AreEqual(kek, returnedKek);
        Assert.IsNull(composed.TryUnwrap(entry));
    }

    [TestMethod]
    public void PasswordKey_InvalidUnicode_Throws()
    {
        InvalidPassphraseException e = Assert.ThrowsException<InvalidPassphraseException>(
            () => new PasswordKey(new[] { 'a', '\ud800' }));

        Assert.IsNull(e.InnerException);
    }

    [TestMethod]
    public void TryUnwrap_AfterDispose_Throws()
    {
        var key = new PasswordKey("secret".ToCharArray());
        key.Dispose();

        Assert.ThrowsException<ObjectDisposedException>(() => key.TryUnwrap(CreatePbes2("secret")));
    }

    /// <summary>A file written by Jose.JWT. It needs a second recipient, because for one it uses the flattened syntax.</summary>
    internal static JweFile WriteWithJose(Jose.JweRecipient recipient)
    {
        var other = new Jose.JweRecipient(
            Jose.JweAlgorithm.A256KW, new byte[32], new Dictionary<string, object> { ["kid"] = "com.example.other" });
        return JweFile.Parse(Jose.JWE.Encrypt(
            "{}",
            new[] { recipient, other },
            Jose.JweEncryption.A256GCM,
            mode: Jose.SerializationMode.Json,
            extraProtectedHeaders: new Dictionary<string, object>
            {
                ["cty"] = "json",
                ["crit"] = new[] { "uvf.spec.version" },
                ["uvf.spec.version"] = 2,
            }));
    }

    /// <summary>Lets Jose.JWT open a file of ours for the recipient, with nothing but the key.</summary>
    internal static void AssertJoseDecrypts(JweRecipientEntry entry, object key)
    {
        string json = JweFile.Encrypt(UvfProtectedHeader.Create(2), "{\"a\":1}"u8.ToArray(), Cek, new[] { entry }).Serialize();

        // By default Jose.JWT refuses more than 120,000 iterations.
        Jose.JwtSettings settings = new Jose.JwtSettings().RegisterJwa(
            Jose.JweAlgorithm.PBES2_HS512_A256KW,
            new Jose.Pbse2HmacShaKeyManagementWithAesKeyWrap(
                256, new Jose.AesKeyWrapManagement(256), Pbes2Parameters.DefaultIterations, Pbes2Parameters.MinIterations));

        Assert.AreEqual("{\"a\":1}", Jose.JWE.Decrypt(json, key, settings: settings).Plaintext);
    }

    internal static byte[] ContentKey => Cek;

    private static JweRecipientEntry CreatePbes2(string password)
    {
        using var key = new PasswordKey(password.ToCharArray());
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(FewIterations);
        return PasswordRecipient.Wrap(KeyId, parameters, key.DeriveKek(parameters), Cek);
    }

    private static JweRecipientEntry CreateScrypt(string password)
    {
        using var key = new PasswordKey(password.ToCharArray());
        var parameters = new ScryptParameters(cost: 1 << 14); // the lowest, for 16 MiB of memory
        return ScryptRecipient.Wrap(KeyId, parameters, key.DeriveKek(parameters), Cek);
    }

    // A key derivation would need far more memory or time than reading the parameters.
    private static void AssertRejectedWithoutKeyDerivation(JsonObject header, JsonObject parameters, string name, string? value)
    {
        parameters.Remove(name);
        if (value is not null)
        {
            parameters.Add(name, JsonNode.Parse(value));
        }

        using var key = new PasswordKey("secret".ToCharArray());
        var entry = new JweRecipientEntry(header, new byte[40]);
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();

        Assert.IsTrue(key.CanUnwrap(entry));
        Assert.ThrowsException<InvalidVaultFileException>(() => key.TryUnwrap(entry));

        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(1), "A key was derived.");
        Assert.IsTrue(GC.GetAllocatedBytesForCurrentThread() - allocated < 1_000_000, "A key was derived.");
    }
}
