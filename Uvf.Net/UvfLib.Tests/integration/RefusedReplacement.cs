using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>A move over an open file that the storage refuses, as Windows does for a local file.</summary>
    internal static class RefusedReplacement
    {
        /// <summary>
        /// Checks that the refused move changes nothing: both files keep their content, the open one saves what is written to
        /// it, and the same move works once it is closed.
        /// </summary>
        /// <param name="manager">The vault.</param>
        /// <param name="directory">The folder on the disk with the encrypted files.</param>
        /// <param name="source">The file that is moved, which is not open or saved.</param>
        /// <param name="target">The open file.</param>
        /// <param name="writeAndClose">Writes to the open file and closes it.</param>
        /// <param name="expected">What the file has afterwards.</param>
        public static async Task AssertChangesNothingAsync(
            VaultManager manager, string directory, string source, string target, Func<Task> writeAndClose, byte[] expected)
        {
            byte[] sourceContent = await manager.ReadAllBytesAsync(source);
            byte[] targetContent = await manager.ReadAllBytesAsync(target);
            string[] stored = StoredEntries(directory);

            await Assert.ThrowsExceptionAsync<IOException>(() => manager.EncryptingStorage.MoveAsync(source, target, overwrite: true));

            CollectionAssert.AreEqual(stored, StoredEntries(directory), "the stored files after the refused move");
            CollectionAssert.AreEqual(sourceContent, await manager.ReadAllBytesAsync(source), "the source after the refused move");
            CollectionAssert.AreEqual(targetContent, await manager.ReadAllBytesAsync(target), "the open file after the refused move");

            await writeAndClose();
            CollectionAssert.AreEqual(expected, await manager.ReadAllBytesAsync(target), "what the open handle saved");
            CollectionAssert.AreEqual(sourceContent, await manager.ReadAllBytesAsync(source), "the source after the open file was closed");

            await manager.EncryptingStorage.MoveAsync(source, target, overwrite: true);
            CollectionAssert.AreEqual(sourceContent, await manager.ReadAllBytesAsync(target), "the file after the move");
            Assert.IsFalse(await manager.FileExistsAsync(source));
        }

        /// <summary>All folders, and all files with their content. Files can be open, also on Windows.</summary>
        private static string[] StoredEntries(string directory)
            => Directory.GetDirectories(directory, "*", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Select(DescribeFile))
                .Order(StringComparer.Ordinal)
                .ToArray();

        private static string DescribeFile(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return $"{path} {Convert.ToHexString(SHA256.HashData(file))}";
        }
    }
}
