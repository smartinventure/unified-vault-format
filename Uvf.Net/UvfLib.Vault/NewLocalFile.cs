using System;
using System.IO;
using UvfLib.Core.Api;

namespace UvfLib.Vault
{
    /// <summary>Creates key files of a new vault in a folder of this computer. No file of somebody else is replaced or deleted.</summary>
    internal static class NewLocalFile
    {
        /// <summary>Creates the file and waits until it is on the disk. If writing fails, the file is deleted again.</summary>
        /// <exception cref="VaultExistsException">The file exists.</exception>
        public static void Create(string path, byte[] content)
        {
            // From here on the file is ours: opening fails if somebody else has created it.
            FileStream stream = Open(path);
            try
            {
                using (stream)
                {
                    stream.Write(content);
                    stream.Flush(flushToDisk: true);
                }
            }
            catch
            {
                IgnoreFileErrors(() => File.Delete(path));
                throw;
            }
        }

        /// <summary>Deletes the file if that is possible, but only if it still has this content.</summary>
        public static void TryDelete(string path, byte[] content)
            => IgnoreFileErrors(() =>
            {
                if (File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
                {
                    File.Delete(path);
                }
            });

        private static FileStream Open(string path)
        {
            try
            {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(path))
            {
                throw new VaultExistsException(Path.GetFileName(path));
            }
        }

        // Used for cleaning up after an error, which is the one to report.
        private static void IgnoreFileErrors(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
