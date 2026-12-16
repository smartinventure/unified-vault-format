using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;
using UvfLib.Master;

namespace UvfLib.Tests.Uvf;

/// <summary>Names are normalized before encryption and checked strictly on both sides (implementation-notes.md, "File Names").</summary>
[TestClass]
public class UvfNameTests
{
    private const string Composed = "Caf\u00E9";
    private const string Decomposed = "Cafe\u0301";

    private static readonly UVFMasterkeyImpl Masterkey = SpecVectors.Load(2).CreateMasterkey();
    private static readonly DirectoryMetadataImpl Parent = new(Masterkey.GetInitialRevision(), Masterkey.GetRootDirId());

    private static FileNameCryptorImpl Cryptor => new(Masterkey, RandomNumberGenerator.Create(), Parent.SeedId);

    // Not DataRows: a test name with a NUL or a lone surrogate breaks the test report.
    private static readonly string[] InvalidNames = { "", ".", "..", "a/b", "/", "a\0b", "a\uD800", "\uDC00b" };

    [TestMethod]
    public void DecryptFilename_InvalidName_Throws()
    {
        // The last two names have no UTF-8 form. Byte sequences that are not valid UTF-8 stand in for them.
        IEnumerable<byte[]> names = InvalidNames[..^2].Append(Decomposed).Select(Encoding.UTF8.GetBytes)
            .Append(new byte[] { (byte)'a', 0xFF })
            .Append(new byte[] { 0xC0, 0xAF }) // overlong "/"
            .Append(new byte[] { 0xED, 0xA0, 0x80 }); // U+D800

        foreach (byte[] name in names)
        {
            string ciphertextName = RawNameEncryptor.Encrypt(Masterkey, Parent, name);

            var exception = Assert.ThrowsException<InvalidNameException>(
                () => Cryptor.DecryptFilename(ciphertextName, Parent.GetDirIdBytes()), Convert.ToHexString(name));

            // The message of the decoder would quote the bytes it could not decode.
            Assert.IsNull(exception.InnerException);
        }
    }

