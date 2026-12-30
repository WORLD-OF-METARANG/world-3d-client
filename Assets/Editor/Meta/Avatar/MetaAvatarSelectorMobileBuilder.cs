using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using TMPro;
using RTLTMPro;

namespace Network_A.Avatar.Editor
{
    //* Text component kind for the TMP conversion: Rtl = RTLTextMeshPro (Persian, Digi Lalezar SDF),
    //* Latin = plain TextMeshProUGUI (English/IDs, LiberationSans SDF — never RTL-processed).
    public enum MetaSelectorTextKind { Rtl, Latin }
    //* Builds and repairs the mobile-first avatar selector prefab (portrait 1080x1920) deterministically
    //* via code so the UGUI hierarchy is always valid.
    //* Menus:
    //*   Tools ▸ Meta ▸ Avatar ▸ Build Mobile Avatar Selector Prefab   (creates the prefab only when missing)
    //*   Tools ▸ Meta ▸ Avatar ▸ Repair Existing Mobile Avatar Selector (reconfigures the existing prefab in place)
    //*   Tools ▸ Meta ▸ Avatar ▸ Wire Launcher Scene References        (optional, explicit scene wiring only)
    //*
    //* Safety rules enforced by this builder:
    //*  - it writes only its own output Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab,
    //*  - it never calls AssetDatabase.DeleteAsset on the target prefab,
    //*  - Build never overwrites, deletes or recreates an existing prefab (it stops and points to Repair),
    //*  - Repair opens the prefab with PrefabUtility.LoadPrefabContents, reconfigures the existing
    //*    hierarchy, saves with PrefabUtility.SaveAsPrefabAsset and unloads the contents in finally,
    //*  - Repair never opens, modifies or saves any Scene,
    //*  - the protected legacy prefab Assets/Prefab/Grpc_Prefab/UI/AvatarSelect/AvatarSelectCanvas.prefab
    //*    is never read, modified, renamed or deleted.
    //*
    //* Runtime integration notes (verified against the actual Runtime sources):
    //*  - MetaAvatarSelectorLauncher (serialized: catalogProvider, mobileSelectorPrefab, selector) finds the
    //*    MetaAvatarSelectorUI pre-placed in the Scene (Issue #23: root GameObject 'Meta Avatar Selector UI')
    //*    and shows it with ShowAsync(); it no longer creates one at runtime. MetaAvatarSelectorUI is
    //*    therefore NOT part of this prefab — it lives in the Scene.
    //*  - MetaAvatarSelectorUI.BindChildren resolves every reference by NAME (recursive Transform lookup):
    //*    "Grid" (card container RectTransform — RenderList/AddCard parent runtime-created cards here),
    //*    "ScrollRect", "StatusText", "SelectButton", "CancelButton", "CloseButton", "BackButton",
    //*    "RetryButton", "OverlayLoading"+"TitleText", "OverlayEmpty"/"OverlayError"/"OverlaySuccess"
    //*    + "MessageText", "OverlayDetails", "PreviewThumb", "PreviewName", "PreviewBadge",
    //*    "DownloadProgress" (Slider), "DetailImage", "DetailName", "DetailId", "DetailDescription",
    //*    "DetailVersion", "DetailDownloadInfo", "DetailSelectButton", "DetailBackButton".
    //*    The card container is therefore named "Grid" — without it no cards would ever render.
    //*  - Cards have no prefab: MetaAvatarSelectorUI.AddCard creates them procedurally at runtime.
    //*    The prefab intentionally contains no baked "AvatarCard" objects.
    //*
    //*  - The runtime selector owns carousel index/animation and card instantiation; this builder
    //*    supplies a horizontal ScrollRect, a RectMask2D viewport, and its navigation buttons.
    public static class MetaAvatarSelectorMobileBuilder
    {
        public const string PrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";
        const string SelectorScenePath = "Assets/Scenes/Grpc/Avatar Selector.unity";

        //* Protected legacy prefab. Never loaded, modified or deleted by this builder.
        const string LegacyProtectedPrefabPath = "Assets/Prefab/Grpc_Prefab/UI/AvatarSelect/AvatarSelectCanvas.prefab";

        // Names bound by MetaAvatarSelectorUI.BindChildren at runtime (Transform lookup by name).
        const string RootName = "AvatarSelector_Mobile";
        const string CardContainerName = "Grid";
        const string ScrollViewName = "ScrollRect";

        // Bottom carousel layout (1920x1080 reference, anchored from the bottom edge):
        //   [card viewport] above the control band
        //   [PreviousButton | DownloadProgress | NextButton] on one shared band
        //     at the bottom of ScrollRect (ScrollRect bottom + 12 .. +100)
        //   [SelectButton / Choose] on its own centered row below that band
        const float CarouselBottomOffset = 130f;
        const float CarouselArrowBottomY = 12f;
        const float CarouselArrowSize = 88f;
        const float CarouselViewportBottomInset = 120f;
        const float CarouselProgressCenterY = CarouselBottomOffset + CarouselArrowBottomY + CarouselArrowSize * 0.5f;
        const float CarouselProgressWidth = 720f;
        const float CarouselProgressHeight = 16f;
        const float BottomBarHeight = 112f;
        const float BottomBarPaddingX = 24f;
        const float BottomBarPaddingY = 8f;
        const float BottomBarBottomOffset = 42f;

        // Colors matching the issue #23 mobile mockup (dark surface, violet primary).
        static readonly Color C_BG = new Color(0.047f, 0.051f, 0.063f);
        static readonly Color C_SURFACE = new Color(0.094f, 0.102f, 0.129f);
        static readonly Color C_CARD = new Color(0.122f, 0.133f, 0.169f);
        static readonly Color C_PRIMARY = new Color(0.486f, 0.302f, 1f);
        static readonly Color C_TEXT = new Color(1f, 1f, 1f, 0.92f);
        static readonly Color C_TEXT_MUTED = new Color(1f, 1f, 1f, 0.55f);
        static readonly Color C_BORDER = new Color(0.2f, 0.251f, 0.337f);
        // The carousel position strip uses its own blue glass/gradient sprites
        // (AvatarSelectorProgressArt), independent of the violet primary color.
        static readonly Color C_CLEAR = new Color(0f, 0f, 0f, 0f);
        static readonly Color C_BACKDROP = new Color(0.02f, 0.02f, 0.03f, 0.96f);

