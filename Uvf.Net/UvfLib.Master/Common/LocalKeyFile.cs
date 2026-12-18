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
        /// <summary>Writes the content next to the file, waits until it is on the disk, and renames it over the file.</summary>
        /// <exception cref="IOException">It failed, and the old file is still there.</exception>
        public static async Task ReplaceAsync(string path, byte[] content)
        {
            string temporaryPath = VaultTemporaryFile.NewNameFor(path);
            try
            {
                await using (var stream = new FileStream(temporaryPath, OptionsFor(path)))
                {
                    await stream.WriteAsync(content).ConfigureAwait(false);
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

        // The new file gets the permissions of the old one, which can be stricter than the default.
        private static FileStreamOptions OptionsFor(string path)
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = File.GetUnixFileMode(path);
            }

            return options;
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The caller gets the first error. The leftover is never read.
            }
        }
    }
}
