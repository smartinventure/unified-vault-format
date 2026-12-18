using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using StorageLib.Connectors;
using StorageLib.Streaming;
using UvfLib.Core.Jwe;
using UvfLib.Master;
using UvfLib.Tests.Uvf;

namespace UvfLib.Tests.integration
{
    /// <summary>What reaches the storage below: dir.uvf and symlink.uvf survive a power failure, and times go to the right file.</summary>
    [TestClass]
    public class UvfStoredEntryAccessTests
    {
        private static readonly DateTime Time = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task Create_MetadataFile_IsFlushedToDiskBeforeItGetsItsName(bool isDirectory)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            var events = new List<(string Member, string Path)>();
            vault.Recorder.BeforePath = (member, path) =>
            {
                if (member is nameof(IStorage.FlushToDiskAsync) or nameof(IStorage.MoveAsync))
                {
                    events.Add((member, path));
                }
            };

            await (isDirectory
                ? vault.Manager.CreateDirectoryAsync("/entry")
                : StoredEntries.Decorator(vault).CreateSymlinkAsync("/entry", "target"));

            string[] files = events.Where(item => item.Member == nameof(IStorage.MoveAsync)).Select(item => item.Path).ToArray();
            Assert.AreEqual(isDirectory ? 2 : 1, files.Length);
            CollectionAssert.AreEqual(
                files.SelectMany(file => new[] { (nameof(IStorage.FlushToDiskAsync), file), (nameof(IStorage.MoveAsync), file) }).ToArray(), events);
            StringAssert.EndsWith(Path.GetDirectoryName(files[^1]), ".uvf", "The folder in the parent comes last.");
        }

        [TestMethod]
        [DataRow("/file")]
        [DataRow("/dir")]
        public async Task SetTimes_Entry_ChangesTheStoredOne(string path)
        {
            await using RecordedVault vault = await StoredEntries.CreateWithDirectoryAsync("/dir");
            await vault.Manager.WriteAllBytesAsync("/file", StoredEntries.Content);

            await ((IStreamStorage)vault.Manager).SetTimesAsync(path, Time, Time);

            var listed = (await vault.Manager.ListDirectoryAsync("/")).Single(entry => entry.VirtualPath == path);
            Assert.AreEqual(Time, listed.LastModified.ToUniversalTime());
        }

        [TestMethod]
        public async Task SetTimes_PathAlsoExistsOnTheHost_LeavesTheHostFile()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("A whole path of Windows begins with a drive (C:), and Windows refuses such a name in a vault.");
            }

            using var host = new HostFolder();
            using var directory = new TempDirectory();
            DateTime before = File.GetLastWriteTimeUtc(host.FilePath);
            var storage = new LocalStorage();
            await storage.InitializeAsync("file://", "/");
            using VaultManager vault = await VaultManager.CreateUvfVaultAsync(
                storage, "times-pass-123".ToCharArray(), directory.Path, ownsStorage: true);

            await Assert.ThrowsExceptionAsync<DirectoryNotFoundException>(
                () => ((IStreamStorage)vault).SetTimesAsync(host.FilePath, Time, Time));

            string parent = string.Empty;
            foreach (string name in Path.GetDirectoryName(host.FilePath)!.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                parent += "/" + name;
                await vault.CreateDirectoryAsync(parent);
            }

            await Assert.ThrowsExceptionAsync<FileNotFoundException>(
                () => ((IStreamStorage)vault).SetTimesAsync(host.FilePath, Time, Time));
            IStorage entries = vault.EncryptingStorage;
            await entries.CloseAsync(host.FilePath, await entries.OpenAsync(host.FilePath, OpenFlags.Create | OpenFlags.WriteOnly));
            await ((IStreamStorage)vault).SetTimesAsync(host.FilePath, Time, Time);
            Assert.AreEqual(Time, (await vault.ListDirectoryAsync(parent)).Single().LastModified.ToUniversalTime());

            Assert.AreEqual(before, File.GetLastWriteTimeUtc(host.FilePath));
        }

        [TestMethod]
        public async Task SetTimesAndChown_Entry_HandOverNoCleartextName()
        {
            await using RecordedVault vault = await StoredEntries.CreateWithDirectoryAsync("/secret");
            var paths = new List<string>();
            vault.Recorder.BeforePath = (_, path) => paths.Add(path);

            await ((IStreamStorage)vault.Manager).SetTimesAsync("/secret/a.txt", Time, Time);
            await ((IStreamStorage)vault.Manager).ChownAsync("/secret/a.txt", 1, 1);

            Assert.IsFalse(paths.Any(path => path.Contains("secret", StringComparison.Ordinal) || path.Contains("a.txt", StringComparison.Ordinal)));
            Assert.AreEqual(1, vault.Recorder.Calls.Count(call => call == nameof(IStorage.ChownAsync)));
        }
    }
}
