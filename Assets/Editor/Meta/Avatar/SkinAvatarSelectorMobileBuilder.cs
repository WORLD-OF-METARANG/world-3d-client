using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using TMPro;
using RTLTMPro;

namespace Network_A.Avatar.Editor
{
    //* Builds and repairs the dedicated SkinAvatar selector panel prefab (portrait 1080x1920)
    //* deterministically via code so the UGUI hierarchy is always valid.
    //* Menus:
    //*   Tools ▸ Meta ▸ SkinAvatar ▸ Build SkinAvatar Selector Prefab   (creates the prefab only when missing)
    //*   Tools ▸ Meta ▸ SkinAvatar ▸ Repair Existing SkinAvatar Selector (reconfigures the existing prefab in place)
    //*
    //* Safety rules enforced by this builder:
    //*  - it writes only its own output Assets/Prefab/UI/SkinAvatar/SkinAvatarSelector_Mobile.prefab,
    //*  - it never calls AssetDatabase.DeleteAsset on the target prefab,
    //*  - Build never overwrites, deletes or recreates an existing prefab (it stops and points to Repair),
    //*  - Repair opens the prefab with PrefabUtility.LoadPrefabContents, reconfigures the existing
    //*    hierarchy, saves with PrefabUtility.SaveAsPrefabAsset and unloads the contents in finally,
    //*  - Repair never opens, modifies or saves any Scene,
    //*  - the protected legacy prefab Assets/Prefab/Grpc_Prefab/UI/AvatarSelect/AvatarSelectCanvas.prefab
    //*    and the STANDARD selector prefab Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab are
    //*    never read, modified, renamed or deleted.
    //*
    //* Runtime integration notes (verified against the actual Runtime sources):
    //*  - SkinAvatarSelectorUI is NOT part of this prefab — it is pre-placed in the Scene
    //*    (root GameObject 'Skin Avatar Selector UI') and instantiates this panel prefab.
    //*  - SkinAvatarSelectorUI.BindChildren resolves every reference by NAME (recursive Transform
    //*    lookup): "Grid", "ScrollRect", "StatusText", "SelectButton", "CancelButton", "CloseButton",
    //*    "BackButton", "RetryButton", "OverlayLoading"+"TitleText", "OverlayEmpty"/"OverlayError"/
    //*    "OverlaySuccess"+"MessageText", "PreviewThumb", "PreviewName", "PreviewBadge",
    //*    "DownloadProgress" (Slider). The card container is therefore named "Grid".
    //*  - Cards have no prefab: SkinAvatarCardController.Create builds them procedurally at
    //*    runtime. This prefab intentionally contains no baked card objects.
    //*  - The card container is a genuine 2-column GridLayoutGroup at the asset level.
    //*    Unlike MetaAvatarSelectorUI.ConfigureCarousel (vertical list), SkinAvatarSelectorUI.
    //*    ConfigureGrid keeps/imposes the 2-column grid, so the runtime behavior matches this asset.
    public static class SkinAvatarSelectorMobileBuilder
    {
        public const string PrefabPath = "Assets/Prefab/UI/SkinAvatar/SkinAvatarSelector_Mobile.prefab";

        // Protected prefabs. Never loaded, modified or deleted by this builder.
        const string LegacyProtectedPrefabPath = "Assets/Prefab/Grpc_Prefab/UI/AvatarSelect/AvatarSelectCanvas.prefab";
        const string StandardSelectorPrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";

        // Names bound by SkinAvatarSelectorUI.BindChildren at runtime (Transform lookup by name).
        const string RootName = "SkinAvatarSelector_Mobile";
        const string CardContainerName = "Grid";
        const string ScrollViewName = "ScrollRect";

        // Colors matching the standard selector mockup (dark surface, violet primary).
        static readonly Color C_BG = new Color(0.047f, 0.051f, 0.063f);
        static readonly Color C_SURFACE = new Color(0.094f, 0.102f, 0.129f);
        static readonly Color C_CARD = new Color(0.122f, 0.133f, 0.169f);
        static readonly Color C_PRIMARY = new Color(0.486f, 0.302f, 1f);
        static readonly Color C_TEXT = new Color(1f, 1f, 1f, 0.92f);
        static readonly Color C_TEXT_MUTED = new Color(1f, 1f, 1f, 0.55f);
        static readonly Color C_BORDER = new Color(0.2f, 0.251f, 0.337f);
        static readonly Color C_CLEAR = new Color(0f, 0f, 0f, 0f);
        static readonly Color C_BACKDROP = new Color(0.02f, 0.02f, 0.03f, 0.96f);

