// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Master;

namespace UvfLib.Master.Exports
{
    /// <summary>
    /// TitanVault - Native C-style exports for cross-language compatibility.
    /// Provides secure vault operations with UTF-8 byte array password handling.
    /// 
    /// All functions use explicit UTF-8 byte buffers to avoid encoding ambiguity.
    /// Memory management is handled through dedicated cleanup functions.
    /// </summary>
    public static partial class TitanVaultExports
    {
        #region Constants and Error Codes


        // Debug logging control
        private static readonly bool DEBUG_ENABLED = false;


        // Return codes for TitanVault operations
        public const int TITAN_VAULT_SUCCESS = 0;
        public const int TITAN_VAULT_ERROR_INVALID_PARAMETER = -1;
        public const int TITAN_VAULT_ERROR_VAULT_NOT_FOUND = -2;
        public const int TITAN_VAULT_ERROR_INVALID_PASSWORD = -3;
        public const int TITAN_VAULT_ERROR_ACCESS_DENIED = -4;
        public const int TITAN_VAULT_ERROR_VAULT_CORRUPTED = -5;
        public const int TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER = -6;
        public const int TITAN_VAULT_ERROR_UNSUPPORTED_FORMAT = -7;
        public const int TITAN_VAULT_ERROR_VAULT_ROLLED_BACK = -8;      // VaultFileRolledBackException
        public const int TITAN_VAULT_ERROR_VAULT_FILE_CHANGED = -9;     // VaultFileChangedException
        public const int TITAN_VAULT_ERROR_VAULT_FILE_MISSING = -10;    // VaultFileMissingException
        public const int TITAN_VAULT_ERROR_RECOVERY_KEY_OUTDATED = -11; // RecoveryKeyOutdatedException
        public const int TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY = -12;   // DirectoryNotEmptyException
        public const int TITAN_VAULT_ERROR_INVALID_RECOVERY_KEY = -13;  // mistyped, old format, or of another vault
        public const int TITAN_VAULT_ERROR_INTERNAL = -100;

        // Vault format constants
        public const int TITAN_VAULT_FORMAT_CRYPTOMATOR = 0;
        public const int TITAN_VAULT_FORMAT_UVF = 1;

        // Name shortening threshold arguments of titan_vault_create_uvf_vault (other allowed values: 46 and above)
        public const int TITAN_VAULT_NAME_SHORTENING_RECOMMENDED = 0;
        public const int TITAN_VAULT_NAME_SHORTENING_OFF = -1;

        // KDF method constants
        public const int TITAN_VAULT_KDF_PBKDF2 = 0;
        public const int TITAN_VAULT_KDF_SCRYPT = 1;

        // How the list of users names the administrator.
        private const string AdminUserId = "admin";

        // Open flags constants (matches StorageLib.Abstractions.OpenFlags)
        public const int TITAN_VAULT_O_RDONLY = 0x0000;      // Open for read-only access
        public const int TITAN_VAULT_O_WRONLY = 0x0001;      // Open for write-only access
        public const int TITAN_VAULT_O_RDWR = 0x0002;        // Open for both reading and writing
        public const int TITAN_VAULT_O_CREAT = 0x0040;       // Create file if it doesn't exist
        public const int TITAN_VAULT_O_EXCL = 0x0080;        // Used with Create, fail if file exists
        public const int TITAN_VAULT_O_TRUNC = 0x0200;       // Truncate file to zero length if it exists
        public const int TITAN_VAULT_O_APPEND = 0x0400;      // Open the file in append mode

        // Seek origins (origin argument of titan_vault_stream_seek)
        public const int TITAN_VAULT_SEEK_BEGIN = 0;
        public const int TITAN_VAULT_SEEK_CURRENT = 1;
        public const int TITAN_VAULT_SEEK_END = 2;

        #endregion

        #region Handle Management

        private static readonly ConcurrentDictionary<IntPtr, VaultManager> _vaultHandles = new();
        private static long _nextHandle = 1;
        // Like errno: per calling thread, so that concurrent calls from several threads don't see each other's errors.
        [ThreadStatic]
        private static string? _lastError;

        [ThreadStatic]
        private static int _lastErrorCode;

        private static IntPtr CreateHandle(VaultManager vault)
        {
            var handle = new IntPtr(Interlocked.Increment(ref _nextHandle));
            _vaultHandles[handle] = vault;
            return handle;
        }

