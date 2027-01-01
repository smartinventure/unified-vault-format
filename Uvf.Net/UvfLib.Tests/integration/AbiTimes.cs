using System;
using UvfLib.Master.Exports;

namespace UvfLib.Tests.integration
{
    /// <summary>The exports about the times of an entry, called through unmanaged function pointers.</summary>
    internal static unsafe class AbiTimes
    {
        public static int Set(IntPtr vault, string path, long accessed, long modified)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, long, long, int> function = &TitanVaultExports.SetTimes;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return function(vault, (IntPtr)pp, p.Length, accessed, modified);
            }
        }

        public static (int Code, long Size, long Modified, int IsDirectory) Info(IntPtr vault, string path)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, long*, long*, int*, int> function = &TitanVaultExports.GetEntryInfo;
            byte[] p = AbiCalls.Utf8(path)!;
            long size = -1, modified = -1;
            int isDirectory = -1;
            fixed (byte* pp = p)
            {
                int code = function(vault, (IntPtr)pp, p.Length, &size, &modified, &isDirectory);
                return (code, size, modified, isDirectory);
            }
        }

        /// <summary>Writes at the position of the stream and flushes it. Returns what the write returned, or the flush's error.</summary>
        public static int WriteAndFlush(IntPtr stream, byte[] data)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, int> write = &TitanVaultExports.StreamWrite;
            delegate* unmanaged<IntPtr, int> flush = &TitanVaultExports.StreamFlush;
            fixed (byte* d = data)
            {
                int written = write(stream, (IntPtr)d, data.Length);
                int flushed = flush(stream);
                return flushed < 0 ? flushed : written;
            }
        }
    }
}
