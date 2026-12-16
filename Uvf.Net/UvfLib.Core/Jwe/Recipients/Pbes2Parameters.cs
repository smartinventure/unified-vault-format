using System.Security.Cryptography;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Common;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>Salt input (p2s) and iteration count (p2c) of a PBES2 recipient (RFC 7518, section 4.8.1).</summary>
public sealed class Pbes2Parameters
{
    /// <summary>
    /// Iteration count for new passwords. Some JWE libraries refuse that many by default, for instance Jose.JWT more than
    /// 120,000; applications that use them may need to allow this count to open our password recipients.
    /// </summary>
    public const int DefaultIterations = 210_000;

    /// <summary>Lowest accepted iteration count, the minimum RFC 7518 recommends.</summary>
    public const int MinIterations = 1_000;

    /// <summary>Highest accepted iteration count. A file must not be able to keep the processor busy for minutes.</summary>
    public const int MaxIterations = 5_000_000;

    private const int NewSaltLength = 16;
    private const int MinSaltLength = 8; // RFC 7518, section 4.8.1.1
    private const string SaltMember = "p2s";
    private const string IterationsMember = "p2c";

    private readonly byte[] _salt;

    /// <summary>Creates parameters from known values.</summary>
    /// <exception cref="ArgumentException">A value is out of bounds.</exception>
    public Pbes2Parameters(byte[] salt, int iterations)
    {
        ArgumentNullException.ThrowIfNull(salt);
        if (FindProblem(salt, iterations) is { } problem)
        {
            throw new ArgumentException(problem);
        }

        _salt = (byte[])salt.Clone();
        Iterations = iterations;
    }

    /// <summary>A copy of the salt input (p2s).</summary>
    public byte[] Salt => (byte[])_salt.Clone();

    /// <summary>The iteration count (p2c).</summary>
    public int Iterations { get; }

    /// <summary>Parameters with a fresh salt for a new password.</summary>
    public static Pbes2Parameters CreateNew(int iterations = DefaultIterations)
        => new(RandomNumberGenerator.GetBytes(NewSaltLength), iterations);

    /// <summary>Reads p2s and p2c from a JSON object.</summary>
    /// <exception cref="InvalidVaultFileException">A member is missing, malformed or out of bounds.</exception>
    internal static Pbes2Parameters Read(JsonObject members)
    {
        byte[] salt = JsonMembers.GetBytes(members, SaltMember);
        int iterations = JsonMembers.GetInt32(members, IterationsMember);
        return FindProblem(salt, iterations) is { } problem
            ? throw new InvalidVaultFileException(problem)
            : new Pbes2Parameters(salt, iterations);
    }

    /// <summary>Adds p2s and p2c to a JSON object.</summary>
    internal void WriteTo(JsonObject members)
    {
        members[SaltMember] = Base64Url.Encode(_salt);
        members[IterationsMember] = Iterations;
    }

    private static string? FindProblem(byte[] salt, int iterations)
    {
        if (salt.Length < MinSaltLength)
        {
            return $"'{SaltMember}' has less than {MinSaltLength} bytes.";
        }

        return iterations is < MinIterations or > MaxIterations
            ? $"'{IterationsMember}' is not between {MinIterations} and {MaxIterations}."
            : null;
    }
}
