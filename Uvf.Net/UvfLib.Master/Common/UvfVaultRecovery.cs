using System.Globalization;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Recovery;
using UvfLib.Core.Uvf;
using UvfLib.Vault;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Writes a new <c>vault.uvf</c> from a recovery key. Nobody who could open the old file is taken over, and a new seed
    /// protects what is created from then on. All checks come before the first change.
    /// </summary>
    internal sealed class UvfVaultRecovery(IStorage storage, string vaultBasePath)
    {
        private const string FileName = VaultManager.UvfVaultFileName;

        private readonly VaultFileStore _store = new(storage, vaultBasePath);

        /// <param name="payload">The payload from the recovery key.</param>
        /// <param name="newPassword">The new admin password.</param>
        /// <param name="pins">The digests of the seeds this application has seen in the vault.</param>
        /// <param name="cancellationToken">Has no effect any more once something is written.</param>
        /// <returns>The words of the new recovery key.</returns>
        public async Task<string> RecoverAsync(
            UvfPayload payload, char[] newPassword, SeedPins pins, CancellationToken cancellationToken)
        {
            await EnsureSameVaultAsync(payload, cancellationToken).ConfigureAwait(false);
            if (!pins.AreAllIn(payload))
            {
                throw new RecoveryKeyOutdatedException();
            }

            // Read before the search: if somebody changes it from now on, maybe with a new seed, it is not replaced.
            byte[]? previous = await _store.TryReadAllBytesAsync(FileName, cancellationToken).ConfigureAwait(false);
            await EnsureNoNewerFilesAsync(payload, cancellationToken).ConfigureAwait(false);

            using UvfVaultFile file = UvfVaultFile.Restore(payload, newPassword);
            file.RotateSeed();
            byte[] content = file.Save(newPassword);
            using UvfRecoveryKey newKey = UvfRecoveryKey.FromPayload(file.Payload, file.SpecVersion);
            string words = newKey.ToWords();

            cancellationToken.ThrowIfCancellationRequested();
            await StoreAsync(previous, content).ConfigureAwait(false);
            return words;
        }

        private async Task EnsureSameVaultAsync(UvfPayload payload, CancellationToken cancellationToken)
        {
            string rootDirectoryPath;
            using (VaultHandler vault = VaultHandler.LoadUvfVault(payload, payload.SpecVersion))
            {
                rootDirectoryPath = PathNormalizer.CombineWithMountPoint(
                    vaultBasePath, PathNormalizer.NormalizeVaultDirectoryPath(vault.GetRootDirectoryPath()));
            }

            if (!await storage.DirectoryExistsAsync(rootDirectoryPath, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("The recovery key does not belong to the vault at this location.");
            }
        }

        private async Task EnsureNoNewerFilesAsync(UvfPayload payload, CancellationToken cancellationToken)
        {
            HashSet<int> seedIds = payload.Seeds.Keys.Select(SeedId.Parse).ToHashSet();
            (long count, IReadOnlyList<string> examples) = await new UvfSeedIdScan(storage, vaultBasePath)
                .FindUnknownAsync(seedIds, cancellationToken).ConfigureAwait(false);
            if (count > 0)
            {
                throw new RecoveryKeyOutdatedException(count, examples);
            }
        }

        private async Task StoreAsync(byte[]? previous, byte[] content)
        {
            if (previous is not null)
            {
                string time = DateTime.UtcNow.ToString(VaultManager.BackupTimestampFormat, CultureInfo.InvariantCulture);
                await _store.WriteAllBytesAsync($"{FileName}.{time}.bak", previous, CancellationToken.None).ConfigureAwait(false);
            }

            await _store.RecoverAsync(FileName, previous, content).ConfigureAwait(false);
        }
    }
}
