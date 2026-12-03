using System;
using System.Runtime.InteropServices;
using Lulu.UvcCamera.Native;
using NUnit.Framework;

namespace Lulu.UvcCamera.Tests.Editor
{
    // Sync test bindings and the DLL without a camera (the flash window itself needs a
    // camera filming it: uvc-probe flash, or a manual run in the sandbox).
    public class UvcSyncTestTests
    {
        [Test]
        public void NativeStructsMatchHeader()
        {
            // Keep in sync with native/tests/unit/abi_layout_test.cpp.
            Assert.AreEqual(16, Marshal.SizeOf<UvcSyncParamsNative>());
            Assert.AreEqual(80, Marshal.SizeOf<UvcSyncResultNative>());
            Assert.AreEqual(16, (int)Marshal.OffsetOf<UvcSyncResultNative>("offsetMs"));
            Assert.AreEqual(56, (int)Marshal.OffsetOf<UvcSyncResultNative>("relativeMs"));
            Assert.AreEqual(72, (int)Marshal.OffsetOf<UvcSyncResultNative>("suggestedTimestampOffset"));
        }

        [Test]
        public void IdleWithoutATest()
        {
            var status = UvcSyncTest.Status;
            Assert.AreEqual(UvcSyncState.Idle, status.State);
            Assert.IsFalse(status.IsRunning);
            Assert.IsFalse(UvcSyncTest.Cancel(), "nothing to cancel");
            CollectionAssert.IsEmpty(UvcSyncTest.GetResults());
        }

        [Test]
        public void StartRejectsNoOrTooManyCameras()
        {
            Assert.Throws<ArgumentException>(() => UvcSyncTest.Start(null));
            Assert.Throws<ArgumentException>(() => UvcSyncTest.Start(new UvcCamera[0]));
            Assert.Throws<ArgumentException>(() => UvcSyncTest.Start(new UvcCamera[4]));
            Assert.AreEqual(UvcSyncState.Idle, UvcSyncTest.Status.State);
        }

        [Test]
        public void ResultTextDescribesUnmeasuredCameras()
        {
            var n = new UvcSyncResultNative { flips = 0, contrast = 7 };
            var r = new UvcSyncResult(null, n);
            Assert.IsFalse(r.Measured);
            StringAssert.Contains("did not see the flashes", r.ToString());
            Assert.AreEqual(0, UvcSyncTest.ApplySuggestedOffsets(new[] { r }));
        }
    }
}
