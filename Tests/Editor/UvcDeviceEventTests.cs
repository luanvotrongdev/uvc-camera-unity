using System.Collections.Generic;
using System.Linq;
using Lulu.UvcCamera.Native;
using NUnit.Framework;

namespace Lulu.UvcCamera.Tests.Editor
{
    // Device events: the snapshot diff (pure) and the DLL's watcher calls (no plug/unplug
    // happens during the test run, so the queue is empty).
    public unsafe class UvcDeviceEventTests
    {
        private static UvcDeviceInfo Dev(string symlink) => new UvcDeviceInfo { Symlink = symlink, Name = symlink };

        private static (List<string> removed, List<string> added) Diff(string[] before, string[] now, params string[] bounced)
        {
            var removed = new List<string>();
            var added = new List<UvcDeviceInfo>();
            UvcDeviceDiff.Compute(before.Select(Dev).ToList(), now.Select(Dev).ToList(), bounced, removed, added);
            return (removed, added.Select(d => d.Symlink).ToList());
        }

        [Test]
        public void NoChangeReportsNothing()
        {
            var (removed, added) = Diff(new[] { "a", "b" }, new[] { "b", "a" });
            CollectionAssert.IsEmpty(removed);
            CollectionAssert.IsEmpty(added);
        }

        [Test]
        public void PluggedAndUnpluggedCameras()
        {
            var (removed, added) = Diff(new[] { "a", "b" }, new[] { "b", "c" });
            CollectionAssert.AreEqual(new[] { "a" }, removed);
            CollectionAssert.AreEqual(new[] { "c" }, added);
        }

        [Test]
        public void UnplugAndReplugBetweenRefreshesIsRemovedThenAdded()
        {
            // "a" is in both snapshots, but the watcher saw it removed: its sessions went Lost.
            var (removed, added) = Diff(new[] { "a", "b" }, new[] { "a", "b" }, "A");
            CollectionAssert.AreEqual(new[] { "a" }, removed);
            CollectionAssert.AreEqual(new[] { "a" }, added);
        }

        [Test]
        public void RemovedEventForAGoneCameraIsReportedOnce()
        {
            var (removed, added) = Diff(new[] { "a" }, new string[0], "a", "a");
            CollectionAssert.AreEqual(new[] { "a" }, removed);
            CollectionAssert.IsEmpty(added);
        }

        [Test]
        public void SymlinksCompareCaseInsensitively()
        {
            var (removed, added) = Diff(new[] { @"\\?\usb#vid_32e4" }, new[] { @"\\?\USB#VID_32E4" });
            CollectionAssert.IsEmpty(removed);
            CollectionAssert.IsEmpty(added);
        }

        [Test]
        public void DllWatcherCallsSucceedWithoutEvents()
        {
            Assert.AreEqual(UvcResult.S_OK, UvcNative.UvcCam_GetDeviceListVersion(out long version));
            Assert.GreaterOrEqual(version, 0);
            UvcDeviceEventNative e;
            while (UvcNative.UvcCam_PollDeviceEvent(&e) == UvcResult.S_OK) { }  // drain leftovers
            Assert.AreEqual(UvcResult.S_FALSE, UvcNative.UvcCam_PollDeviceEvent(&e));
            Assert.AreEqual(0, e.kind);
        }
    }
}
