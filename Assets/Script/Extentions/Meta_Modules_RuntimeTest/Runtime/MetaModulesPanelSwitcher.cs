using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Meta.Tools
{
    /// <summary>
    /// Compact top-left module dropdown for exactly three modules:
    /// MiniMap, DayNight and CameraForce.
    ///
    /// Behaviour:
    ///   - All module control panels are hidden on Awake / Start.
    ///   - Picking a dropdown item shows ONLY that module's HUD + control runner and hides
    ///     the other two - the three cards can never stack.
    ///   - "Close All" hides every module panel and closes the dropdown.
    ///   - The dropdown chrome stays visible; the panel itself opens/closes on demand.
    ///
    /// Layout:
    ///   - Optional runtime safe-area fitting via <see cref="_applySafeAreaAtRuntime"/>.
    ///   - When off, the hierarchy position set in the Editor is kept (HUD will not snap back).
    ///
    /// The UI is created by Tools/Meta/Modules Dropdown/Setup In Scene
    /// (root: Meta_Modules_DropdownHUD, sortingOrder 500, safe-area aware).
    /// This component only coordinates visibility; each module keeps its own runtime logic.
    /// It never touches a Camera, so the player MainCamera is unaffected.
    /// </summary>
    [AddComponentMenu("Meta/Tools/Modules Panel Switcher")]
    [DisallowMultipleComponent]
    public class MetaModulesPanelSwitcher : MonoBehaviour
    {
        /// <summary>Scene root created by the Setup tool.</summary>
        public const string ROOT_NAME = "Meta_Modules_DropdownHUD";

        /// <summary>Module identifiers used by Show / HideAll.</summary>
        public enum ModuleId
        {
            None = 0,
            MiniMap = 1,
            DayNight = 2,
            CameraForce = 3,
        }

        // Stable control roots (all are scene roots; inactive roots are still found).
        public const string MINIMAP_HUD = "Meta_MiniMap_ControlHUD";
        public const string MINIMAP_RUNNER = "Meta_MiniMap_ControlRunner";
        public const string DAYNIGHT_HUD = "Meta_DayNight_ControlHUD";
        public const string DAYNIGHT_RUNNER = "Meta_DayNight_ControlRunner";
        public const string CAMERAFORCE_HUD = "Meta_CameraForce_ControlHUD";
        public const string CAMERAFORCE_RUNNER = "Meta_CameraForce_ControlRunner";

        private static readonly ModuleId[] AllModules =
        {
            ModuleId.MiniMap,
            ModuleId.DayNight,
            ModuleId.CameraForce,
        };

        // Readable against the dark HUD (same cyan/white as Meta_HudStyle, but runtime-safe).
        private static readonly Color ActiveColor = new Color(0.494f, 0.878f, 1f, 1f);   // #7EE0FF
        private static readonly Color InactiveColor = new Color(0.910f, 0.925f, 0.945f, 1f); // #E8ECF1

        private const string ChromeIdle = "MODULES  v";
        private const string ChromeOpen = "MODULES  ^";

        [Header("Dropdown UI (wired by Tools/Meta/Modules Dropdown/Setup In Scene)")]
        [SerializeField] private RectTransform _safeArea;
        [SerializeField] private GameObject _dropdownPanel;
        [SerializeField] private GameObject _dropdownBlocker;
        [SerializeField] private Text _chromeLabel;
        [SerializeField] private Button _chromeButton;
        [SerializeField] private Text[] _optionLabels = new Text[3];

        [Header("Layout")]
        [Tooltip("When on, the SafeArea child tracks Screen.safeArea (notch / gesture bars). When off, keep the hierarchy position you set in the Editor - HUD will not snap back at Play.")]
        [SerializeField] private bool _applySafeAreaAtRuntime = false;

        [SerializeField] private ModuleId _activeModule = ModuleId.None;
        private Rect _lastSafeArea;
        private Vector2Int _lastScreenSize;

        // Runtime-only state (never serialized).
        private readonly Dictionary<Button, UnityAction> _runtimeBindings = new Dictionary<Button, UnityAction>();
        private readonly HashSet<string> _loggedMissing = new HashSet<string>();

        public ModuleId ActiveModule => _activeModule;

        /// <summary>Whether continuous safe-area fitting is enabled.</summary>
        public bool ApplySafeAreaAtRuntime
        {
            get => _applySafeAreaAtRuntime;
            set => _applySafeAreaAtRuntime = value;
        }

        // ------------------------------------------------------------------ lifecycle

        private void Awake()
        {
            if (_applySafeAreaAtRuntime)
                ApplySafeArea();

            // Wire before hiding: option rows must resolve even while the panel is inactive.
            EnsureDropdownInputWiring();

            // Shipping default: no module panel visible, dropdown closed, chrome still there.
            HideAll();
        }

        private void OnEnable()
        {
            if (_applySafeAreaAtRuntime)
                ApplySafeArea();

            // WebGL / re-enable safety: make sure clicks are bound even if serialized
            // OnClick listeners were lost or the dropdown UI was rebuilt.
            EnsureDropdownInputWiring();
        }

        private void OnDisable()
        {
            ClearRuntimeBindings();
        }

        private void Update()
        {
            // Apply Safe Area off: do nothing at all. Never touch the authored anchors or
            // position/anchor of Meta_Modules_DropdownHUD (no per-frame snapping).
            if (!_applySafeAreaAtRuntime)
                return;

            // Re-apply only when the device safe area / resolution changes (rotation, notch).
            if (Screen.width != _lastScreenSize.x ||
                Screen.height != _lastScreenSize.y ||
                Screen.safeArea != _lastSafeArea)
            {
                ApplySafeArea();
            }
        }

        // ------------------------------------------------------------------ public API

        /// <summary>Exclusive show: the chosen module's HUD/runner on, the other two off.</summary>
        public void Show(ModuleId module)
        {
            if (module == ModuleId.None)
            {
                HideAll();
                return;
            }

            foreach (var id in AllModules)
                if (id != module)
                    SetModuleVisible(id, false);

            bool shown = SetModuleVisible(module, true);
            _activeModule = shown ? module : ModuleId.None;

            // Always close dropdown + blocker after a pick so it can never keep eating clicks.
            SetDropdownOpen(false);
            RefreshHighlight();
        }

        public void ShowMiniMap() => Show(ModuleId.MiniMap);
        public void ShowDayNight() => Show(ModuleId.DayNight);
        public void ShowCameraForce() => Show(ModuleId.CameraForce);

        /// <summary>Hides all three module panels, resets the active highlight and closes the dropdown.</summary>
        public void HideAll()
        {
            foreach (var id in AllModules)
                SetModuleVisible(id, false);

            _activeModule = ModuleId.None;
            SetDropdownOpen(false);
            RefreshHighlight();
        }

        /// <summary>Dropdown "Close All" entry.</summary>
        public void ShowNone() => HideAll();

        public void ToggleDropdown()
        {
            if (_dropdownPanel == null)
            {
                LogMissingOnce("_dropdownPanel",
                    "[MetaModules] Dropdown panel (_dropdownPanel) is not assigned. Run Tools/Meta/Modules Dropdown/Setup In Scene.");
                return;
            }
            SetDropdownOpen(!_dropdownPanel.activeSelf);
        }

        public void CloseDropdown() => SetDropdownOpen(false);

        /// <summary>
        /// Re-reads scene visibility without changing it. Used by the editor Show/Hide menus
        /// after they touch a module root directly.
        /// </summary>
        public void RefreshFromScene()
        {
            _activeModule = ModuleId.None;
            foreach (var id in AllModules)
            {
                if (!IsModuleVisible(id)) continue;
                _activeModule = id;
                break;
            }
            RefreshHighlight();
        }

        /// <summary>
        /// One-shot safe-area fit without turning on continuous tracking.
        /// Useful from Tools menus when <see cref="_applySafeAreaAtRuntime"/> is off.
        /// </summary>
        public void ForceApplySafeAreaOnce()
        {
            ApplySafeArea();
        }

        // ------------------------------------------------------------------ input wiring

        /// <summary>
        /// WebGL builds and scene reloads can lose inspector OnClick wiring; bind the chrome
        /// button, blocker and every option row (including "Close All") at runtime without
        /// rebuilding the dropdown. Safe to call repeatedly (Awake / OnEnable).
        /// </summary>
        private void EnsureDropdownInputWiring()
        {
            ClearRuntimeBindings();
            EnsurePanelAboveBlocker();

            if (_chromeButton == null)
                _chromeButton = ResolveChromeButton();

            if (_chromeButton != null)
            {
                if (_chromeLabel != null)
                {
                    _chromeLabel.raycastTarget = true;
                    if (_chromeButton.targetGraphic == null)
                        _chromeButton.targetGraphic = _chromeLabel;
                }

                // ToggleDropdown is not idempotent: only add it when the inspector did
                // not already wire this button to this switcher.
                if (!HasPersistentListener(_chromeButton, this, nameof(ToggleDropdown)))
                    BindRuntime(_chromeButton, ToggleDropdown);
            }

            Button blockerButton = BlockerButton();
            if (blockerButton != null &&
                blockerButton != _chromeButton &&
                !HasPersistentListener(blockerButton, this, nameof(CloseDropdown)))
            {
                BindRuntime(blockerButton, CloseDropdown);
            }

            BindOptionButtons();
        }

        private void BindOptionButtons()
        {
            List<Button> candidates = new List<Button>();
            if (_dropdownPanel != null)
                AddButtons(candidates, _dropdownPanel.GetComponentsInChildren<Button>(true));
            AddButtons(candidates, GetComponentsInChildren<Button>(true));

            Button blockerButton = BlockerButton();
            for (int i = candidates.Count - 1; i >= 0; i--)
            {
                Button b = candidates[i];
                if (b == null || b == _chromeButton || b == blockerButton)
                    candidates.RemoveAt(i);
            }

            Dictionary<ModuleId, Button> moduleButtons = new Dictionary<ModuleId, Button>();
            Button closeAllButton = null;

            // Pass 1: classify rows by their visible text / object name.
            for (int i = 0; i < candidates.Count; i++)
            {
                Button b = candidates[i];
                string hay = DescribeButton(b);
                ModuleId byText = ClassifyModule(hay);
                if (byText != ModuleId.None)
                {
                    if (!moduleButtons.ContainsKey(byText))
                        moduleButtons[byText] = b;
                }
                else if (closeAllButton == null && IsCloseAll(hay))
                {
                    closeAllButton = b;
                }
            }

            // Pass 2: serialized _optionLabels order (MiniMap, DayNight, CameraForce) fills
            // in rows whose text is empty or unknown. Never excludes a row just because a
            // stale/other inspector listener exists.
            if (_optionLabels != null)
            {
                for (int i = 0; i < _optionLabels.Length && i < AllModules.Length; i++)
                {
                    ModuleId id = AllModules[i];
                    if (moduleButtons.ContainsKey(id)) continue;

                    Button b = ResolveButton(_optionLabels[i]);
                    if (b == null || b == _chromeButton || b == blockerButton) continue;
                    if (IsButtonUsed(moduleButtons, b)) continue;

                    string hay = DescribeButton(b);
                    if (ClassifyModule(hay) != ModuleId.None) continue; // belongs to another module by text
                    if (IsCloseAll(hay))
                    {
                        if (closeAllButton == null) closeAllButton = b;
                        continue;
                    }
                    moduleButtons[id] = b;
                }
            }

            // Pass 3: any remaining unclassified row in the dropdown is the "Close All" entry.
            if (closeAllButton == null)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    Button b = candidates[i];
                    if (IsButtonUsed(moduleButtons, b)) continue;
                    string hay = DescribeButton(b);
                    if (ClassifyModule(hay) != ModuleId.None) continue;
                    closeAllButton = b;
                    break;
                }
            }

            // Show() and ShowNone() are idempotent, so binding them even when an inspector
            // listener already calls the same method is harmless and repairs stale wiring.
            foreach (var pair in moduleButtons)
            {
                ModuleId id = pair.Key;
                Button b = pair.Value;
                BindRuntime(b, () => Show(id));
            }

            if (closeAllButton != null)
                BindRuntime(closeAllButton, ShowNone);
        }

        private void BindRuntime(Button button, UnityAction action)
        {
            if (button == null || action == null) return;

            UnityAction existing;
            if (_runtimeBindings.TryGetValue(button, out existing) && existing != null)
                button.onClick.RemoveListener(existing);

            button.onClick.AddListener(action);
            _runtimeBindings[button] = action;
        }

        private void ClearRuntimeBindings()
        {
            foreach (var pair in _runtimeBindings)
            {
                if (pair.Key != null && pair.Value != null)
                    pair.Key.onClick.RemoveListener(pair.Value);
            }
            _runtimeBindings.Clear();
        }

        private Button BlockerButton()
        {
            return _dropdownBlocker != null
                ? _dropdownBlocker.GetComponentInChildren<Button>(true)
                : null;
        }

        private static Button ResolveButton(Text label)
        {
            if (label == null) return null;
            Button[] parents = label.GetComponentsInParent<Button>(true);
            return parents.Length > 0 ? parents[0] : null;
        }

        private static void AddButton(List<Button> list, Button button)
        {
            if (button == null || list.Contains(button)) return;
            list.Add(button);
        }

        private static void AddButtons(List<Button> list, Button[] buttons)
        {
            if (buttons == null) return;
            for (int i = 0; i < buttons.Length; i++)
                AddButton(list, buttons[i]);
        }

        private static bool IsButtonUsed(Dictionary<ModuleId, Button> map, Button button)
        {
            foreach (var pair in map)
                if (pair.Value == button) return true;
            return false;
        }

        private static string DescribeButton(Button button)
        {
            if (button == null) return string.Empty;
            Text[] texts = button.GetComponentsInChildren<Text>(true);
            string hay = button.name;
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i] == null || string.IsNullOrEmpty(texts[i].text)) continue;
                hay += " " + texts[i].text;
            }
            return hay.ToLowerInvariant();
        }

        private static ModuleId ClassifyModule(string hay)
        {
            if (string.IsNullOrEmpty(hay)) return ModuleId.None;

            if (hay.IndexOf("minimap", StringComparison.Ordinal) >= 0 ||
                hay.IndexOf("mini map", StringComparison.Ordinal) >= 0 ||
                hay.IndexOf("mini_map", StringComparison.Ordinal) >= 0)
                return ModuleId.MiniMap;

            if (hay.IndexOf("daynight", StringComparison.Ordinal) >= 0 ||
                hay.IndexOf("day night", StringComparison.Ordinal) >= 0 ||
                hay.IndexOf("day_night", StringComparison.Ordinal) >= 0 ||
                hay.IndexOf("day", StringComparison.Ordinal) >= 0 ||
                hay.IndexOf("night", StringComparison.Ordinal) >= 0)
                return ModuleId.DayNight;

            if (hay.IndexOf("camera", StringComparison.Ordinal) >= 0 ||
                hay.IndexOf("camforce", StringComparison.Ordinal) >= 0 ||
                hay.IndexOf("force", StringComparison.Ordinal) >= 0)
                return ModuleId.CameraForce;

            return ModuleId.None;
        }

        private static bool IsCloseAll(string hay)
        {
            if (string.IsNullOrEmpty(hay)) return false;
            return hay.IndexOf("close", StringComparison.Ordinal) >= 0 ||
                   hay.IndexOf("all", StringComparison.Ordinal) >= 0 ||
                   hay.IndexOf("none", StringComparison.Ordinal) >= 0 ||
                   hay.IndexOf("hide", StringComparison.Ordinal) >= 0 ||
                   hay.IndexOf("off", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// Keeps the option rows above the full-screen blocker: a blocker nested inside the
        /// panel is drawn first; a sibling blocker drawn after the panel is moved behind it.
        /// </summary>
        private void EnsurePanelAboveBlocker()
        {
            if (_dropdownPanel == null || _dropdownBlocker == null) return;

            Transform panel = _dropdownPanel.transform;
            Transform blocker = _dropdownBlocker.transform;
            if (panel == blocker) return;

            if (blocker.IsChildOf(panel))
            {
                if (blocker.GetSiblingIndex() != 0)
                    blocker.SetAsFirstSibling();
                return;
            }

            if (panel.parent == blocker.parent &&
                blocker.GetSiblingIndex() > panel.GetSiblingIndex())
            {
                blocker.SetSiblingIndex(panel.GetSiblingIndex());
            }
        }

        private Button ResolveChromeButton()
        {
            if (_chromeLabel != null)
            {
                Button[] fromLabel = _chromeLabel.GetComponentsInParent<Button>(true);
                if (fromLabel.Length > 0) return fromLabel[0];
            }

            Button[] buttons = GetComponentsInChildren<Button>(true);
            for (int i = 0; i < buttons.Length; i++)
            {
                if (buttons[i] == null) continue;
                string n = buttons[i].gameObject.name;
                if (n.IndexOf("Chrome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Modules", StringComparison.OrdinalIgnoreCase) >= 0)
                    return buttons[i];
            }
            return buttons.Length > 0 ? buttons[0] : null;
        }

        private bool HasPersistentListener(Button button, UnityEngine.Object target, string methodName)
        {
            if (button == null) return false;
            int count = button.onClick.GetPersistentEventCount();
            for (int i = 0; i < count; i++)
            {
                if (button.onClick.GetPersistentTarget(i) == target &&
                    string.Equals(button.onClick.GetPersistentMethodName(i), methodName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ UI state

        private void SetDropdownOpen(bool open)
        {
            if (_dropdownPanel != null && _dropdownPanel.activeSelf != open)
                _dropdownPanel.SetActive(open);
            if (_dropdownBlocker != null && _dropdownBlocker.activeSelf != open)
                _dropdownBlocker.SetActive(open);

            if (_chromeLabel != null)
                _chromeLabel.text = (_dropdownPanel != null && _dropdownPanel.activeSelf)
                    ? ChromeOpen
                    : ChromeIdle;
        }

        private void RefreshHighlight()
        {
            if (_optionLabels == null) return;

            for (int i = 0; i < _optionLabels.Length; i++)
            {
                if (_optionLabels[i] == null) continue;
                ModuleId id = i < AllModules.Length ? AllModules[i] : ModuleId.None;
                _optionLabels[i].color = (id != ModuleId.None && id == _activeModule)
                    ? ActiveColor
                    : InactiveColor;
            }
        }

        // ------------------------------------------------------------------ module visibility

        /// <summary>
        /// Activates/deactivates the module's HUD + runner roots. Logs once per missing root
        /// (with the Setup menu path) instead of failing silently.
        /// </summary>
        private bool SetModuleVisible(ModuleId module, bool visible)
        {
            Names(module, out string hudName, out string runnerName);
            if (string.IsNullOrEmpty(hudName)) return false;

            GameObject hud = FindSceneObject(hudName);
            GameObject runner = FindSceneObject(runnerName);

            if (hud == null && runner == null)
            {
                if (visible)
                {
                    LogMissingOnce(hudName,
                        $"[MetaModules] '{module}' was selected but neither '{hudName}' nor '{runnerName}' exists in the loaded scenes. " +
                        $"Run Tools/Meta/{module}/Setup (or Tools/Meta/Modules Dropdown/Setup In Scene) in this scene.");
                }
                return false;
            }

            if (visible)
            {
                if (hud == null)
                    LogMissingOnce(hudName,
                        $"[MetaModules] '{module}' HUD root '{hudName}' is missing; only '{runnerName}' will be shown. Run Tools/Meta/{module}/Setup.");
                if (runner == null)
                    LogMissingOnce(runnerName,
                        $"[MetaModules] '{module}' runner root '{runnerName}' is missing; only '{hudName}' will be shown. Run Tools/Meta/{module}/Setup.");
            }

            if (hud != null && hud.activeSelf != visible) hud.SetActive(visible);
            if (runner != null && runner.activeSelf != visible) runner.SetActive(visible);

            if (visible)
            {
                int dropdownOrder = GetDropdownSortingOrder();
                RaiseCanvasOrder(hud, dropdownOrder);
                RaiseCanvasOrder(runner, dropdownOrder);

                if (hud != null && !hud.activeInHierarchy)
                    LogMissingOnce(hudName + "#inactive",
                        $"[MetaModules] '{hudName}' is active but an inactive parent keeps it hidden in the hierarchy.");
                if (runner != null && !runner.activeInHierarchy)
                    LogMissingOnce(runnerName + "#inactive",
                        $"[MetaModules] '{runnerName}' is active but an inactive parent keeps it hidden in the hierarchy.");
            }

            return true;
        }

        private static bool IsModuleVisible(ModuleId module)
        {
            Names(module, out string hudName, out _);
            var hud = FindSceneObject(hudName);
            return hud != null && hud.activeInHierarchy;
        }

        private static void Names(ModuleId module, out string hudName, out string runnerName)
        {
            switch (module)
            {
                case ModuleId.MiniMap:
                    hudName = MINIMAP_HUD;
                    runnerName = MINIMAP_RUNNER;
                    return;
                case ModuleId.DayNight:
                    hudName = DAYNIGHT_HUD;
                    runnerName = DAYNIGHT_RUNNER;
                    return;
                case ModuleId.CameraForce:
                    hudName = CAMERAFORCE_HUD;
                    runnerName = CAMERAFORCE_RUNNER;
                    return;
                default:
                    hudName = null;
                    runnerName = null;
                    return;
            }
        }

        private int GetDropdownSortingOrder()
        {
            Transform anchor = _dropdownPanel != null ? _dropdownPanel.transform : transform;
            Canvas[] canvases = anchor.GetComponentsInParent<Canvas>(true);
            int order = 0;
            for (int i = 0; i < canvases.Length; i++)
            {
                if (canvases[i] == null || !canvases[i].isRootCanvas) continue;
                if (canvases[i].sortingOrder > order) order = canvases[i].sortingOrder;
            }
            return order;
        }

        /// <summary>
        /// Raises a module's root Canvas (if it sits below the dropdown chrome) so the shown
        /// HUD/runner is never hidden behind lower-order full-screen canvases. Never lowers
        /// an order that is already higher.
        /// </summary>
        private static void RaiseCanvasOrder(GameObject moduleRoot, int dropdownOrder)
        {
            if (moduleRoot == null) return;

            // Sit just below the dropdown chrome (500 by default): above ordinary canvases,
            // below the MODULES button.
            int target = dropdownOrder > 1 ? dropdownOrder - 1 : 0;
            if (target <= 0) return;

            Canvas[] canvases = moduleRoot.GetComponentsInChildren<Canvas>(true);
            for (int i = 0; i < canvases.Length; i++)
            {
                Canvas canvas = canvases[i];
                if (canvas == null || !canvas.isRootCanvas) continue;
                if (canvas.sortingOrder < target) canvas.sortingOrder = target;
            }
        }

        private void LogMissingOnce(string key, string message)
        {
            if (string.IsNullOrEmpty(key)) key = message;
            if (!_loggedMissing.Add(key)) return;
            Debug.LogWarning(message, this);
        }

        /// <summary>
        /// Inactive-aware lookup across every loaded scene (active scene, additive scenes and
        /// DontDestroyOnLoad). Roots first, then a transform scan so a reparented HUD is found.
        /// </summary>
        public static GameObject FindSceneObject(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;

            Scene active = SceneManager.GetActiveScene();
            if (active.IsValid() && active.isLoaded)
            {
                GameObject fromActive = FindRoot(active, name);
                if (fromActive != null) return fromActive;
            }

            int sceneCount = SceneManager.sceneCount;
            for (int i = 0; i < sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                GameObject fromScene = FindRoot(scene, name);
                if (fromScene != null) return fromScene;
            }

            Transform[] transforms = UnityEngine.Object.FindObjectsByType<Transform>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                if (t == null || t.name != name) continue;
                GameObject go = t.gameObject;
                if (go.scene.IsValid() && go.scene.isLoaded) return go;
            }

            return null;
        }

        private static GameObject FindRoot(Scene scene, string name)
        {
            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i] != null && roots[i].name == name) return roots[i];
            }
            return null;
        }

        // ------------------------------------------------------------------ safe area

        /// <summary>Fits the SafeArea child to Screen.safeArea (notch / rounded corners / gesture bars).</summary>
        private void ApplySafeArea()
        {
            _lastScreenSize = new Vector2Int(Screen.width, Screen.height);
            _lastSafeArea = Screen.safeArea;

            if (_safeArea == null || Screen.width <= 0 || Screen.height <= 0) return;

            Rect safe = Screen.safeArea;
            if (safe.width <= 0f || safe.height <= 0f)
                safe = new Rect(0f, 0f, Screen.width, Screen.height);

            Vector2 min = safe.position;
            Vector2 max = safe.position + safe.size;
            min.x /= Screen.width;
            min.y /= Screen.height;
            max.x /= Screen.width;
            max.y /= Screen.height;

            _safeArea.anchorMin = min;
            _safeArea.anchorMax = max;
            _safeArea.offsetMin = Vector2.zero;
            _safeArea.offsetMax = Vector2.zero;
        }
    }
}
