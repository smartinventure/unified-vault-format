using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Tests.Uvf;

/// <summary>A key that fits one kid, costs what the test says and records which recipients were tried.</summary>
internal sealed class FakeRecipientKey : IRecipientKey
{
    private readonly string _fittingKeyId;
    private readonly Func<JweRecipientEntry, long> _cost;

    public FakeRecipientKey(string fittingKeyId, Func<JweRecipientEntry, long>? cost = null)
    {
        _fittingKeyId = fittingKeyId;
        _cost = cost ?? (_ => 0);
    }

    public List<string> Tried { get; } = new();

    public bool CanUnwrap(JweRecipientEntry entry) => entry.Algorithm != "other";

    public long GetCost(JweRecipientEntry entry) => _cost(entry);

    public byte[]? TryUnwrap(JweRecipientEntry entry)
    {
        Tried.Add(entry.KeyId);
        if (entry.Algorithm == "malformed")
        {
            throw new InvalidVaultFileException("malformed");
        }

        if (entry.Algorithm == "platform error")
        {
            throw new System.Security.Cryptography.CryptographicException("platform error");
        }

        return entry.KeyId == _fittingKeyId ? new byte[32] : null;
    }
}
