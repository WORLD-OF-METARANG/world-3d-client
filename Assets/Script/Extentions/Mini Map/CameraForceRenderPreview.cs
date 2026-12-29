using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Meta
{
    /// <summary>
    /// Safe Game-view preview for the CameraForce helper camera.
    ///
    /// The helper camera is intentionally disabled, Untagged and has cullingMask 0 so it can never
    /// take over the player view. While CameraForceRenderByIndex is applied, this component enables
    /// that helper camera only in a corner viewport and mirrors the MainCamera's view. The player
    /// MainCamera, its renderer and the minimap camera are never modified.
    ///
    /// Disable this component (or ShowWhileForced) to keep the helper camera completely invisible.
    /// </summary>
    [AddComponentMenu("Meta/CameraForceRenderPreview")]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(1000)]
    public class CameraForceRenderPreview : MonoBehaviour
    {
        [Header("References (auto-filled on this camera)")]
        [SerializeField] private CameraForceRenderByIndex _force;
        [SerializeField] private Camera _camera;
        [SerializeField] private Camera _viewSource;

        [Header("Preview")]
        [Tooltip("Preview size as a fraction of the screen width/height (top-left corner).")]
        [Range(0.15f, 0.5f)]
        public float ViewportSize = 0.34f;

        [Tooltip("Margin from the top-left screen edge, as a fraction of the screen.")]
        [Range(0f, 0.1f)]
        public float Margin = 0.02f;

        [Tooltip("Show the corner preview only while forced-renderer mode is ON.")]
        public bool ShowWhileForced = true;

        [Tooltip("Allow the preview outside the Editor. Disable for shipping builds.")]
        public bool AllowInBuilds = true;

        private bool _active;
        private bool _captured;
        private bool _warnedNotBaseCamera;

        private bool _origEnabled;
        private int _origCullingMask;
        private float _origDepth;
        private CameraClearFlags _origClearFlags;
        private Color _origBackgroundColor;
        private Rect _origRect;
        private float _origFieldOfView;
        private float _origNearClipPlane;
        private float _origFarClipPlane;
        private bool _origOrthographic;
        private float _origOrthographicSize;
        private int _origTargetDisplay;
        private bool _origAllowHDR;
        private bool _origAllowMSAA;
        private Vector3 _origLocalPosition;
        private Quaternion _origLocalRotation;
        private Vector3 _origLocalScale;

        public bool IsPreviewActive => _active;
        public Camera PreviewCamera => _camera;

        private void Awake()
        {
            Resolve();
            SnapToSource();
        }

        private void OnDisable()
        {
            StopPreview();
        }

        private void OnDestroy()
        {
            StopPreview();
        }

        private void LateUpdate()
        {
            if (!Application.isPlaying)
                return;

            Resolve();

            bool canShow = ShowWhileForced
                           && (AllowInBuilds || Application.isEditor)
                           && _force != null
                           && _force.isActiveAndEnabled
                           && _force.IsApplied
                           && _camera != null
                           && _viewSource != null
                           && _viewSource != _camera
                           && _viewSource.isActiveAndEnabled
                           // Non-XR cameras normally use Both; only skip true stereo eyes.
                           && (_viewSource.stereoTargetEye == StereoTargetEyeMask.None
                               || _viewSource.stereoTargetEye == StereoTargetEyeMask.Both);

            if (canShow)
            {
                if (!_active)
                    StartPreview();

                if (_active)
                    FollowSource();
            }
            else if (_active)
            {
                StopPreview();
            }
        }

        private void Resolve()
        {
            if (_force == null)
                _force = GetComponent<CameraForceRenderByIndex>();

            if (_camera == null)
                _camera = GetComponent<Camera>();

            if (_viewSource == null || !_viewSource.isActiveAndEnabled || !_viewSource.CompareTag("MainCamera"))
                _viewSource = Camera.main;
        }

        private void StartPreview()
        {
            if (_camera == null || _viewSource == null || _camera == _viewSource)
                return;

            var urpData = _camera.GetUniversalAdditionalCameraData();
            if (urpData != null && urpData.renderType != CameraRenderType.Base)
            {
                if (!_warnedNotBaseCamera)
                {
                    Debug.LogWarning("[CameraForceRenderPreview] Helper camera is not a Base camera; preview skipped.");
                    _warnedNotBaseCamera = true;
                }
                return;
            }

            _warnedNotBaseCamera = false;
            CaptureOriginal();
            _active = true;

            _camera.targetTexture = null;
            _camera.targetDisplay = _viewSource.targetDisplay;
            _camera.rect = BuildRect();
            _camera.clearFlags = CameraClearFlags.Skybox;
            _camera.cullingMask = _viewSource.cullingMask;
            _camera.depth = _viewSource.depth + 1f;
            _camera.allowHDR = _viewSource.allowHDR;
            _camera.allowMSAA = _viewSource.allowMSAA;
            _camera.enabled = true;

            FollowSource();

            if (_force != null && _force.EnableLog)
            {
                Debug.Log("[CameraForceRenderPreview] Corner preview ON: " +
                          $"renderer {_force.CurrentRendererIndex}, size {ViewportSize:0.00}.");
            }
        }

        private void FollowSource()
        {
            if (_camera == null || _viewSource == null)
                return;

            _camera.transform.SetPositionAndRotation(_viewSource.transform.position, _viewSource.transform.rotation);
            _camera.fieldOfView = _viewSource.fieldOfView;
            _camera.nearClipPlane = _viewSource.nearClipPlane;
            _camera.farClipPlane = _viewSource.farClipPlane;
            _camera.orthographic = _viewSource.orthographic;
            _camera.orthographicSize = _viewSource.orthographicSize;
            _camera.cullingMask = _viewSource.cullingMask;
            _camera.targetDisplay = _viewSource.targetDisplay;
            _camera.depth = _viewSource.depth + 1f;
            _camera.rect = BuildRect();
            _camera.ResetProjectionMatrix();
        }

        private Rect BuildRect()
        {
            float size = Mathf.Clamp(ViewportSize, 0.15f, 0.5f);
            float margin = Mathf.Clamp(Margin, 0f, 0.1f);
            return new Rect(margin, 1f - size - margin, size, size);
        }

        private void SnapToSource()
        {
            if (!Application.isPlaying || _camera == null || _viewSource == null || _camera == _viewSource)
                return;

            _camera.transform.SetPositionAndRotation(_viewSource.transform.position, _viewSource.transform.rotation);
        }

        private void StopPreview()
        {
            if (_camera != null && (_active || _captured))
            {
                _camera.enabled = false;

                if (_captured)
                {
                    _camera.cullingMask = _origCullingMask;
                    _camera.depth = _origDepth;
                    _camera.clearFlags = _origClearFlags;
                    _camera.backgroundColor = _origBackgroundColor;
                    _camera.rect = _origRect;
                    _camera.fieldOfView = _origFieldOfView;
                    _camera.nearClipPlane = _origNearClipPlane;
                    _camera.farClipPlane = _origFarClipPlane;
                    _camera.orthographic = _origOrthographic;
                    _camera.orthographicSize = _origOrthographicSize;
                    _camera.targetDisplay = _origTargetDisplay;
                    _camera.allowHDR = _origAllowHDR;
                    _camera.allowMSAA = _origAllowMSAA;
                    _camera.transform.localPosition = _origLocalPosition;
                    _camera.transform.localRotation = _origLocalRotation;
                    _camera.transform.localScale = _origLocalScale;
                    _camera.enabled = _origEnabled;
                }
            }

            _active = false;
            _captured = false;
        }

        private void CaptureOriginal()
        {
            if (_camera == null || _captured)
                return;

            _origEnabled = _camera.enabled;
            _origCullingMask = _camera.cullingMask;
            _origDepth = _camera.depth;
            _origClearFlags = _camera.clearFlags;
            _origBackgroundColor = _camera.backgroundColor;
            _origRect = _camera.rect;
            _origFieldOfView = _camera.fieldOfView;
            _origNearClipPlane = _camera.nearClipPlane;
            _origFarClipPlane = _camera.farClipPlane;
            _origOrthographic = _camera.orthographic;
            _origOrthographicSize = _camera.orthographicSize;
            _origTargetDisplay = _camera.targetDisplay;
            _origAllowHDR = _camera.allowHDR;
            _origAllowMSAA = _camera.allowMSAA;
            _origLocalPosition = _camera.transform.localPosition;
            _origLocalRotation = _camera.transform.localRotation;
            _origLocalScale = _camera.transform.localScale;
            _captured = true;
        }
    }
}
