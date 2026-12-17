using StorageLib.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// What deleting one directory of a Cryptomator v8 vault deletes, found out before the first change. Everything in it
    /// goes before the directory itself.
    /// </summary>
    /// <param name="Folder">The folder with the directory's dir.c9r.</param>
    /// <param name="Content">Its content directory, which may be missing.</param>
    internal sealed record CryptomatorDeletionPlan(string Folder, string Content)
    {
        /// <summary>The subdirectories that a listing accepts, deleted with everything in them.</summary>
        public List<CryptomatorDeletionPlan> Directories { get; } = [];

        /// <summary>Folders of entries without a content directory of their own: files with shortened names, symlinks, damaged directories.</summary>
        public List<string> Folders { get; } = [];

        /// <summary>
        /// Content directories of directories whose deletion was interrupted, found through the retired dir.c9r in an
        /// accepted folder. They hold nothing but the ID backup and are deleted before the folders that point to them.
        /// </summary>
        public List<string> RetiredContents { get; } = [];

        /// <summary>Folders that a listing does not accept, e.g. copies of a sync service. What they point to stays.</summary>
        public List<string> Rejected { get; } = [];

        /// <summary>Links of the file system. Only the link goes.</summary>
        public List<string> Links { get; } = [];

        /// <summary>Files in the content directory, with how they were listed.</summary>
        public List<(string Path, FileObject Listed)> Files { get; } = [];
    }
}
