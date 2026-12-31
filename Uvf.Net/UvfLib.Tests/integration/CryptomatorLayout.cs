using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.CryptomatorV8;
using UvfLib.Master.Common;

namespace UvfLib.Tests.integration
{
    /// <summary>Checks that the storage below a Cryptomator v8 vault holds entries only in the form Cryptomator writes.</summary>
    internal static class CryptomatorLayout
    {
        /// <summary>
        /// Every .c9s is a folder with a name.c9s whose hash is its name and with a contents.c9r or a dir.c9r; every .c9r
        /// folder holds a dir.c9r or a symlink.c9r and no name.c9s.
        /// </summary>
        public static async Task AssertAsCryptomatorWritesAsync(CryptomatorTestVault vault)
        {
            string[] stored = await vault.StoredAsync();
            foreach (string path in stored.Where(path => path.EndsWith(".c9s", StringComparison.Ordinal) && !path.EndsWith("/name.c9s", StringComparison.Ordinal)))
            {
                Assert.Fail($"A .c9s file instead of a folder: {path}");
            }

            foreach (string folder in stored.Where(path => path.EndsWith(".c9s/", StringComparison.Ordinal)))
            {
                string name = folder.TrimEnd('/')[(folder.TrimEnd('/').LastIndexOf('/') + 1)..];
                Assert.IsTrue(stored.Contains(folder + "name.c9s"), $"no name.c9s in {folder}");
                string longName = Encoding.UTF8.GetString(await StorageFileContent.ReadAsync(vault.Stored, folder + "name.c9s"));
                Assert.AreEqual(NameShorteningHelper.CreateShortenedDirectoryName(longName), name, $"name.c9s of another name in {folder}");
                Assert.AreEqual(1, new[] { "contents.c9r", "dir.c9r" }.Count(file => stored.Contains(folder + file)), $"not one entry in {folder}");
            }

            foreach (string folder in stored.Where(path => path.StartsWith("/d/", StringComparison.Ordinal) && path.EndsWith(".c9r/", StringComparison.Ordinal)))
            {
                Assert.IsFalse(stored.Contains(folder + "name.c9s"), $"a name.c9s in {folder}");
                Assert.IsTrue(stored.Contains(folder + "dir.c9r") || stored.Contains(folder + "symlink.c9r"), $"no entry in {folder}");
            }
        }
    }
}
