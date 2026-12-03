using System;
using UnityEngine;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>
    /// What differs on phones and tablets: how much memory the frame histories may take, the
    /// size of the user interface, the safe area and video URLs. On desktop everything here
    /// leaves the sample as it is.
    /// </summary>
    public static class SwingPlatform
    {
        /// <summary>iOS kills an app that takes too much memory instead of failing an allocation,
        /// so the frame histories are limited to this share of the device's memory.</summary>
        public const double MaxMemoryShare = 0.40;

        /// <summary>The mode picked for a new camera keeps its history within this share.</summary>
        public const double PreferredMemoryShare = 0.25;

        /// <summary>UI units of a control that is 44 points tall, the smallest comfortable touch target.</summary>
        private const float TouchTargetUnits = 56f;

        public static bool IsMobile => Application.isMobilePlatform;

        /// <summary>Most bytes the frame histories may take; <see cref="long.MaxValue"/> on desktop.</summary>
        public static long MaxRingBytes => IsMobile ? Share(MaxMemoryShare) : long.MaxValue;

        /// <summary>Bytes the history of a newly added camera should stay within.</summary>
        public static long PreferredRingBytes => IsMobile ? Share(PreferredMemoryShare) : long.MaxValue;

        private static long Share(double share) => (long)(SystemInfo.systemMemorySize * 1024.0 * 1024.0 * share);

        /// <summary>Display settings for a camera app: the mobile default of 30 fps would halve a 60 fps picture.</summary>
        public static void Configure()
        {
            if (!IsMobile) return;
            Application.targetFrameRate = 60;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
        }

        /// <summary>Screen pixels per UI unit on a touch screen, so controls keep a touchable size.</summary>
        public static float TouchScale
        {
            get
            {
                float dpi = Screen.dpi > 0 ? Screen.dpi : 320f;
                float pointsPerInch = SystemInfo.deviceModel.StartsWith("iPad", StringComparison.Ordinal) ? 132f : 160f;
                return Mathf.Max(1f, dpi / pointsPerInch * 44f / TouchTargetUnits);
            }
        }

        /// <summary>The URL <see cref="UnityEngine.Video.VideoPlayer"/> opens a local file with.</summary>
        public static string VideoUrl(string path) => IsMobile ? new Uri(path).AbsoluteUri : path;
    }
}
