using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>The exists checks of a Cryptomator vault answer "no" only when there is no such entry, never after an error.</summary>
    [TestClass]
    public class CryptomatorExistsTests
    {
        public static IEnumerable<object[]> Cases()
        {
            foreach (object[] kind in CryptomatorTestVault.Kinds)
            {
                foreach (string check in new[] { "file", "directory", "info" })
                {
                    foreach (string path in new[] { "/a/b/f", "/a/b" })
                    {
                        yield return [kind[0], check, path];
                    }
                }
            }
        }

        [DataTestMethod]
        [DynamicData(nameof(Cases), DynamicDataSourceType.Method)]
        public async Task Exists_AnyStorageCallFails_Throws(EnumStorageType type, string check, string path)
        {
            await using CryptomatorTestVault vault = await CreateAsync(type);
            bool expected = await CheckAsync(vault, check, path);
            int calls = 0;
            vault.Recorder.BeforeCall = _ => calls++;
            await CheckAsync(vault, check, path);
            Assert.IsTrue(calls > 1, "the check must ask the storage");

            for (int failing = 1; failing <= calls; failing++)
            {
                vault.FailOn((_, call) => call == failing);
                await Assert.ThrowsExceptionAsync<IOException>(() => CheckAsync(vault, check, path), $"call {failing} of {calls}");
                vault.StopFailing();
            }

            Assert.AreEqual(expected, await CheckAsync(vault, check, path));
        }

        /// <summary>A storage may throw an <see cref="ArgumentException"/>; that is an error too, never an answer.</summary>
        [DataTestMethod]
        [DynamicData(nameof(Cases), DynamicDataSourceType.Method)]
        public async Task Exists_StorageThrowsArgumentException_Throws(EnumStorageType type, string check, string path)
        {
            await using CryptomatorTestVault vault = await CreateAsync(type);
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.ReadAsync))
                {
                    throw new ArgumentException("storage error");
                }
            };

            Exception? thrown = null;
            try
            {
                await CheckAsync(vault, check, path);
            }
            catch (Exception ex)
            {
                thrown = ex;
            }

            Assert.IsNotNull(thrown, "the check must not answer");
        }

        /// <summary>A dir.c9r that holds no usable ID makes a directory that cannot be entered, as before.</summary>
        [DataTestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task DirectoryExists_DirFileWithoutAnId_AnswersNo(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            (string folder, _) = await vault.CreateDirectoryFoldersAsync("/a");
            foreach (string content in new[] { "   ", "\0\0", "not a uuid at all" })
            {
                await UvfLib.Master.Common.StorageFileContent.WriteAsync(vault.Stored, folder + "/dir.c9r", System.Text.Encoding.UTF8.GetBytes(content));

                Assert.IsFalse(await vault.Storage.DirectoryExistsAsync("/a"), content);
                Assert.IsFalse(await vault.Storage.FileExistsAsync("/a/f"), content);
            }
        }

        [DataTestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task Exists_NothingThere_AnswersNo(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateAsync(type);

            foreach (string path in new[] { "/a/x", "/a/x/y", "/a/b/f/y", "/x/y/z" })
            {
                Assert.IsFalse(await vault.Storage.FileExistsAsync(path), path);
                Assert.IsFalse(await vault.Storage.DirectoryExistsAsync(path), path);
                Assert.IsNull(await vault.Storage.TryGetFileInfoAsync(path), path);
            }

            Assert.IsTrue(await vault.Storage.FileExistsAsync("/a/b/f"));
            Assert.IsFalse(await vault.Storage.DirectoryExistsAsync("/a/b/f"));
            Assert.IsTrue(await vault.Storage.DirectoryExistsAsync("/a/b"));
            Assert.IsFalse(await vault.Storage.FileExistsAsync("/a/b"));
        }

        [DataTestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task DirectoryExists_ContentDirectoryMissing_AnswersNo(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string content = await vault.CreateDirectoryAsync("/a");
            await vault.Stored.DeleteAsync(content + "/dirid.c9r");
            await vault.Stored.DeleteDirectoryAsync(content);

            Assert.IsFalse(await vault.Storage.DirectoryExistsAsync("/a"));
            Assert.IsFalse(await vault.Storage.FileExistsAsync("/a"));
        }

        private static async Task<CryptomatorTestVault> CreateAsync(EnumStorageType type)
        {
            CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/a");
            await vault.Manager.CreateDirectoryAsync("/a/b");
            await vault.WriteAsync("/a/b/f");
            return vault;
        }

        private static async Task<bool> CheckAsync(CryptomatorTestVault vault, string check, string path) => check switch
        {
            "file" => await vault.Storage.FileExistsAsync(path),
            "directory" => await vault.Storage.DirectoryExistsAsync(path),
            _ => await vault.Storage.TryGetFileInfoAsync(path) is not null,
        };
    }
}
