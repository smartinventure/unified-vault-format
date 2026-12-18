using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Tests.Uvf;

/// <summary>Named password users: standard recipients that the administrator can re-wrap without the password.</summary>
[TestClass]
public class UserKekEscrowRecipientTests
{
    private const string KeyId = "io.speedbits.uvf.user.bob";
    private const string Member = "io.speedbits.uvf.password";

    private static readonly byte[] AdminKek = RandomNumberGenerator.GetBytes(32);

    // Computed without this library: HKDF with Python's hmac module, AES key wrap (RFC 3394) written in Python over the
    // AES block function of the openssl command, both checked against published vectors before. Inputs: see Fixed*.
    // HKDF-SHA512 info: "io.speedbits.uvf.userKekWrapping" 00 | 0000001a kid | 00000010 p2s | 00033450
    // Escrow key: 2a880da2b3aafe630e51659e47a73dc4ce62f6ca0d2eccf447606992382a9634
    private const string FixedWrappedKek =
        "E5A5EA91E67D6B79877FE776F6E16D7C119CF9326905E77065D6AAA0ECAEC3596C6DFB64706BBAEA";

    private const string FixedKeyId = "io.speedbits.uvf.user.b\u00f3b"; // two bytes in UTF-8
    private const int FixedIterations = 210_000;

    private static readonly byte[] FixedAdminKek = Sequence(0x40, 32);
    private static readonly byte[] FixedUserKek = Sequence(0x80, 32);
    private static readonly byte[] FixedSalt = Sequence(0, 16);

    [TestMethod]
    public void Wrap_FixedInputs_MatchesIndependentValue()
    {
        using var escrow = new UserKekEscrow(FixedAdminKek);
        var parameters = new Pbes2Parameters(FixedSalt, FixedIterations);

        byte[] wrapped = escrow.Wrap(FixedKeyId, parameters, FixedUserKek);

        Assert.AreEqual(FixedWrappedKek, Convert.ToHexString(wrapped));
        CollectionAssert.AreEqual(FixedUserKek, escrow.TryUnwrap(FixedKeyId, parameters, wrapped));
    }

    // The other kid is as long in UTF-8, so that only its content can make the difference.
    [TestMethod]
    public void TryUnwrap_MovedToOtherKeyId_ReturnsNull()
        => AssertNotUnwrapped("io.speedbits.uvf.user.anna", new Pbes2Parameters(FixedSalt, FixedIterations));

    [TestMethod]
    public void TryUnwrap_OtherSalt_ReturnsNull()
        => AssertNotUnwrapped(FixedKeyId, new Pbes2Parameters(Sequence(1, 16), FixedIterations));

    [TestMethod]
    public void TryUnwrap_OtherIterationCount_ReturnsNull()
        => AssertNotUnwrapped(FixedKeyId, new Pbes2Parameters(FixedSalt, FixedIterations - 1));

    [TestMethod]
    public void TryUnwrap_OtherAdminKekOrUserKek_ReturnsNull()
    {
        var parameters = new Pbes2Parameters(FixedSalt, FixedIterations);
        using var escrow = new UserKekEscrow(FixedAdminKek);
        using var fromUser = new UserKekEscrow(FixedUserKek);

        Assert.IsNull(fromUser.TryUnwrap(FixedKeyId, parameters, escrow.Wrap(FixedKeyId, parameters, FixedUserKek)));
    }

    [TestMethod]
    public void TryUnwrap_AfterDispose_Throws()
    {
        var escrow = new UserKekEscrow(FixedAdminKek);
        escrow.Dispose();

        Assert.ThrowsException<ObjectDisposedException>(
            () => escrow.TryUnwrap(FixedKeyId, new Pbes2Parameters(FixedSalt, FixedIterations), new byte[40]));
    }