        private static VaultManager? GetVault(IntPtr handle)
        {
            return _vaultHandles.TryGetValue(handle, out var vault) ? vault : null;
        }

        private static bool RemoveHandle(IntPtr handle)
        {
            return _vaultHandles.TryRemove(handle, out _);
        }


        #endregion

        #region Utility Functions

        /// <summary>
        /// Get TitanVault library version.
        /// Returns pointer to null-terminated UTF-8 string.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_get_version")]
        public static unsafe IntPtr GetVersion()
        {
            try
            {
                // From the assembly version (<Version> in UvfLib.Master.csproj), so it moves with each release.
                var number = typeof(TitanVaultExports).Assembly.GetName().Version?.ToString(3) ?? "unknown";
                var version = $"TitanVault v{number} - UVF.NET Native Library";
                return AllocateUtf8String(version);
            }
            catch (Exception ex)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to get version: {ex.Message}");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Get last error message.
        /// Returns pointer to null-terminated UTF-8 string.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_get_last_error")]
        public static unsafe IntPtr GetLastError()
        {
            try
            {
                var error = _lastError ?? "No error";
                return AllocateUtf8String(error);
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Detect vault format at specified path.
        /// Returns format constant or negative error code.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_detect_vault_format")]
        public static unsafe int DetectVaultFormat(
            byte* vaultPathBytes,
            int vaultPathLength)
        {
            try
            {
                if (vaultPathBytes == null || vaultPathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault path parameter");
                }

                var vaultPath = GetUtf8String((IntPtr)vaultPathBytes, vaultPathLength);
                if (string.IsNullOrEmpty(vaultPath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode vault path");
                }

                var format = VaultManager.DetectVaultFormat(vaultPath);
                return format == VaultManager.VaultFormat.CryptomatorV8 
                    ? TITAN_VAULT_FORMAT_CRYPTOMATOR 
                    : TITAN_VAULT_FORMAT_UVF;
            }
            catch (InvalidOperationException ex)
            {
                return Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, $"Failed to detect vault format: {ex.Message}");
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to detect vault format");
            }
        }

        #endregion

        #region Cryptomator Vault Operations

        /// <summary>
        /// Create new Cryptomator V8 vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_create_cryptomator_vault")]
        public static unsafe int CreateCryptomatorVault(
            byte* vaultPathBytes,
            int vaultPathLength,
            byte* passwordBytes,
            int passwordLength)
        {
            try
            {
                if (vaultPathBytes == null || vaultPathLength <= 0 ||
                    passwordBytes == null || passwordLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vaultPath = GetUtf8String((IntPtr)vaultPathBytes, vaultPathLength);
                var passwordChars = GetPasswordChars((IntPtr)passwordBytes, passwordLength);

                if (string.IsNullOrEmpty(vaultPath) || passwordChars == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode parameters");
                }

                try
                {
                    var vault = VaultManager.CreateCryptomatorVaultAsync(vaultPath, passwordChars).Result;
                    vault.CloseVaultAsync().Wait();
                    vault.Dispose();
                    return TITAN_VAULT_SUCCESS;
                }
                finally
                {
                    if (passwordChars != null)
                        Array.Clear(passwordChars, 0, passwordChars.Length);
                }
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to create Cryptomator vault: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to create Cryptomator vault: {ex.Message}");
            }
        }

        /// <summary>
        /// Load existing Cryptomator V8 vault.
        /// Returns vault handle or zero on error.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_load_cryptomator_vault")]
        public static unsafe IntPtr LoadCryptomatorVault(
            byte* vaultPathBytes,
            int vaultPathLength,
            byte* passwordBytes,
            int passwordLength)
        {
            try
            {
                if (vaultPathBytes == null || vaultPathLength <= 0 ||
                    passwordBytes == null || passwordLength <= 0)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                    return IntPtr.Zero;
                }

                var vaultPath = GetUtf8String((IntPtr)vaultPathBytes, vaultPathLength);
                var passwordChars = GetPasswordChars((IntPtr)passwordBytes, passwordLength);

                if (string.IsNullOrEmpty(vaultPath) || passwordChars == null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode parameters");
                    return IntPtr.Zero;
                }

                try
                {
                    var vault = VaultManager.LoadCryptomatorVaultAsync(vaultPath, passwordChars).Result;
                    return CreateHandle(vault);
                }
                finally
                {
                    if (passwordChars != null)
                        Array.Clear(passwordChars, 0, passwordChars.Length);
                }
            }
            catch (AggregateException ex) when (ex.InnerException is UnauthorizedAccessException)
            {
                Fail(TITAN_VAULT_ERROR_INVALID_PASSWORD, "Invalid password");
                return IntPtr.Zero;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to load Cryptomator vault: {ex.InnerException.Message}");
                return IntPtr.Zero;
            }
            catch (UnauthorizedAccessException)
            {
                Fail(TITAN_VAULT_ERROR_INVALID_PASSWORD, "Invalid password");
                return IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to load Cryptomator vault: {ex.Message}");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Change Cryptomator vault password.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_change_cryptomator_password")]
        public static unsafe int ChangeCryptomatorPassword(
            byte* vaultPathBytes,
            int vaultPathLength,
            byte* oldPasswordBytes,
            int oldPasswordLength,
            byte* newPasswordBytes,
            int newPasswordLength)
        {
            try
            {
                if (vaultPathBytes == null || vaultPathLength <= 0 ||
                    oldPasswordBytes == null || oldPasswordLength <= 0 ||
                    newPasswordBytes == null || newPasswordLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vaultPath = GetUtf8String((IntPtr)vaultPathBytes, vaultPathLength);
                var oldPasswordChars = GetPasswordChars((IntPtr)oldPasswordBytes, oldPasswordLength);
                var newPasswordChars = GetPasswordChars((IntPtr)newPasswordBytes, newPasswordLength);

                if (string.IsNullOrEmpty(vaultPath) || oldPasswordChars == null || newPasswordChars == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode parameters");
                }

                try
                {
                    VaultManager.ChangeCryptomatorVaultPasswordAsync(vaultPath, oldPasswordChars, newPasswordChars).Wait();
                    return TITAN_VAULT_SUCCESS;
                }
                finally
                {
                    if (oldPasswordChars != null)
                        Array.Clear(oldPasswordChars, 0, oldPasswordChars.Length);
                    if (newPasswordChars != null)
                        Array.Clear(newPasswordChars, 0, newPasswordChars.Length);
                }
            }
            catch (AggregateException ex) when (ex.InnerException is UnauthorizedAccessException)
            {
                return Fail(TITAN_VAULT_ERROR_INVALID_PASSWORD, "Invalid old password");
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to change password: {ex.InnerException.Message}");
            }
            catch (UnauthorizedAccessException)
            {
                return Fail(TITAN_VAULT_ERROR_INVALID_PASSWORD, "Invalid old password");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to change password: {ex.Message}");
            }
        }

        #endregion

        #region UVF Vault Operations

        #endregion

        #region File Operations

        /// <summary>
        /// Read file from vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_read_file")]
        public static unsafe int ReadFile(
            IntPtr vaultHandle,
            byte* filePathBytes,
            int filePathLength,
            IntPtr buffer,
            IntPtr bufferSize)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == null || 
                    filePathLength <= 0 || bufferSize == IntPtr.Zero)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var filePath = GetUtf8String((IntPtr)filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                }

                // Get file size first to determine buffer requirements
                var availableSize = Marshal.ReadInt32(bufferSize);
                
                // Try to get file size without reading content
                long fileSize;
                try
                {
                    // Use FileExists to check if file exists, then get its size
                    if (!vault.FileExistsAsync(filePath).Result)
                    {
                        return Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, $"File not found: {filePath}");
                    }
                    
                    // For the first call (buffer == IntPtr.Zero), we need to determine the file size
                    // without actually reading the file content
                    if (buffer == IntPtr.Zero)
                    {
                        // Try to read the file to get its size
                        var fileData = vault.ReadAllBytesAsync(filePath).Result;
                        fileSize = fileData.Length;

                // Write the required size back
                        Marshal.WriteInt32(bufferSize, (int)fileSize);
                        
                        return Fail(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, $"Buffer too small. Required: {fileSize}, Available: {availableSize}");
                    }
                    else
                    {
                        // Second call - read the actual file content
                        var fileData = vault.ReadAllBytesAsync(filePath).Result;
                        fileSize = fileData.Length;
                        
                        // Write the actual size back
                        Marshal.WriteInt32(bufferSize, (int)fileSize);
                        
                        if (availableSize < fileSize)
                {
                            return Fail(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, $"Buffer too small. Required: {fileSize}, Available: {availableSize}");
                }

                Marshal.Copy(fileData, 0, buffer, fileData.Length);
                    }
                }
                catch (Exception readEx)
                {
                    // If we can't read the file, we still need to set bufferSize to 0 for consistency
                    Marshal.WriteInt32(bufferSize, 0);
                    throw; // Re-throw to be handled by outer catch
                }
                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to read file: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to read file: {ex.Message}");
            }
        }

