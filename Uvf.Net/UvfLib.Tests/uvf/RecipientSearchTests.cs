using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Tests.Uvf;

/// <summary>The order in which recipients are tried, and the limits of the work.</summary>
[TestClass]
public class RecipientSearchTests
{
    private const string Admin = "io.speedbits.uvf.admin";
    private const string Bob = "io.speedbits.uvf.user.bob";
    private const string BobsKey = "io.speedbits.uvf.pubkey.bob";
    private const string Anna = "io.speedbits.uvf.user.anna";
    private const string Foreign = "com.example.user";

    private static readonly RecipientSearchLimits Limits = RecipientSearchLimits.Default;

    [TestMethod]
    [DataRow(null, new[] { Admin, Anna, Bob, Foreign })]
    [DataRow("bob", new[] { Bob, Admin, Anna, Foreign })]
    [DataRow(Bob, new[] { Bob, Admin, Anna, Foreign })]
    [DataRow(Foreign, new[] { Foreign, Admin, Anna, Bob })]
    [DataRow("nobody", new[] { Admin, Anna, Bob, Foreign })]
    [DataRow("not\nan ID", new[] { Admin, Anna, Bob, Foreign })]
    public void Order_ExpectedThenAdminThenOursThenForeign(string? expected, string[] order)
    {
        JweRecipientEntry[] recipients = { Entry(Foreign), Entry(Anna), Entry(Bob), Entry(Admin) };

        string[] actual = RecipientSearch.Order(recipients, expected).Select(entry => entry.KeyId).ToArray();

        CollectionAssert.AreEqual(order, actual);
    }

    [TestMethod]
    public void Order_ExpectedIsNotUnicode_Ignored()
        => Assert.AreEqual(Admin, RecipientSearch.Order(new[] { Entry(Bob), Entry(Admin) }, "\ud800").First().KeyId);

    [TestMethod]
    public void Order_ExpectedUserWithKeyPair_First()
    {
        JweRecipientEntry[] recipients = { Entry(Admin), Entry(BobsKey) };

        Assert.AreEqual(BobsKey, RecipientSearch.Order(recipients, "bob").First().KeyId);
    }

    [TestMethod]
    public void Find_KeyFits_StopsThere()
    {
        var key = new FakeRecipientKey(Bob);

        JweRecipientEntry found = Find(key, Entry(Admin), Entry(Anna, "other"), Entry(Bob), Entry(Foreign));

        Assert.AreEqual(Bob, found.KeyId);
        CollectionAssert.AreEqual(new[] { Admin, Bob }, key.Tried);
    }

    [TestMethod]
    public void Find_MalformedOrOutOfBoundsBefore_Skipped()
    {
        var key = new FakeRecipientKey(Bob, entry => entry.KeyId == Foreign ? throw new InvalidVaultFileException("bounds") : 0);

        Assert.AreEqual(Bob, Find(key, Entry(Foreign), Entry(Anna, "malformed"), Entry(Bob)).KeyId);
    }

    [TestMethod]
    public void Find_CryptographicErrorBefore_Skipped()
        => Assert.AreEqual(Bob, Find(new FakeRecipientKey(Bob), Entry(Admin, "platform error"), Entry(Bob)).KeyId);

    [TestMethod]
    public void Find_OnlyCryptographicErrors_Damaged()
        => AssertFails<InvalidVaultFileException>(new FakeRecipientKey(Bob), Entry(Admin, "platform error"));

    [TestMethod]
    public void Find_NothingCouldBeTried_Damaged()
        => AssertFails<InvalidVaultFileException>(new FakeRecipientKey(Bob), Entry(Admin, "malformed"), Entry(Foreign, "malformed"));

    [TestMethod]
    public void Find_OneTriedProperly_WrongPassword()
        => AssertFails<InvalidCredentialException>(new FakeRecipientKey(Bob), Entry(Admin, "malformed"), Entry(Anna));

    [TestMethod]
    public void Find_NoRecipientOfThisKind_WrongKey()
        => AssertFails<InvalidCredentialException>(new FakeRecipientKey(Bob), Entry(Bob, "other"));

    [TestMethod]
    public void Find_BudgetUsedUp_ReportsLimit()
    {
        var key = new FakeRecipientKey(Bob, _ => Limits.KeyDerivationBudget / 4);

        AssertFails<RecipientSearchLimitException>(
            key, Entry("com.example.1"), Entry("com.example.2"), Entry("com.example.3"), Entry("com.example.4"), Entry(Bob));
        Assert.AreEqual(4, key.Tried.Count);
    }

