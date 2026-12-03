using System.Runtime.InteropServices;
using NUnit.Framework;

namespace Lulu.UvcCamera.Tests.Editor
{
    // EditMode tests: no DLL, no camera. TODO(M2): manager/camera against mocks, fake plug/unplug.
    public class UvcModeTests
    {
        [Test]
        public void MjpgHelperBuildsMode()
        {
            var m = UvcMode.Mjpg(1920, 1080, 50);
            Assert.AreEqual(UvcFourcc.MJPG, m.Fourcc);
            Assert.AreEqual(50.0, m.Fps, 1e-9);
        }

        [Test]
        public void WithFpsChangesOnlyTheRate()
        {
            var m60 = UvcMode.Mjpg(1920, 1080, 60);
            var m = m60.WithFps(30000, 1001);
            Assert.AreEqual(m60.Fourcc, m.Fourcc);
            Assert.AreEqual(1920, m.Width);
            Assert.AreEqual(1080, m.Height);
            Assert.AreEqual(30000.0 / 1001, m.Fps, 1e-9);
            Assert.AreEqual(60.0, m60.Fps, 1e-9, "the original is unchanged");
        }

        [Test]
        public void WarmupConstantsMatchHeader()
        {
            // UVC_WARMUP_DEFAULT, UVC_WARMUP_OFF, UVC_WARMUP_DEFAULT_MS in uvccam.h.
            Assert.AreEqual(0, UvcWarmup.Default);
            Assert.AreEqual(-1, UvcWarmup.Off);
            Assert.AreEqual(1000, UvcWarmup.DefaultMs);
        }

        [Test]
        public void NativeStructSizesMatchHeader()
        {
            // Keep in sync with native/tests/unit/abi_layout_test.cpp (x64).
            Assert.AreEqual(1936, Marshal.SizeOf<Native.UvcDeviceInfoNative>());
            Assert.AreEqual(20, Marshal.SizeOf<Native.UvcModeNative>());
            Assert.AreEqual(32, Marshal.SizeOf<Native.UvcOpenParamsNative>());
            Assert.AreEqual(24, Marshal.SizeOf<Native.UvcFormatNative>());
            Assert.AreEqual(32, Marshal.SizeOf<Native.UvcStatsNative>());
            Assert.AreEqual(64, Marshal.SizeOf<Native.UvcFrameNative>());
            Assert.AreEqual(1028, Marshal.SizeOf<Native.UvcDeviceEventNative>());
            Assert.AreEqual(28, Marshal.SizeOf<Native.UvcControlInfoNative>());
            Assert.AreEqual(32, Marshal.SizeOf<Native.UvcResourceCountsNative>());  // API version 5
            Assert.AreEqual(24, (int)Marshal.OffsetOf<Native.UvcResourceCountsNative>("poolBytes"));
            Assert.AreEqual(20, (int)Marshal.OffsetOf<Native.UvcResourceCountsNative>("encoders"));  // API version 6
            Assert.AreEqual(32, Marshal.SizeOf<Native.UvcEncoderParamsNative>());
            Assert.AreEqual(16, (int)Marshal.OffsetOf<Native.UvcEncoderParamsNative>("bitrateKbps"));
            Assert.AreEqual(24, (int)Marshal.OffsetOf<Native.UvcEncoderParamsNative>("flags"));  // API version 7
            Assert.AreEqual(28, (int)Marshal.OffsetOf<Native.UvcEncoderParamsNative>("maxSpeedPercent"));
            Assert.AreEqual(288, Marshal.SizeOf<Native.UvcEncoderInfoNative>());
            Assert.AreEqual(8, (int)Marshal.OffsetOf<Native.UvcEncoderInfoNative>("adapterLuid"));
            Assert.AreEqual(16, (int)Marshal.OffsetOf<Native.UvcEncoderInfoNative>("name"));
            Assert.AreEqual(272, (int)Marshal.OffsetOf<Native.UvcEncoderInfoNative>("reserved"));
            Assert.AreEqual(16, Marshal.SizeOf<Native.UvcGridTileNative>());
            Assert.AreEqual(8, (int)Marshal.OffsetOf<Native.UvcGridTileNative>("byteCount"));
            Assert.AreEqual(12, (int)Marshal.OffsetOf<Native.UvcGridTileNative>("reserved"));
        }
    }
}
