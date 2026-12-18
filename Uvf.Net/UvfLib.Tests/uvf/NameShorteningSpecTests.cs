using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Uvf;

namespace UvfLib.Tests.Uvf;

/// <summary>The rules of file-name-shortening/README.md, without a storage.</summary>
[TestClass]
public class NameShorteningSpecTests
{
    private const int RecommendedThreshold = 220;
    private const string ExampleHash = "WQ6QCEQX5BTXEPNQZNJLHDN52MADIVA4";

    private const string Example =
        "cAp6_KasM-0d74bYyP1eOpweCA4NGgwjVfDGc6heAlXbLIVq2tMWskWpw-DGgyoC63Tjjs3weXCL3hjGfQlP_uJDocVs7kxvIKDEsnHk2GYEnbLGJgCsYcIahvxW9PLxkIXowBkEcaed"
        + "qWWZNmW0Cv0e9-EaPHmiveg-uvH7Hdp0vxEbxqxRioJBDN1jmVVfV-rE8fCa6ijyBJXYem0IvMLYl4wNgi0G.uvf";

    [TestMethod]
    public void StoredName_ExampleOfTheSpec_IsItsHash()
    {
        var shortening = new NameShortening(RecommendedThreshold);

        Assert.AreEqual(228, Encoding.UTF8.GetByteCount(Example));
        Assert.IsTrue(shortening.IsLong(Example));
        Assert.AreEqual(ExampleHash, NameShortening.NameHash(Example));
        Assert.AreEqual(ExampleHash + ".shortened.uvf", shortening.StoredName(Example));
        Assert.AreEqual(ExampleHash + ".original.uvf", NameShortening.SidecarName(Example));
    }

    [TestMethod]
    public void SidecarName_SidecarsOfTheVectors_Match()
    {
        string[] sidecars = Directory.GetFiles(
            Path.Combine(SpecVectors.Load(2).Directory, "vault"), "*.original.uvf", SearchOption.AllDirectories);
        var shortening = new NameShortening(100);

        Assert.AreEqual(3, sidecars.Length);
        foreach (string sidecar in sidecars)
        {
            string name = File.ReadAllText(sidecar);
            Assert.AreEqual(Path.GetFileName(sidecar), NameShortening.SidecarName(name));
            Assert.IsTrue(Path.Exists(Path.Combine(Path.GetDirectoryName(sidecar)!, shortening.StoredName(name))), name);
        }
    }

    [TestMethod]
    [DataRow(220, 220, false)]
    [DataRow(220, 221, true)]
    [DataRow(46, 46, false)]
    [DataRow(46, 47, true)]
    [DataRow(-1, 1000, false)]
    [DataRow(null, 1000, false)]
    public void IsLong_AroundTheThreshold_OnlyAboveIt(int? threshold, int length, bool isLong)
    {
        var shortening = new NameShortening(threshold);
        string name = new string('x', length);

        Assert.AreEqual(isLong, shortening.IsLong(name));
        Assert.AreEqual(isLong, shortening.StoredName(name) != name);
    }

    [TestMethod]
    public void IsLong_MultiByteCharacters_CountsBytes()
    {
        Assert.IsTrue(new NameShortening(46).IsLong(new string('€', 16)));
        Assert.IsFalse(new NameShortening(46).IsLong(new string('€', 15)));
    }

    [TestMethod]
    [DataRow(45)]
    [DataRow(0)]
    [DataRow(-2)]
    public void Constructor_ThresholdOutOfRange_Throws(int threshold)
        => Assert.ThrowsException<ArgumentOutOfRangeException>(() => new NameShortening(threshold));

    [TestMethod]
    [DataRow(ExampleHash + ".shortened.uvf", "")]
    [DataRow(ExampleHash + ".shortened (conflicted copy).uvf", " (conflicted copy)")]
    [DataRow(ExampleHash + ".shortened.sync-conflict-1.uvf", ".sync-conflict-1")]
    [DataRow(ExampleHash + ".original.uvf", null)]
    [DataRow(ExampleHash + ".shortened", null)]
    [DataRow("wQ6QCEQX5BTXEPNQZNJLHDN52MADIVA4.shortened.uvf", null)]
    [DataRow("1Q6QCEQX5BTXEPNQZNJLHDN52MADIVA4.shortened.uvf", null)]
    [DataRow("Q6QCEQX5BTXEPNQZNJLHDN52MADIVA4.shortened.uvf", null)]
    [DataRow(".shortened.uvf", null)]
    [DataRow("", null)]
    public void TryParseShortened_StoredNames_GivesHashAndSuffix(string storedName, string? expectedSuffix)
    {
        bool isShortened = NameShortening.TryParseShortened(storedName, out string? hash, out string? suffix);

        Assert.AreEqual(expectedSuffix is not null, isShortened);
        Assert.AreEqual(expectedSuffix, suffix);
        Assert.AreEqual(isShortened ? ExampleHash : null, hash);
    }

    [TestMethod]
    [DataRow(ExampleHash + ".original.uvf", true)]
    [DataRow(ExampleHash + ".original (conflicted copy).uvf", true)]
    [DataRow(ExampleHash + ".shortened.uvf", false)]
    [DataRow("short.original.uvf", false)]
    [DataRow("5TyvCyF255sRtfrIv83ucADQ.uvf", false)]
    public void IsSidecar_StoredNames_AlsoFindsConflictingCopies(string storedName, bool isSidecar)
        => Assert.AreEqual(isSidecar, NameShortening.IsSidecar(storedName));
}
