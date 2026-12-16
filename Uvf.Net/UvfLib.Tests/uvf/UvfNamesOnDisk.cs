using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.V3;
using UvfLib.Master.Decorators;
using UvfLib.Vault;

namespace UvfLib.Tests.Uvf;

/// <summary>A UVF vault in a temp folder that logs, and into whose root entries with any name can be put.</summary>
internal sealed class UvfNamesOnDisk : IAsyncDisposable
{
    private readonly string _directory;
    private readonly VaultHandler _vault;
    private readonly UVFMasterkey _masterkey;

    private UvfNamesOnDisk(string directory, IStorage localStorage, VaultHandler vault, UVFMasterkey masterkey)
    {
        _directory = directory;
        _vault = vault;
        _masterkey = masterkey;
        Storage = new UvfStorageDecorator(localStorage, vault, logger: Logger, vaultBasePath: "/");
    }

    public RecordingLogger Logger { get; } = new();

    public UvfStorageDecorator Storage { get; }

    private string RootContentDirectory => Path.Combine(_directory, _vault.GetRootDirectoryPath());

    public static async Task<UvfNamesOnDisk> CreateAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"uvf-names-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        using UvfVaultFile vaultFile = VaultFiles.Create();
        UvfPayload payload = vaultFile.Payload;

        var vault = new UvfNamesOnDisk(
            directory,
            await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(directory),
            VaultHandler.LoadUvfVault(payload, payload.SpecVersion),
            new UVFMasterkeyImpl(payload, payload.SpecVersion));
        await vault.Storage.CreateDirectoryAsync("/");
        return vault;
    }

    public string[] StoredNames() => Directory.GetFileSystemEntries(RootContentDirectory).Select(path => Path.GetFileName(path)).ToArray();

    /// <summary>Encrypts the bytes as a name in the root directory, without any of the checks.</summary>
    public string EncryptUnchecked(byte[] name) => RawNameEncryptor.Encrypt(_masterkey, _vault.GetRootDirectoryMetadata(), name);

    /// <summary>Gives a copy of the stored file or directory another ciphertext name.</summary>
    public void CopyStoredEntry(string cleartextName, string ciphertextName)
    {
        string source = Path.Combine(RootContentDirectory, _vault.EncryptFilename(cleartextName, _vault.GetRootDirectoryMetadata()));
        string destination = Path.Combine(RootContentDirectory, ciphertextName);
        if (File.Exists(source))
        {
            File.Copy(source, destination);
            return;
        }

        Directory.CreateDirectory(destination);
        File.Copy(Path.Combine(source, "dir.uvf"), Path.Combine(destination, "dir.uvf"));
    }

    public ValueTask DisposeAsync()
    {
        Storage.Dispose();
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
        return ValueTask.CompletedTask;
    }
}
