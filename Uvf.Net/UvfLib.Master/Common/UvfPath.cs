using UvfLib.Core.Uvf;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Paths inside a UVF vault. Only <c>/</c> separates names. A backslash is an ordinary character of a name, except
    /// on Windows, where no name can contain one and callers use it as a separator.
    /// </summary>
    internal static class UvfPath
    {
        public const string Root = "/";
        private const char Separator = '/';

        /// <summary>The path in NFC, with one slash at the beginning and between names and none at the end.</summary>
        /// <exception cref="UvfLib.Core.Api.InvalidNameException">The path is not valid Unicode.</exception>
        public static string Normalize(string? path) => Root + string.Join(Separator, Split(path));

        /// <summary>The names in the path, in NFC; empty for the root.</summary>
        /// <exception cref="UvfLib.Core.Api.InvalidNameException">The path is not valid Unicode.</exception>
        public static string[] Split(string? path)
        {
            string normalized = UvfName.Normalize(path ?? string.Empty);
            if (OperatingSystem.IsWindows())
            {
                normalized = normalized.Replace('\\', Separator);
            }

            return normalized.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>The parent of a normalized path; the root for the root.</summary>
        public static string ParentOf(string normalizedPath) => normalizedPath[..Math.Max(1, normalizedPath.LastIndexOf(Separator))];

        /// <summary>The last name in a normalized path; empty for the root.</summary>
        public static string NameOf(string normalizedPath) => normalizedPath[(normalizedPath.LastIndexOf(Separator) + 1)..];

        public static string Combine(string normalizedPath, string name)
            => normalizedPath == Root ? Root + name : normalizedPath + Separator + name;

        /// <summary>Whether a normalized path is somewhere below another one.</summary>
        public static bool IsBelow(string normalizedPath, string normalizedParent)
            => normalizedPath.StartsWith(normalizedParent + Separator, StringComparison.Ordinal);
    }
}
