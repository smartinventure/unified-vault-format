using UvfLib.Tests.Uvf;

namespace UvfLib.Tests;

/// <summary>Entry point of the child processes that tests start; the test run itself does not use it.</summary>
internal static class Program
{
    private static Task Main(string[] args) => InvariantGlobalizationProcess.ExecuteAsync(args);
}
