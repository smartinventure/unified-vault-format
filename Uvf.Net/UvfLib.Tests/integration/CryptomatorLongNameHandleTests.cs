using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A file whose encrypted name is shortened, opened through a handle as FUSE, WinFsp and SMB front ends do: it is a
    /// &lt;hash&gt;.c9s folder with contents.c9r and name.c9s, as Cryptomator writes it, whichever way it is created or
    /// opened.
    /// </summary>
    [TestClass]
    public class CryptomatorLongNameHandleTests
    {
        private static readonly string LongPath = "/" + CryptomatorTree.LongName;

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task OpenToCreate_LongName_IsStoredAsCryptomatorWritesIt(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);

            await vault.WriteAsync(LongPath);

            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
            Assert.AreEqual(1, (await vault.StoredAsync()).Count(path => path.EndsWith(".c9s/contents.c9r", StringComparison.Ordinal)));
            CollectionAssert.AreEqual(new[] { LongPath + "=0102030405" }, await vault.TreeAsync());
            CollectionAssert.AreEqual(CryptomatorTestVault.Content, await vault.ReadHandleAsync(LongPath));
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Open_LongNameWrittenByAStream_ReadsAndWritesThroughAHandle(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteLongAsync(LongPath);

            CollectionAssert.AreEqual(CryptomatorTestVault.Content, await vault.ReadHandleAsync(LongPath));
            IntPtr handle = await vault.Storage.OpenAsync(LongPath, OpenFlags.ReadWrite);
            await WriteAsync(vault, handle, 1, [7, 7]);
            await vault.Storage.CloseAsync(LongPath, handle);

            CollectionAssert.AreEqual(new[] { LongPath + "=0107070405" }, await vault.TreeAsync());
            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task OpenToTruncate_LongName_ReplacesTheContent(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteLongAsync(LongPath, [9, 9, 9, 9, 9, 9, 9, 9, 9]);

            await vault.WriteAsync(LongPath, [3]);

            CollectionAssert.AreEqual(new[] { LongPath + "=03" }, await vault.TreeAsync());
            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task SetLength_LongName_CutsTheFile(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteAsync(LongPath);

            await using (Stream stream = await vault.Manager.OpenWriteAsync(LongPath, requestRandomWrite: true))
            {
                stream.SetLength(2);
            }

            CollectionAssert.AreEqual(new[] { LongPath + "=0102" }, await vault.TreeAsync());
            Assert.AreEqual(2, (await vault.Storage.GetFileInfoAsync(LongPath)).Size);
            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task CreateNew_LongNameThatExists_IsRefused(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteAsync(LongPath);

            await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Storage.OpenAsync(LongPath, OpenFlags.Create | OpenFlags.Exclusive | OpenFlags.ReadWrite));

            CollectionAssert.AreEqual(new[] { LongPath + "=0102030405" }, await vault.TreeAsync());
        }

        /// <summary>As Cryptomator: the times of a file with a shortened name are those of its contents.c9r, also in a listing.</summary>
        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task SetTimes_LongName_ListingAndFileInfoAgree(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteLongAsync(LongPath);
            var time = new DateTime(2020, 5, 4, 3, 2, 0, DateTimeKind.Utc);

            await vault.Storage.SetTimesAsync(LongPath, time, time);

            Assert.AreEqual(time, (await vault.Storage.GetFileInfoAsync(LongPath)).LastModified.ToUniversalTime());
            FileObject listed = (await vault.Manager.ListDirectoryAsync("/")).Single();
            Assert.AreEqual(time, listed.LastModified.ToUniversalTime(), "the listing");
        }

        private static async Task WriteAsync(CryptomatorTestVault vault, IntPtr handle, long offset, byte[] data)
        {
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                await vault.Storage.WriteAsync(LongPath, handle, offset, data.Length, pin.AddrOfPinnedObject());
            }
            finally
            {
                pin.Free();
            }
        }
    }
}
