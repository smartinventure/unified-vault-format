namespace UvfLib.Master.Decorators
{
    /// <summary>What the storage holds under the encrypted name of an entry in a UVF vault.</summary>
    internal enum UvfEntryKind
    {
        None,

        /// <summary>A folder without <c>dir.uvf</c> and <c>symlink.uvf</c>, left behind by an interrupted creation.</summary>
        Leftover,

        File,
        Directory,
        Symlink,
    }
}
