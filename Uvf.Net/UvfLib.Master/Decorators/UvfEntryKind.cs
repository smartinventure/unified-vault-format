namespace UvfLib.Master.Decorators
{
    /// <summary>What the storage holds under the encrypted name of an entry in a UVF vault.</summary>
    internal enum UvfEntryKind
    {
        None,

        /// <summary>A folder without <c>dir.uvf</c> and <c>symlink.uvf</c>, left behind by an interrupted operation.</summary>
        Leftover,

        File,
        Directory,
        Symlink,

        /// <summary>A directory whose <c>dir.uvf</c> cannot be decrypted. It exists, but nobody can enter it.</summary>
        DamagedDirectory,

        /// <summary>A folder with both <c>dir.uvf</c> and <c>symlink.uvf</c>. The specification rejects it.</summary>
        Ambiguous,
    }
}
