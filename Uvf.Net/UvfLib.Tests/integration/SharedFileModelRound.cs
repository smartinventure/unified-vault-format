using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The other kind of round of <see cref="SharedFileFuzzTests"/>: after each step, the file is compared with a model. A
    /// step is either one change of the length, name or handles, or several writes in parallel, to parts next to each other
    /// that do not respect the blocks. Nothing has to be flushed for the comparison. Every second round begins with a new file.
    /// </summary>
    internal sealed class SharedFileModelRound(SharedVault vault, string name, int seed)
    {
        private const int Handles = 4;
        private const int Steps = 25;
        private const int MaxLength = 200_000;
        private const int MaxPart = 50_000;

        private readonly Random _random = new(seed);
        private readonly OpenVaultFile[] _handles = new OpenVaultFile[Handles];
        private string _path = name;
        private byte[] _content = [];
        private long _calls;

        /// <summary>Returns the number of calls.</summary>
        public async Task<long> PlayAsync()
        {
            bool isNewFile = seed % 2 == 0;
            if (!isNewFile)
            {
                _content = NextData(_random.Next(MaxLength));
                await vault.Manager.WriteAllBytesAsync(_path, _content);
            }

            for (int i = 0; i < Handles; i++)
            {
                _handles[i] = await OpenAsync(i);
            }

            if (isNewFile)
            {
                // Only a handle that writes an empty file from its start has a sequential stream.
                _content = NextData(_random.Next(1, MaxPart));
                await _handles[Handles - 1].WriteAsync(0, _content);
                await CompareAsync("after the first write");
            }

            for (int step = 0; step < Steps; step++)
            {
                string done = await StepAsync(step);
                await CompareAsync($"step {step}, {done}");
            }

            await Task.WhenAll(_handles.Select(handle => handle.CloseAsync()));
            await CompareAsync("after closing");
            return _calls;
        }

        private async Task<string> StepAsync(int step)
        {
            _calls++;
            int player = _random.Next(Handles);
            switch (_random.Next(10))
            {
                case 0:
                    string old = _path;
                    _path = $"{name}-{step}";
                    await vault.Storage.MoveAsync(old, _path, overwrite: true);
                    return "rename";
                case 1:
                    await _handles[player].CloseAsync();
                    _handles[player] = await OpenAsync(player);
                    return "reopen";
                case 2:
                    await _handles[player].FlushAsync();
                    return "flush";
                case 3:
                    _content = NextData(_random.Next(MaxLength));
                    await vault.Manager.WriteAllBytesAsync(_path, _content);
                    return "replace";
                case 4 or 5:
                    int length = _random.Next(MaxLength);
                    await _handles[player].SetLengthAsync(length);
                    Array.Resize(ref _content, length);
                    return $"length {length}";
                default:
                    return await WriteInParallelAsync();
            }
        }

        private async Task<string> WriteInParallelAsync()
        {
            int start = _random.Next(_content.Length + 1);
            int count = _random.Next(1, Handles + 1); // a handle that is left out falls behind the others
            var parts = Enumerable.Range(0, count).Select(_ => NextData(_random.Next(1, MaxPart))).ToArray();
            int end = start + parts.Sum(part => part.Length);
            if (end > _content.Length)
            {
                Array.Resize(ref _content, end);
            }

            OpenVaultFile[] writers = [.. _handles];
            _random.Shuffle(writers);
            var writes = new Task[count];
            for (int i = 0, position = start; i < count; position += parts[i++].Length)
            {
                parts[i].CopyTo(_content, position);
                (OpenVaultFile handle, long offset, byte[] part) = (writers[i], position, parts[i]);
                writes[i] = Task.Run(() => handle.WriteAsync(offset, part));
            }

            await Task.WhenAll(writes);
            _calls += count;
            return $"write {start}..{end}";
        }

        private async Task CompareAsync(string context)
        {
            _calls++;
            byte[] found = await vault.Manager.ReadAllBytesAsync(_path);
            Assert.AreEqual(_content.Length, found.Length, context);
            Assert.AreEqual(_content.Length, _content.AsSpan().CommonPrefixLength(found), $"{context}: first wrong byte");
        }

        /// <summary>The first two are streams, the others use the handle API.</summary>
        private Task<OpenVaultFile> OpenAsync(int player) => OpenVaultFile.OpenAsync(vault.Manager, _path, asStream: player < 2);

        private byte[] NextData(int length)
        {
            byte[] data = new byte[length];
            _random.NextBytes(data);
            return data;
        }
    }
}
