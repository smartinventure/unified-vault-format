using Microsoft.Win32.SafeHandles;

namespace UvfLib.Master.Common
{
    /// <summary>Replaces a key file in a folder of this computer in one step.</summary>
    /// <remarks>
    /// The file system has either the old or the new file under the name, whenever the power fails. Storages can't promise
    /// that: their move deletes the old file first, and only for vault.uvf does the next opening finish an interrupted one
    /// (<see cref="VaultFileReplacement"/>). Cryptomator would not find a masterkey.cryptomator that is missing.
    /// </remarks>
    internal static class LocalKeyFile
    {
        /// <summary>
        /// Writes the content next to the file, waits until it is on the disk, and renames it over the file. If the path is
        /// a symbolic link, the file it leads to is replaced and the link stays.
        /// </summary>
        /// <remarks>
        /// The new file has the permission bits of the old one, but it belongs to the user (and group) of this process.
        /// </remarks>
        /// <exception cref="IOException">It failed, and the old file is still there.</exception>
        public static async Task ReplaceAsync(string path, byte[] content)
        {
            path = File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
            string temporaryPath = VaultTemporaryFile.NewNameFor(path);
            try
            {
                await using (var stream = new FileStream(temporaryPath, OptionsFor(path)))
                {
                    await stream.WriteAsync(content).ConfigureAwait(false);
                    CopyPermissions(path, stream.SafeFileHandle);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporaryPath, path, overwrite: true);
            }
            catch
            {
                TryDelete(temporaryPath);
                throw;
            }
        }

        // Until it is complete, at most this user can open the new file, and only if the old one allows it.
        private static FileStreamOptions OptionsFor(string path)
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = File.GetUnixFileMode(path) & (UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return options;
        }

        // Set explicitly, because the umask takes permissions away from a file that is created.
        private static void CopyPermissions(string path, SafeFileHandle newFile)
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            // A file system without permissions (FAT) shows the same for every file, and can refuse to set them.
            UnixFileMode mode = File.GetUnixFileMode(path);
            if (File.GetUnixFileMode(newFile) != mode)
            {
                File.SetUnixFileMode(newFile, mode);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The caller gets the first error. A leftover is ignored: nothing looks for those of masterkey.cryptomator.
            }
        }
    }
}
