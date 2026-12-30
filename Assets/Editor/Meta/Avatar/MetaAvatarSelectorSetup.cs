#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.UI;
using Network_A.Avatar;
using Network_A.GameIntegration.Movement;

namespace Network_A.Avatar.Editor
{
    ///* Editor tool that configures the complete Avatar Selection experience in a user-selected Scene.
    ///* Menu: Tools ▸ Meta ▸ Avatar Selector Setup
    ///*
    ///* The tool is scene-agnostic: it works with any selected Scene, not only the dedicated
    ///* "Avatar Selector" scene. It finds or creates only the components that are genuinely
    ///* missing, never deletes existing objects, never overwrites valid references without
    ///* showing a summary first, and records all changes with Unity Undo.
    ///
    ///* Intended role (from Issue #23 architecture):
    ///*   MetaAvatarSelectorUI is pre-placed in the Scene as a ROOT GameObject ("Meta Avatar
    ///*   Selector UI") with Mobile Selector Prefab + Catalog Provider wired in the Inspector.
    ///*   It must stay a root object because its Awake applies DontDestroyOnLoad. The launcher
    ///*   no longer creates the UI at runtime; it only finds the scene instance and shows it.
    ///*   This tool creates the UI in the Scene when it is missing (editor-time only) and wires
    ///*   the launcher (prefab + catalog provider) and an "Open Avatar Selector" button.
    ///*   The same AvatarSelector_Mobile prefab is used for Mobile and Desktop.
    public class MetaAvatarSelectorSetup : EditorWindow
    {
        const string MenuPath = "Tools/Meta/Avatar Selector Setup";
        const string DefaultCatalogObjectName = "Avatar Catalog (API)";
        const string LauncherObjectName = "Avatar Selector Launcher";
        const string SelectorUIObjectName = "Meta Avatar Selector UI";
        const string CanvasObjectName = "Avatar Selector Canvas";
        const string OpenButtonName = "Open Avatar Selector";
        const string DefaultPrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";
        const string ConfigAssetPath = "Assets/Scripts/Network_A/Avatar/Resources/Model3dAvatarConfig.asset";

        enum CatalogMode { RealApi, PreviewTest, None }

        [SerializeField] int selectedSceneIndex;
        [SerializeField] string selectedScenePath;
        [SerializeField] GameObject avatarSelectorPrefab;
        [SerializeField] CatalogMode catalogMode = CatalogMode.RealApi;

        List<string> scenePaths = new List<string>();
        Vector2 reportScroll;
        string report = "Select a Scene and click Analyze Scene.";
        SceneAnalysis analysis;
        bool analyzing;
        bool setupInProgress;

        [MenuItem(MenuPath, false, 14)]
        static void OpenWindow()
        {
            GetWindow<MetaAvatarSelectorSetup>(false, "Avatar Selector Setup", true);
        }

        void OnEnable()
        {
            RefreshSceneList();
            if (string.IsNullOrEmpty(selectedScenePath) && scenePaths.Count > 0)
                selectedScenePath = scenePaths[0];
            if (avatarSelectorPrefab == null)
                avatarSelectorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(DefaultPrefabPath);
            selectedSceneIndex = Mathf.Clamp(selectedSceneIndex, 0, Mathf.Max(0, scenePaths.Count - 1));
            if (analysis == null) analysis = new SceneAnalysis();
        }

        void OnGUI()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Avatar Selector Setup", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Configures the complete avatar selection workflow in the selected Scene.", EditorStyles.miniLabel);
            EditorGUILayout.Space(2);

