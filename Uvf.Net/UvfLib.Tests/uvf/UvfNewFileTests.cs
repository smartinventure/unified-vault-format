using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;

namespace UvfLib.Tests.Uvf;

/// <summary>New, unfinished and damaged UVF files as a file system adapter meets them, through the storage API.</summary>
[TestClass]
public class UvfNewFileTests
{
    private const string FilePath = "/file.bin";
    private const int HeaderSize = 68;
    private const int EmptyFileSize = 96;

    private string _directory = null!;
    private VaultManager _manager = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"uvf-new-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _manager = await VaultManager.CreateMultiUserUvfVaultAsync(
            _directory, "new-file-pass-1".ToCharArray(), encryptFilenames: true, kdfParams: null);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _manager.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(HeaderSize)]
    public async Task Overwrite_InvalidLeftover_Succeeds(int leftoverSize)
    {
        byte[] content = { 1, 2, 3 };
        string physicalPath = await CreateLeftoverAsync(leftoverSize);

        await _manager.WriteAllBytesAsync(FilePath, content);

        Assert.AreEqual(EmptyFileSize + content.Length, new FileInfo(physicalPath).Length);
        CollectionAssert.AreEqual(content, await _manager.ReadAllBytesAsync(FilePath));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(HeaderSize)]
    public async Task Open_LeftoverWithTruncateFlag_IsValidEmptyFile(int leftoverSize)
    {
        string physicalPath = await CreateLeftoverAsync(leftoverSize);
        IStorage storage = _manager.EncryptingStorage;

        IntPtr handle = await storage.OpenAsync(FilePath, OpenFlags.WriteOnly | OpenFlags.Create | OpenFlags.Truncate);
        Assert.AreEqual(EmptyFileSize, new FileInfo(physicalPath).Length);
        await storage.CloseAsync(FilePath, handle);

        Assert.AreEqual(0, (await _manager.ReadAllBytesAsync(FilePath)).Length);
    }

    [TestMethod]
    [DataRow(0, 0L)]
    [DataRow(HeaderSize, 0L)]
    [DataRow(HeaderSize + 32768, 32740L)]
    public async Task ReadDir_InvalidFile_IsListedAndDeletable(int leftoverSize, long expectedSize)
    {
        string physicalPath = await CreateLeftoverAsync(leftoverSize);
        IStorage storage = _manager.EncryptingStorage;

        FileObject entry = (await storage.ReadDirAsync("/")).Single();
        Assert.AreEqual("file.bin", entry.Filename);
        Assert.AreEqual(expectedSize, entry.Size);
        Assert.AreEqual(expectedSize, (await storage.GetFileInfoAsync(FilePath)).Size);
        await Assert.ThrowsExceptionAsync<IOException>(() => _manager.OpenReadAsync(FilePath));

        await storage.DeleteAsync(FilePath);
        Assert.IsFalse(File.Exists(physicalPath));
    }

    [TestMethod]
    public async Task Open_CreateThenWriteInAnyOrder_KeepsTheContent()
    {
        IStorage storage = _manager.EncryptingStorage;
        byte[] content = { 7, 8, 9 };

        IntPtr handle = await storage.OpenAsync(FilePath, OpenFlags.ReadWrite | OpenFlags.Create);
        await WriteAsync(storage, handle, 3, content);
        await WriteAsync(storage, handle, 0, content);
        await storage.CloseAsync(FilePath, handle);

        CollectionAssert.AreEqual(new byte[] { 7, 8, 9, 7, 8, 9 }, await _manager.ReadAllBytesAsync(FilePath));
    }

    [TestMethod]
    public async Task OpenRead_WhileAnotherHandleAppends_NeverFails()
    {
        // Appends replace the last block in place. A reader that looks between the length and the block must retry.
        byte[] content = new byte[6_000_000];
        new Random(5).NextBytes(content);
        await using Stream writer = await _manager.OpenWriteAsync(FilePath, requestRandomWrite: true);
        int flushed = 0;

        Task appending = Task.Run(() =>
        {
            for (int written = 0; written < content.Length;)
            {
                int count = Math.Min(20_011, content.Length - written);
                writer.Write(content, written, count);
                writer.Flush();
                written += count;
                Volatile.Write(ref flushed, written);
                Thread.Sleep(1);
            }
        });

        while (!appending.IsCompleted)
        {
            int expectedAtLeast = Volatile.Read(ref flushed);
            await using Stream reader = await _manager.OpenReadAsync(FilePath);
            Assert.IsTrue(reader.Length >= expectedAtLeast, $"{reader.Length} < {expectedAtLeast}");
        }

        await appending;
        CollectionAssert.AreEqual(content, await _manager.ReadAllBytesAsync(FilePath));
    }

    /// <summary>A file cut to <paramref name="size"/> bytes, as a process that died early leaves it.</summary>
    private async Task<string> CreateLeftoverAsync(int size)
    {
        HashSet<string> before = PhysicalFiles().ToHashSet();
        await _manager.WriteAllBytesAsync(FilePath, new byte[50_000]);
        string path = PhysicalFiles().Single(file => !before.Contains(file));
        using FileStream file = File.OpenWrite(path);
        file.SetLength(size);
        return path;
    }

    private string[] PhysicalFiles() => Directory.GetFiles(_directory, "*", SearchOption.AllDirectories);

    private static async Task WriteAsync(IStorage storage, IntPtr handle, long offset, byte[] data)
    {
        GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            await storage.WriteAsync(FilePath, handle, offset, data.Length, pin.AddrOfPinnedObject());
        }
        finally
        {
            pin.Free();
        }
    }
}
