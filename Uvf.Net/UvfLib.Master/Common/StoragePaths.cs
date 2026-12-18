namespace UvfLib.Master.Common
{
    /// <summary>
    /// Paths in the storage below a vault. They have <c>/</c> between the names on every system: the storage can be a server,
    /// and not every one takes <c>\</c> for a separator (for an object store it is part of the name). So the methods of
    /// <see cref="Path"/>, which use <c>\</c> on Windows, are only for paths on this computer.
    /// </summary>
    internal static class StoragePaths
    {
        private const char Separator = '/';

        /// <summary>The path of an entry in a folder. A name that is a whole path already is the result.</summary>
        public static string Combine(string folder, string name)
        {
            if (folder.Length == 0 || name.StartsWith(Separator))
            {
                return name; // MemoryStorage lists a file by its whole path
            }

            return name.Length == 0 ? folder : folder.EndsWith(Separator) ? folder + name : folder + Separator + name;
        }

        /// <summary>The path of a file in a folder in a folder.</summary>
        public static string Combine(string folder, string name, string innerName) => Combine(Combine(folder, name), innerName);

        /// <summary>The folder an entry is in: empty for a name alone, null for the root.</summary>
        public static string? DirectoryOf(string path) => Path.GetDirectoryName(path)?.Replace(Path.DirectorySeparatorChar, Separator);
    }
}
