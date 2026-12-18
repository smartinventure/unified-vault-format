using System.Collections;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Files that a failed move or deletion left uncertain are taken for gone by what happens at their path or at a
    /// folder above it, and by nothing at a neighbouring path; none stays once its last handle is closed.
    /// </summary>
    [TestClass]
    public class OpenFileRegistryUncertainTests
    {
        [TestMethod]
        public void EventAtAParentFolder_MarksTheUncertainFileGone()
        {
            var registry = new OpenFileRegistry(new StorageCallGuard());
            OpenFileReference file = registry.Acquire("/d/a", isWriter: true);
            registry.Detach("/d/a", isGone: false);

            registry.Detach("/d", isGone: true);

            Assert.IsTrue(file.File.IsGone);
            Assert.AreEqual(0, UncertainCount(registry));
            file.Dispose();
        }

        [TestMethod]
        public void MoveOfAParentFolder_MarksTheUncertainFileGone()
        {
            var registry = new OpenFileRegistry(new StorageCallGuard());
            OpenFileReference file = registry.Acquire("/d/a", isWriter: true);
            registry.Detach("/d/a", isGone: false);

            registry.Move("/d", "/e");

            Assert.IsTrue(file.File.IsGone);
            file.Dispose();
        }

        [TestMethod]
        public void EventsAtANeighbouringPath_LeaveTheUncertainFileAlone()
        {
            var registry = new OpenFileRegistry(new StorageCallGuard());
            OpenFileReference file = registry.Acquire("/d/ab", isWriter: true);
            registry.Detach("/d/ab", isGone: false);

            registry.Detach("/d/a", isGone: true);
            registry.Acquire("/d/a", isWriter: false).Dispose();
            registry.Move("/d/a", "/d/x");

            Assert.IsFalse(file.File.IsGone);
            Assert.AreEqual(1, UncertainCount(registry));
            file.Dispose();
        }

        [TestMethod]
        public void LastHandleClosed_LeavesNothingBehind()
        {
            var registry = new OpenFileRegistry(new StorageCallGuard());
            OpenFileReference first = registry.Acquire(@"\d\a", isWriter: true);
            OpenFileReference second = registry.Acquire("/d/a", isWriter: false);
            registry.Detach("/d/a", isGone: false);

            first.Dispose();
            Assert.AreEqual(1, UncertainCount(registry), "a handle is still open");
            second.Dispose();

            Assert.AreEqual(0, UncertainCount(registry));
        }

        private static int UncertainCount(OpenFileRegistry registry) =>
            ((ICollection)typeof(OpenFileRegistry).GetField("_uncertain", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(registry)!).Count;
    }
}
