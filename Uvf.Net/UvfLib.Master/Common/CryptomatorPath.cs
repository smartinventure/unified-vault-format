using UvfLib.Core.Api;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Paths inside a Cryptomator v8 vault. Only <c>/</c> separates names, as in Cryptomator itself (cryptofs splits a path
    /// at <c>/</c> only, on every system). A backslash is therefore an ordinary character of a name and never a separator.
    /// On Windows no name can contain one: callers use it as a separator there, and Cryptomator shows such names only in
    /// another form (WinFsp turns the character into U+F05C). A path with a backslash is refused on Windows.
    /// </summary>
    internal static class CryptomatorPath
    {
        public const string Root = "/";
        private const char Separator = '/';
        private const char Backslash = '\\';

        /// <summary>The path with one slash at the beginning and between names and none at the end.</summary>
        /// <exception cref="InvalidNameException">On Windows, the path has a backslash.</exception>
        public static string Normalize(string? path) => Root + string.Join(Separator, Split(path));

        /// <summary>The names in the path; empty for the root.</summary>
        /// <exception cref="InvalidNameException">On Windows, the path has a backslash.</exception>
        public static string[] Split(string? path)
        {
            path ??= string.Empty;
            if (OperatingSystem.IsWindows() && path.Contains(Backslash))
            {
                throw new InvalidNameException("On Windows a name in a Cryptomator vault cannot contain a backslash.");
            }

            return path.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>The parent of a normalized path; the root for the root.</summary>
        public static string ParentOf(string normalizedPath) => normalizedPath[..Math.Max(1, normalizedPath.LastIndexOf(Separator))];

        /// <summary>The last name in a normalized path; empty for the root.</summary>
        public static string NameOf(string normalizedPath) => normalizedPath[(normalizedPath.LastIndexOf(Separator) + 1)..];

        public static string Combine(string normalizedPath, string name)
            => normalizedPath == Root ? Root + name : normalizedPath + Separator + name;
    }
}
