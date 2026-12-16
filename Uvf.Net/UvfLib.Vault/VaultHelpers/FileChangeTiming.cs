namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>How long <see cref="FileChangeWatch"/> waits, and the clock it goes by.</summary>
    internal sealed record FileChangeTiming
    {
        public static FileChangeTiming Default { get; } = new();

        /// <summary>How long a single write may stall. This is also what opening a damaged file costs.</summary>
        public TimeSpan MaxUnchanged { get; init; } = TimeSpan.FromMilliseconds(250);

        public TimeSpan MaxTotal { get; init; } = TimeSpan.FromSeconds(2);

        public TimeSpan FirstDelay { get; init; } = TimeSpan.FromMilliseconds(1);

        public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMilliseconds(5);

        public TimeProvider Clock { get; init; } = TimeProvider.System;

        public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;
    }
}
