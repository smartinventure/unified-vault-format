using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master;
using UvfLib.Tests.Uvf;
using UvfLib.Vault;

namespace UvfLib.Tests.integration
{
    /// <summary>masterkey.cryptomator holds the only copy of the keys: it must not get lost or be replaced by accident.</summary>
    [TestClass]
    public class CryptomatorKeyFileSafetyTests
    {
        private const string KeyFile = "masterkey.cryptomator";
        private const string ConfigFile = "vault.cryptomator";

        private static char[] Password => "password".ToCharArray();

        private static char[] NewPassword => "new password".ToCharArray();

        [TestMethod]
        [DataRow(KeyFile, false)]
        [DataRow(ConfigFile, false)]
        [DataRow(ConfigFile, true)]
        public async Task CreateVault_WriteFails_CanBeRepeated(string failing, bool cleanupFailsToo)
        {
            using VaultFolder folder = await VaultFolder.CreateAsync();
            bool isActive = true;
            string other = Path.Combine(folder.Path, "other.txt");
            File.WriteAllText(other, "not from this call");
            folder.Recorder.BeforePath = (member, path) =>
            {
                bool isCleanup = member == nameof(IStorage.DeleteAsync) && cleanupFailsToo;
                if (isActive && (isCleanup || (member == nameof(IStorage.WriteAsync) && path.EndsWith(failing, StringComparison.Ordinal))))
                {
                    throw new IOException(isCleanup ? "cleanup" : "The disk is full.");
                }
            };

            var error = await Assert.ThrowsExceptionAsync<IOException>(
                () => VaultManager.CreateCryptomatorVaultAsync(folder.Storage, Password, "/"));

            Assert.AreEqual("The disk is full.", error.Message);
            Assert.IsTrue(File.Exists(other));
            if (cleanupFailsToo)
            {
                return;
            }

            CollectionAssert.AreEqual(new[] { other }, Directory.GetFiles(folder.Path));
            isActive = false;
            (await VaultManager.CreateCryptomatorVaultAsync(folder.Storage, Password, "/")).Dispose();
            Assert.IsTrue(File.Exists(Path.Combine(folder.Path, ConfigFile)));
        }

        [TestMethod]
        [DataRow(KeyFile)]
        [DataRow(ConfigFile)]
        [DataRow("vault.uvf")]
        public void CreateNewCryptomatorV8VaultComplete_VaultExists_RefusedAndUnchanged(string existing)
        {
            using var directory = new TempDirectory();
            File.WriteAllText(Path.Combine(directory.Path, existing), "keys");

            Assert.ThrowsException<VaultExistsException>(
                () => VaultHandler.CreateNewCryptomatorV8VaultComplete(directory.Path, Encoding.UTF8.GetBytes("password")));

            Assert.AreEqual("keys", File.ReadAllText(directory.Files().Single()));
        }

        [TestMethod]
        public void CreateNewCryptomatorV8Vault_FileExists_RefusedAndUnchanged()
        {
            using var directory = new TempDirectory();
            string file = Path.Combine(directory.Path, KeyFile);
            File.WriteAllText(file, "keys");

            Assert.ThrowsException<VaultExistsException>(
                () => VaultHandler.CreateNewCryptomatorV8Vault(file, Encoding.UTF8.GetBytes("password")));

            Assert.AreEqual("keys", File.ReadAllText(file));
        }

        [TestMethod]
        public async Task ChangePassword_OldFileNeverWrittenTo_OneStepReplacesIt()
        {
            RequireUnix();
            using var directory = new TempDirectory();
            (await VaultManager.CreateCryptomatorVaultAsync(directory.Path, Password)).Dispose();
            string file = Path.Combine(directory.Path, KeyFile);
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            byte[] before = File.ReadAllBytes(file);
            string[] names = directory.Files();
            using var old = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            await VaultManager.ChangeCryptomatorVaultPasswordAsync(directory.Path, Password, NewPassword);

            // An open file still shows the old content only if a new file took its place.
            byte[] seen = new byte[before.Length];
            old.ReadExactly(seen);
            CollectionAssert.AreEqual(before, seen);
            CollectionAssert.AreEquivalent(names, directory.Files());
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            (await VaultManager.LoadCryptomatorVaultAsync(directory.Path, NewPassword)).Dispose();
        }

        [TestMethod]
        public async Task ChangePassword_NewFileCannotBeWritten_OldOneStays()
        {
            RequireUnix();
            using var directory = new TempDirectory();
            (await VaultManager.CreateCryptomatorVaultAsync(directory.Path, Password)).Dispose();
            UnixFileMode mode = File.GetUnixFileMode(directory.Path);
            File.SetUnixFileMode(directory.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                await Assert.ThrowsExceptionAsync<UnauthorizedAccessException>(
                    () => VaultManager.ChangeCryptomatorVaultPasswordAsync(directory.Path, Password, NewPassword));
            }
            finally
            {
                File.SetUnixFileMode(directory.Path, mode);
            }

            (await VaultManager.LoadCryptomatorVaultAsync(directory.Path, Password)).Dispose();
        }

        [System.Runtime.Versioning.UnsupportedOSPlatformGuard("windows")]
        private static void RequireUnix()
        {
            if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            {
                Assert.Inconclusive("Needs Unix permissions that apply to this user.");
            }
        }
    }
}
