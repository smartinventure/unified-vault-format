using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace UvfLib.Tests.integration
{
    /// <summary>The two folders a directory of a UVF vault has in the storage.</summary>
    /// <param name="Folder">The one with the encrypted name in the parent's content directory.</param>
    /// <param name="Content">The directory's own content directory.</param>
    internal sealed record StoredDirectory(string Folder, string Content)
    {
        /// <summary>The dir.uvf in <see cref="Folder"/>.</summary>
        public string DirFile => Path.Combine(Folder, "dir.uvf");

        public static async Task<StoredDirectory> CreateAsync(RecordedVault vault, string path)
        {
            string[] before = vault.PhysicalFolders();
            await vault.Manager.CreateDirectoryAsync(path);
            string[] created = vault.PhysicalFolders().Except(before).ToArray();
            return new StoredDirectory(
                created.Single(folder => folder.EndsWith(".uvf", StringComparison.Ordinal)),
                created.Intersect(VaultTree.ContentDirectories(vault)).Single());
        }

        /// <summary>What a copy of the folder is called that a sync service makes.</summary>
        public string ConflictingName => Folder.Insert(Folder.Length - ".uvf".Length, " (conflicted copy)");

        /// <summary>Copies the folder with its files to a place where it does not belong.</summary>
        public void CopyFolderTo(string target)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(Folder))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
        }

        /// <summary>Checks that everything in the snapshot is still there, byte by byte.</summary>
        public static void AssertStillThere(SortedSet<string> before, RecordedVault vault)
            => CollectionAssert.AreEqual(Array.Empty<string>(), before.Except(StoredEntries.Snapshot(vault)).ToArray(), "Lost or changed.");
    }
}
