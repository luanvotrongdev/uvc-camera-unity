using System;
using UnityEngine.UIElements;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>A scrub bar over a swing's timeline with a red mark at the impact.</summary>
    public sealed class TimelineElement : VisualElement
    {
        private readonly Slider _slider;
        private readonly VisualElement _marker;
        private double _duration = 1;
        private double _impact;

        /// <summary>Raised when the user drags or clicks the bar (seconds).</summary>
        public event Action<double> Scrubbed;

        public TimelineElement()
        {
            style.flexGrow = 1;
            _slider = new Slider(0, 1) { pageSize = 0 };
            _slider.AddToClassList("timeline-slider");
            _slider.RegisterValueChangedCallback(e => Scrubbed?.Invoke(e.newValue));
            _marker = new VisualElement { pickingMode = PickingMode.Ignore };
            _marker.AddToClassList("impact-marker");
            Add(_slider);
            Add(_marker);
            RegisterCallback<GeometryChangedEvent>(_ => PlaceMarker());
        }

        public void SetRange(double duration, double impact)
        {
            _duration = Math.Max(0.001, duration);
            _impact = impact;
            _slider.highValue = (float)_duration;
            PlaceMarker();
        }

        /// <summary>Moves the handle without raising <see cref="Scrubbed"/>.</summary>
        public void SetTime(double seconds) => _slider.SetValueWithoutNotify((float)seconds);

        private void PlaceMarker()
        {
            // The slider's drag area is inset by the handle; place the mark on that track.
            var tracker = _slider.Q("unity-tracker") ?? (VisualElement)_slider;
            float x = tracker.worldBound.x - worldBound.x + tracker.layout.width * (float)(_impact / _duration);
            if (float.IsNaN(x)) return;
            _marker.style.left = x;
        }
    }
}