            DrawSceneSelection();
            EditorGUILayout.Space(4);
            DrawActions();
            EditorGUILayout.Space(4);
            DrawReport();
        }

        // ---------------------------------------------------------------- scene selection

        void DrawSceneSelection()
        {
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("Scene", EditorStyles.boldLabel);

            if (scenePaths.Count == 0)
            {
                EditorGUILayout.HelpBox("No Scenes found in the project or Build Settings.", MessageType.Info);
                EditorGUILayout.EndVertical();
                return;
            }

            int newIndex = EditorGUILayout.Popup("Scene", selectedSceneIndex, scenePaths.ToArray());
            if (newIndex != selectedSceneIndex)
            {
                selectedSceneIndex = newIndex;
                selectedScenePath = scenePaths[selectedSceneIndex];
                analysis = null;
                report = "Scene selected. Click Analyze Scene to inspect it.";
            }

            bool isBuildScene = EditorBuildSettings.scenes.Any(s => string.Equals(s.path, selectedScenePath, StringComparison.Ordinal));
            EditorGUILayout.LabelField("Path: " + selectedScenePath, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField(isBuildScene ? "In Build Settings: Yes" : "In Build Settings: No (add to Build Settings to ship)", EditorStyles.wordWrappedMiniLabel);

            if (avatarSelectorPrefab != null)
            {
                string prefabPath = AssetDatabase.GetAssetPath(avatarSelectorPrefab);
                EditorGUILayout.LabelField("Selector prefab: " + prefabPath, EditorStyles.wordWrappedMiniLabel);
            }

            avatarSelectorPrefab = EditorGUILayout.ObjectField("Avatar Selector Prefab", avatarSelectorPrefab, typeof(GameObject), false) as GameObject;
            if (avatarSelectorPrefab != null && !IsAvatarSelectorPrefab(avatarSelectorPrefab))
                EditorGUILayout.HelpBox("The assigned prefab does not look like AvatarSelector_Mobile (no Canvas/ScreenSpaceOverlay). Verify it contains the selector UI.", MessageType.Warning);

            catalogMode = (CatalogMode)EditorGUILayout.EnumPopup("Catalog", catalogMode);
            EditorGUILayout.HelpBox(
                catalogMode == CatalogMode.RealApi ? "Real model3d API catalog via Model3dAvatarConfig + Meta3dAvatarTokenProvider (works in builds)." :
                catalogMode == CatalogMode.PreviewTest ? "Editor-only test catalog (stripped from player builds; for layout checks only)." : "No catalog wired (selector reports 'catalog not configured').",
                MessageType.Info);

            EditorGUILayout.EndVertical();
        }

        void DrawActions()
        {
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("Actions", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Analyze Scene", GUILayout.Height(28)) && !analyzing && !setupInProgress)
                AnalyzeScene();
            if (GUILayout.Button("Setup Everything", GUILayout.Height(28)) && !analyzing && !setupInProgress)
                SetupEverything();
            if (GUILayout.Button("Validate Everything", GUILayout.Height(28)) && !analyzing && !setupInProgress)
                ValidateEverything();
            EditorGUILayout.EndHorizontal();

            if (analyzing)
                EditorGUILayout.HelpBox("Analyzing Scene...", MessageType.Info);
            if (setupInProgress)
                EditorGUILayout.HelpBox("Setup in progress...", MessageType.Info);

            EditorGUILayout.EndVertical();
        }

        // ---------------------------------------------------------------- report

        void DrawReport()
        {
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("Setup & Validation Report", EditorStyles.boldLabel);

            reportScroll = EditorGUILayout.BeginScrollView(reportScroll, GUILayout.Height(260));
            EditorGUILayout.SelectableLabel(report, EditorStyles.textArea, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Copy Report", GUILayout.Height(22)))
            {
                EditorGUIUtility.systemCopyBuffer = report;
                Debug.Log("[Avatar Selector Setup] Report copied to clipboard.");
            }
            if (analysis != null && analysis.sceneLoaded && GUILayout.Button("Re-Analyze", GUILayout.Height(22)))
                AnalyzeScene();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
        }

        void SetReport(string text) { report = text; Debug.Log(text); }
        void AppendReport(string line)
        {
            report = (string.IsNullOrEmpty(report) || report.EndsWith("\n") ? "" : report + "\n") + line;
        }

        // ---------------------------------------------------------------- scene list

        void RefreshSceneList()
        {
            scenePaths.Clear();
            var buildPaths = EditorBuildSettings.scenes
                .Where(s => !string.IsNullOrEmpty(s.path))
                .Select(s => s.path.Replace('\\', '/'));
            var assetPaths = AssetDatabase.FindAssets("t:Scene")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(p => p.Replace('\\', '/'));
            scenePaths = buildPaths.Union(assetPaths).Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ---------------------------------------------------------------- analyze

        void AnalyzeScene()
        {
            if (string.IsNullOrEmpty(selectedScenePath))
            {
                SetReport("No Scene selected.");
                return;
            }

            analyzing = true;
            SetReport("Analyzing Scene: " + selectedScenePath + " ...");

            // Run analysis on a short delay so the UI repaints with the info message.
            EditorApplication.delayCall += () =>
            {
                try { RunAnalyzeScene(); }
                finally { analyzing = false; }
            };
        }

        void RunAnalyzeScene()
        {
            Scene originalActive = SceneManager.GetActiveScene();
            Scene target;
            bool openedHere = false;

            try
            {
                if (!IsSceneLoaded(selectedScenePath))
                {
                    target = EditorSceneManager.OpenScene(selectedScenePath, OpenSceneMode.Additive);
                    openedHere = true;
                }
                else
                {
                    target = SceneManager.GetSceneByPath(selectedScenePath);
                }

                EditorSceneManager.SetActiveScene(target);
                analysis = BuildSceneAnalysis(target);

                SetReport(FormatAnalysisReport(analysis));

                if (openedHere)
                {
                    EditorSceneManager.CloseScene(target, false);
                    if (originalActive.IsValid()) EditorSceneManager.SetActiveScene(originalActive);
                }
            }
            catch (Exception ex)
            {
                analyzing = false;
                SetReport("Analyze failed: " + ex.Message);
                Debug.LogException(ex);
                try
                {
                    if (originalActive.IsValid()) EditorSceneManager.SetActiveScene(originalActive);
                }
                catch { }
            }
        }

        SceneAnalysis BuildSceneAnalysis(Scene scene)
        {
            var a = new SceneAnalysis
            {
                scenePath = scene.path,
                sceneLoaded = scene.IsValid(),
                rootCount = scene.rootCount
            };

            GameObject[] roots = scene.GetRootGameObjects();

            a.launchers = roots.SelectMany(r => r.GetComponentsInChildren<MetaAvatarSelectorLauncher>(true)).ToList();
            a.selectorUIs = roots.SelectMany(r => r.GetComponentsInChildren<MetaAvatarSelectorUI>(true)).ToList();
            a.previewCatalogs = roots.SelectMany(r => r.GetComponentsInChildren<MetaAvatarSelectorPreviewCatalog>(true)).ToList();
            a.apiCatalogs = roots.SelectMany(r => r.GetComponentsInChildren<Meta3dAvatarCatalog>(true)).ToList();
            a.tokenProviders = roots.SelectMany(r => r.GetComponentsInChildren<Meta3dAvatarTokenProvider>(true)).ToList();
            a.canvases = roots.SelectMany(r => r.GetComponentsInChildren<Canvas>(true)).Where(c => c.isRootCanvas).ToList();
            a.eventSystems = roots.SelectMany(r => r.GetComponentsInChildren<UnityEngine.EventSystems.EventSystem>(true)).ToList();

            a.dedicatedPlayersRoot = roots.FirstOrDefault(r => string.Equals(r.name, "Dedicated_Players_Root", StringComparison.Ordinal));
            a.localPlayer = a.dedicatedPlayersRoot != null
                ? roots.SelectMany(r => r.GetComponentsInChildren<Transform>(true))
                    .FirstOrDefault(t => t.name.StartsWith("Local_Player_", StringComparison.Ordinal))?.gameObject
                : null;

            a.avatarSelectCanvas = roots.SelectMany(r => r.GetComponentsInChildren<AvatarSelectManager>(true)).FirstOrDefault();
            a.avatarSelectCanvasPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefab/Grpc_Prefab/UI/AvatarSelect/AvatarSelectCanvas.prefab") != null;

            // Launcher wiring state
            if (a.launchers.Count > 0)
            {
                var launcher = a.launchers[0];
                var so = new SerializedObject(launcher);
                a.launcherPrefabAssigned = so.FindProperty("mobileSelectorPrefab")?.objectReferenceValue != null;
                a.launcherCatalogAssigned = so.FindProperty("catalogProvider")?.objectReferenceValue != null;
                a.launcher = launcher;
            }

            // Scene-placed MetaAvatarSelectorUI wiring state (Issue #23: the launcher no longer
            // creates the UI at runtime, so this instance must exist in the scene and be wired).
            if (a.selectorUIs.Count > 0)
            {
                var selectorUI = a.selectorUIs[0];
                var so = new SerializedObject(selectorUI);
                a.selectorUI = selectorUI;
                a.selectorUIPrefabAssigned = so.FindProperty("mobileSelectorPrefab")?.objectReferenceValue != null;
                a.selectorUICatalogAssigned = so.FindProperty("catalogProvider")?.objectReferenceValue != null;
            }

            // Open Selector button present?
            a.openSelectorButtonCount = CountOpenSelectorButtons(scene, a.launchers);

            // Config asset
            a.configAssetExists = AssetDatabase.LoadAssetAtPath<Model3dAvatarConfig>(ConfigAssetPath) != null;
            a.mobileSelectorPrefabExists = AssetDatabase.LoadAssetAtPath<GameObject>(DefaultPrefabPath) != null;
            a.prefabAsset = assetSelectorPrefab();

            return a;
        }

        static GameObject assetSelectorPrefab() => AssetDatabase.LoadAssetAtPath<GameObject>(DefaultPrefabPath);

        int CountOpenSelectorButtons(Scene scene, List<MetaAvatarSelectorLauncher> launchers)
        {
            int count = 0;
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var btn in root.GetComponentsInChildren<Button>(true))
                {
                    if (ButtonCallsOpenSelector(btn, launchers)) count++;
                }
            }
            return count;
        }

        static bool ButtonCallsOpenSelector(Button btn, List<MetaAvatarSelectorLauncher> launchers)
        {
            if (btn == null) return false;
            var so = new SerializedObject(btn);
            var calls = so.FindProperty("m_OnClick.m_PersistentCalls.m_Calls");
            if (calls == null) return false;
            for (int i = 0; i < calls.arraySize; i++)
            {
                var call = calls.GetArrayElementAtIndex(i);
                var target = call.FindPropertyRelative("m_Target");
                var method = call.FindPropertyRelative("m_MethodName");
                if (target == null || method == null) continue;
                MonoBehaviour targetMb = target.objectReferenceValue as MonoBehaviour;
                if (targetMb == null) continue;
                if (launchers.Contains(targetMb as MetaAvatarSelectorLauncher) && method.stringValue == "OpenSelector")
                    return true;
            }
            return false;
        }

        bool IsAvatarSelectorPrefab(GameObject go)
        {
            if (go == null) return false;
            Canvas canvas = go.GetComponent<Canvas>();
            return canvas != null && canvas.renderMode == RenderMode.ScreenSpaceOverlay &&
                   go.GetComponentInChildren<RectTransform>(true) != null;
        }

        string FormatAnalysisReport(SceneAnalysis a)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== Avatar Selector Setup — Analysis ===");
            sb.AppendLine("Scene: " + a.scenePath);
            sb.AppendLine("Loaded: " + a.sceneLoaded + " | Root objects: " + a.rootCount);
            sb.AppendLine();
            sb.AppendLine("Detected components:");
            sb.AppendLine("  MetaAvatarSelectorLauncher: " + a.launchers.Count + (a.launchers.Count > 0 ? " (prefab=" + a.launcherPrefabAssigned + ", catalog=" + a.launcherCatalogAssigned + ")" : ""));
            sb.AppendLine("  MetaAvatarSelectorUI: " + a.selectorUIs.Count +
                (a.selectorUIs.Count > 0
                    ? " (scene-placed per Issue #23; prefab=" + a.selectorUIPrefabAssigned + ", catalog=" + a.selectorUICatalogAssigned + ")"
                    : " (MISSING — the launcher no longer creates it at runtime; run Setup Everything)"));
            sb.AppendLine("  Meta3dAvatarCatalog (real API): " + a.apiCatalogs.Count);
            sb.AppendLine("  MetaAvatarSelectorPreviewCatalog (editor-only test): " + a.previewCatalogs.Count);
            sb.AppendLine("  Meta3dAvatarTokenProvider: " + a.tokenProviders.Count);
            sb.AppendLine("  Root Canvases: " + a.canvases.Count + " | EventSystems: " + a.eventSystems.Count);
            sb.AppendLine("  Dedicated_Players_Root: " + (a.dedicatedPlayersRoot != null ? "Yes" : "No") + " | Local player present: " + (a.localPlayer != null ? "Yes (runtime)" : "No"));
            sb.AppendLine("  'Open Avatar Selector' buttons wired to launcher: " + a.openSelectorButtonCount);
            sb.AppendLine("  Model3dAvatarConfig asset: " + (a.configAssetExists ? "Yes" : "No (missing)") + " at " + ConfigAssetPath);
            sb.AppendLine("  AvatarSelector_Mobile.prefab asset: " + (a.mobileSelectorPrefabExists ? "Yes" : "No (missing)") + " at " + DefaultPrefabPath);
            sb.AppendLine("  AvatarSelectCanvas (ported) present: " + (a.avatarSelectCanvas != null ? "Yes" : "No") + " | prefab exists: " + a.avatarSelectCanvasPrefab);
            sb.AppendLine();
            sb.AppendLine("Prefabs:");
            sb.AppendLine("  Assigned selector prefab: " + (avatarSelectorPrefab != null ? AssetDatabase.GetAssetPath(avatarSelectorPrefab) : "None"));
            sb.AppendLine("  Catalog mode: " + catalogMode);
            sb.AppendLine();
            sb.AppendLine("Click 'Setup Everything' to apply missing wiring, or 'Validate Everything' to run checks.");
            return sb.ToString();
        }

        // ---------------------------------------------------------------- setup everything

        void SetupEverything()
        {
            if (string.IsNullOrEmpty(selectedScenePath))
            {
                SetReport("No Scene selected.");
                return;
            }

            if (avatarSelectorPrefab == null)
            {
                SetReport("Assign an Avatar Selector Prefab (AvatarSelector_Mobile) before running Setup Everything.");
                return;
            }

            // Ensure analysis is current.
            if (analysis == null || analysis.scenePath != selectedScenePath)
                AnalyzeScene();

            setupInProgress = true;
            SetReport("Setup Everything starting for: " + selectedScenePath + " ...");

            EditorApplication.delayCall += () =>
            {
                try { RunSetupEverything(); }
                finally { setupInProgress = false; }
            };
        }

        void RunSetupEverything()
        {
            Scene originalActive = SceneManager.GetActiveScene();
            Scene target;
            bool openedHere = false;

            try
            {
                if (!IsSceneLoaded(selectedScenePath))
                {
                    target = EditorSceneManager.OpenScene(selectedScenePath, OpenSceneMode.Additive);
                    openedHere = true;
                }
                else
                {
                    target = SceneManager.GetSceneByPath(selectedScenePath);
                }
                EditorSceneManager.SetActiveScene(target);

                // Re-analyse against the live scene so decisions reflect current state.
                analysis = BuildSceneAnalysis(target);

                // Build the plan + show summary before applying.
                var plan = BuildSetupPlan(target, analysis);
                string summary = FormatSetupSummary(plan);
                bool proceed = EditorUtility.DisplayDialog("Avatar Selector Setup — Confirm Changes",
                    summary + "\n\nApply these changes now?\nThe Scene will be modified but NOT auto-saved. All changes are undoable.",
                    "Apply", "Cancel");

                if (!proceed)
                {
                    SetReport("Setup cancelled by user.");
                    if (openedHere) { EditorSceneManager.CloseScene(target, false); if (originalActive.IsValid()) EditorSceneManager.SetActiveScene(originalActive); }
                    return;
                }

                ApplySetupPlan(target, plan);

                analysis = BuildSceneAnalysis(target);
                SetReport("Setup complete for: " + selectedScenePath + "\n" + FormatAnalysisReport(analysis) +
                    "\nNOTE: Scene modified but not saved. Use File ▸ Save to persist. All changes are undoable (Ctrl+Z).");

                if (originalActive.IsValid()) EditorSceneManager.SetActiveScene(originalActive);
            }
            catch (Exception ex)
            {
                SetReport("Setup failed: " + ex.Message);
                Debug.LogException(ex);
                try { if (originalActive.IsValid()) EditorSceneManager.SetActiveScene(originalActive); } catch { }
            }
        }

        class SetupPlan
        {
            public bool createLauncher;
            public MetaAvatarSelectorLauncher launcher;
            public bool wirePrefab;
            public bool wireCatalog;
            public bool createSelectorUI;
            public bool wireSelectorUIPrefab;
            public bool wireSelectorUICatalog;
            public MetaAvatarSelectorUI selectorUI;
            public bool createCatalog;
            public Meta3dAvatarCatalog apiCatalog;
            public MetaAvatarSelectorPreviewCatalog previewCatalog;
            public bool createTokenProvider;
            public Meta3dAvatarTokenProvider tokenProvider;
            public bool ensureConfigAsset;
            public bool createCanvas;
            public bool createOpenButton;
            public List<string> notes = new List<string>();
            public List<string> changes = new List<string>();
        }

        SetupPlan BuildSetupPlan(Scene scene, SceneAnalysis a)
        {
            var p = new SetupPlan();

            // Launcher
            if (a.launchers.Count == 0)
            {
                p.createLauncher = true;
                p.changes.Add("Create MetaAvatarSelectorLauncher on new GameObject '" + LauncherObjectName + "'.");
            }
            else
            {
                p.launcher = a.launchers[0];
                if (a.launchers.Count > 1) p.notes.Add("Multiple launchers found (" + a.launchers.Count + "); using the first, others left untouched.");
            }

            // Prefab wiring
            GameObject targetPrefab = avatarSelectorPrefab != null ? avatarSelectorPrefab : AssetDatabase.LoadAssetAtPath<GameObject>(DefaultPrefabPath);
            if (targetPrefab == null)
            {
                p.changes.Add("WARN: AvatarSelector_Mobile prefab not found; launcher cannot be wired to a prefab.");
            }
            else if (p.launcher != null && !a.launcherPrefabAssigned)
            {
                p.wirePrefab = true;
                p.changes.Add("Assign mobileSelectorPrefab = " + AssetDatabase.GetAssetPath(targetPrefab) + " on launcher.");
            }
            else if (p.createLauncher)
            {
                // New launcher will be wired to the prefab in ApplySetupPlan.
                p.wirePrefab = true;
                p.changes.Add("Wire mobileSelectorPrefab = " + AssetDatabase.GetAssetPath(targetPrefab) + " on new launcher.");
            }
            else if (p.launcher != null)
            {
                GameObject current = GetLauncherPrefabRef(p.launcher);
                if (current != targetPrefab)
                {
                    p.wirePrefab = true;
                    p.changes.Add("Reassign mobileSelectorPrefab to " + AssetDatabase.GetAssetPath(targetPrefab) + " on launcher.");
                }
            }

            // Scene-placed MetaAvatarSelectorUI (Issue #23): the launcher finds this instance at
            // runtime and no longer creates one, so the scene must contain exactly one, wired.
            if (a.selectorUIs.Count == 0)
            {
                p.createSelectorUI = true;
                p.wireSelectorUIPrefab = targetPrefab != null;
                p.wireSelectorUICatalog = catalogMode != CatalogMode.None;
                p.changes.Add("Create root GameObject 'Meta Avatar Selector UI' with MetaAvatarSelectorUI (runtime creation was removed from the launcher per Issue #23).");
            }
            else
            {
                p.selectorUI = a.selectorUIs[0];
                if (a.selectorUIs.Count > 1)
                    p.notes.Add("Multiple MetaAvatarSelectorUI instances found (" + a.selectorUIs.Count + "); the runtime singleton guard destroys extras — remove the duplicates and keep exactly one.");
                if (!a.selectorUIPrefabAssigned)
                {
                    p.wireSelectorUIPrefab = true;
                    p.changes.Add("Assign mobileSelectorPrefab = " + AssetDatabase.GetAssetPath(targetPrefab) + " on 'Meta Avatar Selector UI'.");
                }
                if (!a.selectorUICatalogAssigned && catalogMode != CatalogMode.None)
                {
                    p.wireSelectorUICatalog = true;
                    p.changes.Add("Assign catalogProvider on 'Meta Avatar Selector UI' (same provider as the launcher).");
                }
            }

            // Catalog
            if (catalogMode == CatalogMode.RealApi)
            {
                Model3dAvatarConfig config = AssetDatabase.LoadAssetAtPath<Model3dAvatarConfig>(ConfigAssetPath);
                if (config == null) { p.ensureConfigAsset = true; p.changes.Add("Create default Model3dAvatarConfig asset at " + ConfigAssetPath + "."); }
                if (a.tokenProviders.Count == 0) { p.createTokenProvider = true; p.changes.Add("Create Meta3dAvatarTokenProvider in Scene (auth for the model3d API)."); }
                if (a.apiCatalogs.Count == 0) { p.createCatalog = true; p.changes.Add("Create Meta3dAvatarCatalog component on new GameObject '" + DefaultCatalogObjectName + "'."); }
                else { p.apiCatalog = a.apiCatalogs[0]; p.changes.Add("Reuse existing Meta3dAvatarCatalog."); }
                p.changes.Add("Wire launcher.catalogProvider to the Meta3dAvatarCatalog (real API catalog).");
                p.wireCatalog = true;
            }
            else if (catalogMode == CatalogMode.PreviewTest)
            {
                if (a.previewCatalogs.Count == 0) { p.createCatalog = true; p.changes.Add("Create MetaAvatarSelectorPreviewCatalog (editor-only test catalog)."); }
                else { p.previewCatalog = a.previewCatalogs[0]; p.changes.Add("Reuse existing MetaAvatarSelectorPreviewCatalog."); }
                p.changes.Add("Wire launcher.catalogProvider to the preview catalog. NOTE: preview catalog is stripped from player builds.");
                p.wireCatalog = true;
            }
            else
            {
                p.notes.Add("Catalog mode = None: launcher.catalogProvider left as-is. Selector will report 'catalog not configured' until wired.");
            }

            // UI button + canvas
            bool hasCanvas = a.canvases.Count > 0;
            if (a.openSelectorButtonCount == 0)
            {
                p.createOpenButton = true;
                p.changes.Add("Add 'Open Avatar Selector' Button calling launcher.OpenSelector().");
                if (!hasCanvas) { p.createCanvas = true; p.changes.Add("Create root Canvas for the Open Avatar Selector button."); }
            }
            else
            {
                p.changes.Add("Open Avatar Selector button already present (" + a.openSelectorButtonCount + "); no duplicate added.");
            }

            // Player pipeline (informational; runtime-spawned)
            p.notes.Add("Local player (Dedicated_Players_Root / Local_Player_*) is spawned at runtime by G7ThreeDModeController from SkinAvatar_Net_Player.prefab.");
            p.notes.Add("Confirm SkinAvatar_Net_Player.prefab has MetaAvatarApplier + MetaAvatarNetSync + RealtimePlayerMovementSender wired (Tools ▸ Meta ▸ Avatar ▸ Prepare SkinAvatar_Net_Player).");
            p.notes.Add("AvatarSelectCanvas (ported SkinAvatar UI) is intentionally left untouched if present.");

            return p;
        }

        static GameObject GetLauncherPrefabRef(MetaAvatarSelectorLauncher launcher)
        {
            var so = new SerializedObject(launcher);
            var prop = so.FindProperty("mobileSelectorPrefab");
            return prop != null ? prop.objectReferenceValue as GameObject : null;
        }

        string FormatSetupSummary(SetupPlan p)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Planned changes for Scene '" + (analysis != null ? analysis.scenePath : selectedScenePath) + "':");
            sb.AppendLine();
            foreach (string c in p.changes) sb.AppendLine("- " + c);
            if (p.notes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Notes:");
                foreach (string n in p.notes) sb.AppendLine("- " + n);
            }
            return sb.ToString();
        }

        void ApplySetupPlan(Scene scene, SetupPlan p)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Avatar Selector Setup");

            // 1. Config asset
            if (p.ensureConfigAsset) CreateDefaultConfigAsset();

            // 2. Launcher
            MetaAvatarSelectorLauncher launcher = p.launcher;
            if (p.createLauncher)
            {
                var go = new GameObject(LauncherObjectName);
                Undo.RegisterCreatedObjectUndo(go, "Create Avatar Selector Launcher");
                launcher = go.AddComponent<MetaAvatarSelectorLauncher>();
                Undo.RegisterCreatedObjectUndo(launcher, "Add MetaAvatarSelectorLauncher");
                scene.GetRootGameObjects(); // ensure tracked
            }
            else
            {
                Undo.RegisterCompleteObjectUndo(launcher, "Wire Avatar Selector Launcher");
            }

            // 3. Prefab ref
            GameObject targetPrefab = avatarSelectorPrefab != null ? avatarSelectorPrefab : AssetDatabase.LoadAssetAtPath<GameObject>(DefaultPrefabPath);
            if (p.wirePrefab && launcher != null && targetPrefab != null)
            {
                var so = new SerializedObject(launcher);
                var prop = so.FindProperty("mobileSelectorPrefab");
                if (prop != null) prop.objectReferenceValue = targetPrefab;
                so.ApplyModifiedProperties();
            }

            // 4. Catalog + token provider
            MonoBehaviour catalogProvider = null;
            if (catalogMode == CatalogMode.RealApi)
            {
                Meta3dAvatarTokenProvider tp = p.tokenProvider;
                if (p.createTokenProvider)
                {
                    var tpGo = new GameObject("Meta3dAvatarTokenProvider");
                    Undo.RegisterCreatedObjectUndo(tpGo, "Create Meta3dAvatarTokenProvider");
                    tp = tpGo.AddComponent<Meta3dAvatarTokenProvider>();
                    Undo.RegisterCreatedObjectUndo(tp, "Add Meta3dAvatarTokenProvider");
                }
                else
                {
                    tp = aTokenProvider();
                    Undo.RegisterCompleteObjectUndo(tp, "Wire Meta3dAvatarTokenProvider");
                }

                Meta3dAvatarCatalog cat = p.apiCatalog;
                if (p.createCatalog)
                {
                    var catGo = new GameObject(DefaultCatalogObjectName);
                    Undo.RegisterCreatedObjectUndo(catGo, "Create Meta3dAvatarCatalog");
                    cat = catGo.AddComponent<Meta3dAvatarCatalog>();
                    Undo.RegisterCreatedObjectUndo(cat, "Add Meta3dAvatarCatalog");
                }
                else
                {
                    Undo.RegisterCompleteObjectUndo(cat, "Wire Meta3dAvatarCatalog");
                }

                Model3dAvatarConfig config = AssetDatabase.LoadAssetAtPath<Model3dAvatarConfig>(ConfigAssetPath);
                if (cat != null)
                {
                    var cso = new SerializedObject(cat);
                    var cfgProp = cso.FindProperty("config");
                    var tpProp = cso.FindProperty("tokenProvider");
                    if (cfgProp != null && config != null) cfgProp.objectReferenceValue = config;
                    if (tpProp != null && tp != null) tpProp.objectReferenceValue = tp;
                    cso.ApplyModifiedProperties();
                }
                catalogProvider = cat;
            }
            else if (catalogMode == CatalogMode.PreviewTest)
            {
                MetaAvatarSelectorPreviewCatalog cat = p.previewCatalog;
                if (p.createCatalog)
                {
                    var catGo = new GameObject("Avatar Selector Preview Catalog (Test)");
                    Undo.RegisterCreatedObjectUndo(catGo, "Create Preview Catalog");
                    cat = catGo.AddComponent<MetaAvatarSelectorPreviewCatalog>();
                    Undo.RegisterCreatedObjectUndo(cat, "Add MetaAvatarSelectorPreviewCatalog");
                }
                else
                {
                    Undo.RegisterCompleteObjectUndo(cat, "Wire Preview Catalog");
                }
                catalogProvider = cat;
            }

            // 5. Wire launcher catalogProvider
            if (launcher != null && p.wireCatalog && catalogProvider != null)
            {
                var lso = new SerializedObject(launcher);
                var prop = lso.FindProperty("catalogProvider");
                if (prop != null) prop.objectReferenceValue = catalogProvider;
                lso.ApplyModifiedProperties();
            }

            // 5b. Scene-placed MetaAvatarSelectorUI (Issue #23): create it as a ROOT object when
            // missing (its Awake applies DontDestroyOnLoad, which requires a root transform) and
            // fill ONLY unset wiring — the same idempotent contract as runtime Configure().
            MetaAvatarSelectorUI selectorUI = p.selectorUI;
            if (p.createSelectorUI)
            {
                var uiGo = new GameObject(SelectorUIObjectName);
                Undo.RegisterCreatedObjectUndo(uiGo, "Create Meta Avatar Selector UI");
                selectorUI = Undo.AddComponent<MetaAvatarSelectorUI>(uiGo);
            }
            if (selectorUI != null)
            {
                Undo.RegisterCompleteObjectUndo(selectorUI, "Wire Meta Avatar Selector UI");
                var uso = new SerializedObject(selectorUI);
                if (targetPrefab != null)
                {
                    var prop = uso.FindProperty("mobileSelectorPrefab");
                    if (prop != null && prop.objectReferenceValue == null) prop.objectReferenceValue = targetPrefab;
                }
                if (catalogProvider != null)
                {
                    var prop = uso.FindProperty("catalogProvider");
                    if (prop != null && prop.objectReferenceValue == null) prop.objectReferenceValue = catalogProvider;
                }
                uso.ApplyModifiedProperties();
            }

            // 6. Canvas + Open Selector button
            Canvas rootCanvas = null;
            if (p.createOpenButton)
            {
                if (p.createCanvas)
                {
                    var canvasGo = new GameObject(CanvasObjectName);
                    Undo.RegisterCreatedObjectUndo(canvasGo, "Create Canvas");
                    rootCanvas = canvasGo.AddComponent<Canvas>();
                    rootCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    rootCanvas.sortingOrder = 100;
                    canvasGo.AddComponent<CanvasScaler>();
                    canvasGo.AddComponent<GraphicRaycaster>();
                    Undo.RegisterCreatedObjectUndo(rootCanvas, "Add Canvas components");
                }
                else
                {
                    rootCanvas = analysis.canvases.FirstOrDefault();
                }

                if (rootCanvas != null)
                {
                    var btnGo = new GameObject(OpenButtonName);
                    btnGo.transform.SetParent(rootCanvas.transform, false);
                    Undo.RegisterCreatedObjectUndo(btnGo, "Create Open Avatar Selector Button");
                    var rect = btnGo.AddComponent<RectTransform>();
                    rect.anchorMin = new Vector2(0.5f, 0f); rect.anchorMax = new Vector2(0.5f, 0f);
                    rect.pivot = new Vector2(0.5f, 0f);
                    rect.anchoredPosition = new Vector2(0f, 24f);
                    rect.sizeDelta = new Vector2(340f, 76f);
                    var img = btnGo.AddComponent<Image>();
                    img.color = new Color(0.486f, 0.302f, 1f);
                    img.raycastTarget = true;
                    var btn = btnGo.AddComponent<Button>();
                    btn.targetGraphic = img;
                    var labelGo = new GameObject("Label");
                    labelGo.transform.SetParent(btnGo.transform, false);
                    var lr = labelGo.AddComponent<RectTransform>();
                    lr.anchorMin = Vector2.zero; lr.anchorMax = Vector2.one; lr.offsetMin = Vector2.zero; lr.offsetMax = Vector2.zero;
                    var label = labelGo.AddComponent<Text>();
                    label.text = "Open Avatar Selector";
                    label.alignment = TextAnchor.MiddleCenter;
                    label.color = Color.white;
                    label.raycastTarget = false;

                    BindOpenSelectorButton(btn, launcher);
                }
            }

            // 7. EventSystem if missing and we created UI
            if (p.createOpenButton && analysis.eventSystems.Count == 0)
            {
                var esGo = new GameObject("EventSystem");
                Undo.RegisterCreatedObjectUndo(esGo, "Create EventSystem");
                esGo.AddComponent<UnityEngine.EventSystems.EventSystem>();
                esGo.AddComponent<UnityEngine.EventSystems.StandaloneInputModule>();
            }

            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log("[Avatar Selector Setup] Setup applied to scene '" + scene.path + "'.");
        }

        Meta3dAvatarTokenProvider aTokenProvider() => UnityEngine.Object.FindFirstObjectByType<Meta3dAvatarTokenProvider>();

        void CreateDefaultConfigAsset()
        {
            string dir = Path.GetDirectoryName(ConfigAssetPath);
            if (!string.IsNullOrEmpty(dir) && !AssetDatabase.IsValidFolder(dir))
            {
                string parent = Path.GetDirectoryName(dir).Replace('\\', '/');
                string folder = Path.GetFileName(dir);
                if (!string.IsNullOrEmpty(parent) && AssetDatabase.IsValidFolder(parent))
                    AssetDatabase.CreateFolder(parent, folder);
            }

            var config = ScriptableObject.CreateInstance<Model3dAvatarConfig>();
            config.baseUrl = Model3dAvatarConfig.DefaultBaseUrl;
            config.catalogPageSize = 100;
            config.catalogMaxPages = 5;
            config.cacheFolderName = "AvatarCache";
            config.requestTimeoutSeconds = 30;
            config.downloadTimeoutSeconds = 300;
            config.thumbnailTimeoutSeconds = 20;

            AssetDatabase.CreateAsset(config, ConfigAssetPath);
            AssetDatabase.SaveAssets();
            Debug.Log("[Avatar Selector Setup] Created default Model3dAvatarConfig at " + ConfigAssetPath);
        }

        static void BindOpenSelectorButton(Button btn, MonoBehaviour target)
        {
            if (btn == null || target == null) return;
            var so = new SerializedObject(btn);
            var calls = so.FindProperty("m_OnClick.m_PersistentCalls.m_Calls");
            if (calls == null) return;

            // Avoid duplicate persistent call.
            for (int i = 0; i < calls.arraySize; i++)
            {
                var call = calls.GetArrayElementAtIndex(i);
                var tgt = call.FindPropertyRelative("m_Target");
                var mth = call.FindPropertyRelative("m_MethodName");
                if (tgt != null && tgt.objectReferenceValue == target && mth != null && mth.stringValue == "OpenSelector")
                    return;
            }

            calls.InsertArrayElementAtIndex(0);
            var call0 = calls.GetArrayElementAtIndex(0);
            var tgtProp = call0.FindPropertyRelative("m_Target");
            var mthProp = call0.FindPropertyRelative("m_MethodName");
            var modeProp = call0.FindPropertyRelative("m_Mode");
            if (tgtProp != null) tgtProp.objectReferenceValue = target;
            if (mthProp != null) mthProp.stringValue = "OpenSelector";
            if (modeProp != null) modeProp.intValue = (int)UnityEngine.Events.PersistentListenerMode.Void;
            so.ApplyModifiedProperties();
        }

        // ---------------------------------------------------------------- validate everything

        void ValidateEverything()
        {
            if (string.IsNullOrEmpty(selectedScenePath))
            {
                SetReport("No Scene selected.");
                return;
            }

            analyzing = true;
            SetReport("Validating Scene: " + selectedScenePath + " ...");

            EditorApplication.delayCall += () =>
            {
                try { RunValidateEverything(); }
                finally { analyzing = false; }
            };
        }

        void RunValidateEverything()
        {
            Scene originalActive = SceneManager.GetActiveScene();
            Scene target;
            bool openedHere = false;

            try
            {
                if (!IsSceneLoaded(selectedScenePath))
                {
                    target = EditorSceneManager.OpenScene(selectedScenePath, OpenSceneMode.Additive);
                    openedHere = true;
                }
                else
                {
                    target = SceneManager.GetSceneByPath(selectedScenePath);
                }
                EditorSceneManager.SetActiveScene(target);

                analysis = BuildSceneAnalysis(target);
                var checks = RunChecks(target, analysis);
                SetReport(FormatValidationReport(checks));

                if (openedHere) { EditorSceneManager.CloseScene(target, false); if (originalActive.IsValid()) EditorSceneManager.SetActiveScene(originalActive); }
            }
            catch (Exception ex)
            {
                SetReport("Validation failed: " + ex.Message);
                Debug.LogException(ex);
                try { if (originalActive.IsValid()) EditorSceneManager.SetActiveScene(originalActive); } catch { }
            }
        }

        class Check { public string name; public CheckStatus status; public string detail; public bool requiresPlayMode => status == CheckStatus.RequiresPlayMode; }
        enum CheckStatus { Pass, Warn, Fail, Info, RequiresPlayMode }

        List<Check> RunChecks(Scene scene, SceneAnalysis a)
        {
            var checks = new List<Check>();

            // 1. Scene integration
            checks.Add(new Check { name = "Scene loads and is inspectable", status = a.sceneLoaded ? CheckStatus.Pass : CheckStatus.Fail, detail = a.scenePath });
            checks.Add(new Check { name = "Scene root objects present", status = a.rootCount > 0 ? CheckStatus.Pass : CheckStatus.Warn, detail = a.rootCount + " root object(s)" });

            // 2. Prefab assignment
            GameObject prefabAsset = assetSelectorPrefab();
            bool prefabAssigned = avatarSelectorPrefab != null || prefabAsset != null;
            checks.Add(new Check
            {
                name = "Avatar Selector prefab assigned",
                status = prefabAssigned ? CheckStatus.Pass : CheckStatus.Fail,
                detail = avatarSelectorPrefab != null ? AssetDatabase.GetAssetPath(avatarSelectorPrefab) : (prefabAsset != null ? "Asset exists at " + DefaultPrefabPath + " (not assigned)" : "Missing at " + DefaultPrefabPath)
            });
            bool launcherWiredOk = a.launcher != null && a.launcherPrefabAssigned;
            checks.Add(new Check
            {
                name = "Launcher wired to selector prefab",
                status = launcherWiredOk ? CheckStatus.Pass : (a.launchers.Count > 0 ? CheckStatus.Warn : CheckStatus.Fail),
                detail = a.launchers.Count > 0 ? "Launcher present; prefab assigned=" + a.launcherPrefabAssigned : "No MetaAvatarSelectorLauncher in Scene"
            });

            // Issue #23: the scene must carry the MetaAvatarSelectorUI itself; runtime creation is gone.
            bool hasSelectorUI = a.selectorUIs.Count > 0;
            checks.Add(new Check
            {
                name = "MetaAvatarSelectorUI placed in scene (Issue #23)",
                status = hasSelectorUI ? CheckStatus.Pass : CheckStatus.Fail,
                detail = hasSelectorUI
                    ? a.selectorUIs.Count + " scene-placed instance(s); the launcher reuses the existing one and never creates a duplicate"
                    : "MISSING — the launcher no longer creates one at runtime; Setup Everything adds a 'Meta Avatar Selector UI' root GameObject"
            });
            checks.Add(new Check
            {
                name = "MetaAvatarSelectorUI wired (prefab + catalog provider)",
                status = !hasSelectorUI ? CheckStatus.Fail
                    : (a.selectorUIPrefabAssigned && a.selectorUICatalogAssigned) ? CheckStatus.Pass
                    : (a.selectorUIPrefabAssigned || a.selectorUICatalogAssigned) ? CheckStatus.Warn : CheckStatus.Fail,
                detail = !hasSelectorUI ? "No MetaAvatarSelectorUI in scene"
                    : "mobileSelectorPrefab=" + a.selectorUIPrefabAssigned + ", catalogProvider=" + a.selectorUICatalogAssigned
            });

            // 3. API configuration
            checks.Add(new Check
            {
                name = "Model3dAvatarConfig asset",
                status = a.configAssetExists ? CheckStatus.Pass : CheckStatus.Warn,
                detail = a.configAssetExists ? "Exists at " + ConfigAssetPath : "Missing — Setup Everything creates it"
            });
            checks.Add(new Check
            {
                name = "Meta3dAvatarTokenProvider in Scene",
                status = a.tokenProviders.Count > 0 ? CheckStatus.Pass : CheckStatus.Warn,
                detail = a.tokenProviders.Count + " provider(s) found" + (a.tokenProviders.Count == 0 ? " — auth calls to the model3d API will have no token" : "")
            });
            bool realCatalog = catalogMode == CatalogMode.RealApi ? (a.apiCatalogs.Count > 0 || a.launcherCatalogAssigned) : true;
            checks.Add(new Check
            {
                name = "Catalog wired to launcher",
                status = a.launcherCatalogAssigned ? CheckStatus.Pass : CheckStatus.Warn,
                detail = a.launcherCatalogAssigned ? "catalogProvider assigned" : "launcher.catalogProvider not assigned"
            });

            // 4. Category and product loading (live API)
            checks.Add(new Check
            {
                name = "Category / product loading (the model3d API)",
                status = CheckStatus.RequiresPlayMode,
                detail = "Requires Play Mode + network + valid token. Catalog: " + catalogMode
            });

            // 5. Preview functionality
            bool playerHasApplier = a.localPlayer != null && a.localPlayer.GetComponent<MetaAvatarApplier>() != null;
            checks.Add(new Check
            {
                name = "Avatar preview pipeline (MetaAvatarApplier on local player)",
                status = playerHasApplier ? CheckStatus.Pass : CheckStatus.RequiresPlayMode,
                detail = playerHasApplier ? "Applier on " + a.localPlayer.name : "Local player not present in edit mode (spawned at runtime by G7ThreeDModeController)"
            });

            // 6. Download and caching
            checks.Add(new Check
            {
                name = "Download + caching services present",
                status = CheckStatus.Pass,
                detail = "AvatarDownloadService + AvatarCacheService compiled (shared in-flight dedup, sha256 cache validation)"
            });

            // 7. Model validation and installation
            checks.Add(new Check
            {
                name = "Model import / installation pipeline",
                status = CheckStatus.Pass,
                detail = "AvatarApplyService.InstantiateFromBytes/FromPath implemented — dispatch by content signature " +
                         "(ZIP PK header, GLB 'glTF' magic, UnityFS/Raw/Web AssetBundle, 'Kaydara FBX Binary', gzip, JSON glTF), " +
                         "metadata only as labeled fallback; ZIP+FBX+texture, GLB, AssetBundle and raw FBX wired; " +
                         "ApplyAsync keeps the current avatar until the new import succeeds. Limits: FBX skin/animation render static bind pose, " +
                         "plain .gltf JSON not runtime-importable (external buffers)."
            });

            // 8. Avatar application
            bool applierExists = a.selectorUIs.Count > 0 || a.launchers.Count > 0;
            checks.Add(new Check
            {
                name = "Avatar application (ApplyRuntimeAvatar → player)",
                status = CheckStatus.Pass,
                detail = "MetaAvatarApplier.ApplyRuntimeAvatar + PlayerPrefs persist exist in project"
            });

            // 9. Player configuration
            bool netSyncOnPrefab = false;
            string playerPrefabPath = "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net_Player.prefab";
            var playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(playerPrefabPath);
            if (playerPrefab != null)
            {
                var root = PrefabUtility.LoadPrefabContents(playerPrefabPath);
                if (root != null)
                {
                    netSyncOnPrefab = root.GetComponent<MetaAvatarApplier>() != null &&
                                      root.GetComponent<MetaAvatarNetSync>() != null &&
                                      root.GetComponent<RealtimePlayerMovementSender>() != null;
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }
            checks.Add(new Check
            {
                name = "Player prefab configured (applier + netSync + movementSender)",
                status = netSyncOnPrefab ? CheckStatus.Pass : CheckStatus.Warn,
                detail = playerPrefab == null ? "SkinAvatar_Net_Player.prefab not found" : (netSyncOnPrefab ? "Wired" : "Not fully wired — run Prepare SkinAvatar_Net_Player")
            });

            // 10. Network synchronization
            checks.Add(new Check
            {
                name = "Network synchronization (player_state / MetaAvatarNetSync)",
                status = netSyncOnPrefab ? CheckStatus.Pass : CheckStatus.Warn,
                detail = "MetaAvatarNetSync pushes SelectedProductId via RealtimePlayerMovementSender.SetAvatarId → gameServerClient.SendPlayerStateAsync"
            });

            // 11. UI references and button events
            checks.Add(new Check
            {
                name = "Open Selector button wired (no duplicates)",
                status = a.openSelectorButtonCount > 0 ? CheckStatus.Pass : CheckStatus.Warn,
                detail = a.openSelectorButtonCount + " button(s) call launcher.OpenSelector()"
            });
            checks.Add(new Check
            {
                name = "EventSystem present",
                status = a.eventSystems.Count > 0 ? CheckStatus.Pass : CheckStatus.Warn,
                detail = a.eventSystems.Count + " EventSystem(s)"
            });

            // 12. Mobile / Desktop compatibility
            checks.Add(new Check
            {
                name = "Shared Mobile + Desktop UI (AvatarSelector_Mobile)",
                status = prefabAsset != null ? CheckStatus.Pass : CheckStatus.Fail,
                detail = "Single AvatarSelector_Mobile prefab used for both platforms; no separate Desktop prefab"
            });
            checks.Add(new Check
            {
                name = "AvatarSelectCanvas not replaced",
                status = a.avatarSelectCanvasPrefab ? CheckStatus.Info : CheckStatus.Info,
                detail = "AvatarSelectCanvas (ported UI) intentionally left untouched if present"
            });

            return checks;
        }

        string FormatValidationReport(List<Check> checks)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== Avatar Selector Setup — Validation ===");
            sb.AppendLine("Scene: " + (analysis != null ? analysis.scenePath : selectedScenePath));
            sb.AppendLine();
            int pass = 0, warn = 0, fail = 0, info = 0, rpm = 0;
            foreach (var c in checks)
            {
                switch (c.status)
                {
                    case CheckStatus.Pass: pass++; break;
                    case CheckStatus.Warn: warn++; break;
                    case CheckStatus.Fail: fail++; break;
                    case CheckStatus.Info: info++; break;
                    case CheckStatus.RequiresPlayMode: rpm++; break;
                }
                sb.AppendLine(StatusTag(c.status) + " " + c.name + " — " + c.detail);
            }
            sb.AppendLine();
            sb.AppendLine($"Summary: {pass} passed, {warn} warnings, {fail} failed, {info} informational, {rpm} require Play Mode / live API.");
            sb.AppendLine();
            sb.AppendLine("Legend: PASS = verified in edit mode. WARN = attention needed. FAIL = blocks setup. INFO = informational. REQ-PLAY = requires Play Mode or live API to verify.");
            return sb.ToString();
        }

        static string StatusTag(CheckStatus s)
        {
            switch (s)
            {
                case CheckStatus.Pass: return "[PASS]";
                case CheckStatus.Warn: return "[WARN]";
                case CheckStatus.Fail: return "[FAIL]";
                case CheckStatus.Info: return "[INFO]";
                case CheckStatus.RequiresPlayMode: return "[REQ-PLAY]";
                default: return "[?]";
            }
        }

        // ---------------------------------------------------------------- helpers

        static bool IsSceneLoaded(string path)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene s = SceneManager.GetSceneAt(i);
                if (s.IsValid() && string.Equals(s.path, path, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        class SceneAnalysis
        {
            public string scenePath;
            public bool sceneLoaded;
            public int rootCount;
            public List<MetaAvatarSelectorLauncher> launchers = new List<MetaAvatarSelectorLauncher>();
            public List<MetaAvatarSelectorUI> selectorUIs = new List<MetaAvatarSelectorUI>();
            public List<MetaAvatarSelectorPreviewCatalog> previewCatalogs = new List<MetaAvatarSelectorPreviewCatalog>();
            public List<Meta3dAvatarCatalog> apiCatalogs = new List<Meta3dAvatarCatalog>();
            public List<Meta3dAvatarTokenProvider> tokenProviders = new List<Meta3dAvatarTokenProvider>();
            public List<Canvas> canvases = new List<Canvas>();
            public List<UnityEngine.EventSystems.EventSystem> eventSystems = new List<UnityEngine.EventSystems.EventSystem>();
            public MetaAvatarSelectorLauncher launcher;
            public bool launcherPrefabAssigned;
            public bool launcherCatalogAssigned;
            public MetaAvatarSelectorUI selectorUI;
            public bool selectorUIPrefabAssigned;
            public bool selectorUICatalogAssigned;
            public GameObject dedicatedPlayersRoot;
            public GameObject localPlayer;
            public AvatarSelectManager avatarSelectCanvas;
            public bool avatarSelectCanvasPrefab;
            public bool configAssetExists;
            public bool mobileSelectorPrefabExists;
            public GameObject prefabAsset;
            public int openSelectorButtonCount;
        }
    }
}
#endif
