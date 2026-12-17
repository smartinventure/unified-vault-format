using StorageLib.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>The names of the files that a Cryptomator v8 vault keeps in its folders.</summary>
    internal static class CryptomatorFolderFiles
    {
        /// <summary>In the folder of a directory: its ID, as plain text.</summary>
        public const string Directory = "dir.c9r";

        /// <summary>In a content directory: the encrypted ID of the directory, a backup that is no entry.</summary>
        public const string DirectoryIdBackup = "dirid.c9r";

        /// <summary>In a .c9s folder: the whole encrypted name.</summary>
        public const string InflatedName = "name.c9s";

        /// <summary>
        /// The largest <see cref="InflatedName"/> that is read, as in cryptofs (LongFileNameProvider,
        /// MAX_FILENAME_BUFFER_SIZE): "no sane person gives a file a 10kb long name", and a hostile one must not fill the
        /// memory. The listing and the deletion use the same limit, so that whatever is listed can be deleted.
        /// </summary>
        public const int MaxInflatedNameSize = 10 * 1024;

        /// <summary>In a .c9s folder of a file: its ciphertext.</summary>
        public const string Contents = "contents.c9r";

        /// <summary>In the folder of a symbolic link: its encrypted target.</summary>
        public const string Symlink = "symlink.c9r";

        public const string EncryptedSuffix = ".c9r";

        public const string ShortenedSuffix = ".c9s";

        /// <summary>
        /// A new name for the dir.c9r of a directory that is being deleted. Renaming it to that is the one step that takes
        /// the directory out of the vault; the file still tells where its content directory is.
        /// </summary>
        public static string NewRetiredName() => UvfFolderFiles.NewTemporaryName(Directory);

        /// <summary>Whether a file is the dir.c9r of a directory whose deletion has begun.</summary>
        public static bool IsRetired(string name) => UvfFolderFiles.IsTemporaryOf(name, Directory);

        /// <summary>Whether a file in the folder of an entry can be from this library or from Cryptomator.</summary>
        public static bool IsOwn(string name)
            => name is Directory or InflatedName or Contents or Symlink || IsRetired(name);

        /// <summary>The name of a listed item. MemoryStorage lists a file that it created by its whole path.</summary>
        public static string NameOf(FileObject item) => item.Filename[(item.Filename.LastIndexOf('/') + 1)..];
    }
}
