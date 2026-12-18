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
                if (isActive && (isCleanup || (member == nameof(IStorage.WriteAsync) && path.Contains(failing, StringComparison.Ordinal))))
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
        public async Task CreateVault_AnotherVaultAppearsAfterTheCheck_ItSurvivesUnchanged(string appearing)
        {
            using VaultFolder folder = await VaultFolder.CreateAsync();
            string foreign = Path.Combine(folder.Path, appearing);
            folder.Recorder.BeforePath = (member, path) =>
            {
                if (member == nameof(IStorage.WriteAsync) && path.Contains(appearing, StringComparison.Ordinal))
                {
                    File.WriteAllText(foreign, "keys of the other vault");
                }
            };

            await Assert.ThrowsExceptionAsync<VaultExistsException>(
                () => VaultManager.CreateCryptomatorVaultAsync(folder.Storage, Password, "/"));

            // What this call had written before is gone.
            CollectionAssert.AreEqual(new[] { foreign }, Directory.GetFiles(folder.Path));
            Assert.AreEqual("keys of the other vault", File.ReadAllText(foreign));
        }

        [TestMethod]
        public async Task CreateVault_AnotherVaultReplacesWrittenFile_ItSurvivesUnchanged()
        {
            using VaultFolder folder = await VaultFolder.CreateAsync();
            string foreign = Path.Combine(folder.Path, KeyFile);
            folder.Recorder.BeforePath = (member, path) =>
            {
                if (member == nameof(IStorage.WriteAsync) && path.Contains(ConfigFile, StringComparison.Ordinal))
                {
                    File.WriteAllText(foreign, "keys of the other vault");
                    throw new IOException("The disk is full.");
                }
            };

            await Assert.ThrowsExceptionAsync<IOException>(
                () => VaultManager.CreateCryptomatorVaultAsync(folder.Storage, Password, "/"));

            CollectionAssert.AreEqual(new[] { foreign }, Directory.GetFiles(folder.Path));
            Assert.AreEqual("keys of the other vault", File.ReadAllText(foreign));
        }

        // The storage moved the file, but its answer got lost.
        [TestMethod]
        public async Task CreateVault_MoveDoneButReportedAsFailed_FileIsCleanedUp()
        {
            using VaultFolder folder = await VaultFolder.CreateAsync();
            folder.Recorder.BeforePath = (member, path) =>
            {
                if (member == nameof(IStorage.MoveAsync))
                {
                    string source = Directory.GetFiles(folder.Path, KeyFile + ".*.tmp").Single();
                    File.Move(source, Path.Combine(folder.Path, KeyFile));
                    throw new IOException("The connection was lost.");
                }
            };

            var error = await Assert.ThrowsExceptionAsync<IOException>(
                () => VaultManager.CreateCryptomatorVaultAsync(folder.Storage, Password, "/"));

            Assert.AreEqual("The connection was lost.", error.Message);
            Assert.AreEqual(0, Directory.GetFiles(folder.Path).Length);
        }

        [TestMethod]
        [DataRow(KeyFile)]
        [DataRow(ConfigFile)]
        public async Task CreateVault_LeftoverOfAnInterruptedWrite_Works(string fileName)
        {
            using var directory = new TempDirectory();
            string leftover = Path.Combine(directory.Path, $"{fileName}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(leftover, "incomplete");

            (await VaultManager.CreateCryptomatorVaultAsync(directory.Path, Password)).Dispose();

            (await VaultManager.LoadCryptomatorVaultAsync(directory.Path, Password)).Dispose();
            Assert.AreEqual("incomplete", File.ReadAllText(leftover));
        }

        [TestMethod]
        public void CreateNewCryptomatorV8VaultComplete_SecondFileFails_FirstIsCleanedUp()
        {
            using var directory = new TempDirectory();
            Directory.CreateDirectory(Path.Combine(directory.Path, ConfigFile));

            Exception? error = null;
            try
            {
                VaultHandler.CreateNewCryptomatorV8VaultComplete(directory.Path, Encoding.UTF8.GetBytes("password"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex;
            }

            Assert.IsNotNull(error);
            Assert.AreEqual(0, directory.Files().Length);
        }

        [TestMethod]
        public void NewLocalFile_FileExists_ThrowsAndKeepsIt()
        {
            using var directory = new TempDirectory();
            string file = Path.Combine(directory.Path, KeyFile);
            File.WriteAllText(file, "keys");

            Assert.ThrowsException<VaultExistsException>(() => NewLocalFile.Create(file, new byte[] { 1 }));

            Assert.AreEqual("keys", File.ReadAllText(file));
        }

        [TestMethod]
        [DataRow("keys", false)]
        [DataRow("keys of the other vault", true)]
        public void NewLocalFile_TryDelete_OnlyOwnContent(string found, bool isKept)
        {
            using var directory = new TempDirectory();
            string file = Path.Combine(directory.Path, KeyFile);
            File.WriteAllText(file, found);

            NewLocalFile.TryDelete(file, Encoding.UTF8.GetBytes("keys"));

            Assert.AreEqual(isKept, File.Exists(file));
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
        [DataRow("0400")]
        [DataRow("0600")]
        [DataRow("0666")]
        public async Task ChangePassword_Permissions_StayWhateverTheUmask(string octal)
        {
            RequireUnix();
            using var directory = new TempDirectory();
            (await VaultManager.CreateCryptomatorVaultAsync(directory.Path, Password)).Dispose();
            string file = Path.Combine(directory.Path, KeyFile);
            var mode = (UnixFileMode)Convert.ToInt32(octal, 8);
            File.SetUnixFileMode(file, mode);

            await VaultManager.ChangeCryptomatorVaultPasswordAsync(directory.Path, Password, NewPassword);

            Assert.AreEqual(mode, File.GetUnixFileMode(file));
            (await VaultManager.LoadCryptomatorVaultAsync(directory.Path, NewPassword)).Dispose();
        }

        [TestMethod]
        public async Task ChangePassword_KeyFileIsALink_TargetIsReplacedAndLinkStays()
        {
            RequireUnix();
            using var directory = new TempDirectory();
            using var elsewhere = new TempDirectory();
            (await VaultManager.CreateCryptomatorVaultAsync(directory.Path, Password)).Dispose();
            string file = Path.Combine(directory.Path, KeyFile);
            string target = Path.Combine(elsewhere.Path, "keys.json");
            string middle = Path.Combine(elsewhere.Path, "middle");
            File.Move(file, target);
            File.CreateSymbolicLink(middle, "keys.json");
            File.CreateSymbolicLink(file, middle);
            byte[] before = File.ReadAllBytes(target);

            await VaultManager.ChangeCryptomatorVaultPasswordAsync(directory.Path, Password, NewPassword);

            Assert.AreEqual(middle, new FileInfo(file).LinkTarget);
            Assert.AreEqual("keys.json", new FileInfo(middle).LinkTarget);
            CollectionAssert.AreNotEqual(before, File.ReadAllBytes(target));
            Assert.AreEqual(2, Directory.GetFiles(elsewhere.Path).Length);

            // The local storage can't read a file through a link, so the new password is checked by using it once more.
            await VaultManager.ChangeCryptomatorVaultPasswordAsync(directory.Path, NewPassword, Password);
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
