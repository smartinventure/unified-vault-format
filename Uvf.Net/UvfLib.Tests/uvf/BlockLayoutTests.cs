using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Tests.Uvf;

[TestClass]
public class BlockLayoutTests
{
    [TestMethod]
    [DataRow(0L)]
    [DataRow(1L)]
    [DataRow(32739L)]
    [DataRow(32740L)]
    [DataRow(32741L)]
    [DataRow(32768L)]
    [DataRow(65480L)]
    [DataRow(65481L)]
    [DataRow(1_000_000L)]
    public void CleartextLength_OfCiphertextLength_RoundTrips(long length)
    {
        foreach (BlockLayout layout in new[] { BlockLayout.Uvf, BlockLayout.CryptomatorV8 })
        {
            long fileSize = layout.CiphertextLength(length);
            Assert.AreEqual(length, layout.CleartextLength(fileSize));
            Assert.AreEqual(length, layout.CleartextLengthForListing(fileSize));
        }
    }

    [TestMethod]
    [DataRow(0L, 96L)]
    [DataRow(1L, 97L)]
    [DataRow(32739L, 32835L)]
    [DataRow(32740L, 32864L)]
    [DataRow(32741L, 32865L)]
    [DataRow(65480L, 65632L)]
    public void CiphertextLength_Uvf_CountsTheEofBlock(long cleartextLength, long expected)
    {
        Assert.AreEqual(expected, BlockLayout.Uvf.CiphertextLength(cleartextLength));
    }

    [TestMethod]
    [DataRow(0L, 68L)]
    [DataRow(1L, 97L)]
    [DataRow(32768L, 68L + 32796)]
    [DataRow(32769L, 68L + 32796 + 29)]
    public void CiphertextLength_CryptomatorV8_HasNoEofBlock(long cleartextLength, long expected)
    {
        Assert.AreEqual(expected, BlockLayout.CryptomatorV8.CiphertextLength(cleartextLength));
    }

    [TestMethod]
    [DataRow(-1L)]
    [DataRow(0L)]
    [DataRow(67L)]
    [DataRow(68L)]
    [DataRow(95L)]
    [DataRow(68L + 32768)]
    [DataRow(68L + 32768 + 27)]
    [DataRow(long.MaxValue)]
    public void CleartextLength_ImpossibleUvfSize_Throws(long fileSize)
    {
        Assert.ThrowsException<InvalidCiphertextException>(() => BlockLayout.Uvf.CleartextLength(fileSize));
    }

    [TestMethod]
    [DataRow(-1L, 0L)]
    [DataRow(0L, 0L)]
    [DataRow(68L, 0L)]
    [DataRow(95L, 0L)]
    [DataRow(68L + 32768, 32740L)]
    [DataRow(68L + 32768 + 27, 32740L)]
    public void CleartextLengthForListing_ImpossibleUvfSize_CountsWholeBlocks(long fileSize, long expected)
    {
        Assert.AreEqual(expected, BlockLayout.Uvf.CleartextLengthForListing(fileSize));
    }

    [TestMethod]
    public void MaxCleartextLength_Uvf_FillsAllBlockNumbers()
    {
        BlockLayout uvf = BlockLayout.Uvf;

        Assert.AreEqual(140_617_229_271_039, uvf.MaxCleartextLength);
        Assert.AreEqual(uvf.MaxCleartextLength, uvf.CleartextLength(uvf.CiphertextLength(uvf.MaxCleartextLength)));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => uvf.CiphertextLength(uvf.MaxCleartextLength + 1));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => uvf.CiphertextLength(-1));
    }

    [TestMethod]
    public void CiphertextSize_BothFormats_AddsNonceAndTag()
    {
        Assert.AreEqual(32768, BlockLayout.Uvf.CiphertextSize);
        Assert.AreEqual(32796, BlockLayout.CryptomatorV8.CiphertextSize);
    }
}
