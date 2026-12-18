using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using StorageLib.Connectors;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The recovery key must bring a vault back when the password is gone or vault.uvf is lost,
    /// with every existing file readable under the new password.
    /// </summary>
    [TestClass]
    public class VaultRecoveryTests
    {
        private const string Password = "original-pass-123";
        private const string NewPassword = "brand-new-pass-456";

        [TestMethod]
        public async Task RecoverUvfVaultAsync_VaultFileDeleted_OpensWithNewPasswordAndReadsFiles()
        {
            using var storage = await CreateMemoryStorageAsync();
            using (VaultManager vault = await VaultManager.CreateUvfVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot))
            {
                await WriteAllAsync(vault.EncryptingStorage, "/report.txt", "quarterly numbers");
            }

            string recoveryKey = await VaultManager.CreateUvfRecoveryKeyAsync(storage, VaultManager.StorageRoot, Password.ToCharArray());
            await storage.DeleteAsync("/" + VaultManager.UvfVaultFileName);

            await VaultManager.RecoverUvfVaultAsync(storage, VaultManager.StorageRoot, recoveryKey, NewPassword.ToCharArray());

            using VaultManager recovered = await VaultManager.LoadUvfVaultAsync(storage, NewPassword.ToCharArray(), VaultManager.StorageRoot);
            Assert.AreEqual("quarterly numbers", await ReadAllAsync(recovered.EncryptingStorage, "/report.txt"));        }

        [TestMethod]
        public async Task RecoverUvfVaultAsync_AfterKeyRotation_ReadsFilesOfEverySeedAndWritesWithLatest()
        {
            string vaultDirectory = Path.Combine(Path.GetTempPath(), $"uvf-recovery-{Guid.NewGuid():N}");
            try
            {
                using (VaultManager vault = await VaultManager.CreateUvfVaultAsync(vaultDirectory, Password.ToCharArray()))
                {
                    await WriteAllAsync(vault.EncryptingStorage, "/before.txt", "written with the first seed");
                }

                await VaultManager.RotateVaultKeysAsync(vaultDirectory, Password.ToCharArray());
                using (VaultManager vault = await VaultManager.LoadUvfVaultAsync(vaultDirectory, Password.ToCharArray()))
                {
                    await WriteAllAsync(vault.EncryptingStorage, "/after.txt", "written with the second seed");
                }

                string recoveryKey;
                using (VaultManager vault = await VaultManager.LoadUvfVaultAsync(vaultDirectory, Password.ToCharArray()))
                {
                    recoveryKey = await vault.CreateRecoveryKeyAsync(Password.ToCharArray());
                }

                await File.WriteAllTextAsync(Path.Combine(vaultDirectory, VaultManager.UvfVaultFileName), "damaged");
                IStorage storage = await StorageFactory.CreateInitializedLocalStorageAsync(vaultDirectory);
                try
                {
                    await VaultManager.RecoverUvfVaultAsync(storage, VaultManager.StorageRoot, recoveryKey, NewPassword.ToCharArray());
                }
                finally
                {
                    (storage as IDisposable)?.Dispose();
                }

                using VaultManager recovered = await VaultManager.LoadUvfVaultAsync(vaultDirectory, NewPassword.ToCharArray());
                Assert.AreEqual("written with the first seed", await ReadAllAsync(recovered.EncryptingStorage, "/before.txt"));
                Assert.AreEqual("written with the second seed", await ReadAllAsync(recovered.EncryptingStorage, "/after.txt"));
                var names = (await recovered.EncryptingStorage.ReadDirAsync("/")).Select(e => Path.GetFileName(e.Filename)).ToList();
                CollectionAssert.IsSubsetOf(new[] { "before.txt", "after.txt" }, names);
                await WriteAllAsync(recovered.EncryptingStorage, "/new.txt", "written after recovery");
                Assert.AreEqual("written after recovery", await ReadAllAsync(recovered.EncryptingStorage, "/new.txt"));
                Assert.AreEqual(1, Directory.GetFiles(vaultDirectory, VaultManager.UvfVaultFileName + ".*.bak").Length, "The damaged vault.uvf is kept as a backup.");
            }
            finally
            {
                try { Directory.Delete(vaultDirectory, recursive: true); } catch (IOException) { /* best effort */ }
            }
        }

        [TestMethod]
        public async Task RecoverUvfVaultAsync_KeyOfAnotherVault_ThrowsAndLeavesVaultFileAlone()
        {
            using var storage = await CreateMemoryStorageAsync();
            using var otherStorage = await CreateMemoryStorageAsync();
            using (await VaultManager.CreateUvfVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot)) { }
            using (await VaultManager.CreateUvfVaultAsync(otherStorage, Password.ToCharArray(), VaultManager.StorageRoot)) { }
            string otherKey = await VaultManager.CreateUvfRecoveryKeyAsync(otherStorage, VaultManager.StorageRoot, Password.ToCharArray());

            await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                () => VaultManager.RecoverUvfVaultAsync(storage, VaultManager.StorageRoot, otherKey, NewPassword.ToCharArray()));

            using VaultManager stillOriginal = await VaultManager.LoadUvfVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot);
            Assert.IsNotNull(stillOriginal.EncryptingStorage);
        }

        [TestMethod]
        public async Task RecoverCryptomatorVaultAsync_MasterkeyFileDeleted_OpensWithNewPasswordAndReadsFiles()
        {
            using var storage = await CreateMemoryStorageAsync();
            string recoveryKey;
            using (VaultManager vault = await VaultManager.CreateCryptomatorVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot))
            {
                await WriteAllAsync(vault.EncryptingStorage, "/report.txt", "quarterly numbers");
                recoveryKey = await vault.CreateRecoveryKeyAsync(Password.ToCharArray());
            }

            await storage.DeleteAsync("/" + VaultManager.CryptomatorMasterkeyFileName);
            await VaultManager.RecoverCryptomatorVaultAsync(storage, VaultManager.StorageRoot, recoveryKey, NewPassword.ToCharArray());

            Assert.AreEqual(UvfLib.Core.Recovery.CryptomatorRecoveryKey.WordCount, recoveryKey.Split(' ').Length);
            using VaultManager recovered = await VaultManager.LoadCryptomatorVaultAsync(storage, NewPassword.ToCharArray(), VaultManager.StorageRoot);
            Assert.AreEqual("quarterly numbers", await ReadAllAsync(recovered.EncryptingStorage, "/report.txt"));
        }

        [TestMethod]
        public async Task RecoverCryptomatorVaultAsync_ForgottenPassword_KeepsOldKeyFileAsBackup()
        {
            using var storage = await CreateMemoryStorageAsync();
            using (await VaultManager.CreateCryptomatorVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot)) { }
            string recoveryKey = await VaultManager.CreateRecoveryKeyAsync(storage, VaultManager.StorageRoot, Password.ToCharArray());

            await VaultManager.RecoverCryptomatorVaultAsync(storage, VaultManager.StorageRoot, recoveryKey, NewPassword.ToCharArray());

            await Assert.ThrowsExceptionAsync<UvfLib.Core.Api.InvalidCredentialException>(
                () => VaultManager.LoadCryptomatorVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot));
            using (await VaultManager.LoadCryptomatorVaultAsync(storage, NewPassword.ToCharArray(), VaultManager.StorageRoot)) { }
            var names = (await storage.ReadDirAsync("/")).Select(e => Path.GetFileName(e.Filename)).ToList();
            Assert.AreEqual(1, names.Count(name => name.StartsWith(VaultManager.CryptomatorMasterkeyFileName + ".", StringComparison.Ordinal) && name.EndsWith(".bak", StringComparison.Ordinal)));
        }

        [TestMethod]
        public async Task RecoverCryptomatorVaultAsync_KeyOfAnotherVault_ThrowsAndLeavesMasterkeyAlone()
        {
            using var storage = await CreateMemoryStorageAsync();
            using var otherStorage = await CreateMemoryStorageAsync();
            using (await VaultManager.CreateCryptomatorVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot)) { }
            using (await VaultManager.CreateCryptomatorVaultAsync(otherStorage, Password.ToCharArray(), VaultManager.StorageRoot)) { }
            string otherKey = await VaultManager.CreateCryptomatorRecoveryKeyAsync(otherStorage, VaultManager.StorageRoot, Password.ToCharArray());

            await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                () => VaultManager.RecoverCryptomatorVaultAsync(storage, VaultManager.StorageRoot, otherKey, NewPassword.ToCharArray()));

            using VaultManager stillOriginal = await VaultManager.LoadCryptomatorVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot);
            Assert.IsNotNull(stillOriginal.EncryptingStorage);
        }

        [TestMethod]
        public async Task CreateRecoveryKeyAsync_WrongPassword_ThrowsForBothFormats()
        {
            using var uvfStorage = await CreateMemoryStorageAsync();
            using var cryptomatorStorage = await CreateMemoryStorageAsync();
            using (await VaultManager.CreateUvfVaultAsync(uvfStorage, Password.ToCharArray(), VaultManager.StorageRoot)) { }
            using (await VaultManager.CreateCryptomatorVaultAsync(cryptomatorStorage, Password.ToCharArray(), VaultManager.StorageRoot)) { }

            await Assert.ThrowsExceptionAsync<UvfLib.Core.Api.InvalidCredentialException>(
                () => VaultManager.CreateRecoveryKeyAsync(uvfStorage, VaultManager.StorageRoot, NewPassword.ToCharArray()));
            await Assert.ThrowsExceptionAsync<UvfLib.Core.Api.InvalidCredentialException>(
                () => VaultManager.CreateRecoveryKeyAsync(cryptomatorStorage, VaultManager.StorageRoot, NewPassword.ToCharArray()));
        }

        [TestMethod]
        public async Task CreateRecoveryKeyAsync_NoVault_ThrowsFileNotFound()
        {
            using var storage = await CreateMemoryStorageAsync();

            await Assert.ThrowsExceptionAsync<FileNotFoundException>(
                () => VaultManager.CreateRecoveryKeyAsync(storage, VaultManager.StorageRoot, Password.ToCharArray()));
        }

        [TestMethod]
        public async Task RecoveryKeyDocument_Create_ListsEveryWordNumberedAndCanBeTypedBack()
        {
            using var storage = await CreateMemoryStorageAsync();
            using (await VaultManager.CreateUvfVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot)) { }
            string recoveryKey = await VaultManager.CreateUvfRecoveryKeyAsync(storage, VaultManager.StorageRoot, Password.ToCharArray());

            string document = RecoveryKeyDocument.Create("Photos\u0007\"", recoveryKey, new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));

            StringAssert.Contains(document, "\"Photos\"");
            StringAssert.Contains(document, "Created 2026-12-10");
            string wordRows = string.Join("\n", document.Split("\r\n").Where(line => char.IsDigit(line.TrimStart().FirstOrDefault())));
            using var typedBack = UvfLib.Core.Recovery.UvfRecoveryKey.Parse(wordRows);
            Assert.AreEqual(recoveryKey, typedBack.ToWords());
        }

        [TestMethod]
        public void RecoveryKeyDocument_Create_SaysWhichChangesOutdateTheKey()
        {
            string document = RecoveryKeyDocument.Create("Photos", "word", new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero));

            StringAssert.Contains(document, "password change, user removal, key rotation or recovery");
            StringAssert.Contains(document, "before version 2.0");
            Assert.IsFalse(document.Contains("does not cover newer files"), document);
        }

        private static async Task<MemoryStorage> CreateMemoryStorageAsync()
        {
            var storage = new MemoryStorage();
            await storage.InitializeAsync("memory://", "/");
            return storage;
        }

        private static async Task WriteAllAsync(IStorage storage, string path, string content)
        {
            byte[] data = Encoding.UTF8.GetBytes(content);
            IntPtr handle = await storage.OpenAsync(path, OpenFlags.Create | OpenFlags.ReadWrite);
            IntPtr buffer = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, buffer, data.Length);
                await storage.WriteAsync(path, handle, 0, data.Length, buffer);
                await storage.FlushAsync(path, handle);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                await storage.CloseAsync(path, handle);
            }
        }

        private static async Task<string> ReadAllAsync(IStorage storage, string path)
        {
            const int MaximumBytes = 4096;
            IntPtr handle = await storage.OpenAsync(path, OpenFlags.ReadOnly);
            IntPtr buffer = Marshal.AllocHGlobal(MaximumBytes);
            try
            {
                int read = await storage.ReadAsync(path, handle, 0, MaximumBytes, buffer);
                byte[] bytes = new byte[Math.Max(read, 0)];
                Marshal.Copy(buffer, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                await storage.CloseAsync(path, handle);
            }
        }
    }
}
