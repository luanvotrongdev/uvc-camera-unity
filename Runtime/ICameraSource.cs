using System;

namespace Lulu.UvcCamera
{
    /// <summary>One open camera. Frames are borrowed: dispose each one promptly.</summary>
    public interface ICameraSource : IDisposable
    {
        string Symlink { get; }
        /// <summary>Geometry of every frame of this session.</summary>
        UvcFormatInfo Format { get; }
        UvcCameraState State { get; }
        /// <summary>The error behind Lost / Busy / Blocked (an HRESULT; 0 while healthy).</summary>
        int LastResult { get; }
        UvcCameraStats Stats { get; }

        /// <summary>Oldest unread frame. Every frame, in order. Safe from any thread.</summary>
        bool TryAcquireNext(out UvcFrame frame);

        /// <summary>Newest frame, skipping older ones. For live display.</summary>
        bool TryAcquireLatest(out UvcFrame frame);
    }
}
