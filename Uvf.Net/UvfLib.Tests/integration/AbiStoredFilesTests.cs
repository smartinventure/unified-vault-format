using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master.Exports;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>The exports for programs that work on the encrypted files below an open vault.</summary>
    [TestClass]
    public unsafe class AbiStoredFilesTests : AbiEntryVaultFolder
    {
        private const string Mark = " (conflicted copy 2027-01-02 14.31)";
        private static readonly byte[] Content = "content"u8.ToArray();

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void PrepareSibling_CopyOfTheStoredFile_IsListedAndReadable(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, "/folder"));
                (string Name, string Marked)[] cases =
                [
                    ("Brief.txt", $"Brief{Mark}.txt"),
                    (".profile", $".profile{Mark}"),
                    ("archive.tar.gz", $"archive.tar{Mark}.gz"),
                    ("ohne", $"ohne{Mark}"),
                    (new string('n', 160) + ".txt", new string('n', 160) + Mark + ".txt"),
                    (new string('n', 250) + ".txt", new string('n', 255 - 4 - Mark.Length) + Mark + ".txt"),
                    (new string('\u00fc', 120) + ".txt", new string('\u00fc', (255 - 4 - Mark.Length) / 2) + Mark + ".txt"),
                ];
                foreach ((string name, string marked) in cases)
                {
                    Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteFile(vault, "/folder/" + name, Content));
                    string stored = StoredPathOf(vault, "/folder/" + name);
                    string? sibling = Sibling(vault, stored, Mark);
                    Assert.IsNotNull(sibling, name);
                    File.Copy(VaultPath + stored, VaultPath + sibling);
                    Assert.AreEqual((TITAN_VAULT_SUCCESS, 7L), FirstTwo(AbiTimes.Info(vault, "/folder/" + marked)), marked);
                    Assert.AreEqual(0, AbiEntryCalls.ReadToEnd(vault, "/folder/" + marked), marked);
                }
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void PrepareSibling_NoFileOfTheVault_IsNotFound(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                foreach (string path in new[] { "/vault.uvf", "/masterkey.cryptomator", "/notes.txt", "/elsewhere/AAAA.uvf", "/elsewhere/AAAA.c9r" })
                {
                    Assert.IsNull(Sibling(vault, path, Mark), path);
                    Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, AbiCalls.LastErrorCode(), path);
                }
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void FindStoredFile_FilesItNames_LeadToTheFile(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                string longName = new('o', 200);
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, "/outer"));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, "/outer/" + longName));
                string path = $"/outer/{longName}/file";
                string stored = Relative(WriteFileAndFindIt(vault, path, Content));

                using JsonDocument place = JsonDocument.Parse(Find(vault, path)!);

                Assert.AreEqual(stored, place.RootElement.GetProperty("storedPath").GetString());
                Assert.AreEqual(JsonValueKind.Null, place.RootElement.GetProperty("nameFile").ValueKind);
                JsonElement folders = place.RootElement.GetProperty("folders");
                Assert.AreEqual(2, folders.GetArrayLength());
                foreach (JsonElement folder in folders.EnumerateArray())
                {
                    Assert.IsTrue(Directory.Exists(VaultPath + folder.GetProperty("contentPath").GetString()));
                    Assert.IsTrue(File.Exists(VaultPath + folder.GetProperty("backupFile").GetString()));
                    Assert.IsTrue(File.Exists(VaultPath + folder.GetProperty("directoryFile").GetString()));
                }

                Assert.AreEqual(JsonValueKind.Null, folders[0].GetProperty("nameFile").ValueKind);
                Assert.IsTrue(File.Exists(VaultPath + folders[1].GetProperty("nameFile").GetString()));
                Assert.IsTrue(stored.StartsWith(folders[1].GetProperty("contentPath").GetString()!, StringComparison.Ordinal));
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void FindStoredFile_MissingFolder_IsNotFound(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                Assert.IsNull(Find(vault, "/missing/file"));
                Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, AbiCalls.LastErrorCode());
                Assert.IsNotNull(Find(vault, "/missing"), "a file that does not exist yet has a place");
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void IsStoredFileContent_OnlyTheContentCounts(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                string stored = Relative(WriteFileAndFindIt(vault, "/file", Content));
                Assert.AreEqual(1, IsContent(stored));
                foreach (string path in new[] { "/vault.uvf", "/d/AA/BB/dir.uvf", "/d/AA/BB/x.c9r/dir.c9r", "/d/AA/BB/dirid.c9r", "/vault.cryptomator" })
                {
                    Assert.AreEqual(0, IsContent(path), path);
                }

                Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, IsContent(string.Empty));
            });

        private string Relative(string file) => file[VaultPath.Length..].Replace('\\', '/');

        private static string StoredPathOf(IntPtr vault, string path)
        {
            using JsonDocument place = JsonDocument.Parse(Find(vault, path)!);
            return place.RootElement.GetProperty("storedPath").GetString()!;
        }

        private static (int Code, long Size) FirstTwo((int Code, long Size, long Modified, int IsDirectory) info) => (info.Code, info.Size);

        private static string? Sibling(IntPtr vault, string storedPath, string mark)
        {
            delegate* unmanaged<IntPtr, byte*, int, byte*, int, IntPtr> function = &TitanVaultExports.PrepareSibling;
            byte[] path = Encoding.UTF8.GetBytes(storedPath), text = Encoding.UTF8.GetBytes(mark);
            fixed (byte* p = path, m = text)
            {
                return AbiCalls.TakeString(function(vault, p, path.Length, m, text.Length));
            }
        }

        private static string? Find(IntPtr vault, string virtualPath)
        {
            delegate* unmanaged<IntPtr, byte*, int, IntPtr> function = &TitanVaultExports.FindStoredFile;
            byte[] path = Encoding.UTF8.GetBytes(virtualPath);
            fixed (byte* p = path)
            {
                return AbiCalls.TakeString(function(vault, p, path.Length));
            }
        }

        private static int IsContent(string storedPath)
        {
            delegate* unmanaged<byte*, int, int> function = &TitanVaultExports.IsStoredFileContent;
            byte[] path = Encoding.UTF8.GetBytes(storedPath);
            fixed (byte* p = path)
            {
                return function(p, path.Length);
            }
        }
    }
}
