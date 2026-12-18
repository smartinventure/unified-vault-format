using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// One round of <see cref="SharedFileFuzzTests"/>. The file consists of cells of equal size. Each write fills one or more
    /// whole cells with one stamp of its own, so every reader can check that it sees whole calls. A writer thread has
    /// cells of its own between those of the others, in the same blocks, which makes the final content predictable; some
    /// cells belong to everybody, and there one of the last stamps must be.
    /// </summary>
    internal sealed class SharedFileFuzzRound(SharedVault vault, string path, int seed)
    {
        private const int Writers = 3;
        private const int Readers = 2;
        private const int Steps = 40;
        private const int CellSize = 700;
        private const int SharedColumn = Writers;
        private const int Columns = Writers + 1;
        private const int Rows = 120; // ten blocks

        private readonly int[,] _stamps = new int[Rows, Columns];
        private readonly int[] _lastShared = new int[Writers]; // of each writer, in all shared cells
        private int _lastStamp;
        private long _calls;

        private static int CellsInFile => Rows * Columns;

        private IStorage Storage => vault.Storage;

        /// <summary>Returns the number of calls.</summary>
        public async Task<long> PlayAsync()
        {
            OpenVaultFile? creator = await CreateFileAsync();
            using var writersAreDone = new CancellationTokenSource();
            Task[] readers = Enumerable.Range(0, Readers).Select(i => Task.Run(() => ReadAsync(i, writersAreDone.Token))).ToArray();
            try
            {
                await Task.WhenAll(Enumerable.Range(0, Writers).Select(i => Task.Run(() => WriteAsync(i, i == 0 ? creator : null))));
            }
            finally
            {
                await writersAreDone.CancelAsync();
            }

            await Task.WhenAll(readers);
            CheckFinalContent(await vault.Manager.ReadAllBytesAsync(path));
            return _calls;
        }

        /// <summary>
        /// In every second round, the handle that has created the file stays open and is used, too. It has written only the
        /// first cell, so the others know a longer file.
        /// </summary>
        private async Task<OpenVaultFile?> CreateFileAsync()
        {
            byte[] content = new byte[CellsInFile * CellSize];
            if (seed % 2 != 0)
            {
                await vault.Manager.WriteAllBytesAsync(path, content);
                return null;
            }

            OpenVaultFile creator = await OpenVaultFile.OpenAsync(vault.Manager, path, asStream: false);
            await creator.WriteAsync(0, content[..CellSize]);
            OpenVaultFile other = await OpenVaultFile.OpenAsync(vault.Manager, path, asStream: false);
            await other.WriteAsync(CellSize, content[CellSize..]);
            await other.CloseAsync();
            return creator;
        }

        private async Task WriteAsync(int writer, OpenVaultFile? creator)
        {
            var random = new Random((seed * 31) + writer);
            OpenVaultFile file = creator ?? await OpenAsync(random);
            for (int step = 0; step < Steps; step++)
            {
                Interlocked.Increment(ref _calls);
                switch (random.Next(10))
                {
                    case 0:
                        await file.FlushAsync();
                        break;
                    case 1:
                        await file.CloseAsync();
                        file = await OpenAsync(random);
                        break;
                    case 2 or 3:
                        await WriteSharedRowsAsync(file, writer);
                        break;
                    default:
                        int row = random.Next(Rows);
                        int stamp = Interlocked.Increment(ref _lastStamp);
                        await file.WriteAsync(((row * Columns) + writer) * (long)CellSize, Cell(stamp));
                        _stamps[row, writer] = stamp;
                        break;
                }
            }

            await file.CloseAsync();
        }

        /// <summary>Overwrites the shared cells of two rows, one call for each.</summary>
        private async Task WriteSharedRowsAsync(OpenVaultFile file, int writer)
        {
            int stamp = Interlocked.Increment(ref _lastStamp);
            await file.WriteAsync(((0 * Columns) + SharedColumn) * (long)CellSize, Cell(stamp));
            await file.WriteAsync((((Rows - 1) * Columns) + SharedColumn) * (long)CellSize, Cell(stamp));
            _lastShared[writer] = stamp;
        }

        private async Task ReadAsync(int reader, CancellationToken writersAreDone)
        {
            var random = new Random((seed * 37) + reader);
            IntPtr handle = await Storage.OpenAsync(path, OpenFlags.ReadOnly);
            while (!writersAreDone.IsCancellationRequested)
            {
                Interlocked.Increment(ref _calls);
                if (random.Next(20) == 0)
                {
                    await Storage.CloseAsync(path, handle);
                    handle = await Storage.OpenAsync(path, OpenFlags.ReadOnly);
                }

                int first = random.Next(CellsInFile);
                int count = random.Next(1, Math.Min(CellsInFile - first, 200) + 1);
                byte[] found = await ReadAsync(handle, first * (long)CellSize, count * CellSize);
                Assert.AreEqual(count * CellSize, found.Length, "length of a read");
                CheckCells(found);
            }

            await Storage.CloseAsync(path, handle);
        }

        private async Task<byte[]> ReadAsync(IntPtr handle, long offset, int count)
        {
            byte[] buffer = new byte[count];
            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                return buffer[..await Storage.ReadAsync(path, handle, offset, count, pin.AddrOfPinnedObject())];
            }
            finally
            {
                pin.Free();
            }
        }

        private Task<OpenVaultFile> OpenAsync(Random random) => OpenVaultFile.OpenAsync(vault.Manager, path, asStream: random.Next(2) == 0);

        private static byte[] Cell(int stamp)
        {
            byte[] cell = new byte[CellSize];
            MemoryMarshal.Cast<byte, int>(cell.AsSpan()).Fill(stamp);
            return cell;
        }

        /// <summary>Each cell was written by one call, so it has one stamp.</summary>
        private static void CheckCells(byte[] content)
        {
            for (int start = 0; start < content.Length; start += CellSize)
            {
                ReadOnlySpan<int> cell = MemoryMarshal.Cast<byte, int>(content.AsSpan(start, CellSize));
                Assert.AreEqual(cell.Length, cell.IndexOfAnyExcept(cell[0]) is var other && other < 0 ? cell.Length : other, "a torn write");
            }
        }

        private void CheckFinalContent(byte[] content)
        {
            Assert.AreEqual(CellsInFile * CellSize, content.Length, "final length");
            CheckCells(content);
            for (int row = 0; row < Rows; row++)
            {
                for (int writer = 0; writer < Writers; writer++)
                {
                    Assert.AreEqual(_stamps[row, writer], StampAt(content, row, writer), $"cell of writer {writer} in row {row}");
                }
            }

            foreach (int row in new[] { 0, Rows - 1 })
            {
                int stamp = StampAt(content, row, SharedColumn);
                Assert.IsTrue(stamp == 0 ? _lastShared.All(last => last == 0) : _lastShared.Contains(stamp), $"shared cell in row {row}");
            }
        }

        private static int StampAt(byte[] content, int row, int column) =>
            BitConverter.ToInt32(content, ((row * Columns) + column) * CellSize);
    }
}
