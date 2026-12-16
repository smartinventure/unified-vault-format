namespace UvfLib.Tests.Uvf;

/// <summary>A new directory, which is deleted at the end.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"uvf-test-{Guid.NewGuid():N}");

    public string VaultFile => System.IO.Path.Combine(Path, "vault.uvf");

    public string[] Files() => Directory.GetFiles(Path, "*", SearchOption.AllDirectories);

    public void CopyFrom(string source)
    {
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = System.IO.Path.Combine(Path, System.IO.Path.GetRelativePath(source, file));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
