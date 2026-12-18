using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.RegularExpressions;
using UvfLib.Core.Jwe;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>The C# examples of README.md compile (they are in <see cref="ReadmeExamples"/>) and work.</summary>
    [TestClass]
    public class ReadmeExamplesTests
    {
        private static readonly Regex CSharpBlock = new(@"```csharp\r?\n(.*?)```", RegexOptions.Singleline);
        private static readonly Regex Whitespace = new(@"\s+");

        private string _folder = string.Empty;

        [TestInitialize]
        public void Setup()
        {
            _folder = Path.Combine(Path.GetTempPath(), "readme-" + Guid.NewGuid().ToString("N"));
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }

        [TestMethod]
        public void Readme_CSharpBlocks_AreAllInTheCompiledExamples()
        {
            string examples = Normalize(File.ReadAllText(FindRepositoryFile("Uvf.Net", "UvfLib.Tests", "integration", "ReadmeExamples.cs")));
            MatchCollection blocks = CSharpBlock.Matches(File.ReadAllText(FindRepositoryFile("README.md")));

            Assert.IsTrue(blocks.Count >= 5, $"Only {blocks.Count} C# blocks found.");
            foreach (Match block in blocks)
            {
                string code = Normalize(block.Groups[1].Value);
                Assert.IsTrue(examples.Contains(code, StringComparison.Ordinal), "Not in ReadmeExamples.cs:\n" + block.Groups[1].Value);
            }
        }

        [TestMethod]
        public async Task ReadmeExamples_RunInOrder_EachStepWorks()
        {
            char[] adminPassword = "admin password".ToCharArray();
            IReadOnlyList<byte[]> pins = await ReadmeExamples.CreateAsync(_folder, adminPassword);
            using (VaultManager vault = await VaultManager.LoadUvfVaultAsync(_folder, adminPassword))
            {
                await vault.WriteAllTextAsync("/photo.jpg", "not really a photo");
            }

            pins = await ReadmeExamples.OpenAsync(_folder, adminPassword, pins);
            pins = await ReadmeExamples.ShareAsync(_folder, adminPassword, pins);
            char[] newAdminPassword = "new admin password".ToCharArray();
            pins = await ReadmeExamples.RemoveAsync(_folder, adminPassword, newAdminPassword, pins);
            string document = await ReadmeExamples.CreateRecoveryKeyAsync(_folder, newAdminPassword, pins);
            await ReadmeExamples.CreateCryptomatorAsync(Path.Combine(_folder, "cryptomator"), "password".ToCharArray());

            IReadOnlyList<VaultRecipient> users = await VaultManager.GetVaultUsersAsync(_folder, newAdminPassword, new SeedPins(pins));
            CollectionAssert.AreEqual(new[] { "bob" }, users.Select(user => user.UserId).ToArray());
            StringAssert.Contains(document, "\"Photos\"");
        }

        private static string Normalize(string code) => Whitespace.Replace(code, " ").Trim();

        private static string FindRepositoryFile(params string[] parts)
        {
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            {
                string path = Path.Combine(new[] { folder.FullName }.Concat(parts).ToArray());
                if (File.Exists(path))
                {
                    return path;
                }
            }

            throw new FileNotFoundException("Not found above the test output.", Path.Combine(parts));
        }
    }
}
