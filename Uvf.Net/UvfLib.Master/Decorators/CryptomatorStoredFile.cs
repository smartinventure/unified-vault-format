using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Where a file of a Cryptomator v8 vault is stored. A file with a short encrypted name is a file &lt;name&gt;.c9r in
    /// the content directory of its directory. A longer name is shortened: the file is a folder &lt;hash&gt;.c9s with its
    /// ciphertext in contents.c9r and the whole encrypted name in name.c9s (Cryptomator's <c>CiphertextFilePath</c>).
    /// </summary>
    /// <param name="Entry">The .c9r file, or the .c9s folder, in the content directory.</param>
    /// <param name="LongName">For a shortened name, the whole encrypted name that name.c9s holds; otherwise null.</param>
    internal sealed record CryptomatorStoredFile(string Entry, string? LongName)
    {
        public bool IsShortened => LongName is not null;

        /// <summary>The file with the ciphertext, which handles open and which has the times of the file.</summary>
        public string File => IsShortened ? StoragePaths.Combine(Entry, CryptomatorFolderFiles.Contents) : Entry;

        /// <summary>For a shortened name, the file with the whole encrypted name.</summary>
        public string InflatedNameFile => StoragePaths.Combine(Entry, CryptomatorFolderFiles.InflatedName);

        /// <summary>What an open file can be known by: the file, and for a shortened name its folder too.</summary>
        public string[] Keys => IsShortened ? [Entry, File] : [Entry];

        /// <summary>The content directory of the directory that holds a stored file, also for the contents.c9r of a .c9s folder.</summary>
        public static string ContentDirectoryOf(string storedFile)
        {
            string folder = StoragePaths.DirectoryOf(storedFile)!;
            return Path.GetFileName(storedFile) == CryptomatorFolderFiles.Contents
                && folder.EndsWith(CryptomatorFolderFiles.ShortenedSuffix, StringComparison.Ordinal)
                    ? StoragePaths.DirectoryOf(folder)!
                    : folder;
        }
    }
}
