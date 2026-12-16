using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Exports;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>Who learns that the data a file still held in memory could not be written when it was closed.</summary>
    [TestClass]
    public class CloseErrorTests
    {
        private const string FilePath = "/f";

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf, false, true)]
        [DataRow(TestVaultFormat.Uvf, true, true)]
        [DataRow(TestVaultFormat.Cryptomator, false, false)]
        [DataRow(TestVaultFormat.Cryptomator, true, false)]
        public async Task Close_LastFlushFails_IsReportedForUvfOnlyAndClosesTheHandle(TestVaultFormat format, bool asStream, bool isReported)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            OpenVaultFile file = await OpenWithUnsavedDataAsync(vault, asStream);
            FailWrites(vault);
            vault.Recorder.ClearCalls();

            if (isReported)
            {
                await Assert.ThrowsExceptionAsync<IOException>(file.CloseAsync);
            }
            else
            {
                await file.CloseAsync();
            }

            CollectionAssert.Contains(vault.Recorder.Calls, nameof(IStorage.CloseAsync));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf, -1)]
        [DataRow(TestVaultFormat.Cryptomator, 0)]
        public async Task CloseStreamExport_LastFlushFails_ReturnsAnErrorForUvfAndFreesTheHandle(TestVaultFormat format, int expectedSign)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.WriteAllBytesAsync(FilePath, Data(100));
            Stream stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true);
            stream.Write(Data(10));
            FailWrites(vault);
            IntPtr handle = RegisterStream(stream);

            Assert.AreEqual(expectedSign, Math.Sign(CloseStream(handle)));

            Assert.IsTrue(CloseStream(handle) < 0, "the handle is still known");
        }

        [TestMethod]
        public async Task CloseAllHandles_OneCannotBeWritten_SavesTheOthersAndReportsIt()
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await OpenWithUnsavedDataAsync(vault, asStream: false);
            OpenVaultFile other = await OpenVaultFile.OpenAsync(vault.Manager, "/other", asStream: false);
            await other.WriteAsync(5, Data(10));
            int failuresLeft = 2; // the write and the repair of the first handle that is closed
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.WriteAsync) && failuresLeft-- > 0)
                {
                    throw new IOException("No space left on device");
                }
            };

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.EncryptingStorage.CloseAllHandlesAsync());

            CollectionAssert.Contains(vault.Recorder.Calls, nameof(IStorage.CloseAllHandlesAsync));
            Assert.AreEqual(15, (await vault.Manager.ReadAllBytesAsync("/other")).Length);
        }

        private static async Task<OpenVaultFile> OpenWithUnsavedDataAsync(RecordedVault vault, bool asStream)
        {
            await vault.Manager.WriteAllBytesAsync(FilePath, Data(100));
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);
            await file.WriteAsync(0, Data(10));
            return file;
        }

        private static void FailWrites(RecordedVault vault) => vault.Recorder.BeforeCall = name =>
        {
            if (name == nameof(IStorage.WriteAsync))
            {
                throw new IOException("No space left on device");
            }
        };

        private static IntPtr RegisterStream(Stream stream)
        {
            FieldInfo field = typeof(TitanVaultExports).GetField("_streamHandles", BindingFlags.NonPublic | BindingFlags.Static)!;
            IntPtr handle = new(stream.GetHashCode());
            Assert.IsTrue(((ConcurrentDictionary<IntPtr, Stream>)field.GetValue(null)!).TryAdd(handle, stream));
            return handle;
        }

        /// <summary>Calls the export as native code does.</summary>
        private static int CloseStream(IntPtr handle)
        {
            IntPtr export = typeof(TitanVaultExports).GetMethod(nameof(TitanVaultExports.CloseStream))!.MethodHandle.GetFunctionPointer();
            return Marshal.GetDelegateForFunctionPointer<CloseStreamFunction>(export)(handle);
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int CloseStreamFunction(IntPtr streamHandle);
    }
}
