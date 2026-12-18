using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master;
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
        [DataRow("", null)]
        [DataRow("/vault//d/44", "/vault//d")]
        [DataRow("/vault//d", "/vault")]
        [DataRow("/", null)]
        public void DirectoryOf_Path_HasSlashes(string path, string? expected)
            => Assert.AreEqual(expected, StoragePaths.DirectoryOf(path));

        public static IEnumerable<object[]> Cases =>
            from TestVaultFormat format in new[] { TestVaultFormat.Uvf, TestVaultFormat.Cryptomator }
            from string basePath in Bases
            select new object[] { format, basePath };

        public static IEnumerable<object[]> BaseCases => Bases.Select(basePath => new object[] { basePath });

        /// <summary>Elsewhere, a backslash is a character like any other.</summary>
        private static string[] Bases => OperatingSystem.IsWindows()
            ? ["/", "/my/vault", "/my/vault/", @"my\vault", @"\my\vault\"]
            : ["/", "/my/vault", "/my/vault/"];

        [TestMethod]
        public void BaseOf_PathWithBackslashes_HasSlashesOnWindowsOnly()
            => Assert.AreEqual(OperatingSystem.IsWindows() ? "my/vault/" : @"my\vault\", StoragePaths.BaseOf(@"my\vault\"));

        [TestMethod]
        [DynamicData(nameof(Cases))]
        public async Task Operations_PathsForTheStorage_HaveNoBackslash(TestVaultFormat format, string basePath)
        {
            string longName = "/dir/" + new string('n', 200);
            var paths = new ConcurrentBag<string>();
            await using RecordedVault vault = await RecordedVault.CreateAsync(
                format, basePath: basePath, prepare: recorder => Collect(recorder, paths));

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

            AssertNoBackslash(paths);
        }

        /// <summary>The recovery reads the seed IDs of all files.</summary>
        [TestMethod]
        [DynamicData(nameof(BaseCases))]
        public async Task RecoverUvfVaultAsync_PathsForTheStorage_HaveNoBackslash(string basePath)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf, basePath: basePath);
            await vault.Manager.CreateDirectoryAsync("/dir");
            await vault.Manager.WriteAllBytesAsync("/dir/file", new byte[] { 1 });
            string recoveryKey = await vault.Manager.CreateRecoveryKeyAsync(RecordedVault.Password.ToCharArray());
            using IStorage storage = RecordingStorageProxy.Wrap(
                await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(vault.DirectoryPath), out RecordingStorageProxy recorder);
            var paths = new ConcurrentBag<string>();
            Collect(recorder, paths);

            await VaultManager.RecoverUvfVaultAsync(storage, basePath, recoveryKey, "new password".ToCharArray());

            Assert.IsTrue(paths.Any(path => path.EndsWith("/dir.uvf", StringComparison.Ordinal)), "the files were searched");
            AssertNoBackslash(paths);
        }

        private static void Collect(RecordingStorageProxy recorder, ConcurrentBag<string> paths)
        {
            recorder.BeforePath = (_, path) => paths.Add(path);
            recorder.BeforeMove = (_, target) => paths.Add(target);
        }

        private static void AssertNoBackslash(ConcurrentBag<string> paths)
        {
            Assert.AreNotEqual(0, paths.Count);
            CollectionAssert.AreEqual(Array.Empty<string>(), paths.Where(path => path.Contains('\\')).Distinct().ToArray());
        }
    }
}
