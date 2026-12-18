using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>A vault of either format, opened through the C ABI, and the encrypted files it keeps on the disk.</summary>
    public abstract class AbiEntryVaultFolder : AbiVaultFolder
    {
        /// <summary>Both formats, for a test with DynamicData.</summary>
        public static IEnumerable<object[]> Formats => [[TestVaultFormat.Uvf], [TestVaultFormat.Cryptomator]];

        /// <summary>Creates the vault and loads it. Close it with <see cref="AbiCalls.CloseVault"/>.</summary>
        internal IntPtr CreateAndLoad(TestVaultFormat format)
        {
            if (format == TestVaultFormat.Uvf)
            {
                return CreateAndLoad();
            }

            Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateCryptomatorVault(VaultPath, AdminPassword));
            IntPtr vault = AbiEntryCalls.LoadCryptomatorVault(VaultPath, AdminPassword);
            Assert.AreNotEqual(IntPtr.Zero, vault, AbiCalls.LastErrorCode().ToString());
            return vault;
        }

        /// <summary>Runs a test on a new vault of the format, loaded through the C ABI.</summary>
        internal void WithVault(TestVaultFormat format, Action<IntPtr> test)
        {
            IntPtr vault = CreateAndLoad(format);
            try
            {
                test(vault);
            }
            finally
            {
                AbiCalls.CloseVault(vault);
            }
        }

        /// <summary>Writes a file and returns the file on the disk that holds its ciphertext.</summary>
        internal string WriteFileAndFindIt(IntPtr vault, string path, byte[] content)
        {
            HashSet<string> before = StoredFiles();
            Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteFile(vault, path, content), AbiCalls.LastErrorCode().ToString());
            return StoredFiles().Except(before).OrderByDescending(file => new FileInfo(file).Length).First();
        }

        /// <summary>Inverts one byte of a file on the disk.</summary>
        internal static void Damage(string file, long offset)
        {
            using FileStream stream = File.Open(file, FileMode.Open, FileAccess.ReadWrite);
            stream.Position = offset;
            int value = stream.ReadByte();
            stream.Position = offset;
            stream.WriteByte((byte)~value);
        }

        /// <summary>Cuts a file on the disk.</summary>
        internal static void Truncate(string file, long length)
        {
            using FileStream stream = File.Open(file, FileMode.Open, FileAccess.ReadWrite);
            stream.SetLength(length);
        }

        private HashSet<string> StoredFiles() => Directory.EnumerateFiles(VaultPath, "*", SearchOption.AllDirectories).ToHashSet();
    }
}
