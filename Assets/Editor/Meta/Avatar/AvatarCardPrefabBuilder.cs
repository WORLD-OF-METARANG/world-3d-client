using System;
using System.IO;
using System.Reflection;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using RTLTMPro;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// Creates the reusable AvatarCard.prefab used by MetaAvatarSelectorUI.
    ///
    /// Menu: Tools ▸ Meta Avatar ▸ Create Avatar Card Prefab
    ///
    /// The generated prefab is self-contained: RectTransform + background Image + Button +
    /// AvatarThumbnail Image + AvatarName (RTLTextMeshPro) + AvatarId (TMP_Text) +
    /// SelectedIndicator + optional LoadingIndicator + AvatarCardUI, with every serialized
    /// reference wired. It can be assigned directly to MetaAvatarSelectorUI.avatarCardPrefab.
    ///
    /// Safety: the interactive menu never overwrites an existing prefab without confirmation.
    /// The *Batch methods are explicit automation entry points and may overwrite.
    /// </summary>
    public static class AvatarCardPrefabBuilder
    {
        public const string PrefabPath = "Assets/Prefab/UI/Avatar/AvatarCard.prefab";
        public const string MenuPath = "Tools/Meta Avatar/Create Avatar Card Prefab";

        private const string PersianFontPath = "Assets/Font/Digi Lalezar Plus Unity SDF.asset";
        private const string LatinFontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";
        private const string GrpcSelectorScenePath = "Assets/Scenes/Grpc/Avatar Selector.unity";

        //* The card frames come from the supplied Avatar Select sheets. The model is tinted
        //* white so the sprite art is shown unchanged; selection swaps in the glow frame.
        private static readonly Color CardBackground = Color.white;
        private static readonly Color CardSelectedBackground = Color.white;
        private static readonly Color CardFocusedBackground = Color.white;
        private static readonly Color CardFocusGlow = new Color(0.66f, 0.45f, 1f, 0.6f);
        private static readonly Color Primary = new Color(0.486f, 0.302f, 1f, 1f);
        private static readonly Color TextColor = new Color(1f, 1f, 1f, 1f);
        private static readonly Color MutedTextColor = new Color(1f, 1f, 1f, 0.55f);
        private static readonly Color LoadingBackground = new Color(0.02f, 0.02f, 0.03f, 0.72f);
        private static readonly Color NameBandColor = new Color(0.03f, 0.04f, 0.07f, 0.68f);

        private const float CardWidth = 440f;
        private const float CardHeight = 586f;

        [MenuItem(MenuPath, false, 10)]
        public static GameObject CreateAvatarCardPrefab()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[AvatarCardPrefabBuilder] Disabled in Play Mode to protect scene state.");
                return null;
            }

            if (AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) != null)
            {
                bool overwrite = EditorUtility.DisplayDialog(
                    "Avatar Card Prefab",
                    "'" + PrefabPath + "' already exists.\n\nOverwrite it with a freshly generated AvatarCard prefab?",
                    "Overwrite",
                    "Cancel");

                if (!overwrite)
                {
                    Debug.Log("[AvatarCardPrefabBuilder] Existing prefab kept: " + PrefabPath);
                    return AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
                }
            }

            return BuildInternal(overwriteExisting: true);
        }

        /// <summary>
        /// Explicit batch entry point: creates/overwrites the prefab without a dialog.
        /// Intended for CI/editor automation (never called by runtime code).
        /// </summary>
        public static void CreateAvatarCardPrefabBatch()
        {
            BuildInternal(overwriteExisting: true);
        }

        /// <summary>Batch entry point used by the project setup: create prefab + wire selector scene.</summary>
        public static void GenerateAndWireForAutomation()
        {
            GameObject prefab = BuildInternal(overwriteExisting: true);
            if (prefab == null) return;
            WireAvatarCardIntoSelectorScenes();
        }

        [MenuItem("Tools/Meta Avatar/Wire Avatar Card Into Avatar Selector Scenes", false, 11)]
        public static void WireAvatarCardIntoSelectorScenes()
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[AvatarCardPrefabBuilder] Disabled in Play Mode to protect scene state.");
                return;
            }

            AvatarSelectArtSlices.EnsureGenerated();

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab == null)
            {
                Debug.LogWarning("[AvatarCardPrefabBuilder] " + PrefabPath + " does not exist. Run '" + MenuPath + "' first.");
                return;
            }

            AvatarCardUI card = prefab.GetComponent<AvatarCardUI>();
            if (card == null)
            {
                Debug.LogError("[AvatarCardPrefabBuilder] " + PrefabPath + " has no AvatarCardUI component.");
                return;
            }

            if (!File.Exists(GrpcSelectorScenePath))
            {
                Debug.LogWarning("[AvatarCardPrefabBuilder] Selector scene not found: " + GrpcSelectorScenePath);
                return;
            }

            WireSelectorScene(GrpcSelectorScenePath, card);
        }

        private static void WireSelectorScene(string scenePath, AvatarCardUI card)
        {
            Scene scene = default;
            bool openedHere = false;

            try
            {
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    Scene loaded = SceneManager.GetSceneAt(i);
                    if (string.Equals(loaded.path, scenePath, StringComparison.OrdinalIgnoreCase))
                    {
                        scene = loaded;
                        break;
                    }
                }

                if (!scene.IsValid())
                {
                    scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                    openedHere = true;
                }

                MetaAvatarSelectorUI selector = null;
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    selector = root.GetComponentInChildren<MetaAvatarSelectorUI>(true);
                    if (selector != null) break;
                }

                if (selector == null)
                {
                    Debug.LogWarning("[AvatarCardPrefabBuilder] No MetaAvatarSelectorUI found in '" + scenePath + "'.");
                    return;
                }

                var so = new SerializedObject(selector);
                bool changed = false;

                changed |= SetObject(so, "avatarCardPrefab", card);
                changed |= SetObject(so, "defaultThumbnail", AvatarSelectArtSlices.Load("AvatarFallback"));
                changed |= SetBool(so, "includeLocalSkin", true);
                changed |= SetFloat(so, "cardWidth", CardWidth);
                changed |= SetFloat(so, "cardHeight", CardHeight);
                changed |= SetFloat(so, "horizontalSpacing", 28f);
                changed |= SetFloat(so, "carouselAnimationDuration", 0.32f);
                changed |= SetFloat(so, "sidePadding", 24f);
                changed |= SetBool(so, "showAdjacentCards", true);
                changed |= SetFloat(so, "focusedCardScale", 1.06f);
                changed |= SetFloat(so, "adjacentCardScale", 0.82f);
                changed |= SetFloat(so, "successTransitionDelay", 2f);
                changed |= SetString(so, "nextSceneAfterApply", "Lobby 1 WebGL");

                // A scene saved before a serialized field was added keeps its old YAML until it is
                // written again. In that case FindProperty already reports the field with its
                // default value, so every setter above returns "unchanged" and the save below would
                // be skipped forever. Detect stale carousel serialization and force a rewrite.
                string absoluteScenePath = Path.GetFullPath(
                    Path.Combine(Application.dataPath, "..", scenePath));
                string sceneText = File.ReadAllText(absoluteScenePath);
                bool staleSerialization = !sceneText.Contains("cardWidth") ||
                                          !sceneText.Contains("showAdjacentCards") ||
                                          !sceneText.Contains("focusedCardScale") ||
                                          !sceneText.Contains("nextSceneAfterApply");
                changed |= staleSerialization;

                if (changed)
                {
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorSceneManager.MarkSceneDirty(scene);
                    EditorSceneManager.SaveScene(scene);
                    Debug.Log("[AvatarCardPrefabBuilder] Wired AvatarCard prefab into '" + scenePath + "'.");
                }
                else
                {
                    Debug.Log("[AvatarCardPrefabBuilder] '" + scenePath + "' already references " + PrefabPath + ".");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError("[AvatarCardPrefabBuilder] Wiring '" + scenePath + "' failed: " + ex.Message + "\n" + ex.StackTrace);
            }
            finally
            {
                if (openedHere && scene.IsValid())
                    EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static bool SetObject(SerializedObject so, string propertyName, UnityEngine.Object value)
        {
            SerializedProperty property = so.FindProperty(propertyName);
            if (property == null) return false;

            if (property.objectReferenceValue == value) return false;
            property.objectReferenceValue = value;
            return true;
        }

        private static bool SetBool(SerializedObject so, string propertyName, bool value)
        {
            SerializedProperty property = so.FindProperty(propertyName);
            if (property == null || property.boolValue == value) return false;
            property.boolValue = value;
            return true;
        }

        private static bool SetInt(SerializedObject so, string propertyName, int value)
        {
            SerializedProperty property = so.FindProperty(propertyName);
            if (property == null || property.intValue == value) return false;
            property.intValue = value;
            return true;
        }

        /// <summary>
        /// Sets an int that may not exist yet in an older scene serialization (for example a
        /// padding field added after the scene was saved). SerializedObject cannot materialize
        /// a field that has no serialized entry, so the private field is set directly and the
        /// caller treats it as changed, forcing a scene save that writes the new field.
        /// </summary>
        private static bool SetIntOrField(SerializedObject so, UnityEngine.Object target, string fieldName, int value)
        {
            SerializedProperty property = so.FindProperty(fieldName);
            if (property != null)
            {
                if (property.intValue == value) return false;
                property.intValue = value;
                return true;
            }

            FieldInfo field = target.GetType().GetField(fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field == null || field.FieldType != typeof(int)) return false;

            field.SetValue(target, value);
            EditorUtility.SetDirty(target);
            return true;
        }

        private static bool SetFloat(SerializedObject so, string propertyName, float value)
        {
            SerializedProperty property = so.FindProperty(propertyName);
            if (property == null || Mathf.Approximately(property.floatValue, value)) return false;
            property.floatValue = value;
            return true;
        }

        private static bool SetString(SerializedObject so, string propertyName, string value)
        {
            SerializedProperty property = so.FindProperty(propertyName);
            if (property == null || string.Equals(property.stringValue, value, StringComparison.Ordinal))
                return false;
            property.stringValue = value;
            return true;
        }

        private static bool SetVector2(SerializedObject so, string propertyName, Vector2 value)
        {
            SerializedProperty property = so.FindProperty(propertyName);
            if (property == null) return false;
            if (Vector2.SqrMagnitude(property.vector2Value - value) < 0.0001f) return false;
            property.vector2Value = value;
            return true;
        }

        private static GameObject BuildInternal(bool overwriteExisting)
        {
            GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (existing != null && !overwriteExisting)
            {
                Debug.LogWarning("[AvatarCardPrefabBuilder] '" + PrefabPath + "' already exists. " +
                                 "Use the menu (which asks for confirmation) or CreateAvatarCardPrefabBatch explicitly.");
                return existing;
            }

            EnsureFolder("Assets/Prefab/UI/Avatar");
            AvatarSelectArtSlices.EnsureGenerated();

            var root = new GameObject("AvatarCard", typeof(RectTransform));
            try
            {
                BuildHierarchy(root);

                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                if (prefab == null)
                {
                    Debug.LogError("[AvatarCardPrefabBuilder] Failed to save " + PrefabPath);
                    return null;
                }

                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                GameObject saved = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
                if (saved != null)
                {
                    Selection.activeObject = saved;
                    EditorGUIUtility.PingObject(saved);
                }

                Debug.Log("[AvatarCardPrefabBuilder] Created " + PrefabPath +
                          " (AvatarCardUI + Button + AvatarThumbnail + AvatarName + AvatarId + SelectedIndicator + LoadingIndicator). " +
                          "Assign it to MetaAvatarSelectorUI ▸ Avatar Cards ▸ Avatar Card Prefab.");
                return saved;
            }
            catch (Exception ex)
            {
                Debug.LogError("[AvatarCardPrefabBuilder] Creating the prefab failed: " + ex.Message + "\n" + ex.StackTrace);
                return null;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static void BuildHierarchy(GameObject root)
        {
            RectTransform rootRect = root.GetComponent<RectTransform>();
            rootRect.sizeDelta = new Vector2(CardWidth, CardHeight);
            rootRect.anchorMin = new Vector2(0.5f, 0.5f);
            rootRect.anchorMax = new Vector2(0.5f, 0.5f);
            rootRect.pivot = new Vector2(0.5f, 0.5f);

            Image background = root.AddComponent<Image>();
            background.color = CardBackground;
            background.raycastTarget = true;
            Sprite frame = AvatarSelectArtSlices.Load("CardFrame");
            if (frame != null)
            {
                background.sprite = frame;
                background.type = Image.Type.Sliced;
            }

            CanvasGroup canvasGroup = root.AddComponent<CanvasGroup>();
            canvasGroup.alpha = 1f;
            canvasGroup.interactable = true;
            canvasGroup.blocksRaycasts = true;

            Button button = root.AddComponent<Button>();
            button.targetGraphic = background;
            button.transition = Selectable.Transition.ColorTint;
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1f, 0.97f, 1f, 1f);
            colors.pressedColor = new Color(0.92f, 0.88f, 1f, 1f);
            colors.selectedColor = Color.white;
            colors.disabledColor = new Color(1f, 1f, 1f, 0.5f);
            button.colors = colors;
            Navigation navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            AvatarCardUI card = root.AddComponent<AvatarCardUI>();

            Image thumbnail = CreateImage("AvatarThumbnail", root.transform, Vector2.zero,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero);
            StretchWithMargins(thumbnail.rectTransform, 26f, 98f, 26f, 26f);
            thumbnail.color = Color.white;
            thumbnail.preserveAspect = true;
            thumbnail.raycastTarget = false;

            // Selection glow frame: the artwork is a complete rounded frame, so it is drawn
            // over the thumbnail and under the name band only while this card is selected.
            Image selectedFrame = CreateImage("SelectedFrame", root.transform, Vector2.zero,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero);
            StretchWithMargins(selectedFrame.rectTransform, -6f, -6f, -6f, -6f);
            selectedFrame.color = Color.white;
            selectedFrame.raycastTarget = false;
            Sprite selectedSprite = AvatarSelectArtSlices.Load("CardFrameSelected");
            if (selectedSprite != null)
            {
                selectedFrame.sprite = selectedSprite;
                selectedFrame.type = Image.Type.Sliced;
            }

            Image nameBand = CreateImage("NameBand", root.transform, Vector2.zero,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), Vector2.zero);
            SetStretchBand(nameBand.rectTransform, 30f, 30f, 22f, 94f);
            nameBand.color = NameBandColor;
            nameBand.raycastTarget = false;
            Sprite namePill = AvatarSelectArtSlices.Load("NamePill");
            if (namePill != null)
            {
                nameBand.sprite = namePill;
                nameBand.type = Image.Type.Sliced;
            }

            RTLTextMeshPro nameText = CreateRtlText("AvatarName", root.transform, "نام آواتار", 26,
                TextAlignmentOptions.Center, TextColor);
            SetStretchBand(nameText.rectTransform, 44f, 44f, 34f, 82f);
            nameText.enableWordWrapping = false;
            nameText.overflowMode = TextOverflowModes.Ellipsis;

            TextMeshProUGUI idText = CreateLatinText("AvatarId", root.transform, "ID: 0000", 13,
                TextAlignmentOptions.Center, MutedTextColor);
            SetStretchBand(idText.rectTransform, 16f, 16f, 4f, 26f);
            idText.gameObject.SetActive(false);

            Image selected = CreateImage("SelectedIndicator", root.transform, new Vector2(54f, 54f),
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-22f, -18f));
            selected.color = Color.white;
            selected.raycastTarget = false;
            selected.preserveAspect = true;
            Sprite check = AvatarSelectArtSlices.Load("Check");
            if (check != null) selected.sprite = check;

            Image loading = CreateImage("LoadingIndicator", root.transform, new Vector2(116f, 34f),
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(22f, -18f));
            loading.color = LoadingBackground;
            loading.raycastTarget = false;

            TextMeshProUGUI loadingText = CreateLatinText("LoadingText", loading.transform, "...", 14,
                TextAlignmentOptions.Center, TextColor);
            Stretch(loadingText.rectTransform);
            loading.gameObject.SetActive(false);

            selected.gameObject.SetActive(false);
            selectedFrame.gameObject.SetActive(false);

            WireAvatarCard(card, background, button, canvasGroup, thumbnail, nameText, idText, selected,
                selectedFrame.gameObject, loading.gameObject);
        }

        private static void WireAvatarCard(
            AvatarCardUI card,
            Image background,
            Button button,
            CanvasGroup canvasGroup,
            Image thumbnail,
            RTLTextMeshPro nameText,
            TMP_Text idText,
            Image selectedIndicator,
            GameObject selectedFrame,
            GameObject loadingIndicator)
        {
            var so = new SerializedObject(card);
            SetObject(so, "background", background);
            SetObject(so, "selectButton", button);
            SetObject(so, "canvasGroup", canvasGroup);
            SetObject(so, "avatarThumbnail", thumbnail);
            SetObject(so, "avatarName", nameText);
            SetObject(so, "avatarId", idText);
            SetObject(so, "selectedIndicator", selectedIndicator);
            SetObject(so, "selectedFrame", selectedFrame);
            SetObject(so, "loadingIndicator", loadingIndicator);

            SerializedProperty normal = so.FindProperty("normalBackgroundColor");
            if (normal != null) normal.colorValue = CardBackground;
            SerializedProperty selected = so.FindProperty("selectedBackgroundColor");
            if (selected != null) selected.colorValue = CardSelectedBackground;
            SerializedProperty focused = so.FindProperty("focusedBackgroundColor");
            if (focused != null) focused.colorValue = CardFocusedBackground;
            SerializedProperty focusGlow = so.FindProperty("focusGlowColor");
            if (focusGlow != null) focusGlow.colorValue = CardFocusGlow;

            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static Image CreateImage(string name, Transform parent, Vector2 size, Vector2 anchor, Vector2 pivot, Vector2 position)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            go.transform.SetParent(parent, false);

            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = anchor;
            rect.anchorMax = anchor;
            rect.pivot = pivot;
            rect.sizeDelta = size;
            rect.anchoredPosition = position;
            rect.localRotation = Quaternion.identity;
            rect.localScale = Vector3.one;

            return go.GetComponent<Image>();
        }

        private static RTLTextMeshPro CreateRtlText(string name, Transform parent, string text, int fontSize,
            TextAlignmentOptions alignment, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer));
            go.transform.SetParent(parent, false);

            RTLTextMeshPro tmp = go.AddComponent<RTLTextMeshPro>();
            TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(PersianFontPath);
            if (font != null) tmp.font = font;
            tmp.fontSize = fontSize;
            tmp.alignment = alignment;
            tmp.color = color;
            tmp.raycastTarget = false;
            tmp.Farsi = true;
            tmp.ForceFix = true;
            tmp.FixTags = true;
            tmp.PreserveNumbers = false;
            tmp.text = text;
            tmp.UpdateText();

            RectTransform rect = tmp.rectTransform;
            rect.localRotation = Quaternion.identity;
            rect.localScale = Vector3.one;
            return tmp;
        }

        private static TextMeshProUGUI CreateLatinText(string name, Transform parent, string text, int fontSize,
            TextAlignmentOptions alignment, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer));
            go.transform.SetParent(parent, false);

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(LatinFontPath);
            if (font == null) font = TMP_Settings.defaultFontAsset;
            if (font != null) tmp.font = font;
            tmp.fontSize = fontSize;
            tmp.alignment = alignment;
            tmp.color = color;
            tmp.raycastTarget = false;
            tmp.text = text;

            RectTransform rect = tmp.rectTransform;
            rect.localRotation = Quaternion.identity;
            rect.localScale = Vector3.one;
            return tmp;
        }

        private static void SetStretchBand(RectTransform rect, float left, float right, float bottom, float top)
        {
            if (rect == null) return;
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(1f, 0f);
            rect.pivot = new Vector2(0.5f, 0f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, top);
        }

        private static void StretchWithMargins(RectTransform rect, float left, float bottom, float right, float top)
        {
            if (rect == null) return;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
            rect.localRotation = Quaternion.identity;
            rect.localScale = Vector3.one;
        }

        private static void Stretch(RectTransform rect)
        {
            if (rect == null) return;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.localRotation = Quaternion.identity;
            rect.localScale = Vector3.one;
        }

        private static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;

            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            string leaf = Path.GetFileName(folder);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, leaf);
        }
    }
}
