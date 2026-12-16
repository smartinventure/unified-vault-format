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
            IntPtr handle = Register("_streamHandles", stream);

            Assert.AreEqual(expectedSign, Math.Sign(CloseStream(handle)));

            Assert.IsTrue(CloseStream(handle) < 0, "the handle is still known");
        }

        [TestMethod]
        public async Task CloseVaultExport_OpenFileCannotBeWritten_ReturnsAnErrorAndFreesTheHandle()
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await OpenWithUnsavedDataAsync(vault, asStream: false);
            FailWrites(vault);
            IntPtr handle = Register("_vaultHandles", vault.Manager);

            Assert.IsTrue(CallExport(nameof(TitanVaultExports.CloseVault), handle) < 0);

            Assert.IsTrue(CallExport(nameof(TitanVaultExports.CloseVault), handle) < 0, "the handle is still known");
        }

        [DataTestMethod]
        [DataRow(false, "close failed")]
        [DataRow(true, "No space left on device")]
        public async Task DisposeTwice_ClosingTheHandleFails_ReportsTheMostImportantErrorOnce(bool flushFails, string expected)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync(FilePath, Data(100));
            Stream stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true);
            stream.Write(Data(10));
            FailClose(vault, flushFails);

            IOException error = Assert.ThrowsException<IOException>(stream.Dispose);
            stream.Dispose();

            Assert.AreEqual(expected, error.Message);
        }

        [TestMethod]
        public async Task CloseHandle_FlushAndCloseFail_ReportsTheFlushError()
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            OpenVaultFile file = await OpenWithUnsavedDataAsync(vault, asStream: false);
            FailClose(vault, flushFails: true);

            IOException error = await Assert.ThrowsExceptionAsync<IOException>(file.CloseAsync);

            Assert.AreEqual("No space left on device", error.Message);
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

        private static void FailClose(RecordedVault vault, bool flushFails) => vault.Recorder.BeforeCall = name =>
        {
            if (name == nameof(IStorage.CloseAsync))
            {
                throw new IOException("close failed");
            }

            if (flushFails && name == nameof(IStorage.WriteAsync))
            {
                throw new IOException("No space left on device");
            }
        };

        private static IntPtr Register<T>(string field, T target) where T : notnull
        {
            object handles = typeof(TitanVaultExports).GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            IntPtr handle = new(target.GetHashCode());
            Assert.IsTrue(((ConcurrentDictionary<IntPtr, T>)handles).TryAdd(handle, target));
            return handle;
        }

        /// <summary>Calls the export as native code does.</summary>
        private static int CallExport(string name, IntPtr handle)
        {
            IntPtr export = typeof(TitanVaultExports).GetMethod(name)!.MethodHandle.GetFunctionPointer();
            return Marshal.GetDelegateForFunctionPointer<HandleFunction>(export)(handle);
        }

        private static int CloseStream(IntPtr handle) => CallExport(nameof(TitanVaultExports.CloseStream), handle);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int HandleFunction(IntPtr handle);
    }
}
