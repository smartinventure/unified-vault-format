using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using StorageLib.Abstractions;
using UvfLib.Core.Jwe;
using UvfLib.Master;
using UvfLib.Tests.Uvf;

namespace UvfLib.Tests.integration
{
    /// <summary>A vault with the user bob and a file, its recovery key, and possibly seeds that the key does not know.</summary>
    internal sealed class RecoveryScene : IDisposable
    {
        public const string NewPassword = "new password";
        public const string FilePath = "/file.txt";
        public const string FileContent = "content";

        private RecoveryScene(VaultFolder folder, VaultManager vault, string recoveryKey)
        {
            RootContent = Path.GetDirectoryName(Directory.GetFiles(Path.Combine(folder.Path, "d"), "*.uvf", SearchOption.AllDirectories)
                .First(path => Path.GetFileName(path) != "dir.uvf"))!;
            Folder = folder;
            Vault = vault;
            RecoveryKey = recoveryKey;
        }

        public VaultFolder Folder { get; }

        public VaultManager Vault { get; }

        public string RecoveryKey { get; }

        /// <summary>Storage for the recovery; by default that of the folder.</summary>
        public IStorage? RecoveryStorage { get; set; }

        /// <summary>The content directory of the root.</summary>
        public string RootContent { get; }

        public static async Task<RecoveryScene> CreateAsync(UvfVaultOptions? options = null)
        {
            VaultFolder folder = await VaultFolder.CreateAsync();
            VaultManager vault = await VaultManager.CreateUvfVaultAsync(folder.Storage, VaultFolder.Admin, "/", options);
            await vault.AddUserAsync(VaultFolder.Admin, "bob", VaultFolder.Bob);
            await vault.WriteAllTextAsync(FilePath, FileContent);
            return new RecoveryScene(folder, vault, await vault.CreateRecoveryKeyAsync(VaultFolder.Admin));
        }

        public Task<string> RecoverAsync(string? recoveryKey = null, SeedPins? pins = null, CancellationToken cancellationToken = default)
            => VaultManager.RecoverUvfVaultAsync(
                RecoveryStorage ?? Folder.Storage, "/", recoveryKey ?? RecoveryKey, NewPassword.ToCharArray(), cancellationToken, pins);

        public Task<VaultManager> LoadRecoveredAsync() => Folder.LoadAsync(NewPassword.ToCharArray());

        /// <summary>A header with a seed ID that no seed of the vault has.</summary>
        public static byte[] UnknownHeader()
            => new byte[] { (byte)'u', (byte)'v', (byte)'f', 2 }.Concat(RandomNumberGenerator.GetBytes(4)).Concat(new byte[88]).ToArray();

        /// <summary>All files and folders in the vault's folder, with hashes.</summary>
        public SortedSet<string> Snapshot()
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            Describe(new DirectoryInfo(Folder.Path), found);
            return found;
        }

        // Links are listed with their targets and not followed.
        private static void Describe(DirectoryInfo folder, SortedSet<string> found)
        {
            foreach (FileSystemInfo item in folder.EnumerateFileSystemInfos())
            {
                if (item.LinkTarget is { } target)
                {
                    found.Add($"{item.FullName} -> {target}");
                }
                else if (item is DirectoryInfo directory)
                {
                    found.Add(item.FullName + "/");
                    Describe(directory, found);
                }
                else
                {
                    found.Add(item.FullName + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(item.FullName))));
                }
            }
        }

        public void Dispose()
        {
            Folder.Recorder.BeforeCall = null;
            Folder.Recorder.AfterCall = null;
            Folder.Recorder.BeforePath = null;
            Folder.Recorder.BeforeRead = null;
            Vault.Dispose();
            Folder.Dispose();
        }
    }
}
