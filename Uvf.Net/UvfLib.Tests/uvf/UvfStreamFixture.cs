using System.Text;
using UvfLib.Vault;

namespace UvfLib.Tests.Uvf;

/// <summary>A loaded UVF vault and short-hands for encrypting and decrypting single files with it.</summary>
internal sealed class UvfStreamFixture : IDisposable
{
    public const int HeaderSize = 68;
    public const int Block = 32740;
    public const int BlockOnDisk = 32768;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"uvf-eof-{Guid.NewGuid():N}");

    public UvfStreamFixture()
    {
        Directory.CreateDirectory(_directory);
        string vaultFile = Path.Combine(_directory, "vault.uvf");
        byte[] password = Encoding.UTF8.GetBytes("eof-pass-123");
        VaultHandler.CreateNewUvfVault(vaultFile, password, encryptFilenames: true);
        Vault = VaultHandler.LoadUvfVault(File.ReadAllBytes(vaultFile), password);
    }

    public VaultHandler Vault { get; }

    public string NewFilePath() => Path.Combine(_directory, Guid.NewGuid().ToString("N"));

    /// <summary>The sequential or the random-write encrypting stream over <paramref name="output"/>, which stays open.</summary>
    public Stream OpenWriter(Stream output, bool randomWrite) => randomWrite
        ? Vault.GetRandomWriteEncryptingStream(output, existingHeader: null, leaveOpen: true)
        : Vault.GetEncryptingStream(output, leaveOpen: true);

    public byte[] Encrypt(byte[] cleartext, bool randomWrite = false)
    {
        var output = new MemoryStream();
        using (Stream writer = OpenWriter(output, randomWrite))
        {
            writer.Write(cleartext);
        }

        return output.ToArray();
    }

    public byte[] Decrypt(byte[] ciphertext) => ReadAll(new MemoryStream(ciphertext));

    public byte[] ReadAll(Stream ciphertext)
    {
        using Stream reader = Vault.GetDecryptingStream(ciphertext);
        var cleartext = new MemoryStream();
        reader.CopyTo(cleartext);
        Assert(reader.Length == cleartext.Length, "the stream delivered another length than it reports");
        return cleartext.ToArray();
    }

    public static byte[] Data(int length)
    {
        var data = new byte[length];
        new Random(length).NextBytes(data);
        return data;
    }

    public void Dispose()
    {
        Vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
