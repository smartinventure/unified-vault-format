using UvfLib.Core.Uvf;

namespace UvfLib.Master.Decorators
{
    /// <summary>The files in the folder of a directory or symlink, and the copy in a content directory.</summary>
    internal static class UvfFolderFiles
    {
        public const string Directory = "dir.uvf";
        public const string Symlink = "symlink.uvf";

        /// <summary>The largest dir.uvf or symlink.uvf that is read: a header and one block.</summary>
        public static readonly long MaxSize = BlockLayout.FileHeaderSize + BlockLayout.Uvf.CiphertextSize;

        private const string TemporaryExtension = ".tmp";
        private const int IdLength = 32;

        /// <summary>The name under which this library writes the file before it gets its own, or keeps it while deleting.</summary>
        public static string NewTemporaryName(string fileName) => $"{fileName}.{Guid.NewGuid():N}{TemporaryExtension}";

        /// <summary>Whether a stored name is one of <see cref="NewTemporaryName"/>.</summary>
        public static bool IsTemporary(string storedName) => IsTemporaryOf(storedName, Directory) || IsTemporaryOf(storedName, Symlink);

        /// <summary>Whether a file in the folder of a directory or symlink has a name that this library uses there.</summary>
        public static bool IsOwn(string storedName) => storedName is Directory or Symlink || IsTemporary(storedName);

        public static bool IsTemporaryOf(string storedName, string fileName)
            => storedName.Length == fileName.Length + 1 + IdLength + TemporaryExtension.Length
                && storedName.StartsWith(fileName + ".", StringComparison.Ordinal)
                && storedName.EndsWith(TemporaryExtension, StringComparison.Ordinal)
                && !storedName.AsSpan(fileName.Length + 1, IdLength).ContainsAnyExcept("0123456789abcdef");
    }
}
