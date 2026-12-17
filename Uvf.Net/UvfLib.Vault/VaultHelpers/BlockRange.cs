namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>Consecutive blocks of a file.</summary>
    /// <param name="First">The first block.</param>
    /// <param name="End">The block after the last one.</param>
    internal readonly record struct BlockRange(long First, long End)
    {
        public static readonly BlockRange None = default;

        /// <summary>Everything, also what is added later, and the header.</summary>
        public static readonly BlockRange All = From(0);

        public bool IsEmpty => First >= End;

        /// <summary>The block and everything after it, also the end of the file.</summary>
        public static BlockRange From(long first) => new(first, long.MaxValue);

        /// <summary>The blocks that hold these bytes of cleartext; for no bytes, the block they would begin in.</summary>
        public static BlockRange OfBytes(long position, long count, int blockSize) =>
            new(position / blockSize, ((position + Math.Max(count, 1) - 1) / blockSize) + 1);

        public bool Contains(long block) => block >= First && block < End;

        public bool Overlaps(BlockRange other) => Math.Max(First, other.First) < Math.Min(End, other.End);

        /// <summary>The smallest range that has all blocks of both.</summary>
        public BlockRange Hull(BlockRange other) =>
            IsEmpty ? other : other.IsEmpty ? this : new(Math.Min(First, other.First), Math.Max(End, other.End));
    }
}
