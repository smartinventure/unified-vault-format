using System.Text;

namespace UvfLib.Master.Decorators
{
    /// <summary>Where the storage holds an entry of a UVF vault.</summary>
    /// <param name="FilePath">The path if it is a file. Differs from the other one for long names.</param>
    /// <param name="ReferenceFolder">The path if it is a directory or a symlink.</param>
    internal sealed record UvfEntryLocation(string FilePath, string ReferenceFolder)
    {
        // The limit of common file systems for one part of a path.
        private const int MaxNameBytes = 255;

        public bool CanBeFolder => IsStorableName(ReferenceFolder);

        /// <summary>
        /// Nothing can be stored under a longer name, and a storage may answer a question about it with an error. So it
        /// must not be asked.
        /// </summary>
        public static bool IsStorableName(string path) => Encoding.UTF8.GetByteCount(Path.GetFileName(path)) <= MaxNameBytes;
    }
}
