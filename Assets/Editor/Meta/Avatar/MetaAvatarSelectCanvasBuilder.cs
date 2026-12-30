using System;
using System.IO;
using UnityEngine;
using UnityEditor;
using UnityEngine.UI;
using TMPro;
using Network_A.Avatar;

namespace Network_A.Avatar.Editor
{
    //* Builds the ported SkinAvatar avatar-selection UI prefab for the new Grpc player stack.
    //* Design source: Assets/Before/MainAssets/sources/Prefabes/Avatares/SkinAvatar/SkinAvatar.prefab
    //* Port rules:
    //*   - No MainCamera-tagged camera (UI-only Canvas).
    //*   - No Mirror / Invector / vThirdPersonController dependencies.
    //*   - Buttons wire to MetaAvatarApplier.ApplyAvatar(1..4) on local Network_A player.
    //*   - Platform variants (PC / mobile / VR) driven by platform detector.
    //*   - One EventSystem expected in scene; prefab does not create one.
    public static class MetaAvatarSelectCanvasBuilder
    {
        const string PrefabPath = "Assets/Prefab/Grpc_Prefab/UI/AvatarSelect/AvatarSelectCanvas.prefab";

        // Color tokens from the ported SkinAvatar design.
        static readonly Color C_BG_PANEL = new Color(0.10f, 0.10f, 0.12f, 0.95f);
        static readonly Color C_BTN_IDLE = new Color(0.20f, 0.20f, 0.24f, 1f);
        static readonly Color C_BTN_HOVER = new Color(0.30f, 0.30f, 0.36f, 1f);
        static readonly Color C_BTN_ACTIVE = new Color(0.15f, 0.55f, 1f, 1f);
        static readonly Color C_TEXT = Color.white;
        static readonly Color C_TEXT_MUTED = new Color(0.75f, 0.75f, 0.8f, 1f);
        static readonly Color C_ACCENT = new Color(0.486f, 0.302f, 1f);

        [MenuItem("Tools/Meta/Avatar/Build Ported AvatarSelect Canvas Prefab", false, 21)]
        public static GameObject Build()
        {
            var root = new GameObject("AvatarSelectCanvas");

            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 50;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            root.AddComponent<GraphicRaycaster>();

            // Platform detector (PC / mobile / VR) — drives panel visibility.
            root.AddComponent<AvatarSelectPlatformDetector>();

            var rt = root.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.sizeDelta = Vector2.zero;

            // Background (from SkinAvatar "Image" full-screen panel)
            var bg = Panel(root, "Background", C_BG_PANEL, new Vector2(0, 0), new Vector2(1, 1), null, null);

            // Header / Title (ported from "Title" RTL Text)
            var header = Panel(bg, "Header", new Color(0, 0, 0, 0),
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 92), new Vector2(0.5f, 1));
            var title = TextMeshProUGUI(header, "TitleText", "انتخاب آواتار", 32, TextAlignmentOptions.Center, C_TEXT);
            var titleRt = title.GetComponent<RectTransform>();
            titleRt.anchorMin = new Vector2(0, 0.5f); titleRt.anchorMax = new Vector2(1, 0.5f);
            titleRt.offsetMin = new Vector2(0, -40); titleRt.offsetMax = new Vector2(0, 40);

            // Subtitle hint (ported from "Lable" RTL Text)
            var subtitle = TextMeshProUGUI(header, "SubtitleText", "حیلت کد ۱ تا ۴ را انتخاب کنید", 18, TextAlignmentOptions.Center, C_TEXT_MUTED);
            var subRt = subtitle.GetComponent<RectTransform>();
            subRt.anchorMin = new Vector2(0, 0.5f); subRt.anchorMax = new Vector2(1, 0.5f);
            subRt.offsetMin = new Vector2(0, -100); subRt.offsetMax = new Vector2(0, -60);

            // Preview area (ported from FRONT/BACK meshes + Rotate)
            var preview = Panel(bg, "PreviewArea", C_BTN_IDLE,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(700, 700), new Vector2(0.5f, 0.5f));
            var previewThumb = RawImage(preview, "PreviewThumb", null,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(640, 640), new Vector2(0, 0));
            var previewRotate = preview.AddComponent<AvatarSelectPreviewRotate>();
            var soRotate = new SerializedObject(previewRotate);
            soRotate.FindProperty("target").objectReferenceValue = previewThumb.GetComponent<RectTransform>();
            soRotate.FindProperty("rotationSpeed").floatValue = 80f;
            soRotate.ApplyModifiedPropertiesWithoutUndo();

            // Skin selection grid (ports panelAvatarSelect* / Select Avatar grid)
            var gridPanel = Panel(bg, "SkinGridPanel", new Color(0, 0, 0, 0),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(900, 700), new Vector2(0.5f, 0.5f));
            var scroll = ScrollList(gridPanel, "ScrollRect", "Viewport", "Grid");
            var gridRt = scroll.GetComponent<RectTransform>();
            gridRt.offsetMin = new Vector2(0, 40); gridRt.offsetMax = new Vector2(0, -40);

