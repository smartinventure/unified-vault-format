using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Tests.Uvf;

/// <summary>A clock that moves only when someone sleeps, so tests of waiting need no time and cannot be too slow.</summary>
internal sealed class FakeClock : TimeProvider
{
    private long _ticks;

    public TimeSpan Elapsed => TimeSpan.FromTicks(_ticks);

    public int Sleeps { get; private set; }

    /// <summary>Runs at the end of each sleep.</summary>
    public Action? Slept { get; set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    /// <summary>The normal limits, measured by this clock.</summary>
    public FileChangeTiming CreateTiming() => new() { Clock = this, Sleep = Sleep };

    private void Sleep(TimeSpan duration)
    {
        _ticks += duration.Ticks;
        Sleeps++;
        Slept?.Invoke();
    }
}
