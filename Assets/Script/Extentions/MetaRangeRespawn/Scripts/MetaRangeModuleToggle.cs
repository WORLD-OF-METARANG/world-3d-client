using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MetaRange.Avatar
{
    /// <summary>
    /// Dropdown controller for the collapsible MetaRange (Respawn) module.
    ///
    /// Layout (built by Tools > متارنگ > Setup / the module migration tool):
    ///   MetaRange_Module
    ///   ├── HeaderButton        always visible, toggles the module
    ///   └── ContentPanel        full OwnerPanel + EnvironmentCreator UI (closed by default)
    ///
    /// Behaviour:
    ///   - Closed: only HeaderButton is visible.
    ///   - Open: ContentPanel is shown with a short unscaled-time fade/slide at the configured
    ///     contentHeight (set from the Inspector on MetaRange_Module).
    ///   - The header button is bound in Awake/OnEnable at runtime, so WebGL builds never
    ///     depend on serialized Inspector OnClick listeners.
    ///   - OwnerPanel / EnvironmentCreator keep their own logic untouched; this component only
    ///     toggles the ContentPanel object that hosts them.
    /// </summary>
    [AddComponentMenu("MetaRange/MetaRange Module Toggle")]
    [DisallowMultipleComponent]
    public sealed class MetaRangeModuleToggle : MonoBehaviour
    {
        public const string ModuleRootName = "MetaRange_Module";
        public const string HeaderButtonName = "HeaderButton";
        public const string ContentPanelName = "ContentPanel";
        public const string DefaultClosedLabel = "MetaRange Respawn  v";
        public const string DefaultOpenLabel = "MetaRange Respawn  ^";
        public const float DefaultHeaderHeight = 58f;
        public const float HeaderContentGap = 8f;
        public const float DefaultContentHeight = 510f;
        public const float MinimumContentHeight = 120f;

        [Header("UI References (bound by the editor setup / migration tool)")]
        [SerializeField] private Button headerButton;
        [SerializeField] private TMP_Text headerLabel;
        [SerializeField] private RectTransform contentPanel;
        [SerializeField] private CanvasGroup contentCanvasGroup;

        [Header("State")]
        [SerializeField] private bool startOpen = false;
        [SerializeField] private string closedLabel = DefaultClosedLabel;
        [SerializeField] private string openLabel = DefaultOpenLabel;

        [Header("Layout")]
        [Tooltip("ارتفاع باز شدن ContentPanel (پیکسل Canvas). لبهٔ بالا زیر دکمهٔ هدر ثابت می‌ماند و لبهٔ پایین با این مقدار جابه‌جا می‌شود.")]
        [SerializeField, Min(MinimumContentHeight)] private float contentHeight = DefaultContentHeight;

        [Header("Animation")]
        [SerializeField] private bool animate = true;
        [SerializeField, Min(0f)] private float animationDuration = 0.18f;
        [SerializeField, Min(0f)] private float slideDistance = 10f;

        // Runtime-only state (never serialized).
        private bool isOpen;
        private bool initialized;
        private bool headerBound;
        private bool isAnimating;
        private float progress;                 // 0 = closed, 1 = fully open
        private Vector2 baseContentPosition;
        private bool hasBasePosition;
        private bool warnedMissing;
#if UNITY_EDITOR
        private bool editorApplyScheduled;
#endif

        /// <summary>True when the module content is requested to be open.</summary>
        public bool IsOpen => isOpen;

        /// <summary>True while the open/close fade-slide is running.</summary>
        public bool IsAnimating => isAnimating;

        /// <summary>
        /// Open height of ContentPanel in canvas units. Values below MinimumContentHeight are clamped.
        /// Changing this at runtime updates an open panel immediately.
        /// </summary>
        public float ContentHeight
        {
            get => contentHeight;
            set
            {
                float clamped = Mathf.Max(MinimumContentHeight, value);
                if (Mathf.Approximately(contentHeight, clamped))
                    return;
                contentHeight = clamped;
                ApplyContentHeight();
                ApplySettledVisualIfNeeded();
            }
        }

        // ------------------------------------------------------------------ lifecycle

        private void Awake()
        {
            ResolveMissingReferences();
            ApplyContentHeight();
            initialized = true;
            BindHeader();

            isOpen = startOpen;
            RefreshLabel();

            if (contentPanel == null)
                return;

            if (isOpen)
            {
                progress = 1f;
                isAnimating = false;
                if (!contentPanel.gameObject.activeSelf)
                    contentPanel.gameObject.SetActive(true);
                ApplyVisual(1f);
            }
            else
            {
                FinishClose();
            }
        }

        private void OnEnable()
        {
            ResolveMissingReferences();
            BindHeader();
        }

        private void OnDisable()
        {
            UnbindHeader();
        }

        private void OnValidate()
        {
            if (animationDuration < 0f) animationDuration = 0f;
            if (slideDistance < 0f) slideDistance = 0f;
            if (string.IsNullOrEmpty(closedLabel)) closedLabel = DefaultClosedLabel;
            if (string.IsNullOrEmpty(openLabel)) openLabel = DefaultOpenLabel;
            if (contentHeight < MinimumContentHeight) contentHeight = MinimumContentHeight;

#if UNITY_EDITOR
            // Adjusting RectTransforms directly inside OnValidate logs a SendMessage warning on
            // scene load, so defer the layout refresh to the next editor tick.
            if (contentPanel != null && !editorApplyScheduled)
            {
                editorApplyScheduled = true;
                UnityEditor.EditorApplication.delayCall += ApplyInspectorChangesDeferred;
            }
#endif
        }

#if UNITY_EDITOR
        private void ApplyInspectorChangesDeferred()
        {
            editorApplyScheduled = false;
            if (this == null || contentPanel == null)
                return;

            // Scene load / validation with an already-correct layout should not dirty the scene.
            if (!Application.isPlaying && IsContentLayoutCurrent())
                return;

            ApplyContentHeight();
            if (Application.isPlaying)
            {
                ApplySettledVisualIfNeeded();
                return;
            }

            UnityEditor.EditorUtility.SetDirty(contentPanel);
            if (contentPanel.gameObject.scene.IsValid())
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(contentPanel.gameObject.scene);
        }

        private bool IsContentLayoutCurrent()
        {
            if (contentPanel == null)
                return false;
            float height = Mathf.Max(MinimumContentHeight, contentHeight);
            float topGap = ResolveContentTopGap();
            return Mathf.Abs(contentPanel.anchorMin.x - 0f) < 0.001f &&
                   Mathf.Abs(contentPanel.anchorMin.y - 1f) < 0.001f &&
                   Mathf.Abs(contentPanel.anchorMax.x - 1f) < 0.001f &&
                   Mathf.Abs(contentPanel.anchorMax.y - 1f) < 0.001f &&
                   Mathf.Abs(contentPanel.pivot.x - 0.5f) < 0.001f &&
                   Mathf.Abs(contentPanel.pivot.y - 1f) < 0.001f &&
                   Mathf.Abs(contentPanel.anchoredPosition.x) < 0.01f &&
                   Mathf.Abs(contentPanel.anchoredPosition.y + topGap) < 0.01f &&
                   Mathf.Abs(contentPanel.sizeDelta.x) < 0.01f &&
                   Mathf.Abs(contentPanel.sizeDelta.y - height) < 0.01f;
        }
#endif

        private void Update()
        {
            if (!isAnimating)
                return;

            float duration = animationDuration;
            float step = duration > 0f ? Time.unscaledDeltaTime / duration : 1f;
            float target = isOpen ? 1f : 0f;
            progress = Mathf.MoveTowards(progress, target, Mathf.Max(step, 0.0001f));
            ApplyVisual(progress);

            if (!Mathf.Approximately(progress, target))
                return;

            if (isOpen)
            {
                progress = 1f;
                isAnimating = false;
                ApplyVisual(1f);
            }
            else
            {
                FinishClose();
            }
        }

        // ------------------------------------------------------------------ public API

        /// <summary>Header button callback: toggles the module open/closed.</summary>
        public void Toggle()
        {
            SetOpen(!isOpen);
        }

        public void Open()
        {
            SetOpen(true);
        }

        public void Close()
        {
            SetOpen(false);
        }

        /// <summary>Opens or closes the module with the configured animation.</summary>
        public void SetOpen(bool open)
        {
            SetOpen(open, false);
        }

        /// <summary>Opens or closes the module; pass <paramref name="instant"/> to skip the animation.</summary>
        public void SetOpen(bool open, bool instant)
        {
            EnsureInitialized();

            isOpen = open;
            RefreshLabel();

            if (contentPanel == null)
                return;

            // Pick up any Inspector / script change to contentHeight before opening or closing.
            ApplyContentHeight();

            if (open)
            {
                if (!contentPanel.gameObject.activeSelf)
                    contentPanel.gameObject.SetActive(true);

                SetCanvasInteraction(true);

                if (instant || !CanAnimate())
                {
                    progress = 1f;
                    isAnimating = false;
                    ApplyVisual(1f);
                    return;
                }

                // If we are already fully open and idle, nothing to animate.
                if (!isAnimating && progress >= 1f)
                {
                    ApplyVisual(1f);
                    return;
                }

                isAnimating = true;
                ApplyVisual(progress);
            }
            else
            {
                if (!contentPanel.gameObject.activeSelf)
                {
                    progress = 0f;
                    isAnimating = false;
                    ResetCanvasGroupForNextOpen();
                    return;
                }

                if (instant || !CanAnimate() || progress <= 0f)
                {
                    FinishClose();
                    return;
                }

                SetCanvasInteraction(false);
                isAnimating = true;
            }
        }

        // ------------------------------------------------------------------ open / close helpers

        /// <summary>
        /// Applies <see cref="contentHeight"/> to ContentPanel without breaking its horizontal
        /// stretch / right-side anchoring. The panel stays pinned below the header and grows or
        /// shrinks downward. Called on open, in Awake, and when contentHeight changes.
        /// </summary>
        public void ApplyContentHeight()
        {
            if (contentPanel == null)
                return;

            float height = Mathf.Max(MinimumContentHeight, contentHeight);
            float topGap = ResolveContentTopGap();

            // Top-stretch anchors: width stays stretched to the module (right edge unchanged),
            // top edge stays fixed under HeaderButton, and only sizeDelta.y controls height.
            contentPanel.anchorMin = new Vector2(0f, 1f);
            contentPanel.anchorMax = new Vector2(1f, 1f);
            contentPanel.pivot = new Vector2(0.5f, 1f);
            contentPanel.anchoredPosition = new Vector2(0f, -topGap);
            contentPanel.sizeDelta = new Vector2(0f, height);

            baseContentPosition = contentPanel.anchoredPosition;
            hasBasePosition = true;
        }

        private float ResolveContentTopGap()
        {
            float headerHeight = DefaultHeaderHeight;
            if (headerButton != null)
            {
                RectTransform headerRect = headerButton.transform as RectTransform;
                if (headerRect != null && headerRect.rect.height > 0f)
                    headerHeight = headerRect.rect.height;
            }
            return headerHeight + HeaderContentGap;
        }

        private void ApplySettledVisualIfNeeded()
        {
            if (initialized && contentPanel != null && contentPanel.gameObject.activeSelf && !isAnimating)
                ApplyVisual(isOpen ? 1f : 0f);
        }

        private bool CanAnimate()
        {
            return animate && animationDuration > 0f;
        }

        private void EnsureInitialized()
        {
            if (initialized)
                return;

            ResolveMissingReferences();
            ApplyContentHeight();
            initialized = true;
        }

        private void FinishClose()
        {
            progress = 0f;
            isAnimating = false;
            ApplyVisual(0f);

            if (contentPanel != null && contentPanel.gameObject.activeSelf)
                contentPanel.gameObject.SetActive(false);

            // Leave the hidden panel in a neutral state so it is visible the instant it is
            // re-activated; the next open animation applies progress=0 before any frame renders.
            ResetCanvasGroupForNextOpen();
        }

        private void ResetCanvasGroupForNextOpen()
        {
            if (contentCanvasGroup != null)
            {
                contentCanvasGroup.alpha = 1f;
                contentCanvasGroup.interactable = true;
                contentCanvasGroup.blocksRaycasts = true;
            }
            if (contentPanel != null && hasBasePosition)
                contentPanel.anchoredPosition = baseContentPosition;
        }

        private void ApplyVisual(float t)
        {
            float eased = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t));

            if (contentCanvasGroup != null)
                contentCanvasGroup.alpha = eased;

            if (contentPanel != null && hasBasePosition)
            {
                float offset = (1f - eased) * slideDistance;
                contentPanel.anchoredPosition = baseContentPosition + new Vector2(0f, offset);
            }
        }

        private void SetCanvasInteraction(bool on)
        {
            if (contentCanvasGroup == null)
                return;
            contentCanvasGroup.interactable = on;
            contentCanvasGroup.blocksRaycasts = on;
        }

        private void RefreshLabel()
        {
            if (headerLabel == null)
                return;
            headerLabel.text = isOpen ? openLabel : closedLabel;
        }

        // ------------------------------------------------------------------ runtime wiring

        private void ResolveMissingReferences()
        {
            if (contentPanel == null)
            {
                Transform found = FindDeep(transform, ContentPanelName);
                if (found != null)
                    contentPanel = found as RectTransform;
            }

            if (contentCanvasGroup == null && contentPanel != null)
            {
                contentCanvasGroup = contentPanel.GetComponent<CanvasGroup>();
                if (contentCanvasGroup == null)
                    contentCanvasGroup = contentPanel.gameObject.AddComponent<CanvasGroup>();
            }

            if (headerButton == null)
            {
                Transform found = transform.Find(HeaderButtonName);
                if (found != null)
                    headerButton = found.GetComponent<Button>();
            }

            if (headerLabel == null && headerButton != null)
                headerLabel = headerButton.GetComponentInChildren<TMP_Text>(true);

            if (contentPanel == null || headerButton == null)
            {
                if (!warnedMissing)
                {
                    warnedMissing = true;
                    Debug.LogWarning("[MetaRangeModuleToggle] UI reference missing on '" + name +
                                     "' (headerButton=" + (headerButton != null) +
                                     ", contentPanel=" + (contentPanel != null) +
                                     "). Run Tools > متارنگ > راه‌اندازی سیستم ریسپان آواتار to rebuild the module.", this);
                }
            }
        }

        /// <summary>
        /// Binds the header click at runtime. Mirrors MetaModulesPanelSwitcher: WebGL builds can
        /// lose serialized OnClick wiring, so the listener is added in Awake/OnEnable. If a
        /// persistent listener for Toggle() is already authored, runtime wiring is skipped so a
        /// single click can never toggle twice.
        /// </summary>
        private void BindHeader()
        {
            if (headerBound || headerButton == null)
                return;

            if (!HasPersistentToggleBinding())
                headerButton.onClick.AddListener(OnHeaderClicked);

            headerBound = true;
        }

        private void UnbindHeader()
        {
            if (!headerBound)
                return;

            if (headerButton != null)
                headerButton.onClick.RemoveListener(OnHeaderClicked);

            headerBound = false;
        }

        private void OnHeaderClicked()
        {
            Toggle();
        }

        private bool HasPersistentToggleBinding()
        {
            if (headerButton == null)
                return false;

            int count = headerButton.onClick.GetPersistentEventCount();
            for (int i = 0; i < count; i++)
            {
                if (headerButton.onClick.GetPersistentTarget(i) == (Object)this &&
                    headerButton.onClick.GetPersistentMethodName(i) == nameof(Toggle))
                    return true;
            }
            return false;
        }

        private static Transform FindDeep(Transform root, string targetName)
        {
            if (root == null || string.IsNullOrEmpty(targetName))
                return null;
            if (root.name == targetName)
                return root;

            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindDeep(root.GetChild(i), targetName);
                if (found != null)
                    return found;
            }
            return null;
        }
    }
}
