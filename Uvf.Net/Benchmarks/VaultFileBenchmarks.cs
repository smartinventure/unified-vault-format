using BenchmarkDotNet.Attributes;
using UvfLib.Master;

namespace UvfLib.Benchmarks
{
    /// <summary>Writing and reading a whole file through an open vault, UVF and Cryptomator, on the local disk.</summary>
    [MemoryDiagnoser]
    public class VaultFileBenchmarks
    {
        private const string FilePath = "/benchmark.bin";
        private static readonly char[] Password = "benchmark password".ToCharArray();

        private string _folder = string.Empty;
        private VaultManager? _vault;
        private byte[] _data = Array.Empty<byte>();

        /// <summary>The format of the vault.</summary>
        [Params("UVF", "Cryptomator")]
        public string Format { get; set; } = "UVF";

        /// <summary>The size of the file in bytes.</summary>
        [Params(4 * 1024, 1024 * 1024)]
        public int Size { get; set; }

        [GlobalSetup]
        public async Task SetupAsync()
        {
            _folder = Path.Combine(Path.GetTempPath(), $"uvf-benchmark-{Guid.NewGuid():N}");
            _vault = Format == "UVF"
                ? await VaultManager.CreateUvfVaultAsync(_folder, Password)
                : await VaultManager.CreateCryptomatorVaultAsync(_folder, Password);
            _data = new byte[Size];
            new Random(42).NextBytes(_data);
            await _vault.WriteAllBytesAsync(FilePath, _data);
        }

        [GlobalCleanup]
        public void Cleanup()
        {
            _vault?.Dispose();
            Directory.Delete(_folder, recursive: true);
        }

        [Benchmark]
        public Task WriteAllBytes() => _vault!.WriteAllBytesAsync(FilePath, _data);

        [Benchmark]
        public Task<byte[]> ReadAllBytes() => _vault!.ReadAllBytesAsync(FilePath);
    }
}
