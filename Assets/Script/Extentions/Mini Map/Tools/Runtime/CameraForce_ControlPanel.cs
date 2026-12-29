using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Meta;

namespace Meta.Tools
{
    /// <summary>
    /// CameraForce-only Play-mode control card (Enable / Disable + Default (0) / Alt (1)).
    /// No MiniMap / DayNight refs. Created by CameraForce_ControlPanel_Setup in Edit mode.
    /// </summary>
    [AddComponentMenu("Meta/Tools/CameraForce Control Panel")]
    // No [RequireComponent(CameraForceRenderByIndex)]: the control card only references the real
    // rig camera. Requiring the component made Unity auto-add CameraForceRenderByIndex + Camera to
    // the UI runner root, creating a rogue camera and a ghost renderer that could steal rendering.
    public class CameraForce_ControlPanel : MonoBehaviour
    {
        [Header("Auto-filled if on same GO")]
        [SerializeField] private CameraForceRenderByIndex _cameraForce;
        [SerializeField] private Camera _camera;
        [SerializeField] private Button _onButton;
        [SerializeField] private Button _offButton;
        [SerializeField] private Button _applyIndex0Button;
        [SerializeField] private Button _applyIndex1Button;
        [SerializeField] private Text _statusText;

        [Header("Legacy serialized flag (listeners are checked at runtime)")]
        [HideInInspector] public bool ButtonsWiredExternally;

        private string _lastStatus;
        private float _nextStatusRefresh;

        private void Awake()
        {
            ResolveReferences();
            EnsureCornerPreview();
            AutoFindButtons();   // also repairs missing serialized refs in old scenes
            WireButtons();       // adds only the listeners that are not already persistent
            Debug.Log("[CameraForceControlPanel] Awake complete: _cameraForce=" + (_cameraForce != null) + ", _camera=" + (_camera != null) + ", onButton=" + (_onButton != null) + ", offButton=" + (_offButton != null) + ", idx0Button=" + (_applyIndex0Button != null) + ", idx1Button=" + (_applyIndex1Button != null));
        }

        /// <summary>
        /// Existing scenes only know the disabled helper camera. Add the safe corner preview at
        /// runtime so testers can actually see Default vs Alt without enabling a player camera.
        /// The preview component leaves MainCamera and the minimap camera untouched.
        /// </summary>
        private void EnsureCornerPreview()
        {
            if (_camera == null)
                return;

            if (_camera.GetComponent<CameraForceRenderPreview>() == null)
            {
                _camera.gameObject.AddComponent<CameraForceRenderPreview>();
                Debug.Log("[CameraForceControlPanel] Added corner preview to helper camera '" + _camera.name + "'.");
            }
        }

        private void ResolveReferences()
        {
            if (_cameraForce == null)
            {
                _cameraForce = GetComponent<CameraForceRenderByIndex>();
                Debug.LogWarning("[CameraForceControlPanel] No _cameraForce assigned, tried GetComponent<CameraForceRenderByIndex>. Result: " + (_cameraForce != null));
            }
            else
            {
                Debug.Log("[CameraForceControlPanel] _cameraForce assigned: " + _cameraForce.gameObject.name);
            }

            if (_camera == null && _cameraForce != null)
                _camera = _cameraForce.GetComponent<Camera>();

            if (_camera == null)
            {
                _camera = GetComponent<Camera>();
                Debug.Log("[CameraForceControlPanel] No camera found on _cameraForce, using GetComponent<Camera>. Result: " + (_camera != null));
            }
            else
            {
                Debug.Log("[CameraForceControlPanel] _camera resolved: " + _camera.gameObject.name);
            }
        }

        private void AutoFindButtons()
        {
            foreach (var canvas in FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var panel = canvas.transform.Find("Meta_CameraForce_ControlPanel");
                if (panel == null) continue;

                // Setup creates ButtonsRow/IndexRow; older cards used flat children.
                _onButton = FindButton(panel, "ButtonsRow/Enable", "Enable");
                _offButton = FindButton(panel, "ButtonsRow/Disable", "Disable");
                _applyIndex0Button = FindButton(panel, "IndexRow/Default (0)", "Default (0)");
                _applyIndex1Button = FindButton(panel, "IndexRow/Alt (1)", "Alt (1)");
                _statusText = panel.Find("StatusText")?.GetComponent<Text>();
                return;
            }
        }

        private static Button FindButton(Transform panel, string nestedPath, string flatName)
        {
            var nested = panel.Find(nestedPath);
            if (nested != null) return nested.GetComponent<Button>();

            var flat = panel.Find(flatName);
            return flat != null ? flat.GetComponent<Button>() : null;
        }

        private void WireButtons()
        {
            int boundCount = 0;
            if (_onButton != null) { Bind(_onButton, nameof(OnClicked), OnClicked); boundCount++; }
            if (_offButton != null) { Bind(_offButton, nameof(OffClicked), OffClicked); boundCount++; }
            if (_applyIndex0Button != null) { Bind(_applyIndex0Button, nameof(ApplyIndex0Clicked), ApplyIndex0Clicked); boundCount++; }
            if (_applyIndex1Button != null) { Bind(_applyIndex1Button, nameof(ApplyIndex1Clicked), ApplyIndex1Clicked); boundCount++; }
            Debug.Log("[CameraForceControlPanel] WireButtons: " + boundCount + " buttons bound");
        }

