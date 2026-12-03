using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>
    /// One camera picture (live or replay) with its role and a status badge. The texture is a
    /// RenderTexture that changes every frame, so call <see cref="Refresh"/> each frame: UI
    /// Toolkit only repaints an element when it is marked dirty.
    /// </summary>
    public sealed class CameraTileElement : VisualElement
    {
        private readonly VisualElement _image;
        private readonly Label _label;
        private readonly Label _status;
        private Button _action;
        private Texture _texture;

        public CameraTileElement()
        {
            AddToClassList("tile");
            _image = new VisualElement { pickingMode = PickingMode.Ignore };
            _image.AddToClassList("tile-image");
            _label = new Label { pickingMode = PickingMode.Ignore };
            _label.AddToClassList("tile-label");
            _status = new Label { pickingMode = PickingMode.Ignore };
            _status.AddToClassList("tile-status");
            Add(_image);
            Add(_label);
            Add(_status);
        }

        public void Set(Texture texture, string label, bool mirror, int rotation)
        {
            if (texture != _texture)
            {
                _texture = texture;
                _image.style.backgroundImage = texture is RenderTexture rt
                    ? new StyleBackground(Background.FromRenderTexture(rt))
                    : texture is Texture2D t2 ? new StyleBackground(t2) : new StyleBackground(StyleKeyword.None);
            }
            _label.text = label;
            _image.style.scale = new Scale(new Vector3(mirror ? -1 : 1, 1, 1));
            _image.style.rotate = new Rotate(new Angle(rotation, AngleUnit.Degree));
        }

        public string Status
        {
            set
            {
                _status.text = value;
                _status.style.display = string.IsNullOrEmpty(value) ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        /// <summary>Shows a small button in the bottom-right corner (null hides it).</summary>
        public void SetAction(string text, Action onClick, string tooltip = null)
        {
            if (onClick == null)
            {
                _action?.RemoveFromHierarchy();
                _action = null;
                return;
            }
            if (_action == null)
            {
                _action = new Button();
                _action.AddToClassList("tile-action");
                Add(_action);
            }
            _action.text = text;
            _action.tooltip = tooltip ?? "";
            _action.clickable = new Clickable(onClick);
        }

        public void Refresh() => _image.MarkDirtyRepaint();
    }
}
