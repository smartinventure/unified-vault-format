using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Recovery;
using UvfLib.Master;
using UvfLib.Tests.Uvf;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>Recovery next to other programs, interrupted saves and failures: no removed user comes back, no seed is lost.</summary>
    [TestClass]
    public class UvfVaultRecoveryWriteTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Recover_FileOfInterruptedSave_CannotBringBackAUser(bool isVaultFileMissing)
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            byte[] withBob = File.ReadAllBytes(scene.Folder.VaultFile);
            string leftover = scene.Folder.AddTemporaryFile(withBob);
            if (isVaultFileMissing)
            {
                File.Delete(scene.Folder.VaultFile);
            }

            await scene.RecoverAsync();
            File.Delete(scene.Folder.VaultFile); // whatever the reason

            foreach (char[] password in new[] { VaultFolder.Bob, VaultFolder.Admin })
            {
                await Assert.ThrowsExceptionAsync<FileNotFoundException>(() => scene.Folder.LoadAsync(password));
            }

            CollectionAssert.AreEqual(withBob, File.ReadAllBytes(leftover + ".bak"), "Nothing is deleted.");
            Assert.AreEqual(0, scene.Folder.TemporaryFiles.Length);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Recover_CrashWhileMoving_IsFinishedByTheNewPasswordOnly(bool isVaultFileMissing)
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            scene.Folder.AddTemporaryFile(File.ReadAllBytes(scene.Folder.VaultFile));
            if (isVaultFileMissing)
            {
                File.Delete(scene.Folder.VaultFile);
            }

            scene.Folder.Recorder.BeforeMove = (_, target) =>
            {
                if (Path.GetFileName(target) == "vault.uvf")
                {
                    File.Delete(scene.Folder.VaultFile);
                    throw new IOException("The connection was lost.");
                }
            };

            await AssertThrowsIOExceptionAsync(() => scene.RecoverAsync());
            scene.Folder.Recorder.BeforeMove = null;

            Assert.IsFalse(File.Exists(scene.Folder.VaultFile));
            await Assert.ThrowsExceptionAsync<InvalidCredentialException>(() => scene.Folder.LoadAsync(VaultFolder.Bob));
            using VaultManager recovered = await scene.LoadRecoveredAsync();
            Assert.AreEqual(0, recovered.Users.Count);
            Assert.AreEqual(RecoveryScene.FileContent, await recovered.ReadAllTextAsync(RecoveryScene.FilePath));
        }

        [TestMethod]
        public async Task Recover_LeftoverCannotBeSetAside_ThrowsAndKeepsTheVaultFile()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            string leftover = scene.Folder.AddTemporaryFile(File.ReadAllBytes(scene.Folder.VaultFile));
            byte[] before = File.ReadAllBytes(scene.Folder.VaultFile);
            scene.Folder.Recorder.BeforeMove = (source, _) =>
            {
                if (Path.GetFileName(source) == Path.GetFileName(leftover))
                {
                    throw new IOException("Access denied.");
                }
            };

            var error = await Assert.ThrowsExceptionAsync<IOException>(() => scene.RecoverAsync());
            scene.Folder.Recorder.BeforeMove = null;

            StringAssert.Contains(error.Message, Path.GetFileName(leftover));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(scene.Folder.VaultFile));
            CollectionAssert.AreEqual(new[] { leftover }, scene.Folder.TemporaryFiles);
        }

        [TestMethod]
        public async Task Recover_LeftoverIsGoneMeanwhile_Works()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            string leftover = scene.Folder.AddTemporaryFile(new byte[10]);
            scene.Folder.Recorder.BeforeMove = (_, _) => File.Delete(leftover);

            Assert.AreNotEqual("", await scene.RecoverAsync());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Recover_OtherProgramSavesMeanwhile_KeepsWhatItSaved(bool isVaultFileMissing)
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            byte[] before = File.ReadAllBytes(scene.Folder.VaultFile);
            await VaultManager.RotateVaultKeysAsync(scene.Folder.Path, VaultFolder.Admin);
            byte[] rotated = File.ReadAllBytes(scene.Folder.VaultFile);
            File.WriteAllBytes(scene.Folder.VaultFile, before);
            if (isVaultFileMissing)
            {
                File.Delete(scene.Folder.VaultFile);
            }

            // While the recovery looks for newer files, or has already written its own.
            foreach (string moment in new[] { nameof(IStorage.ReadAsync), nameof(IStorage.FlushToDiskAsync) })
            {
                bool hasSaved = false;
                scene.Folder.Recorder.BeforePath = (member, path) =>
                {
                    if (!hasSaved && member == moment && (member != nameof(IStorage.ReadAsync) || path.StartsWith("/d/", StringComparison.Ordinal)))
                    {
                        hasSaved = true;
                        File.WriteAllBytes(scene.Folder.VaultFile, rotated);
                    }
                };

                await Assert.ThrowsExceptionAsync<VaultFileChangedException>(() => scene.RecoverAsync());

                Assert.IsTrue(hasSaved);
                CollectionAssert.AreEqual(rotated, File.ReadAllBytes(scene.Folder.VaultFile));
                Assert.AreEqual(0, scene.Folder.TemporaryFiles.Length);
                Assert.AreEqual(0, Directory.GetFiles(scene.Folder.Path, "*.bak").Length, "No backup before the comparison.");
                File.Delete(scene.Folder.VaultFile);
                if (!isVaultFileMissing)
                {
                    File.WriteAllBytes(scene.Folder.VaultFile, before);
                }
            }
        }

        [TestMethod]
        public async Task Recover_BackupOfTheSameSecondExists_KeepsBoth()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            byte[] previous = File.ReadAllBytes(scene.Folder.VaultFile);
            DateTime now = DateTime.UtcNow;
            string[] existing = Enumerable.Range(0, 5)
                .Select(seconds => $"{scene.Folder.VaultFile}.{now.AddSeconds(seconds).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.bak")
                .ToArray();
            Array.ForEach(existing, path => File.WriteAllText(path, "older backup"));

            await scene.RecoverAsync();

            Assert.IsTrue(existing.All(path => File.ReadAllText(path) == "older backup"));
            string[] backups = Directory.GetFiles(scene.Folder.Path, "vault.uvf.*.bak").Except(existing).ToArray();
            CollectionAssert.AreEqual(previous, File.ReadAllBytes(backups.Single()));
        }

        [TestMethod]
        public async Task Recover_SaveInThisProcessAtTheSameTime_OneOfThemFails()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            (IStorage storage, _) = await VaultFolder.OpenAnotherStorageAsync(scene.Folder.Path);
            scene.RecoveryStorage = storage;

            Task<string> recovery = Task.Run(() => scene.RecoverAsync());
            Task rotation = Task.Run(() => VaultManager.RotateVaultKeysAsync(scene.Folder.Path, VaultFolder.Admin));
            await Task.WhenAll(recovery.ContinueWith(_ => { }), rotation.ContinueWith(_ => { }));

            // The recovery can start when the rotation is done, as no file has the new seed. The other way round, the old password is wrong.
            Assert.IsTrue(recovery.IsCompletedSuccessfully || rotation.IsCompletedSuccessfully);
            char[] password = (recovery.IsCompletedSuccessfully ? RecoveryScene.NewPassword : VaultFolder.AdminPassword).ToCharArray();
            using VaultManager opened = await scene.Folder.LoadAsync(password);
            Assert.AreEqual(recovery.IsCompletedSuccessfully ? 0 : 1, opened.Users.Count);
        }

        [TestMethod]
        public async Task Recover_StoredFileCannotBeReadBack_DoesNotReturnAKey()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            bool isMoved = false;
            scene.Folder.Recorder.BeforePath = (member, path) =>
            {
                if (isMoved)
                {
                    throw new IOException("The storage is gone.");
                }

                isMoved = member == nameof(IStorage.MoveAsync);
            };

            await AssertThrowsIOExceptionAsync(() => scene.RecoverAsync());
        }

        [TestMethod]
        public async Task Recover_CancelledWhileSearching_WritesNothing()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            string[] before = scene.Snapshot().ToArray();
            using var cancellation = new CancellationTokenSource();
            scene.Folder.Recorder.BeforePath = (member, _) =>
            {
                if (member == nameof(IStorage.ReadDirAsync))
                {
                    cancellation.Cancel();
                }
            };

            Exception? error = null;
            try
            {
                await scene.RecoverAsync(cancellationToken: cancellation.Token);
            }
            catch (OperationCanceledException ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error);
            CollectionAssert.AreEqual(before, scene.Snapshot().ToArray());
        }

        [TestMethod]
        public async Task Recover_CancelledAfterTheFirstWrite_Finishes()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            using var cancellation = new CancellationTokenSource();
            scene.Folder.Recorder.AfterCall = member =>
            {
                if (member == nameof(IStorage.FlushToDiskAsync))
                {
                    cancellation.Cancel();
                }
            };

            string newKey = await scene.RecoverAsync(cancellationToken: cancellation.Token);

            using UvfRecoveryKey parsed = UvfRecoveryKey.Parse(newKey);
            Assert.AreEqual(2, parsed.SeedCount);
        }

        [TestMethod]
        public async Task Recover_TemporaryFileOfRunningRecovery_OpensOnlyWithTheNewPassword()
        {
            using RecoveryScene scene = await RecoveryScene.CreateAsync();
            byte[]? written = null;
            scene.Folder.Recorder.BeforeMove = (source, target) =>
            {
                if (Path.GetFileName(target) == "vault.uvf")
                {
                    written ??= File.ReadAllBytes(Path.Combine(scene.Folder.Path, Path.GetFileName(source)));
                }
            };

            await scene.RecoverAsync();

            CollectionAssert.AreEqual(written, File.ReadAllBytes(scene.Folder.VaultFile));
            VaultFiles.AssertDoesNotOpen(written!, VaultFolder.BobPassword);
            VaultFiles.AssertDoesNotOpen(written!, VaultFolder.AdminPassword);
            using UvfVaultFile file = VaultFiles.Open(written!, RecoveryScene.NewPassword);
            Assert.AreEqual(2, file.Payload.Seeds.Count);
        }
    }
}