        /// <summary>
        /// Adds a runtime listener only when the button has no persistent listener pointing at this
        /// component's method. Setup creates persistent listeners, so Play mode does not double-fire.
        /// </summary>
        private void Bind(Button button, string methodName, UnityAction action)
        {
            if (button == null || action == null)
            {
                Debug.LogWarning("[CameraForceControlPanel] Bind skipped: button or action is null");
                return;
            }

            if (HasPersistentListener(button, methodName))
            {
                Debug.Log("[CameraForceControlPanel] Persistent listener already exists for " + methodName + ", skipping");
                return;
            }

            button.onClick.AddListener(action);
            Debug.Log("[CameraForceControlPanel] Added listener for " + methodName);
        }

        private bool HasPersistentListener(Button button, string methodName)
        {
            var evt = button.onClick;
            int count = evt.GetPersistentEventCount();
            for (int i = 0; i < count; i++)
            {
                if (evt.GetPersistentTarget(i) == this &&
                    evt.GetPersistentMethodName(i) == methodName)
                {
                    return true;
                }
            }

            return false;
        }

        public void OnClicked()
        {
            Debug.Log("[CameraForceControlPanel] OnClicked called, _cameraForce=" + (_cameraForce != null));
            if (_cameraForce == null)
            {
                UpdateStatus();
                Debug.Log("[CameraForceControlPanel] OnClicked: _cameraForce null, returning");
                return;
            }

            EnsureCornerPreview();
            _cameraForce.enabled = true;             // OnEnable applies the renderer index
            _cameraForce.ValidateRendererIndex();
            UpdateStatus();
            Debug.Log("[CameraForceControlPanel] OnClicked: enabled _cameraForce, validated index");
        }

        public void OffClicked()
        {
            Debug.Log("[CameraForceControlPanel] OffClicked called, _cameraForce=" + (_cameraForce != null));
            if (_cameraForce == null)
            {
                UpdateStatus();
                Debug.Log("[CameraForceControlPanel] OffClicked: _cameraForce null, returning");
                return;
            }

            _cameraForce.enabled = false;            // OnDisable restores the original renderer
            UpdateStatus();
            Debug.Log("[CameraForceControlPanel] OffClicked: disabled _cameraForce");
        }

        public void ApplyIndex0Clicked()
        {
            Debug.Log("[CameraForceControlPanel] ApplyIndex0Clicked: setting index 0");
            ApplyIndex(0);
        }

        public void ApplyIndex1Clicked()
        {
            Debug.Log("[CameraForceControlPanel] ApplyIndex1Clicked: setting index 1");
            ApplyIndex(1);
        }

        private void ApplyIndex(int index)
        {
            Debug.Log("[CameraForceControlPanel] ApplyIndex called with index=" + index + ", _cameraForce=" + (_cameraForce != null));
            if (_cameraForce == null)
            {
                UpdateStatus();
                Debug.Log("[CameraForceControlPanel] ApplyIndex: _cameraForce null, returning");
                return;
            }

            EnsureCornerPreview();

            // Set the requested index on the force component; ValidateRendererIndex() will clamp and warn.
            _cameraForce.RendererIndex = index;
            _cameraForce.ValidateRendererIndex();
            UpdateStatus();
            Debug.Log("[CameraForceControlPanel] ApplyIndex: set RendererIndex=" + index + " on " + _cameraForce.gameObject.name + " (validated)");
        }

        /// <summary>
        /// Plain-language status. "Enabled: True" tells a normal user nothing, so the line reads
        /// as a sentence and names the renderer that is actually in use.
        /// </summary>
        private void UpdateStatus()
        {
            if (_statusText == null)
                return;

            string text;

            if (_cameraForce == null)
            {
                text = "Status: not connected - run Tools/Meta/CameraForce/Setup.";
            }
            else if (!_cameraForce.isActiveAndEnabled)
            {
                text = $"Status: off - renderer {_cameraForce.RendererIndex} selected; press Enable to apply.";
            }
            else
            {
                int rendererCount = _cameraForce.AvailableRendererCount;
                if (rendererCount <= 0)
                {
                    text = "Status: on - no URP renderer data found in this project.";
                }
                else
                {
                    int currentIndex = _cameraForce.CurrentRendererIndex;
                    if (currentIndex < 0)
                        currentIndex = _cameraForce.RendererIndex;

                    string which = currentIndex == 1
                        ? "Alt (1)"
                        : currentIndex == 0
                            ? "Default (0)"
                            : $"renderer {currentIndex}";

                    string note = rendererCount <= 1
                        ? "\nOnly 1 renderer exists here, so both choices look the same."
                        : "";

                    text = $"Status: on - using renderer {currentIndex} ({which}) of {rendererCount}.{note}";
                }
            }

            if (_lastStatus == text)
                return;

            _lastStatus = text;
            _statusText.text = text;
        }

        private void Update()
        {
            // Slow refresh: an external script may enable/disable or change the index, but there is
            // no need to rebuild the status string every frame.
            if (Time.unscaledTime < _nextStatusRefresh)
                return;

            _nextStatusRefresh = Time.unscaledTime + 0.25f;
            UpdateStatus();
        }
    }
}
