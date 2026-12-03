using System;
using UnityEngine;

namespace Lulu.UvcCamera
{
    /// <summary>YUV to RGB matrix for NV12 frames.</summary>
    public enum UvcYuvMatrix { BT601 = 0, BT709 = 1 }

    /// <summary>Called for every frame <see cref="UvcCameraTexture.Update"/> receives, in order.
    /// The frame is borrowed only for the duration of the call: copy what you need, do not
    /// dispose it.</summary>
    public delegate void UvcFrameHandler(in UvcFrame frame);

    /// <summary>
    /// Shows one camera as an RGB <see cref="RenderTexture"/>. Call <see cref="Update"/> once per
    /// rendered frame on the main thread: it takes every queued frame in order (none is skipped
    /// by the consumer), raises <see cref="FrameReceived"/> for each, uploads the newest to the
    /// GPU and converts it. NV12 (two-plane upload plus a shader pass) and BGRA32 (upload plus
    /// a copy) are supported; MJPG is not decoded here.
    /// <para>
    /// No managed memory is allocated per frame. Default colours are those of the
    /// platform, full range: BT.601 on Windows, which matches Media Foundation's own NV12 to BGRA
    /// conversion and JPEG (MJPG) sources, and BT.709 on iOS, whose cameras deliver that.
    /// </para>
    /// Not thread-safe: create, update and dispose it on the main thread. Disposing it does not
    /// close the camera.
    /// </summary>
    public sealed class UvcCameraTexture : IDisposable
    {
        private const int MaxFramesPerUpdate = 256;  // a stalled main thread catches up in one go

        private static readonly int s_uvTex = Shader.PropertyToID("_UVTex");
        private static readonly int s_coeffs = Shader.PropertyToID("_Coeffs");
        private static readonly int s_range = Shader.PropertyToID("_Range");

        private readonly ICameraSource _camera;
        private readonly UvcFormatInfo _format;
        private Texture2D _y;      // NV12: luma, R8. BGRA32: the whole frame.
        private Texture2D _uv;     // NV12: interleaved chroma, RG16, half size
        private Material _material;
        private RenderTexture _output;
        private UvcYuvMatrix _matrix;
        private bool _fullRange;

        // The YUV matrix of this platform's cameras.
        private static UvcYuvMatrix DefaultMatrix =>
            Application.platform == RuntimePlatform.IPhonePlayer ? UvcYuvMatrix.BT709 : UvcYuvMatrix.BT601;

        /// <summary>Shows <paramref name="camera"/> with this platform's colours.</summary>
        public UvcCameraTexture(ICameraSource camera) : this(camera, DefaultMatrix, true)
        {
        }

        public UvcCameraTexture(ICameraSource camera, UvcYuvMatrix matrix = UvcYuvMatrix.BT601, bool fullRange = true)
        {
            _camera = camera ?? throw new ArgumentNullException(nameof(camera));
            _format = camera.Format;
            if (_format.PixelFormat != UvcPixelFormat.NV12 && _format.PixelFormat != UvcPixelFormat.BGRA32)
            {
                throw new NotSupportedException($"UvcCameraTexture needs NV12 or BGRA32 output, not {_format.PixelFormat}.");
            }
            if (_format.Width <= 0 || _format.Height <= 0) throw new ArgumentException("camera has no frame geometry");

            var shader = Resources.Load<Shader>("UvcYuvToRgb");
            if (shader == null) throw new InvalidOperationException("Shader Resources/UvcYuvToRgb is missing.");
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };

            int w = _format.Width, h = _format.Height;
            if (_format.PixelFormat == UvcPixelFormat.NV12)
            {
                _y = NewTexture(w, h, TextureFormat.R8, "UvcCamera Y");
                _uv = NewTexture(w / 2, h / 2, TextureFormat.RG16, "UvcCamera UV");
                _material.SetTexture(s_uvTex, _uv);
            }
            else
            {
                _y = NewTexture(w, h, TextureFormat.BGRA32, "UvcCamera BGRA");
            }
            // Default read/write: sRGB in a Linear project; the shader outputs linear there.
            _output = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
            {
                name = "UvcCamera RGB",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            _output.Create();
            Matrix = matrix;
            FullRange = fullRange;
        }

        public ICameraSource Camera => _camera;

        /// <summary>The newest frame as RGB, top row at the top (v = 1). Black until the first frame.</summary>
        public RenderTexture Texture => _output;

        /// <summary>Raised for every received frame, in order, before the newest is uploaded.</summary>
        public event UvcFrameHandler FrameReceived;