    [TestMethod]
    public void WriteTo_NewUser_UserIsRewrappedWithoutPassword()
    {
        RecipientDetails details = AddUser("bob's password");
        using var escrow = new UserKekEscrow(AdminKek);

        // What an administrator does on every save, with nothing but the details from the payload.
        PasswordUserDetails user = PasswordUserDetails.TryRead(RoundTrip(details))!;
        byte[] userKek = escrow.TryUnwrap(KeyId, user.Parameters, user.WrappedKek)!;
        JweRecipientEntry entry = PasswordRecipient.Wrap(KeyId, user.Parameters, userKek, PasswordRecipientTests.ContentKey);

        PasswordRecipientTests.AssertJoseDecrypts(entry, "bob's password");
        CollectionAssert.AreEqual(new[] { "alg", "kid", "p2s", "p2c" }, entry.Header.Select(member => member.Key).ToArray());
    }

    [TestMethod]
    public void WriteTo_ExistingDetails_KeepsOtherMembers()
    {
        RecipientDetails details = AddUser("secret");
        details.Other["com.example.other"] = JsonDocument.Parse("42").RootElement;

        PasswordUserDetails.TryRead(details)!.WriteTo(details);

        Assert.AreEqual("PBES2-HS512+A256KW", details.Alg);
        Assert.AreEqual(42, details.Other["com.example.other"].GetInt32());
        CollectionAssert.AreEqual(
            new[] { "p2s", "p2c", "wrappedKek" }, details.Other[Member].EnumerateObject().Select(member => member.Name).ToArray());
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("\"text\"")]
    [DataRow("{}")]
    [DataRow("{\"p2s\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"p2c\":1000}")]
    [DataRow("{\"p2s\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"p2c\":1000,\"wrappedKek\":\"AAAA\"}")]
    [DataRow("{\"p2s\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"p2c\":1000,\"wrappedKek\":\"?\"}")]
    [DataRow("{\"p2s\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"p2c\":999,\"wrappedKek\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"}")]
    public void TryRead_MalformedMember_ReturnsNull(string member)
    {
        RecipientDetails details = PasswordRecipient.CreateDetails();
        details.Other[Member] = JsonDocument.Parse(member).RootElement;

        Assert.IsNull(PasswordUserDetails.TryRead(details));
    }

    [TestMethod]
    public void TryRead_NoMemberOrOtherAlgorithm_ReturnsNull()
    {
        RecipientDetails otherAlgorithm = AddUser("secret");
        otherAlgorithm.Alg = "A256KW";

        Assert.IsNull(PasswordUserDetails.TryRead(PasswordRecipient.CreateDetails()));
        Assert.IsNull(PasswordUserDetails.TryRead(otherAlgorithm));
    }

    private static void AssertNotUnwrapped(string keyId, Pbes2Parameters parameters)
    {
        using var escrow = new UserKekEscrow(FixedAdminKek);
        byte[] wrapped = escrow.Wrap(FixedKeyId, new Pbes2Parameters(FixedSalt, FixedIterations), FixedUserKek);

        Assert.IsNull(escrow.TryUnwrap(keyId, parameters, wrapped));
    }

    private static byte[] Sequence(byte first, int length)
        => Enumerable.Range(first, length).Select(value => (byte)value).ToArray();

    private static RecipientDetails AddUser(string password)
    {
        using var key = new PasswordKey(password.ToCharArray());
        using var escrow = new UserKekEscrow(AdminKek);
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(Pbes2Parameters.MinIterations);
        RecipientDetails details = PasswordRecipient.CreateDetails();
        new PasswordUserDetails(parameters, escrow.Wrap(KeyId, parameters, key.DeriveKek(parameters))).WriteTo(details);
        return details;
    }

    private static RecipientDetails RoundTrip(RecipientDetails details)
    {
        var payload = new UvfPayload { RecipientDetails = { [KeyId] = details } };
        return UvfPayload.Parse(payload.ToUtf8Json(), 2).RecipientDetails[KeyId];
    }
}
