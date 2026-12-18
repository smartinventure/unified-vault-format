using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>Setting the times of entries in a Cryptomator vault.</summary>
    [TestClass]
    public class CryptomatorTimesTests
    {
        [DataTestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task SetTimes_FileAndDirectory_ChangesWhatTheVaultReports(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/a");
            await vault.Manager.CreateDirectoryAsync("/a/b");
            await vault.WriteAsync("/a/b/keep");
            var time = new DateTime(2020, 5, 4, 3, 2, 0, DateTimeKind.Utc);

            await vault.Storage.SetTimesAsync("/a/b/keep", time, time);
            await vault.Storage.SetTimesAsync("/a/b", time, time);

            Assert.AreEqual(time, (await vault.Storage.GetFileInfoAsync("/a/b/keep")).LastModified.ToUniversalTime());
            Assert.AreEqual(time, (await vault.Storage.ReadDirAsync("/a")).Single().LastModified.ToUniversalTime());
            await Assert.ThrowsExceptionAsync<FileNotFoundException>(() => vault.Storage.SetTimesAsync("/a/missing", time, time));
        }
    }
}
