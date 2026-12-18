using StorageLib.Abstractions;
using StorageLib.Streaming;
using UvfLib.Master.Decorators;
using UvfLib.Vault;
using System.Text;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        #region Vault Backup Methods

        /// <summary>
        /// Backs up essential vault files to the specified backup directory.
        /// For Cryptomator: backs up masterkey.cryptomator and vault.cryptomator (if exists)
        /// For UVF: backs up vault.uvf
        /// </summary>
        /// <param name="backupPath">Directory where backup files will be stored</param>
        /// <param name="overwriteExisting">Whether to overwrite existing backup files</param>
        /// <returns>Array of backed up file paths</returns>
        public async Task<string[]> BackupVaultFilesAsync(string backupPath, bool overwriteExisting = false)
        {
            if (string.IsNullOrEmpty(backupPath))
                throw new ArgumentNullException(nameof(backupPath));
            
            if (string.IsNullOrEmpty(_vaultBasePath) || _baseStorage == null)
                throw new InvalidOperationException("Vault is not initialized or has no base path");

            string[] fileNames = _vaultFormat == VaultFormat.UvfV3
                ? new[] { UvfVaultFileName }
                : new[] { CryptomatorMasterkeyFileName, CryptomatorVaultConfigFileName };
            var vaultFiles = new Common.VaultFileStore(_baseStorage, _vaultBasePath);
            Directory.CreateDirectory(backupPath);

            var backedUpFiles = new List<string>();
            foreach (string fileName in fileNames)
            {
                if (fileName == CryptomatorVaultConfigFileName && !await vaultFiles.ExistsAsync(fileName).ConfigureAwait(false))
                {
                    continue;
                }

                string destinationFilePath = Path.Combine(backupPath, fileName);
                if (File.Exists(destinationFilePath) && !overwriteExisting)
                {
                    throw new IOException($"Backup file already exists and overwrite is disabled: {destinationFilePath}");
                }

                byte[] content = await vaultFiles.ReadAllBytesAsync(fileName).ConfigureAwait(false);
                await File.WriteAllBytesAsync(destinationFilePath, content).ConfigureAwait(false);
                backedUpFiles.Add(destinationFilePath);
            }

            return backedUpFiles.ToArray();
        }

        /// <summary>
        /// Backs up essential vault files from the specified vault path to the backup directory.
        /// Automatically detects vault format (Cryptomator or UVF) and backs up appropriate files.
        /// </summary>
        /// <param name="vaultPath">Path to the vault directory</param>
        /// <param name="backupPath">Directory where backup files will be stored</param>
        /// <param name="overwriteExisting">Whether to overwrite existing backup files</param>
        /// <returns>Array of backed up file paths</returns>
        /// <exception cref="FileNotFoundException">The folder has no vault.</exception>
        /// <exception cref="DirectoryNotFoundException">There is no such folder.</exception>
        public static async Task<string[]> BackupVaultFilesAsync(string vaultPath, string backupPath, bool overwriteExisting = false)
        {
            if (string.IsNullOrEmpty(vaultPath))
                throw new ArgumentNullException(nameof(vaultPath));
            if (string.IsNullOrEmpty(backupPath))
                throw new ArgumentNullException(nameof(backupPath));
            if (!Directory.Exists(vaultPath))
                throw new DirectoryNotFoundException($"Vault directory not found: {vaultPath}");

            // Without a vault, nothing is created.
            VaultFormat vaultFormat = DetectVaultFormat(vaultPath);

            // Create backup directory if it doesn't exist
            Directory.CreateDirectory(backupPath);

            var backedUpFiles = new List<string>();

            try
            {
                switch (vaultFormat)
                {
                    case VaultFormat.CryptomatorV8:
                        backedUpFiles.AddRange(await BackupCryptomatorFilesAsync(vaultPath, backupPath, overwriteExisting));
                        break;

                    case VaultFormat.UvfV3:
                        backedUpFiles.AddRange(await BackupUvfFilesAsync(vaultPath, backupPath, overwriteExisting));
                        break;

                    default:
                        throw new InvalidOperationException($"Unknown or unsupported vault format detected in: {vaultPath}");
                }

                return backedUpFiles.ToArray();
            }
            catch (Exception ex)
            {
                throw new IOException($"Failed to backup vault files from '{vaultPath}' to '{backupPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Detects the vault format based on the presence of specific files in the vault directory.
        /// </summary>
        /// <param name="vaultPath">Path to the vault directory</param>
        /// <returns>The detected vault format</returns>
        /// <exception cref="FileNotFoundException">The folder has no vault.</exception>
        /// <exception cref="DirectoryNotFoundException">There is no such folder.</exception>
        public static VaultFormat DetectVaultFormat(string vaultPath)
        {
            if (string.IsNullOrEmpty(vaultPath))
                throw new ArgumentNullException(nameof(vaultPath));
            if (!Directory.Exists(vaultPath))
                throw new DirectoryNotFoundException($"Vault directory not found: {vaultPath}");

            // Check for UVF vault file first
            string uvfVaultPath = Path.Combine(vaultPath, "vault.uvf");
            if (File.Exists(uvfVaultPath))
            {
                return VaultFormat.UvfV3;
            }

            // Check for Cryptomator masterkey file
            string cryptomatorMasterkeyPath = Path.Combine(vaultPath, "masterkey.cryptomator");
            if (File.Exists(cryptomatorMasterkeyPath))
            {
                return VaultFormat.CryptomatorV8;
            }

            // A save of vault.uvf was interrupted: loading completes it, or names the files to choose from.
            if (FindUvfSaveLeftovers(vaultPath).Length > 0)
            {
                return VaultFormat.UvfV3;
            }

            throw new FileNotFoundException($"No recognizable vault files found in directory: {vaultPath}");
        }

        /// <summary>The files <c>vault.uvf.&lt;32 hex digits&gt;.tmp</c> that interrupted saves of vault.uvf have left.</summary>
        private static string[] FindUvfSaveLeftovers(string vaultPath)
            => Directory.EnumerateFiles(vaultPath)
                .Where(file => Common.VaultTemporaryFile.IsNameFor(UvfVaultFileName, Path.GetFileName(file)))
                .Order(StringComparer.Ordinal)
                .ToArray();

        /// <summary>
        /// Backs up Cryptomator vault files (masterkey.cryptomator and vault.cryptomator if exists)
        /// </summary>
        private static async Task<string[]> BackupCryptomatorFilesAsync(string vaultPath, string backupPath, bool overwriteExisting)
        {
            var backedUpFiles = new List<string>();

            // Backup masterkey.cryptomator (essential file)
            string masterkeyPath = Path.Combine(vaultPath, "masterkey.cryptomator");
            if (!File.Exists(masterkeyPath))
            {
                throw new FileNotFoundException($"Essential Cryptomator masterkey file not found: {masterkeyPath}");
            }

            string masterkeyBackupPath = Path.Combine(backupPath, "masterkey.cryptomator");
            await CopyFileWithOverwriteCheckAsync(masterkeyPath, masterkeyBackupPath, overwriteExisting);
            backedUpFiles.Add(masterkeyBackupPath);

            // Backup vault.cryptomator (optional config file)
            string vaultConfigPath = Path.Combine(vaultPath, "vault.cryptomator");
            if (File.Exists(vaultConfigPath))
            {
                string vaultConfigBackupPath = Path.Combine(backupPath, "vault.cryptomator");
                await CopyFileWithOverwriteCheckAsync(vaultConfigPath, vaultConfigBackupPath, overwriteExisting);
                backedUpFiles.Add(vaultConfigBackupPath);
            }

            return backedUpFiles.ToArray();
        }

        /// <summary>
        /// Backs up vault.uvf and the files that interrupted saves of it have left: one of them can be the latest version.
        /// </summary>
        private static async Task<string[]> BackupUvfFilesAsync(string vaultPath, string backupPath, bool overwriteExisting)
        {
            string uvfVaultPath = Path.Combine(vaultPath, UvfVaultFileName);
            string[] sources = (File.Exists(uvfVaultPath) ? new[] { uvfVaultPath } : Array.Empty<string>())
                .Concat(FindUvfSaveLeftovers(vaultPath))
                .ToArray();
            if (sources.Length == 0)
            {
                throw new FileNotFoundException($"Essential UVF vault file not found: {uvfVaultPath}");
            }

            var backedUpFiles = new List<string>();
            foreach (string source in sources)
            {
                string destination = Path.Combine(backupPath, Path.GetFileName(source));
                await CopyFileWithOverwriteCheckAsync(source, destination, overwriteExisting).ConfigureAwait(false);
                backedUpFiles.Add(destination);
            }

            return backedUpFiles.ToArray();
        }

        /// <summary>
        /// Copies a file with overwrite checking
        /// </summary>
        private static async Task CopyFileWithOverwriteCheckAsync(string sourceFilePath, string destinationFilePath, bool overwriteExisting)
        {
            if (File.Exists(destinationFilePath) && !overwriteExisting)
            {
                throw new IOException($"Backup file already exists and overwrite is disabled: {destinationFilePath}");
            }

            // Create a backup copy
            Common.VaultFileStore.EnsureNotTooLarge(Path.GetFileName(sourceFilePath), new FileInfo(sourceFilePath).Length);
            byte[] fileData = await File.ReadAllBytesAsync(sourceFilePath);
            await File.WriteAllBytesAsync(destinationFilePath, fileData);
        }

        #endregion

        #region Static Password Change Methods

        /// <summary>
        /// Changes the password for a Cryptomator V8 vault.
        /// </summary>
        /// <param name="vaultPath">Path to the vault</param>
        /// <param name="oldPassword">Current password (char[])</param>
        /// <param name="newPassword">New password (char[])</param>
        /// <exception cref="UvfLib.Core.Api.InvalidCredentialException">The old password is wrong.</exception>
        /// <exception cref="UvfLib.Core.Api.InvalidVaultFileException">The masterkey file is damaged.</exception>
        public static async Task ChangeCryptomatorVaultPasswordAsync(string vaultPath, char[] oldPassword, char[] newPassword)
        {
            if (string.IsNullOrEmpty(vaultPath)) throw new ArgumentNullException(nameof(vaultPath));
            if (oldPassword == null) throw new ArgumentNullException(nameof(oldPassword));
            if (newPassword == null) throw new ArgumentNullException(nameof(newPassword));

                string masterkeyPath = Path.Combine(vaultPath, "masterkey.cryptomator");

                if (!File.Exists(masterkeyPath))
                {
                throw new FileNotFoundException($"Masterkey file not found at: {masterkeyPath}");
                }

            // Read existing masterkey content
            Common.VaultFileStore.EnsureNotTooLarge(Path.GetFileName(masterkeyPath), new FileInfo(masterkeyPath).Length);
            byte[] existingMasterkeyContent = await File.ReadAllBytesAsync(masterkeyPath);

            // TODO: Update VaultHandler to use char[] passwords
            byte[] oldPasswordBytes = System.Text.Encoding.UTF8.GetBytes(oldPassword);
            byte[] newPasswordBytes = System.Text.Encoding.UTF8.GetBytes(newPassword);
            try
            {
                // Change password using VaultHandler
                byte[] newMasterkeyContent = VaultHandler.ChangeCryptomatorV8VaultPassword(
                    existingMasterkeyContent, 
                    oldPasswordBytes, 
                    newPasswordBytes
                );

                // Write updated masterkey content
                await Common.LocalKeyFile.ReplaceAsync(masterkeyPath, newMasterkeyContent).ConfigureAwait(false);
            }
            finally
            {
                // Clear temporary password bytes from memory
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(oldPasswordBytes);
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(newPasswordBytes);
            }
        }

        #endregion
    }
}
