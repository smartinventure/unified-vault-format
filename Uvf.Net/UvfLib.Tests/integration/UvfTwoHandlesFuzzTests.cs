using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Two handles of one file write, append, shrink, rename and reopen in random turns, compared with a plain array.
    /// The seeds are fixed, so a failure can be repeated.
    /// </summary>
    [TestClass]
    public class UvfTwoHandlesFuzzTests
    {
        private const int Seeds = 20;
        private const int Turns = 25;
        private const int MaxLength = 8 * Block;

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task RandomTurns_FileHasTheContentOfBoth(bool numberedHandles)
        {
            string directory = Path.Combine(Path.GetTempPath(), $"uvf-turns-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                IStorage storage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(directory);
                RecordingStorageProxy? recorder = null;
                if (numberedHandles)
                {
                    storage = RecordingStorageProxy.Wrap(storage, out recorder);
                }

                using VaultManager manager = await VaultManager.CreateUvfVaultAsync(
                    storage, "turns-pass-123".ToCharArray(), VaultManager.StorageRoot, ownsStorage: true);
                for (int seed = 0; seed < Seeds; seed++)
                {
                    await new Game(manager, recorder, seed).PlayAsync();
                }
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        private sealed class Game(VaultManager manager, RecordingStorageProxy? recorder, int seed)
        {
            private readonly Random _random = new(seed);
            private readonly TurnTakingHandle[] _handles = new TurnTakingHandle[2];
            private readonly byte[] _decoy = Data(3 * Block);
            private string _path = $"/{seed}-0";
            private string? _decoyPath;
            private byte[] _content = [];

            public async Task PlayAsync()
            {
                _content = NextData(_random.Next(3 * Block));
                await manager.WriteAllBytesAsync(_path, _content);
                _handles[0] = await OpenAsync();
                _handles[1] = await OpenAsync();
                for (int turn = 1; turn <= Turns; turn++)
                {
                    int player = _random.Next(2);
                    string move = await TakeTurnAsync(player, turn);
                    await AssertContentAsync($"seed {seed}, turn {turn}, handle {player}: {move}");
                }

                await _handles[0].File.CloseAsync();
                await _handles[1].File.CloseAsync();
                await AssertContentAsync($"seed {seed}, after closing");
            }

            private async Task<string> TakeTurnAsync(int player, int turn)
            {
                switch (_random.Next(6))
                {
                    case 0:
                        await RenameAsync(turn);
                        return "rename";
                    case 1:
                        await ReopenAsync(player);
                        return "reopen";
                    case 2:
                        await ShrinkAsync(player);
                        return "shrink";
                    case 3:
                        await ReopenAsync(player);
                        await WriteAsync(player, _content.Length, _random.Next(1, 2 * Block));
                        return "append";
                    default:
                        return await OverwriteAsync(player);
                }
            }

            private async Task<string> OverwriteAsync(int player)
            {
                int maxStart = Math.Min(_handles[player].KnownLength, _content.Length);
                int start = _random.Next(maxStart + 1);
                int length = _random.Next(1, 2 * Block);
                if (!_handles[player].KnowsBlocks(start, start + length))
                {
                    start -= start % Block;
                    length = _random.Next(1, 4) * Block;
                }

                await WriteAsync(player, start, length);
                return $"write {length} at {start}";
            }

            private async Task WriteAsync(int player, int start, int length)
            {
                if (start + length > MaxLength)
                {
                    return;
                }

                byte[] data = NextData(length);
                int oldLength = _content.Length;
                OpenVaultFile file = _handles[player].File;
                await file.WriteAsync(start, data);
                int newLength = Math.Max(oldLength, start + length);
                await RetryOnceAsync(file.FlushAsync, newLength); // others see the data before it is flushed

                Array.Resize(ref _content, Math.Max(oldLength, start + length));
                data.CopyTo(_content, start);
                _handles[player].HasWritten(start, start + length);
                _handles[1 - player].OtherHasChanged(start, start + length);
            }

            private async Task ShrinkAsync(int player)
            {
                TurnTakingHandle handle = _handles[player];
                int maximum = Math.Min(handle.KnownLength, _content.Length);
                if (!handle.IsStream || maximum == 0)
                {
                    return;
                }

                int length = _random.Next(maximum);
                if (!handle.KnowsBlocks(length, length))
                {
                    length -= length % Block;
                }

                await RetryOnceAsync(() =>
                {
                    handle.File.SetLength(length);
                    return Task.CompletedTask;
                }, _content.Length);
                handle.HasCutTo(length);
                _handles[1 - player].OtherHasChanged(length, _content.Length);
                Array.Resize(ref _content, length);
            }

            /// <summary>Sometimes another file takes the old path.</summary>
            private async Task RenameAsync(int turn)
            {
                string oldPath = _path;
                _path = $"/{seed}-{turn}";
                await manager.EncryptingStorage.MoveAsync(oldPath, _path, overwrite: true);
                if (_decoyPath == null && _random.Next(2) == 0)
                {
                    _decoyPath = oldPath;
                    await manager.WriteAllBytesAsync(oldPath, _decoy);
                }
            }

            private async Task ReopenAsync(int player)
            {
                await _handles[player].File.CloseAsync();
                _handles[player] = await OpenAsync();
            }

            private async Task<TurnTakingHandle> OpenAsync()
            {
                bool asStream = _random.Next(2) == 0;
                return new TurnTakingHandle(await OpenVaultFile.OpenAsync(manager, _path, asStream), asStream, _content.Length);
            }

            /// <summary>On the storage that can fail, sometimes the first write or cut does. The second try succeeds.</summary>
            private async Task RetryOnceAsync(Func<Task> action, int lengthAfterFailure)
            {
                if (recorder == null || _random.Next(4) != 0)
                {
                    await action();
                    return;
                }

                string failing = _random.Next(2) == 0 ? nameof(IStorage.WriteAsync) : nameof(IStorage.TruncateAsync);
                bool hasFailed = false;
                recorder.BeforeCall = name =>
                {
                    if (name == failing && !hasFailed)
                    {
                        hasFailed = true;
                        throw new IOException("No space left on device");
                    }
                };
                try
                {
                    await action();
                }
                catch (IOException) when (hasFailed)
                {
                    await AssertReadableAsync(lengthAfterFailure);
                    await action();
                }
                finally
                {
                    recorder.BeforeCall = null;
                }
            }

            private async Task AssertReadableAsync(int length) =>
                Assert.AreEqual(length, (await manager.ReadAllBytesAsync(_path)).Length, $"seed {seed}: after a failure");

            private async Task AssertContentAsync(string context)
            {
                byte[] stored;
                try
                {
                    stored = await manager.ReadAllBytesAsync(_path);
                }
                catch (IOException ex)
                {
                    throw new AssertFailedException($"{context}: {ex.Message}", ex);
                }

                Assert.AreEqual(_content.Length, stored.Length, context);
                Assert.IsTrue(stored.AsSpan().SequenceEqual(_content), $"{context}: the content differs");
                if (_decoyPath != null)
                {
                    Assert.IsTrue((await manager.ReadAllBytesAsync(_decoyPath)).AsSpan().SequenceEqual(_decoy), $"{context}: the other file differs");
                }
            }

            private byte[] NextData(int length)
            {
                byte[] data = new byte[length];
                _random.NextBytes(data);
                return data;
            }
        }
    }
}
