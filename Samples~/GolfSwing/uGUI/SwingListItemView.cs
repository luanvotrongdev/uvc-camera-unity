using System;
using UnityEngine;
using UnityEngine.UI;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>One saved swing in the replay list.</summary>
    public sealed class SwingListItemView : MonoBehaviour
    {
        [SerializeField] private Button _open;
        [SerializeField] private Button _delete;
        [SerializeField] private RawImage _thumb;
        [SerializeField] private Text _label;
        [SerializeField] private Image _background;

        public SwingClipInfo Swing { get; private set; }

        public void Bind(SwingClipInfo swing, Texture2D thumb, Action<SwingClipInfo> open, Action<SwingClipInfo> delete)
        {
            Swing = swing;
            _thumb.texture = thumb;
            _thumb.color = thumb != null ? Color.white : Color.black;
            _label.text = $"{swing.Title}\n{swing.cameras.Count} camera(s), {swing.DurationSeconds:0.#} s";
            _open.onClick.RemoveAllListeners();
            _open.onClick.AddListener(() => open(swing));
            _delete.onClick.RemoveAllListeners();
            _delete.onClick.AddListener(() => delete(swing));
        }

        public void SetSelected(bool selected)
        {
            if (_background != null) _background.color = selected ? new Color32(46, 90, 66, 255) : new Color32(34, 38, 45, 255);
        }
    }
}
