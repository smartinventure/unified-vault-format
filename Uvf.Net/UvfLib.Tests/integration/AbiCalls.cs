using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UvfLib.Master.Exports;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Calls the C ABI through unmanaged function pointers, as native code does, so that the exported signatures are what
    /// is tested. Strings go in as UTF-8 bytes with their length; seed pins as 32 bytes each, back to back.
    /// </summary>
    internal static unsafe class AbiCalls
    {
        public const int DigestLength = 32;

        public static byte[]? Utf8(string? text) => text is null ? null : Encoding.UTF8.GetBytes(text);

        public static int LastErrorCode()
        {
            delegate* unmanaged<int> function = &TitanVaultExports.GetLastErrorCode;
            return function();
        }

        public static int CreateUvfVault(string path, string password, int threshold, int kdfMethod = 0, int iterations = 0)
        {
            delegate* unmanaged<byte*, int, byte*, int, int, int, int, int> function = &TitanVaultExports.CreateUvfVault;
            byte[] p = Utf8(path)!, w = Utf8(password)!;
            fixed (byte* pp = p, pw = w)
            {
                return function(pp, p.Length, pw, w.Length, threshold, kdfMethod, iterations);
            }
        }

        /// <summary>The message of the last failure on this thread.</summary>
        public static string? LastError()
        {
            delegate* unmanaged<IntPtr> function = &TitanVaultExports.GetLastError;
            return TakeString(function());
        }

        public static IntPtr LoadUvfVault(string path, string password, string? userId, byte[]? pins, int? pinCount = null)
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, IntPtr> function = &TitanVaultExports.LoadUvfVault;
            byte[] p = Utf8(path)!, w = Utf8(password)!;
            byte[]? u = UserIdBuffer(userId);
            fixed (byte* pp = p, pw = w, pu = u, pins_ = pins)
            {
                return function(pp, p.Length, pw, w.Length, pu, LengthOf(u), pins_, pinCount ?? CountOf(pins));
            }
        }

        public static IntPtr LoadUvfVaultWithKey(string path, byte[] privateKey, string keyPassword, string? userId, byte[]? pins)
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, byte*, int, IntPtr> function = &TitanVaultExports.LoadUvfVaultWithKey;
            byte[] p = Utf8(path)!, w = Utf8(keyPassword)!;
            byte[]? u = UserIdBuffer(userId);
            fixed (byte* pp = p, pk = privateKey, pw = w, pu = u, pins_ = pins)
            {
                return function(pp, p.Length, pk, privateKey.Length, pw, w.Length, pu, LengthOf(u), pins_, CountOf(pins));
            }
        }

        /// <summary>The text and one more byte: pinning an empty array gives NULL, but "" must arrive as a real pointer with length 0.</summary>
        private static byte[]? UserIdBuffer(string? userId) => userId is null ? null : [.. Encoding.UTF8.GetBytes(userId), 0xFF];

        private static int LengthOf(byte[]? userIdBuffer) => userIdBuffer is null ? 0 : userIdBuffer.Length - 1;

        public static int CloseVault(IntPtr handle)
        {
            delegate* unmanaged<IntPtr, int> function = &TitanVaultExports.CloseVault;
            return function(handle);
        }

        /// <summary>Returns the code and, on success, the digests as pins.</summary>
        public static (int Code, int Count, byte[]? Digests) GetSeedDigests(IntPtr handle, int capacity)
        {
            delegate* unmanaged<IntPtr, byte*, int*, int> function = &TitanVaultExports.GetSeedDigests;
            byte[]? buffer = capacity > 0 ? new byte[capacity * DigestLength] : null;
            int count = capacity;
            fixed (byte* b = buffer)
            {
                int code = function(handle, b, &count);
                return (code, count, code == 0 ? buffer![..(count * DigestLength)] : null);
            }
        }

        /// <summary>The digests a whole open vault has, or an assertion message from the code.</summary>
        public static byte[] DigestsOf(IntPtr handle)
        {
            (_, int needed, _) = GetSeedDigests(handle, 0);
            (int code, _, byte[]? digests) = GetSeedDigests(handle, needed);
            return code == 0 ? digests! : throw new InvalidOperationException($"get_seed_digests: {code}");
        }

        /// <summary>
        /// Calls an export that edits vault.uvf. Its arguments are the strings given, then pins, then the out parameters for
        /// the new digests.
        /// </summary>
        public static (int Code, byte[]? Digests) Edit(EditFunction function, byte[]? pins, params string[] texts)
        {
            byte[][] arguments = texts.Select(text => Utf8(text)!).ToArray();
            return Edit(function, pins, arguments);
        }

        public static (int Code, byte[]? Digests) Edit(EditFunction function, byte[]? pins, byte[][] arguments)
        {
            var handles = arguments.Select(argument => GCHandle.Alloc(argument, GCHandleType.Pinned)).ToArray();
            try
            {
                var pointers = new byte*[handles.Length];
                for (int i = 0; i < handles.Length; i++)
                {
                    pointers[i] = (byte*)handles[i].AddrOfPinnedObject();
                }
                var lengths = arguments.Select(argument => argument.Length).ToArray();
                byte* digests = null;
                int digestCount = -1;
                fixed (byte* pins_ = pins)
                {
                    int code = function(pointers, lengths, pins_, CountOf(pins), &digests, &digestCount);
                    return (code, TakeBuffer(digests, digestCount));
                }
            }
            finally
            {
                Array.ForEach(handles, handle => handle.Free());
            }
        }

        public delegate int EditFunction(byte*[] pointers, int[] lengths, byte* pins, int pinCount, byte** digests, int* digestCount);

        /// <summary>The library-allocated digests, freed with titan_vault_free_buffer.</summary>
        public static byte[]? TakeBuffer(byte* buffer, int count)
        {
            if (buffer == null)
            {
                return null;
            }

            byte[] copy = new ReadOnlySpan<byte>(buffer, count * DigestLength).ToArray();
            delegate* unmanaged<byte*, void> free = &TitanVaultExports.FreeBuffer;
            free(buffer);
            return copy;
        }

        /// <summary>Takes a string the library allocated and frees it.</summary>
        public static string? TakeString(IntPtr text)
        {
            if (text == IntPtr.Zero)
            {
                return null;
            }

            string result = Marshal.PtrToStringUTF8(text)!;
            delegate* unmanaged<IntPtr, void> free = &TitanVaultExports.FreeString;
            free(text);
            return result;
        }

        public static int CountOf(byte[]? pins) => pins is null ? 0 : pins.Length / DigestLength;
    }
}
