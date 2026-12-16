using System.Reflection;
using System.Text;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;

namespace UvfLib.Tests.Uvf;

/// <summary>Encrypts any bytes as a name, as a faulty or hostile application that shares the vault could.</summary>
internal static class RawNameEncryptor
{
    public const string Extension = ".uvf";

    // AesSivHelper is internal and UvfLib.Core does not open its internals to this assembly.
    private static readonly MethodInfo Encryption = typeof(FileNameCryptorImpl).Assembly
        .GetType("UvfLib.Core.V3.AesSivHelper", throwOnError: true)!
        .GetMethod("Encrypt", new[] { typeof(byte[]), typeof(byte[]), typeof(byte[]) })!;

    public static string Encrypt(RevolvingMasterkey masterkey, DirectoryMetadata directory, byte[] name)
    {
        DirectoryMetadataImpl parent = DirectoryMetadataImpl.Cast(directory);
        using DestroyableSecretKey sivKey = masterkey.SubKey(
            parent.SeedId, UvfSpec.Key64Length, Encoding.ASCII.GetBytes(UvfSpec.SivContext), "AES");
        var ciphertext = (byte[])Encryption.Invoke(null, new object[] { sivKey.GetEncoded(), name, parent.GetDirIdBytes() })!;
        return Jose.Base64Url.Encode(ciphertext) + Extension;
    }
}
