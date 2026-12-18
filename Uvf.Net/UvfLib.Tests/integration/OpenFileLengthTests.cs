using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// One handle of a UVF file changes its length, then another one writes that had the file open all the time, on a
    /// storage that knows lengths only by path.
    /// </summary>
    [TestClass]
    public class OpenFileLengthTests
    {
        private const string FilePath = "/f";

        [DataTestMethod]
        [DataRow(false, 1)]
        [DataRow(true, 1)]
        [DataRow(false, 2)]
        [DataRow(true, 2)]
        public async Task Write_OtherHandleHasShrunkTheFile_FileIsComplete(bool asStream, int blocks)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] content = Data(5 * Block);
            await vault.Manager.WriteAllBytesAsync(FilePath, content);
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);
            await file.WriteAsync(4 * Block + 5, content[(4 * Block + 5)..(4 * Block + 15)]);
            await file.FlushAsync();

            await using (Stream other = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                other.SetLength(100);
            }

            await file.WriteAsync(0, content[..(blocks * Block)]);
            await file.CloseAsync();

            CollectionAssert.AreEqual(content[..(blocks * Block)], await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(false, 100)]
        [DataRow(true, 100)]
        [DataRow(false, Block)]
        [DataRow(true, Block)]
        public async Task Write_FailsOnceAfterAnotherHandleAppended_KeepsItsData(bool asStream, int initialLength)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] content = Data(initialLength + 100_000);
            await vault.Manager.WriteAllBytesAsync(FilePath, content[..initialLength]);
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);
            await file.WriteAsync(0, content[..10]);
            await file.FlushAsync();
            await AppendWithOtherHandleAsync(vault, content, initialLength);

            await file.WriteAsync(0, content[..10]);
            bool hasFailed = false;
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.WriteAsync) && !hasFailed)
                {
                    hasFailed = true;
                    throw new IOException("No space left on device");
                }
            };
            await Assert.ThrowsExceptionAsync<IOException>(file.FlushAsync);
            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(FilePath), "right after the failure");
            await file.CloseAsync();

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [TestMethod]
        public async Task OpenRead_OtherHandleHasWritten_TrustsItMoreThanTheStorage()
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] content = Data(2 * Block);
            OpenVaultFile writer = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream: false);
            await writer.WriteAsync(0, content);
            await writer.FlushAsync();
            vault.Recorder.ClearCalls();

            byte[] read = await vault.Manager.ReadAllBytesAsync(FilePath);

            CollectionAssert.AreEqual(content, read);
            CollectionAssert.DoesNotContain(vault.Recorder.Calls, nameof(IStorage.GetFileInfoAsync));
            await writer.CloseAsync();
        }

        private static async Task AppendWithOtherHandleAsync(RecordedVault vault, byte[] content, int currentLength)
        {
            OpenVaultFile other = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream: false);
            await other.WriteAsync(currentLength, content[currentLength..]);
            await other.CloseAsync();
        }
    }
}
