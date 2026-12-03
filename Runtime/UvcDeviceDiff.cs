using System;
using System.Collections.Generic;

namespace Lulu.UvcCamera
{
    /// <summary>
    /// What changed between two device snapshots, keyed by symlink (case-insensitive).
    /// Pure logic, so EditMode tests can drive it without the DLL.
    /// </summary>
    internal static class UvcDeviceDiff
    {
        /// <summary>
        /// Fills <paramref name="removed"/> (symlinks) and <paramref name="added"/> (devices
        /// of <paramref name="now"/>). A symlink in <paramref name="bounced"/> was reported
        /// removed by the device watcher since the last snapshot: if it is in both snapshots
        /// it was unplugged and plugged back in, so it is reported removed and added again
        /// (its open sessions went Lost and can be reopened).
        /// </summary>
        public static void Compute(IReadOnlyList<UvcDeviceInfo> before, IReadOnlyList<UvcDeviceInfo> now,
                                   ICollection<string> bounced, List<string> removed, List<UvcDeviceInfo> added)
        {
            removed.Clear();
            added.Clear();
            foreach (var old in before)
            {
                var current = Find(now, old.Symlink);
                if (current == null || Contains(bounced, old.Symlink)) removed.Add(old.Symlink);
            }
            foreach (var current in now)
            {
                if (Find(before, current.Symlink) == null || Contains(bounced, current.Symlink)) added.Add(current);
            }
        }

        public static bool SameSymlink(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static UvcDeviceInfo Find(IReadOnlyList<UvcDeviceInfo> list, string symlink)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (SameSymlink(list[i].Symlink, symlink)) return list[i];
            }
            return null;
        }

        private static bool Contains(ICollection<string> set, string symlink)
        {
            if (set == null) return false;
            foreach (var s in set)
            {
                if (SameSymlink(s, symlink)) return true;
            }
            return false;
        }
    }
}
