using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Tests.Uvf;

[TestClass]
public class FileChangeWatchTests
{
    private readonly FakeClock _clock = new();

    [TestMethod]
    public void WaitForChange_FileStaysTheSame_GivesUpAfterMaxUnchanged()
    {
        FileChangeTiming timing = _clock.CreateTiming();

        WaitUntilGivenUp(timing, look => (100, [1, 2, 3]));

        AssertElapsed(timing.MaxUnchanged, timing);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void WaitForChange_FileKeepsChanging_GivesUpAfterMaxTotal(bool lengthChanges)
    {
        FileChangeTiming timing = _clock.CreateTiming();

        WaitUntilGivenUp(timing, look => lengthChanges ? (look, [1]) : (100, BitConverter.GetBytes(look)));

        AssertElapsed(timing.MaxTotal, timing);
    }

    [TestMethod]
    public void WaitForChange_OneChange_StartsWaitingAnew()
    {
        const int LookWithChange = 20;
        FileChangeTiming timing = _clock.CreateTiming();
        TimeSpan changedAt = default;

        WaitUntilGivenUp(timing, look =>
        {
            if (look == LookWithChange) changedAt = _clock.Elapsed;
            return (look < LookWithChange ? 100 : 200, [1]);
        });

        AssertElapsed(changedAt + timing.MaxUnchanged, timing);
    }

    [TestMethod]
    public void WaitForChange_FirstLookTookVeryLong_StillAllowsAnother()
    {
        FileChangeTiming timing = _clock.CreateTiming();
        var watch = new FileChangeWatch(timing);
        timing.Sleep(timing.MaxTotal * 2);

        Assert.IsTrue(watch.WaitForChange(100, [1]));
    }

    private static void WaitUntilGivenUp(FileChangeTiming timing, Func<int, (long Length, byte[] Content)> look)
    {
        var watch = new FileChangeWatch(timing);
        int looks = 0;
        (long length, byte[] content) = look(looks);
        while (watch.WaitForChange(length, content))
        {
            (length, content) = look(++looks);
        }
    }

    private void AssertElapsed(TimeSpan expected, FileChangeTiming timing) => Assert.IsTrue(
        _clock.Elapsed >= expected && _clock.Elapsed <= expected + timing.MaxDelay,
        $"gave up after {_clock.Elapsed}, not {expected}");
}
