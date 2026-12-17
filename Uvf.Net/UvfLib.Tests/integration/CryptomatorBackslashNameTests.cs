using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// In a Cryptomator vault only "/" separates names, as in Cryptomator itself. A backslash is an ordinary character of a
    /// name, except on Windows, where no name can contain one and a path with one is refused.
    /// </summary>
    [TestClass]
    public class CryptomatorBackslashNameTests
    {
        private static readonly string Keep = "/a/b/keep=" + Convert.ToHexString(CryptomatorTestVault.Content);

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestInitialize]
        public void RequireFileSystemWithBackslashNames()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Windows has no such names.");
            }
        }

        [DataTestMethod]
        [DataRow(EnumStorageType.Local)] // MemoryStorage: see CryptomatorDeletionTests
        public async Task DeleteDirectory_NameWithBackslash_LeavesTheOtherDirectory(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);

            await vault.Storage.CreateDirectoryAsync("/a\\b");
            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep, "/a\\b/" }, await vault.TreeAsync());

            await vault.Storage.DeleteDirectoryAsync("/a\\b");

            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep }, await vault.TreeAsync());
        }

        [DataTestMethod]
        [DataRow(EnumStorageType.Local)] // MemoryStorage: see CryptomatorDeletionTests
        public async Task DeleteDirectory_ThroughTheManager_LeavesTheOtherDirectory(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);
            await vault.Manager.CreateDirectoryAsync("/a\\b");

            await vault.Manager.DeleteDirectoryAsync("/a\\b");

            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep }, await vault.TreeAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task File_NameWithBackslash_IsOneEntry(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);

            await vault.WriteAsync("/a\\b", [9]);

            Assert.IsTrue(await vault.Storage.FileExistsAsync("/a\\b"));
            Assert.IsFalse(await vault.Storage.DirectoryExistsAsync("/a\\b"));
            Assert.AreEqual("a\\b", (await vault.Storage.GetFileInfoAsync("/a\\b")).Filename);
            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep, "/a\\b=09" }, await vault.TreeAsync());

            await vault.Storage.MoveAsync("/a\\b", "/x\\y", overwrite: false);
            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep, "/x\\y=09" }, await vault.TreeAsync());

            await vault.Storage.DeleteAsync("/x\\y");
            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep }, await vault.TreeAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Directory_NameWithBackslash_IsOneEntryWithItsOwnContent(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);
            await vault.Storage.CreateDirectoryAsync("/a\\b");

            await vault.WriteAsync("/a\\b/in\\side", [7]);
            Assert.IsTrue(await vault.Storage.DirectoryExistsAsync("/a\\b"));
            CollectionAssert.AreEqual(new[] { "in\\side" }, (await vault.Storage.ReadDirAsync("/a\\b")).Select(e => e.Filename).ToArray());

            await vault.Storage.MoveAsync("/a\\b", "/c\\d", overwrite: false);

            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep, "/c\\d/", "/c\\d/in\\side=07" }, await vault.TreeAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Move_ToNameWithBackslash_DoesNotReplaceTheOtherEntry(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);
            await vault.WriteAsync("/f", [8]);

            await vault.Storage.MoveAsync("/f", "/a\\b\\keep", overwrite: true);

            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep, "/a\\b\\keep=08" }, await vault.TreeAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task DeleteFile_NameWithBackslash_LeavesTheOtherFile(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);

            await Assert.ThrowsExceptionAsync<FileNotFoundException>(() => vault.Storage.DeleteAsync("/a\\b\\keep"));

            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", Keep }, await vault.TreeAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Exists_NameWithBackslash_DoesNotFindTheOtherEntry(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);

            Assert.IsFalse(await vault.Storage.FileExistsAsync("/a\\b\\keep"));
            Assert.IsFalse(await vault.Storage.DirectoryExistsAsync("/a\\b"));
            Assert.IsNull(await vault.Storage.TryGetFileInfoAsync("/a\\b\\keep"));
            await Assert.ThrowsExceptionAsync<DirectoryNotFoundException>(() => vault.Storage.ReadDirAsync("/a\\b"));
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.ReadAsync("/a\\b\\keep"));
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task SetTimes_NameWithBackslash_ChangesThatEntryOnly(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);
            await vault.WriteAsync("/a\\b\\keep", [6]);
            DateTime before = (await vault.Storage.GetFileInfoAsync("/a/b/keep")).LastModified;
            var time = new DateTime(2020, 5, 4, 3, 2, 0, DateTimeKind.Utc);

            await vault.Storage.SetTimesAsync("/a\\b\\keep", time, time);

            Assert.AreEqual(time, (await vault.Storage.GetFileInfoAsync("/a\\b\\keep")).LastModified.ToUniversalTime());
            Assert.AreEqual(before, (await vault.Storage.GetFileInfoAsync("/a/b/keep")).LastModified);
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task SetTimes_FileAndDirectory_ChangesWhatTheVaultReports(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateWithKeptFileAsync(type);
            var time = new DateTime(2020, 5, 4, 3, 2, 0, DateTimeKind.Utc);

            await vault.Storage.SetTimesAsync("/a/b/keep", time, time);
            await vault.Storage.SetTimesAsync("/a/b", time, time);

            Assert.AreEqual(time, (await vault.Storage.GetFileInfoAsync("/a/b/keep")).LastModified.ToUniversalTime());
            Assert.AreEqual(time, (await vault.Storage.ReadDirAsync("/a")).Single().LastModified.ToUniversalTime());
            await Assert.ThrowsExceptionAsync<FileNotFoundException>(() => vault.Storage.SetTimesAsync("/a/missing", time, time));
        }

        private static async Task<CryptomatorTestVault> CreateWithKeptFileAsync(EnumStorageType type)
        {
            CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/a");
            await vault.Manager.CreateDirectoryAsync("/a/b");
            await vault.WriteAsync("/a/b/keep");
            return vault;
        }
    }

    /// <summary>On Windows a backslash separates names for callers, so it can't be part of one and is refused.</summary>
    [TestClass]
    public class CryptomatorBackslashOnWindowsTests
    {
        [TestMethod]
        public async Task Create_PathWithBackslashOnWindows_IsRefused()
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Only Windows refuses such names.");
            }

            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(EnumStorageType.Local);
            await vault.Manager.CreateDirectoryAsync("/a");

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Storage.CreateDirectoryAsync("/a\\b"));
            Assert.IsFalse(await vault.Storage.DirectoryExistsAsync("/a\\b"));
            Assert.IsFalse(await vault.Storage.DirectoryExistsAsync("/a/b"));
        }
    }
}