        /// <summary>
        /// Write file to vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_write_file")]
        public static unsafe int WriteFile(
            IntPtr vaultHandle,
            byte* filePathBytes,
            int filePathLength,
            IntPtr buffer,
            int bufferSize)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == null || 
                    filePathLength <= 0 || buffer == IntPtr.Zero || bufferSize <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var filePath = GetUtf8String((IntPtr)filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                }

                byte[] data = new byte[bufferSize];
                Marshal.Copy(buffer, data, 0, bufferSize);

                vault.WriteAllBytesAsync(filePath, data).Wait();
                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to write file: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to write file: {ex.Message}");
            }
        }

        /// <summary>
        /// Check if file exists in vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_file_exists")]
        public static unsafe int FileExists(
            IntPtr vaultHandle,
            byte* filePathBytes,
            int filePathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == null || filePathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var filePath = GetUtf8String((IntPtr)filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                }

                bool exists = vault.FileExistsAsync(filePath).Result;
                return exists ? 1 : 0;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to check file existence: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to check file existence: {ex.Message}");
            }
        }

        #endregion

        #region Vault Handle Management

        /// <summary>
        /// Close vault and free resources.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_close_vault")]
        public static unsafe int CloseVault(IntPtr vaultHandle)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Vault handle not found");
                }

                RemoveHandle(vaultHandle);
                vault.CloseVaultAsync().Wait();
                vault.Dispose();

                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to close vault: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to close vault: {ex.Message}");
            }
        }

        #endregion

        #region Memory Management

        /// <summary>
        /// Free string allocated by TitanVault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_free_string")]
        public static unsafe void FreeString(IntPtr stringPtr)
        {
            try
            {
                if (stringPtr != IntPtr.Zero)
                {
                    // Overwritten first: some strings, such as recovery keys, are secrets.
                    var text = new Span<byte>(stringPtr.ToPointer(), MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)stringPtr).Length);
                    CryptographicOperations.ZeroMemory(text);
                    NativeMemory.Free(stringPtr.ToPointer());
                }
            }
            catch
            {
                // Ignore errors during cleanup
            }
        }

        /// <summary>
        /// Securely zero memory buffer.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_secure_zero_memory")]
        public static unsafe void SecureZeroMemory(IntPtr buffer, int size)
        {
            try
            {
                if (buffer != IntPtr.Zero && size > 0)
                {
                    var span = new Span<byte>(buffer.ToPointer(), size);
                    CryptographicOperations.ZeroMemory(span);
                }
            }
            catch
            {
                // Ignore errors during cleanup
            }
        }

        #endregion

        #region Directory Operations

        /// <summary>
        /// Create directory in vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_create_directory")]
        public static unsafe int CreateDirectory(
            IntPtr vaultHandle,
            byte* directoryPathBytes,
            int directoryPathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || directoryPathBytes == null || directoryPathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var directoryPath = GetUtf8String((IntPtr)directoryPathBytes, directoryPathLength);
                if (string.IsNullOrEmpty(directoryPath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode directory path");
                }

                vault.CreateDirectoryAsync(directoryPath).Wait();
                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to create directory: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to create directory: {ex.Message}");
            }
        }

        /// <summary>
        /// Check if directory exists in vault.
        /// Returns 1 if exists, 0 if not, negative on error.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_directory_exists")]
        public static unsafe int DirectoryExists(
            IntPtr vaultHandle,
            IntPtr directoryPathBytes,
            int directoryPathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || directoryPathBytes == IntPtr.Zero || directoryPathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var directoryPath = GetUtf8String(directoryPathBytes, directoryPathLength);
                if (string.IsNullOrEmpty(directoryPath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode directory path");
                }

                var exists = vault.DirectoryExistsAsync(directoryPath).Result;
                return exists ? 1 : 0;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to check directory existence: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to check directory existence: {ex.Message}");
            }
        }

        /// <summary>
        /// Delete directory from vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_delete_directory")]
        public static unsafe int DeleteDirectory(
            IntPtr vaultHandle,
            IntPtr directoryPathBytes,
            int directoryPathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || directoryPathBytes == IntPtr.Zero || directoryPathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var directoryPath = GetUtf8String(directoryPathBytes, directoryPathLength);
                if (string.IsNullOrEmpty(directoryPath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode directory path");
                }

                vault.DeleteDirectoryAsync(directoryPath).Wait();
                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to delete directory: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to delete directory: {ex.Message}");
            }
        }

        /// <summary>
        /// Delete file from vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_delete_file")]
        public static unsafe int DeleteFile(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                }

                vault.DeleteFileAsync(filePath).Wait();
                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to delete file: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to delete file: {ex.Message}");
            }
        }

        #endregion

        #region Stream Operations

        private static readonly ConcurrentDictionary<IntPtr, Stream> _streamHandles = new();
        private static long _nextStreamHandle = 1000;

        private static IntPtr CreateStreamHandle(Stream stream)
        {
            var handle = new IntPtr(Interlocked.Increment(ref _nextStreamHandle));
            _streamHandles[handle] = stream;
            return handle;
        }

        private static Stream? GetStream(IntPtr handle)
        {
            return _streamHandles.TryGetValue(handle, out var stream) ? stream : null;
        }

        private static bool RemoveStreamHandle(IntPtr handle)
        {
            return _streamHandles.TryRemove(handle, out _);
        }

        /// <summary>
        /// Open file for reading as stream.
        /// Returns stream handle or zero on error.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_open_read_stream")]
        public static unsafe IntPtr OpenReadStream(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                    return IntPtr.Zero;
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                    return IntPtr.Zero;
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                    return IntPtr.Zero;
                }

                var stream = vault.OpenReadAsync(filePath).Result;
                return CreateStreamHandle(stream);
            }
            catch (AggregateException ex) when (ex.InnerException is FileNotFoundException)
            {
                Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, "File not found");
                return IntPtr.Zero;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to open read stream: {ex.InnerException.Message}");
                return IntPtr.Zero;
            }
            catch (FileNotFoundException)
            {
                Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, "File not found");
                return IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to open read stream: {ex.Message}");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Open file for writing as stream.
        /// Returns stream handle or zero on error.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_open_write_stream")]
        public static unsafe IntPtr OpenWriteStream(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                    return IntPtr.Zero;
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                    return IntPtr.Zero;
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                    return IntPtr.Zero;
                }

                var stream = vault.OpenWriteAsync(filePath).Result;
                return CreateStreamHandle(stream);
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to open write stream: {ex.InnerException.Message}");
                return IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to open write stream: {ex.Message}");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Open a file for chunk-aware RANDOM-ACCESS writing. The returned stream is seekable and
        /// writable, so callers can titan_vault_stream_seek to an arbitrary byte offset and overwrite
        /// bytes there (the covering chunk(s) are transparently re-encrypted). Higher overhead than
        /// titan_vault_open_write_stream, which is sequential/append-only. Returns a stream handle or
        /// zero on error. Close it with titan_vault_close_stream.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_open_random_write_stream")]
        public static unsafe IntPtr OpenRandomWriteStream(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                    return IntPtr.Zero;
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                    return IntPtr.Zero;
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                    return IntPtr.Zero;
                }

                var stream = vault.OpenWriteAsync(filePath, requestRandomWrite: true).Result;
                return CreateStreamHandle(stream);
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to open random-write stream: {ex.InnerException.Message}");
                return IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to open random-write stream: {ex.Message}");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Open file with specific flags as stream.
        /// Returns stream handle or zero on error.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_open_stream_with_flags")]
        public static unsafe IntPtr OpenStreamWithFlags(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength,
            int openFlags)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                    return IntPtr.Zero;
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                    return IntPtr.Zero;
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                    return IntPtr.Zero;
                }

                // Convert integer flags to OpenFlags enum
                var flags = (StorageLib.Abstractions.OpenFlags)openFlags;
                
                var stream = vault.OpenAsync(filePath, flags).Result;
                return CreateStreamHandle(stream);
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to open stream with flags: {ex.InnerException.Message}");
                return IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to open stream with flags: {ex.Message}");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Read from stream.
        /// Returns number of bytes read, or negative on error.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_stream_read")]
        public static unsafe int StreamRead(
            IntPtr streamHandle,
            IntPtr buffer,
            int count)
        {
            try
            {
                if (streamHandle == IntPtr.Zero || buffer == IntPtr.Zero || count <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var stream = GetStream(streamHandle);
                if (stream == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                // Decrypt straight into the caller's buffer: no managed copy per call.
                return stream.Read(new Span<byte>((void*)buffer, count));
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to read from stream: {ex.Message}");
            }
        }

        /// <summary>
        /// Write to stream.
        /// Returns number of bytes written, or negative on error.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_stream_write")]
        public static unsafe int StreamWrite(
            IntPtr streamHandle,
            IntPtr buffer,
            int count)
        {
            try
            {
                if (streamHandle == IntPtr.Zero || buffer == IntPtr.Zero || count <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var stream = GetStream(streamHandle);
                if (stream == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                // Encrypt straight from the caller's buffer: no managed copy per call.
                stream.Write(new ReadOnlySpan<byte>((void*)buffer, count));
                return count;
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to write to stream: {ex.Message}");
            }
        }

        /// <summary>
        /// Seek to a specific position in the stream.
        /// Returns the new position or negative error code.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_stream_seek")]
        public static unsafe long StreamSeek(
            IntPtr streamHandle,
            long offset,
            int origin)
        {
            try
            {
                if (streamHandle == IntPtr.Zero)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                var stream = GetStream(streamHandle);
                if (stream == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                if (!stream.CanSeek)
                {
                    return Fail(TITAN_VAULT_ERROR_UNSUPPORTED_FORMAT, "Stream does not support seeking");
                }

                SeekOrigin seekOrigin = origin switch
                {
                    0 => SeekOrigin.Begin,
                    1 => SeekOrigin.Current,
                    2 => SeekOrigin.End,
                    _ => throw new ArgumentException("Invalid seek origin")
                };

                return stream.Seek(offset, seekOrigin);
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to seek stream: {ex.Message}");
            }
        }

        /// <summary>
        /// Get the current position in the stream.
        /// Returns position or negative error code.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_stream_get_position")]
        public static unsafe long StreamGetPosition(IntPtr streamHandle)
        {
            try
            {
                if (streamHandle == IntPtr.Zero)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                var stream = GetStream(streamHandle);
                if (stream == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                return stream.Position;
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to get stream position: {ex.Message}");
            }
        }

        /// <summary>
        /// Get the length of the stream.
        /// Returns length or negative error code.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_stream_get_length")]
        public static unsafe long StreamGetLength(IntPtr streamHandle)
        {
            try
            {
                if (streamHandle == IntPtr.Zero)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                var stream = GetStream(streamHandle);
                if (stream == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                return stream.Length;
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to get stream length: {ex.Message}");
            }
        }

        /// <summary>
        /// Set the length of a writable stream.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_stream_set_length")]
        public static unsafe int StreamSetLength(
            IntPtr streamHandle,
            long length)
        {
            try
            {
                if (streamHandle == IntPtr.Zero || length < 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var stream = GetStream(streamHandle);
                if (stream == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                if (!stream.CanWrite)
                {
                    return Fail(TITAN_VAULT_ERROR_ACCESS_DENIED, "Stream is not writable");
                }

                stream.SetLength(length);
                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to set stream length: {ex.Message}");
            }
        }

        /// <summary>
        /// Flush any pending writes to the stream.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_stream_flush")]
        public static unsafe int StreamFlush(IntPtr streamHandle)
        {
            try
            {
                if (streamHandle == IntPtr.Zero)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                var stream = GetStream(streamHandle);
                if (stream == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                stream.Flush();
                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to flush stream: {ex.Message}");
            }
        }

        /// <summary>
        /// Close stream and free resources. The handle is gone afterwards in any case. An error means that the last
        /// written data may be missing from the file; random-write streams of Cryptomator vaults do not report it.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_close_stream")]
        public static unsafe int CloseStream(IntPtr streamHandle)
        {
            try
            {
                if (streamHandle == IntPtr.Zero)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid stream handle");
                }

                var stream = GetStream(streamHandle);
                if (stream == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Stream handle not found");
                }

                RemoveStreamHandle(streamHandle);
                stream.Dispose();

                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to close stream: {ex.Message}");
            }
        }

        #endregion

        #region Advanced File Operations

        /// <summary>
        /// Lists a directory. <paramref name="maxEntries"/> is in/out: the capacity, then the number of entries. A buffer
        /// that is too small, or NULL while there are entries, gives INSUFFICIENT_BUFFER with the number needed, and
        /// nothing is allocated. Returns the number written, or a negative error code.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_list_directory")]
        public static unsafe int ListDirectory(
            IntPtr vaultHandle,
            IntPtr directoryPathBytes,
            int directoryPathLength,
            IntPtr entriesBuffer,
            IntPtr maxEntries)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || directoryPathBytes == IntPtr.Zero || directoryPathLength <= 0
                    || maxEntries == IntPtr.Zero || Marshal.ReadInt32(maxEntries) < 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var directoryPath = GetUtf8String(directoryPathBytes, directoryPathLength);
                if (string.IsNullOrEmpty(directoryPath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode directory path");
                }

                var entries = vault.ListDirectoryAsync(directoryPath).Result;
                var entryList = entries.ToList();
                int capacity = Marshal.ReadInt32(maxEntries);
                Marshal.WriteInt32(maxEntries, entryList.Count);
                if (entryList.Count > capacity || (entriesBuffer == IntPtr.Zero && entryList.Count > 0))
                {
                    return Fail(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, $"The buffer is too small: {entryList.Count} entries");
                }

                // Write entry names to buffer as null-terminated UTF-8 strings
                IntPtr* entryPtrs = (IntPtr*)entriesBuffer;
                for (int i = 0; i < entryList.Count; i++)
                {
                    entryPtrs[i] = AllocateUtf8String(entryList[i].Filename);
                }

                return entryList.Count;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to list directory: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to list directory: {ex.Message}");
            }
        }

        /// <summary>
        /// Get file information (size, modified time, etc.).
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_get_file_info")]
        public static unsafe int GetFileInfo(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength,
            IntPtr fileSizePtr,
            IntPtr lastModifiedPtr)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                }

                var fileInfo = vault.GetFileInfoAsync(filePath).Result;
                if (fileInfo == null)
                {
                    return Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, "File not found");
                }

                if (fileSizePtr != IntPtr.Zero)
                {
                    Marshal.WriteInt64(fileSizePtr, fileInfo.Size);
                }

                if (lastModifiedPtr != IntPtr.Zero)
                {
                    // Write as Unix timestamp (seconds since epoch)
                    var unixTime = ((DateTimeOffset)fileInfo.LastModified).ToUnixTimeSeconds();
                    Marshal.WriteInt64(lastModifiedPtr, unixTime);
                }

                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to get file info: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to get file info: {ex.Message}");
            }
        }

        /// <summary>
        /// Move/rename file or directory in vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_move")]
        public static unsafe int MoveEntry(
            IntPtr vaultHandle,
            IntPtr sourcePathBytes,
            int sourcePathLength,
            IntPtr destinationPathBytes,
            int destinationPathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || sourcePathBytes == IntPtr.Zero || sourcePathLength <= 0 ||
                    destinationPathBytes == IntPtr.Zero || destinationPathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var sourcePath = GetUtf8String(sourcePathBytes, sourcePathLength);
                var destinationPath = GetUtf8String(destinationPathBytes, destinationPathLength);

                if (string.IsNullOrEmpty(sourcePath) || string.IsNullOrEmpty(destinationPath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode paths");
                }

                vault.MoveAsync(sourcePath, destinationPath, true).Wait(); // overwrite = true
                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to move entry: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to move entry: {ex.Message}");
            }
        }

        /// <summary>
        /// Read text file from vault as UTF-8 string.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_read_all_text")]
        public static unsafe IntPtr ReadAllText(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                    return IntPtr.Zero;
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                    return IntPtr.Zero;
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                if (string.IsNullOrEmpty(filePath))
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode file path");
                    return IntPtr.Zero;
                }

                var text = vault.ReadAllTextAsync(filePath).Result;
                return AllocateUtf8String(text);
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to read text file: {ex.InnerException.Message}");
                return IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to read text file: {ex.Message}");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Write text to file in vault as UTF-8.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_write_all_text")]
        public static unsafe int WriteAllText(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength,
            IntPtr textBytes,
            int textLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0 ||
                    textBytes == IntPtr.Zero || textLength < 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                var text = GetUtf8String(textBytes, textLength);

                if (string.IsNullOrEmpty(filePath) || text == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode parameters");
                }

                vault.WriteAllTextAsync(filePath, text).Wait();
                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to write text file: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to write text file: {ex.Message}");
            }
        }

        /// <summary>
        /// Append text to file in vault as UTF-8.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_append_all_text")]
        public static unsafe int AppendAllText(
            IntPtr vaultHandle,
            IntPtr filePathBytes,
            int filePathLength,
            IntPtr textBytes,
            int textLength)
        {
            try
            {
                if (vaultHandle == IntPtr.Zero || filePathBytes == IntPtr.Zero || filePathLength <= 0 ||
                    textBytes == IntPtr.Zero || textLength < 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vault = GetVault(vaultHandle);
                if (vault == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                }

                var filePath = GetUtf8String(filePathBytes, filePathLength);
                var text = GetUtf8String(textBytes, textLength);

                if (string.IsNullOrEmpty(filePath) || text == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode parameters");
                }

                vault.AppendAllTextAsync(filePath, text).Wait();
                return TITAN_VAULT_SUCCESS;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to append text file: {ex.InnerException.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to append text file: {ex.Message}");
            }
        }

        #endregion

        #region Advanced Vault Operations

        /// <summary>
        /// Backup vault files to specified directory.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_backup_files")]
        public static unsafe int BackupVaultFiles(
            IntPtr vaultPathBytes,
            int vaultPathLength,
            IntPtr backupPathBytes,
            int backupPathLength,
            int overwriteExisting)
        {
            try
            {
                if (vaultPathBytes == IntPtr.Zero || vaultPathLength <= 0 ||
                    backupPathBytes == IntPtr.Zero || backupPathLength <= 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid parameters");
                }

                var vaultPath = GetUtf8String(vaultPathBytes, vaultPathLength);
                var backupPath = GetUtf8String(backupPathBytes, backupPathLength);

                if (string.IsNullOrEmpty(vaultPath) || string.IsNullOrEmpty(backupPath))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Failed to decode parameters");
                }

                try
                {
                    VaultManager.BackupVaultFilesAsync(vaultPath, backupPath, overwriteExisting != 0).Wait();
                    return TITAN_VAULT_SUCCESS;
                }
                catch (AggregateException ex) when (ex.InnerException is DirectoryNotFoundException)
                {
                    return Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, "Vault directory not found");
                }
                catch (AggregateException ex) when (ex.InnerException is FileNotFoundException)
                {
                    return Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, "Required vault files not found");
                }
                catch (AggregateException ex) when (ex.InnerException is IOException)
                {
                    return Fail(TITAN_VAULT_ERROR_ACCESS_DENIED, $"I/O error during backup: {ex.InnerException.Message}");
                }
                catch (AggregateException ex) when (ex.InnerException != null)
                {
                    return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to backup vault files: {ex.InnerException.Message}");
                }
            }
            catch (DirectoryNotFoundException)
            {
                return Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, "Vault directory not found");
            }
            catch (FileNotFoundException)
            {
                return Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, "Required vault files not found");
            }
            catch (IOException ex)
            {
                return Fail(TITAN_VAULT_ERROR_ACCESS_DENIED, $"I/O error during backup: {ex.Message}");
            }
            catch (Exception ex)
            {
                return Fail(TITAN_VAULT_ERROR_INTERNAL, $"Failed to backup vault files: {ex.Message}");
            }
        }

        #endregion

        #region Helper Methods

        private static unsafe IntPtr AllocateUtf8String(string str)
        {
            if (string.IsNullOrEmpty(str))
                return IntPtr.Zero;

            // Encoded straight into the native buffer: a recovery key passes through here, and a managed copy of its
            // bytes would stay in the heap until the collector happens to overwrite it.
            int length = Encoding.UTF8.GetByteCount(str);
            byte* ptr = (byte*)NativeMemory.Alloc((nuint)length + 1);
            Encoding.UTF8.GetBytes(str, new Span<byte>(ptr, length));
            ptr[length] = 0;
            return new IntPtr(ptr);
        }

        private static unsafe string? GetUtf8String(IntPtr ptr, int length)
        {
            if (ptr == IntPtr.Zero || length <= 0)
                return null;

            var bytes = new byte[length];
            Marshal.Copy(ptr, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        private static unsafe char[]? GetPasswordChars(IntPtr ptr, int length)
        {
            if (ptr == IntPtr.Zero || length <= 0)
                return null;

            var bytes = new byte[length];
            Marshal.Copy(ptr, bytes, 0, length);
            
            try
            {
                return Encoding.UTF8.GetChars(bytes);
            }
            finally
            {
                // Clear the temporary byte array
                CryptographicOperations.ZeroMemory(bytes);
            }
        }

        #endregion

        #region Debug Logging


        private static void DebugLog(string message)
        {
            if (DEBUG_ENABLED)
            {
                Console.WriteLine($"[TitanVault DEBUG] {message}");
            }
        }

        #endregion

    }
} 