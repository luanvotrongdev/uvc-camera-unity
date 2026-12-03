using UnityEngine;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>
    /// The sample's impact trigger: a key (Space by default) and <see cref="Press"/> for a UI
    /// button. In an app with a launch monitor, replace it with a component that calls
    /// <see cref="SwingRecorder.MarkImpact(long)"/> with the sensor's impact time converted to
    /// the <see cref="UvcClock"/> (for a sensor that only reports late, use
    /// <c>UvcClock.Now - UvcClock.FromSeconds(latency)</c>).
    /// </summary>
    public sealed class SwingImpactInput : MonoBehaviour
    {
        [SerializeField] private SwingRecorder _recorder;
        [SerializeField] private bool _useKey = true;
        [SerializeField] private KeyCode _key = KeyCode.Space;

        /// <summary>Set by <see cref="SwingStudio"/>: off on the setup screen.</summary>
        public bool Active { get; set; } = true;

        public SwingRecorder Recorder
        {
            get => _recorder;
            set => _recorder = value;
        }

        private void Awake()
        {
            if (_recorder == null) _recorder = GetComponent<SwingRecorder>();
        }

        /// <summary>Marks the impact now.</summary>
        public void Press()
        {
            if (Active && _recorder != null) _recorder.MarkImpact();
        }

        private void Update()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (_useKey && Input.GetKeyDown(_key)) Press();
#endif
        }
    }
}
