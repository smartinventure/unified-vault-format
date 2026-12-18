using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>A directory with a long name below another directory is stored as Cryptomator stores it.</summary>
    [TestClass]
    public class CryptomatorShortenedDirectoryTests
    {
        private static readonly string LongName = new('n', 180);

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task CreateDirectory_LongNameInASubdirectory_HasItsNameFileInItsOwnFolder(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            (string parent, string content) = await vault.CreateDirectoryFoldersAsync("/p");

            (string folder, _) = await vault.CreateDirectoryFoldersAsync($"/p/{LongName}");

            string[] stored = await vault.StoredAsync();
            StringAssert.StartsWith(folder, content + "/");
            StringAssert.EndsWith(folder, ".c9s");
            CollectionAssert.AreEqual(new[] { folder + "/dir.c9r", folder + "/name.c9s" }, InFolder(stored, folder));
            CollectionAssert.AreEqual(new[] { parent + "/dir.c9r" }, InFolder(stored, parent));
            CollectionAssert.AreEqual(new[] { $"/p/{LongName}/" }, await vault.TreeAsync("/p"));
        }

        private static string[] InFolder(string[] stored, string folder)
            => stored.Where(path => path.StartsWith(folder + "/", StringComparison.Ordinal) && path.Length > folder.Length + 1).ToArray();
    }
}
