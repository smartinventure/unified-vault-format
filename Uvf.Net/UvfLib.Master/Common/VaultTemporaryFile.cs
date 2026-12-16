namespace UvfLib.Master.Common
{
    /// <summary>
    /// Names of the files in which a new version of a vault file is prepared: <c>vault.uvf.&lt;32 hex digits&gt;.tmp</c>.
    /// </summary>
    internal static class VaultTemporaryFile
    {
        private const string Suffix = ".tmp";
        private const int IdLength = 32;

        public static string NewNameFor(string fileName) => $"{fileName}.{Guid.NewGuid():N}{Suffix}";

        public static bool IsNameFor(string fileName, string name)
            => name.Length == fileName.Length + 1 + IdLength + Suffix.Length
                && name.StartsWith(fileName + ".", StringComparison.Ordinal)
                && name.EndsWith(Suffix, StringComparison.Ordinal)
                && name.AsSpan(fileName.Length + 1, IdLength).IndexOfAnyExcept("0123456789abcdef") < 0;
    }
}
