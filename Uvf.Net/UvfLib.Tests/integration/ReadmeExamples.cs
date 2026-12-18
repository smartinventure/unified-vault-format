using UvfLib.Core.Jwe;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The C# examples of README.md. <see cref="ReadmeExamplesTests"/> checks that every C# block of the README appears
    /// here, so that they compile, and runs them.
    /// </summary>
    internal static class ReadmeExamples
    {
        public static async Task<IReadOnlyList<byte[]>> CreateAsync(string vaultFolder, char[] adminPassword)
        {
            using VaultManager vault = await VaultManager.CreateUvfVaultAsync(vaultFolder, adminPassword);
            await vault.CreateDirectoryAsync("/notes");
            await vault.WriteAllTextAsync("/notes/hello.txt", "Hello, vault");
            string text = await vault.ReadAllTextAsync("/notes/hello.txt");
            List<string> names = (await vault.ListDirectoryAsync("/notes")).Select(entry => entry.Filename).ToList();
            await vault.DeleteFileAsync("/notes/hello.txt");
            await vault.DeleteEmptyDirectoryAsync("/notes"); // DirectoryNotEmptyException if anything is left in it

            // Store these outside the vault's folder, where nobody who can write there can change them.
            return vault.SeedDigests;
        }

        public static async Task<IReadOnlyList<byte[]>> OpenAsync(string vaultFolder, char[] password, IReadOnlyList<byte[]> storedPins)
        {
            // VaultFileRolledBackException: vault.uvf is older than the one seen last time, or forged.
            using VaultManager vault = await VaultManager.LoadUvfVaultAsync(vaultFolder, password, pins: new SeedPins(storedPins));
            byte[] content = await vault.ReadAllBytesAsync("/photo.jpg");

            // Another application may have added a seed: store the digests again.
            return vault.SeedDigests;
        }

        public static async Task<IReadOnlyList<byte[]>> ShareAsync(string vaultFolder, char[] adminPassword, IReadOnlyList<byte[]> storedPins)
        {
            // Bob creates a key pair, keeps the private key and sends the public key to the admin.
            (byte[] bobPublicKey, byte[] bobPrivateKey) = VaultManager.GenerateUserKeyPair("bob's key password".ToCharArray());
            string fingerprintBobReads = VaultRecipient.FingerprintOf(bobPublicKey);

            IReadOnlyList<byte[]> pins = await VaultManager.AddPublicKeyUserAsync(
                vaultFolder, adminPassword, "bob", bobPublicKey, new SeedPins(storedPins));
            pins = await VaultManager.AddUserToVaultAsync(
                vaultFolder, adminPassword, "carol", "carol's password".ToCharArray(), new SeedPins(pins));

            // Bob reads his fingerprint to the admin over the phone, and the admin compares it with the list.
            IReadOnlyList<VaultRecipient> users = await VaultManager.GetVaultUsersAsync(vaultFolder, adminPassword, new SeedPins(pins));
            if (!users.Any(user => user.UserId == "bob" && user.Fingerprint == fingerprintBobReads))
            {
                throw new InvalidOperationException("Bob's key in the vault is not the one Bob has.");
            }

            return pins;
        }

        public static async Task<IReadOnlyList<byte[]>> RemoveAsync(
            string vaultFolder, char[] adminPassword, char[] newAdminPassword, IReadOnlyList<byte[]> storedPins)
        {
            // Removing a user adds a seed: files created from now on can't be read with the old keys.
            IReadOnlyList<byte[]> pins = await VaultManager.RemoveUserFromVaultAsync(
                vaultFolder, adminPassword, "carol", new SeedPins(storedPins));

            // If Carol may know the admin password, use ReplaceCompromisedUvfAdminPasswordAsync instead.
            pins = await VaultManager.ChangeUvfAdminPasswordAsync(vaultFolder, adminPassword, newAdminPassword, new SeedPins(pins));

            // Check that nobody else is in the list now.
            IReadOnlyList<VaultRecipient> users = await VaultManager.GetVaultUsersAsync(vaultFolder, newAdminPassword, new SeedPins(pins));
            return pins;
        }

        public static async Task<string> CreateRecoveryKeyAsync(string vaultFolder, char[] adminPassword, IReadOnlyList<byte[]> storedPins)
        {
            using VaultManager vault = await VaultManager.LoadUvfVaultAsync(vaultFolder, adminPassword, pins: new SeedPins(storedPins));
            string recoveryKey = await vault.CreateRecoveryKeyAsync(adminPassword);
            return RecoveryKeyDocument.Create("Photos", recoveryKey, DateTimeOffset.Now);
        }

        public static async Task CreateCryptomatorAsync(string vaultFolder, char[] password)
        {
            using VaultManager vault = await VaultManager.CreateCryptomatorVaultAsync(vaultFolder, password);
            await vault.WriteAllTextAsync("/hello.txt", "Hello, Cryptomator");
        }
    }
}
