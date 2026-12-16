using Microsoft.VisualStudio.TestTools.UnitTesting;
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
