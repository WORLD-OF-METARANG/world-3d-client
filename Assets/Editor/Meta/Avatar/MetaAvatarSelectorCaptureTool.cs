using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using RTLTMPro;
using Network_A.Avatar;

namespace Network_A.Avatar.Editor
{
    //* Offscreen before/after screenshots + static validation for the mobile avatar selector.
    //*
    //* Menus:
    //*   Tools ▸ Meta ▸ Avatar ▸ Selector Capture ▸ Capture Before + After
    //*     Renders the AFTER prefab (Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab) and the
    //*     archived BEFORE copy (Assets/Editor/Meta/Avatar/SelectorCapture/AvatarSelector_Mobile_BEFORE.prefab)
    //*     offscreen (ScreenSpaceCamera + RenderTexture) at several mobile resolutions and selector
    //*     states, writing PNGs to Assets/Reports/AvatarSelector/.
    //*   Tools ▸ Meta ▸ Avatar ▸ Selector Capture ▸ Validate Prefab
    //*     Runs static checks on the target prefab (TMP conversion, fonts, RTL flags, Grid/Content
    //*     layout conflict, BottomBar layout, overlay active states) and writes a text report.
    //*
    //* The capture never modifies the open Scene (PrefabUtility.LoadPrefabContents works on a
    //* temporary preview hierarchy) and never writes to the target prefab. Sample cards/detail data
    //* are capture-time visuals only — the real card list always comes from the API at runtime.
    public static class MetaAvatarSelectorCaptureTool
    {
        const string TargetPrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";
        const string BeforePrefabPath = "Assets/Editor/Meta/Avatar/SelectorCapture/AvatarSelector_Mobile_BEFORE.prefab";
        const string ReportDir = "Assets/Reports/AvatarSelector";
        const string PersianFontPath = "Assets/Font/Digi Lalezar Plus Unity SDF.asset";

        enum CaptureState { Default, Loading, Empty, Error, Success, Details, List }

        // ------------------------------------------------------------ menu: capture

        [MenuItem("Tools/Meta/Avatar/Selector Capture/Capture Before + After", false, 40)]
        public static void CaptureAll()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[SelectorCapture] Disabled in Play Mode.");
                return;
            }

            var afterPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(TargetPrefabPath);
            if (afterPrefab == null)
            {
                Debug.LogError("[SelectorCapture] Target prefab not found: " + TargetPrefabPath);
                return;
            }

            Directory.CreateDirectory(ReportDir);
            int written = 0;
            try
            {
                // Full state set at the landscape 1920x1080 reference.
                foreach (CaptureState state in Enum.GetValues(typeof(CaptureState)))
                {
                    written += CaptureState2(afterPrefab, "after", state, 1920, 1080, legacyCards: false);
                    written += CaptureState2(AssetDatabase.LoadAssetAtPath<GameObject>(BeforePrefabPath), "before", state, 1920, 1080, legacyCards: true);
                }

                // Alternate landscape aspect ratios: default + list states only.
                written += CaptureState2(afterPrefab, "after", CaptureState.Default, 1440, 1024, false);
                written += CaptureState2(afterPrefab, "after", CaptureState.List, 1440, 1024, false);
                written += CaptureState2(afterPrefab, "after", CaptureState.Default, 2400, 1080, false);
                written += CaptureState2(afterPrefab, "after", CaptureState.List, 2400, 1080, false);
            }
            finally
            {
                AssetDatabase.Refresh();
            }

