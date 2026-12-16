using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master;

namespace UvfLib.Tests.Uvf;

/// <summary>The logger given to the manager gets what the storage layer reports, with encrypted names only.</summary>
[TestClass]
public class VaultManagerLoggerTests
{
    private const string Password = "logger-pass-123";
    private const string Secret = "secret";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Operations_FailingAndSkipping_LogCiphertextNamesOnly(bool isLoaded)
    {
        using var directory = new TempDirectory();
        var logger = new RecordingLogger();
        VaultManager vault = await VaultManager.CreateUvfVaultAsync(directory.Path, Password.ToCharArray(), logger: logger);
        if (isLoaded)
        {
            vault.Dispose();
            vault = await VaultManager.LoadUvfVaultAsync(directory.Path, Password.ToCharArray(), logger: logger);
        }

        using VaultManager opened = vault;
        string longName = Secret + new string('x', 200);
        await opened.CreateDirectoryAsync("/" + Secret);
        await opened.WriteAllBytesAsync("/" + longName, new byte[] { 1 });
        string sidecar = directory.Files().Single(path => path.EndsWith(".original.uvf", StringComparison.Ordinal));
        File.WriteAllText(sidecar, Secret);
        foreach (string folder in directory.Files().Where(path => path.EndsWith("dir.uvf", StringComparison.Ordinal)))
        {
            File.WriteAllBytes(folder, new byte[10]);
        }

        await opened.ListDirectoryAsync("/");
        string inner = $"/{Secret}/{Secret}";
        Func<Task>[] operations =
        {
            () => opened.ListDirectoryAsync("/" + Secret),
            () => opened.CreateDirectoryAsync(inner),
            () => opened.DeleteDirectoryAsync(inner),
            () => opened.DeleteFileAsync(inner),
            () => opened.MoveAsync(inner, "/x", overwrite: true),
            () => opened.ReadAllBytesAsync(inner),
            () => opened.WriteAllBytesAsync(inner, new byte[] { 1 }),
        };
        foreach (Func<Task> operation in operations)
        {
            try
            {
                await operation();
                Assert.Fail("No exception.");
            }
            catch (IOException)
            {
                // What the caller gets may name the path the caller gave.
            }
        }

        await opened.DeleteDirectoryAsync("/" + Secret);
        string log = string.Join("\n", logger.Entries);
        StringAssert.Contains(log, Path.GetFileName(sidecar).Replace(".original", ".shortened", StringComparison.Ordinal));
        Assert.IsFalse(log.Contains(Secret, StringComparison.Ordinal), log);
        Assert.IsFalse(log.Contains(Password, StringComparison.Ordinal), log);
    }
}
