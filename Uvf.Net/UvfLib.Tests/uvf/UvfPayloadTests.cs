using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;

namespace UvfLib.Tests.Uvf;

[TestClass]
public class UvfPayloadTests
{
    private const string Secret = "c2VjcmV0";

    [TestMethod]
    [DataRow("{\"kdf\":\"a\",\"kdf\":\"b\"}")]
    [DataRow("{\"kdf\":\"a\",\"\\u006bdf\":\"b\"}")] // the same name, escaped
    [DataRow("{\"seeds\":{\"AAAAAA\":\"x\",\"AAAAAA\":\"y\"}}")]
    [DataRow("{\"com.example\":[{\"a\":1,\"a\":2}]}")]
    public void Parse_DuplicateMember_Rejected(string json) => AssertRejected(json, "duplicate");

    [TestMethod]
    [DataRow("")]
    [DataRow("[]")]
    [DataRow("null")]
    [DataRow("{\"kdf\":\"" + Secret + "\"")]
    [DataRow("{\"kdf\":\"" + Secret + "\",}")]
    [DataRow("{\"com.example\":\"\\ud800\"}")]
    public void Parse_NotAStrictJsonObject_Rejected(string json) => AssertRejected(json, "JSON");

    [TestMethod]
    [DataRow("{\"kdf\":{\"" + Secret + "\":1}}")]
    [DataRow("{\"seeds\":[]}")]
    [DataRow("{\"seeds\":{\"" + Secret + "\":1}}")]
    [DataRow("{\"recipientDetails\":{\"a\":1}}")]
    [DataRow("{\"nameShorteningThreshold\":\"" + Secret + "\"}")]
    [DataRow("{\"nameShorteningThreshold\":100.5}")]
    public void Parse_WrongType_RejectedWithoutContent(string json) => AssertRejected(json, "wrong type");

    [TestMethod]
    [DataRow("{\"fileFormat\":null}")]
    [DataRow("{\"nameFormat\":null}")]
    [DataRow("{\"seeds\":null}")]
    [DataRow("{\"seeds\":{\"a\":null}}")]
    [DataRow("{\"initialSeed\":null}")]
    [DataRow("{\"latestSeed\":null}")]
    [DataRow("{\"kdf\":null}")]
    [DataRow("{\"kdfSalt\":null}")]
    [DataRow("{\"recipientDetails\":null}")]
    [DataRow("{\"recipientDetails\":{\"a\":null}}")]
    [DataRow("{\"recipientDetails\":{\"a\":{\"jwk\":null}}}")]
    [DataRow("{\"nameShorteningThreshold\":null}")]
    public void Parse_NullForDefinedMember_Rejected(string json) => AssertRejected(json, "null");

    [TestMethod]
    public void ToUtf8Json_UnknownMembers_PreservedUnchanged()
    {
        const string values = "{\"a\":123456789012345678901234567890,\"b\":1.10,\"c\":1e400,\"d\":[null,{\"e\":\"\\u00e4<+\"}],\"f\":null}";
        const string json = "{\"com.example.x\":" + values + ",\"com.example.n\":null,"
            + "\"recipientDetails\":{\"k\":{\"alg\":\"A256KW\",\"com.example.y\":" + values + "}}}";

        UvfPayload payload = UvfPayload.Parse(Encoding.UTF8.GetBytes(json), 2);
        using JsonDocument written = JsonDocument.Parse(payload.ToUtf8Json());

        JsonElement root = written.RootElement;
        AssertSameValues(values, root.GetProperty("com.example.x"));
        AssertSameValues(values, root.GetProperty("recipientDetails").GetProperty("k").GetProperty("com.example.y"));
        Assert.AreEqual(JsonValueKind.Null, root.GetProperty("com.example.n").ValueKind);
        Assert.IsFalse(root.TryGetProperty("nameShorteningThreshold", out _));
        Assert.IsFalse(root.GetProperty("recipientDetails").GetProperty("k").TryGetProperty("jwk", out _));
    }

    [TestMethod]
    [DataRow("fileFormat")]
    [DataRow("nameFormat")]
    [DataRow("seeds")]
    [DataRow("initialSeed")]
    [DataRow("latestSeed")]
    [DataRow("kdf")]
    [DataRow("kdfSalt")]
    [DataRow("recipientDetails")]
    [DataRow("nameShorteningThreshold")]
    public void ToUtf8Json_DefinedNameInOther_Throws(string name)
    {
        var payload = new UvfPayload();
        payload.Other[name] = JsonDocument.Parse("1").RootElement;

        Assert.ThrowsException<InvalidOperationException>(() => payload.ToUtf8Json());
    }

