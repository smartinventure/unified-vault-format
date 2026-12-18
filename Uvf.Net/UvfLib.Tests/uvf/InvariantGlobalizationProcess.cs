using System.Diagnostics;
using UvfLib.Core.Uvf;
using UvfLib.Master;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// Runs a command in a child process in which .NET works without ICU. The mode is fixed when a process starts, so it
/// cannot be tested within the test run itself.
/// </summary>
internal static class InvariantGlobalizationProcess
{
    public const string CheckCommand = "check-normalization";
    public const string CreateUvfCommand = "create-uvf";
    public const string LoadUvfCommand = "load-uvf";
    public const string LoadUvfWithKeyCommand = "load-uvf-with-key";
    public const string RecoverUvfCommand = "recover-uvf";
    public const string CryptomatorCommand = "create-and-load-cryptomator";
    public const string KeyUser = "alice";
    public const string Password = "invariant-pass-123";
    public const string Success = "OK";

    private const int TimeoutMilliseconds = 60_000;

    /// <summary>Returns <see cref="Success"/>, or the type and message of the exception the command ended with.</summary>
    public static string Run(params string[] command)
    {
        var start = new ProcessStartInfo(FindDotnet()) { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add(typeof(InvariantGlobalizationProcess).Assembly.Location);
        foreach (string argument in command)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeoutMilliseconds))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"The child process for {command[0]} did not end.");
        }

        return output.GetAwaiter().GetResult().Trim();
    }

    /// <summary>The child's side: runs the command and prints its result.</summary>
    public static async Task ExecuteAsync(string[] command)
    {
        try
        {
            await (command[0] switch
            {
                CheckCommand => Task.Run(UvfName.EnsureNormalizationAvailable),
                CreateUvfCommand => VaultManager.CreateUvfVaultAsync(command[1], Password.ToCharArray()),
                LoadUvfCommand => VaultManager.LoadUvfVaultAsync(command[1], Password.ToCharArray()),
                LoadUvfWithKeyCommand => VaultManager.LoadUvfVaultWithEncryptedKeyAsync(
                    command[1], Convert.FromBase64String(command[2]), Password.ToCharArray(), KeyUser),
                RecoverUvfCommand => RecoverUvfAsync(command[1], command[2]),
                CryptomatorCommand => CreateAndLoadCryptomatorAsync(command[1]),
                _ => throw new ArgumentException($"Unknown command {command[0]}"),
            });
            Console.WriteLine(Success);
        }
        catch (Exception exception)
        {
            Console.WriteLine($"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private static async Task RecoverUvfAsync(string directory, string recoveryKey)
    {
        using var storage = await StorageFactory.CreateInitializedLocalStorageAsync(directory);
        await VaultManager.RecoverUvfVaultAsync(storage, VaultManager.StorageRoot, recoveryKey, Password.ToCharArray());
    }

    private static async Task CreateAndLoadCryptomatorAsync(string directory)
    {
        (await VaultManager.CreateCryptomatorVaultAsync(directory, Password.ToCharArray())).Dispose();
        (await VaultManager.LoadCryptomatorVaultAsync(directory, Password.ToCharArray())).Dispose();
    }

    /// <summary>The dotnet host of this run; on Windows tests run in testhost.exe instead, and dotnet is on the PATH.</summary>
    private static string FindDotnet()
    {
        string? current = Environment.ProcessPath;
        return Path.GetFileNameWithoutExtension(current) == "dotnet" ? current! : "dotnet";
    }
}
