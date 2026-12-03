using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Lulu.UvcCamera.Tests.Editor
{
    // Domain reload (docs/PLAN.md, Testing: "Domain reload"): enter and exit Play Mode 50
    // times with cameras open. Each cycle opens every connected camera (up to 3) through a
    // UvcCameraManager in Play Mode, takes frames, and exits with the cameras still open;
    // the manager must close them. Afterwards the DLL must hold nothing (no session, capture
    // thread, pool or borrowed frame), and the next cycle must open the same cameras again.
    // Without a camera the cycles still run the manager's lifecycle and the log callback.
    //
    // Entering Play Mode reloads the domain (the project's default), which resets the
    // enumerator's locals: the test keeps its state in SessionState instead.
    [Category("Reload")]
    public class UvcPlayModeReloadTests
    {
        private const int Cycles = 50;
        private const string Prefix = "Lulu.UvcCamera.ReloadTest.";
        private const string CycleKey = Prefix + "cycle";
        private const string CamerasKey = Prefix + "cameras";
        private const string FramesKey = Prefix + "frames";
        private const string FailureKey = Prefix + "failure";

        [UnityTest]
        public IEnumerator PlayModeCyclesWithCamerasOpenLeaveNothingBehind()
        {
            SessionState.SetInt(CycleKey, 0);
            SessionState.SetInt(CamerasKey, -1);
            SessionState.SetInt(FramesKey, 0);
            SessionState.EraseString(FailureKey);
            var start = UvcDiagnostics.GetResourceCounts();
            Assert.IsTrue(start.IsEmpty, $"DLL not empty before the test: {start}");

            while (SessionState.GetInt(CycleKey, 0) < Cycles && SessionState.GetString(FailureKey, "") == "")
            {
                yield return new EnterPlayMode();

                // ---- Play Mode (new domain) ----
                var go = new GameObject("UvcCameraManager (reload test)");
                var manager = go.AddComponent<UvcCameraManager>();
                var opened = new List<ICameraSource>();
                foreach (var device in manager.Devices.Take(UvcCameraManager.MaxCameras))
                {
                    if (device.Modes.Count == 0) continue;
                    try
                    {
                        opened.Add(manager.Open(device.Symlink, device.Modes[0], UvcPixelFormat.NV12,
                                                warmupMs: UvcWarmup.Off));
                    }
                    catch (UvcException e)
                    {
                        Fail($"cycle {SessionState.GetInt(CycleKey, 0)}: open {device.Name} failed: {e.Message}");
                    }
                }
                int expected = SessionState.GetInt(CamerasKey, -1);
                if (expected < 0) SessionState.SetInt(CamerasKey, opened.Count);
                else if (opened.Count != expected) Fail($"opened {opened.Count} cameras, the first cycle opened {expected}");

                // A few frames from each camera, each disposed at once.
                float end = Time.realtimeSinceStartup + 3f;
                var got = new int[opened.Count];
                while (Time.realtimeSinceStartup < end && got.Any(n => n < 3))
                {
                    for (int i = 0; i < opened.Count; i++)
                    {
                        while (opened[i].TryAcquireNext(out var frame))
                        {
                            using (frame) got[i]++;
                        }
                    }
                    yield return null;
                }
                for (int i = 0; i < opened.Count; i++)
                {
                    if (got[i] == 0) Fail($"camera {i} delivered no frame within 3 s (state {opened[i].State})");
                }
                SessionState.SetInt(FramesKey, SessionState.GetInt(FramesKey, 0) + got.Sum());
                // Leave the cameras open: exiting Play Mode destroys the manager, which closes them.

                yield return new ExitPlayMode();

                // ---- Edit Mode ----
                var counts = UvcDiagnostics.GetResourceCounts();
                if (!counts.IsEmpty) Fail($"after cycle {SessionState.GetInt(CycleKey, 0)}: DLL still holds {counts}");
                SessionState.SetInt(CycleKey, SessionState.GetInt(CycleKey, 0) + 1);
            }

            string failure = SessionState.GetString(FailureKey, "");
            int cycles = SessionState.GetInt(CycleKey, 0);
            Debug.Log($"[UvcCamera] reload test: {cycles} Play Mode cycles, {SessionState.GetInt(CamerasKey, 0)} " +
                      $"camera(s), {SessionState.GetInt(FramesKey, 0)} frames");
            foreach (var key in new[] { CycleKey, CamerasKey, FramesKey }) SessionState.EraseInt(key);
            SessionState.EraseString(FailureKey);
            Assert.AreEqual("", failure);
            Assert.AreEqual(Cycles, cycles);
        }

        // Records the first failure; the loop stops after the cycle that saw it.
        private static void Fail(string message)
        {
            if (SessionState.GetString(FailureKey, "") == "") SessionState.SetString(FailureKey, message);
        }
    }
}
