using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Opens <c>vault.uvf</c>, and first puts it in place if a crash interrupted <see cref="VaultFileReplacement"/> after
    /// the old file was deleted. Everything that opens a vault file goes through here.
    /// </summary>
    /// <remarks>
    /// Files of interrupted saves are only looked at while vault.uvf is missing. One is put in place only if it is
    /// certainly the latest: it opens with the key and has all pinned seeds, and every other one lacks a pinned seed.
    /// A file that does not open with the key blocks the choice, because it can be a later one, from which just this user
    /// was removed. An incomplete one always blocks it for the same reason: a computer that lost its power can have lost
    /// a part of the latest file, and pins from before that save accept the older ones too. The number of seeds says nothing either: a save that failed can have added one.
    /// </remarks>
    internal sealed class VaultFileReader(VaultFileStore store, IRecipientKey key, SeedPins pins, string? expectedRecipient)
    {
        private const string FileName = VaultManager.UvfVaultFileName;

        /// <summary>Reads and decrypts the vault file. The caller disposes it.</summary>
        /// <param name="known">The content the file must have, or null.</param>
        /// <param name="cancellationToken">Cancels reading.</param>
        /// <exception cref="VaultFileChangedException">The content is not <paramref name="known"/>.</exception>
        /// <exception cref="VaultFileMissingException">
        /// There are files of interrupted saves, but none of them is certainly the latest.
        /// </exception>
        /// <exception cref="FileNotFoundException">There is neither a vault file nor one of an interrupted save.</exception>
        public async Task<(byte[] Content, UvfVaultFile File)> OpenAsync(byte[]? known, CancellationToken cancellationToken)
        {
            byte[] content = await store.TryReadAllBytesAsync(FileName, cancellationToken).ConfigureAwait(false)
                ?? await FinishInterruptedSaveAsync(cancellationToken).ConfigureAwait(false);
            if (known is not null && !content.AsSpan().SequenceEqual(known))
            {
                throw new VaultFileChangedException();
            }

            return (content, Open(content));
        }

        private UvfVaultFile Open(byte[] content) => UvfVaultFile.Open(content, key, pins, expectedRecipient);

        // Returns the content of vault.uvf, which exists afterwards.
        private async Task<byte[]> FinishInterruptedSaveAsync(CancellationToken cancellationToken)
        {
            // A saver in this process is done when the lock is free.
            using IDisposable entered = await store.LockAsync(cancellationToken).ConfigureAwait(false);
            byte[]? current = await store.TryReadAllBytesAsync(FileName, cancellationToken).ConfigureAwait(false);
            if (current is not null)
            {
                return current;
            }

            IReadOnlyList<string> names = await store.ListTemporaryFilesAsync(FileName, cancellationToken).ConfigureAwait(false);
            (string? latest, Exception? error) = await FindLatestAsync(names, cancellationToken).ConfigureAwait(false);

            // One elsewhere may have finished in the meantime.
            current = await store.TryReadAllBytesAsync(FileName, cancellationToken).ConfigureAwait(false);
            if (current is not null)
            {
                return current;
            }

            if (latest is null)
            {
                throw error!;
            }

            try
            {
                await store.MoveAsync(latest, FileName, overwrite: false).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex; // the saver or another reader may have been faster
            }

            return await store.TryReadAllBytesAsync(FileName, CancellationToken.None).ConfigureAwait(false)
                ?? throw new IOException($"{FileName} is missing, and {latest}, which holds the vault file, could not be renamed.", error);
        }

        private async Task<(string? Latest, Exception? Error)> FindLatestAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
        {
            if (names.Count == 0)
            {
                return (null, new FileNotFoundException($"Vault file not found: {FileName}", FileName));
            }

            var qualified = new List<string>();
            InvalidCredentialException? wrongKey = null;
            bool hasOpened = false;
            bool hasUnknown = false;
            var incomplete = new List<string>();
            foreach (string name in names)
            {
                byte[]? content;
                try
                {
                    content = await store.TryReadAllBytesAsync(name, cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidVaultFileException)
                {
                    incomplete.Add(name); // too large to be one
                    continue;
                }

                if (content is null)
                {
                    continue; // moved meanwhile
                }

                if (!UvfVaultFile.HasValidForm(content))
                {
                    incomplete.Add(name);
                    continue;
                }

                try
                {
                    Open(content).Dispose();
                    qualified.Add(name);
                }
                catch (InvalidCredentialException ex)
                {
                    wrongKey = ex;
                }
                catch (VaultFileRolledBackException)
                {
                    hasOpened = true; // certainly an older one
                }
                catch (Exception ex) when (ex is InvalidVaultFileException or RecipientSearchLimitException)
                {
                    hasUnknown = true;
                }
            }

            if (qualified.Count == 1 && wrongKey is null && !hasUnknown && incomplete.Count == 0)
            {
                return (qualified[0], null);
            }

            bool isOnlyTheKeyWrong = wrongKey is not null && qualified.Count == 0 && !hasOpened && !hasUnknown;
            return (null, isOnlyTheKeyWrong ? wrongKey : new VaultFileMissingException(names, incomplete));
        }
    }
}
