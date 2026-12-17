using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Common;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The listing, the exists checks and the deletion of a Cryptomator v8 vault read a dir.c9r by one rule, with the size
    /// limits of cryptofs: one that is empty or larger than 1000 bytes is damaged, and so is a directory whose content directory is
    /// missing. Cryptomator leaves such a directory out of the listing, and so does this library.
    /// </summary>
    [TestClass]
    public class CryptomatorDirectoryFileTests
    {
        public static IEnumerable<object[]> Sizes =>
            from object[] kind in CryptomatorTestVault.Kinds
            from int size in new[] { 1001, 5000 }
            select new object[] { kind[0], size };

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        [DynamicData(nameof(Sizes))]
        public async Task DirFile_LargerThanCryptofsReads_IsADamagedDirectoryEverywhere(EnumStorageType type, int size)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            (string folder, _) = await vault.CreateDirectoryFoldersAsync("/a");
            await vault.WriteAsync("/a/f");
            await vault.Manager.CreateDirectoryAsync("/keep");
            string dirFile = $"{folder}/{CryptomatorFolderFiles.Directory}";
            byte[] id = await StorageFileContent.ReadAsync(vault.Stored, dirFile);
            await StorageFileContent.WriteAsync(vault.Stored, dirFile, [.. id, .. Encoding.ASCII.GetBytes(new string(' ', size - id.Length))]);
            string[] stored = await vault.StoredAsync();

            CollectionAssert.AreEqual(new[] { "/keep/" }, await vault.TreeAsync());
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/a"));
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.DeleteDirectoryAsync("/a"));
            await Assert.ThrowsExceptionAsync<DirectoryNotFoundException>(() => vault.Manager.EncryptingStorage.ReadDirAsync("/a"));
            CollectionAssert.AreEqual(stored, await vault.StoredAsync(), "nothing of the damaged directory is touched");
        }

        /// <summary>A storage error while a directory with a long name is looked at is thrown, as for a short name; it never hides the directory.</summary>
        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Listing_StorageFailsOnALongNamedDirectory_Throws(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/" + CryptomatorTree.LongName);

            vault.FailOn((name, _) => name == nameof(IStorage.TryGetFileInfoAsync));
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.ListDirectoryAsync("/"));
            vault.StopFailing();

            CollectionAssert.AreEqual(new[] { $"/{CryptomatorTree.LongName}/" }, await vault.TreeAsync());
        }

        /// <summary>A storage error while the name.c9s of a long name is read is thrown too; it never hides the entry.</summary>
        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Listing_StorageFailsOnTheNameFileOfALongName_Throws(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteLongAsync("/" + CryptomatorTree.LongName);

            vault.FailOn((name, _) => name == nameof(IStorage.ReadAsync));
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.ListDirectoryAsync("/"));
            vault.StopFailing();

            CollectionAssert.AreEqual(new[] { $"/{CryptomatorTree.LongName}=0102030405" }, await vault.TreeAsync());
        }

        /// <summary>
        /// SSH.NET's errors are no <see cref="IOException"/>: a connection that drops while a name.c9s is read fails the
        /// listing all the same, and never hides the entry.
        /// </summary>
        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Listing_ConnectionDropsOnTheNameFileOfALongName_Throws(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteLongAsync("/" + CryptomatorTree.LongName);

            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.ReadAsync))
                {
                    throw new Renci.SshNet.Common.SshConnectionException("dropped");
                }
            };
            await Assert.ThrowsExceptionAsync<Renci.SshNet.Common.SshConnectionException>(() => vault.Manager.ListDirectoryAsync("/"));
            vault.StopFailing();

            CollectionAssert.AreEqual(new[] { $"/{CryptomatorTree.LongName}=0102030405" }, await vault.TreeAsync());
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Directory_WhoseContentDirectoryIsMissing_IsLeftOutOfTheListing(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            (_, string content) = await vault.CreateDirectoryFoldersAsync("/a");
            await vault.Manager.CreateDirectoryAsync("/keep");
            await vault.Stored.DeleteAsync($"{content}/{CryptomatorFolderFiles.DirectoryIdBackup}");
            await vault.Stored.DeleteDirectoryAsync(content);

            CollectionAssert.AreEqual(new[] { "/keep/" }, await vault.TreeAsync());
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/a"));
        }
    }
}
