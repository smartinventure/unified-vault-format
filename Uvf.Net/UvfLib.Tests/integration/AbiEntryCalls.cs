using System;
using UvfLib.Master.Exports;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The exports that work on an entry of an open vault, called through unmanaged function pointers. Each returns the
    /// code of the call: its return value if that is negative, otherwise the per-thread last error code for a call that
    /// returns a handle or string and failed, and 0 on success.
    /// </summary>
    internal static unsafe class AbiEntryCalls
    {
        public static int CreateCryptomatorVault(string path, string password)
        {
            delegate* unmanaged<byte*, int, byte*, int, int> function = &TitanVaultExports.CreateCryptomatorVault;
            byte[] p = AbiCalls.Utf8(path)!, w = AbiCalls.Utf8(password)!;
            fixed (byte* pp = p, pw = w)
            {
                return function(pp, p.Length, pw, w.Length);
            }
        }

        public static IntPtr LoadCryptomatorVault(string path, string password)
        {
            delegate* unmanaged<byte*, int, byte*, int, IntPtr> function = &TitanVaultExports.LoadCryptomatorVault;
            byte[] p = AbiCalls.Utf8(path)!, w = AbiCalls.Utf8(password)!;
            fixed (byte* pp = p, pw = w)
            {
                return function(pp, p.Length, pw, w.Length);
            }
        }

        public static int ChangeCryptomatorPassword(string path, string oldPassword, string newPassword)
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, int> function = &TitanVaultExports.ChangeCryptomatorPassword;
            byte[] p = AbiCalls.Utf8(path)!, o = AbiCalls.Utf8(oldPassword)!, n = AbiCalls.Utf8(newPassword)!;
            fixed (byte* pp = p, po = o, pn = n)
            {
                return function(pp, p.Length, po, o.Length, pn, n.Length);
            }
        }

        public static int OpenRead(IntPtr vault, string path) => OpenThenClose(&TitanVaultExports.OpenReadStream, vault, path);

        public static int OpenWrite(IntPtr vault, string path) => OpenThenClose(&TitanVaultExports.OpenWriteStream, vault, path);

        public static int OpenRandomWrite(IntPtr vault, string path) => OpenThenClose(&TitanVaultExports.OpenRandomWriteStream, vault, path);

        public static int OpenWithFlags(IntPtr vault, string path, int flags)
        {
            IntPtr stream = OpenStreamWithFlags(vault, path, flags);
            return stream == IntPtr.Zero ? AbiCalls.LastErrorCode() : CloseStream(stream);
        }

        public static IntPtr OpenStreamWithFlags(IntPtr vault, string path, int flags)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, int, IntPtr> function = &TitanVaultExports.OpenStreamWithFlags;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return function(vault, (IntPtr)pp, p.Length, flags);
            }
        }

        /// <summary>Opens the file with the flags, writes the text at the position the open left, and closes it.</summary>
        public static int WriteWithFlags(IntPtr vault, string path, int flags, string text)
        {
            IntPtr stream = OpenStreamWithFlags(vault, path, flags);
            if (stream == IntPtr.Zero)
            {
                return AbiCalls.LastErrorCode();
            }

            delegate* unmanaged<IntPtr, IntPtr, int, int> write = &TitanVaultExports.StreamWrite;
            byte[] data = System.Text.Encoding.UTF8.GetBytes(text);
            int written;
            fixed (byte* d = data)
            {
                written = write(stream, (IntPtr)d, data.Length);
            }

            int closed = CloseStream(stream);
            return written < 0 ? written : closed;
        }

        /// <summary>The text of the file, or null if read_all_text fails.</summary>
        public static string? Text(IntPtr vault, string path)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, IntPtr> function = &TitanVaultExports.ReadAllText;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return AbiCalls.TakeString(function(vault, (IntPtr)pp, p.Length));
            }
        }

        /// <summary>Opens the file for reading and reads it to the end. Returns the first negative code, or 0.</summary>
        public static int ReadToEnd(IntPtr vault, string path)
        {
            IntPtr stream = OpenStreamWithFlags(vault, path, TitanVaultExports.TITAN_VAULT_O_RDONLY);
            if (stream == IntPtr.Zero)
            {
                return AbiCalls.LastErrorCode();
            }

            try
            {
                delegate* unmanaged<IntPtr, IntPtr, int, int> read = &TitanVaultExports.StreamRead;
                byte[] buffer = new byte[64 * 1024];
                fixed (byte* b = buffer)
                {
                    int count;
                    do
                    {
                        count = read(stream, (IntPtr)b, buffer.Length);
                    }
                    while (count > 0);

                    return Math.Min(count, 0);
                }
            }
            finally
            {
                CloseStream(stream);
            }
        }

        public static int CloseStream(IntPtr stream)
        {
            delegate* unmanaged<IntPtr, int> function = &TitanVaultExports.CloseStream;
            return function(stream);
        }

        public static int FileInfo(IntPtr vault, string path) => FileSize(vault, path).Code;

        /// <summary>The code of titan_vault_get_file_info and the size it gave.</summary>
        public static (int Code, long Size) FileSize(IntPtr vault, string path)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, IntPtr, IntPtr, int> function = &TitanVaultExports.GetFileInfo;
            byte[] p = AbiCalls.Utf8(path)!;
            long size = -1, modified;
            fixed (byte* pp = p)
            {
                int code = function(vault, (IntPtr)pp, p.Length, (IntPtr)(&size), (IntPtr)(&modified));
                return (code, size);
            }
        }

        public static int FileExists(IntPtr vault, string path)
        {
            delegate* unmanaged<IntPtr, byte*, int, int> function = &TitanVaultExports.FileExists;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return function(vault, pp, p.Length);
            }
        }

        public static int DirectoryExists(IntPtr vault, string path) => PathCall(&TitanVaultExports.DirectoryExists, vault, path);

        public static int DeleteFile(IntPtr vault, string path) => PathCall(&TitanVaultExports.DeleteFile, vault, path);

        public static int DeleteDirectory(IntPtr vault, string path) => PathCall(&TitanVaultExports.DeleteDirectory, vault, path);

        public static int CreateDirectory(IntPtr vault, string path)
        {
            delegate* unmanaged<IntPtr, byte*, int, int> function = &TitanVaultExports.CreateDirectory;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return function(vault, pp, p.Length);
            }
        }

        public static int Move(IntPtr vault, string source, string destination)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, IntPtr, int, int> function = &TitanVaultExports.MoveEntry;
            byte[] s = AbiCalls.Utf8(source)!, d = AbiCalls.Utf8(destination)!;
            fixed (byte* ps = s, pd = d)
            {
                return function(vault, (IntPtr)ps, s.Length, (IntPtr)pd, d.Length);
            }
        }

        /// <summary>Calls read_file once with a buffer of the given capacity. Returns the code and *buffer_size after it.</summary>
        public static (int Code, int Size) ReadFileOnce(IntPtr vault, string? path, int capacity)
        {
            delegate* unmanaged<IntPtr, byte*, int, IntPtr, IntPtr, int> function = &TitanVaultExports.ReadFile;
            byte[] p = path is null ? [] : AbiCalls.Utf8(path)!;
            byte[] buffer = new byte[Math.Max(capacity, 1)];
            int size = capacity;
            fixed (byte* pp = p)
            fixed (byte* b = buffer)
            {
                int code = function(vault, path is null ? null : pp, p.Length, (IntPtr)b, (IntPtr)(&size));
                return (code, size);
            }
        }

        /// <summary>Asks for the size with a NULL buffer, then reads into a buffer of that size.</summary>
        public static int ReadFile(IntPtr vault, string path)
        {
            delegate* unmanaged<IntPtr, byte*, int, IntPtr, IntPtr, int> function = &TitanVaultExports.ReadFile;
            byte[] p = AbiCalls.Utf8(path)!;
            int size = 0;
            fixed (byte* pp = p)
            {
                int code = function(vault, pp, p.Length, IntPtr.Zero, (IntPtr)(&size));
                if (code != TitanVaultExports.TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER)
                {
                    return code;
                }

                byte[] buffer = new byte[Math.Max(size, 1)];
                fixed (byte* b = buffer)
                {
                    return function(vault, pp, p.Length, (IntPtr)b, (IntPtr)(&size));
                }
            }
        }

        public static int WriteFile(IntPtr vault, string path, byte[] data)
        {
            delegate* unmanaged<IntPtr, byte*, int, IntPtr, int, int> function = &TitanVaultExports.WriteFile;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p, pd = data)
            {
                return function(vault, pp, p.Length, (IntPtr)pd, data.Length);
            }
        }

        public static int ReadAllText(IntPtr vault, string path)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, IntPtr> function = &TitanVaultExports.ReadAllText;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return AbiCalls.TakeString(function(vault, (IntPtr)pp, p.Length)) is null ? AbiCalls.LastErrorCode() : 0;
            }
        }

        public static int WriteAllText(IntPtr vault, string path, string text) => TextCall(&TitanVaultExports.WriteAllText, vault, path, text);

        public static int AppendAllText(IntPtr vault, string path, string text) => TextCall(&TitanVaultExports.AppendAllText, vault, path, text);

        private static int OpenThenClose(delegate* unmanaged<IntPtr, IntPtr, int, IntPtr> function, IntPtr vault, string path)
        {
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                IntPtr stream = function(vault, (IntPtr)pp, p.Length);
                return stream == IntPtr.Zero ? AbiCalls.LastErrorCode() : CloseStream(stream);
            }
        }

        private static int PathCall(delegate* unmanaged<IntPtr, IntPtr, int, int> function, IntPtr vault, string path)
        {
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return function(vault, (IntPtr)pp, p.Length);
            }
        }

        private static int TextCall(delegate* unmanaged<IntPtr, IntPtr, int, IntPtr, int, int> function, IntPtr vault, string path, string text)
        {
            byte[] p = AbiCalls.Utf8(path)!, t = AbiCalls.Utf8(text)!;
            fixed (byte* pp = p, pt = t)
            {
                return function(vault, (IntPtr)pp, p.Length, (IntPtr)pt, t.Length);
            }
        }
    }
}
