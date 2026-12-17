using System;
using UvfLib.Master.Exports;

namespace UvfLib.Tests.integration
{
    /// <summary>The exports that read vault.uvf without changing it, recover it, or work on an open vault.</summary>
    internal static unsafe class AbiQueries
    {
        /// <summary>The users with their fingerprints (null where there is none), or the error code as Count.</summary>
        public static (int Count, string?[] Users, string?[] Fingerprints) GetVaultUsers(string path, string password, byte[]? pins, int capacity = 16)
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, IntPtr*, IntPtr*, int*, int> function = &TitanVaultExports.GetVaultUsers;
            byte[] p = AbiCalls.Utf8(path)!, w = AbiCalls.Utf8(password)!;
            var users = new IntPtr[capacity];
            var fingerprints = new IntPtr[capacity];
            int max = capacity;
            fixed (byte* pp = p, pw = w, pins_ = pins)
            fixed (IntPtr* u = users, f = fingerprints)
            {
                int count = function(pp, p.Length, pw, w.Length, pins_, AbiCalls.CountOf(pins), u, f, &max);
                int taken = Math.Max(count, 0);
                return (count, Take(users, taken), Take(fingerprints, taken));
            }
        }

        /// <summary>Calls get_vault_users with a buffer of the given capacity, or with NULL buffers.</summary>
        /// <returns>The return code, the value of max_users after the call, and whether any slot was written.</returns>
        public static (int Code, int Max, bool Written) GetVaultUsersSize(string path, string password, byte[]? pins, int capacity, bool nullBuffers)
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, IntPtr*, IntPtr*, int*, int> function = &TitanVaultExports.GetVaultUsers;
            byte[] p = AbiCalls.Utf8(path)!, w = AbiCalls.Utf8(password)!;
            var users = new IntPtr[Math.Max(capacity, 1)];
            var fingerprints = new IntPtr[Math.Max(capacity, 1)];
            int max = capacity;
            fixed (byte* pp = p, pw = w, pins_ = pins)
            fixed (IntPtr* u = users, f = fingerprints)
            {
                int code = function(pp, p.Length, pw, w.Length, pins_, AbiCalls.CountOf(pins), nullBuffers ? null : u, nullBuffers ? null : f, &max);
                bool written = Array.Exists(users, x => x != IntPtr.Zero) || Array.Exists(fingerprints, x => x != IntPtr.Zero);
                Take(users, users.Length);
                Take(fingerprints, fingerprints.Length);
                return (code, max, written);
            }
        }

        /// <summary>Calls list_directory with an array of the given capacity, or with NULL.</summary>
        /// <returns>The return code, the value of max_entries after the call, and the names written.</returns>
        public static (int Code, int Max, string?[] Names) ListDirectory(IntPtr vault, string path, int capacity, bool nullBuffer = false)
        {
            delegate* unmanaged<IntPtr, IntPtr, int, IntPtr, IntPtr, int> function = &TitanVaultExports.ListDirectory;
            byte[] p = AbiCalls.Utf8(path)!;
            var entries = new IntPtr[Math.Max(capacity, 1)];
            int max = capacity;
            fixed (byte* pp = p)
            fixed (IntPtr* e = entries)
            {
                int code = function(vault, (IntPtr)pp, p.Length, nullBuffer ? IntPtr.Zero : (IntPtr)e, (IntPtr)(&max));
                string?[] names = Take(entries, entries.Length);
                return (code, max, Array.FindAll(names, name => name is not null));
            }
        }

        public static string? PublicKeyFingerprint(byte[] publicKey)
        {
            delegate* unmanaged<byte*, int, IntPtr> function = &TitanVaultExports.GetPublicKeyFingerprint;
            fixed (byte* k = publicKey)
            {
                return AbiCalls.TakeString(function(k, publicKey.Length));
            }
        }

        public static string? CreateRecoveryKey(string path, string password, byte[]? pins)
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, IntPtr> function = &TitanVaultExports.CreateRecoveryKey;
            byte[] p = AbiCalls.Utf8(path)!, w = AbiCalls.Utf8(password)!;
            fixed (byte* pp = p, pw = w, pins_ = pins)
            {
                return AbiCalls.TakeString(function(pp, p.Length, pw, w.Length, pins_, AbiCalls.CountOf(pins)));
            }
        }

        /// <summary>The new recovery key, or null.</summary>
        public static string? RecoverUvfVault(string path, string recoveryKey, string newPassword, byte[]? pins)
        {
            delegate* unmanaged<byte*, int, byte*, int, byte*, int, byte*, int, IntPtr> function = &TitanVaultExports.RecoverUvfVault;
            byte[] p = AbiCalls.Utf8(path)!, k = AbiCalls.Utf8(recoveryKey)!, w = AbiCalls.Utf8(newPassword)!;
            fixed (byte* pp = p, pk = k, pw = w, pins_ = pins)
            {
                return AbiCalls.TakeString(function(pp, p.Length, pk, k.Length, pw, w.Length, pins_, AbiCalls.CountOf(pins)));
            }
        }

        public static int DeleteEmptyDirectory(IntPtr vault, string path)
        {
            delegate* unmanaged<IntPtr, byte*, int, int> function = &TitanVaultExports.DeleteEmptyDirectory;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return function(vault, pp, p.Length);
            }
        }

        public static int DetectVaultFormat(string path)
        {
            delegate* unmanaged<byte*, int, int> function = &TitanVaultExports.DetectVaultFormat;
            byte[] p = AbiCalls.Utf8(path)!;
            fixed (byte* pp = p)
            {
                return function(pp, p.Length);
            }
        }

        private static string?[] Take(IntPtr[] strings, int count)
        {
            var result = new string?[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = AbiCalls.TakeString(strings[i]);
            }

            return result;
        }
    }
}
