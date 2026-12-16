using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Buffers.Binary;
using UvfLib.Core.Uvf;

namespace UvfLib.Tests.Uvf;

[TestClass]
public class UvfKdfTests
{
    public static IEnumerable<object[]> Versions => new[] { new object[] { 1 }, new object[] { 2 } };

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void Derive_SpecVectorSeeds_ProducesEverySubkey(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        Assert.IsTrue(vectors.Seeds.Count > 0);

        foreach (SeedVector seed in vectors.Seeds)
        {
            foreach ((string context, byte[] expected) in seed.Subkeys)
            {
                byte[] actual = UvfKdf.Derive(seed.Seed, vectors.KdfSalt, context, expected.Length);
                CollectionAssert.AreEqual(expected, actual, $"v{version} {seed.SeedIdBase64Url} {context}");
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void Digest_SpecVectorSeeds_MatchesSeedDigest(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);

        foreach (SeedVector seed in vectors.Seeds)
        {
            CollectionAssert.AreEqual(seed.SeedDigest, SeedId.Digest(seed.Seed, vectors.KdfSalt));
        }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void ToText_FromDigestOfSpecVectorSeeds_MatchesSeedId(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);

        foreach (SeedVector seed in vectors.Seeds)
        {
            int id = SeedId.FromDigest(SeedId.Digest(seed.Seed, vectors.KdfSalt));
            Assert.AreEqual(seed.SeedIdBase64Url, SeedId.ToText(id));
            Assert.AreEqual(BinaryPrimitives.ReadInt32BigEndian(seed.SeedDigest), id);
        }
    }

    [TestMethod]
    public void ToText_FirstSpecSeed_IsE4HNcg()
    {
        SpecVectors vectors = SpecVectors.Load(2);
        byte[] digest = SeedId.Digest(vectors.Seeds[0].Seed, vectors.KdfSalt);

        Assert.AreEqual("E4HNcg", SeedId.ToText(SeedId.FromDigest(digest)));
    }

    [TestMethod]
    public void Parse_ToTextOutput_RoundTrips()
    {
        foreach (int id in new[] { 0, 1, -1, int.MinValue, int.MaxValue, 0x1381cd72 })
        {
            Assert.AreEqual(id, SeedId.Parse(SeedId.ToText(id)));
        }
    }

    [TestMethod]
    [DataRow("E4HNcg==")]
    [DataRow("E4HNc")]
    [DataRow("E4HNcgA")]
    [DataRow("")]
    [DataRow("E4HNch")] // non-canonical: trailing bits set
    [DataRow("E4HN+g")]
    [DataRow("E4HN/g")]
    [DataRow("E4HN g")]
    public void Parse_NotCanonicalUnpaddedBase64Url_Throws(string text)
    {
        Assert.ThrowsException<FormatException>(() => SeedId.Parse(text));
    }

    [TestMethod]
    public void Parse_Null_Throws()
    {
        Assert.ThrowsException<ArgumentNullException>(() => SeedId.Parse(null!));
    }

    [TestMethod]
    public void FromDigest_TooShort_Throws()
    {
        Assert.ThrowsException<ArgumentException>(() => SeedId.FromDigest(new byte[3]));
    }

    [TestMethod]
    public void Derive_ContextWithWrongLength_Throws()
    {
        SpecVectors vectors = SpecVectors.Load(2);
        byte[] seed = vectors.Seeds[0].Seed;

        Assert.ThrowsException<ArgumentException>(() => UvfKdf.Derive(seed, vectors.KdfSalt, "siv", 32));
        Assert.ThrowsException<ArgumentException>(() => UvfKdf.Derive(seed, vectors.KdfSalt, "fileHeader", 64));
    }

    [TestMethod]
    public void Derive_UnknownContext_Throws()
    {
        SpecVectors vectors = SpecVectors.Load(2);

        Assert.ThrowsException<ArgumentException>(
            () => UvfKdf.Derive(vectors.Seeds[0].Seed, vectors.KdfSalt, "bogus", 32));
    }

    [TestMethod]
    public void Derive_SeedNot32Bytes_Throws()
    {
        SpecVectors vectors = SpecVectors.Load(2);

        Assert.ThrowsException<ArgumentException>(
            () => UvfKdf.Derive(new byte[31], vectors.KdfSalt, "siv", 64));
    }
}
