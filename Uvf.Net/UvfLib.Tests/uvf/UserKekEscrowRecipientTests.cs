using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Common;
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

    [TestMethod]
    public void Wrap_KnownAdminKek_UsesDocumentedDerivation()
    {
        byte[] userKek = RandomNumberGenerator.GetBytes(32);
        byte[] escrowKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA512, AdminKek, 32, Array.Empty<byte>(), Encoding.ASCII.GetBytes("io.speedbits.uvf.userKekWrapping"));
        using var escrow = new UserKekEscrow(AdminKek);

        byte[] wrapped = escrow.Wrap(userKek);

        CollectionAssert.AreEqual(AesKeyWrap.Wrap(escrowKey, userKek), wrapped);
        CollectionAssert.AreEqual(userKek, escrow.TryUnwrap(wrapped));
    }

    [TestMethod]
    public void TryUnwrap_OtherAdminKekOrUserKek_ReturnsNull()
    {
        byte[] userKek = RandomNumberGenerator.GetBytes(32);
        using var escrow = new UserKekEscrow(AdminKek);
        using var fromUser = new UserKekEscrow(userKek);

        Assert.IsNull(fromUser.TryUnwrap(escrow.Wrap(userKek)));
    }

    [TestMethod]
    public void WriteTo_NewUser_UserIsRewrappedWithoutPassword()
    {
        RecipientDetails details = AddUser("bob's password");
        using var escrow = new UserKekEscrow(AdminKek);

        // What an administrator does on every save, with nothing but the details from the payload.
        PasswordUserDetails user = PasswordUserDetails.TryRead(RoundTrip(details))!;
        byte[] userKek = escrow.TryUnwrap(user.WrappedKek)!;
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

    private static RecipientDetails AddUser(string password)
    {
        using var key = new PasswordKey(password.ToCharArray());
        using var escrow = new UserKekEscrow(AdminKek);
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(Pbes2Parameters.MinIterations);
        RecipientDetails details = PasswordRecipient.CreateDetails();
        new PasswordUserDetails(parameters, escrow.Wrap(key.DeriveKek(parameters))).WriteTo(details);
        return details;
    }

    private static RecipientDetails RoundTrip(RecipientDetails details)
    {
        var payload = new UvfPayload { RecipientDetails = { [KeyId] = details } };
        return UvfPayload.Parse(payload.ToUtf8Json(), 2).RecipientDetails[KeyId];
    }
}
