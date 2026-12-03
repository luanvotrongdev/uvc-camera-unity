using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Lulu.UvcCamera.Tests.Runtime
{
    // The manager's background refresh path (worker read, applied in Update). Needs the
    // DLL but no particular camera: never asserts a device count.
    public class ManagerRefreshTests
    {
        private GameObject _go;
        private UvcCameraManager _manager;

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("UvcCameraManager (refresh test)");
            _manager = _go.AddComponent<UvcCameraManager>();  // Awake: one synchronous refresh
        }

        [TearDown]
        public void TearDown()
        {
            if (_go != null) Object.Destroy(_go);
        }

        private IEnumerator WaitIdle()
        {
            float end = Time.realtimeSinceStartup + 10f;
            while (_manager.IsRefreshing && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsFalse(_manager.IsRefreshing, "background refresh did not finish within 10 s");
            yield return null;  // let Update apply the result
        }

        [UnityTest]
        public IEnumerator AsyncRefreshAppliesTheSameListWithoutEvents()
        {
            var before = _manager.Devices.Select(d => d.Symlink).ToList();
            var added = new List<string>();
            var removed = new List<string>();
            _manager.DeviceAdded += d => added.Add(d.Symlink);
            _manager.DeviceRemoved += s => removed.Add(s);

            _manager.RefreshDevicesAsync();
            Assert.IsTrue(_manager.IsRefreshing);
            yield return WaitIdle();

            CollectionAssert.AreEquivalent(before, _manager.Devices.Select(d => d.Symlink).ToList());
            CollectionAssert.IsEmpty(added, "nothing was plugged in");
            CollectionAssert.IsEmpty(removed, "nothing was unplugged");
        }

        [UnityTest]
        public IEnumerator RequestsDuringARefreshRunOneMoreAfterIt()
        {
            _manager.RefreshDevicesAsync();
            _manager.RefreshDevicesAsync();  // queued: runs once the first is applied
            _manager.RefreshDevicesAsync();
            yield return WaitIdle();
            yield return null;  // Update starts the queued one
            yield return WaitIdle();
            Assert.IsFalse(_manager.IsRefreshing);
        }

        [UnityTest]
        public IEnumerator SynchronousRefreshDuringABackgroundOneWins()
        {
            int events = 0;
            _manager.DeviceAdded += _ => events++;
            _manager.DeviceRemoved += _ => events++;
            _manager.RefreshDevicesAsync();
            _manager.RefreshDevices();  // newer: the background result is dropped
            var afterSync = _manager.Devices.Select(d => d.Symlink).ToList();
            yield return WaitIdle();
            yield return null;
            yield return WaitIdle();  // the dropped result queues one more refresh
            CollectionAssert.AreEquivalent(afterSync, _manager.Devices.Select(d => d.Symlink).ToList());
            Assert.AreEqual(0, events, "no spurious Added/Removed");
        }
    }
}
