using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.TestContent;

namespace UvfLib.Tests.integration
{
    /// <summary>The number of a closed handle is used again. Closing must not take it away from the new handle.</summary>
    [TestClass]
    public class HandleNumberTests
    {
        private const int Threads = 6;
        private static readonly TimeSpan Duration = TimeSpan.FromSeconds(2);

        public static IEnumerable<object[]> Kinds => SharedVault.Kinds;

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task CloseAsync_OthersOpenAtTheSameMoment_TheirHandlesStayUsable(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            int lost = 0;

            async Task OpenWriteCloseAsync(string path)
            {
                GCHandle pin = GCHandle.Alloc(new byte[10], GCHandleType.Pinned);
                for (var watch = Stopwatch.StartNew(); watch.Elapsed < Duration;)
                {
                    IntPtr handle = await vault.Storage.OpenAsync(path, OpenFlags.ReadWrite);
                    try
                    {
                        await vault.Storage.WriteAsync(path, handle, 0, 10, pin.AddrOfPinnedObject());
                    }
                    catch (ArgumentException)
                    {
                        Interlocked.Increment(ref lost);
                    }

                    await vault.Storage.CloseAsync(path, handle);
                }

                pin.Free();
            }

            string[] paths = Enumerable.Range(0, Threads).Select(i => $"/f{i}").ToArray();
            foreach (string path in paths)
            {
                await vault.Manager.WriteAllBytesAsync(path, Filled(10, 0));
            }

            await Task.WhenAll(paths.Select(path => Task.Run(() => OpenWriteCloseAsync(path))));

            Assert.AreEqual(0, lost, "handles that the vault did not know");
        }
    }
}
