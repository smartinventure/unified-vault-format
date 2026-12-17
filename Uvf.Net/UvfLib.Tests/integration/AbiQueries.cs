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
