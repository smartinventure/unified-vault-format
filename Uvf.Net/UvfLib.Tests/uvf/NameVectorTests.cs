using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.V3;

namespace UvfLib.Tests.Uvf;

/// <summary>Encrypted names match the upstream test vectors.</summary>
[TestClass]
public class NameVectorTests
{
    private const string CafeCiphertextName = "ffeOohNrskFdpJldXXIXLTFEJc5G9JXRdA.uvf";

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void EncryptFilename_VectorName_GivesListedCiphertextName(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        foreach (SpecName name in vectors.Names)
        {
            Assert.AreEqual(name.CiphertextName, Cryptor(vectors, name).EncryptFilename(name.Input, name.ParentDirId));
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void DecryptFilename_VectorName_GivesListedCleartextName(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        foreach (SpecName name in vectors.Names)
        {
            Assert.AreEqual(name.CleartextName, Cryptor(vectors, name).DecryptFilename(name.CiphertextName, name.ParentDirId));
        }
    }

    [TestMethod]
    [DataRow("Caf\u00E9.txt")]
    [DataRow("Cafe\u0301.txt")]
    public void EncryptFilename_EitherNormalizationForm_GivesSameCiphertextName(string input)
    {
        SpecVectors vectors = SpecVectors.Load(2);
        SpecName cafe = vectors.Names.Single(name => name.CiphertextName == CafeCiphertextName);

        Assert.AreEqual(CafeCiphertextName, Cryptor(vectors, cafe).EncryptFilename(input, cafe.ParentDirId));
        Assert.AreEqual("Caf\u00E9.txt", Cryptor(vectors, cafe).DecryptFilename(CafeCiphertextName, cafe.ParentDirId));
    }

    private static FileNameCryptorImpl Cryptor(SpecVectors vectors, SpecName name)
        => new(vectors.CreateMasterkey(), RandomNumberGenerator.Create(), name.SeedId);
}
