using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>titan_vault_set_times and titan_vault_get_entry_info.</summary>
    [TestClass]
    public class AbiTimesTests : AbiEntryVaultFolder
    {
        private const string FilePath = "/folder/file";
        private const string FolderPath = "/folder";

        /// <summary>2019-07-14 15:16:17.1234567 UTC, in the unit of the ABI.</summary>
        private static readonly long Time = new DateTime(2019, 7, 14, 15, 16, 17, DateTimeKind.Utc).AddTicks(1234567).Ticks - DateTime.UnixEpoch.Ticks;

        /// <summary>1961-04-12, before the Unix epoch.</summary>
        private static readonly long OldTime = new DateTime(1961, 4, 12, 6, 7, 0, DateTimeKind.Utc).Ticks - DateTime.UnixEpoch.Ticks;

        private static readonly byte[] Content = "content"u8.ToArray();

        private static readonly string LongName = "/" + new string('n', 200);

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void SetTimes_File_InfoGivesTheSameTimeAndTheSize(TestVaultFormat format)
            => WithEntries(format, vault =>
            {
                foreach (long time in new[] { Time, OldTime })
                {
                    Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiTimes.Set(vault, FilePath, time, time));
                    Assert.AreEqual((TITAN_VAULT_SUCCESS, 7L, time, 0), AbiTimes.Info(vault, FilePath));
                }
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void SetTimes_Folder_InfoGivesTheSameTime(TestVaultFormat format)
            => WithEntries(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiTimes.Set(vault, FolderPath, Time, Time));
                Assert.AreEqual((TITAN_VAULT_SUCCESS, 0L, Time, 1), AbiTimes.Info(vault, FolderPath));
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void SetTimes_LongNames_InfoGivesTheSameTime(TestVaultFormat format)
            => WithEntries(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, LongName));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteFile(vault, LongName + LongName, Content));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiTimes.Set(vault, LongName + LongName, Time, Time));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiTimes.Set(vault, LongName, Time, Time));
                Assert.AreEqual((TITAN_VAULT_SUCCESS, 7L, Time, 0), AbiTimes.Info(vault, LongName + LongName));
                Assert.AreEqual((TITAN_VAULT_SUCCESS, 0L, Time, 1), AbiTimes.Info(vault, LongName));
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void Info_NewFolder_HasTheTimeOfNow(TestVaultFormat format)
            => WithEntries(format, vault =>
            {
                long modified = AbiTimes.Info(vault, FolderPath).Modified;
                TimeSpan age = DateTime.UtcNow - DateTime.UnixEpoch.AddTicks(modified);
                Assert.IsTrue(age.Duration() < TimeSpan.FromMinutes(5), age.ToString());
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void SetTimes_FileOpenForWritingAndFlushed_ClosingKeepsTheTime(TestVaultFormat format)
            => WithEntries(format, vault =>
            {
                IntPtr stream = AbiEntryCalls.OpenStreamWithFlags(vault, FilePath, TITAN_VAULT_O_RDWR);
                Assert.AreNotEqual(IntPtr.Zero, stream);
                Assert.AreEqual(3, AbiTimes.WriteAndFlush(stream, [1, 2, 3]));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiTimes.Set(vault, FilePath, Time, Time));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CloseStream(stream));
                Assert.AreEqual(Time, AbiTimes.Info(vault, FilePath).Modified);
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void TimesCalls_Missing_AreNotFound(TestVaultFormat format)
            => WithEntries(format, vault =>
            {
                foreach (string path in new[] { "/missing", "/missing-folder/file" })
                {
                    Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, AbiTimes.Set(vault, path, Time, Time));
                    Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, AbiTimes.Info(vault, path).Code);
                }
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void SetTimes_ImpossibleTime_IsRefusedAndChangesNothing(TestVaultFormat format)
            => WithEntries(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiTimes.Set(vault, FilePath, Time, Time));
                Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, AbiTimes.Set(vault, FilePath, Time, long.MaxValue));
                Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, AbiTimes.Set(vault, FilePath, long.MinValue, Time));
                Assert.AreEqual(Time, AbiTimes.Info(vault, FilePath).Modified);
            });

        private void WithEntries(TestVaultFormat format, Action<IntPtr> test)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, FolderPath));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteFile(vault, FilePath, Content));
                test(vault);
            });
    }
}
