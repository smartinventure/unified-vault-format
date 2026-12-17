using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Exports;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A file whose header or content fails authentication is TITAN_VAULT_ERROR_VAULT_CORRUPTED, in both formats; an error
    /// of the storage is not.
    /// </summary>
    [TestClass]
    public class AbiDamagedFileTests : AbiEntryVaultFolder
    {
        private const string File = "/file";

        /// <summary>Several blocks in both formats, so that a byte in the middle is in a block of content.</summary>
        private const int Size = 100 * 1024;

        /// <summary>Shorter than the header of both formats.</summary>
        private const long Truncated = 10;

        private const long InContent = Size / 2;

        /// <summary>
        /// Places in the header of both formats: in UVF the signature, the seed ID and the encrypted part; in Cryptomator the
        /// nonce and the encrypted part.
        /// </summary>
        public static IEnumerable<object[]> HeaderCases()
        {
            foreach (object[] format in Formats)
            {
                foreach (long offset in new long[] { 0, 5, 20 })
                {
                    yield return [format[0], offset];
                }
            }
        }

        [DataTestMethod]
        [DynamicData(nameof(HeaderCases), DynamicDataSourceType.Method)]
        public void DamagedHeader_EveryReadingExport_IsCorrupted(TestVaultFormat format, long offset)
            => WithDamagedFile(format, stored => Damage(stored, offset), vault =>
            {
                AssertCorrupted(AbiEntryCalls.OpenRead(vault, File), "open_read_stream");
                AssertCorrupted(AbiEntryCalls.OpenWithFlags(vault, File, TITAN_VAULT_O_RDWR), "open_stream_with_flags");
                AssertCorrupted(AbiEntryCalls.ReadToEnd(vault, File), "stream_read");
                AssertCorrupted(AbiEntryCalls.ReadFile(vault, File), "read_file");
                AssertCorrupted(AbiEntryCalls.ReadAllText(vault, File), "read_all_text");
                AssertCorrupted(AbiEntryCalls.AppendAllText(vault, File, "more"), "append_all_text");
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void DamagedContent_ReadingIt_IsCorrupted(TestVaultFormat format)
            => WithDamagedFile(format, stored => Damage(stored, InContent), vault =>
            {
                AssertCorrupted(AbiEntryCalls.ReadToEnd(vault, File), "stream_read");
                AssertCorrupted(AbiEntryCalls.ReadFile(vault, File), "read_file");
                AssertCorrupted(AbiEntryCalls.ReadAllText(vault, File), "read_all_text");
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void ShorterThanItsHeader_Opening_IsCorrupted(TestVaultFormat format)
            => WithDamagedFile(format, stored => Truncate(stored, Truncated), vault =>
            {
                AssertCorrupted(AbiEntryCalls.OpenRead(vault, File), "open_read_stream");
                AssertCorrupted(AbiEntryCalls.ReadFile(vault, File), "read_file");
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public async Task StorageFailsWhileReading_IsNotCorrupted(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.WriteAllBytesAsync(File, new byte[Size]);
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.ReadAsync))
                {
                    throw new IOException("storage error");
                }
            };

            Exception? failure = null;
            try
            {
                await vault.Manager.ReadAllBytesAsync(File);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            Assert.IsNotNull(failure, "the read must fail");
            Assert.AreEqual(TITAN_VAULT_ERROR_INTERNAL, AbiErrorCodes.Of(failure), failure.ToString());
        }

        private void WithDamagedFile(TestVaultFormat format, Action<string> damage, Action<IntPtr> test)
            => WithVault(format, vault =>
            {
                var content = new byte[Size];
                new Random(1).NextBytes(content);
                damage(WriteFileAndFindIt(vault, File, content));
                test(vault);
            });

        private static void AssertCorrupted(int code, string export)
        {
            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_CORRUPTED, code, $"{export}: code {code}, last error code {AbiCalls.LastErrorCode()}");
            Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_CORRUPTED, AbiCalls.LastErrorCode(), $"{export}: the last error code");
        }
    }
}
