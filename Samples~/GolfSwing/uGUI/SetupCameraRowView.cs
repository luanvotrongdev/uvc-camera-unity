using UnityEngine;
using UnityEngine.UI;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>One connected camera on the setup screen: preview, identity, role and mode.</summary>
    public sealed class SetupCameraRowView : MonoBehaviour
    {
        [SerializeField] private CameraTileView _preview;
        [SerializeField] private Text _name;
        [SerializeField] private Text _serial;
        [SerializeField] private Text _status;
        [SerializeField] private Text _offset;
        [SerializeField] private Dropdown _role;
        [Tooltip("Mode, mirror and rotation; hidden while the camera is not used.")]
        [SerializeField] private GameObject _options;
        [SerializeField] private Dropdown _mode;
        [SerializeField] private Toggle _mirror;
        [SerializeField] private Dropdown _rotation;

        public CameraTileView Preview => _preview;
        public Text Status => _status;
        public Text Offset => _offset;
        public Dropdown Role => _role;
        public Dropdown Mode => _mode;
        public Toggle Mirror => _mirror;
        public Dropdown Rotation => _rotation;
        public UvcDeviceInfo Device { get; private set; }

        public void Bind(UvcDeviceInfo device, bool used)
        {
            Device = device;
            _name.text = device.Name;
            _serial.text = SwingUiText.SerialText(device);
            _options.SetActive(used);
            _role.onValueChanged.RemoveAllListeners();
            _mode.onValueChanged.RemoveAllListeners();
            _mirror.onValueChanged.RemoveAllListeners();
            _rotation.onValueChanged.RemoveAllListeners();
        }
    }
}
