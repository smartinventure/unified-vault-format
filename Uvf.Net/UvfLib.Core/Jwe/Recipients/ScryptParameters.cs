using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Common;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>Salt and cost of a scrypt recipient (RFC 7914).</summary>
public sealed class ScryptParameters
{
    /// <summary>Default CPU and memory cost N.</summary>
    public const int DefaultCost = 32_768;

    /// <summary>Default block size r.</summary>
    public const int DefaultBlockSize = 8;

    /// <summary>Default parallelization p.</summary>
    public const int DefaultParallelization = 1;

    private const int MinCost = 1 << 14;
    private const int CostLimitForBlockSizeOne = 1 << 16; // RFC 7914, section 2: N < 2^(128 * r / 8)
    private const int MaxParallelization = 4;
    private const long MaxMemory = 256L * 1024 * 1024;
    private const long BytesPerBlockUnit = 128;
    private const int SaltLength = 16;
    private const string CostMember = "n";
    private const string BlockSizeMember = "r";
    private const string ParallelizationMember = "p";
    private const string SaltMember = "salt";

    private readonly byte[] _salt;

    /// <summary>Creates parameters with a fresh salt.</summary>
    /// <exception cref="ArgumentException">A value is out of bounds.</exception>
    public ScryptParameters(
        int cost = DefaultCost,
        int blockSize = DefaultBlockSize,
        int parallelization = DefaultParallelization)
        : this(RandomNumberGenerator.GetBytes(SaltLength), cost, blockSize, parallelization)
    {
        if (FindProblem(_salt, cost, blockSize, parallelization) is { } problem)
        {
            throw new ArgumentException(problem);
        }
    }

    private ScryptParameters(byte[] salt, int cost, int blockSize, int parallelization)
    {
        _salt = salt;
        Cost = cost;
        BlockSize = blockSize;
        Parallelization = parallelization;
    }

    /// <summary>CPU and memory cost N, a power of two.</summary>
    public int Cost { get; }

    /// <summary>Block size r.</summary>
    public int BlockSize { get; }

    /// <summary>Parallelization p.</summary>
    public int Parallelization { get; }

    /// <summary>A copy of the salt.</summary>
    public byte[] Salt => (byte[])_salt.Clone();

    /// <summary>
    /// What a key derivation costs, in PBKDF2-SHA512 iterations. One unit of N * r * p took as long as 0.64 iterations on
    /// a fast and 0.87 on a slow core of an RK3588; it counts as one.
    /// </summary>
    internal long CostInIterations => (long)Cost * BlockSize * Parallelization;

    /// <exception cref="InvalidVaultFileException">A member is missing, malformed or out of bounds.</exception>
    internal static ScryptParameters Read(JsonObject members)
    {
        byte[] salt = JsonMembers.GetBytes(members, SaltMember);
        int cost = JsonMembers.GetInt32(members, CostMember);
        int blockSize = JsonMembers.GetInt32(members, BlockSizeMember);
        int parallelization = JsonMembers.GetInt32(members, ParallelizationMember);
        return FindProblem(salt, cost, blockSize, parallelization) is { } problem
            ? throw new InvalidVaultFileException(problem)
            : new ScryptParameters(salt, cost, blockSize, parallelization);
    }

    /// <summary>Whether a JSON object, such as a member of the recipientDetails, holds exactly this cost.</summary>
    internal bool HasCost(JsonObject members)
        => HasValue(members, CostMember, Cost)
            && HasValue(members, BlockSizeMember, BlockSize)
            && HasValue(members, ParallelizationMember, Parallelization);

    /// <summary>The cost without the salt, for the recipientDetails.</summary>
    internal JsonObject CostToJson() => new()
    {
        [CostMember] = Cost,
        [BlockSizeMember] = BlockSize,
        [ParallelizationMember] = Parallelization,
    };

    /// <summary>All parameters, for the unprotected header.</summary>
    internal JsonObject ToJson()
    {
        JsonObject members = CostToJson();
        members[SaltMember] = Base64Url.Encode(_salt);
        return members;
    }

    private static bool HasValue(JsonObject members, string name, int expected)
        => members[name] is JsonValue value && value.TryGetValue(out int number) && number == expected;

    private static string? FindProblem(byte[] salt, int cost, int blockSize, int parallelization)
    {
        if (salt.Length != SaltLength)
        {
            return $"The scrypt salt does not have {SaltLength} bytes.";
        }

        if (cost < MinCost || !BitOperations.IsPow2(cost))
        {
            return $"The scrypt parameter '{CostMember}' is not a power of two from {MinCost}.";
        }

        if (blockSize < 1 || (blockSize == 1 && cost >= CostLimitForBlockSizeOne))
        {
            return $"The scrypt parameter '{BlockSizeMember}' is too small.";
        }

        // Divided, because the product can overflow.
        if (blockSize > MaxMemory / BytesPerBlockUnit / cost)
        {
            return "The scrypt parameters need too much memory.";
        }

        return parallelization is < 1 or > MaxParallelization
            ? $"The scrypt parameter '{ParallelizationMember}' is not between 1 and {MaxParallelization}."
            : null;
    }
}
