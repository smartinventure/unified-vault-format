using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Uvf;

namespace UvfLib.Tests.Uvf;

/// <summary>Guards the vector files themselves: tests that loop over them would pass on a shrunken file.</summary>
[TestClass]
public class SpecVectorsTests
{
    private const int SeedCount = 3;

    private static readonly string[] ContextsOfEverySeed =
        SpecVectors.SubkeyContexts.Where(context => context != UvfSpec.RootDirIdContext).ToArray();

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void Load_VectorFile_HasThreeCompleteSeeds(int version)
    {
        IReadOnlyList<SeedVector> seeds = SpecVectors.Load(version).Seeds;

        Assert.AreEqual(SeedCount, seeds.Count);
        Assert.AreEqual(5, ContextsOfEverySeed.Length);
        foreach (SeedVector seed in seeds)
        {
            Assert.AreEqual(UvfSpec.Key32Length, seed.SeedDigest.Length, seed.SeedIdBase64Url);
            foreach (string context in ContextsOfEverySeed)
            {
                Assert.IsTrue(seed.Subkeys.ContainsKey(context), $"{seed.SeedIdBase64Url} has no {context}");
            }
        }

        Assert.IsTrue(seeds[0].Subkeys.ContainsKey(UvfSpec.RootDirIdContext), "the initial seed has no rootDirId");
    }

    [TestMethod]
    [DataRow(1, 10)]
    [DataRow(2, 13)]
    public void Load_VectorFile_HasAllNames(int version, int expectedCount)
        => Assert.AreEqual(expectedCount, SpecVectors.Load(version).Names.Count);
}
