using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace UvfLib.Tests.integration
{
    /// <summary>Reads a whole UVF vault through the library and compares it with what is stored.</summary>
    internal static class VaultTree
    {
        private const string ShortenedMarker = ".shortened";
        private const string OriginalMarker = ".original";

        /// <summary>
        /// Every entry below the path: "/dir/", "/file=0102", "/link -> target". Fails if a listed entry cannot be used,
        /// or if the exists checks disagree with the listing.
        /// </summary>
        public static async Task<SortedSet<string>> ReadAsync(RecordedVault vault, string path = "/")
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            await ReadAsync(vault, path, found);
            return found;
        }

        /// <summary>Checks that every long-named node has its sidecar, every sidecar its node, and every content directory a name.</summary>
        public static void AssertNoOrphans(RecordedVault vault, string message = "")
        {
            string[] names = vault.PhysicalFiles().Concat(vault.PhysicalFolders()).ToArray();
            CollectionAssert.AreEquivalent(
                names.Where(path => Path.GetFileName(path).Contains(ShortenedMarker, StringComparison.Ordinal))
                    .Select(path => path.Replace(ShortenedMarker, OriginalMarker, StringComparison.Ordinal)).ToArray(),
                names.Where(path => Path.GetFileName(path).Contains(OriginalMarker, StringComparison.Ordinal)).ToArray(),
                message);
            CollectionAssert.AreEquivalent(
                Array.Empty<string>(), names.Where(path => path.EndsWith(".tmp", StringComparison.Ordinal)).ToArray(), message);

            int directories = vault.PhysicalFiles().Count(
                path => Path.GetFileName(path) == "dir.uvf" && Path.GetDirectoryName(path)!.EndsWith(".uvf", StringComparison.Ordinal));
            Assert.AreEqual(directories + 1, ContentDirectories(vault).Length, $"{message}: content directories, with the root");
        }

        /// <summary>The d/XX/YYYY folders.</summary>
        public static string[] ContentDirectories(RecordedVault vault)
            => vault.PhysicalFolders().Where(path => Path.GetFileName(path).Length == 30 && !path.EndsWith(".uvf", StringComparison.Ordinal)).ToArray();

        private static async Task ReadAsync(RecordedVault vault, string directory, SortedSet<string> found)
        {
            foreach (var entry in await vault.Manager.ListDirectoryAsync(directory))
            {
                string path = entry.VirtualPath;
                Assert.AreEqual(entry.IsDirectory, await vault.Manager.DirectoryExistsAsync(path), path);
                if (entry.IsDirectory)
                {
                    found.Add(path + "/");
                    await ReadAsync(vault, path, found);
                }
                else if (await StoredEntries.Decorator(vault).IsSymlinkAsync(path))
                {
                    found.Add($"{path} -> {await StoredEntries.Decorator(vault).ReadSymlinkAsync(path)}");
                }
                else
                {
                    Assert.IsTrue(await vault.Manager.FileExistsAsync(path), path);
                    found.Add($"{path}={Convert.ToHexString(await vault.Manager.ReadAllBytesAsync(path))}");
                }
            }
        }
    }
}
