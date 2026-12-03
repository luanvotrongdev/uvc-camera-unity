using System.Collections.Generic;
using System.Text.RegularExpressions;
using Lulu.UvcCamera.Native;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Lulu.UvcCamera.Tests.Editor
{
    // EditMode tests: bindings and the DLL without a camera. Pass with or without cameras.
    public unsafe class UvcBindingTests
    {
        [Test]
        public void FixedStringStopsAtTerminatorOrCapacity()
        {
            char* text = stackalloc char[4];
            text[0] = 'a'; text[1] = 'b'; text[2] = '\0'; text[3] = 'z';
            Assert.AreEqual("ab", UvcText.FromFixed(text, 4));
            text[2] = 'c'; text[3] = 'd';  // no terminator at all
            Assert.AreEqual("abcd", UvcText.FromFixed(text, 4));
            Assert.AreEqual("", UvcText.FromFixed(text, 0));
        }

        [Test]
        public void ControlFlagsMapToProperties()
        {
            var n = new UvcControlInfoNative
            {
                control = (int)UvcControl.Exposure, minimum = -11, maximum = -2, step = 1, defaultValue = -6,
                currentValue = -6, flags = UvcControlFlags.AutoSupported | UvcControlFlags.ManualSupported |
                                           UvcControlFlags.Auto | UvcControlFlags.CurrentValid,
            };
            var c = UvcDeviceList.FromNative(n);
            Assert.AreEqual(UvcControl.Exposure, c.Control);
            Assert.AreEqual(-11, c.Minimum);
            Assert.AreEqual(-2, c.Maximum);
            Assert.IsTrue(c.AutoSupported && c.ManualSupported && c.IsAuto && c.CurrentValid);

            n.flags = UvcControlFlags.ManualSupported;
            c = UvcDeviceList.FromNative(n);
            Assert.IsFalse(c.AutoSupported || c.IsAuto || c.CurrentValid);
            Assert.IsTrue(c.ManualSupported);
        }

        [Test]
        public void FourccText()
        {
            Assert.AreEqual("MJPG", UvcFourcc.ToText(UvcFourcc.MJPG));
            Assert.AreEqual("NV12", UvcFourcc.ToText(UvcFourcc.NV12));
            Assert.AreEqual("????", UvcFourcc.ToText(0));
        }

        [Test]
        public void ExceptionMessageNamesTheError()
        {
            var e = new UvcException("Open", UvcResult.E_MODE_NOT_FOUND);
            StringAssert.Contains("mode not offered", e.Message);
            StringAssert.Contains("0x80040204", e.Message);
            Assert.AreEqual(UvcResult.E_MODE_NOT_FOUND, e.HResult32);
        }

        [Test]
        public void DefaultFrameIsInvalidAndDisposeIsANoOp()
        {
            var frame = default(UvcFrame);
            Assert.IsFalse(frame.IsValid);
            frame.Dispose();
            frame.Dispose();
            Assert.Throws<System.InvalidOperationException>(() => { var _ = frame.Data; });
        }

        // ---- Through the DLL (no camera needed) ----

        [Test]
        public void DllApiVersionMatchesBindings()
        {
            Assert.AreEqual(UvcNative.ApiVersion, UvcNative.UvcCam_GetApiVersion());
        }

        // EditMode tests open no camera, so the DLL holds nothing between them.
        [Test]
        public void ResourceCountsAreEmptyWithNothingOpen()
        {
            var counts = UvcDiagnostics.GetResourceCounts();
            Assert.IsTrue(counts.IsEmpty, counts.ToString());
            Assert.AreEqual(0, counts.PoolBytes);
        }

        [Test]
        public void DeviceListReadsWithOrWithoutCameras()
        {
            var devices = new List<UvcDeviceInfo>();
            Assert.AreEqual(UvcResult.S_OK, UvcDeviceList.Read(devices));
            foreach (var d in devices)
            {
                Assert.IsFalse(string.IsNullOrEmpty(d.Symlink), "every device has a symlink");
                Assert.IsNotNull(d.Modes);
                Assert.IsNotNull(d.Controls);
            }
        }

        [Test]
        public void LogBridgeForwardsNativeLinesToTheConsole()
        {
            var previous = UvcLog.MinimumLevel;
            bool wasInstalled = UvcLog.IsInstalled;
            try
            {
                UvcLog.MinimumLevel = UvcLogLevel.Debug;
                UvcLog.Install();
                // RefreshDevices logs a Debug line on the calling thread.
                LogAssert.Expect(LogType.Log, new Regex(@"^\[UvcCamera\] device refresh: \d+ camera\(s\)$"));
                Assert.AreEqual(UvcResult.S_OK, UvcDeviceList.Read(new List<UvcDeviceInfo>()));
            }
            finally
            {
                if (!wasInstalled) UvcLog.Uninstall();
                UvcLog.MinimumLevel = previous;
            }
        }

        [Test]
        public void LogBridgeUninstallStopsForwarding()
        {
            bool wasInstalled = UvcLog.IsInstalled;
            var previous = UvcLog.MinimumLevel;
            try
            {
                UvcLog.MinimumLevel = UvcLogLevel.Debug;
                UvcLog.Install();
                UvcLog.Uninstall();
                Assert.IsFalse(UvcLog.IsInstalled);
                UvcDeviceList.Read(new List<UvcDeviceInfo>());
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                if (wasInstalled) UvcLog.Install();
                UvcLog.MinimumLevel = previous;
            }
        }
    }
}