            // Build 4 skin selection rows
            var gridGo = scroll.GetComponent<ScrollRect>().content.gameObject;
            var gridLayout = gridGo.AddComponent<GridLayoutGroup>();
            gridLayout.cellSize = new Vector2(340, 140);
            gridLayout.spacing = new Vector2(24, 16);
            gridLayout.startCorner = GridLayoutGroup.Corner.UpperLeft;
            gridLayout.startAxis = GridLayoutGroup.Axis.Horizontal;
            gridLayout.childAlignment = TextAnchor.MiddleCenter;
            gridLayout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            gridLayout.constraintCount = 2;

            for (int i = 1; i <= 4; i++)
            {
                var row = SkinRow(gridGo, "SkinRow_" + i, i);
            }

            // Checkmark overlay container (ported from Checkmark)
            var checkContainer = Panel(gridGo, "CheckContainer", new Color(0, 0, 0, 0),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0.5f, 0.5f));
            checkContainer.GetComponent<RectTransform>().offsetMin = Vector2.zero;
            checkContainer.GetComponent<RectTransform>().offsetMax = Vector2.zero;

            // Bottom action bar (Confirm/Cancel)
            var bottom = Panel(bg, "BottomBar", C_BG_PANEL,
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 130), new Vector2(0.5f, 0));
            var cancelBtn = Button(bottom, "CancelButton", "لغو / Cancel", 300, 70, C_BTN_IDLE, C_TEXT);
            var cancelRt = cancelBtn.GetComponent<RectTransform>();
            cancelRt.anchorMin = new Vector2(0, 0.5f); cancelRt.anchorMax = new Vector2(0, 0.5f);
            cancelRt.offsetMin = new Vector2(80, -35); cancelRt.offsetMax = new Vector2(380, 35);
            cancelBtn.onClick.AddListener(() => root.SetActive(false));

            var confirmBtn = Button(bottom, "ConfirmButton", "انتخاب / Confirm", 380, 70, C_ACCENT, Color.white);
            var confirmRt = confirmBtn.GetComponent<RectTransform>();
            confirmRt.anchorMin = new Vector2(1, 0.5f); confirmRt.anchorMax = new Vector2(1, 0.5f);
            confirmRt.offsetMin = new Vector2(-460, -35); confirmRt.offsetMax = new Vector2(-80, 35);

            // Wire confirm to apply selected skin on local Network_A player
            var manager = root.AddComponent<AvatarSelectManager>();
            var soMgr = new SerializedObject(manager);
            soMgr.FindProperty("confirmButton").objectReferenceValue = confirmBtn;
            soMgr.FindProperty("cancelButton").objectReferenceValue = cancelBtn;
            soMgr.FindProperty("previewImage").objectReferenceValue = previewThumb;
            soMgr.FindProperty("gridContent").objectReferenceValue = gridGo;
            soMgr.ApplyModifiedPropertiesWithoutUndo();

            root.SetActive(false);

            // Save prefab
            Directory.CreateDirectory(Path.GetDirectoryName(PrefabPath));
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (existing != null) AssetDatabase.DeleteAsset(PrefabPath);
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            UnityEngine.Object.DestroyImmediate(root);
            AssetDatabase.Refresh();
            Debug.Log("[MetaAvatarSelectCanvasBuilder] Saved " + PrefabPath);
            return AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        }

        // ---------- helpers ----------

        static GameObject Panel(GameObject parent, string name, Color color, Vector2? anchorMin = null, Vector2? anchorMax = null, Vector2? size = null, Vector2? pivot = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin ?? new Vector2(0, 0);
            rt.anchorMax = anchorMax ?? new Vector2(1, 1);
            rt.pivot = pivot ?? new Vector2(0.5f, 0.5f);
            if (size.HasValue) rt.sizeDelta = size.Value;
            var img = go.AddComponent<Image>();
            img.color = color; img.raycastTarget = false;
            return go;
        }

        static Button Button(GameObject parent, string name, string label, float w, float h, Color bgColor, Color textColor)
        {
            var go = Panel(parent, name, bgColor, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(w, h), new Vector2(0.5f, 0.5f));
            go.GetComponent<Image>().raycastTarget = true;
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = go.GetComponent<Image>();
            var colors = btn.colors; colors.normalColor = bgColor; colors.highlightedColor = C_BTN_HOVER; colors.pressedColor = C_BTN_ACTIVE; colors.selectedColor = C_BTN_ACTIVE; btn.colors = colors;
            var labelGo = new GameObject("Label");
            labelGo.transform.SetParent(go.transform, false);
            var lrt = labelGo.AddComponent<RectTransform>();
            lrt.anchorMin = Vector2.zero; lrt.anchorMax = Vector2.one; lrt.offsetMin = Vector2.zero; lrt.offsetMax = Vector2.zero;
            var t = labelGo.AddComponent<TextMeshProUGUI>();
            t.text = label; t.fontSize = 20; t.alignment = TextAlignmentOptions.Center; t.color = textColor; t.raycastTarget = false;
            return btn;
        }

        static GameObject SkinRow(GameObject parent, string name, int skinCode)
        {
            var go = Panel(parent, name, C_BTN_IDLE, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(340, 140), new Vector2(0.5f, 0.5f));
            go.GetComponent<Image>().raycastTarget = true;
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = go.GetComponent<Image>();
            var colors = btn.colors; colors.normalColor = C_BTN_IDLE; colors.highlightedColor = C_BTN_HOVER; colors.pressedColor = C_BTN_ACTIVE; colors.selectedColor = C_BTN_ACTIVE; btn.colors = colors;

            var capCode = skinCode;
            btn.onClick.AddListener(() => {
                var mgr = go.GetComponentInParent<AvatarSelectManager>();
                mgr?.SelectSkin(capCode);
            });

            // Thumbnail icon (ported from Icon)
            var icon = RawImage(go, "Thumb_" + skinCode, null, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(100, 100), new Vector2(0, 0));
            var iconRt = icon.GetComponent<RectTransform>();
            iconRt.offsetMin = new Vector2(12, 0); iconRt.offsetMax = new Vector2(112, 0);

            // Name text (ported from Lable RTL Text)
            var nameTxt = TextMeshProUGUI(go, "Name_" + skinCode, "پوست " + skinCode, 18, TextAlignmentOptions.Left, C_TEXT);
            var nameRt = nameTxt.GetComponent<RectTransform>();
            nameRt.anchorMin = new Vector2(0, 0.5f); nameRt.anchorMax = new Vector2(1, 0.5f);
            nameRt.offsetMin = new Vector2(130, -40); nameRt.offsetMax = new Vector2(-40, 40);

            // Checkmark (ported from Checkmark)
            var check = Image(go, "Check_" + skinCode, null, new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(36, 36), new Vector2(-30, 0));
            check.gameObject.SetActive(false);

            var meta = go.AddComponent<AvatarSkinRowMeta>();
            meta.skinCode = skinCode;
            meta.checkImage = check;
            meta.rowBg = go.GetComponent<Image>();
            return go;
        }

        static Image Image(GameObject parent, string name, Sprite sprite, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin; rt.anchorMax = anchorMax; rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = offsetMin; rt.offsetMax = offsetMax;
            var img = go.AddComponent<Image>();
            img.sprite = sprite; img.raycastTarget = false;
            return img;
        }

        static RawImage RawImage(GameObject parent, string name, Texture texture, Vector2 anchorMin, Vector2 anchorMax, Vector2 sizeDelta, Vector2 offsetMin)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin; rt.anchorMax = anchorMax; rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = sizeDelta; rt.offsetMin = offsetMin; rt.offsetMax = offsetMin + sizeDelta;
            var ri = go.AddComponent<RawImage>();
            ri.texture = texture; ri.raycastTarget = false;
            return ri;
        }

        static TextMeshProUGUI TextMeshProUGUI(GameObject parent, string name, string text, float size, TextAlignmentOptions align, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            var t = go.AddComponent<TextMeshProUGUI>();
            t.text = text; t.fontSize = (int)size; t.alignment = align; t.color = color; t.raycastTarget = false;
            t.enableAutoSizing = true; t.fontSizeMin = 12; t.fontSizeMax = 72;
            return t;
        }

        static GameObject ScrollList(GameObject parent, string scrollName, string viewportName, string gridName)
        {
            var scrollGo = new GameObject(scrollName);
            scrollGo.transform.SetParent(parent.transform, false);
            var srt = scrollGo.AddComponent<RectTransform>();
            srt.anchorMin = Vector2.zero; srt.anchorMax = Vector2.one; srt.offsetMin = Vector2.zero; srt.offsetMax = Vector2.zero;
            var sr = scrollGo.AddComponent<ScrollRect>();
            sr.horizontal = false; sr.vertical = true; sr.movementType = ScrollRect.MovementType.Elastic;
            sr.decelerationRate = 0.135f;

            var viewport = new GameObject(viewportName);
            viewport.transform.SetParent(scrollGo.transform, false);
            var vrt = viewport.AddComponent<RectTransform>();
            vrt.anchorMin = Vector2.zero; vrt.anchorMax = Vector2.one; vrt.offsetMin = Vector2.zero; vrt.offsetMax = Vector2.zero;
            var vimg = viewport.AddComponent<Image>(); vimg.color = Color.clear;
            var mask = viewport.AddComponent<Mask>(); mask.showMaskGraphic = false;
            sr.viewport = vrt;

            var grid = new GameObject(gridName);
            grid.transform.SetParent(viewport.transform, false);
            var grt = grid.AddComponent<RectTransform>();
            grt.anchorMin = Vector2.zero; grt.anchorMax = Vector2.one; grt.offsetMin = Vector2.zero; grt.offsetMax = Vector2.zero;
            var csf = grid.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            sr.content = grt;

            return scrollGo;
        }
    }
}
