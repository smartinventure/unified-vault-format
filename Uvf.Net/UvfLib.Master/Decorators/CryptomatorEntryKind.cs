namespace UvfLib.Master.Decorators
{
    /// <summary>What a folder in a content directory of a Cryptomator v8 vault holds.</summary>
    internal enum CryptomatorEntryKind
    {
        /// <summary>A dir.c9r with a directory ID.</summary>
        Directory,

        /// <summary>No dir.c9r, but a retired one: the deletion of the directory was interrupted after it left the vault.</summary>
        Leftover,

        /// <summary>Anything else: a file or symbolic link with a shortened name, a damaged directory, something unknown.</summary>
        Other,
    }
}
