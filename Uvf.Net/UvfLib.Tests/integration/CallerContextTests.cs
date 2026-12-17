using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Decorators;
using static UvfLib.Tests.integration.TestContent;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Callers with a synchronization context, as in WPF or MAUI. A call that has a lock of the vault must go on without the
    /// caller's thread, which may be waiting for that lock. This includes the awaits of the storage, so the numbered
    /// storage goes back to the caller's context here, as MemoryStorage and others do.
    /// </summary>
    [TestClass]
    public class CallerContextTests
    {
        private const string Directory = "/dir";
        private static readonly string LongPath = "/" + new string('n', 180);
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

        public static IEnumerable<object[]> Kinds => SharedVault.Kinds;

        private static readonly Dictionary<string, Func<CryptorStorageDecoratorBase, Task>> Calls = new()
        {
            ["open to read"] = async vault => await (await vault.OpenReadAsync(SharedVault.FilePath).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false),
            ["open to read, long name"] = async vault => await (await vault.OpenReadAsync(LongPath).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false),
            ["open to write"] = async vault => await (await vault.OpenWriteAsync(SharedVault.FilePath, false).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false),
            ["open to write anywhere"] = async vault => await (await vault.OpenWriteAsync(SharedVault.FilePath, true).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false),
            ["create with a long name"] = async vault => await (await vault.OpenWriteAsync(LongPath + "2", CancellationToken.None).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false),
            ["open to read and write"] = async vault => await (await vault.OpenReadWriteAsync(SharedVault.FilePath).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false),
            ["open a handle"] = async vault => await vault.CloseAsync(await vault.OpenAsync(SharedVault.FilePath, OpenFlags.ReadWrite | OpenFlags.Create).ConfigureAwait(false)).ConfigureAwait(false),
            ["move"] = vault => vault.MoveAsync(SharedVault.FilePath, "/moved", overwrite: false),
            ["delete"] = vault => vault.DeleteAsync(SharedVault.FilePath),
            ["create a directory"] = vault => vault.CreateDirectoryAsync("/new"),
            ["move a directory"] = vault => vault.MoveAsync(Directory, "/other", overwrite: false),
            ["delete a directory"] = vault => vault.DeleteDirectoryAsync(Directory),
        };

        public static IEnumerable<object[]> CallsOnKinds =>
            Kinds.SelectMany(kind => Calls.Keys.Select(call => new[] { kind[0], kind[1], call }));

        private static async Task<SharedVault> CreateAsync(TestVaultFormat format, TestStorageKind kind)
        {
            SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(100, 1));
            await vault.Manager.WriteAllBytesAsync(LongPath, Filled(100, 1));
            await vault.Storage.CreateDirectoryAsync(Directory);
            if (kind == TestStorageKind.Numbered)
            {
                vault.Recorder.ReturnsToCaller = true;
            }

            return vault;
        }

        [DataTestMethod]
        [DynamicData(nameof(CallsOnKinds))]
        public async Task AnyChangeOrOpening_CallerBlocksItsThread_Ends(TestVaultFormat format, TestStorageKind kind, string call)
        {
            SharedVault vault = await CreateAsync(format, kind);
            var storage = (CryptorStorageDecoratorBase)vault.Storage;
            bool hasEnded = false;

            await OneThreadContext.RunAsync(() =>
            {
                hasEnded = Calls[call](storage).Wait(Limit);
                return Task.CompletedTask;
            });

            Assert.IsTrue(hasEnded, "the call needs the thread of its caller");
            await vault.DisposeAsync();
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Write_WhileTheSameThreadOpensTheFile_DoesNotHang(TestVaultFormat format, TestStorageKind kind)
        {
            SharedVault vault = await CreateAsync(format, kind);
            Stream writer = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true);

            await OneThreadContext.RunAsync(async () =>
            {
                Task<Stream> opening = vault.Manager.OpenReadAsync(SharedVault.FilePath);
                writer.Write(Filled(10, 2)); // e.g. in an event handler
                writer.SetLength(50);
                writer.Flush();
                writer.Dispose();
                (await opening).Dispose();
            }).WaitAsync(Limit);

            AssertContent(Join(Filled(10, 2), Filled(40, 1)), await vault.ReadAllAsync());
            await vault.DisposeAsync();
        }
    }
}
