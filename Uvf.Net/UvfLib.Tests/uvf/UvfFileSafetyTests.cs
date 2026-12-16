using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.Uvf;

/// <summary>A UVF file stays complete while it is written, also when a write fails or the file changes meanwhile.</summary>
[TestClass]
public class UvfFileSafetyTests
{
    private static UvfStreamFixture s_fixture = null!;

    [ClassInitialize]
    public static void Setup(TestContext context) => s_fixture = new UvfStreamFixture();

    [ClassCleanup]
    public static void Cleanup() => s_fixture.Dispose();

    [TestMethod]
    [DataRow(Block * 64)] // the random-write stream's cache is exactly full
    [DataRow(Block * 130)]
    [DataRow(Block * 130 + 1)]
    public void Write_LargerThanTheChunkCache_ReadsBack(int length)
    {
        byte[] cleartext = Data(length);

        foreach (bool randomWrite in new[] { false, true })
        {
            CollectionAssert.AreEqual(cleartext, s_fixture.Decrypt(s_fixture.Encrypt(cleartext, randomWrite)));
        }
    }

    [TestMethod]
    [DataRow(2 * Block)]
    [DataRow(2 * Block + 5)]
    public void SetLength_ShrinkWithUnflushedBlocks_LeavesValidFile(int newLength)
    {
        byte[] cleartext = Data(4 * Block + 1);
        var output = new MemoryStream();
        using Stream writer = s_fixture.OpenWriter(output, randomWrite: true);
        writer.Write(cleartext); // still in the cache only

        writer.SetLength(newLength);

        CollectionAssert.AreEqual(cleartext[..newLength], s_fixture.Decrypt(output.ToArray()));
    }

    [TestMethod]
    [DataRow(2 * Block)] // the last of the two blocks disappears
    [DataRow(Block + 700)]
    public void Read_CutAfterOpen_Throws(int length)
    {
        var input = new MemoryStream();
        input.Write(s_fixture.Encrypt(Data(length)));
        input.Position = 0;
        using Stream reader = s_fixture.Vault.GetDecryptingStream(input);
        byte[] buffer = new byte[length];
        Assert.AreEqual(1000, reader.Read(buffer, 0, 1000));

        input.SetLength(HeaderSize + BlockOnDisk);

        Assert.ThrowsException<InvalidCiphertextException>(() => reader.ReadExactly(buffer, 0, length - 1000));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Write_AfterFlush_ReaderStillSeesTheFlushedBytes(bool randomWrite)
    {
        // Without a flush, full blocks reach the disk when a buffer fills; the file has to stay valid then, too.
        string path = s_fixture.NewFilePath();
        byte[] cleartext = Data(70 * Block);
        using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
        using Stream writer = s_fixture.OpenWriter(file, randomWrite);
        writer.Write(cleartext, 0, 100);
        writer.Flush();

        for (int written = 100; written < cleartext.Length;)
        {
            int count = Math.Min(Block / 2, cleartext.Length - written);
            writer.Write(cleartext, written, count);
            written += count;

            byte[] seen = s_fixture.ReadAll(OpenShared(path));
            Assert.IsTrue(seen.Length >= 100);
            Assert.IsTrue(seen.AsSpan().SequenceEqual(cleartext.AsSpan(0, seen.Length)));
        }
    }

    [TestMethod]
    [DataRow(false, 10)]
    [DataRow(false, Block + 10)]
    [DataRow(true, 10)]
    [DataRow(true, Block + 10)]
    [DataRow(true, Block)]
    public void Write_DiskFullWhileGrowing_KeepsTheFlushedContent(bool randomWrite, int flushed)
    {
        byte[] cleartext = Data(6 * Block);
        var disk = new FullDiskStream();
        Stream writer = s_fixture.OpenWriter(disk, randomWrite);
        writer.Write(cleartext, 0, flushed);
        writer.Flush();

        disk.DiskSize = disk.Length + 3000;
        Assert.ThrowsException<IOException>(() =>
        {
            writer.Write(cleartext, flushed, cleartext.Length - flushed);
            writer.Flush();
        });

        CollectionAssert.AreEqual(cleartext[..flushed], s_fixture.Decrypt(disk.ToArray()));
    }

    [TestMethod]
    public void ExistingHeader_Rewrite_ReplacesTheWholeBody()
    {
        byte[] original = s_fixture.Encrypt(Data(100_000));
        var file = new MemoryStream();
        file.Write(original);

        s_fixture.Vault.GetEncryptingStreamWithExistingHeader(file, leaveOpen: true).Dispose();
        CollectionAssert.AreEqual(original, file.ToArray(), "opening alone must not change the file");

        using (Stream writer = s_fixture.Vault.GetEncryptingStreamWithExistingHeader(file, leaveOpen: true))
        {
            writer.Write(Data(50));
        }

        CollectionAssert.AreEqual(Data(50), s_fixture.Decrypt(file.ToArray()));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(10)]
    [DataRow(Block)]
    [DataRow(Block + 1)]
    public void SymlinkTarget_AnyLength_HasAValidBody(int length)
    {
        string target = new('x', length);

        byte[] encrypted = s_fixture.Vault.EncryptSymlinkTarget(target);

        Assert.AreEqual(s_fixture.Vault.CalculateExpectedEncryptedSize(length), encrypted.Length);
        Assert.AreEqual(target, s_fixture.Vault.DecryptSymlinkTarget(encrypted));
        Assert.ThrowsException<InvalidCiphertextException>(() => s_fixture.Vault.DecryptSymlinkTarget(encrypted[..HeaderSize]));
    }

    [TestMethod]
    public void Write_PastTheLargestFile_ThrowsWithoutWriting()
    {
        var output = new MemoryStream();
        using Stream writer = s_fixture.OpenWriter(output, randomWrite: true);
        const long max = 140_617_229_271_039;

        Assert.ThrowsException<IOException>(() => writer.SetLength(max + 1));
        writer.Position = max;
        Assert.ThrowsException<IOException>(() => writer.Write(new byte[1]));

        Assert.AreEqual(0, writer.Length);
        Assert.AreEqual(96, output.Length);
    }

    private static FileStream OpenShared(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
}