    [TestMethod]
    public void EncryptFilename_InvalidName_Throws()
    {
        foreach (string name in InvalidNames)
        {
            Assert.ThrowsException<InvalidNameException>(
                () => Cryptor.EncryptFilename(name, Parent.GetDirIdBytes()), Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(name)));
        }
    }

    [TestMethod]
    public void DecryptFilename_NonCanonicalEncoding_Throws()
    {
        string valid = Cryptor.EncryptFilename("ab", Parent.GetDirIdBytes()); // 18 bytes, no trailing bits
        string withTrailingBits = Cryptor.EncryptFilename("a", Parent.GetDirIdBytes()); // 17 bytes, 2 unused bits
        string encoded = valid[..^RawNameEncryptor.Extension.Length];
        string encodedWithTrailingBits = withTrailingBits[..^RawNameEncryptor.Extension.Length];

        string[] rejected =
        {
            encodedWithTrailingBits + "=",
            encoded + " ",
            " " + encoded,
            encoded.Insert(4, "\n"),
            "+" + encoded[1..],
            "/" + encoded[1..],
            encodedWithTrailingBits[..^1] + (char)(encodedWithTrailingBits[^1] + 1),
            "",
            "AAAA", // canonical, but shorter than the SIV
        };
        foreach (string text in rejected)
        {
            Assert.ThrowsException<InvalidCiphertextException>(
                () => Cryptor.DecryptFilename(text + RawNameEncryptor.Extension, Parent.GetDirIdBytes()), text);
        }
    }

    [TestMethod]
    [DataRow(".UVF")]
    [DataRow(".c9r")]
    [DataRow("")]
    [DataRow(".uvf ")]
    public void DecryptFilename_OtherExtension_Throws(string extension)
    {
        string valid = Cryptor.EncryptFilename("File.txt", Parent.GetDirIdBytes());
        string renamed = valid[..^RawNameEncryptor.Extension.Length] + extension;

        Assert.ThrowsException<ArgumentException>(() => Cryptor.DecryptFilename(renamed, Parent.GetDirIdBytes()));
    }

    [TestMethod]
    public void NameCryptor_WithoutDirectoryId_IsNotSupported()
    {
        FileNameCryptor cryptor = Cryptor;

        Assert.ThrowsException<NotSupportedException>(() => cryptor.EncryptFilename("File.txt"));
        Assert.ThrowsException<NotSupportedException>(() => cryptor.EncryptFilename("File.txt", "prefix"));
        Assert.ThrowsException<NotSupportedException>(() => cryptor.DecryptFilename("AAAA.uvf"));
        Assert.ThrowsException<ArgumentException>(() => Cryptor.EncryptFilename("File.txt", Array.Empty<byte>()));
        Assert.ThrowsException<ArgumentException>(() => Cryptor.DecryptFilename("AAAA.uvf", Array.Empty<byte>()));
    }

    [TestMethod]
    public void Normalize_AnyForm_GivesNfc()
    {
        Assert.AreEqual(Composed, UvfName.Normalize(Decomposed));
        Assert.AreEqual(Composed, UvfName.Normalize(Composed));
    }

    [TestMethod]
    [DataRow("...")]
    [DataRow(".hidden")]
    [DataRow("a b")]
    [DataRow(Composed)]
    [DataRow("\U0001F600.txt")]
    public void EnsureValid_UsableName_Accepts(string name) => UvfName.EnsureValid(name);

    [TestMethod]
    public void EnsureValid_Decomposed_Throws()
        => Assert.ThrowsException<InvalidNameException>(() => UvfName.EnsureValid(Decomposed));

    [TestMethod]
    [DataRow("a\\b")]
    [DataRow("a:b")]
    public void EnsureValid_NameTheLocalFileSystemMayNotAllow_DependsOnThePlatform(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.ThrowsException<InvalidNameException>(() => UvfName.EnsureValid(name));
        }
        else
        {
            UvfName.EnsureValid(name);
        }
    }

    [TestMethod]
    [DataRow("", "")]
    [DataRow("_w", "FF")]
    [DataRow("-_8", "FBFF")]
    [DataRow("AAEC", "000102")]
    public void DecodeCanonicalBase64Url_CanonicalText_Decodes(string text, string expectedHex)
        => Assert.AreEqual(expectedHex, Convert.ToHexString(UvfName.DecodeCanonicalBase64Url(text)));

    [TestMethod]
    [DataRow("_w==")]
    [DataRow("_x")]
    [DataRow("-_9")]
    [DataRow("/w")]
    [DataRow("+_8")]
    [DataRow("AAEC ")]
    [DataRow("AA\nEC")]
    [DataRow("A")]
    [DataRow("AAEC\u00E9")]
    [DataRow("AA.C")]
    public void DecodeCanonicalBase64Url_OtherText_Throws(string text)
        => Assert.ThrowsException<FormatException>(() => UvfName.DecodeCanonicalBase64Url(text));

    [TestMethod]
    public void DecodeCanonicalBase64Url_AllPairsOfAsciiCharacters_OneTextPerByteValue()
    {
        var decoded = new List<byte>();
        for (int pair = 0; pair < 128 * 128; pair++)
        {
            string text = $"{(char)(pair / 128)}{(char)(pair % 128)}";
            try
            {
                decoded.Add(UvfName.DecodeCanonicalBase64Url(text).Single());
            }
            catch (FormatException)
            {
            }
        }

        CollectionAssert.AreEquivalent(Enumerable.Range(0, 256).Select(value => (byte)value).ToArray(), decoded);
    }

    [TestMethod]
    public void EnsureNormalizationAvailable_WithIcu_Returns() => UvfName.EnsureNormalizationAvailable();

    [TestMethod]
    public void EnsureNormalizationAvailable_InvariantGlobalization_Throws()
    {
        string output = InvariantGlobalizationProcess.Run(InvariantGlobalizationProcess.CheckCommand);

        StringAssert.StartsWith(output, nameof(PlatformNotSupportedException));
        StringAssert.Contains(output, "ICU");
    }

    [TestMethod]
    public void CreateUvfVault_InvariantGlobalization_ThrowsAndWritesNothing()
    {
        string directory = NewDirectoryPath();

        string output = InvariantGlobalizationProcess.Run(InvariantGlobalizationProcess.CreateUvfCommand, directory);

        StringAssert.StartsWith(output, nameof(PlatformNotSupportedException));
        Assert.IsFalse(Directory.Exists(directory));
    }

    [TestMethod]
    public async Task OpenUvfVault_InvariantGlobalization_ThrowsAndWritesNothing()
    {
        string directory = NewDirectoryPath();
        char[] password = InvariantGlobalizationProcess.Password.ToCharArray();
        try
        {
            using VaultManager vault = await VaultManager.CreateUvfVaultAsync(directory, password);
            string recoveryKey = await vault.CreateRecoveryKeyAsync(password);
            (byte[] publicKey, byte[] privateKey) = VaultManager.GenerateUserKeyPair(password);
            await VaultManager.AddPublicKeyUserAsync(directory, password, InvariantGlobalizationProcess.KeyUser, publicKey);
            string[] files = Directory.GetFiles(directory);
            byte[] vaultFile = File.ReadAllBytes(files.Single());

            foreach (string[] command in new[]
            {
                new[] { InvariantGlobalizationProcess.LoadUvfCommand, directory },
                new[] { InvariantGlobalizationProcess.LoadUvfWithKeyCommand, directory, Convert.ToBase64String(privateKey) },
                new[] { InvariantGlobalizationProcess.RecoverUvfCommand, directory, recoveryKey },
            })
            {
                StringAssert.StartsWith(
                    InvariantGlobalizationProcess.Run(command), nameof(PlatformNotSupportedException), command[0]);
                CollectionAssert.AreEqual(files, Directory.GetFiles(directory), command[0]);
                CollectionAssert.AreEqual(vaultFile, File.ReadAllBytes(files[0]), command[0]);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void CreateCryptomatorVault_InvariantGlobalization_Works()
    {
        string directory = NewDirectoryPath();
        try
        {
            string output = InvariantGlobalizationProcess.Run(InvariantGlobalizationProcess.CryptomatorCommand, directory);

            Assert.AreEqual(InvariantGlobalizationProcess.Success, output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string NewDirectoryPath() => Path.Combine(Path.GetTempPath(), $"uvf-invariant-{Guid.NewGuid():N}");
}
