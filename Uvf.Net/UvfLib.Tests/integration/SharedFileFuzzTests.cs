using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Several threads with handles of their own use one file at random, and the content is compared with a model.
    /// </summary>
    /// <remarks>
    /// The long run is started by hand: UVF_FUZZ_SECONDS is the time for each kind of vault, UVF_FUZZ_SEED the first seed.
    /// </remarks>
    [TestClass]
    public class SharedFileFuzzTests
    {
        private const int FirstSeed = 20261217;
        private const int DefaultSeconds = 2;

        public static IEnumerable<object[]> Kinds => SharedVault.Kinds;

        public TestContext TestContext { get; set; } = null!;

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public Task WriteAndRead_ManyThreadsWithoutPause_FileHasTheContentOfTheModel(TestVaultFormat format, TestStorageKind kind) =>
            PlayAsync(format, kind, (vault, path, seed) => new SharedFileFuzzRound(vault, path, seed).PlayAsync());

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public Task ChangeFile_ManyHandlesInSteps_EachStepGivesTheContentOfTheModel(TestVaultFormat format, TestStorageKind kind) =>
            PlayAsync(format, kind, (vault, path, seed) => new SharedFileModelRound(vault, path, seed).PlayAsync());

        private async Task PlayAsync(TestVaultFormat format, TestStorageKind kind, Func<SharedVault, string, int, Task<long>> playRound)
        {
            int seconds = NumberFrom("UVF_FUZZ_SECONDS", DefaultSeconds);
            int seed = NumberFrom("UVF_FUZZ_SEED", FirstSeed);
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            long calls = 0;
            int rounds = 0;
            for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(seconds) || rounds == 0; rounds++)
            {
                try
                {
                    calls += await playRound(vault, $"/round-{rounds}.bin", seed + rounds).WaitAsync(TimeSpan.FromSeconds(60));
                }
                catch (Exception ex)
                {
                    throw new AssertFailedException($"{format}, {kind}, seed {seed + rounds}: {ex.Message}", ex);
                }
            }

            TestContext.WriteLine($"{format}, {kind}: {rounds} rounds, {calls} calls");
        }

        private static int NumberFrom(string variable, int otherwise) =>
            int.TryParse(Environment.GetEnvironmentVariable(variable), out int number) ? number : otherwise;
    }
}
