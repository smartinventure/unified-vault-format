using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.Uvf;

/// <summary>Opening a file waits for another handle's unfinished write, but not for a file that stays damaged.</summary>
[TestClass]
public class UvfSlowWriteTests
{
    /// <summary>The write ends when the opening handle asks for the length for this time.</summary>
    private const int LooksUntilWritten = 6;

    private static UvfStreamFixture s_fixture = null!;

    [ClassInitialize]
    public static void Setup(TestContext context) => s_fixture = new UvfStreamFixture();

    [ClassCleanup]
    public static void Cleanup() => s_fixture.Dispose();

    [TestMethod]
    [DataRow(false, 100)]
    [DataRow(false, Block)]
    [DataRow(false, 0)]
    [DataRow(true, 100)]
    [DataRow(true, Block)]
    [DataRow(true, 0)]
    public void Open_WhileAnAppendIsHalfWritten_WaitsForIt(bool forWriting, int flushed)
    {
        byte[] cleartext = Data(flushed + 3 * Block);
        var file = new SharedFile(s_fixture.Encrypt(cleartext[..flushed]));
        using Stream writer = s_fixture.OpenWriter(file.Open(), randomWrite: true);
        long openedLength = -1;
        file.WhileHalfWritten = () =>
        {
            AfterLooks(file, file.FinishWrite);
            using Stream opened = Open(file, forWriting);
            openedLength = opened.Length;
        };

        writer.Position = flushed;
        writer.Write(cleartext, flushed, 3 * Block);
        writer.Flush();

        Assert.AreEqual(cleartext.Length, openedLength);
        CollectionAssert.AreEqual(cleartext, s_fixture.Decrypt(file.ToArray()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Open_FileIsRecreatedMeanwhile_ReadsTheNewHeader(bool forWriting)
    {
        byte[] cleartext = Data(50_000);
        var file = new SharedFile(s_fixture.Encrypt(Data(10))[..HeaderSize]);
        AfterLooks(file, () => file.Replace(s_fixture.Encrypt(cleartext)));

        using Stream opened = Open(file, forWriting);
        byte[] content = new byte[opened.Length];
        opened.ReadExactly(content);

        CollectionAssert.AreEqual(cleartext, content);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Open_FileStaysTruncated_GivesUpPromptly(bool forWriting)
    {
        var file = new SharedFile(s_fixture.Encrypt(Data(100_000))[..(HeaderSize + BlockOnDisk)]);
        var elapsed = Stopwatch.StartNew();

        Assert.ThrowsException<InvalidCiphertextException>(() => Open(file, forWriting));

        Assert.IsTrue(elapsed.ElapsedMilliseconds < 1500, $"{elapsed.ElapsedMilliseconds} ms");
    }

    [TestMethod]
    public void Open_FileKeepsChangingButStaysInvalid_GivesUp()
    {
        byte[] content = s_fixture.Encrypt(Data(100_000));
        var file = new SharedFile(content[..(HeaderSize + BlockOnDisk)]);
        int looks = 0;
        file.LengthRequested = () => file.Replace(content[..(HeaderSize + BlockOnDisk + 1 + (looks++ % 20))]);
        var elapsed = Stopwatch.StartNew();

        Assert.ThrowsException<InvalidCiphertextException>(() => Open(file, forWriting: false));

        Assert.IsTrue(elapsed.ElapsedMilliseconds is > 1000 and < 10_000, $"{elapsed.ElapsedMilliseconds} ms");
    }

    [TestMethod]
    public void Read_LastBlockIsHalfWritten_WaitsForIt()
    {
        byte[] cleartext = Data(3 * Block);
        int flushed = 2 * Block + 100;
        var file = new SharedFile(s_fixture.Encrypt(cleartext[..flushed]));
        using Stream writer = s_fixture.OpenWriter(file.Open(), randomWrite: true);
        using Stream reader = s_fixture.Vault.GetDecryptingStream(file.Open());
        byte[] seen = new byte[flushed];
        reader.ReadExactly(seen, 0, 10); // the reader's buffer no longer holds the last block
        file.WhileHalfWritten = () =>
        {
            var finish = new Timer(_ => file.FinishWrite(), null, 30, Timeout.Infinite);
            reader.ReadExactly(seen, 10, flushed - 10);
            finish.Dispose();
        };

        writer.Position = flushed;
        writer.Write(cleartext, flushed, cleartext.Length - flushed);
        writer.Flush();

        CollectionAssert.AreEqual(cleartext[..flushed], seen);
    }

    private static void AfterLooks(SharedFile file, Action action)
    {
        int looks = 0;
        file.LengthRequested = () =>
        {
            if (++looks == LooksUntilWritten)
            {
                action();
            }
        };
    }

    private static Stream Open(SharedFile file, bool forWriting) => forWriting
        ? s_fixture.OpenWriter(file.Open(), randomWrite: true)
        : s_fixture.Vault.GetDecryptingStream(file.Open());
}
