using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.V3;
using UvfLib.Tests.ChunkAware;
using UvfLib.Vault.VaultHelpers;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.Uvf;

/// <summary>A UVF file ends in a short block; a file that lost its end is rejected instead of read short.</summary>
[TestClass]
public class EofBlockTests
{
    private static UvfStreamFixture s_fixture = null!;

    [ClassInitialize]
    public static void Setup(TestContext context) => s_fixture = new UvfStreamFixture();

    [ClassCleanup]
    public static void Cleanup() => s_fixture.Dispose();

    [TestMethod]
    [DataRow(false, 0, 96)]
    [DataRow(false, 32740, 32864)]
    [DataRow(false, 65480, 65632)]
    [DataRow(false, 32739, 32835)]
    [DataRow(true, 0, 96)]
    [DataRow(true, 32740, 32864)]
    [DataRow(true, 65480, 65632)]
    [DataRow(true, 32739, 32835)]
    public void Write_MultipleOfBlockSize_AppendsEofBlock(bool randomWrite, int length, int expectedFileSize)
    {
        byte[] cleartext = Data(length);

        byte[] file = s_fixture.Encrypt(cleartext, randomWrite);

        Assert.AreEqual(expectedFileSize, file.Length);
        CollectionAssert.AreEqual(cleartext, s_fixture.Decrypt(file));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Write_GrowPastFlushedEofBlock_ReplacesIt(bool randomWrite)
    {
        byte[] cleartext = Data(Block + 1);
        var output = new MemoryStream();
        using Stream writer = s_fixture.OpenWriter(output, randomWrite);

        writer.Write(cleartext, 0, Block);
        writer.Flush();
        Assert.AreEqual(32864, output.Length);
        writer.Write(cleartext, Block, 1);
        writer.Flush();

        Assert.AreEqual(32865, output.Length);
        CollectionAssert.AreEqual(cleartext, s_fixture.Decrypt(output.ToArray()));
    }

    [TestMethod]
    public void Write_NonSeekableOutput_AppendsEofBlockOnDispose()
    {
        foreach (int length in new[] { 0, Block })
        {
            var output = new NonSeekableStream();
            using (Stream writer = s_fixture.Vault.GetEncryptingStream(output, leaveOpen: true))
            {
                writer.Write(Data(length));
                writer.Flush();
            }

            CollectionAssert.AreEqual(Data(length), s_fixture.Decrypt(output.ToArray()));
        }
    }

    [TestMethod]
    [DataRow(40000, 32740, 32864)]
    [DataRow(40000, 0, 96)]
    [DataRow(40000, 100, 196)]
    [DataRow(32740, 0, 96)]
    public void SetLength_ShrinkToBlockBoundary_AppendsEofBlock(int length, int newLength, int expectedFileSize)
    {
        byte[] cleartext = Data(length);
        var output = new MemoryStream();
        output.Write(s_fixture.Encrypt(cleartext));
        using Stream writer = s_fixture.OpenWriter(output, randomWrite: true);

        writer.SetLength(newLength);

        Assert.AreEqual(expectedFileSize, output.Length);
        CollectionAssert.AreEqual(cleartext[..newLength], s_fixture.Decrypt(output.ToArray()));
    }

    [TestMethod]
    [DataRow(Block, 2 * Block)]
    [DataRow(0, 3 * Block)]
    [DataRow(10, Block)]
    public void SetLength_GrowToBlockBoundary_AppendsEofBlock(int length, int newLength)
    {
        byte[] expected = Data(length);
        var output = new MemoryStream();
        output.Write(s_fixture.Encrypt(expected));

        using (Stream writer = s_fixture.OpenWriter(output, randomWrite: true))
        {
            writer.SetLength(newLength);
        }

        Array.Resize(ref expected, newLength);
        CollectionAssert.AreEqual(expected, s_fixture.Decrypt(output.ToArray()));
    }

    [TestMethod]
    [DataRow(HeaderSize + BlockOnDisk)]
    [DataRow(HeaderSize + 2 * BlockOnDisk)]
    [DataRow(HeaderSize)]
    [DataRow(HeaderSize + BlockOnDisk + 27)]
    [DataRow(0)]
    public void Read_CutAtBlockBoundary_Throws(int cut)
    {
        byte[] file = s_fixture.Encrypt(Data(100_000));

        Assert.ThrowsException<InvalidCiphertextException>(() => s_fixture.Decrypt(file[..cut]));
    }

    [TestMethod]
    public void Read_LastBlockRemovedAndPreviousTruncated_Throws()
    {
        byte[] file = s_fixture.Encrypt(Data(2 * Block + 500));

        Assert.ThrowsException<AuthenticationFailedException>(
            () => s_fixture.Vault.GetDecryptingStream(new MemoryStream(file[..(HeaderSize + BlockOnDisk + 528)])));
    }

    [TestMethod]
    public void Read_EofBlockWithWrongNumber_Throws()
    {
        byte[] file = s_fixture.Encrypt(Data(2 * Block));
        byte[] withoutSecondBlock = file[..(HeaderSize + BlockOnDisk)].Concat(file[^ChunkCipher.Overhead..]).ToArray();

        Assert.ThrowsException<AuthenticationFailedException>(
            () => s_fixture.Vault.GetDecryptingStream(new MemoryStream(withoutSecondBlock)));
    }

    [TestMethod]
    [DataRow(HeaderSize)]
    [DataRow(HeaderSize + 27)]
    [DataRow(HeaderSize + BlockOnDisk)]
    [DataRow(HeaderSize + BlockOnDisk + 27)]
    [DataRow(HeaderSize + BlockOnDisk + 28)]
    [DataRow(HeaderSize + BlockOnDisk + 5000)]
    public void OpenRandomWrite_TruncatedFile_Throws(int cut)
    {
        byte[] truncated = s_fixture.Encrypt(Data(100_000))[..cut];
        var file = new MemoryStream();
        file.Write(truncated);

        Exception? error = null;
        try
        {
            s_fixture.OpenWriter(file, randomWrite: true).Dispose();
        }
        catch (CryptoException ex)
        {
            error = ex;
        }

        Assert.IsNotNull(error, "a truncated file was opened for writing");
        CollectionAssert.AreEqual(truncated, file.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Flush_WhileStillOpen_FileIsReadable(bool randomWrite)
    {
        string path = s_fixture.NewFilePath();
        byte[] cleartext = Data(3 * Block);
        using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
        using Stream writer = s_fixture.OpenWriter(file, randomWrite);

        int written = 0;
        foreach (int end in new[] { 0, 10, Block, Block + 1, 3 * Block })
        {
            writer.Write(cleartext, written, end - written);
            written = end;
            writer.Flush();

            CollectionAssert.AreEqual(cleartext[..end], s_fixture.ReadAll(OpenShared(path)), $"after {end} bytes");
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Create_WithoutAnyWrite_IsValidEmptyFile(bool randomWrite)
    {
        string path = s_fixture.NewFilePath();
        using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
        using Stream writer = s_fixture.OpenWriter(file, randomWrite);

        Assert.AreEqual(96, new FileInfo(path).Length);
        Assert.AreEqual(0, s_fixture.ReadAll(OpenShared(path)).Length);
    }

    [TestMethod]
    public void BlockNumber_AboveUInt32_Throws()
    {
        using var header = new FileHeaderImpl(0, new byte[12], new DestroyableSecretKey(new byte[32], "AES"));
        using ChunkCipher cipher = ChunkCipher.For(header);
        byte[] block = new byte[ChunkCipher.Overhead];

        Assert.AreEqual(block.Length, cipher.Encrypt(default, block, uint.MaxValue));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => cipher.Encrypt(default, block, uint.MaxValue + 1L));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => cipher.Decrypt(block, default, uint.MaxValue + 1L));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => cipher.Encrypt(default, block, -1));
    }

    private static FileStream OpenShared(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
}