        /// <summary>Frames taken from the camera since construction.</summary>
        public long FramesReceived { get; private set; }

        /// <summary>Frames missing between received ones (frame-id gaps): frames the camera
        /// dropped because the consumer fell behind or held frames too long.</summary>
        public long FramesMissed { get; private set; }

        /// <summary>Frames uploaded to <see cref="Texture"/> (at most one per Update).</summary>
        public long FramesShown { get; private set; }

        /// <summary>-1 until the first frame.</summary>
        public long LastFrameId { get; private set; } = -1;

        public long FirstQpcTimestamp { get; private set; }
        public long LastQpcTimestamp { get; private set; }

        /// <summary>Average receive rate by capture time, first to last frame; 0 below 2 frames.</summary>
        public double AverageFps
        {
            get
            {
                double span = UvcClock.ToSeconds(LastQpcTimestamp - FirstQpcTimestamp);
                return FramesReceived > 1 && span > 0 ? (FramesReceived - 1) / span : 0;
            }
        }

        public UvcYuvMatrix Matrix
        {
            get => _matrix;
            set
            {
                _matrix = value;
                // R = Y + a*V; G = Y - b*U - c*V; B = Y + d*U (U, V centred).
                _material.SetVector(s_coeffs, value == UvcYuvMatrix.BT709
                    ? new Vector4(1.5748f, 0.187324f, 0.468124f, 1.8556f)
                    : new Vector4(1.402f, 0.344136f, 0.714136f, 1.772f));
            }
        }

        /// <summary>True for full-range (0-255) YUV, false for video range (Y 16-235, UV 16-240).</summary>
        public bool FullRange
        {
            get => _fullRange;
            set
            {
                _fullRange = value;
                // x: Y offset, y: Y scale, z: UV scale.
                _material.SetVector(s_range, value
                    ? new Vector4(0f, 1f, 1f, 0f)
                    : new Vector4(16f / 255f, 255f / 219f, 255f / 224f, 0f));
            }
        }

        /// <summary>Takes every queued frame and shows the newest. Returns how many were taken.</summary>
        public int Update()
        {
            if (_output == null) throw new ObjectDisposedException(nameof(UvcCameraTexture));
            int taken = 0;
            UvcFrame newest = default;
            try
            {
                while (taken < MaxFramesPerUpdate && _camera.TryAcquireNext(out var frame))
                {
                    taken++;
                    Count(frame);
                    if (newest.IsValid) newest.Dispose();
                    newest = frame;
                    FrameReceived?.Invoke(in frame);
                }
                if (newest.IsValid) Show(newest);
            }
            finally
            {
                newest.Dispose();
            }
            return taken;
        }

        private void Count(in UvcFrame frame)
        {
            if (FramesReceived == 0)
            {
                FirstQpcTimestamp = frame.QpcTimestamp;
            }
            else if (frame.FrameId > LastFrameId + 1)
            {
                FramesMissed += frame.FrameId - LastFrameId - 1;
            }
            FramesReceived++;
            LastFrameId = frame.FrameId;
            LastQpcTimestamp = frame.QpcTimestamp;
        }

        private void Show(in UvcFrame frame)
        {
            int w = _format.Width, h = _format.Height;
            if (frame.Width != w || frame.Height != h) return;
            if (_format.PixelFormat == UvcPixelFormat.NV12)
            {
                int ySize = w * h;
                int uvSize = (w / 2) * (h / 2) * 2;
                if (frame.UvOffset < ySize || frame.ByteCount < frame.UvOffset + uvSize) return;
                _y.LoadRawTextureData(frame.DataPointer, ySize);
                _uv.LoadRawTextureData(frame.DataPointer + frame.UvOffset, uvSize);
                _y.Apply(false);
                _uv.Apply(false);
                Graphics.Blit(_y, _output, _material, 0);
            }
            else
            {
                int size = w * h * 4;
                if (frame.ByteCount < size) return;
                _y.LoadRawTextureData(frame.DataPointer, size);
                _y.Apply(false);
                Graphics.Blit(_y, _output, _material, 1);
            }
            FramesShown++;
        }

        private static Texture2D NewTexture(int w, int h, TextureFormat format, string name) =>
            new Texture2D(w, h, format, false, linear: true)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };

        public void Dispose()
        {
            FrameReceived = null;
            DestroyNow(_y);
            DestroyNow(_uv);
            DestroyNow(_material);
            if (_output != null) _output.Release();
            DestroyNow(_output);
            _y = null;
            _uv = null;
            _material = null;
            _output = null;
        }

        private static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }
    }
}
