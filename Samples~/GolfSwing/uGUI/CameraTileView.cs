using UnityEngine;
using UnityEngine.UI;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>A camera picture (live or replay) with its role and a status badge. RawImage
    /// shows a RenderTexture's current content every frame by itself.</summary>
    public sealed class CameraTileView : MonoBehaviour
    {
        [SerializeField] private RawImage _image;
        [SerializeField] private AspectRatioFitter _fitter;
        [SerializeField] private Text _label;
        [SerializeField] private Text _status;
        [Tooltip("Optional corner button (replay: show the file); hidden until SetAction.")]
        [SerializeField] private Button _action;
        [SerializeField] private Text _actionLabel;

        public void Set(Texture texture, string label, bool mirror, int rotation)
        {
            _image.texture = texture;
            _image.color = texture != null ? Color.white : Color.black;
            if (_fitter != null && texture != null && texture.height > 0)
            {
                bool sideways = rotation == 90 || rotation == 270;
                _fitter.aspectRatio = sideways ? (float)texture.height / texture.width : (float)texture.width / texture.height;
            }
            var t = _image.rectTransform;
            t.localScale = new Vector3(mirror ? -1 : 1, 1, 1);
            t.localEulerAngles = new Vector3(0, 0, -rotation);
            _label.text = label;
        }

        /// <summary>Shows the corner button with <paramref name="text"/> (null hides it).</summary>
        public void SetAction(string text, System.Action onClick)
        {
            if (_action == null) return;
            _action.onClick.RemoveAllListeners();
            _action.gameObject.SetActive(onClick != null);
            if (onClick == null) return;
            _action.onClick.AddListener(() => onClick());
            if (_actionLabel != null) _actionLabel.text = text;
        }

        public string Status
        {
            set
            {
                if (_status == null) return;
                _status.text = value;
                _status.gameObject.SetActive(!string.IsNullOrEmpty(value));
            }
        }
    }
}
