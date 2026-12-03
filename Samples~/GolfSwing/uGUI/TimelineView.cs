using System;
using UnityEngine;
using UnityEngine.UI;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>A scrub bar over a swing's timeline with a red mark at the impact.</summary>
    public sealed class TimelineView : MonoBehaviour
    {
        [SerializeField] private Slider _slider;
        [Tooltip("A child of the slider's handle area, stretched vertically; its x anchors are set to the impact.")]
        [SerializeField] private RectTransform _impactMarker;

        private bool _setting;

        /// <summary>Raised when the user drags or clicks the bar (seconds).</summary>
        public event Action<double> Scrubbed;

        private void Awake()
        {
            _slider.onValueChanged.AddListener(v =>
            {
                if (!_setting) Scrubbed?.Invoke(v);
            });
        }

        public void SetRange(double duration, double impact)
        {
            _setting = true;
            _slider.minValue = 0;
            _slider.maxValue = (float)Math.Max(0.001, duration);
            _setting = false;
            float x = Mathf.Clamp01((float)(impact / Math.Max(0.001, duration)));
            _impactMarker.anchorMin = new Vector2(x, 0);
            _impactMarker.anchorMax = new Vector2(x, 1);
            _impactMarker.anchoredPosition = Vector2.zero;
        }

        public void SetTime(double seconds)
        {
            _setting = true;
            _slider.SetValueWithoutNotify((float)seconds);
            _setting = false;
        }
    }
}
