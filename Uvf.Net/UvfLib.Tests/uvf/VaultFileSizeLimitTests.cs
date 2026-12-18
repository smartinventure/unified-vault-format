using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Master;
using StorageLib.Abstractions;
using UvfLib.Master.Common;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// The files that hold the keys are read whole into memory. One that a damaged file system or a crafted stick reports as
/// huge is refused before anything is allocated, as a vault error that names it.
/// </summary>
[TestClass]
public class VaultFileSizeLimitTests
{
    private const long Huge = 3L * 1024 * 1024 * 1024;
    private const long Large = 600L * 1024 * 1024;

    // Far less than any of the sizes above.
    private const long AllocationLimit = 64L * 1024 * 1024;

    private static char[] Password => "password".ToCharArray();

    [TestMethod]
    public async Task LoadUvfVault_HugeVaultFile_RefusedNamingIt()
    {
        using var directory = new TempDirectory();
        MakeSparse(directory.VaultFile, Huge);

        InvalidVaultFileException error = await AssertRefusedAsync<InvalidVaultFileException>(
            () => VaultManager.LoadUvfVaultAsync(directory.Path, "password".ToCharArray()));

        StringAssert.Contains(error.Message, "vault.uvf");
    }

    [TestMethod]
    public async Task LoadUvfVault_LargeLeftoverOfASave_CountsAsIncomplete()
    {
        using var directory = new TempDirectory();
        string leftover = $"{directory.VaultFile}.{Guid.NewGuid():N}.tmp";
        MakeSparse(leftover, Large);

        VaultFileMissingException error = await AssertRefusedAsync<VaultFileMissingException>(
            () => VaultManager.LoadUvfVaultAsync(directory.Path, "password".ToCharArray()));

        StringAssert.Contains(error.Message, Path.GetFileName(leftover));
    }

    [TestMethod]
    public async Task CreateUvfVault_LargeLeftoverOfASave_CountsAsIncomplete()
    {
        using var directory = new TempDirectory();
        string leftover = $"{directory.VaultFile}.{Guid.NewGuid():N}.tmp";
        MakeSparse(leftover, Large);

        IOException error = await AssertRefusedAsync<IOException>(() => VaultManager.CreateUvfVaultAsync(directory.Path, Password));

        Assert.IsInstanceOfType<VaultFileMissingException>(error.InnerException);
        StringAssert.Contains(error.Message, Path.GetFileName(leftover));
        Assert.AreEqual(1, directory.Files().Length);
    }

    [TestMethod]
    [DataRow("load", "masterkey.cryptomator")]
    [DataRow("recovery key", "masterkey.cryptomator")]
    [DataRow("recover", "vault.cryptomator")]
    [DataRow("backup", "masterkey.cryptomator")]
    [DataRow("backup", "vault.cryptomator")]
    public async Task Cryptomator_HugeKeyFile_RefusedNamingIt(string operation, string fileName)
    {
        using var directory = new TempDirectory();
        using (await VaultManager.CreateCryptomatorVaultAsync(directory.Path, Password))
        {
        }

        IStorage storage = await StorageFactory.CreateInitializedLocalStorageAsync(directory.Path);
        string words = await VaultManager.CreateCryptomatorRecoveryKeyAsync(storage, "/", Password);
        string file = Path.Combine(directory.Path, fileName);
        File.Delete(file);
        MakeSparse(file, Huge);

        Exception error = await AssertRefusedAsync<Exception>(operation switch
        {
            "load" => () => VaultManager.LoadCryptomatorVaultAsync(directory.Path, Password),
            "recovery key" => () => VaultManager.CreateCryptomatorRecoveryKeyAsync(storage, "/", Password),
            "recover" => () => VaultManager.RecoverCryptomatorVaultAsync(storage, "/", words, "new password".ToCharArray()),
            _ => () => VaultManager.BackupVaultFilesAsync(directory.Path, Path.Combine(directory.Path, "backup")),
        });

        InvalidVaultFileException refused = Chain(error).OfType<InvalidVaultFileException>().FirstOrDefault()
            ?? throw new AssertFailedException(error.ToString());
        StringAssert.Contains(refused.Message, fileName);
    }

    [TestMethod]
    public async Task ReadAllBytes_JustBelowTheLimit_Read()
    {
        using var directory = new TempDirectory();
        File.WriteAllBytes(directory.VaultFile, new byte[VaultFileStore.MaxFileSize]);
        (IStorage storage, _) = await VaultFolder.OpenAnotherStorageAsync(directory.Path);

        byte[] content = await new VaultFileStore(storage, "/").ReadAllBytesAsync("vault.uvf");

        Assert.AreEqual(VaultFileStore.MaxFileSize, content.Length);
    }

    private static async Task<T> AssertRefusedAsync<T>(Func<Task> action) where T : Exception
    {
        long before = GC.GetTotalAllocatedBytes(precise: true);
        T? error = null;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            error = ex as T ?? throw new AssertFailedException($"Expected {typeof(T).Name}: {ex}");
        }

        Assert.IsNotNull(error, "Nothing was thrown.");
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        Assert.IsTrue(allocated < AllocationLimit, $"{allocated} bytes were allocated.");
        return error;
    }

    private static void MakeSparse(string path, long size)
    {
        using var stream = new FileStream(path, FileMode.CreateNew);
        stream.SetLength(size);
    }

    private static IEnumerable<Exception> Chain(Exception? error)
    {
        for (; error is not null; error = error.InnerException)
        {
            yield return error;
        }
    }
}
