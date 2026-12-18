using Microsoft.Extensions.Logging;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>
        /// The cleartext size to show for a stored file. A ciphertext size that no file can have (a torn write, a sync
        /// client) gives 0 and a warning that names only the ciphertext, as cryptofs does. Reading a file that is
        /// shorter than its header fails; one whose last block is cut off within its nonce and tag is read without that
        /// block and without an error.
        /// </summary>
        /// <param name="ciphertextSize">The size of the stored file.</param>
        /// <param name="ciphertextName">The encrypted name of the entry, the only part of it that is logged.</param>
        private long CleartextSizeOf(long ciphertextSize, string ciphertextName)
        {
            try
            {
                return _vault.CalculateExpectedDecryptedSize(ciphertextSize);
            }
            catch (ArgumentException)
            {
                _logger?.LogWarning(
                    "Wrong ciphertext file size {CiphertextSize} of {CiphertextName}; its size is shown as 0.",
                    ciphertextSize,
                    ciphertextName);
                return 0;
            }
        }

        // The encrypted name of the entry whose ciphertext is in the stored file: the .c9s folder for a long name.
        private static string CiphertextNameOf(string storedFile)
        {
            string name = Path.GetFileName(storedFile);
            return name == CryptomatorFolderFiles.Contents ? Path.GetFileName(StoragePaths.DirectoryOf(storedFile) ?? name) : name;
        }
    }
}
