using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using UvfLib.Master;
using UvfLib.Tests.integration;

namespace UvfLib.Tests.Uvf;

/// <summary>A folder with a vault whose storage can fail, and what can be found in it.</summary>
internal sealed class VaultFolder : IDisposable
{
    public const string AdminPassword = "admin password";
    public const string BobPassword = "bob's password";

    private readonly TempDirectory _directory;

    private VaultFolder(IStorage storage, RecordingStorageProxy recorder, TempDirectory directory)
    {
        _directory = directory;
        Storage = storage;
        Recorder = recorder;
    }

    public static char[] Admin => AdminPassword.ToCharArray();

    public static char[] Bob => BobPassword.ToCharArray();

    public IStorage Storage { get; }

    public RecordingStorageProxy Recorder { get; }

    public string Path => _directory.Path;

    public string VaultFile => _directory.VaultFile;

    public string[] TemporaryFiles => Directory.GetFiles(Path, "vault.uvf.*.tmp").Order(StringComparer.Ordinal).ToArray();

    public static async Task<VaultFolder> CreateAsync()
    {
        var directory = new TempDirectory();
        (IStorage storage, RecordingStorageProxy recorder) = await OpenAnotherStorageAsync(directory.Path);
        return new VaultFolder(storage, recorder, directory);
    }

    /// <summary>A second way to the same folder, like that of another process.</summary>
    public static async Task<(IStorage Storage, RecordingStorageProxy Recorder)> OpenAnotherStorageAsync(string path)
    {
        IStorage storage = RecordingStorageProxy.Wrap(
            await StorageFactory.CreateInitializedLocalStorageAsync(path), out RecordingStorageProxy recorder);
        return (storage, recorder);
    }

    public Task<VaultManager> CreateVaultAsync() => VaultManager.CreateUvfVaultAsync(Storage, Admin, "/");

    public Task<VaultManager> LoadAsync(char[]? password = null, SeedPins? pins = null)
        => VaultManager.LoadUvfVaultAsync(Path, password ?? Admin, pins: pins);

    /// <summary>Puts a file there like an interrupted save does.</summary>
    public string AddTemporaryFile(byte[] content)
    {
        string path = $"{VaultFile}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>
    /// Every move deletes the old file. Those before <paramref name="firstSuccess"/> then fail, as if the connection
    /// broke before the rename.
    /// </summary>
    public void FailAfterDeleting(int firstSuccess, Action? onFailure = null)
    {
        int moves = 0;
        Recorder.BeforeCall = member =>
        {
            if (member == nameof(IStorage.MoveAsync) && ++moves < firstSuccess)
            {
                File.Delete(VaultFile);
                onFailure?.Invoke();
                throw new IOException("The connection was lost.");
            }
        };
    }

    /// <summary>The seeds must not be lost: a file in the folder opens with the admin password.</summary>
    public void AssertVaultIsThere(string password = AdminPassword)
        => Assert.IsTrue(Directory.GetFiles(Path, "vault.uvf*").Any(file => Opens(file, password)), "No file opens any more.");

    public void Dispose() => _directory.Dispose();

    private static bool Opens(string file, string password)
    {
        try
        {
            using var key = new PasswordKey(password.ToCharArray());
            UvfVaultFile.Open(File.ReadAllBytes(file), key, SeedPins.None).Dispose();
            return true;
        }
        catch (CryptoException)
        {
            return false;
        }
    }
}
