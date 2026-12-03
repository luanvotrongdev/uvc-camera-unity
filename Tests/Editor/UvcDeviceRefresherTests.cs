using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Lulu.UvcCamera.Native;
using NUnit.Framework;

namespace Lulu.UvcCamera.Tests.Editor
{
    // The background device refresh, through the real DLL. Pass with or without cameras:
    // never assert a device count.
    public class UvcDeviceRefresherTests
    {
        private static bool WaitTake(UvcDeviceRefresher r, out List<UvcDeviceInfo> devices, out int hr)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 10)
            {
                if (r.TryTake(out devices, out hr)) return true;
                Thread.Sleep(5);
            }
            devices = null;
            hr = 0;
            return false;
        }

        [Test]
        public void TakeWithoutStartIsFalse()
        {
            var r = new UvcDeviceRefresher();
            Assert.IsFalse(r.IsBusy);
            Assert.IsFalse(r.TryTake(out var devices, out _));
            Assert.IsNull(devices);
        }

        [Test]
        public void StartReturnsAtOnceAndTheResultArrivesLater()
        {
            // The cost the main thread used to pay: a synchronous read.
            var syncList = new List<UvcDeviceInfo>();
            var sync = Stopwatch.StartNew();
            Assert.AreEqual(UvcResult.S_OK, UvcDeviceList.Read(syncList));
            double syncMs = sync.Elapsed.TotalMilliseconds;

            var r = new UvcDeviceRefresher();
            var start = Stopwatch.StartNew();
            Assert.IsTrue(r.Start());
            double startMs = start.Elapsed.TotalMilliseconds;
            Assert.IsTrue(r.IsBusy);
            Assert.IsTrue(WaitTake(r, out var devices, out int hr), "no result within 10 s");
            TestContext.WriteLine($"synchronous read {syncMs:0.0} ms ({syncList.Count} camera(s)); Start() {startMs:0.00} ms");
            Assert.Less(startMs, 20, "Start only queues the work");
            Assert.AreEqual(UvcResult.S_OK, hr);
            Assert.IsNotNull(devices);
            Assert.AreEqual(syncList.Count, devices.Count);
            Assert.IsFalse(r.IsBusy, "free again once taken");
        }

        [Test]
        public void OneRefreshAtATime()
        {
            var r = new UvcDeviceRefresher();
            Assert.IsTrue(r.Start());
            Assert.IsFalse(r.Start(), "busy until its result is taken");
            Assert.IsTrue(WaitTake(r, out _, out _));
            Assert.IsFalse(r.TryTake(out _, out _), "taken once");
            Assert.IsTrue(r.Start(), "can run again");
            Assert.IsTrue(WaitTake(r, out _, out _));
        }

        [Test]
        public void BackgroundAndSynchronousReadsDoNotMixSnapshots()
        {
            var r = new UvcDeviceRefresher();
            var syncList = new List<UvcDeviceInfo>();
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(r.Start());
                Assert.AreEqual(UvcResult.S_OK, UvcDeviceList.Read(syncList));
                Assert.IsTrue(WaitTake(r, out var devices, out int hr));
                Assert.AreEqual(UvcResult.S_OK, hr);
                Assert.AreEqual(syncList.Count, devices.Count);
                var seen = new HashSet<string>();
                foreach (var d in devices) Assert.IsTrue(seen.Add(d.Symlink.ToLowerInvariant()), "a device twice");
            }
        }
    }
}
