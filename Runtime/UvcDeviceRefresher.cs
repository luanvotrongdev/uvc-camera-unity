using System;
using System.Collections.Generic;
using System.Threading;
using Lulu.UvcCamera.Native;

namespace Lulu.UvcCamera
{
    /// <summary>
    /// Takes a device snapshot (<see cref="UvcDeviceList.Read"/>) on a thread-pool thread.
    /// A refresh briefly opens every camera to read its modes and controls (tens of
    /// milliseconds per camera), so the manager runs it here instead of on Unity's main
    /// thread and applies the result there.
    /// <para>
    /// <see cref="Start"/> and <see cref="TryTake"/> are safe from any thread; the worker
    /// touches no Unity API. One refresh at a time.
    /// </para>
    /// </summary>
    internal sealed class UvcDeviceRefresher
    {
        private readonly object _lock = new object();
        private bool _running;
        private bool _done;
        private int _hr;
        private List<UvcDeviceInfo> _result;

        /// <summary>A refresh is queued or running, or done but not yet taken.</summary>
        public bool IsBusy
        {
            get { lock (_lock) return _running; }
        }

        /// <summary>Queues a refresh. False if one is already in flight.</summary>
        public bool Start()
        {
            lock (_lock)
            {
                if (_running) return false;
                _running = true;
                _done = false;
            }
            if (!ThreadPool.QueueUserWorkItem(_ => Work()))
            {
                lock (_lock) _running = false;
                return false;
            }
            return true;
        }

        /// <summary>
        /// When the refresh has finished: hands over its device list and HRESULT and returns
        /// true (the refresher is then free again). False while it is still running, or if
        /// none was started.
        /// </summary>
        public bool TryTake(out List<UvcDeviceInfo> devices, out int hr)
        {
            lock (_lock)
            {
                if (!_done)
                {
                    devices = null;
                    hr = UvcResult.S_OK;
                    return false;
                }
                devices = _result;
                hr = _hr;
                _result = null;
                _done = false;
                _running = false;
                return true;
            }
        }

        private void Work()
        {
            var devices = new List<UvcDeviceInfo>();
            int hr;
            try
            {
                hr = UvcDeviceList.Read(devices);
            }
            catch (Exception)
            {
                // E.g. the DLL could not be loaded. Nothing may escape a thread-pool thread.
                hr = unchecked((int)0x8000FFFF);  // E_UNEXPECTED
                devices.Clear();
            }
            lock (_lock)
            {
                _result = devices;
                _hr = hr;
                _done = true;
            }
        }
    }
}
