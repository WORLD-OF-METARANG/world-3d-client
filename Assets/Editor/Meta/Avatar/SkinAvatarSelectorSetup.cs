using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace Network_A.Avatar.Editor
{
    //* One-time, idempotent setup helpers for the dedicated SkinAvatar feature
    //* (category/type id "skin_avatar_1").
    //*
    //* Menus (all safe to run repeatedly — existing assets/objects are never overwritten):
    //*   Tools ▸ Meta ▸ SkinAvatar ▸ Ensure SkinAvatarConfig Asset
    //*     Creates SkinAvatarConfig.asset at the canonical Resources path
    //*     Assets/Scripts/Network_A/Avatar/Resources/SkinAvatarConfig.asset when missing.
    //*   Tools ▸ Meta ▸ SkinAvatar ▸ Wire SkinAvatar Into Avatar Selector Scene
    //*     Adds the SkinAvatar section (UI root + launcher + open button) to
    //*     Assets/Scenes/Avatar Selector.unity WITHOUT touching any existing object:
    //*       - "Skin Avatar Selector UI"  : SkinAvatarSelectorUI + wired Panel Prefab + Config
    //*       - "Skin Avatar Selector Launcher" : SkinAvatarSelectorLauncher + wired refs
    //*       - "SkinAvatar Open Button"   : standalone overlay canvas with one Button whose
    //*         onClick (persistent listener) opens the selector via the launcher.
    //*   Tools ▸ Meta ▸ SkinAvatar ▸ Wire SkinAvatar Into Grpc Avatar Selector Scene
    //*     Same additive section inside the PRODUCTION scene actually loaded by the game:
    //*     Assets/Scenes/Grpc/Avatar Selector.unity (the scene GlobalAuthManager opens by
    //*     name "Avatar Selector" after login — it is the only Avatar Selector scene in
    //*     the build profile; the non-Grpc scene is never loaded by the runtime flow).
    //*     The wiring is additive-only: existing objects (standard Meta Avatar Selector UI,
    //*     its launcher, "Open Avatar Selector" button, token provider, API client) are
    //*     never read, modified, renamed, moved or deleted. The SkinAvatar open button sits
    //*     bottom-right while the standard one sits bottom-center (no visual overlap).
    //*     The prefab itself is built by SkinAvatarSelectorMobileBuilder (Build menu) and is
    //*     only REFERENCED here; scene wiring never opens/modifies prefab assets.
    public static class SkinAvatarSelectorSetup
    {
        public const string ConfigAssetPath = "Assets/Scripts/Network_A/Avatar/Resources/SkinAvatarConfig.asset";
        public const string ScenePath = "Assets/Scenes/Avatar Selector.unity";
        public const string GrpcScenePath = "Assets/Scenes/Grpc/Avatar Selector.unity";
        public const string UiRootName = "Skin Avatar Selector UI";
        public const string LauncherRootName = "Skin Avatar Selector Launcher";
        public const string OpenButtonRootName = "SkinAvatar Open Button";

        [MenuItem("Tools/Meta/SkinAvatar/Ensure SkinAvatarConfig Asset", false, 31)]
        public static SkinAvatarConfig EnsureConfigAsset()
        {
            SkinAvatarConfig existing = AssetDatabase.LoadAssetAtPath<SkinAvatarConfig>(ConfigAssetPath);
            if (existing != null)
            {
                Debug.Log("[SkinAvatarSelectorSetup] Config asset already exists at " + ConfigAssetPath + " (left untouched).");
                return existing;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(ConfigAssetPath));
            AssetDatabase.Refresh();

            SkinAvatarConfig asset = ScriptableObject.CreateInstance<SkinAvatarConfig>();
            asset.name = Path.GetFileNameWithoutExtension(ConfigAssetPath);
            AssetDatabase.CreateAsset(asset, ConfigAssetPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[SkinAvatarSelectorSetup] Created " + ConfigAssetPath +
                      " with verified defaults (typeId=" + SkinAvatarConfig.DefaultTypeId +
                      ", cacheFolder=" + SkinAvatarConfig.DefaultCacheFolder + ").");
            return asset;
        }

        [MenuItem("Tools/Meta/SkinAvatar/Wire SkinAvatar Into Avatar Selector Scene", false, 35)]
        public static void WireIntoSelectorScene()
        {
            WireIntoScene(ScenePath);
        }

        /// <summary>
        /// Wires the SkinAvatar section into the PRODUCTION scene the game actually loads
        /// (Assets/Scenes/Grpc/Avatar Selector.unity — opened by name "Avatar Selector"
        /// after login). Additive-only; existing objects are never touched.
        /// </summary>
        [MenuItem("Tools/Meta/SkinAvatar/Wire SkinAvatar Into Grpc Avatar Selector Scene", false, 36)]
        public static void WireIntoGrpcSelectorScene()
        {
            WireIntoScene(GrpcScenePath);
        }

        public static void WireIntoScene(string scenePath)
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[SkinAvatarSelectorSetup] Disabled in Play Mode to protect scene state.");
                return;
            }

            SkinAvatarConfig config = EnsureConfigAsset();
            GameObject panelPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SkinAvatarSelectorMobileBuilder.PrefabPath);
            if (panelPrefab == null)
            {
                Debug.LogError("[SkinAvatarSelectorSetup] SkinAvatar panel prefab missing at " +
                               SkinAvatarSelectorMobileBuilder.PrefabPath + ". " +
                               "Run 'Tools ▸ Meta ▸ SkinAvatar ▸ Build SkinAvatar Selector Prefab' first.");
                return;
            }

            Scene scene;
            bool wasAlreadyOpen = false;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene open = SceneManager.GetSceneAt(i);
                if (string.Equals(open.path, scenePath, StringComparison.OrdinalIgnoreCase))
                {
                    scene = open;
                    wasAlreadyOpen = true;
                    break;
                }
            }

            if (!wasAlreadyOpen)
                scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            else
                scene = FindOpenScene(scenePath);

            if (!scene.IsValid())
            {
                Debug.LogError("[SkinAvatarSelectorSetup] Could not open '" + ScenePath + "'.");
                return;
            }

            bool changed = false;

            // ---- SkinAvatarSelectorUI root ----------------------------------------
            SkinAvatarSelectorUI ui = FindRootComponent<SkinAvatarSelectorUI>(scene, UiRootName);
            if (ui == null)
            {
                var root = new GameObject(UiRootName);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                ui = root.AddComponent<SkinAvatarSelectorUI>();
                changed = true;
                Debug.Log("[SkinAvatarSelectorSetup] Created root '" + UiRootName + "' (SkinAvatarSelectorUI).");
            }

            var uiSo = new SerializedObject(ui);
            bool uiDirty = false;
            var panelProp = uiSo.FindProperty("panelPrefab");
            if (panelProp != null && panelProp.objectReferenceValue != panelPrefab)
            {
                panelProp.objectReferenceValue = panelPrefab;
                uiDirty = true;
            }
            var configProp = uiSo.FindProperty("config");
            if (configProp != null && configProp.objectReferenceValue != config)
            {
                configProp.objectReferenceValue = config;
                uiDirty = true;
            }
            if (uiDirty)
            {
                uiSo.ApplyModifiedPropertiesWithoutUndo();
                changed = true;
                Debug.Log("[SkinAvatarSelectorSetup] Wired Panel Prefab + Config on '" + UiRootName + "'.");
            }

            // ---- Launcher root ------------------------------------------------------
            SkinAvatarSelectorLauncher launcher = FindRootComponent<SkinAvatarSelectorLauncher>(scene, LauncherRootName);
            if (launcher == null)
            {
                var root = new GameObject(LauncherRootName);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                launcher = root.AddComponent<SkinAvatarSelectorLauncher>();
                changed = true;
                Debug.Log("[SkinAvatarSelectorSetup] Created root '" + LauncherRootName + "' (SkinAvatarSelectorLauncher).");
            }

            var launcherSo = new SerializedObject(launcher);
            bool launcherDirty = false;
            var launcherSelectorProp = launcherSo.FindProperty("selector");
            if (launcherSelectorProp != null && launcherSelectorProp.objectReferenceValue != ui)
            {
                launcherSelectorProp.objectReferenceValue = ui;
                launcherDirty = true;
            }
            var launcherConfigProp = launcherSo.FindProperty("config");
            if (launcherConfigProp != null && launcherConfigProp.objectReferenceValue != config)
            {
                launcherConfigProp.objectReferenceValue = config;
                launcherDirty = true;
            }
            var launcherPanelProp = launcherSo.FindProperty("panelPrefab");
            if (launcherPanelProp != null && launcherPanelProp.objectReferenceValue != panelPrefab)
            {
                launcherPanelProp.objectReferenceValue = panelPrefab;
                launcherDirty = true;
            }
            if (launcherDirty)
            {
                launcherSo.ApplyModifiedPropertiesWithoutUndo();
                changed = true;
                Debug.Log("[SkinAvatarSelectorSetup] Wired selector + config + panel prefab on '" + LauncherRootName + "'.");
            }

            // ---- Open button (standalone overlay canvas, additive only) -------------
            GameObject buttonRoot = null;
            foreach (GameObject rootGo in scene.GetRootGameObjects())
            {
                if (string.Equals(rootGo.name, OpenButtonRootName, StringComparison.Ordinal))
                {
                    buttonRoot = rootGo;
                    break;
                }
            }
            if (buttonRoot == null)
            {
                buttonRoot = CreateOpenButtonRoot(scene, launcher);
                changed = true;
                Debug.Log("[SkinAvatarSelectorSetup] Created root '" + OpenButtonRootName + "' (onClick → SkinAvatarSelectorLauncher.OpenSelector).");
            }
            else
            {
                // Idempotent: make sure an existing button still has its persistent listener.
                Button existingButton = buttonRoot.GetComponentInChildren<Button>(true);
                if (existingButton != null && !HasOpenSelectorListener(existingButton, launcher))
                {
                    UnityEventTools.AddPersistentListener(existingButton.onClick, new UnityAction(launcher.OpenSelector));
                    changed = true;
                    Debug.Log("[SkinAvatarSelectorSetup] Re-wired the open button listener on '" + OpenButtonRootName + "'.");
                }
            }

            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log("[SkinAvatarSelectorSetup] Saved '" + scene.path + "'. Existing objects were not modified.");
            }
            else
            {
                Debug.Log("[SkinAvatarSelectorSetup] '" + scene.path + "' already fully wired; nothing changed.");
            }
        }

        static GameObject CreateOpenButtonRoot(Scene scene, SkinAvatarSelectorLauncher launcher)
        {
            var root = new GameObject(OpenButtonRootName);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);

            Canvas canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 90; // below both selector panels (standard 100, SkinAvatar 110)

            CanvasScaler scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 1920f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            scaler.referencePixelsPerUnit = 100f;

            root.AddComponent<GraphicRaycaster>();

            SafeAreaAdjuster safe = root.AddComponent<SafeAreaAdjuster>();
            safe.ApplyLeft = true;
            safe.ApplyRight = true;
            safe.ApplyTop = true;
            safe.ApplyBottom = true;

            // Bottom-right corner button (RTL label, same visual language as the selector).
            var buttonGo = new GameObject("OpenButton", typeof(RectTransform), typeof(Image), typeof(Button));
            buttonGo.transform.SetParent(root.transform, false);
            var buttonRect = buttonGo.GetComponent<RectTransform>();
            buttonRect.anchorMin = new Vector2(1f, 0f);
            buttonRect.anchorMax = new Vector2(1f, 0f);
            buttonRect.pivot = new Vector2(1f, 0f);
            buttonRect.anchoredPosition = new Vector2(-24f, 24f);
            buttonRect.sizeDelta = new Vector2(300f, 88f);

            Image buttonImage = buttonGo.GetComponent<Image>();
            buttonImage.color = new Color(0.486f, 0.302f, 1f); // C_PRIMARY
            Button button = buttonGo.GetComponent<Button>();
            button.targetGraphic = buttonImage;
            var buttonColors = button.colors;
            buttonColors.normalColor = Color.white;
            buttonColors.highlightedColor = new Color(0.75f, 0.62f, 1f);
            buttonColors.pressedColor = new Color(0.6f, 0.47f, 1f);
            buttonColors.selectedColor = Color.white;
            buttonColors.disabledColor = new Color(1f, 1f, 1f, 0.4f);
            button.colors = buttonColors;

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(RTLTMPro.RTLTextMeshPro));
            labelGo.transform.SetParent(buttonGo.transform, false);
            var labelRect = labelGo.GetComponent<RectTransform>();
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;
            var label = labelGo.GetComponent<RTLTMPro.RTLTextMeshPro>();
            TMP_FontAsset persian = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Font/Digi Lalezar Plus Unity SDF.asset");
            if (persian != null) label.font = persian;
            label.fontSize = 26;
            label.alignment = TextAlignmentOptions.Center;
            label.color = Color.white;
            label.raycastTarget = false;
            label.Farsi = true;
            label.ForceFix = true;
            label.text = "انتخاب اسکین (SkinAvatar)";
            label.UpdateText();

            UnityEventTools.AddPersistentListener(button.onClick, new UnityAction(launcher.OpenSelector));
            return root;
        }

        static bool HasOpenSelectorListener(Button button, SkinAvatarSelectorLauncher launcher)
        {
            for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
            {
                if (button.onClick.GetPersistentTarget(i) == launcher &&
                    button.onClick.GetPersistentMethodName(i) == "OpenSelector")
                    return true;
            }
            return false;
        }

        static T FindRootComponent<T>(Scene scene, string rootName) where T : Component
        {
            foreach (GameObject rootGo in scene.GetRootGameObjects())
            {
                if (string.Equals(rootGo.name, rootName, StringComparison.Ordinal))
                {
                    T component = rootGo.GetComponent<T>();
                    if (component != null) return component;
                }
            }
            return null;
        }

        static Scene FindOpenScene(string path)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene open = SceneManager.GetSceneAt(i);
                if (string.Equals(open.path, path, StringComparison.OrdinalIgnoreCase))
                    return open;
            }
            return default;
        }
    }
}