    [TestMethod]
    public void Find_CheapOneAfterTooExpensiveOne_StillTried()
    {
        var key = new FakeRecipientKey(Bob, entry => entry.KeyId == Foreign ? long.MaxValue : 1);

        Assert.AreEqual(Bob, Find(key, Entry(Foreign), Entry(Bob)).KeyId);
        CollectionAssert.AreEqual(new[] { Bob }, key.Tried);
    }

    // Anybody with access to the storage can shorten a wrapped key, so this must not use up the budget.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Find_WrappedKeysOfWrongLengthBefore_CostNothing(bool isScrypt)
    {
        using var key = new PasswordKey("secret".ToCharArray());
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(1_000);
        JweRecipientEntry fitting = PasswordRecipient.Wrap(Bob, parameters, key.DeriveKek(parameters), new byte[32]);
        JsonObject header = isScrypt
            ? ScryptRecipient.Wrap(Foreign, new ScryptParameters(1 << 14), new byte[32], new byte[32]).Header
            : PasswordRecipient.Wrap(Foreign, parameters, new byte[32], new byte[32]).Header;
        JweRecipientEntry[] recipients = { new(header, new byte[39]), new(header, Array.Empty<byte>()), fitting };

        JweRecipientEntry found = RecipientSearch.Find(recipients, key, new RecipientSearchLimits(isScrypt ? 131_072 : 1_000), out _);

        Assert.AreSame(fitting, found);
    }

    // The cost of real entries, without deriving the keys. The password has two forms, which doubles it.
    [TestMethod]
    public void Find_LastOf50UsersAtDefaultCount_Found()
    {
        using var password = new PasswordKey("café".ToCharArray());
        JweRecipientEntry admin = PasswordRecipient.Wrap(Admin, Pbes2Parameters.CreateNew(), new byte[32], new byte[32]);
        JweRecipientEntry[] users = Enumerable.Range(1, 50).Select(i => PasswordRecipient.Wrap(
            "io.speedbits.uvf.user." + i, Pbes2Parameters.CreateNew(), new byte[32], new byte[32])).ToArray();
        var key = new FakeRecipientKey(users[^1].KeyId, password.GetCost);

        Assert.AreEqual(users[^1].KeyId, Find(key, users.Prepend(admin).ToArray()).KeyId);
        Assert.AreEqual(51, key.Tried.Count);
    }

    [TestMethod]
    public void GetCost_BothFormsOfPasswordCounted()
    {
        JweRecipientEntry pbes2 = PasswordRecipient.Wrap(Bob, Pbes2Parameters.CreateNew(5_000_000), new byte[32], new byte[32]);
        JweRecipientEntry scrypt = ScryptRecipient.Wrap(Bob, new ScryptParameters(1 << 18, 8, 4), new byte[32], new byte[32]);
        using var oneForm = new PasswordKey("secret".ToCharArray());
        using var twoForms = new PasswordKey("café".ToCharArray());

        Assert.AreEqual(5_000_000, oneForm.GetCost(pbes2));
        Assert.AreEqual(10_000_000, twoForms.GetCost(pbes2));
        Assert.AreEqual(8_388_608, oneForm.GetCost(scrypt));
        Assert.AreEqual(16_777_216, twoForms.GetCost(scrypt)); // the most expensive entry there can be
        Assert.IsTrue(16_777_216 < Limits.KeyDerivationBudget, "The expected recipient has to be tried whatever it costs.");
        Assert.AreEqual(0, oneForm.GetCost(Entry(Bob, "A256KW")));
        Assert.AreEqual(0, new EcdhPrivateKey(VaultFiles.CarolKey).GetCost(Entry(Bob)));
    }

    [TestMethod]
    public void GetCost_OutOfBounds_Throws()
    {
        using var key = new PasswordKey("secret".ToCharArray());
        JsonObject header = PasswordRecipient.Wrap(Bob, Pbes2Parameters.CreateNew(), new byte[32], new byte[32]).Header;
        header["p2c"] = 10_000_000;

        Assert.ThrowsException<InvalidVaultFileException>(() => key.GetCost(new JweRecipientEntry(header, new byte[40])));
    }

    private static JweRecipientEntry Find(IRecipientKey key, params JweRecipientEntry[] recipients)
        => RecipientSearch.Find(recipients, key, Limits, out _);

    private static void AssertFails<TException>(IRecipientKey key, params JweRecipientEntry[] recipients)
        where TException : Exception
        => Assert.ThrowsException<TException>(() => Find(key, recipients));

    private static JweRecipientEntry Entry(string keyId, string algorithm = "test")
        => new(new JsonObject { ["alg"] = algorithm, ["kid"] = keyId }, new byte[40]);
}