    [TestMethod]
    [DataRow("alg")]
    [DataRow("jwk")]
    public void ToUtf8Json_DefinedNameInOtherOfRecipient_Throws(string name)
    {
        var payload = new UvfPayload { RecipientDetails = { ["a"] = new RecipientDetails() } };
        payload.RecipientDetails["a"].Other[name] = JsonDocument.Parse("1").RootElement;

        Assert.ThrowsException<InvalidOperationException>(() => payload.ToUtf8Json());
    }

    [TestMethod]
    public void ToUtf8Json_ThresholdSetInVersion1_Throws()
    {
        UvfPayload payload = UvfPayload.Parse("{\"nameShorteningThreshold\":100}"u8.ToArray(), 1);
        payload.NameShorteningThreshold = 220;

        Assert.ThrowsException<InvalidOperationException>(() => payload.ToUtf8Json());
    }

    [TestMethod]
    public void Parse_Seeds_KeepOrdinalComparer()
    {
        UvfPayload payload = UvfPayload.Parse(Encoding.UTF8.GetBytes("{\"seeds\":{\"a\":\"AQ\",\"A\":\"Ag\",\"_\":\"Aw\"}}"), 2);

        Assert.AreSame(StringComparer.Ordinal, payload.Seeds.Comparer);
        CollectionAssert.AreEqual(new[] { "A", "_", "a" }, payload.Seeds.Keys);
    }

    [TestMethod]
    [DataRow("AQID")]
    [DataRow("\\u0041QID")] // escaped in JSON
    public void Parse_Seed_DecodedToBytes(string seed)
    {
        using UvfPayload payload = UvfPayload.Parse(Encoding.UTF8.GetBytes("{\"seeds\":{\"AAAAAA\":\"" + seed + "\"}}"), 2);

        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, payload.Seeds["AAAAAA"]);
    }

    [TestMethod]
    [DataRow("AQI=")] // padded
    [DataRow("AQJ")] // non-zero trailing bits
    [DataRow("AQ+D")] // standard alphabet
    [DataRow("A\\u00e4ID")] // not ASCII
    public void Parse_SeedNotCanonical_Rejected(string seed)
        => AssertRejected("{\"seeds\":{\"AAAAAA\":\"" + seed + "\"}}", "base64url");

    [TestMethod]
    public void ToUtf8Json_Seeds_WrittenAsBase64Url()
    {
        using var payload = new UvfPayload();
        payload.Seeds["AAAAAA"] = new byte[] { 0xFB, 0xFF };

        using JsonDocument written = JsonDocument.Parse(payload.ToUtf8Json());

        Assert.AreEqual("-_8", written.RootElement.GetProperty("seeds").GetProperty("AAAAAA").GetString());
    }

    [TestMethod]
    public void Dispose_Seeds_Wiped()
    {
        UvfPayload payload = UvfPayload.Parse(Encoding.UTF8.GetBytes("{\"seeds\":{\"AAAAAA\":\"AQID\"}}"), 2);
        byte[] seed = payload.Seeds["AAAAAA"];

        payload.Dispose();

        CollectionAssert.AreEqual(new byte[3], seed);
        Assert.AreEqual(0, payload.Seeds.Count);
    }

    [TestMethod]
    public void Clone_Seeds_OwnArrays()
    {
        UvfPayload payload = UvfPayload.Parse(Encoding.UTF8.GetBytes("{\"seeds\":{\"AAAAAA\":\"AQID\"}}"), 2);
        using UvfPayload clone = payload.Clone();

        payload.Dispose();

        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, clone.Seeds["AAAAAA"]);
        Assert.AreSame(StringComparer.Ordinal, clone.Seeds.Comparer);
    }

    private static void AssertSameValues(string expected, JsonElement actual)
    {
        Assert.AreEqual(JsonNode.Parse(expected)!.ToJsonString(), JsonNode.Parse(actual.GetRawText())!.ToJsonString());
        StringAssert.Contains(actual.GetRawText(), "123456789012345678901234567890");
        StringAssert.Contains(actual.GetRawText(), "1.10");
        StringAssert.Contains(actual.GetRawText(), "1e400");
    }

    private static void AssertRejected(string json, string reason)
    {
        InvalidVaultFileException e = Assert.ThrowsException<InvalidVaultFileException>(
            () => UvfPayload.Parse(Encoding.UTF8.GetBytes(json), 2));

        StringAssert.Contains(e.Message, reason);
        Assert.IsFalse(e.ToString().Contains(Secret), "The message contains payload content.");
    }
}
