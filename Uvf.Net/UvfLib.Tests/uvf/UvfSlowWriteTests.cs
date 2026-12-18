using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Vault.VaultHelpers;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.Uvf;

/// <summary>Opening a file waits for another handle's unfinished write, but not for a file that stays damaged.</summary>
[TestClass]
public sealed class UvfSlowWriteTests : IDisposable
{
    /// <summary>The write ends when the opening handle asks for the length for this time.</summary>
    private const int LooksUntilWritten = 6;

    private readonly FakeClock _clock = new();
    private readonly UvfStreamFixture _fixture = new(); // not shared: each test has its own clock

    public UvfSlowWriteTests() => _fixture.Vault.FileChangeTiming = _clock.CreateTiming();

    public void Dispose() => _fixture.Dispose();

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
        var file = new SharedFile(_fixture.Encrypt(cleartext[..flushed]));
        using Stream writer = _fixture.OpenWriter(file.Open(), randomWrite: true);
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
        CollectionAssert.AreEqual(cleartext, _fixture.Decrypt(file.ToArray()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Open_FileIsRecreatedMeanwhile_ReadsTheNewHeader(bool forWriting)
    {
        byte[] cleartext = Data(50_000);
        var file = new SharedFile(_fixture.Encrypt(Data(10))[..HeaderSize]);
        AfterLooks(file, () => file.Replace(_fixture.Encrypt(cleartext)));

        using Stream opened = Open(file, forWriting);
        byte[] content = new byte[opened.Length];
        opened.ReadExactly(content);

        CollectionAssert.AreEqual(cleartext, content);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Open_FileStaysTruncated_GivesUpAfterMaxUnchanged(bool forWriting)
    {
        var file = new SharedFile(_fixture.Encrypt(Data(100_000))[..(HeaderSize + BlockOnDisk)]);

        Assert.ThrowsException<InvalidCiphertextException>(() => Open(file, forWriting));

        AssertWaited(FileChangeTiming.Default.MaxUnchanged);
    }

    [TestMethod]
    public void Open_FileKeepsChangingButStaysInvalid_GivesUpAfterMaxTotal()
    {
        byte[] content = _fixture.Encrypt(Data(100_000));
        var file = new SharedFile(content[..(HeaderSize + BlockOnDisk)]);
        int looks = 0;
        file.LengthRequested = () => file.Replace(content[..(HeaderSize + BlockOnDisk + 1 + (looks++ % 20))]);

        Assert.ThrowsException<InvalidCiphertextException>(() => Open(file, forWriting: false));

        AssertWaited(FileChangeTiming.Default.MaxTotal);
    }

    [TestMethod]
    public void Read_LastBlockIsHalfWritten_WaitsForIt()
    {
        byte[] cleartext = Data(3 * Block);
        int flushed = 2 * Block + 100;
        var file = new SharedFile(_fixture.Encrypt(cleartext[..flushed]));
        using Stream writer = _fixture.OpenWriter(file.Open(), randomWrite: true);
        using Stream reader = _fixture.Vault.GetDecryptingStream(file.Open());
        byte[] seen = new byte[flushed];
        reader.ReadExactly(seen, 0, 10); // the reader's buffer no longer holds the last block
        file.WhileHalfWritten = () =>
        {
            _clock.Slept = () =>
            {
                if (_clock.Sleeps == LooksUntilWritten)
                {
                    file.FinishWrite();
                }
            };
            reader.ReadExactly(seen, 10, flushed - 10);
        };

        writer.Position = flushed;
        writer.Write(cleartext, flushed, cleartext.Length - flushed);
        writer.Flush();

        CollectionAssert.AreEqual(cleartext[..flushed], seen);
        Assert.AreEqual(LooksUntilWritten, _clock.Sleeps);
    }

    private void AssertWaited(TimeSpan expected) => Assert.IsTrue(
        _clock.Elapsed >= expected && _clock.Elapsed <= expected + FileChangeTiming.Default.MaxDelay,
        $"gave up after {_clock.Elapsed}");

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

    private Stream Open(SharedFile file, bool forWriting) => forWriting
        ? _fixture.OpenWriter(file.Open(), randomWrite: true)
        : _fixture.Vault.GetDecryptingStream(file.Open());
}
