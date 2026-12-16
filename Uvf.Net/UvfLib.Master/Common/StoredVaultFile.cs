using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// What is known about the stored <c>vault.uvf</c>. It contains no secrets and never changes: every edit opens the
    /// file anew and, only once the new one is stored, gives a new object. So a failed edit leaves nothing behind.
    /// </summary>
    internal sealed class StoredVaultFile
    {
        private const string FileName = VaultManager.UvfVaultFileName;

        private readonly byte[] _content;

        private StoredVaultFile(byte[] content, UvfVaultFile file)
        {
            _content = content;
            Users = file.Users;
            SeedDigests = file.SeedDigests;
        }

        public IReadOnlyList<VaultRecipient> Users { get; }

        public IReadOnlyList<byte[]> SeedDigests { get; }

        /// <summary>Creates the file of a new vault. An existing one is never replaced.</summary>
        /// <exception cref="IOException">There is a vault file already, or the storage failed.</exception>
        public static async Task<(StoredVaultFile Stored, UvfPayload Payload)> CreateAsync(
            VaultFileStore store, UvfVaultOptions options, char[] adminPassword, CancellationToken cancellationToken)
        {
            await store.EnsureMissingAsync(FileName, cancellationToken).ConfigureAwait(false);
            using UvfVaultFile file = UvfVaultFile.Create(options, adminPassword);
            byte[] content = file.Save(adminPassword);
            await store.CreateAsync(FileName, content, cancellationToken).ConfigureAwait(false);
            return (new StoredVaultFile(content, file), file.Payload);
        }

        /// <summary>Reads and decrypts the file once.</summary>
        public static async Task<(StoredVaultFile Stored, UvfPayload Payload)> OpenAsync(
            VaultFileStore store, IRecipientKey key, SeedPins pins, string? expectedRecipient, CancellationToken cancellationToken)
        {
            byte[] content = await store.ReadAllBytesAsync(FileName, cancellationToken).ConfigureAwait(false);
            using UvfVaultFile file = UvfVaultFile.Open(content, key, pins, expectedRecipient);
            return (new StoredVaultFile(content, file), file.Payload);
        }

        /// <summary>Like <see cref="OpenAsync(VaultFileStore, IRecipientKey, SeedPins, string, CancellationToken)"/>, with a password.</summary>
        public static async Task<(StoredVaultFile Stored, UvfPayload Payload)> OpenAsync(
            VaultFileStore store, char[] password, SeedPins pins, string? expectedRecipient, CancellationToken cancellationToken)
        {
            using var key = new PasswordKey(password);
            return await OpenAsync(store, key, pins, expectedRecipient, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Changes the file that this object describes.</summary>
        /// <exception cref="VaultFileChangedException">The stored file is another one now.</exception>
        public Task<(StoredVaultFile Stored, UvfPayload Payload)> EditAsync(
            VaultFileStore store, VaultFileEdit edit, CancellationToken cancellationToken)
            => EditAsync(store, edit, new SeedPins(SeedDigests), _content, cancellationToken);

        /// <summary>Changes the file, whatever is stored now.</summary>
        public static Task<(StoredVaultFile Stored, UvfPayload Payload)> EditAsync(
            VaultFileStore store, VaultFileEdit edit, SeedPins pins, CancellationToken cancellationToken)
            => EditAsync(store, edit, pins, known: null, cancellationToken);

        private static async Task<(StoredVaultFile Stored, UvfPayload Payload)> EditAsync(
            VaultFileStore store, VaultFileEdit edit, SeedPins pins, byte[]? known, CancellationToken cancellationToken)
        {
            byte[] current = await store.ReadAllBytesAsync(FileName, cancellationToken).ConfigureAwait(false);
            if (known is not null && !current.AsSpan().SequenceEqual(known))
            {
                throw new VaultFileChangedException();
            }

            using var key = new PasswordKey(edit.AdminPassword);
            using UvfVaultFile file = UvfVaultFile.Open(current, key, pins);
            edit.Change(file);
            byte[] next = file.Save(edit.NewAdminPassword ?? edit.AdminPassword);
            await store.ReplaceAsync(FileName, current, next, cancellationToken).ConfigureAwait(false);
            return (new StoredVaultFile(next, file), file.Payload);
        }
    }
}
