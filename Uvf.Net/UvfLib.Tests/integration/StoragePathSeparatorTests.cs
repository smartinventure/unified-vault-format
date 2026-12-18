using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master.Common;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The storage below a vault can be a server for which <c>\</c> is no separator, also when the vault is used on
    /// Windows. <see cref="Operations_PathsForTheStorage_HaveNoBackslash"/> can fail only there.
    /// </summary>
    [TestClass]
    public class StoragePathSeparatorTests
    {
        [TestMethod]
        [DataRow("/", "d/44/X", "/d/44/X")]
        [DataRow("/vault", "d", "/vault/d")]
        [DataRow("/vault/", "d", "/vault/d")]
        [DataRow("", "d", "d")]
        [DataRow("/vault", "", "/vault")]
        [DataRow("/vault", "/vault/d", "/vault/d")]
        public void Combine_Paths_JoinedWithOneSlash(string folder, string name, string expected)
            => Assert.AreEqual(expected, StoragePaths.Combine(folder, name));

        [TestMethod]
        [DataRow("/d/44/X", "/d/44")]
        [DataRow("/d", "/")]
        [DataRow("d", "")]
        [DataRow("/", null)]
        public void DirectoryOf_Path_HasSlashes(string path, string? expected)
            => Assert.AreEqual(expected, StoragePaths.DirectoryOf(path));

        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task Operations_PathsForTheStorage_HaveNoBackslash(TestVaultFormat format)
        {
            string longName = "/dir/" + new string('n', 200);
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            var paths = new ConcurrentBag<string>();
            vault.Recorder.BeforePath = (_, path) => paths.Add(path);
            vault.Recorder.BeforeMove = (_, target) => paths.Add(target);

            await vault.Manager.CreateDirectoryAsync("/dir");
            await vault.Manager.CreateDirectoryAsync("/dir/inner");
            await vault.Manager.WriteAllBytesAsync("/dir/file", new byte[] { 1 });
            await vault.Manager.WriteAllBytesAsync(longName, new byte[] { 2 });
            await vault.Manager.MoveAsync("/dir/file", "/dir/inner/file", overwrite: false);
            await vault.Manager.MoveAsync(longName, longName + "2", overwrite: false);
            await vault.Manager.MoveAsync("/dir/inner", "/moved", overwrite: false);
            await vault.Manager.ListDirectoryAsync("/dir");
            await vault.Manager.DeleteFileAsync(longName + "2");
            await vault.Manager.DeleteDirectoryAsync("/moved");
            await vault.Manager.DeleteDirectoryAsync("/dir");

            Assert.AreNotEqual(0, paths.Count);
            CollectionAssert.AreEqual(System.Array.Empty<string>(), paths.Where(path => path.Contains('\\')).Distinct().ToArray());
        }
    }
}