        [MenuItem("Tools/Meta/Avatar/Build Mobile Avatar Selector Prefab", false, 20)]
        public static GameObject Build()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] Disabled in Play Mode to protect scene state.");
                return null;
            }

            // Build creates the prefab only if it does not exist. An existing prefab is never
            // deleted, overwritten or recreated; use Repair to reconfigure it in place.
            if (AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) != null)
            {
                const string message =
                    "'" + PrefabPath + "' already exists.\n" +
                    "Build never overwrites or deletes the existing prefab.\n" +
                    "Use 'Tools ▸ Meta ▸ Avatar ▸ Repair Existing Mobile Avatar Selector' to reconfigure it in place.";
                EditorUtility.DisplayDialog("Build Mobile Avatar Selector", message, "OK");
                Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] " + message.Replace("\n", " "));
                return null;
            }

            var report = new BuildReport();
            var root = new GameObject(RootName);
            try
            {
                EnsureHierarchy(root, report);

                Directory.CreateDirectory(Path.GetDirectoryName(PrefabPath));
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                if (prefab == null)
                {
                    Debug.LogError("[MetaAvatarSelectorMobileBuilder] Failed to save " + PrefabPath);
                    return null;
                }

                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                Debug.Log("[MetaAvatarSelectorMobileBuilder] Built " + PrefabPath +
                          " (legacy " + LegacyProtectedPrefabPath + " untouched)\n" +
                          report.Summarize() + RuntimeIntegrationNote());
                return prefab;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        //* Repairs the existing prefab in place. Never opens, modifies or saves any Scene,
        //* never deletes GameObjects, never touches the protected legacy prefab.
        [MenuItem("Tools/Meta/Avatar/Repair Existing Mobile Avatar Selector", false, 23)]
        public static void Repair()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] Disabled in Play Mode to protect scene state.");
                return;
            }

            if (AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) == null)
            {
                Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] '" + PrefabPath + "' does not exist. " +
                                 "Run 'Tools ▸ Meta ▸ Avatar ▸ Build Mobile Avatar Selector Prefab' first.");
                return;
            }

            var report = new BuildReport();
            GameObject contents = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (contents == null)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] Could not load prefab contents of " + PrefabPath);
                return;
            }

            try
            {
                EnsureHierarchy(contents, report);
                PrefabUtility.SaveAsPrefabAsset(contents, PrefabPath);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                Debug.Log("[MetaAvatarSelectorMobileBuilder] Repaired " + PrefabPath +
                          " in place (no Scene opened, modified or saved; legacy " +
                          LegacyProtectedPrefabPath + " untouched)\n" +
                          report.Summarize() + RuntimeIntegrationNote());
            }
            catch (Exception ex)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] Repair failed: " + ex.Message + "\n" + ex.StackTrace);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        //* Optional, explicit scene wiring. Never called by Build or Repair.
        //* Assigns the generated prefab to MetaAvatarSelectorLauncher.mobileSelectorPrefab
        //* (verified serialized field) in Assets/Scenes/Grpc/Avatar Selector.unity.
        [MenuItem("Tools/Meta/Avatar/Wire Launcher Scene References", false, 21)]
        public static void WireLauncherSceneReferences()
        {
            if (Application.isPlaying) { Debug.LogError("[MetaAvatarSelectorMobileBuilder] Disabled in Play Mode."); return; }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab == null)
            {
                Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] " + PrefabPath + " missing; run the build menu first.");
                return;
            }
            WireLauncherInSelectorScene(prefab);
        }

        static void WireLauncherInSelectorScene(GameObject prefab)
        {
            try
            {
                var scene = FindLoadedSelectorScene();
                bool openedHere = false;
                if (!scene.IsValid())
                {
                    scene = EditorSceneManager.OpenScene(SelectorScenePath, OpenSceneMode.Additive);
                    openedHere = true;
                }

                try
                {
                    var launcher = FindLauncherInScene(scene);
                    if (launcher == null)
                    {
                        Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] MetaAvatarSelectorLauncher not found in '" + scene.name + "'.");
                        return;
                    }

                    var so = new SerializedObject(launcher);
                    SerializedProperty prefabProperty = so.FindProperty("mobileSelectorPrefab");
                    SerializedProperty openOnStartProperty = so.FindProperty("openOnSceneStart");
                    SerializedProperty openButtonProperty = so.FindProperty("openSelectorButton");
                    if (prefabProperty == null || openOnStartProperty == null || openButtonProperty == null)
                    {
                        Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] Launcher is missing auto-open wiring fields.");
                        return;
                    }

                    Button openButton = FindOpenSelectorButton(scene);
                    bool changed = prefabProperty.objectReferenceValue != prefab ||
                                   !openOnStartProperty.boolValue ||
                                   openButtonProperty.objectReferenceValue != openButton;
                    prefabProperty.objectReferenceValue = prefab;
                    openOnStartProperty.boolValue = true;
                    openButtonProperty.objectReferenceValue = openButton;

                    if (changed)
                    {
                        so.ApplyModifiedPropertiesWithoutUndo();
                        EditorSceneManager.SaveScene(scene);
                        Debug.Log("[MetaAvatarSelectorMobileBuilder] Launcher of scene '" + scene.name +
                                  "' wired to auto-open " + PrefabPath);
                    }
                }
                finally
                {
                    if (openedHere && scene.IsValid() && scene != SceneManager.GetActiveScene())
                        EditorSceneManager.CloseScene(scene, true);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] Launcher wiring skipped: " + ex.Message);
            }
        }

        static Scene FindLoadedSelectorScene()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (string.Equals(s.path, SelectorScenePath, StringComparison.OrdinalIgnoreCase)) return s;
            }
            return default;
        }

        static MetaAvatarSelectorLauncher FindLauncherInScene(Scene scene)
        {
            foreach (var rootGo in scene.GetRootGameObjects())
            {
                var found = rootGo.GetComponentInChildren<MetaAvatarSelectorLauncher>(true);
                if (found != null) return found;
            }
            return null;
        }

        static Button FindOpenSelectorButton(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Button button in root.GetComponentsInChildren<Button>(true))
                {
                    if (button != null && string.Equals(button.name, "Open Avatar Selector", StringComparison.Ordinal))
                        return button;
                }
            }
            return null;
        }

        //* One-shot redesign entry point: derives the cropped sprites from the supplied art,
        //* rebuilds AvatarCard.prefab, repairs this selector prefab in place and rewires the
        //* selector scene (card prefab, fallback thumbnail, carousel sizing). Kept separate
        //* from Build/Repair so normal repair never rewrites scene references implicitly.
        [MenuItem("Tools/Meta/Avatar/Rebuild Avatar Selector (Redesign)", false, 24)]
        public static void RebuildRedesign()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] Disabled in Play Mode to protect scene state.");
                return;
            }

            AvatarSelectArtSlices.EnsureGenerated(force: true);
            AvatarCardPrefabBuilder.CreateAvatarCardPrefabBatch();
            Repair();
            AvatarCardPrefabBuilder.WireAvatarCardIntoSelectorScenes();
        }

        // ---------------------------------------------------------------- hierarchy

        //* Idempotent hierarchy configuration. Existing nodes keep their transforms, colors and
        //* serialized component data; missing nodes are created with the designed look; only
        //* structural requirements (references, layout, visibility of overlays) are enforced.
        static void EnsureHierarchy(GameObject root, BuildReport report)
        {
            if (root == null) return;

            var rootRt = root.GetComponent<RectTransform>();
            if (rootRt == null)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] Prefab root has no RectTransform; it is not a UGUI canvas prefab. Nothing was changed.");
                return;
            }

            ConfigureSelectorRoot(root, report);

            var bg = EnsureChild(rootRt, "BG", StretchSpec(Vector2.zero, Vector2.zero), report);
            if (bg == null) return;
            Image bgImage = EnsureImage(bg, C_BG, report);
            ApplySprite(bgImage, "MobileBackground", Image.Type.Simple, false, Color.white);

            AvatarSelectArtSlices.EnsureGenerated();
            RemoveChild(bg, "PreviewCard", report);
            EnsureHeader(bg, report);
            EnsureTitlePill(bg, report);
            EnsureScrollList(bg, report);
            EnsureBottomBar(bg, report);
            EnsureBottomProgress(bg, report);

            EnsureOverlay(bg, "OverlayLoading", "در حال بارگذاری...", null, null, showProgress: false, report);
            EnsureOverlay(bg, "OverlayEmpty", "هیچ آواتاری یافت نشد.", "فهرست آواتار خالی است. بعداً دوباره تلاش کنید.", null, showProgress: false, report);
            EnsureOverlay(bg, "OverlayError", "خطا در بارگذاری", "اتصال یا توکن نامعتبر است. دوباره تلاش کنید.", "تلاش دوباره", showProgress: false, report);
            EnsureOverlay(bg, "OverlaySuccess", "اعمال شد", "آواتار انتخاب‌شده اعمال و ذخیره شد.", null, showProgress: false, report);
            EnsureDetailsOverlay(bg, report);
            NormalizeSelectorLayout(root, report);
            RemoveChooseButtonRelay(root.transform, report);

            // Bake RTL shaping before save: the setter processes on assignment, but converted or
            // reconfigured components may keep a raw m_text (identical originalText short-circuits
            // the setter). UpdateText() is idempotent and shapes/reorders every Persian label.
            foreach (RTLTextMeshPro rtlText in root.GetComponentsInChildren<RTLTextMeshPro>(true))
                rtlText.UpdateText();
        }

        //* Enforces the designed geometry, active states and node set on existing prefabs so
        //* Repair also corrects drifted layout (stray buttons, hidden header/footer/preview,
        //* moved carousel controls, resized header/preview bands, misplaced progress slider).
        static void NormalizeSelectorLayout(GameObject root, BuildReport report)
        {
            if (root == null) return;
            Transform bg = root.transform.Find("BG");
            if (bg == null) return;

            // Known stray header buttons that are not part of the selector design.
            Transform header = bg.Find("Header");
            if (header != null)
            {
                RemoveStrayChild(header, "Icon Button", report);
                RemoveStrayChild(header, "Settimg Button", report);
                RemoveStrayChild(header, "Person Button", report);
            }

            // Stray root-level Choose button under BG; the real Choose lives in BottomBar.
            for (int i = bg.childCount - 1; i >= 0; i--)
            {
                Transform child = bg.GetChild(i);
                if (child != null && string.Equals(child.name, "SelectButton", StringComparison.Ordinal))
                {
                    string path = NodePath(child);
                    UnityEngine.Object.DestroyImmediate(child.gameObject);
                    report?.AddRemoved(path + " (stray root-level Choose button)");
                }
            }

            // Header: 140px top band over a landscape 1920x1080 reference: Back circle,
            // MetaRang logo pill, Settings gear circle, Profile circle.
            RectTransform headerRt = header as RectTransform;
            if (headerRt != null)
            {
                TopBandSpec(140f)(headerRt);
                RectTransform backRt = headerRt.Find("BackButton") as RectTransform;
                if (backRt != null)
                {
                    backRt.gameObject.SetActive(true);
                    PointSpec(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(40f, 0f), new Vector2(84f, 84f))(backRt);
                }
                RectTransform logoRt = headerRt.Find("HeaderLogo") as RectTransform;
                if (logoRt != null)
                    PointSpec(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(140f, 0f), new Vector2(224f, 77f))(logoRt);
                RectTransform settingsRt = headerRt.Find("SettingsButton") as RectTransform;
                if (settingsRt != null)
                    PointSpec(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-140f, 0f), new Vector2(76f, 76f))(settingsRt);
                RectTransform closeRt = headerRt.Find("CloseButton") as RectTransform;
                if (closeRt != null)
                {
                    closeRt.gameObject.SetActive(true);
                    PointSpec(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-40f, 0f), new Vector2(84f, 84f))(closeRt);
                }
                // The center text title of the old design is replaced by the TitlePill artwork;
                // remove the dormant label entirely so no second title can ever stack.
                RemoveChild(headerRt, "HeaderText", report);
            }

            // Title pill: centered "Choose Your Avatar" artwork under the header.
            RectTransform titlePillRt = bg.Find("TitlePill") as RectTransform;
            if (titlePillRt != null)
                PointSpec(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -142f), new Vector2(620f, 98f))(titlePillRt);

            BgSortTitlePill(bg, header);

            // Content + carousel: full-screen container, slim status strip, carousel band and
            // a capped viewport so the focused card plus one neighbour each side stay visible.
            RectTransform contentRt = bg.Find("Content") as RectTransform;
            if (contentRt != null)
            {
                StretchSpec(Vector2.zero, Vector2.zero)(contentRt);
                RectTransform statusRt = contentRt.Find("StatusText") as RectTransform;
                if (statusRt != null)
                    TopBandAtSpec(246f, 34f)(statusRt);
                RectTransform scrollRt = contentRt.Find("ScrollRect") as RectTransform;
                if (scrollRt != null)
                {
                    StretchSpec(new Vector2(0f, CarouselBottomOffset), new Vector2(0f, -280f))(scrollRt);
                    RectTransform viewportRt = scrollRt.Find("Viewport") as RectTransform;
                    if (viewportRt != null)
                    {
                        // Keep the card viewport above the bottom control band so cards
                        // never overlap the arrows or progress strip.
                        StretchSpec(new Vector2(245f, CarouselViewportBottomInset), new Vector2(-245f, 0f))(viewportRt);
                        RectTransform gridRt = viewportRt.Find("Grid") as RectTransform;
                        if (gridRt != null)
                        {
                            gridRt.anchorMin = new Vector2(0f, 0.5f);
                            gridRt.anchorMax = new Vector2(0f, 0.5f);
                            gridRt.pivot = new Vector2(0f, 0.5f);
                            gridRt.anchoredPosition = Vector2.zero;
                            gridRt.localRotation = Quaternion.identity;
                            gridRt.localScale = Vector3.one;
                        }
                    }
                    // Keep the arrows at the sides of the ScrollRect on the bottom
                    // control band; DownloadProgress shares their center line.
                    RectTransform prevRt = scrollRt.Find("PreviousButton") as RectTransform;
                    if (prevRt != null)
                    {
                        prevRt.anchorMin = Vector2.zero;
                        prevRt.anchorMax = Vector2.zero;
                        prevRt.pivot = Vector2.zero;
                        prevRt.anchoredPosition = new Vector2(84f, CarouselArrowBottomY);
                        prevRt.sizeDelta = new Vector2(CarouselArrowSize, CarouselArrowSize);
                        prevRt.localRotation = Quaternion.identity;
                        prevRt.localScale = Vector3.one;
                    }
                    RectTransform nextRt = scrollRt.Find("NextButton") as RectTransform;
                    if (nextRt != null)
                    {
                        nextRt.anchorMin = new Vector2(1f, 0f);
                        nextRt.anchorMax = new Vector2(1f, 0f);
                        nextRt.pivot = new Vector2(1f, 0f);
                        nextRt.anchoredPosition = new Vector2(-84f, CarouselArrowBottomY);
                        nextRt.sizeDelta = new Vector2(CarouselArrowSize, CarouselArrowSize);
                        nextRt.localRotation = Quaternion.identity;
                        nextRt.localScale = Vector3.one;
                    }
                }
            }

            // Bottom bar: transparent 112px strip at y=42 with centered Cancel +
            // Choose pills at their native artwork aspect ratios. Choose sits on its own row
            // below the arrow/progress control band (progress strip bottom = 178 from screen bottom,
            // Choose top = 42 + 8 + 96 = 146 -> 32px clear gap).
            RectTransform bottomRt = bg.Find("BottomBar") as RectTransform;
            if (bottomRt != null)
            {
                bottomRt.anchorMin = new Vector2(0f, 0f);
                bottomRt.anchorMax = new Vector2(1f, 0f);
                bottomRt.pivot = new Vector2(0.5f, 0f);
                bottomRt.offsetMin = new Vector2(0f, BottomBarBottomOffset);
                bottomRt.offsetMax = new Vector2(0f, BottomBarBottomOffset + BottomBarHeight);
                bottomRt.localRotation = Quaternion.identity;
                bottomRt.localScale = Vector3.one;
                bottomRt.gameObject.SetActive(true);
                HorizontalLayoutGroup bottomLayout = bottomRt.GetComponent<HorizontalLayoutGroup>();
                if (bottomLayout != null)
                {
                    bottomLayout.padding = new RectOffset((int)BottomBarPaddingX, (int)BottomBarPaddingX,
                        (int)BottomBarPaddingY, (int)BottomBarPaddingY);
                    bottomLayout.spacing = 24f;
                    bottomLayout.childAlignment = TextAnchor.MiddleCenter;
                    bottomLayout.childControlWidth = true;
                    bottomLayout.childControlHeight = true;
                    bottomLayout.childForceExpandWidth = false;
                    bottomLayout.childForceExpandHeight = false;
                    bottomLayout.childScaleWidth = false;
                    bottomLayout.childScaleHeight = false;
                }
                RectTransform cancelRt = bottomRt.Find("CancelButton") as RectTransform;
                if (cancelRt != null)
                {
                    // Hidden in the redesigned selector (Back is the close control);
                    // the node and its LayoutElement are kept for layout validation.
                    cancelRt.gameObject.SetActive(false);
                    PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(203f, 70f))(cancelRt);
                    EnsureLayoutElement(cancelRt, 203f, 70f, 203f, 70f, 0f, 0f);
                    EnsureSimpleButtonImage(cancelRt, "ButtonSecondary", report);
                }
                RectTransform selectRt = bottomRt.Find("SelectButton") as RectTransform;
                if (selectRt != null)
                {
                    selectRt.gameObject.SetActive(true);
                    PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(220f, 96f))(selectRt);
                    EnsureLayoutElement(selectRt, 220f, 96f, 220f, 96f, 0f, 0f);
                    EnsureSimpleButtonImage(selectRt, "ButtonPrimary", report);
                }
            }

            // Overlays stay hidden inside the asset; the carousel position strip under
            // the card row is hidden in the prefab until runtime focuses a card.
            string[] overlays = { "OverlayLoading", "OverlayEmpty", "OverlayError", "OverlaySuccess", "OverlayDetails" };
            for (int i = 0; i < overlays.Length; i++)
            {
                Transform overlay = bg.Find(overlays[i]);
                if (overlay != null) overlay.gameObject.SetActive(false);
            }
            RectTransform progressRt = bg.Find("Content/DownloadProgress") as RectTransform;
            if (progressRt != null)
            {
                // Content stretches over the full BG, so the arrow-band center line is a fixed
                // distance from the Content bottom (ScrollRect bottom offset + arrow center).
                BottomProgressSpec()(progressRt);
                progressRt.anchoredPosition = new Vector2(0f, CarouselProgressCenterY);
                progressRt.gameObject.SetActive(false);
            }
            RectTransform legacyProgressRt = bg.Find("OverlayLoading/DownloadProgress") as RectTransform;
            if (legacyProgressRt != null)
                legacyProgressRt.gameObject.SetActive(false);
        }

        //* TitlePill must render under Content/overlays; an older repair appended it as the
        //* last child of BG (above every overlay). Keep it directly after the Header band.
        static void BgSortTitlePill(Transform bg, Transform header)
        {
            if (bg == null) return;
            Transform title = bg.Find("TitlePill");
            if (title == null) return;
            int targetIndex = header != null ? header.GetSiblingIndex() + 1 : 0;
            targetIndex = Mathf.Clamp(targetIndex, 0, bg.childCount - 1);
            if (title.GetSiblingIndex() != targetIndex)
                title.SetSiblingIndex(targetIndex);
        }

        //* Button pills use Simple images (no 9-slice borders) so the pill keeps its natural
        //* aspect and does not get stretched or distorted by borders.
        static void EnsureSimpleButtonImage(RectTransform rect, string spriteName, BuildReport report)
        {
            if (rect == null) return;
            Image image = rect.GetComponent<Image>();
            if (image == null) return;
            ApplySprite(image, spriteName, Image.Type.Simple, true, Color.white);
        }

        static void RemoveStrayChild(Transform parent, string name, BuildReport report)
        {
            Transform child = parent != null ? parent.Find(name) : null;
            if (child == null) return;
            string path = NodePath(child);
            UnityEngine.Object.DestroyImmediate(child.gameObject);
            report?.AddRemoved(path + " (stray header button)");
        }

        static void SetChildActive(Transform parent, string name, bool active)
        {
            Transform child = parent != null ? parent.Find(name) : null;
            if (child == null) return;
            if (child.gameObject.activeSelf != active)
                child.gameObject.SetActive(active);
        }

        [MenuItem("Tools/Meta/Avatar/Wire Choose Button", false, 22)]
        public static void WireChooseButtonPersistentListener()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] Disabled in Play Mode.");
                return;
            }

            GameObject contents = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (contents == null)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] Could not load " + PrefabPath);
                return;
            }

            try
            {
                var report = new BuildReport();
                RemoveChooseButtonRelay(contents.transform, report);
                PrefabUtility.SaveAsPrefabAsset(contents, PrefabPath);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
                Debug.Log("[MetaAvatarSelectorMobileBuilder] Removed the legacy Choose relay from " + PrefabPath +
                          "; MetaAvatarSelectorUI binds the visible button at runtime.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        static void RemoveChooseButtonRelay(Transform root, BuildReport report)
        {
            Button button = FindButtonInActiveBranch(root, "SelectButton");
            if (button == null)
            {
                Debug.LogError("[MetaAvatarSelectorMobileBuilder] No active SelectButton exists in the selector prefab.");
                return;
            }

            MetaAvatarSelectorChooseButton relay = button.GetComponent<MetaAvatarSelectorChooseButton>();
            bool changed = false;
            for (int i = button.onClick.GetPersistentEventCount() - 1; i >= 0; i--)
            {
                if (relay != null && button.onClick.GetPersistentTarget(i) == relay)
                {
                    UnityEventTools.RemovePersistentListener(button.onClick, i);
                    changed = true;
                }
            }

            if (relay != null)
            {
                UnityEngine.Object.DestroyImmediate(relay, true);
                changed = true;
            }

            if (changed)
            {
                EditorUtility.SetDirty(button);
                report?.AddNote(NodePath(button.transform) + " (legacy Choose relay removed)");
            }
        }

        static Button FindButtonInActiveBranch(Transform root, string name)
        {
            if (root == null) return null;
            foreach (Transform child in root)
            {
                if (!child.gameObject.activeSelf) continue;
                if (child.name == name)
                {
                    Button button = child.GetComponent<Button>();
                    if (button != null) return button;
                }

                Button nested = FindButtonInActiveBranch(child, name);
                if (nested != null) return nested;
            }
            return null;
        }

        static void ConfigureSelectorRoot(GameObject root, BuildReport report)
        {
            Canvas canvas = root.GetComponent<Canvas>();
            if (canvas == null)
            {
                canvas = root.AddComponent<Canvas>();
                report.AddCreated(NodePath(root.transform) + " (Canvas)");
            }
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;

            CanvasScaler scaler = root.GetComponent<CanvasScaler>();
            if (scaler == null)
            {
                scaler = root.AddComponent<CanvasScaler>();
                report.AddCreated(NodePath(root.transform) + " (CanvasScaler)");
            }
            // Landscape 1920x1080 reference: matches the supplied selector mockups, the
            // project's LandscapeLeft orientation and the 1920x1080 WebGL/other scenes.
            scaler.Setup(1920f, 1080f);

            if (root.GetComponent<GraphicRaycaster>() == null)
            {
                root.AddComponent<GraphicRaycaster>();
                report.AddCreated(NodePath(root.transform) + " (GraphicRaycaster)");
            }

            SafeAreaAdjuster safe = root.GetComponent<SafeAreaAdjuster>();
            if (safe == null)
            {
                safe = root.AddComponent<SafeAreaAdjuster>();
                report.AddCreated(NodePath(root.transform) + " (SafeAreaAdjuster)");
            }
            safe.ApplyLeft = true;
            safe.ApplyRight = true;
            safe.ApplyTop = true;
            safe.ApplyBottom = true;

            var rootRt = root.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
        }

        //* Target header: back circle, MetaRang logo pill, settings circle, profile circle.
        //* Every label that existed before is removed or hidden so no text can stack on the
        //* artwork (the logo pill already contains the MetaRang wordmark).
        static void EnsureHeader(RectTransform bg, BuildReport report)
        {
            var header = EnsureChild(bg, "Header", TopBandSpec(140f), report);
            if (header == null) return;
            Image headerImage = EnsureImage(header, C_CLEAR, report);
            headerImage.color = C_CLEAR;
            headerImage.raycastTarget = false;

            EnsureIconButton(header, "BackButton", "BackArrow", false,
                new Vector2(40f, 0f), 84f, 24f, report);
            EnsureHeaderLogo(header, report);
            EnsureIconButton(header, "SettingsButton", "Gear", true,
                new Vector2(-140f, 0f), 76f, 22f, report);
            EnsureIconButton(header, "CloseButton", "Profile", true,
                new Vector2(-40f, 0f), 84f, 26f, report);
            RectTransform closeRect = header.Find("CloseButton") as RectTransform;
            if (closeRect != null)
                EnsureProfileThumb(closeRect, report);

            // Legacy center title of the old design: hidden and cleared (not bound at runtime).
            Transform oldTitle = header.Find("HeaderText");
            if (oldTitle != null)
            {
                ClearTextComponents(oldTitle);
                if (oldTitle.gameObject.activeSelf) oldTitle.gameObject.SetActive(false);
            }
        }

        static void EnsureHeaderLogo(RectTransform header, BuildReport report)
        {
            var logo = EnsureChild(header, "HeaderLogo",
                PointSpec(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(140f, 0f), new Vector2(224f, 77f)), report);
            if (logo == null) return;
            Image image = EnsureImage(logo, C_CLEAR, report);
            ApplySprite(image, "LogoPill", Image.Type.Simple, true, Color.white);
            image.raycastTarget = false;
        }

        //* Circular icon button: the button Image draws the translucent circular plate
        //* (big button.png) and its "Label" child is converted into the white icon Image.
        static void EnsureIconButton(RectTransform parent, string name, string iconSprite, bool rightSide,
            Vector2 pos, float size, float iconInset, BuildReport report)
        {
            Vector2 anchor = rightSide ? new Vector2(1f, 0.5f) : new Vector2(0f, 0.5f);
            Vector2 pivot = anchor;
            var rect = EnsureChild(parent, name, PointSpec(anchor, pivot, pos, new Vector2(size, size)), report);
            if (rect == null) return;

            Image plate = EnsureImage(rect, C_CARD, report);
            ApplySprite(plate, "CircleButton", Image.Type.Simple, true, Color.white);
            plate.raycastTarget = true;

            Button button = EnsureButton(rect, C_CARD, report);
            button.targetGraphic = plate;

            RectTransform iconRect = rect.Find("Label") as RectTransform;
            if (iconRect == null)
                iconRect = EnsureChild(rect, "Icon", StretchSpec(Vector2.zero, Vector2.zero), report);
            if (iconRect == null) return;

            ClearTextComponents(iconRect);
            iconRect.anchorMin = Vector2.zero;
            iconRect.anchorMax = Vector2.one;
            iconRect.pivot = new Vector2(0.5f, 0.5f);
            iconRect.offsetMin = new Vector2(iconInset, iconInset);
            iconRect.offsetMax = new Vector2(-iconInset, -iconInset);
            iconRect.localRotation = Quaternion.identity;
            iconRect.localScale = Vector3.one;

            Image icon = EnsureImage(iconRect, C_CLEAR, report);
            ApplySprite(icon, iconSprite, Image.Type.Simple, true, Color.white);
            icon.raycastTarget = false;
        }

        //* Center "Choose Your Avatar" pill: artwork only, no TMP text is layered on it.
        static void EnsureTitlePill(RectTransform bg, BuildReport report)
        {
            var title = EnsureChild(bg, "TitlePill",
                PointSpec(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -142f), new Vector2(620f, 98f)), report);
            if (title == null) return;
            Image image = EnsureImage(title, C_CLEAR, report);
            ApplySprite(image, "TitlePill", Image.Type.Simple, true, Color.white);
            image.raycastTarget = false;
        }

        static Action<RectTransform> BottomBarLandscapeSpec() => rt =>
        {
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.offsetMin = new Vector2(0f, BottomBarBottomOffset);
            rt.offsetMax = new Vector2(0f, BottomBarBottomOffset + BottomBarHeight);
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
        };

        static Action<RectTransform> TopBandAtSpec(float topOffset, float height) => rt =>
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(0f, -(topOffset + height));
            rt.offsetMax = new Vector2(0f, -topOffset);
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
        };

        static void EnsureBottomBar(RectTransform bg, BuildReport report)
        {
            var bottom = EnsureChild(bg, "BottomBar", BottomBarLandscapeSpec(), report);
            if (bottom == null) return;
            Image bottomImage = EnsureImage(bottom, C_CLEAR, report);
            bottomImage.color = C_CLEAR;
            bottomImage.raycastTarget = false;

            //* Bottom buttons: centered row below the carousel control band; each pill keeps
            //* its own fixed artwork size (Cancel secondary / Choose primary) and never
            //* stretches into the other. 112 - 2*8 = 96 = the Choose pill height.
            var hlg = bottom.GetComponent<HorizontalLayoutGroup>();
            if (hlg == null)
            {
                hlg = bottom.gameObject.AddComponent<HorizontalLayoutGroup>();
                report.AddCreated(NodePath(bottom) + " (HorizontalLayoutGroup)");
            }
            hlg.padding = new RectOffset((int)BottomBarPaddingX, (int)BottomBarPaddingX,
                (int)BottomBarPaddingY, (int)BottomBarPaddingY);
            hlg.spacing = 24f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;
            hlg.childScaleWidth = false;
            hlg.childScaleHeight = false;

            Button cancel = EnsureArtButton(bottom, "CancelButton", "Cancel", 26, "ButtonSecondary",
                new Vector2(203f, 70f), new Vector2(203f, 70f), report);
            EnsureLayoutElement(cancel != null ? cancel.transform as RectTransform : null, 203f, 70f, 203f, 70f, 0f, 0f);
            // The mockup has no Cancel pill: closing is handled by the top-left Back
            // button. The node stays in the prefab (inactive) for layout/binding checks.
            if (cancel != null) cancel.gameObject.SetActive(false);

            Button select = EnsureArtButton(bottom, "SelectButton", "Choose", 28, "ButtonPrimary",
                new Vector2(220f, 96f), new Vector2(220f, 96f), report);
            EnsureLayoutElement(select != null ? select.transform as RectTransform : null, 220f, 96f, 220f, 96f, 0f, 0f);
        }

        //* Top-right profile circle doubles as the selected avatar thumbnail slot.
        //* The circular plate Image masks the child thumbnail; the Profile glyph ("Label")
        //* remains the fallback whenever no card thumbnail is available.
        static void EnsureProfileThumb(RectTransform closeRect, BuildReport report)
        {
            if (closeRect == null) return;

            Mask mask = closeRect.GetComponent<Mask>();
            if (mask == null)
            {
                mask = closeRect.gameObject.AddComponent<Mask>();
                report?.AddCreated(NodePath(closeRect) + " (Mask)");
            }
            mask.showMaskGraphic = true;

            RectTransform thumb = EnsureChild(closeRect, "ProfileThumb",
                StretchSpec(Vector2.zero, Vector2.zero), report);
            if (thumb == null) return;
            thumb.anchorMin = Vector2.zero;
            thumb.anchorMax = Vector2.one;
            thumb.pivot = new Vector2(0.5f, 0.5f);
            thumb.offsetMin = new Vector2(6f, 6f);
            thumb.offsetMax = new Vector2(-6f, -6f);
            thumb.localRotation = Quaternion.identity;
            thumb.localScale = Vector3.one;

            Image image = EnsureImage(thumb, Color.white, report);
            image.raycastTarget = false;
            image.preserveAspect = true;
            image.type = Image.Type.Simple;
            image.color = Color.white;
            image.enabled = true;
            thumb.gameObject.SetActive(false);
        }

        //* Slim carousel position strip centered on the arrow control band, under the
        //* card row and above the separate Choose row. It stays between PreviousButton
        //* and NextButton and reflects the focused card index (first card empty, last
        //* card full), never download/thumbnail loading progress.
        static Action<RectTransform> BottomProgressSpec() => rt =>
        {
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, CarouselProgressCenterY);
            rt.sizeDelta = new Vector2(CarouselProgressWidth, CarouselProgressHeight);
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
        };

        static void EnsureBottomProgress(RectTransform bg, BuildReport report)
        {
            if (bg == null) return;

            RectTransform content = bg.Find("Content") as RectTransform;
            RectTransform parent = content != null ? content : bg;

            // Repair in place: older prefabs kept DownloadProgress inside the blocking
            // OverlayLoading card. Move that exact Slider out under Content so existing
            // component references survive the redesign.
            RectTransform track = bg.Find("OverlayLoading/DownloadProgress") as RectTransform;
            if (track != null && track.parent != parent)
            {
                track.SetParent(parent, false);
                report?.AddNote(NodePath(track) + " (moved out of the blocking loading overlay)");
            }
            if (track == null)
                track = parent.Find("DownloadProgress") as RectTransform;
            if (track == null)
                track = EnsureChild(parent, "DownloadProgress", BottomProgressSpec(), report);
            if (track == null) return;

            BottomProgressSpec()(track);

            AvatarSelectorProgressArt.EnsureGenerated(true);
            Sprite trackSprite = AvatarSelectorProgressArt.LoadTrackSprite();
            Sprite fillSprite = AvatarSelectorProgressArt.LoadFillSprite();
            if (trackSprite == null || fillSprite == null)
                Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] Carousel position strip sprites are missing; run Repair again.");

            Image trackImage = EnsureImage(track, Color.white, report);
            trackImage.sprite = trackSprite;
            trackImage.type = Image.Type.Sliced;
            trackImage.pixelsPerUnitMultiplier = 1f;
            trackImage.preserveAspect = false;
            trackImage.color = Color.white;
            trackImage.raycastTarget = false;

            Slider slider = track.GetComponent<Slider>();
            if (slider == null)
            {
                slider = track.gameObject.AddComponent<Slider>();
                report?.AddCreated(NodePath(track) + " (Slider)");
            }
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.value = 0f;
            slider.wholeNumbers = false;
            slider.interactable = false;
            slider.transition = Selectable.Transition.None;
            slider.direction = Slider.Direction.LeftToRight;
            slider.fillRect = null;
            slider.handleRect = null;

            RectTransform fillArea = EnsureChild(track, "Fill Area",
                StretchSpec(new Vector2(1f, 1f), new Vector2(-1f, -1f)), report);
            if (fillArea == null) return;
            fillArea.anchorMin = Vector2.zero;
            fillArea.anchorMax = Vector2.one;
            fillArea.pivot = new Vector2(0.5f, 0.5f);
            fillArea.offsetMin = new Vector2(1f, 1f);
            fillArea.offsetMax = new Vector2(-1f, -1f);
            fillArea.localRotation = Quaternion.identity;
            fillArea.localScale = Vector3.one;

            RectTransform fill = EnsureChild(fillArea, "Fill",
                StretchSpec(Vector2.zero, Vector2.zero), report);
            if (fill == null) return;
            fill.anchorMin = new Vector2(0f, 0f);
            fill.anchorMax = new Vector2(0f, 1f);
            fill.pivot = new Vector2(0f, 0.5f);
            fill.anchoredPosition = Vector2.zero;
            fill.sizeDelta = Vector2.zero;
            fill.localRotation = Quaternion.identity;
            fill.localScale = Vector3.one;

            Image fillImage = EnsureImage(fill, Color.white, report);
            fillImage.sprite = fillSprite;
            fillImage.type = Image.Type.Sliced;
            fillImage.pixelsPerUnitMultiplier = 1f;
            fillImage.preserveAspect = false;
            fillImage.color = Color.white;
            fillImage.raycastTarget = false;

            slider.fillRect = fill;
            slider.targetGraphic = trackImage;

            track.gameObject.SetActive(false);
        }

        //* Pill button backed by one of the supplied button artwork sprites, with one clean
        //* single-language TMP label. The Image is the raycast target and the button graphic.
        static Button EnsureArtButton(RectTransform parent, string name, string label, int fontSize, string spriteName,
            Vector2 size, Vector2 preferredSize, BuildReport report)
        {
            var rect = EnsureChild(parent, name, PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, size), report);
            if (rect == null) return null;
            Image image = EnsureImage(rect, C_CLEAR, report);
            ApplySprite(image, spriteName, Image.Type.Simple, true, Color.white);
            image.raycastTarget = true;
            Button button = EnsureButton(rect, C_CLEAR, report);
            button.targetGraphic = image;

            var labelRect = EnsureChild(rect, "Label", StretchSpec(Vector2.zero, Vector2.zero), report);
            if (labelRect != null)
            {
                labelRect.offsetMin = new Vector2(20f, 6f);
                labelRect.offsetMax = new Vector2(-20f, -6f);
                EnsureText(labelRect, label, fontSize, TextAnchor.MiddleCenter, C_TEXT, MetaSelectorTextKind.Latin, report);
            }
            return button;
        }

        // ---------------------------------------------------------------- horizontal avatar carousel

        //* ScrollRect (horizontal only) > Viewport (RectMask2D) > Grid (horizontal content).
        static void EnsureScrollList(RectTransform bg, BuildReport report)
        {
            var contentArea = EnsureChild(bg, "Content",
                StretchSpec(Vector2.zero, Vector2.zero), report);
            if (contentArea == null) return;

            var status = EnsureChild(contentArea, "StatusText", TopBandAtSpec(246f, 34f), report);
            if (status != null)
                EnsureText(status, "در حال بارگذاری...", 20, TextAnchor.MiddleCenter, C_TEXT_MUTED, MetaSelectorTextKind.Rtl, report);

            var scrollRt = EnsureChild(contentArea, ScrollViewName,
                StretchSpec(new Vector2(0f, CarouselBottomOffset), new Vector2(0f, -280f)), report);
            if (scrollRt == null) return;

            ScrollRect scroll = scrollRt.GetComponent<ScrollRect>();
            if (scroll == null)
            {
                scroll = scrollRt.gameObject.AddComponent<ScrollRect>();
                report.AddCreated(NodePath(scrollRt) + " (ScrollRect)");
            }

            scroll.vertical = false;
            scroll.horizontal = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = true;
            scroll.decelerationRate = 0.135f;
            scroll.scrollSensitivity = 60f;

            // Carousel arrows: circular plates with white chevron icons, direct children of
            // the ScrollRect (the runtime binding and tests rely on that parent) on the
            // bottom control band.
            EnsureIconButton(scrollRt, "PreviousButton", "ArrowLeft", false,
                new Vector2(84f, 0f), CarouselArrowSize, 28f, report);
            EnsureIconButton(scrollRt, "NextButton", "ArrowRight", true,
                new Vector2(-84f, 0f), CarouselArrowSize, 28f, report);
            RectTransform prevRect = scrollRt.Find("PreviousButton") as RectTransform;
            if (prevRect != null)
            {
                prevRect.anchorMin = Vector2.zero;
                prevRect.anchorMax = Vector2.zero;
                prevRect.pivot = Vector2.zero;
                prevRect.anchoredPosition = new Vector2(84f, CarouselArrowBottomY);
                prevRect.sizeDelta = new Vector2(CarouselArrowSize, CarouselArrowSize);
            }
            RectTransform nextRect = scrollRt.Find("NextButton") as RectTransform;
            if (nextRect != null)
            {
                nextRect.anchorMin = new Vector2(1f, 0f);
                nextRect.anchorMax = new Vector2(1f, 0f);
                nextRect.pivot = new Vector2(1f, 0f);
                nextRect.anchoredPosition = new Vector2(-84f, CarouselArrowBottomY);
                nextRect.sizeDelta = new Vector2(CarouselArrowSize, CarouselArrowSize);
            }

            var viewport = EnsureChild(scrollRt, "Viewport",
                StretchSpec(new Vector2(245f, CarouselViewportBottomInset), new Vector2(-245f, 0f)), report);
            if (viewport == null) return;
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.pivot = new Vector2(0.5f, 0.5f);
            viewport.offsetMin = new Vector2(245f, CarouselViewportBottomInset);
            viewport.offsetMax = new Vector2(-245f, 0f);
            var viewportImage = EnsureImage(viewport, C_CLEAR, report);
            viewportImage.raycastTarget = true;
            RectMask2D rectMask = viewport.GetComponent<RectMask2D>();
            if (rectMask == null)
            {
                rectMask = viewport.gameObject.AddComponent<RectMask2D>();
                report.AddCreated(NodePath(viewport) + " (RectMask2D)");
            }
            Mask mask = viewport.GetComponent<Mask>();
            if (mask != null)
            {
                UnityEngine.Object.DestroyImmediate(mask);
                report.AddRemoved(NodePath(viewport) + " (Mask)");
            }

            Transform oldContent = viewport.Find("Content");
            RectTransform grid = oldContent != null
                ? oldContent.Find(CardContainerName) as RectTransform
                : null;
            if (grid == null)
                grid = EnsureChild(viewport, CardContainerName, null, report);
            if (grid != null && grid.parent != viewport)
                grid.SetParent(viewport, false);
            if (oldContent != null && oldContent.childCount == 0)
            {
                UnityEngine.Object.DestroyImmediate(oldContent.gameObject);
                report.AddRemoved(NodePath(viewport) + "/Content (obsolete wrapper)");
            }
            ConfigureHorizontalCardContainer(grid, report);

            scroll.viewport = viewport;
            scroll.content = grid;
        }

        //* Configures a horizontally laid out, width-sized content strip.
        static void ConfigureHorizontalCardContainer(RectTransform grid, BuildReport report)
        {
            if (grid == null) return;
            string path = NodePath(grid);

            foreach (LayoutGroup oldLayout in grid.GetComponents<LayoutGroup>())
            {
                if (oldLayout != null && !(oldLayout is HorizontalLayoutGroup))
                {
                    UnityEngine.Object.DestroyImmediate(oldLayout);
                    report.AddRemoved(path + " (" + oldLayout.GetType().Name + ")");
                }
            }

            HorizontalLayoutGroup horizontal = grid.GetComponent<HorizontalLayoutGroup>();
            if (horizontal == null)
            {
                horizontal = grid.gameObject.AddComponent<HorizontalLayoutGroup>();
                report.AddCreated(path + " (HorizontalLayoutGroup)");
            }
            horizontal.spacing = 28f;
            horizontal.padding = new RectOffset(20, 20, 0, 0);
            horizontal.childAlignment = TextAnchor.MiddleCenter;
            horizontal.childControlWidth = true;
            horizontal.childControlHeight = true;
            horizontal.childForceExpandWidth = false;
            horizontal.childForceExpandHeight = false;
            horizontal.childScaleWidth = false;
            horizontal.childScaleHeight = false;

            var fitter = grid.GetComponent<ContentSizeFitter>();
            if (fitter == null)
            {
                fitter = grid.gameObject.AddComponent<ContentSizeFitter>();
                report.AddCreated(path + " (ContentSizeFitter)");
            }
            fitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;

            grid.anchorMin = new Vector2(0f, 0.5f);
            grid.anchorMax = new Vector2(0f, 0.5f);
            grid.pivot = new Vector2(0f, 0.5f);
            grid.anchoredPosition = Vector2.zero;
        }

        //* The passthrough node between Viewport and the card container keeps any unknown children.
        //* Its (now conflicting) layout components are removed only when it is empty besides the
        //* card container; otherwise they are preserved and the situation is reported.
        static void StripPassthroughLayout(RectTransform passthrough, BuildReport report)
        {
            if (passthrough == null) return;
            string path = NodePath(passthrough);

            bool onlyCardContainer = true;
            foreach (Transform child in passthrough)
            {
                if (!string.Equals(child.name, CardContainerName, StringComparison.Ordinal))
                {
                    onlyCardContainer = false;
                    break;
                }
            }

            if (!onlyCardContainer)
            {
                report.AddNote("'" + path + "' contains children other than '" + CardContainerName +
                               "'; its existing layout components were preserved untouched.");
                return;
            }

            StripIfPresent<ContentSizeFitter>(passthrough, path + " (ContentSizeFitter)", report);
            StripIfPresent<VerticalLayoutGroup>(passthrough, path + " (VerticalLayoutGroup)", report);
            StripIfPresent<HorizontalLayoutGroup>(passthrough, path + " (HorizontalLayoutGroup)", report);
            StripIfPresent<GridLayoutGroup>(passthrough, path + " (GridLayoutGroup)", report);
        }

        static void StripIfPresent<T>(RectTransform target, string description, BuildReport report) where T : Component
        {
            var component = target.GetComponent<T>();
            if (component == null) return;
            UnityEngine.Object.DestroyImmediate(component);
            report.AddRemoved(description);
        }

        // ---------------------------------------------------------------- overlays

        static void EnsureOverlay(RectTransform bg, string name, string title, string message, string buttonLabel, bool showProgress, BuildReport report)
        {
            var overlay = EnsureChild(bg, name, StretchSpec(Vector2.zero, Vector2.zero), report);
            if (overlay == null) return;
            var overlayImage = EnsureImage(overlay, C_BG, report);
            overlayImage.raycastTarget = true; // blocks clicks to the list behind while visible

            var card = EnsureChild(overlay, "Card",
                PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(660f, 360f)), report);
            EnsureImage(card, C_SURFACE, report);

            // Title band: 56..116 below the card top (card height 360 -> corner offsets below).
            var titleRect = EnsureChild(card, "TitleText",
                StretchSpec(new Vector2(48f, 244f), new Vector2(-48f, -56f)), report);
            EnsureText(titleRect, title, 30, TextAnchor.MiddleCenter, C_TEXT, MetaSelectorTextKind.Rtl, report);

            if (message != null)
            {
                // Middle band: 120 from bottom .. 122 from top.
                var messageRect = EnsureChild(card, "MessageText",
                    StretchSpec(new Vector2(48f, 120f), new Vector2(-48f, -122f)), report);
                EnsureText(messageRect, message, 20, TextAnchor.MiddleCenter, C_TEXT_MUTED, MetaSelectorTextKind.Rtl, report);
            }

            if (buttonLabel != null)
            {
                EnsureButtonAt(card, "RetryButton", buttonLabel, 22,
                    new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 30f), new Vector2(260f, 60f), C_PRIMARY, MetaSelectorTextKind.Rtl, report);
            }

            if (showProgress) EnsureProgressSlider(overlay, report);

            // Structural: overlays are hidden inside the asset; MetaAvatarSelectorUI.SetState controls them.
            overlay.gameObject.SetActive(false);
        }

        static void EnsureProgressSlider(RectTransform overlay, BuildReport report)
        {
            var track = EnsureChild(overlay, "DownloadProgress",
                PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -120f), new Vector2(520f, 18f)), report);
            if (track == null) return;
            var trackImage = EnsureImage(track, C_BORDER, report);

            Slider slider = track.GetComponent<Slider>();
            if (slider == null)
            {
                slider = track.gameObject.AddComponent<Slider>();
                report.AddCreated(NodePath(track) + " (Slider)");
            }
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.value = 0f;
            slider.interactable = false;
            slider.transition = Selectable.Transition.None;
            slider.direction = Slider.Direction.LeftToRight;

            var fillArea = EnsureChild(track, "Fill Area", StretchSpec(new Vector2(2f, 2f), new Vector2(-2f, -2f)), report);
            var fill = EnsureChild(fillArea, "Fill",
                PointSpec(new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(10f, 0f)), report);
            EnsureImage(fill, C_PRIMARY, report);

            slider.fillRect = fill;
            if (slider.targetGraphic == null) slider.targetGraphic = trackImage;
        }

        static void EnsureDetailsOverlay(RectTransform bg, BuildReport report)
        {
            var overlay = EnsureChild(bg, "OverlayDetails", StretchSpec(Vector2.zero, Vector2.zero), report);
            if (overlay == null) return;
            var overlayImage = EnsureImage(overlay, C_BACKDROP, report);
            overlayImage.raycastTarget = true;

            var card = EnsureChild(overlay, "DetailCard",
                PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(940f, 1560f)), report);
            if (card == null) return;
            EnsureImage(card, C_SURFACE, report);

            var image = EnsureChild(card, "DetailImage",
                PointSpec(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -28f), new Vector2(700f, 600f)), report);
            if (image != null)
            {
                var imageComponent = EnsureImage(image, C_CLEAR, report);
                imageComponent.preserveAspect = true;
            }

            // Text bands (corner distances on the 940x1560 card):
            // name 640..700 below top, id 712..760, description 772..1172, version 1196..1250, download info 1268..1324.
            EnsureTextBand(card, "DetailName", 640, 700, 32, TextAnchor.MiddleCenter, C_TEXT, MetaSelectorTextKind.Rtl, report, "نام آواتار");
            EnsureTextBand(card, "DetailId", 712, 760, 20, TextAnchor.UpperLeft, C_TEXT_MUTED, MetaSelectorTextKind.Latin, report);
            EnsureTextBand(card, "DetailDescription", 772, 1172, 20, TextAnchor.UpperLeft, C_TEXT_MUTED, MetaSelectorTextKind.Rtl, report, "توضیحات آواتار");
            EnsureTextBand(card, "DetailVersion", 1196, 1250, 18, TextAnchor.MiddleLeft, C_TEXT_MUTED, MetaSelectorTextKind.Latin, report);
            EnsureTextBand(card, "DetailDownloadInfo", 1268, 1324, 18, TextAnchor.MiddleLeft, C_TEXT_MUTED, MetaSelectorTextKind.Latin, report);

            EnsureButtonAt(card, "DetailBackButton", "بازگشت", 22,
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(56f, 44f), new Vector2(280f, 80f), C_CARD, MetaSelectorTextKind.Rtl, report);
            EnsureButtonAt(card, "DetailSelectButton", "انتخاب", 22,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-56f, 44f), new Vector2(320f, 80f), C_PRIMARY, MetaSelectorTextKind.Rtl, report);

            overlay.gameObject.SetActive(false);
        }

        static void EnsureTextBand(RectTransform card, string name, float topDistanceA, float topDistanceB,
            int fontSize, TextAnchor align, Color color, MetaSelectorTextKind kind, BuildReport report,
            string defaultText = null)
        {
            if (card == null) return;
            float cardHeight = card.rect.height;
            float sideMargin = 80f;
            var band = EnsureChild(card, name,
                StretchSpec(new Vector2(sideMargin, cardHeight - topDistanceB), new Vector2(-sideMargin, -topDistanceA)), report);
            if (band != null)
                EnsureText(band, defaultText ?? string.Empty, fontSize, align, color, kind, report);
        }

        // ---------------------------------------------------------------- widgets

        static Button EnsureButtonAt(RectTransform parent, string name, string label, int fontSize,
            Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size, Color bg, MetaSelectorTextKind kind, BuildReport report)
        {
            var rect = EnsureChild(parent, name, PointSpec(anchor, pivot, pos, size), report);
            EnsureButton(rect, bg, report);

            var labelRect = EnsureChild(rect, "Label", StretchSpec(Vector2.zero, Vector2.zero), report);
            EnsureText(labelRect, label, fontSize, TextAnchor.MiddleCenter, C_TEXT, kind, report);
            return rect != null ? rect.GetComponent<Button>() : null;
        }

        //* Reserves layout slots for the two bottom buttons: flexible widths so they share the bar
        //* proportionally at every resolution, fixed 76 height, min width 0 (never overlaps).
        static LayoutElement EnsureLayoutElement(RectTransform rect, float minWidth, float minHeight,
            float preferredWidth, float preferredHeight, float flexibleWidth, float flexibleHeight)
        {
            if (rect == null) return null;
            var element = rect.GetComponent<LayoutElement>();
            if (element == null)
                element = rect.gameObject.AddComponent<LayoutElement>();
            element.minWidth = minWidth;
            element.minHeight = minHeight;
            element.preferredWidth = preferredWidth;
            element.preferredHeight = preferredHeight;
            element.flexibleWidth = flexibleWidth;
            element.flexibleHeight = flexibleHeight;
            element.layoutPriority = 1;
            return element;
        }

        static Image EnsureImage(RectTransform rect, Color colorWhenCreated, BuildReport report)
        {
            if (rect == null) return null;
            Image image = rect.GetComponent<Image>();
            if (image == null)
            {
                image = rect.gameObject.AddComponent<Image>();
                image.color = colorWhenCreated;
                report.AddCreated(NodePath(rect) + " (Image)");
            }
            return image;
        }

        //* Assigns one of the supplied Avatar Select sprites to a UI Image. "MobileBackground"
        //* is the full-screen backdrop directly from the Mobile folder; every other name is a
        //* derived crop from AvatarSelectArtSlices (the source sheets have transparent padding
        //* that UGUI cannot crop at runtime).
        static void ApplySprite(Image image, string spriteName, Image.Type type, bool preserveAspect, Color tint)
        {
            if (image == null) return;
            Sprite sprite = spriteName == "MobileBackground"
                ? AssetDatabase.LoadAssetAtPath<Sprite>(
                    "Assets/Resources/Textures/Avatar Select/Mobile/mobile background.jpg")
                : AvatarSelectArtSlices.Load(spriteName);

            image.type = type;
            image.preserveAspect = preserveAspect;
            if (sprite == null)
            {
                Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] Selector sprite '" + spriteName + "' is missing.");
                image.color = new Color(0.12f, 0.13f, 0.17f, 0.92f);
                return;
            }

            image.sprite = sprite;
            image.color = tint;
        }

        static void RemoveChild(RectTransform parent, string name, BuildReport report)
        {
            if (parent == null) return;
            Transform child = parent.Find(name);
            if (child == null) return;
            string path = NodePath(child);
            UnityEngine.Object.DestroyImmediate(child.gameObject);
            report?.AddRemoved(path + " (replaced by the redesigned hierarchy)");
        }

        //* Removes TMP/legacy Text components from a node that is being reused as an icon.
        static void ClearTextComponents(Transform target)
        {
            if (target == null) return;
            var rtl = target.GetComponent<RTLTextMeshPro>();
            if (rtl != null) UnityEngine.Object.DestroyImmediate(rtl);
            var tmp = target.GetComponent<TextMeshProUGUI>();
            if (tmp != null) UnityEngine.Object.DestroyImmediate(tmp);
            var legacy = target.GetComponent<Text>();
            if (legacy != null) UnityEngine.Object.DestroyImmediate(legacy);
        }

        //* Text creation/conversion. Legacy UGUI Text cannot shape Arabic script (isolated forms,
        //* no RTL ordering), so every label is a TMP component: Persian/mixed -> RTLTextMeshPro with
        //* the Digi Lalezar Plus SDF font (Farsi + ForceFix), English/IDs -> TextMeshProUGUI with the
        //* LiberationSans SDF font (never RTL-processed, so product IDs are not reordered).
        static TMP_Text EnsureText(RectTransform rect, string text, int fontSize, TextAnchor align, Color color,
            MetaSelectorTextKind kind, BuildReport report)
        {
            if (rect == null) return null;

            // A legacy Text component is replaced (its string is lost in the swap, so the caller's
            // text is always applied below). Existing TMP components are reconfigured in place.
            var legacy = rect.GetComponent<Text>();
            if (legacy != null)
            {
                UnityEngine.Object.DestroyImmediate(legacy);
                report.AddRemoved(NodePath(rect) + " (legacy Text)");
            }

            if (kind == MetaSelectorTextKind.Rtl)
            {
                // Never leave a second text component on the same rect: two renderers would
                // draw two overlapping strings on one control.
                var conflictingPlain = rect.GetComponent<TextMeshProUGUI>();
                if (conflictingPlain != null)
                    UnityEngine.Object.DestroyImmediate(conflictingPlain);

                var rtl = rect.GetComponent<RTLTextMeshPro>();
                if (rtl == null)
                {
                    rtl = rect.gameObject.AddComponent<RTLTextMeshPro>();
                    report.AddCreated(NodePath(rect) + " (RTLTextMeshPro)");
                }
                TMP_FontAsset persian = PersianFont();
                if (rtl.font == null && persian != null) rtl.font = persian;
                rtl.fontSize = fontSize;
                rtl.alignment = MapAlignment(align);
                rtl.color = color;
                rtl.raycastTarget = false;
                rtl.Farsi = true;
                rtl.ForceFix = true;
                rtl.FixTags = true;
                rtl.PreserveNumbers = false;
                rtl.text = text ?? string.Empty;
                return rtl;
            }

            // The old bottom-bar labels were RTLTextMeshPro with mixed Persian/English text;
            // remove that component before adding the single-language Latin TMP label.
            var conflictingRtl = rect.GetComponent<RTLTextMeshPro>();
            if (conflictingRtl != null)
                UnityEngine.Object.DestroyImmediate(conflictingRtl);

            var tmp = rect.GetComponent<TextMeshProUGUI>();
            if (tmp == null)
            {
                tmp = rect.gameObject.AddComponent<TextMeshProUGUI>();
                report.AddCreated(NodePath(rect) + " (TextMeshProUGUI)");
            }
            TMP_FontAsset latin = LatinFont();
            if (tmp.font == null && latin != null) tmp.font = latin;
            tmp.fontSize = fontSize;
            tmp.alignment = MapAlignment(align);
            tmp.color = color;
            tmp.raycastTarget = false;
            tmp.text = text ?? string.Empty;
            return tmp;
        }

        static TextAlignmentOptions MapAlignment(TextAnchor anchor)
        {
            switch (anchor)
            {
                case TextAnchor.UpperLeft: return TextAlignmentOptions.TopLeft;
                case TextAnchor.UpperCenter: return TextAlignmentOptions.Top;
                case TextAnchor.UpperRight: return TextAlignmentOptions.TopRight;
                case TextAnchor.MiddleLeft: return TextAlignmentOptions.Left;
                case TextAnchor.MiddleCenter: return TextAlignmentOptions.Center;
                case TextAnchor.MiddleRight: return TextAlignmentOptions.Right;
                case TextAnchor.LowerLeft: return TextAlignmentOptions.BottomLeft;
                case TextAnchor.LowerCenter: return TextAlignmentOptions.Bottom;
                case TextAnchor.LowerRight: return TextAlignmentOptions.BottomRight;
                default: return TextAlignmentOptions.Center;
            }
        }

        static TMP_FontAsset persianFont;
        static TMP_FontAsset latinFont;

        //* Persian font: Digi Lalezar Plus Unity SDF — full Persian glyphs (including ZWNJ, Latin,
        //* digits) plus the Arabic presentation forms produced by RTLTMPro.
        static TMP_FontAsset PersianFont()
        {
            if (persianFont != null) return persianFont;
            persianFont = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Font/Digi Lalezar Plus Unity SDF.asset");
            if (persianFont == null)
                Debug.LogWarning("[MetaAvatarSelectorMobileBuilder] 'Assets/Font/Digi Lalezar Plus Unity SDF.asset' not found; RTL texts fall back to the TMP default font (no Persian glyphs).");
            return persianFont;
        }

        //* Latin font: LiberationSans SDF (TMP default) — clean English/ID rendering.
        static TMP_FontAsset LatinFont()
        {
            if (latinFont != null) return latinFont;
            latinFont = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset");
            if (latinFont == null) latinFont = TMP_Settings.defaultFontAsset;
            return latinFont;
        }

        static Button EnsureButton(RectTransform rect, Color bgWhenCreated, BuildReport report)
        {
            if (rect == null) return null;
            Button button = rect.GetComponent<Button>();
            bool created = false;
            if (button == null)
            {
                button = rect.gameObject.AddComponent<Button>();
                created = true;
                report.AddCreated(NodePath(rect) + " (Button)");
            }

            Image image = EnsureImage(rect, bgWhenCreated, report);
            image.raycastTarget = true;
            if (button.targetGraphic == null) button.targetGraphic = image;

            if (created)
            {
                var colors = button.colors;
                colors.normalColor = Color.white;
                colors.highlightedColor = new Color(0.75f, 0.62f, 1f);
                colors.pressedColor = new Color(0.6f, 0.47f, 1f);
                colors.selectedColor = Color.white;
                colors.disabledColor = new Color(1f, 1f, 1f, 0.4f);
                button.colors = colors;
            }
            return button;
        }

        // ---------------------------------------------------------------- ensure helpers

        //* Finds a direct child by name and returns it, or creates it and applies the rect spec.
        //* Existing children are never moved, renamed or restyled here.
        static RectTransform EnsureChild(RectTransform parent, string name, Action<RectTransform> configure, BuildReport report)
        {
            if (parent == null) return null;

            Transform found = parent.Find(name);
            if (found != null)
            {
                var existing = found.GetComponent<RectTransform>();
                if (existing == null)
                {
                    Debug.LogError("[MetaAvatarSelectorMobileBuilder] Child '" + name + "' under '" + NodePath(parent) +
                                   "' has no RectTransform and cannot be used as UI. It was left untouched.");
                    return null;
                }
                return existing;
            }

            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
            configure?.Invoke(rt);
            report.AddCreated(NodePath(rt));
            return rt;
        }

        // ---------------------------------------------------------------- rect specs

        /// <summary>Full-stretch RectTransform with corner offsets.</summary>
        static Action<RectTransform> StretchSpec(Vector2 offsetMin, Vector2 offsetMax) => rt =>
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
        };

        /// <summary>Point-anchored RectTransform (anchorMin == anchorMax = anchor).</summary>
        static Action<RectTransform> PointSpec(Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size) => rt =>
        {
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
        };

        /// <summary>Full-width band pinned to the top of the parent.</summary>
        static Action<RectTransform> TopBandSpec(float height) => rt =>
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(0f, -height);
            rt.offsetMax = Vector2.zero;
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
        };

        /// <summary>Full-width band pinned to the bottom of the parent.</summary>
        static Action<RectTransform> BottomBandSpec(float height) => rt =>
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = new Vector2(0f, height);
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
        };

        // ---------------------------------------------------------------- reporting

        sealed class BuildReport
        {
            public readonly List<string> Created = new List<string>();
            public readonly List<string> Removed = new List<string>();
            public readonly List<string> Notes = new List<string>();

            public void AddCreated(string what)
            {
                if (!string.IsNullOrEmpty(what)) Created.Add(what);
            }

            public void AddRemoved(string what)
            {
                if (!string.IsNullOrEmpty(what)) Removed.Add(what);
            }

            public void AddNote(string what)
            {
                if (!string.IsNullOrEmpty(what)) Notes.Add(what);
            }

            public string Summarize()
            {
                var sb = new StringBuilder();
                sb.AppendLine("created: " + Created.Count + " | removed: " + Removed.Count + " | notes: " + Notes.Count);
                foreach (string removed in Removed) sb.AppendLine("  - " + removed);
                foreach (string note in Notes) sb.AppendLine("  ! " + note);
                return sb.ToString();
            }
        }

        static string RuntimeIntegrationNote()
        {
            return "\nNOTE: MetaAvatarSelectorUI configures the carousel's responsive card dimensions and navigation at runtime; " +
                   "this prefab provides the matching horizontal content hierarchy, RectMask2D viewport, and Previous/Next controls.";
        }

        static string NodePath(Transform transform)
        {
            if (transform == null) return "<null>";
            var sb = new StringBuilder(transform.name);
            Transform current = transform;
            while (current.parent != null)
            {
                current = current.parent;
                sb.Insert(0, current.name + "/");
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- misc

        static void Setup(this CanvasScaler scaler, float x, float y)
        {
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(x, y);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            scaler.referencePixelsPerUnit = 100f;
        }

        static Font BuiltinFont()
        {
            // "Arial.ttf" was removed from Unity's built-in resources (2022.1+); Unity 6 ships "LegacyRuntime.ttf".
            Font font = null;
            try { font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch (Exception) { }
            if (font == null)
            {
                try { font = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch (Exception) { }
            }
            return font;
        }
    }
}
