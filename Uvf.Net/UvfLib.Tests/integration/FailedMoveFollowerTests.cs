using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Common;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>What an open file is taken for after a move below a vault failed.</summary>
    [TestClass]
    public class FailedMoveFollowerTests
    {
        /// <summary>
        /// A move that may not replace its destination and fails leaves the destination as it was: a handle open on it
        /// keeps its file, as when somebody created the destination just after the vault checked that it was free.
        /// </summary>
        [TestMethod]
        public async Task MoveWithoutOverwriteFails_OpenDestinationStaysAttached()
        {
            var storage = new NumberedHandleStorage();
            await storage.InitializeAsync("memory://", "/");
            await StorageFileContent.WriteAsync(storage, "/a", [1, 2, 3]);
            await StorageFileContent.WriteAsync(storage, "/b", [4, 5, 6]);
            var files = new UnderlyingFiles(storage);
            OpenedFile opened;
            using (FileReservation reserved = await files.ReserveAsync(["/b"], CancellationToken.None))
            {
                opened = await files.OpenAsync("/b", OpenFlags.ReadWrite, reserved.At("/b"), CancellationToken.None);
            }

            using (await files.ReserveAsync(["/a", "/b"], CancellationToken.None))
            {
                bool isMoved = true;
                try
                {
                    await files.MoveAsync("/a", "/b", overwrite: false, CancellationToken.None);
                }
                catch (Exception)
                {
                    isMoved = false; // the destination exists
                }

                Assert.IsFalse(isMoved, "the storage refuses to replace the destination");
            }

            Assert.IsFalse(opened.State.IsDetached, "the destination was never replaced");
            await opened.CloseAsync(CancellationToken.None);
        }
    }
}
