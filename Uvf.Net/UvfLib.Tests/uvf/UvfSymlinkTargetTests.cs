using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;
using UvfLib.Master.Decorators;
using UvfLib.Tests.integration;
using UvfLib.Vault;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.Uvf;

/// <summary>The target of a symlink is text of the user: it is stored in NFC and otherwise given back as it is.</summary>
[TestClass]
public class UvfSymlinkTargetTests
{
    [TestMethod]
    [DataRow("../a/./b//c/")]
    [DataRow("/etc/passwd")]
    [DataRow("C:\\Users\\x")]
    [DataRow(" spaces and \u20AC ")]
    public async Task ReadSymlinkAsync_AnyTarget_IsReturnedUnchanged(string target)
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        await Decorator(vault).CreateSymlinkAsync("/link", target);

        Assert.AreEqual(target, await Decorator(vault).ReadSymlinkAsync("/link"));
    }

    [TestMethod]
    public async Task CreateSymlinkAsync_TargetInNfd_IsStoredInNfc()
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        await Decorator(vault).CreateSymlinkAsync("/link", "Cafe\u0301");

        Assert.AreEqual("Caf\u00E9", await Decorator(vault).ReadSymlinkAsync("/link"));
    }

    [TestMethod]
    public void DecryptSymlinkTarget_TargetStoredInNfd_IsReturnedAsStored()
        => Assert.AreEqual("Cafe\u0301", Decrypt(Encoding.UTF8.GetBytes("Cafe\u0301")));

    [TestMethod]
    public void DecryptSymlinkTarget_InvalidUtf8_ThrowsWithoutQuotingIt()
    {
        CryptoException error = Assert.ThrowsException<InvalidCiphertextException>(() => Decrypt(new byte[] { (byte)'x', 0xFF }));

        Assert.IsFalse(error.ToString().Contains("FF", StringComparison.Ordinal), error.ToString());
    }

    [TestMethod]
    public async Task CreateSymlinkAsync_InvalidUnicode_ThrowsAndStoresNothing()
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        SortedSet<string> before = Snapshot(vault);

        await Assert.ThrowsExceptionAsync<IOException>(() => Decorator(vault).CreateSymlinkAsync("/link", "x\uD800"));

        AssertUnchanged(before, vault);
    }

    [TestMethod]
    [DataRow("/link", "file", false)]
    [DataRow("/link", "./dir/../file", false)]
    [DataRow("/dir/link", "../file", false)]
    [DataRow("/a/b/link", "../../c/d", false)]
    [DataRow("/dir/link", "..", false)]
    [DataRow("/link", "..", true)]
    [DataRow("/link", "../file", true)]
    [DataRow("/dir/link", "../../file", true)]
    [DataRow("/dir/link", "x/../../../file", true)]
    [DataRow("/dir/link", "../../dir/file", true)]
    [DataRow("/dir/link", "/etc/passwd", true)]
    [DataRow("/dir/link", "/dir/file", true)]
    [DataRow("/dir/link", "\\\\server\\share", true)]
    [DataRow("/dir/link", "C:\\Windows", true)]
    [DataRow("/dir/link", "c:file", true)]
    [DataRow("/dir/link", "..\\..\\file", true)]
    [DataRow("/dir/link", "..\\file", false)]
    [DataRow("/link", "", false)]
    public void PointsOutsideVault_Targets_AreJudgedByTheirText(string link, string target, bool isOutside)
        => Assert.AreEqual(isOutside, UvfStorageDecorator.PointsOutsideVault(link, target));

    private static string Decrypt(byte[] target)
    {
        using UvfVaultFile file = VaultFiles.Create();
        using VaultHandler vault = VaultHandler.LoadUvfVault(file.Payload, file.Payload.SpecVersion);
        var cryptor = new CryptorImpl(new UVFMasterkeyImpl(file.Payload, file.Payload.SpecVersion), RandomNumberGenerator.Create());
        return vault.DecryptSymlinkTarget(UvfSmallFile.Encrypt(UvfNodeType.Symlink, cryptor, target));
    }
}
