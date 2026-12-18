using System;
using System.Collections.Generic;
using System.Linq;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// One of two handles that change a file in turns, each flushing at the end of its turn, and what it can know about
    /// the file. It rewrites blocks the other one touched only as a whole, which also works if the handles do not know of
    /// each other. <see cref="SharedFileFuzzTests"/> does without that limit.
    /// </summary>
    internal sealed class TurnTakingHandle
    {
        private readonly HashSet<int> _blocksChangedByOther = [];

        public TurnTakingHandle(OpenVaultFile file, bool isStream, int length)
        {
            File = file;
            IsStream = isStream;
            KnownLength = length;
        }

        public OpenVaultFile File { get; }

        public bool IsStream { get; }

        /// <summary>The length as far as this handle has seen it.</summary>
        public int KnownLength { get; private set; }

        public bool KnowsBlocks(int start, int end) =>
            !Enumerable.Range(start / Block, (Math.Max(start, end - 1) / Block) - (start / Block) + 1).Any(_blocksChangedByOther.Contains);

        public void OtherHasChanged(int start, int end)
        {
            for (int block = start / Block; block <= end / Block; block++)
            {
                _blocksChangedByOther.Add(block);
            }
        }

        public void HasWritten(int start, int end)
        {
            KnownLength = Math.Max(KnownLength, end);
            for (int block = (start + Block - 1) / Block; block < end / Block; block++)
            {
                _blocksChangedByOther.Remove(block);
            }
        }

        public void HasCutTo(int length)
        {
            KnownLength = length;
            _blocksChangedByOther.RemoveWhere(block => block * Block >= length);
        }
    }
}
