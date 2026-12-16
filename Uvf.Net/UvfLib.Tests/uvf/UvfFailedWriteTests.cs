using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.V3;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.Uvf;

/// <summary>What a failed or interrupted change leaves behind, and what happens when the stream is used further.</summary>
[TestClass]
public class UvfFailedWriteTests
{
    private static UvfStreamFixture s_fixture = null!;

    [ClassInitialize]
    public static void Setup(TestContext context) => s_fixture = new UvfStreamFixture();

    [ClassCleanup]
    public static void Cleanup() => s_fixture.Dispose();

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(0, true)]
    [DataRow(10, false)]
    [DataRow(10, true)]
    [DataRow(Block, false)]
    [DataRow(Block, true)]
    public void Write_FailsHalfwayThenSpaceIsFreed_KeepsAPrefixOfTheData(int flushed, bool flushBeforeDispose)
    {
        byte[] cleartext = Data(flushed + 130 * Block);
        var disk = new FullDiskStream();
        Stream writer = s_fixture.OpenWriter(disk, randomWrite: true);
        writer.Write(cleartext, 0, flushed);
        writer.Flush();
        disk.DiskSize = HeaderSize + 100L * BlockOnDisk;
        Assert.ThrowsException<IOException>(() => writer.Write(cleartext, flushed, cleartext.Length - flushed));

        disk.DiskSize = long.MaxValue;
        if (flushBeforeDispose)
        {
            writer.Flush();
            AssertIsPrefix(cleartext, s_fixture.Decrypt(disk.ToArray()), 64 * Block);
            Assert.AreEqual(s_fixture.Decrypt(disk.ToArray()).Length, writer.Length);
        }

        writer.Dispose();

        AssertIsPrefix(cleartext, s_fixture.Decrypt(disk.ToArray()), 64 * Block);
    }

    [TestMethod]
    public void Write_AfterAFailedWrite_FillsNoGapOverStoredData()
    {
        byte[] cleartext = Data(130 * Block);
        var disk = new FullDiskStream { DiskSize = HeaderSize + 100L * BlockOnDisk };
        Stream writer = s_fixture.OpenWriter(disk, randomWrite: true);
        Assert.ThrowsException<IOException>(() => writer.Write(cleartext));

        disk.DiskSize = long.MaxValue;
        writer.Position = 50 * Block;
        writer.Write(cleartext, 50 * Block, 80 * Block);
        writer.Dispose();

        CollectionAssert.AreEqual(cleartext, s_fixture.Decrypt(disk.ToArray()));
    }

    [TestMethod]
    [DataRow(Block)]
    [DataRow(Block + 10)]
    [DataRow(0)]
    public void SetLength_CutFails_KeepsTheWholeContent(int newLength)
    {
        byte[] cleartext = Data(3 * Block + 5);
        var disk = new FullDiskStream();
        Stream writer = s_fixture.OpenWriter(disk, randomWrite: true);
        writer.Write(cleartext, 0, 2 * Block);
        writer.Flush();
        writer.Write(cleartext, 2 * Block, cleartext.Length - 2 * Block); // not on disk yet

        disk.CanBeCut = false;
        Assert.ThrowsException<IOException>(() => writer.SetLength(newLength));
        CollectionAssert.AreEqual(cleartext[..(2 * Block)], s_fixture.Decrypt(disk.ToArray()), "right after the failure");
        Assert.AreEqual(cleartext.Length, writer.Length);
        disk.CanBeCut = true;
        writer.Dispose();

        CollectionAssert.AreEqual(cleartext, s_fixture.Decrypt(disk.ToArray()));
    }

    [TestMethod]
    [DataRow(Block)]
    [DataRow(Block + 10)]
    [DataRow(0)]
    public void SetLength_FlushAfterTheCutFails_FileStaysCut(int newLength)
    {
        byte[] cleartext = Data(3 * Block + 5);
        var disk = new FullDiskStream();
        Stream writer = s_fixture.OpenWriter(disk, randomWrite: true);
        writer.Write(cleartext);
        writer.Flush();

        disk.CanBeFlushed = false;
        Assert.ThrowsException<IOException>(() => writer.SetLength(newLength));
        Assert.AreEqual(newLength, writer.Length);
        disk.CanBeFlushed = true;
        writer.Dispose();

        CollectionAssert.AreEqual(cleartext[..newLength], s_fixture.Decrypt(disk.ToArray()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Dispose_LastFlushFails_ReportsTheError(bool randomWrite)
    {
        var disk = new FullDiskStream();
        Stream writer = s_fixture.OpenWriter(disk, randomWrite);
        writer.Write(Data(10));
        disk.DiskSize = disk.Length;

        Assert.ThrowsException<IOException>(writer.Dispose);

        Assert.AreEqual(0, s_fixture.Decrypt(disk.ToArray()).Length);
    }

    [TestMethod]
    [DataRow(Block)]
    [DataRow(0)]
    public void SetLength_ShrinkToBlockBoundary_FileIsCompleteAfterEachStep(int newLength)
    {
        var file = new SharedFile(s_fixture.Encrypt(Data(3 * Block + 5)));
        using Stream writer = s_fixture.OpenWriter(file.Open(), randomWrite: true);
        int steps = 0;
        file.Changed = () =>
        {
            steps++;
            s_fixture.Vault.GetDecryptingStream(new MemoryStream(file.ToArray())).Dispose();
        };

        writer.SetLength(newLength);

        Assert.AreEqual(2, steps);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Create_NewFile_IsWrittenInOneStep(bool randomWrite)
    {
        var file = new SharedFile(Array.Empty<byte>());

        using Stream writer = s_fixture.OpenWriter(file.Open(), randomWrite);

        Assert.AreEqual(1, file.Writes);
        Assert.AreEqual(96, file.Length);
    }

    [TestMethod]
    public void OpenRandomWrite_FileIsRejected_WipesTheContentKey()
    {
        var header = new FileHeaderImpl(0, new byte[12], new DestroyableSecretKey(new byte[32], "AES"));
        var file = new MemoryStream();
        file.Write(s_fixture.Encrypt(Data(100_000))[..(HeaderSize + BlockOnDisk)]);

        Assert.ThrowsException<InvalidCiphertextException>(() => s_fixture.Vault.GetRandomWriteEncryptingStream(file, header));

        Assert.IsTrue(header.IsDestroyed());
    }

    private static void AssertIsPrefix(byte[] expected, byte[] actual, int minimumLength)
    {
        Assert.IsTrue(actual.Length >= minimumLength, $"only {actual.Length} bytes are left");
        Assert.IsTrue(actual.AsSpan().SequenceEqual(expected.AsSpan(0, actual.Length)), "the content differs");
    }
}