            Debug.Log("[SelectorCapture] Wrote " + written + " PNGs to " + ReportDir + "/");
            EditorUtility.DisplayDialog("Selector Capture",
                "Screenshots written to " + ReportDir + "/ (" + written + " PNGs).", "OK");
        }

        static int CaptureState2(GameObject prefab, string label, CaptureState state, int width, int height, bool legacyCards)
        {
            if (prefab == null) return 0;

            string assetPath = AssetDatabase.GetAssetPath(prefab);
            if (string.IsNullOrEmpty(assetPath)) return 0;

            GameObject contents = PrefabUtility.LoadPrefabContents(assetPath);
            if (contents == null) return 0;

            try
            {
                GameObject camGo = null;
                RenderTexture rt = null;
                try
                {
                    // Bake RTL shaping on the loaded copy (the prefab stores raw Persian strings).
                    foreach (RTLTextMeshPro rtl in contents.GetComponentsInChildren<RTLTextMeshPro>(true))
                        rtl.UpdateText();

                    ApplyState(contents, state, legacyCards);

                    Canvas canvas = contents.GetComponent<Canvas>();
                    if (canvas == null) { canvas = contents.AddComponent<Canvas>(); }
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    canvas.planeDistance = 10f;

                    camGo = new GameObject("SelectorCaptureCamera", typeof(Camera));
                    Camera cam = camGo.GetComponent<Camera>();
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = new Color(0.047f, 0.051f, 0.063f, 1f);
                    cam.cullingMask = ~0;
                    cam.nearClipPlane = 0.1f;
                    cam.farClipPlane = 100f;
                    canvas.worldCamera = cam;

                    rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                    rt.Create();
                    cam.targetTexture = rt;

                    Canvas.ForceUpdateCanvases();
                    LayoutRebuilder.ForceRebuildLayoutImmediate(contents.GetComponent<RectTransform>());
                    cam.Render();

                    RenderTexture prev = RenderTexture.active;
                    RenderTexture.active = rt;
                    var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    tex.Apply();
                    RenderTexture.active = prev;

                    byte[] png = tex.EncodeToPNG();
                    UnityEngine.Object.DestroyImmediate(tex);

                    string file = Path.Combine(ReportDir, label + "_" + state.ToString().ToLowerInvariant() + "_" + width + "x" + height + ".png");
                    File.WriteAllBytes(file, png);
                    return 1;
                }
                finally
                {
                    if (camGo != null) UnityEngine.Object.DestroyImmediate(camGo);
                    if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        // ------------------------------------------------------------ state visuals

        static void ApplyState(GameObject root, CaptureState state, bool legacyCards)
        {
            // Loading/Applying use the lightweight bottom progress strip, never the
            // blocking center OverlayLoading modal.
            SetActiveByName(root, "OverlayLoading", false);
            SetActiveByName(root, "OverlayEmpty", state == CaptureState.Empty);
            SetActiveByName(root, "OverlayError", state == CaptureState.Error);
            SetActiveByName(root, "OverlaySuccess", state == CaptureState.Success);
            SetActiveByName(root, "OverlayDetails", state == CaptureState.Details);
            SetActiveByName(root, "DownloadProgress", state == CaptureState.Loading);

            if (state == CaptureState.List || state == CaptureState.Details)
                AddSampleCards(root, legacyCards);

            if (state == CaptureState.Details)
                FillDetails(root);
        }

        static void SetActiveByName(GameObject root, string name, bool active)
        {
            Transform found = FindByName(root.transform, name);
            if (found != null) found.gameObject.SetActive(active);
        }

        static Transform FindByName(Transform root, string name)
        {
            if (root.name == name) return root;
            foreach (Transform child in root)
            {
                Transform result = FindByName(child, name);
                if (result != null) return result;
            }
            return null;
        }

        //* Capture-time sample cards. The non-legacy (AFTER) shots instantiate the real
        //* AvatarCard prefab and bind sample entries, mirroring MetaAvatarSelectorUI.AddCard:
        //* card index 1 is the centered, focused and selected card (checkmark + glow frame).
        //* The legacy flat sample cards are no longer used because the redesigned cards come
        //* from AvatarCard.prefab with AvatarCardUI bindings.
        static void AddSampleCards(GameObject root, bool legacyCards)
        {
            Transform grid = FindByName(root.transform, "Grid");
            if (grid == null) return;

            if (legacyCards)
            {
                Debug.LogWarning("[SelectorCapture] Legacy flat sample cards are no longer supported; the BEFORE shots show the empty redesigned prefab.");
                return;
            }

            string[] ids = { "1421", "1422", "1423", "1424" };
            GameObject cardPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefab/UI/Avatar/AvatarCard.prefab");
            if (cardPrefab == null)
            {
                Debug.LogWarning("[SelectorCapture] AvatarCard prefab not found; sample cards are skipped.");
                return;
            }

            for (int i = 0; i < ids.Length; i++)
            {
                AvatarCatalogEntry entry = new AvatarCatalogEntry
                {
                    ProductId = ids[i],
                    DisplayName = "Sample Product " + (i + 1),
                    ThumbnailUri = null
                };
                GameObject cardGo = UnityEngine.Object.Instantiate(cardPrefab, grid.transform, false);
                AvatarCardUI card = cardGo.GetComponent<AvatarCardUI>();
                if (card == null)
                {
                    Debug.LogWarning("[SelectorCapture] Instantiated card has no AvatarCardUI.");
                    continue;
                }
                card.Bind(entry, null, null);
                card.SetFocused(i == 1, 1.06f, 0.82f);
                if (i == 1) card.SetSelected(true);
            }
        }

        static void FillDetails(GameObject root)
        {
            SetTextByName(root, "DetailName", "\u0627\u0633\u06A9\u06CC\u0646 \u0645\u062D\u0644\u06CC");
            SetTextByName(root, "DetailId", "ID: 1422");
            SetTextByName(root, "DetailDescription", "\u0622\u0648\u0627\u062A\u0627\u0631 \u0632\u0646\u0627\u0646\u0647 \u0628\u0627 \u0644\u0628\u0627\u0633 \u0633\u0646\u062A\u06CC \u0627\u06CC\u0631\u0627\u0646\u06CC");
            SetTextByName(root, "DetailVersion", "Version: 1.0.0");
            SetTextByName(root, "DetailDownloadInfo", "Model file is available for download.");
        }

        static void SetTextByName(GameObject root, string name, string text)
        {
            Transform found = FindByName(root.transform, name);
            if (found == null) return;
            var rtl = found.GetComponent<RTLTextMeshPro>();
            if (rtl != null) { rtl.text = text; return; }
            var tmp = found.GetComponent<TMP_Text>();
            if (tmp != null) tmp.text = text;
        }

        static TMP_FontAsset ResolvePersianFont()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TargetPrefabPath);
            if (prefab != null)
            {
                foreach (RTLTextMeshPro t in prefab.GetComponentsInChildren<RTLTextMeshPro>(true))
                    if (t.font != null) return t.font;
            }
            return AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(PersianFontPath);
        }

        static Font legacyFont;

        static Font LegacyFont()
        {
            if (legacyFont != null) return legacyFont;
            try { legacyFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch (Exception) { }
            return legacyFont;
        }

        // ------------------------------------------------------------ menu: validate

        [MenuItem("Tools/Meta/Avatar/Selector Capture/Validate Prefab", false, 41)]
        public static void Validate()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[SelectorCapture] Disabled in Play Mode.");
                return;
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TargetPrefabPath);
            if (prefab == null)
            {
                Debug.LogError("[SelectorCapture] Target prefab not found: " + TargetPrefabPath);
                return;
            }

            var sb = new StringBuilder();
            var errors = new List<string>();
            sb.AppendLine("AvatarSelector_Mobile validation");
            sb.AppendLine("================================");
            const float arrowBottomY = 12f;
            const float viewportBottomInset = 120f;

            int legacy = prefab.GetComponentsInChildren<Text>(true).Length;
            int rtl = prefab.GetComponentsInChildren<RTLTextMeshPro>(true).Length;
            int tmpAll = prefab.GetComponentsInChildren<TextMeshProUGUI>(true).Length;
            int plainTmp = tmpAll - rtl;
            sb.AppendLine("legacy UGUI Text: " + legacy + " (expected 0)");
            sb.AppendLine("RTLTextMeshPro: " + rtl + " (count varies with the redesigned hierarchy)");
            sb.AppendLine("plain TextMeshProUGUI: " + plainTmp + " (count varies with the redesigned hierarchy)");
            if (legacy != 0) errors.Add("legacy UGUI Text components remain (cannot shape Persian).");

            foreach (RTLTextMeshPro t in prefab.GetComponentsInChildren<RTLTextMeshPro>(true))
            {
                if (t.font == null) errors.Add("RTL text '" + NodePath(t.transform) + "' has no font assigned.");
                if (!t.ForceFix) errors.Add("RTL text '" + NodePath(t.transform) + "' is missing ForceFix.");
                if (!t.Farsi) errors.Add("RTL text '" + NodePath(t.transform) + "' is missing Farsi.");
                if (string.IsNullOrEmpty(t.OriginalText)) errors.Add("RTL text '" + NodePath(t.transform) + "' has empty originalText.");
            }
            sb.AppendLine("RTL texts checked: " + rtl);

            Transform grid = FindByName(prefab.transform, "Grid");
            if (grid == null) errors.Add("node 'Grid' not found.");
            else
            {
                bool horizontal = grid.GetComponent<HorizontalLayoutGroup>() != null;
                bool fitter = grid.GetComponent<ContentSizeFitter>() != null;
                sb.AppendLine("Grid: HorizontalLayoutGroup=" + horizontal + " ContentSizeFitter=" + fitter);
                if (!horizontal) errors.Add("Grid is missing HorizontalLayoutGroup.");
                if (!fitter) errors.Add("Grid is missing ContentSizeFitter.");
            }

            Transform previous = FindByName(prefab.transform, "PreviousButton");
            Transform next = FindByName(prefab.transform, "NextButton");
            if (previous == null || previous.GetComponent<Button>() == null)
                errors.Add("PreviousButton is missing or has no Button.");
            if (next == null || next.GetComponent<Button>() == null)
                errors.Add("NextButton is missing or has no Button.");

            Transform bottom = FindByName(prefab.transform, "BottomBar");
            if (bottom == null) errors.Add("node 'BottomBar' not found.");
            else
            {
                var hlgB = bottom.GetComponent<HorizontalLayoutGroup>();
                sb.AppendLine("BottomBar: HorizontalLayoutGroup=" + (hlgB != null));
                if (hlgB == null) errors.Add("BottomBar is missing HorizontalLayoutGroup.");
                else
                {
                    sb.AppendLine("  spacing=" + hlgB.spacing + " childControlWidth=" + hlgB.childControlWidth
                        + " childControlHeight=" + hlgB.childControlHeight + " padding=" + hlgB.padding);
                    if (hlgB.spacing != 24f) errors.Add("BottomBar spacing expected 24.");
                    if (!hlgB.childControlWidth || !hlgB.childControlHeight) errors.Add("BottomBar must control child sizes.");
                }
                CheckButtonLayout(bottom, "CancelButton", errors, sb);
                CheckButtonLayout(bottom, "SelectButton", errors, sb);
            }

            Transform scroll = FindByName(prefab.transform, "ScrollRect");
            if (scroll == null) errors.Add("node 'ScrollRect' not found.");
            else
            {
                var sr = scroll.GetComponent<ScrollRect>();
                bool ok = sr != null && sr.content == grid && sr.viewport != null;
                sb.AppendLine("ScrollRect: content=Grid " + (sr != null && sr.content == grid) + " | viewport set " + (sr != null && sr.viewport != null)
                    + " | vertical=" + (sr != null && sr.vertical) + " horizontal=" + (sr != null && sr.horizontal));
                if (!ok || !sr.horizontal || sr.vertical)
                    errors.Add("ScrollRect must reference Grid and Viewport and enable horizontal movement only.");
                if (sr != null && sr.viewport != null && sr.viewport.GetComponent<RectMask2D>() == null)
                    errors.Add("ScrollRect Viewport is missing RectMask2D.");

                RectTransform prevRt = previous as RectTransform;
                RectTransform nextRt = next as RectTransform;
                if (prevRt != null && nextRt != null)
                {
                    bool prevBottomAligned = prevRt.parent == scroll &&
                        Mathf.Approximately(prevRt.anchorMin.x, 0f) && Mathf.Approximately(prevRt.anchorMax.x, 0f) &&
                        Mathf.Approximately(prevRt.pivot.x, 0f) && Mathf.Approximately(prevRt.anchoredPosition.x, 84f) &&
                        Mathf.Approximately(prevRt.anchorMin.y, 0f) && Mathf.Approximately(prevRt.anchorMax.y, 0f) &&
                        Mathf.Approximately(prevRt.pivot.y, 0f) && Mathf.Approximately(prevRt.anchoredPosition.y, arrowBottomY);
                    bool nextBottomAligned = nextRt.parent == scroll &&
                        Mathf.Approximately(nextRt.anchorMin.x, 1f) && Mathf.Approximately(nextRt.anchorMax.x, 1f) &&
                        Mathf.Approximately(nextRt.pivot.x, 1f) && Mathf.Approximately(nextRt.anchoredPosition.x, -84f) &&
                        Mathf.Approximately(nextRt.anchorMin.y, 0f) && Mathf.Approximately(nextRt.anchorMax.y, 0f) &&
                        Mathf.Approximately(nextRt.pivot.y, 0f) && Mathf.Approximately(nextRt.anchoredPosition.y, arrowBottomY);
                    sb.AppendLine("Arrows: prevBottomY=" + prevRt.anchoredPosition.y + " nextBottomY=" + nextRt.anchoredPosition.y
                        + " expectedBottomBandY=" + arrowBottomY + " parentedToScrollRect="
                        + (prevRt.parent == scroll && nextRt.parent == scroll));
                    if (!prevBottomAligned)
                        errors.Add("PreviousButton must be aligned with the bottom progress band (y=12), not centered on the card row.");
                    if (!nextBottomAligned)
                        errors.Add("NextButton must be aligned with the bottom progress band (y=12), not centered on the card row.");
                }

                Transform viewport = FindByName(scroll, "Viewport");
                RectTransform viewportRt = viewport as RectTransform;
                bool viewportAboveBand = viewportRt != null &&
                    Mathf.Approximately(viewportRt.anchorMin.y, 0f) &&
                    Mathf.Approximately(viewportRt.anchorMax.y, 1f) &&
                    viewportRt.offsetMin.y >= viewportBottomInset - 0.01f &&
                    Mathf.Approximately(viewportRt.offsetMax.y, 0f);
                sb.AppendLine("Viewport: bottomInset=" + (viewportRt != null ? viewportRt.offsetMin.y : -1f)
                    + " expectedAtLeast=" + viewportBottomInset + " aboveControlBand=" + viewportAboveBand);
                if (!viewportAboveBand)
                    errors.Add("Viewport must start above the bottom control band (bottom inset >= 120) so cards never overlap the arrows/progress.");
            }

            foreach (string overlayName in new[] { "OverlayLoading", "OverlayEmpty", "OverlayError", "OverlaySuccess", "OverlayDetails" })
            {
                Transform overlay = FindByName(prefab.transform, overlayName);
                bool active = overlay != null && overlay.gameObject.activeSelf;
                sb.AppendLine(overlayName + ": activeSelf=" + active + " (expected False — runtime SetState controls it)");
                if (active) errors.Add(overlayName + " is active in the prefab (must start hidden).");
            }

            Transform content = FindByName(prefab.transform, "Content");
            Transform bottomProgress = FindByName(prefab.transform, "DownloadProgress");
            Slider bottomSlider = bottomProgress != null ? bottomProgress.GetComponent<Slider>() : null;
            RectTransform bottomProgressRt = bottomProgress as RectTransform;
            bool bottomProgressAnchoredToBottom = bottomProgressRt != null &&
                Mathf.Approximately(bottomProgressRt.anchorMin.x, 0.5f) &&
                Mathf.Approximately(bottomProgressRt.anchorMax.x, 0.5f) &&
                Mathf.Approximately(bottomProgressRt.anchorMin.y, 0f) &&
                Mathf.Approximately(bottomProgressRt.anchorMax.y, 0f) &&
                Mathf.Approximately(bottomProgressRt.pivot.x, 0.5f) &&
                Mathf.Approximately(bottomProgressRt.pivot.y, 0.5f);
            RectTransform previousProgressArrow = previous as RectTransform;
            RectTransform nextProgressArrow = next as RectTransform;
            RectTransform scrollRect = scroll as RectTransform;
            RectTransform bottomRect = bottom as RectTransform;
            bool progressOnArrowRow = false;
            bool progressBetweenArrows = false;
            bool chooseBelowBand = false;
            if (bottomProgressRt != null && previousProgressArrow != null && nextProgressArrow != null &&
                scrollRect != null)
            {
                // Derive the bands from serialized anchors/offsets: prefab assets have no
                // laid-out screen rect, so world-space bounds collapse to zero there.
                float arrowBottomFromContentBottom = scrollRect.offsetMin.y + previousProgressArrow.anchoredPosition.y;
                float arrowCenterFromContentBottom = arrowBottomFromContentBottom +
                    previousProgressArrow.sizeDelta.y * (0.5f - previousProgressArrow.pivot.y);
                float progressCenterFromContentBottom = bottomProgressRt.anchoredPosition.y +
                    bottomProgressRt.sizeDelta.y * (0.5f - bottomProgressRt.pivot.y);
                progressOnArrowRow = Mathf.Abs(arrowCenterFromContentBottom - progressCenterFromContentBottom) <= 0.01f &&
                    Mathf.Approximately(nextProgressArrow.anchoredPosition.y, previousProgressArrow.anchoredPosition.y);
                progressBetweenArrows =
                    Mathf.Approximately(previousProgressArrow.anchorMin.x, 0f) &&
                    Mathf.Approximately(previousProgressArrow.anchorMax.x, 0f) &&
                    Mathf.Approximately(previousProgressArrow.pivot.x, 0f) &&
                    previousProgressArrow.anchoredPosition.x > 0f &&
                    Mathf.Approximately(nextProgressArrow.anchorMin.x, 1f) &&
                    Mathf.Approximately(nextProgressArrow.anchorMax.x, 1f) &&
                    Mathf.Approximately(nextProgressArrow.pivot.x, 1f) &&
                    nextProgressArrow.anchoredPosition.x < 0f &&
                    Mathf.Approximately(bottomProgressRt.anchorMin.x, 0.5f) &&
                    Mathf.Approximately(bottomProgressRt.anchorMax.x, 0.5f) &&
                    Mathf.Approximately(bottomProgressRt.anchoredPosition.x, 0f);

                Transform choose = bottom != null ? bottom.Find("SelectButton") : null;
                HorizontalLayoutGroup bottomLayout = bottom != null ? bottom.GetComponent<HorizontalLayoutGroup>() : null;
                LayoutElement chooseElement = choose != null ? choose.GetComponent<LayoutElement>() : null;
                if (bottomRect != null && bottomLayout != null && chooseElement != null)
                {
                    float chooseTopFromRootBottom = bottomRect.offsetMin.y + bottomLayout.padding.bottom +
                        chooseElement.preferredHeight;
                    chooseBelowBand = chooseTopFromRootBottom < arrowBottomFromContentBottom &&
                                     bottomRect.offsetMax.y < arrowBottomFromContentBottom;
                }
            }
            Image bottomProgressTrackImage = bottomProgress != null ? bottomProgress.GetComponent<Image>() : null;
            Image bottomProgressFillImage = bottomSlider != null && bottomSlider.fillRect != null
                ? bottomSlider.fillRect.GetComponent<Image>()
                : null;
            bool bottomProgressRenderable = bottomProgressTrackImage != null && bottomProgressTrackImage.enabled &&
                                            bottomProgressTrackImage.color.a > 0.5f &&
                                            bottomProgressFillImage != null && bottomProgressFillImage.enabled &&
                                            bottomProgressFillImage.color.a > 0.5f &&
                                            bottomSlider.fillRect != null;
            bool bottomProgressOk = bottomProgress != null && bottomSlider != null &&
                                    content != null && bottomProgress.parent == content &&
                                    bottomProgressAnchoredToBottom &&
                                    progressOnArrowRow &&
                                    progressBetweenArrows &&
                                    chooseBelowBand &&
                                    bottomProgressRenderable &&
                                    !bottomProgress.gameObject.activeSelf;
            sb.AppendLine("DownloadProgress: underContent=" + (bottomProgress != null && content != null && bottomProgress.parent == content)
                + " slider=" + (bottomSlider != null) + " sharesArrowRow=" + progressOnArrowRow
                + " betweenArrows=" + progressBetweenArrows
                + " chooseBelowBand=" + chooseBelowBand + " renderable=" + bottomProgressRenderable + " activeSelf="
                + (bottomProgress != null && bottomProgress.gameObject.activeSelf) + " (expected centered between arrows, hidden when idle)");
            if (!bottomProgressOk)
                errors.Add("DownloadProgress must be a hidden, visibly renderable Slider under Content centered on the arrow row between the arrows, with Choose on its own row below the arrow/progress band.");
            Transform overLoadingNode = FindByName(prefab.transform, "OverlayLoading");
            if (overLoadingNode == null) errors.Add("node 'OverlayLoading' not found.");
            else if (FindByName(overLoadingNode, "DownloadProgress") != null)
                errors.Add("OverlayLoading still contains a legacy DownloadProgress slider.");

            Transform cancel = FindByName(bottom != null ? bottom : prefab.transform, "CancelButton");
            sb.AppendLine("CancelButton: activeSelf=" + (cancel != null && cancel.gameObject.activeSelf)
                + " (expected False — Back/Close hides the selector)");
            if (cancel == null) errors.Add("CancelButton not found.");
            else if (cancel.gameObject.activeSelf) errors.Add("CancelButton must start hidden; Back/Close closes the selector.");

            Transform close = FindByName(prefab.transform, "CloseButton");
            Transform profileThumb = close != null ? FindByName(close, "ProfileThumb") : null;
            bool hasMask = close != null && close.GetComponent<Mask>() != null;
            sb.AppendLine("ProfileThumb: found=" + (profileThumb != null) + " activeSelf="
                + (profileThumb != null && profileThumb.gameObject.activeSelf)
                + " CloseButtonMask=" + hasMask + " (expected hidden child clipped by CloseButton Mask)");
            if (close == null) errors.Add("CloseButton not found.");
            if (profileThumb == null) errors.Add("CloseButton is missing the ProfileThumb thumbnail slot.");
            else if (profileThumb.gameObject.activeSelf) errors.Add("ProfileThumb must start hidden until an avatar is selected.");
            if (close != null && !hasMask) errors.Add("CloseButton is missing the circular Mask for the profile thumbnail.");

            sb.AppendLine();
            sb.AppendLine(errors.Count == 0 ? "RESULT: ALL CHECKS PASSED" : "RESULT: " + errors.Count + " PROBLEM(S)");
            foreach (string e in errors) sb.AppendLine(" - " + e);

            Directory.CreateDirectory(ReportDir);
            File.WriteAllText(Path.Combine(ReportDir, "validate.txt"), sb.ToString());
            Debug.Log("[SelectorCapture]\n" + sb);
            EditorUtility.DisplayDialog("Selector Capture — Validate",
                errors.Count == 0 ? "ALL CHECKS PASSED (report: " + ReportDir + "/validate.txt)" :
                errors.Count + " problem(s) found (report: " + ReportDir + "/validate.txt)", "OK");
        }

        static void CheckButtonLayout(Transform bottom, string name, List<string> errors, StringBuilder sb)
        {
            Transform button = FindByName(bottom, name);
            if (button == null) { errors.Add(name + " not found."); return; }
            var le = button.GetComponent<LayoutElement>();
            sb.AppendLine("  " + name + ": LayoutElement=" + (le != null)
                + (le != null ? " flexibleWidth=" + le.flexibleWidth + " minHeight=" + le.minHeight : string.Empty));
            if (le == null) errors.Add(name + " is missing LayoutElement (buttons cannot share the bar proportionally).");
        }

        static string NodePath(Transform t)
        {
            var sb = new StringBuilder(t.name);
            Transform cur = t;
            while (cur.parent != null) { cur = cur.parent; sb.Insert(0, cur.name + "/"); }
            return sb.ToString();
        }
    }
}