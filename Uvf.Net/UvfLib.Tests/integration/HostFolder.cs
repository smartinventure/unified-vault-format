using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace UvfLib.Tests.integration
{
    /// <summary>A folder next to the vault that belongs to somebody else. Nothing the library does may change it.</summary>
    internal sealed class HostFolder : IDisposable
    {
        private string[] _before = Array.Empty<string>();

        public HostFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"uvf-host-{Guid.NewGuid():N}");
            Directory.CreateDirectory(System.IO.Path.Combine(Path, "sub"));
            File.WriteAllText(System.IO.Path.Combine(Path, "precious"), "precious");
            File.WriteAllText(System.IO.Path.Combine(Path, "sub", "inner"), "inner");
            Remember();
        }

        public string Path { get; }

        public string FilePath => System.IO.Path.Combine(Path, "precious");

        /// <summary>Moves a folder of the vault to here, as a subfolder, and leaves a link to it behind.</summary>
        public void Take(string folder)
        {
            string target = System.IO.Path.Combine(Path, "taken");
            Directory.Move(folder, target);
            Directory.CreateSymbolicLink(folder, target);
            Remember();
        }

        /// <summary>Takes the current content as the one that must stay.</summary>
        public void Remember() => _before = Read();

        public void AssertUnchanged() => CollectionAssert.AreEqual(_before, Read(), "The folder outside the vault was changed.");

        public void Dispose() => Directory.Delete(Path, recursive: true);

        private string[] Read() => Directory.GetFileSystemEntries(Path, "*", SearchOption.AllDirectories)
            .Select(path => path + " " + (File.Exists(path) ? Convert.ToHexString(File.ReadAllBytes(path)) : "folder"))
            .Order(StringComparer.Ordinal).ToArray();
    }
}
