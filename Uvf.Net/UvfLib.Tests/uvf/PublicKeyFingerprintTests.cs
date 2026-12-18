using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>Fingerprints by which an administrator notices a replaced public key.</summary>
[TestClass]
public class PublicKeyFingerprintTests
{
    // openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-384 | openssl pkey -pubout -outform DER
    private const string PublicKey =
        "MHYwEAYHKoZIzj0CAQYFK4EEACIDYgAEX038A+zf6lrvwjU/Cx9042b2THV0nFaI6idtzHUkFNb/F6pVbWFGGToxdDGvvuGAFXAYQkX+dHqbbz/y"
        + "5ctYHiDIKeSOy5ZC8KYx9msoUZs+h3PMhbw28HZNfTx/eII4";

    // openssl dgst -sha256 of these bytes
    private const string Fingerprint = "7c3ab0012c7dd4def0526aa85e1e78ee7709307b51c4a1b5ef7b6cf184d040dc";

    [TestMethod]
    public void Users_P384Key_SameAsOpenssl()
    {
        using UvfVaultFile vault = Create();
        vault.AddPublicKeyUser("carol", Convert.FromBase64String(PublicKey));
        vault.AddPasswordUser("bob", BobPassword.ToCharArray());

        Assert.AreEqual(Fingerprint, vault.Users.Single(user => user.UserId == "carol").Fingerprint);
        Assert.IsNull(vault.Users.Single(user => user.UserId == "bob").Fingerprint);
        using UvfVaultFile read = Open(vault.Save());
        Assert.AreEqual(Fingerprint, read.Users.Single(user => user.UserId == "carol").Fingerprint);
    }

    // P-256: the thumbprint input from a key made by openssl, hashed with openssl. RSA: RFC 7638, section 3.1.
    // Ed25519: RFC 8037, appendix A.3. Other members don't count.
    [TestMethod]
    [DataRow(
        "{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"dyftbBaxH6vMwd30ezyMdl4-VNUlb9dR1koaQsLZtO0\",\"y\":\"JV40RJZwizZRNsoYXXyxhdLnN25D3I3PlJy9iNOs4Ps\"}",
        "LoLkNHNvVba_9hzSZuY_yfEM1PaRo67PyruQeDhrkjs")]
    [DataRow(
        "{\"kty\":\"OKP\",\"crv\":\"Ed25519\",\"x\":\"11qYAYKxCrfVS_7TyWQHOg7hcvPapiMlrwIaaPcHURo\",\"use\":\"sig\"}",
        "kPrK_qmxVWaYVA9wwBF6Iuo3vVzz7TxHCTwXBygrS4k")]
    [DataRow(
        "{\"kty\":\"RSA\",\"n\":\"0vx7agoebGcQSuuPiLJXZptN9nndrQmbXEps2aiAFbWhM78LhWx4cbbfAAtVT86zwu1RK7aPFFxuhDR1L6tSoc_BJECPebWKRXjBZCiFV4n3oknjhMstn64tZ_2W-5JsGY4Hc5n9yBXArwl93lqt7_RN5w6Cf0h4QyQ5v-65YGjQR0_FDW2QvzqY368QQMicAtaSqzs8KJZgnYb9c7d0zgdAZHzu6qMQvRL5hajrn1n91CbOpbISD08qNLyrdkt-bFTWhAI4vMQFh6WeZu0fM4lFd2NcRwr3XPksINHaQ-G_xBniIqbw0Ls1jF44-csFCur-kEgU8awapJzKnqDKgw\",\"e\":\"AQAB\",\"alg\":\"RS256\",\"kid\":\"2011-04-29\"}",
        "NzbLsXh8uDCcd-6MNwXF4W_7noWXFZAfHkxZsRGC9Xs")]
    public void TryCreate_OtherKeys_Rfc7638Thumbprint(string jwk, string expected)
        => Assert.AreEqual(expected, PublicKeyFingerprint.TryCreate(Parse(jwk)));

    [TestMethod]
    [DataRow("{}")]
    [DataRow("[]")]
    [DataRow("{\"kty\":1}")]
    [DataRow("{\"kty\":\"oct\",\"k\":\"AA\"}")]
    [DataRow("{\"kty\":\"EC\",\"crv\":\"P-384\",\"x\":\"AA\",\"y\":\"AA\"}")]
    [DataRow("{\"kty\":\"EC\",\"crv\":\"P-384\"}")]
    [DataRow("{\"kty\":\"EC\",\"crv\":\"P-384\",\"x\":1,\"y\":{}}")]
    [DataRow("{\"kty\":\"EC\",\"crv\":\"P-384\",\"x\":\"=\",\"y\":\"\\u00e9\"}")]
    [DataRow("{\"kty\":\"OKP\",\"crv\":\"X25519\"}")]
    [DataRow("{\"kty\":\"OKP\",\"crv\":\"X25519\",\"x\":null}")]
    [DataRow("{\"kty\":\"OKP\",\"crv\":\"X25519\",\"x\":\"A\\\"A\"}")]
    [DataRow("{\"kty\":\"OKP\",\"crv\":\"\\u00e9\",\"x\":\"AA\"}")]
    public void TryCreate_MalformedOrUnknownKey_Null(string jwk) => Assert.IsNull(PublicKeyFingerprint.TryCreate(Parse(jwk)));

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;
}