        [MenuItem("Tools/Meta/SkinAvatar/Build SkinAvatar Selector Prefab", false, 30)]
        public static GameObject Build()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[SkinAvatarSelectorMobileBuilder] Disabled in Play Mode to protect scene state.");
                return null;
            }

            // Build creates the prefab only if it does not exist. An existing prefab is never
            // deleted, overwritten or recreated; use Repair to reconfigure it in place.
            if (AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) != null)
            {
                const string message =
                    "'" + PrefabPath + "' already exists.\n" +
                    "Build never overwrites or deletes the existing prefab.\n" +
                    "Use 'Tools ▸ Meta ▸ SkinAvatar ▸ Repair Existing SkinAvatar Selector' to reconfigure it in place.";
                EditorUtility.DisplayDialog("Build SkinAvatar Selector", message, "OK");
                Debug.LogWarning("[SkinAvatarSelectorMobileBuilder] " + message.Replace("\n", " "));
                return null;
            }

            var report = new BuildReport();
            // Canvas auto-adds the RectTransform that EnsureHierarchy's guard requires
            // (a bare GameObject would make the guard bail and save an empty prefab).
            var root = new GameObject(RootName, typeof(Canvas));
            try
            {
                EnsureHierarchy(root, report);

                // Never save an empty prefab: a failed hierarchy build must be a loud failure.
                if (root.transform.childCount == 0)
                {
                    Debug.LogError("[SkinAvatarSelectorMobileBuilder] Hierarchy build produced no content; refusing to save " + PrefabPath);
                    return null;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(PrefabPath));
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                if (prefab == null)
                {
                    Debug.LogError("[SkinAvatarSelectorMobileBuilder] Failed to save " + PrefabPath);
                    return null;
                }

                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                Debug.Log("[SkinAvatarSelectorMobileBuilder] Built " + PrefabPath +
                          " (legacy " + LegacyProtectedPrefabPath + " and standard selector " +
                          StandardSelectorPrefabPath + " untouched)\n" + report.Summarize());
                return prefab;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        //* Repairs the existing prefab in place. Never opens, modifies or saves any Scene,
        //* never deletes GameObjects, never touches the protected prefabs.
        [MenuItem("Tools/Meta/SkinAvatar/Repair Existing SkinAvatar Selector", false, 33)]
        public static void Repair()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[SkinAvatarSelectorMobileBuilder] Disabled in Play Mode to protect scene state.");
                return;
            }

            if (AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) == null)
            {
                Debug.LogWarning("[SkinAvatarSelectorMobileBuilder] '" + PrefabPath + "' does not exist. " +
                                 "Run 'Tools ▸ Meta ▸ SkinAvatar ▸ Build SkinAvatar Selector Prefab' first.");
                return;
            }

            var report = new BuildReport();
            GameObject contents = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (contents == null)
            {
                Debug.LogError("[SkinAvatarSelectorMobileBuilder] Could not load prefab contents of " + PrefabPath);
                return;
            }

            try
            {
                EnsureHierarchy(contents, report);
                PrefabUtility.SaveAsPrefabAsset(contents, PrefabPath);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                Debug.Log("[SkinAvatarSelectorMobileBuilder] Repaired " + PrefabPath +
                          " in place (no Scene opened, modified or saved; protected prefabs untouched)\n" +
                          report.Summarize());
            }
            catch (Exception ex)
            {
                Debug.LogError("[SkinAvatarSelectorMobileBuilder] Repair failed: " + ex.Message + "\n" + ex.StackTrace);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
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
                Debug.LogError("[SkinAvatarSelectorMobileBuilder] Prefab root has no RectTransform; it is not a UGUI canvas prefab. Nothing was changed.");
                return;
            }

            ConfigureSelectorRoot(root, report);

            var bg = EnsureChild(rootRt, "BG", StretchSpec(Vector2.zero, Vector2.zero), report);
            if (bg == null) return;
            EnsureImage(bg, C_BG, report);

            EnsureHeader(bg, report);
            EnsurePreviewCard(bg, report);
            EnsureScrollGrid(bg, report);
            EnsureBottomBar(bg, report);

            EnsureOverlay(bg, "OverlayLoading", "در حال بارگذاری...", null, null, showProgress: true, report);
            EnsureOverlay(bg, "OverlayEmpty", "هیچ اسکینی یافت نشد.", "فهرست محصولات خالی است. بعداً دوباره تلاش کنید.", null, showProgress: false, report);
            EnsureOverlay(bg, "OverlayError", "خطا در بارگذاری", "اتصال یا توکن نامعتبر است. دوباره تلاش کنید.", "تلاش دوباره", showProgress: false, report);
            EnsureOverlay(bg, "OverlaySuccess", "اعمال شد", "اسکین انتخاب‌شده اعمال و همگام‌سازی شد.", null, showProgress: false, report);

            // Bake RTL shaping before save: the setter processes on assignment, but converted or
            // reconfigured components may keep a raw m_text (identical originalText short-circuits
            // the setter). UpdateText() is idempotent and shapes/reorders every Persian label.
            foreach (RTLTextMeshPro rtlText in root.GetComponentsInChildren<RTLTextMeshPro>(true))
                rtlText.UpdateText();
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
            canvas.sortingOrder = 110; // above the standard selector (100): separate panels never fight

            CanvasScaler scaler = root.GetComponent<CanvasScaler>();
            if (scaler == null)
            {
                scaler = root.AddComponent<CanvasScaler>();
                report.AddCreated(NodePath(root.transform) + " (CanvasScaler)");
            }
            // Mobile-first responsive design: 1080x1920 portrait reference (same as standard).
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 1920f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            scaler.referencePixelsPerUnit = 100f;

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

        static void EnsureHeader(RectTransform bg, BuildReport report)
        {
            var header = EnsureChild(bg, "Header", TopBandSpec(100f), report);
            EnsureImage(header, C_SURFACE, report);

            EnsureButtonAt(header, "BackButton", "<", 28,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(16f, 0f), new Vector2(84f, 64f), C_CARD, MetaSelectorTextKind.Latin, report);

            var headerText = EnsureChild(header, "HeaderText",
                PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(860f, 64f)), report);
            EnsureText(headerText, "انتخاب اسکین آواتار", 34, TextAnchor.MiddleCenter, C_TEXT, MetaSelectorTextKind.Rtl, report);

            EnsureButtonAt(header, "CloseButton", "×", 28,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-16f, 0f), new Vector2(84f, 64f), C_CARD, MetaSelectorTextKind.Latin, report);
        }

        static void EnsurePreviewCard(RectTransform bg, BuildReport report)
        {
            var preview = EnsureChild(bg, "PreviewCard",
                PointSpec(new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -124f), new Vector2(920f, 130f)), report);
            if (preview == null) return;
            EnsureImage(preview, C_CARD, report);

            var thumb = EnsureChild(preview, "PreviewThumb",
                PointSpec(new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(106f, 106f)), report);
            var thumbImage = EnsureImage(thumb, C_CLEAR, report);
            thumbImage.preserveAspect = true;

            var previewName = EnsureChild(preview, "PreviewName",
                PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(40f, 0f), new Vector2(600f, 60f)), report);
            EnsureText(previewName, "SkinAvatar", 26, TextAnchor.MiddleLeft, C_TEXT, MetaSelectorTextKind.Rtl, report);

            var badge = EnsureChild(preview, "PreviewBadge",
                PointSpec(new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-16f, 0f), new Vector2(150f, 40f)), report);
            if (badge != null)
            {
                EnsureText(badge, "Selected", 18, TextAnchor.MiddleRight, C_PRIMARY, MetaSelectorTextKind.Latin, report);
                // Structural: SkinAvatarSelectorUI.UpdatePreview/SetState control this flag at runtime.
                badge.gameObject.SetActive(false);
            }
        }

        static void EnsureBottomBar(RectTransform bg, BuildReport report)
        {
            var bottom = EnsureChild(bg, "BottomBar", BottomBandSpec(130f), report);
            EnsureImage(bottom, C_SURFACE, report);

            var hlg = bottom.GetComponent<HorizontalLayoutGroup>();
            if (hlg == null)
            {
                hlg = bottom.gameObject.AddComponent<HorizontalLayoutGroup>();
                report.AddCreated(NodePath(bottom) + " (HorizontalLayoutGroup)");
            }
            hlg.padding = new RectOffset(24, 24, 27, 27);
            hlg.spacing = 24f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;
            hlg.childScaleWidth = false;
            hlg.childScaleHeight = false;

            Button cancel = EnsureButtonAt(bottom, "CancelButton", "لغو / Cancel", 22,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(24f, 0f), new Vector2(400f, 76f), C_CARD, MetaSelectorTextKind.Rtl, report);
            EnsureLayoutElement(cancel != null ? cancel.transform as RectTransform : null, 0f, 76f, -1f, 76f, 1f, -1f);

            Button select = EnsureButtonAt(bottom, "SelectButton", "انتخاب / Select", 22,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(520f, 76f), C_PRIMARY, MetaSelectorTextKind.Rtl, report);
            EnsureLayoutElement(select != null ? select.transform as RectTransform : null, 0f, 76f, -1f, 76f, 1.5f, -1f);
        }

        // ---------------------------------------------------------------- 2-column skin grid

        //* Genuine 2-column SkinAvatar product grid:
        //*   ScrollRect (vertical only) > Viewport (Mask) > Content (passthrough) > Grid (GridLayoutGroup, 2 columns)
        //* The card container is named "Grid" because SkinAvatarSelectorUI.BindChildren resolves it by
        //* that exact name and ConfigureGrid keeps/imposes the 2-column GridLayoutGroup (it NEVER
        //* re-imposes a vertical list, unlike the standard selector). Cell size matches the reference
        //* width (1032 available): padding 16*2 + spacing 16 → cellX = 492, cellY = 640 (≈1.3 aspect).
        static void EnsureScrollGrid(RectTransform bg, BuildReport report)
        {
            var contentArea = EnsureChild(bg, "Content",
                StretchSpec(new Vector2(24f, 180f), new Vector2(-24f, -290f)), report);
            if (contentArea == null) return;

            var status = EnsureChild(contentArea, "StatusText", TopBandSpec(56f), report);
            if (status != null)
                EnsureText(status, "در حال بارگذاری...", 22, TextAnchor.MiddleCenter, C_TEXT_MUTED, MetaSelectorTextKind.Rtl, report);

            var scrollRt = EnsureChild(contentArea, ScrollViewName,
                StretchSpec(Vector2.zero, new Vector2(0f, -64f)), report);
            if (scrollRt == null) return;

            ScrollRect scroll = scrollRt.GetComponent<ScrollRect>();
            if (scroll == null)
            {
                scroll = scrollRt.gameObject.AddComponent<ScrollRect>();
                report.AddCreated(NodePath(scrollRt) + " (ScrollRect)");
            }

            scroll.vertical = true;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Elastic;
            scroll.inertia = true;
            scroll.decelerationRate = 0.135f;
            scroll.scrollSensitivity = 60f;

            var viewport = EnsureChild(scrollRt, "Viewport", StretchSpec(Vector2.zero, Vector2.zero), report);
            if (viewport == null) return;
            var viewportImage = EnsureImage(viewport, C_CLEAR, report);
            viewportImage.raycastTarget = true;
            Mask mask = viewport.GetComponent<Mask>();
            if (mask == null)
            {
                mask = viewport.gameObject.AddComponent<Mask>();
                report.AddCreated(NodePath(viewport) + " (Mask)");
            }
            mask.showMaskGraphic = false;

            // The intermediate "Content" node is preserved as a plain passthrough container.
            var passthrough = EnsureChild(viewport, "Content", StretchSpec(Vector2.zero, Vector2.zero), report);
            if (passthrough == null) return;
            StripPassthroughLayout(passthrough, report);

            // Reuse the existing "Grid" object as the scroll content; create it only if missing.
            int gridCount = 0;
            foreach (Transform child in passthrough)
                if (string.Equals(child.name, CardContainerName, StringComparison.Ordinal)) gridCount++;
            if (gridCount > 1)
                report.AddNote("'" + NodePath(passthrough) + "' contains " + gridCount + " children named '" +
                               CardContainerName + "'. The first one is used; the runtime lookup would resolve the same first match.");

            var grid = EnsureChild(passthrough, CardContainerName, null, report);
            ConfigureTwoColumnGrid(grid, report);

            scroll.viewport = viewport;
            scroll.content = grid;
        }

        //* Configures the card container as the 2-column SkinAvatar grid: FixedColumnCount = 2,
        //* computed cell size for the reference width, ContentSizeFitter vertical PreferredSize.
        static void ConfigureTwoColumnGrid(RectTransform grid, BuildReport report)
        {
            if (grid == null) return;
            string path = NodePath(grid);

            // Single-axis layout groups would conflict with the 2-column grid.
            var vertical = grid.GetComponent<VerticalLayoutGroup>();
            if (vertical != null)
            {
                UnityEngine.Object.DestroyImmediate(vertical);
                report.AddRemoved(path + " (VerticalLayoutGroup)");
            }
            var horizontal = grid.GetComponent<HorizontalLayoutGroup>();
            if (horizontal != null)
            {
                UnityEngine.Object.DestroyImmediate(horizontal);
                report.AddRemoved(path + " (HorizontalLayoutGroup)");
            }

            var gridLayout = grid.GetComponent<GridLayoutGroup>();
            if (gridLayout == null)
            {
                gridLayout = grid.gameObject.AddComponent<GridLayoutGroup>();
                report.AddCreated(path + " (GridLayoutGroup)");
            }
            gridLayout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            gridLayout.constraintCount = 2;
            gridLayout.spacing = new Vector2(16f, 16f);
            gridLayout.padding = new RectOffset(16, 16, 16, 16);
            gridLayout.childAlignment = TextAnchor.UpperCenter;
            gridLayout.cellSize = ComputeReferenceCellSize();

            var fitter = grid.GetComponent<ContentSizeFitter>();
            if (fitter == null)
            {
                fitter = grid.gameObject.AddComponent<ContentSizeFitter>();
                report.AddCreated(path + " (ContentSizeFitter)");
            }
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;   // content grows with the cards
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained; // width comes from the viewport

            // Top anchors and top pivot: the content extends downward and scrolls correctly.
            grid.anchorMin = new Vector2(0f, 1f);
            grid.anchorMax = new Vector2(1f, 1f);
            grid.pivot = new Vector2(0.5f, 1f);
            grid.offsetMin = Vector2.zero;
            grid.offsetMax = Vector2.zero;
            grid.anchoredPosition = Vector2.zero;
        }

        /// <summary>Cell size for the 1032px reference content width: (1032 - 16*2 - 16) / 2 = 492.</summary>
        static Vector2 ComputeReferenceCellSize()
        {
            const float width = 1032f;
            const float spacing = 16f;
            const float padding = 16f;
            float cellX = Mathf.Max(120f, (width - padding * 2f - spacing) / 2f);
            float cellY = Mathf.Round(cellX * 1.30f);
            return new Vector2(cellX, cellY);
        }

        //* The passthrough node between Viewport and the card container keeps any unknown children.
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
            overlayImage.raycastTarget = true; // blocks clicks to the grid behind while visible

            var card = EnsureChild(overlay, "Card",
                PointSpec(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(660f, 360f)), report);
            EnsureImage(card, C_SURFACE, report);

            // Title band: 56..116 below the card top (card height 360 -> corner offsets below).
            var titleRect = EnsureChild(card, "TitleText",
                StretchSpec(new Vector2(48f, 244f), new Vector2(-48f, -56f)), report);
            EnsureText(titleRect, title, 30, TextAnchor.MiddleCenter, C_TEXT, MetaSelectorTextKind.Rtl, report);

            if (message != null)
            {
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

            // Structural: overlays are hidden inside the asset; SkinAvatarSelectorUI.SetState controls them.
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

        static TMP_Text EnsureText(RectTransform rect, string text, int fontSize, TextAnchor align, Color color,
            MetaSelectorTextKind kind, BuildReport report)
        {
            if (rect == null) return null;

            var legacy = rect.GetComponent<UnityEngine.UI.Text>();
            if (legacy != null)
            {
                UnityEngine.Object.DestroyImmediate(legacy);
                report.AddRemoved(NodePath(rect) + " (legacy Text)");
            }

            if (kind == MetaSelectorTextKind.Rtl)
            {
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

        static TMP_FontAsset PersianFont()
        {
            if (persianFont != null) return persianFont;
            persianFont = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Font/Digi Lalezar Plus Unity SDF.asset");
            if (persianFont == null)
                Debug.LogWarning("[SkinAvatarSelectorMobileBuilder] 'Assets/Font/Digi Lalezar Plus Unity SDF.asset' not found; RTL texts fall back to the TMP default font (no Persian glyphs).");
            return persianFont;
        }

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

        static RectTransform EnsureChild(RectTransform parent, string name, Action<RectTransform> configure, BuildReport report)
        {
            if (parent == null) return null;

            Transform found = parent.Find(name);
            if (found != null)
            {
                var existing = found.GetComponent<RectTransform>();
                if (existing == null)
                {
                    Debug.LogError("[SkinAvatarSelectorMobileBuilder] Child '" + name + "' under '" + NodePath(parent) +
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
    }
}
