using System;
using System.Collections.Generic;
using Lulu.UvcCamera.Native;
using NUnit.Framework;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Lulu.UvcCamera.Tests.Editor
{
    // UvcCameraTexture against a fake camera whose frames live in native memory: frame
    // counting, the top-down flip and the YUV->RGB math, with no DLL session or camera.
    public unsafe class UvcCameraTextureTests
    {
        private const int W = 64, H = 32;

        private sealed class FakeCamera : ICameraSource
        {
            public readonly Queue<UvcFrameNative> Frames = new Queue<UvcFrameNative>();
            public FakeCamera(UvcPixelFormat format)
            {
                int bytes = format == UvcPixelFormat.NV12 ? W * H * 3 / 2 : W * H * 4;
                Format = new UvcFormatInfo(W, H, format == UvcPixelFormat.BGRA32 ? W * 4 : W,
                                           format == UvcPixelFormat.NV12 ? W * H : 0, format, bytes);
            }
            public string Symlink => "fake";
            public UvcFormatInfo Format { get; }
            public UvcCameraState State => UvcCameraState.Running;
            public int LastResult => 0;
            public UvcCameraStats Stats => default;
            // Handle 0 is never a valid DLL handle: releasing these frames is a harmless no-op.
            public bool TryAcquireNext(out UvcFrame frame)
            {
                if (Frames.Count == 0) { frame = default; return false; }
                var f = Frames.Dequeue();
                frame = new UvcFrame(0, f);
                return true;
            }
            public bool TryAcquireLatest(out UvcFrame frame) => TryAcquireNext(out frame);
            public void Dispose() { }
        }

        private readonly List<IntPtr> _buffers = new List<IntPtr>();

        [TearDown]
        public void FreeBuffers()
        {
            foreach (var p in _buffers) UnsafeUtility.Free((void*)p, Unity.Collections.Allocator.Persistent);
            _buffers.Clear();
        }

        private byte* Alloc(int bytes)
        {
            var p = (byte*)UnsafeUtility.Malloc(bytes, 16, Unity.Collections.Allocator.Persistent);
            _buffers.Add((IntPtr)p);
            return p;
        }

        // NV12, full range: top half (first rows) one colour, bottom half another.
        private UvcFrameNative Nv12(long id, byte yTop, byte uTop, byte vTop, byte yBottom, byte uBottom, byte vBottom)
        {
            int bytes = W * H * 3 / 2;
            byte* p = Alloc(bytes);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    p[y * W + x] = y < H / 2 ? yTop : yBottom;
            byte* uv = p + W * H;
            for (int y = 0; y < H / 2; y++)
                for (int x = 0; x < W / 2; x++)
                {
                    bool top = y < H / 4;
                    uv[y * W + 2 * x] = top ? uTop : uBottom;
                    uv[y * W + 2 * x + 1] = top ? vTop : vBottom;
                }
            return new UvcFrameNative
            {
                data = p, frameId = id, qpcTimestamp = id * UvcClock.Frequency / 30, byteCount = bytes,
                width = W, height = H, stride = W, uvOffset = W * H, pixelFormat = (int)UvcPixelFormat.NV12,
            };
        }

        private static Color ReadPixel(RenderTexture rt, int x, int yFromTop)
        {
            var previous = RenderTexture.active;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                tex.Apply();
                return tex.GetPixel(x, rt.height - 1 - yFromTop);  // texture rows count from the bottom
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        private static void AssertColor(Color expected, Color actual, string what)
        {
            const float tol = 3f / 255f;
            Assert.AreEqual(expected.r, actual.r, tol, what + " r");
            Assert.AreEqual(expected.g, actual.g, tol, what + " g");
            Assert.AreEqual(expected.b, actual.b, tol, what + " b");
        }

        [Test]
        public void MjpgOutputIsRejected()
        {
            Assert.Throws<NotSupportedException>(() => new UvcCameraTexture(new FakeCamera(UvcPixelFormat.MJPG)));
        }

        [Test]
        public void NoFramesLeavesCountersAtZero()
        {
            using (var t = new UvcCameraTexture(new FakeCamera(UvcPixelFormat.NV12)))
            {
                Assert.AreEqual(0, t.Update());
                Assert.AreEqual(0, t.FramesReceived);
                Assert.AreEqual(-1, t.LastFrameId);
                Assert.AreEqual(0, t.AverageFps);
                Assert.IsNotNull(t.Texture);
            }
        }

        [Test]
        public void UpdateTakesEveryFrameInOrderAndCountsGaps()
        {
            var cam = new FakeCamera(UvcPixelFormat.NV12);
            foreach (long id in new long[] { 0, 1, 2, 5, 6 }) cam.Frames.Enqueue(Nv12(id, 128, 128, 128, 128, 128, 128));
            using (var t = new UvcCameraTexture(cam))
            {
                var seen = new List<long>();
                t.FrameReceived += (in UvcFrame f) => seen.Add(f.FrameId);
                Assert.AreEqual(5, t.Update());
                CollectionAssert.AreEqual(new long[] { 0, 1, 2, 5, 6 }, seen);
                Assert.AreEqual(5, t.FramesReceived);
                Assert.AreEqual(2, t.FramesMissed, "ids 3 and 4");
                Assert.AreEqual(1, t.FramesShown, "only the newest is uploaded");
                Assert.AreEqual(6, t.LastFrameId);
                Assert.AreEqual(30.0 * 4 / 6, t.AverageFps, 0.01, "5 frames over ids 0..6 at 30 fps");
            }
        }

        [Test]
        public void Nv12IsUprightAndBt601FullRange()
        {
            var cam = new FakeCamera(UvcPixelFormat.NV12);
            // Top: white (Y 255). Bottom: pure red in BT.601 full range (Y 76, U 85, V 255).
            cam.Frames.Enqueue(Nv12(0, 255, 128, 128, 76, 85, 255));
            using (var t = new UvcCameraTexture(cam))
            {
                t.Update();
                AssertColor(Color.white, ReadPixel(t.Texture, W / 2, 2), "top");
                AssertColor(new Color(0.996f, 0f, 0.004f), ReadPixel(t.Texture, W / 2, H - 3), "bottom");
            }
        }

        [Test]
        public void Nv12VideoRangeMapsBlackAndWhite()
        {
            var cam = new FakeCamera(UvcPixelFormat.NV12);
            cam.Frames.Enqueue(Nv12(0, 235, 128, 128, 16, 128, 128));
            using (var t = new UvcCameraTexture(cam, UvcYuvMatrix.BT709, fullRange: false))
            {
                t.Update();
                AssertColor(Color.white, ReadPixel(t.Texture, 3, 1), "Y 235");
                AssertColor(Color.black, ReadPixel(t.Texture, 3, H - 2), "Y 16");
            }
        }

        [Test]
        public void Bgra32IsUpright()
        {
            var cam = new FakeCamera(UvcPixelFormat.BGRA32);
            int bytes = W * H * 4;
            byte* p = Alloc(bytes);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    byte* px = p + (y * W + x) * 4;  // B, G, R, A; top rows blue, bottom rows green
                    px[0] = (byte)(y < H / 2 ? 255 : 0);
                    px[1] = (byte)(y < H / 2 ? 0 : 255);
                    px[2] = 0;
                    px[3] = 255;
                }
            cam.Frames.Enqueue(new UvcFrameNative
            {
                data = p, frameId = 0, byteCount = bytes, width = W, height = H, stride = W * 4,
                pixelFormat = (int)UvcPixelFormat.BGRA32,
            });
            using (var t = new UvcCameraTexture(cam))
            {
                t.Update();
                AssertColor(Color.blue, ReadPixel(t.Texture, 5, 2), "top");
                AssertColor(Color.green, ReadPixel(t.Texture, 5, H - 3), "bottom");
            }
        }
    }
}
