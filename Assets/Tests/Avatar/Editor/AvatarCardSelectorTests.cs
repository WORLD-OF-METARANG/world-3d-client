using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using RTLTMPro;
using Object = UnityEngine.Object;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// EditMode coverage for the prefab-based avatar card and the dynamic selector list.
    /// These tests avoid the live API and thumbnails (entries carry no ThumbnailUri), so
    /// they are deterministic and offline.
    /// </summary>
    public class AvatarCardSelectorTests
    {
        const string CardPrefabPath = "Assets/Prefab/UI/Avatar/AvatarCard.prefab";
        const string SelectorPrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";

        readonly List<GameObject> created = new List<GameObject>();
        readonly List<Object> ownedAssets = new List<Object>();
        readonly HashSet<int> preexistingSelectorRoots = new HashSet<int>();

        [SetUp]
        public void SetUp()
        {
            // Record selector roots that were already in the scene before this test so the
            // teardown never destroys another test's content.
            preexistingSelectorRoots.Clear();
            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform != null && transform.parent == null && transform.name == "AvatarSelector_Mobile")
                    preexistingSelectorRoots.Add(transform.gameObject.GetInstanceID());
            }
        }

        [TearDown]
        public void TearDown()
        {
            // The selector instantiates its mobile prefab as a scene root (it must not be
            // parented under the component host), so remove those roots explicitly.
            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform == null || transform.parent != null || transform.name != "AvatarSelector_Mobile")
                    continue;

                if (!preexistingSelectorRoots.Contains(transform.gameObject.GetInstanceID()))
                    Object.DestroyImmediate(transform.gameObject);
            }
            preexistingSelectorRoots.Clear();

            for (int i = created.Count - 1; i >= 0; i--)
            {
                if (created[i] != null)
                    Object.DestroyImmediate(created[i]);
            }
            created.Clear();

            for (int i = ownedAssets.Count - 1; i >= 0; i--)
            {
                if (ownedAssets[i] != null)
                    Object.DestroyImmediate(ownedAssets[i]);
            }
            ownedAssets.Clear();
        }

        [Test]
        public void AvatarCardPrefab_HasRequiredHierarchyAndWiring()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPrefabPath);
            Assert.IsNotNull(prefab, "AvatarCard.prefab must exist at " + CardPrefabPath +
                                     ". Run Tools ▸ Meta Avatar ▸ Create Avatar Card Prefab.");

            Assert.IsNotNull(prefab.GetComponent<RectTransform>(), "AvatarCard root needs a RectTransform.");
            Assert.IsNotNull(prefab.GetComponent<Image>(), "AvatarCard root needs a background Image.");
            Assert.IsNotNull(prefab.GetComponent<Button>(), "AvatarCard root needs a Select Button.");
            AvatarCardUI card = prefab.GetComponent<AvatarCardUI>();
            Assert.IsNotNull(card, "AvatarCard root needs AvatarCardUI.");

            Assert.IsNotNull(prefab.transform.Find("AvatarThumbnail")?.GetComponent<Image>(), "AvatarThumbnail Image is required.");
            Assert.IsNotNull(prefab.transform.Find("AvatarName")?.GetComponent<RTLTextMeshPro>(), "AvatarName RTLTextMeshPro is required.");
            Assert.IsNotNull(prefab.transform.Find("AvatarId")?.GetComponent<TMP_Text>(), "AvatarId TMP_Text is required.");
            Assert.IsNotNull(prefab.transform.Find("SelectedIndicator")?.GetComponent<Image>(), "SelectedIndicator Image is required.");
            Assert.IsNotNull(prefab.transform.Find("LoadingIndicator"), "LoadingIndicator is required.");

            Assert.IsTrue(prefab.transform.Find("AvatarThumbnail").GetComponent<Image>().preserveAspect,
                "AvatarThumbnail must preserve the image aspect.");

            var so = new SerializedObject(card);
            AssertSerializedReference(so, "background");
            AssertSerializedReference(so, "selectButton");
            AssertSerializedReference(so, "avatarThumbnail");
            AssertSerializedReference(so, "avatarName");
            AssertSerializedReference(so, "avatarId");
            AssertSerializedReference(so, "selectedIndicator");
            AssertSerializedReference(so, "loadingIndicator");
            Assert.IsNotNull(so.FindProperty("focusedBackgroundColor"));
            Assert.IsNotNull(so.FindProperty("focusGlowColor"));
        }

        [UnityTest]
        public IEnumerator AvatarCard_BindSelectLoadingAndInteractable_WorkWithoutDuplicateListeners()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPrefabPath);
            Assert.IsNotNull(prefab, "AvatarCard.prefab is missing.");

            var host = new GameObject("AvatarCardTestHost", typeof(RectTransform));
            created.Add(host);

            GameObject cardGo = Object.Instantiate(prefab, host.transform, false);
            AvatarCardUI card = cardGo.GetComponent<AvatarCardUI>();
            Assert.IsNotNull(card);

            int clicks = 0;
            string clickedId = null;
            var entry = new AvatarCatalogEntry
            {
                ProductId = "1001",
                DisplayName = "آواتار تست",
                ThumbnailUri = null
            };

            Action<string> callback = id => { clicks++; clickedId = id; };

            card.Bind(entry, null, callback);
            card.Bind(entry, null, callback); // must not stack a second listener

            RTLTextMeshPro name = cardGo.transform.Find("AvatarName").GetComponent<RTLTextMeshPro>();
            TMP_Text id = cardGo.transform.Find("AvatarId").GetComponent<TMP_Text>();
            Image selected = cardGo.transform.Find("SelectedIndicator").GetComponent<Image>();
            GameObject loading = cardGo.transform.Find("LoadingIndicator").gameObject;

            Assert.AreEqual(entry.DisplayName, name.OriginalText, "RTL name should keep the raw Persian text.");
            Assert.AreEqual("ID: 1001", id.text);
            Assert.IsFalse(selected.gameObject.activeSelf, "A freshly bound card starts unselected.");
            Assert.IsFalse(loading.activeSelf, "A freshly bound card is not loading.");

            card.SetSelected(true);
            Assert.IsTrue(selected.gameObject.activeSelf);
            card.SetSelected(false);
            Assert.IsFalse(selected.gameObject.activeSelf);

            card.SetLoading(true);
            Assert.IsTrue(loading.activeSelf);
            card.SetLoading(false);
            Assert.IsFalse(loading.activeSelf);

            Button button = cardGo.GetComponent<Button>();
            button.onClick.Invoke();
            Assert.AreEqual(1, clicks, "One bind must register exactly one listener; repeated Bind must not duplicate it.");
            Assert.AreEqual("1001", clickedId);

            card.SetInteractable(false);
            Assert.IsFalse(button.interactable);
            button.onClick.Invoke();
            Assert.AreEqual(1, clicks, "A non-interactable card must not emit a selection callback.");

            card.SetInteractable(true);
            button.onClick.Invoke();
            Assert.AreEqual(2, clicks);

            // Missing display name and thumbnail URL are safe.
            card.Bind(new AvatarCatalogEntry { ProductId = "42" }, null, callback);
            Assert.AreEqual("42", name.OriginalText);
            Assert.AreEqual("ID: 42", id.text);

            card.SetIdDisplay("Local Skin");
            Assert.AreEqual("Local Skin", id.text);

            yield return null;
        }

        [UnityTest]
        public IEnumerator Selector_RendersExactlyOneProductCardPerApiEntry_AndRefreshesCleanly()
        {
            GameObject selectorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SelectorPrefabPath);
            Assert.IsNotNull(selectorPrefab, "AvatarSelector_Mobile.prefab is missing.");
            GameObject cardPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPrefabPath);
            Assert.IsNotNull(cardPrefab, "AvatarCard.prefab is missing.");

            var host = new GameObject("MetaAvatarSelectorTestHost");
            created.Add(host);

            MetaAvatarSelectorUI selector = host.AddComponent<MetaAvatarSelectorUI>();
            TestMeta3dCatalog catalog = host.AddComponent<TestMeta3dCatalog>();
            catalog.EntryCount = 12;

            var so = new SerializedObject(selector);
            so.FindProperty("mobileSelectorPrefab").objectReferenceValue = selectorPrefab;
            so.FindProperty("avatarCardPrefab").objectReferenceValue = cardPrefab.GetComponent<AvatarCardUI>();
            so.FindProperty("catalogProvider").objectReferenceValue = catalog;
            so.FindProperty("includeLocalSkin").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            yield return RunShow(selector);

            AvatarCardUI[] cards = FindRenderedCards();
            Assert.AreEqual(13, cards.Length, "12 API products + 1 local Skin card.");
            Assert.AreEqual(12, CountProductCards(cards));
            Assert.AreEqual(1, CountLocalSkinCards(cards));

            GameObject panel = cards[0].transform.root.gameObject;
            Transform scrollTransform = FindChild(panel.transform, "ScrollRect");
            Assert.IsNotNull(scrollTransform);
            ScrollRect scroll = scrollTransform.GetComponent<ScrollRect>();
            Assert.IsNotNull(scroll);
            Assert.IsTrue(scroll.horizontal);
            Assert.IsFalse(scroll.vertical);
            Assert.IsNotNull(scroll.viewport.GetComponent<RectMask2D>());
            Assert.IsNull(scroll.viewport.GetComponent<Mask>());
            Assert.IsNotNull(scroll.content.GetComponent<HorizontalLayoutGroup>());
            Assert.IsNull(scroll.content.GetComponent<GridLayoutGroup>());
            Button previous = FindChild(panel.transform, "PreviousButton").GetComponent<Button>();
            Button next = FindChild(panel.transform, "NextButton").GetComponent<Button>();
            Assert.AreEqual(Vector2.zero, scroll.viewport.anchorMin);
            Assert.AreEqual(Vector2.one, scroll.viewport.anchorMax);
            Assert.AreEqual(scrollTransform, previous.transform.parent);
            Assert.AreEqual(scrollTransform, next.transform.parent);
            AvatarCardUI[] carouselCards = scroll.content.GetComponentsInChildren<AvatarCardUI>(false);
            Assert.AreEqual(13, carouselCards.Length);
            Assert.AreEqual(1, selector.CurrentCardIndex,
                "The first real catalog product must be centered; the empty local Skin card stays available at index zero.");
            Assert.IsTrue(previous.interactable);
            Assert.IsTrue(next.interactable);
            Assert.IsTrue(new SerializedObject(selector).FindProperty("showAdjacentCards").boolValue,
                "The carousel must show adjacent cards.");
            Assert.IsTrue(carouselCards[1].IsFocused);
            Assert.IsTrue(carouselCards[1].GetComponent<Outline>().enabled,
                "The centered card must have a visible focus glow.");

            FieldInfo selectButtonField = typeof(MetaAvatarSelectorUI).GetField(
                "selectButton", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(selectButtonField);
            Button chooseButton = (Button)selectButtonField.GetValue(selector);
            Assert.IsNotNull(chooseButton);
            Assert.IsTrue(chooseButton.gameObject.activeSelf,
                "The selector must bind the visible Choose button, not the inactive legacy BottomBar button.");
            Assert.AreEqual(0, chooseButton.onClick.GetPersistentEventCount(),
                "Choose is bound once by the active selector, not through a duplicate persistent relay.");

            FieldInfo selectedId = typeof(MetaAvatarSelectorUI).GetField(
                "selectedId", BindingFlags.Instance | BindingFlags.NonPublic);
            selectedId.SetValue(selector, "stale-product-id");
            chooseButton.onClick.Invoke();
            Assert.AreEqual(carouselCards[1].AvatarId, selectedId.GetValue(selector),
                "The runtime-bound Choose click must synchronize selection to the centered card.");

            next.onClick.Invoke();
            Assert.AreEqual(2, selector.CurrentCardIndex, "One click advances exactly one card.");
            Assert.IsTrue(carouselCards[2].IsFocused);
            Assert.IsFalse(carouselCards[1].IsFocused);
            Assert.IsTrue(carouselCards[2].IsSelected,
                "The checkmark must follow the centered card during navigation.");
            Assert.IsFalse(carouselCards[1].IsSelected);
            Assert.Greater(carouselCards[2].transform.localScale.x, carouselCards[1].transform.localScale.x,
                "The centered card must be larger than its adjacent card.");
            next.onClick.Invoke();
            Assert.AreEqual(3, selector.CurrentCardIndex, "Navigation listeners must not be duplicated.");
            previous.onClick.Invoke();
            Assert.AreEqual(2, selector.CurrentCardIndex);

            MethodInfo syncSelection = typeof(MetaAvatarSelectorUI).GetMethod(
                "SyncSelectionToFocusedCard", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(syncSelection);
            Assert.IsTrue((bool)syncSelection.Invoke(selector, new object[] { null }));
            Assert.AreEqual(carouselCards[2].AvatarId, selectedId.GetValue(selector),
                "Confirm must make the centered card's product ID the apply target.");
            Assert.IsTrue(carouselCards[2].IsSelected, "Confirm must show the selected-card checkmark.");
            Assert.IsFalse(carouselCards[1].IsSelected);

            EventTrigger dragTrigger = scrollTransform.GetComponent<EventTrigger>();
            Assert.IsNotNull(dragTrigger, "The carousel must handle pointer/touch drag events.");
            int beginDragCount = 0;
            int endDragCount = 0;
            foreach (EventTrigger.Entry entry in dragTrigger.triggers)
            {
                if (entry.eventID == EventTriggerType.BeginDrag) beginDragCount++;
                if (entry.eventID == EventTriggerType.EndDrag) endDragCount++;
            }
            Assert.AreEqual(1, beginDragCount);
            Assert.AreEqual(1, endDragCount);

            carouselCards[12].SelectionButton.onClick.Invoke();
            Assert.AreEqual(12, selector.CurrentCardIndex, "Selecting a hidden card must navigate to it.");
            Assert.IsFalse(next.interactable, "Next is disabled on the last card.");
            selector.GoToNextAvatar();
            Assert.AreEqual(12, selector.CurrentCardIndex, "Navigation cannot pass the last card.");
            selector.GoToPreviousAvatar();
            Assert.AreEqual(11, selector.CurrentCardIndex);

            yield return RunShow(selector);
            Assert.AreEqual(1, selector.CurrentCardIndex,
                "Refresh returns to the first real product card without a stale index.");

            // Re-opening/refreshing must replace the list, never append duplicates.
            yield return RunShow(selector);
            cards = FindRenderedCards();
            Assert.AreEqual(13, cards.Length, "A second ShowAsync must not create duplicate cards.");
            Assert.AreEqual(12, CountProductCards(cards));

            // Zero API entries still leaves exactly the local Skin card.
            catalog.EntryCount = 0;
            yield return RunShow(selector);
            cards = FindRenderedCards();
            Assert.AreEqual(1, cards.Length, "Zero API entries => only the local Skin card.");
            Assert.AreEqual(1, CountLocalSkinCards(cards));
            Assert.AreEqual(0, selector.CurrentCardIndex);
            Assert.IsFalse(previous.interactable);
            Assert.IsFalse(next.interactable);
            selector.GoToNextAvatar();
            selector.GoToPreviousAvatar();
            Assert.AreEqual(0, selector.CurrentCardIndex, "A single card remains at index zero.");

            // One entry => one product card + local Skin.
            catalog.EntryCount = 1;
            yield return RunShow(selector);
            cards = FindRenderedCards();
            Assert.AreEqual(2, cards.Length);
            Assert.AreEqual(1, CountProductCards(cards));

            selector.GoToAvatar(99);
            Assert.AreEqual(1, selector.CurrentCardIndex, "Index is clamped to the last card.");
            selector.GoToAvatar(-10);
            Assert.AreEqual(0, selector.CurrentCardIndex, "Index is clamped to the first card.");

            so.FindProperty("includeLocalSkin").boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();
            catalog.EntryCount = 0;
            yield return RunShow(selector);
            Assert.AreEqual(0, FindRenderedCards().Length, "An empty catalog without Skin creates no cards.");
            Assert.AreEqual(-1, selector.CurrentCardIndex);
            Assert.IsFalse(previous.interactable);
            Assert.IsFalse(next.interactable);
            selector.GoToNextAvatar();
            selector.GoToPreviousAvatar();
            Assert.AreEqual(-1, selector.CurrentCardIndex, "An empty carousel stays safely unindexed.");
        }

        [Test]
        public void SelectorPrefab_ArrowsAndProgressShareTheBottomControlRow()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SelectorPrefabPath);
            Assert.IsNotNull(prefab, "AvatarSelector_Mobile.prefab is missing.");

            Transform scroll = FindChild(prefab.transform, "ScrollRect");
            Transform viewport = FindChild(prefab.transform, "Viewport");
            Transform content = FindChild(prefab.transform, "Content");
            Transform previous = FindChild(prefab.transform, "PreviousButton");
            Transform next = FindChild(prefab.transform, "NextButton");
            Transform progress = content != null ? FindChild(content, "DownloadProgress") : null;
            Assert.IsNotNull(scroll);
            Assert.IsNotNull(viewport);
            Assert.IsNotNull(previous);
            Assert.IsNotNull(next);
            Assert.IsNotNull(progress);

            RectTransform viewportRt = viewport as RectTransform;
            Assert.IsNotNull(viewportRt);
            Assert.AreEqual(0f, viewportRt.anchorMin.y, 0.0001f, "Viewport must stretch vertically inside the carousel band.");
            Assert.AreEqual(1f, viewportRt.anchorMax.y, 0.0001f);
            Assert.AreEqual(120f, viewportRt.offsetMin.y, 0.0001f,
                "Viewport must start above the bottom arrow/progress band (cards row above controls).");
            Assert.AreEqual(0f, viewportRt.offsetMax.y, 0.0001f);

            RectTransform previousRt = previous as RectTransform;
            RectTransform nextRt = next as RectTransform;
            Assert.IsNotNull(previousRt);
            Assert.IsNotNull(nextRt);
            foreach (RectTransform arrow in new[] { previousRt, nextRt })
            {
                Assert.AreEqual(scroll, arrow.parent, "Arrows stay direct children of the ScrollRect.");
                Assert.AreEqual(0f, arrow.anchorMin.y, 0.0001f);
                Assert.AreEqual(0f, arrow.anchorMax.y, 0.0001f);
                Assert.AreEqual(0f, arrow.pivot.y, 0.0001f);
                Assert.AreEqual(12f, arrow.anchoredPosition.y, 0.0001f);
                Assert.AreEqual(new Vector2(88f, 88f), arrow.sizeDelta);
            }
            Assert.AreEqual(0f, previousRt.anchorMin.x, 0.0001f);
            Assert.AreEqual(0f, previousRt.pivot.x, 0.0001f);
            Assert.AreEqual(84f, previousRt.anchoredPosition.x, 0.0001f);
            Assert.AreEqual(1f, nextRt.anchorMin.x, 0.0001f);
            Assert.AreEqual(1f, nextRt.pivot.x, 0.0001f);
            Assert.AreEqual(-84f, nextRt.anchoredPosition.x, 0.0001f);

            RectTransform progressRt = progress as RectTransform;
            Assert.IsNotNull(progressRt);
            Assert.AreEqual(0.5f, progressRt.anchorMin.x, 0.0001f);
            Assert.AreEqual(0.5f, progressRt.anchorMax.x, 0.0001f);
            Assert.AreEqual(0f, progressRt.anchorMin.y, 0.0001f);
            Assert.AreEqual(0f, progressRt.anchorMax.y, 0.0001f);
            Assert.AreEqual(0.5f, progressRt.pivot.y, 0.0001f);
            RectTransform scrollRt = scroll as RectTransform;
            Assert.IsNotNull(scrollRt);
            Assert.AreEqual(0f, progressRt.anchoredPosition.x, 0.0001f, "Progress strip is horizontally centered.");
            // Geometry from the Content bottom (prefab assets have no laid-out screen rect,
            // so derive the bands from serialized anchors/offsets instead of world bounds).
            float scrollBottomFromContentBottom = scrollRt.offsetMin.y;
            float arrowBottomFromContentBottom = scrollBottomFromContentBottom + previousRt.anchoredPosition.y;
            float arrowTopFromContentBottom = arrowBottomFromContentBottom + previousRt.sizeDelta.y;
            float arrowCenterFromContentBottom = arrowBottomFromContentBottom + previousRt.sizeDelta.y * 0.5f;
            Assert.AreEqual(arrowCenterFromContentBottom, progressRt.anchoredPosition.y, 0.01f,
                "The hidden progress strip must keep its center on the same row as both arrows.");
            Assert.IsFalse(progress.gameObject.activeSelf, "Progress strip starts hidden.");
            Assert.GreaterOrEqual(progressRt.sizeDelta.y, 12f,
                "Progress strip must stay readable at Full HD (thin but not a hairline).");
            Slider progressSlider = progress.GetComponent<Slider>();
            Image progressTrackImage = progress.GetComponent<Image>();
            Image progressFillImage = progressSlider != null && progressSlider.fillRect != null
                ? progressSlider.fillRect.GetComponent<Image>()
                : null;
            Assert.IsNotNull(progressSlider, "DownloadProgress must be a Slider.");
            Assert.IsNotNull(progressSlider.fillRect, "DownloadProgress Slider must bind its fill rect.");
            Assert.IsNotNull(progressTrackImage, "DownloadProgress track needs an Image.");
            Assert.IsNotNull(progressFillImage, "DownloadProgress fill needs an Image.");
            Assert.IsTrue(progressTrackImage.enabled && progressTrackImage.color.a > 0.5f,
                "DownloadProgress track must be visibly rendered.");
            Assert.IsTrue(progressFillImage.enabled && progressFillImage.color.a > 0.5f,
                "DownloadProgress fill must be visibly rendered.");

            // The strip is the carousel position indicator between the arrows and uses
            // the blue glass track + deep-blue-to-light-blue gradient fill sprites (never
            // the violet primary color / dark purple bar).
            Assert.IsNotNull(progressTrackImage.sprite, "DownloadProgress track must use the generated glass sprite.");
            Assert.IsNotNull(progressFillImage.sprite, "DownloadProgress fill must use the generated blue gradient sprite.");
            Assert.AreEqual(Image.Type.Sliced, progressTrackImage.type, "Track must be 9-sliced so the rounded pill caps hold.");
            Assert.AreEqual(Image.Type.Sliced, progressFillImage.type, "Fill must be 9-sliced so its rounded pill caps hold.");
            Assert.IsFalse(progressTrackImage.preserveAspect, "Track stretches horizontally between the arrows.");
            Assert.IsFalse(progressFillImage.preserveAspect, "Fill stretches horizontally with the slider value.");
            Assert.Greater(progressTrackImage.sprite.border.x, 0f, "Track sprite must carry a 9-slice border.");
            Assert.Greater(progressFillImage.sprite.border.x, 0f, "Fill sprite must carry a 9-slice border.");
            Assert.AreEqual(new Color(1f, 1f, 1f, 1f), progressTrackImage.color, "Track image must be untinted white (colors come from the sprite).");
            Assert.AreEqual(new Color(1f, 1f, 1f, 1f), progressFillImage.color, "Fill image must be untinted white.");
            AssertNotPurple(progressTrackImage.sprite, "track", requireTranslucent: true);
            AssertNotPurple(progressFillImage.sprite, "fill", requireTranslucent: false);
            AssertBlueGradient(progressFillImage.sprite, "fill");

            // Cards row is above the bottom control band.
            Assert.GreaterOrEqual(scrollBottomFromContentBottom + viewportRt.offsetMin.y, arrowTopFromContentBottom,
                "The card viewport must sit above the bottom arrow/progress band (cards row on top).");

            // The bottom control band is ONLY PreviousButton | DownloadProgress | NextButton.
            // Choose lives on its own centered row BELOW that band, never between the arrows.
            Transform bottom = FindChild(prefab.transform, "BottomBar");
            Transform select = bottom != null ? FindChild(bottom, "SelectButton") : null;
            RectTransform bottomRt = bottom as RectTransform;
            RectTransform selectRt = select as RectTransform;
            Assert.IsNotNull(bottomRt, "BottomBar is required.");
            Assert.IsNotNull(selectRt, "BottomBar/SelectButton is required.");
            HorizontalLayoutGroup bottomLayout = bottom.GetComponent<HorizontalLayoutGroup>();
            LayoutElement selectElement = select.GetComponent<LayoutElement>();
            Assert.IsNotNull(bottomLayout, "BottomBar HorizontalLayoutGroup is required.");
            Assert.IsNotNull(selectElement, "SelectButton LayoutElement is required.");
            float chooseHeight = selectElement.preferredHeight > 0f ? selectElement.preferredHeight : selectRt.sizeDelta.y;
            float chooseBottom = bottomRt.offsetMin.y + bottomLayout.padding.bottom;
            float chooseTop = chooseBottom + chooseHeight;
            Assert.Less(chooseTop, arrowBottomFromContentBottom,
                "Choose must sit on its own row BELOW the arrow band, not on the arrow line between PreviousButton and NextButton.");
            Assert.Less(bottomRt.offsetMax.y, arrowBottomFromContentBottom,
                "The BottomBar strip itself must end below the arrow band.");
            Assert.AreEqual(0.5f, selectRt.anchorMin.x, 0.0001f, "Choose stays horizontally centered.");
            Assert.AreEqual(0.5f, selectRt.anchorMax.x, 0.0001f);
            Assert.AreEqual(0.5f, selectRt.pivot.x, 0.0001f);
            Assert.AreEqual(0f, selectRt.anchoredPosition.x, 0.0001f);
        }

        [UnityTest]
        public IEnumerator Selector_ArrowNavigation_PreservesCardInstancesThumbnailsAndProgress()
        {
            GameObject selectorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SelectorPrefabPath);
            Assert.IsNotNull(selectorPrefab, "AvatarSelector_Mobile.prefab is missing.");
            GameObject cardPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPrefabPath);
            Assert.IsNotNull(cardPrefab, "AvatarCard.prefab is missing.");

            var host = new GameObject("MetaAvatarSelectorArrowSpamHost");
            created.Add(host);
            MetaAvatarSelectorUI selector = host.AddComponent<MetaAvatarSelectorUI>();
            TestMeta3dCatalog catalog = host.AddComponent<TestMeta3dCatalog>();
            catalog.EntryCount = 6;

            var so = new SerializedObject(selector);
            so.FindProperty("mobileSelectorPrefab").objectReferenceValue = selectorPrefab;
            so.FindProperty("avatarCardPrefab").objectReferenceValue = cardPrefab.GetComponent<AvatarCardUI>();
            so.FindProperty("catalogProvider").objectReferenceValue = catalog;
            so.FindProperty("includeLocalSkin").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            yield return RunShow(selector);

            AvatarCardUI[] cards = FindRenderedCards();
            Assert.AreEqual(7, cards.Length, "6 API products + 1 local Skin card.");
            GameObject panel = cards[0].transform.root.gameObject;
            Transform scroll = FindChild(panel.transform, "ScrollRect");
            RectTransform gridRt = FindChild(panel.transform, "Grid") as RectTransform;
            Assert.IsNotNull(scroll);
            Assert.IsNotNull(gridRt);

            Button previous = FindChild(panel.transform, "PreviousButton").GetComponent<Button>();
            Button next = FindChild(panel.transform, "NextButton").GetComponent<Button>();
            Assert.IsNotNull(previous);
            Assert.IsNotNull(next);
            RectTransform previousRt = previous.transform as RectTransform;
            RectTransform nextRt = next.transform as RectTransform;
            Assert.AreEqual(0f, previousRt.anchorMin.y, 0.0001f);
            Assert.AreEqual(0f, previousRt.anchorMax.y, 0.0001f);
            Assert.AreEqual(0f, previousRt.pivot.y, 0.0001f);
            Assert.AreEqual(12f, previousRt.anchoredPosition.y, 0.0001f);
            Assert.AreEqual(0f, nextRt.anchorMin.y, 0.0001f);
            Assert.AreEqual(0f, nextRt.anchorMax.y, 0.0001f);
            Assert.AreEqual(0f, nextRt.pivot.y, 0.0001f);
            Assert.AreEqual(12f, nextRt.anchoredPosition.y, 0.0001f);

            AvatarCardUI[] orderedCards = gridRt.GetComponentsInChildren<AvatarCardUI>(false);
            Assert.AreEqual(7, orderedCards.Length);
            var sprites = new Dictionary<AvatarCardUI, Sprite>();
            foreach (AvatarCardUI card in orderedCards)
            {
                Assert.IsNotNull(card);
                Sprite sprite = CreateTestSprite();
                card.SetThumbnail(sprite, false);
                sprites[card] = sprite;
            }

            GameObject progress = FindChild(panel.transform, "DownloadProgress").gameObject;
            Slider progressSlider = progress.GetComponent<Slider>();
            Assert.IsNotNull(progressSlider);
            Assert.IsTrue(progress.activeSelf,
                "Browsing must show the carousel position strip between the arrows.");
            Assert.AreEqual(selector.CurrentCardIndex / (float)(selector.CardCount - 1), progressSlider.value, 0.001f,
                "The strip must reflect the focused card index while idle.");
            RectTransform progressRt = progress.transform as RectTransform;
            Vector3 arrowRowCenter =
                (previousRt.TransformPoint(previousRt.rect.center) + nextRt.TransformPoint(nextRt.rect.center)) * 0.5f;
            Assert.Less(Vector3.Distance(arrowRowCenter, progressRt.TransformPoint(progressRt.rect.center)), 0.01f,
                "Runtime carousel layout must keep DownloadProgress on the arrow row.");
            Transform selectButton = FindChild(FindChild(panel.transform, "BottomBar"), "SelectButton");
            var panelRt = panel.transform as RectTransform;
            Bounds previousBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, previousRt);
            Bounds nextBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, nextRt);
            Bounds arrowBounds = previousBounds;
            arrowBounds.Encapsulate(nextBounds);
            Bounds progressBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, progressRt);
            Bounds selectBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                panelRt, selectButton as RectTransform);
            Assert.Less(selectBounds.max.y, arrowBounds.min.y,
                "Choose must remain on its own row below the arrow band (PreviousButton | DownloadProgress | NextButton).");
            Assert.Less(selectBounds.max.y, progressBounds.min.y,
                "Choose must remain below the progress row, not occupy its slot.");
            RectTransform viewportRt = FindChild(scroll, "Viewport") as RectTransform;
            Assert.IsNotNull(viewportRt);
            Bounds viewportBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, viewportRt);
            Assert.GreaterOrEqual(viewportBounds.min.y, arrowBounds.max.y,
                "Card viewport must sit above the bottom arrow/progress band, not overlap it.");
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.IsFalse((bool)GetPrivateField(selector, "isPreparingApply"));

            // Spam arrows without choosing: every card slot, its image and the carousel
            // position strip must stay intact and follow the focused card index.
            for (int step = 0; step < 60; step++)
            {
                if (step % 2 == 0)
                {
                    if (next.interactable) next.onClick.Invoke();
                }
                else
                {
                    if (previous.interactable) previous.onClick.Invoke();
                }

                Assert.IsTrue(progress.activeSelf,
                    "Arrow clicks must keep the carousel position strip visible.");
                Assert.AreEqual(selector.CurrentCardIndex / (float)(selector.CardCount - 1), progressSlider.value, 0.001f,
                    "Arrow clicks must move the carousel position strip to the focused index.");

                if (step % 7 == 0)
                {
                    Assert.AreEqual(7, selector.CardCount);
                    Assert.AreEqual(7, gridRt.GetComponentsInChildren<AvatarCardUI>(false).Length,
                        "Arrow clicks must not destroy or recreate card slots.");
                    foreach (AvatarCardUI card in orderedCards)
                    {
                        Assert.IsTrue(card != null && card.gameObject.activeInHierarchy);
                        Assert.AreSame(sprites[card], card.CurrentThumbnail,
                            "Arrow clicks must not clear or replace card thumbnails.");
                    }
                }
            }

            // Paging across every index and back keeps the same state.
            for (int i = 0; i < orderedCards.Length; i++)
            {
                selector.GoToAvatar(i);
                Assert.AreEqual(i / (float)(orderedCards.Length - 1), progressSlider.value, 0.001f,
                    "Programmatic GoToAvatar must move the strip proportionally to the card index.");
            }
            Assert.AreEqual(1f, progressSlider.value, 0.001f,
                "The last card must fill the carousel position strip.");
            for (int i = 0; i < orderedCards.Length + 2; i++)
                selector.GoToPreviousAvatar();
            Assert.AreEqual(0f, progressSlider.value, 0.001f,
                "The first card must leave the carousel position strip empty.");
            for (int i = 0; i < orderedCards.Length + 2; i++)
                selector.GoToNextAvatar();

            Assert.AreEqual(7, selector.CardCount);
            AvatarCardUI[] afterCards = gridRt.GetComponentsInChildren<AvatarCardUI>(false);
            Assert.AreEqual(7, afterCards.Length);
            for (int i = 0; i < afterCards.Length; i++)
            {
                Assert.AreSame(orderedCards[i], afterCards[i], "Card instances must be preserved across arrow navigation.");
                Assert.AreSame(sprites[orderedCards[i]], afterCards[i].CurrentThumbnail);
            }
            Assert.IsTrue(progress.activeSelf);
            Assert.AreEqual(1f, progressSlider.value, 0.001f,
                "Ending on the last card keeps the position strip full.");
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.IsFalse((bool)GetPrivateField(selector, "isPreparingApply"));
            Assert.AreEqual("Selected", GetPrivateField(selector, "currentState").ToString(),
                "Arrow navigation must stay out of the loading/applying states.");
            Assert.AreEqual(0, ((IDictionary)GetPrivateField(selector, "thumbnailCtsMap")).Count);
        }

        [UnityTest]
        public IEnumerator Selector_CachedRefresh_ReusesCardsAndThumbnailsWithoutReloading()
        {
            GameObject selectorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SelectorPrefabPath);
            Assert.IsNotNull(selectorPrefab, "AvatarSelector_Mobile.prefab is missing.");
            GameObject cardPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPrefabPath);
            Assert.IsNotNull(cardPrefab, "AvatarCard.prefab is missing.");

            var host = new GameObject("MetaAvatarSelectorCacheHost");
            created.Add(host);
            MetaAvatarSelectorUI selector = host.AddComponent<MetaAvatarSelectorUI>();
            TestMeta3dCatalog catalog = host.AddComponent<TestMeta3dCatalog>();
            catalog.EntryCount = 4;
            catalog.ThumbnailUriTemplate = "https://example.invalid/cached-thumb-";

            var so = new SerializedObject(selector);
            so.FindProperty("mobileSelectorPrefab").objectReferenceValue = selectorPrefab;
            so.FindProperty("avatarCardPrefab").objectReferenceValue = cardPrefab.GetComponent<AvatarCardUI>();
            so.FindProperty("catalogProvider").objectReferenceValue = catalog;
            so.FindProperty("includeLocalSkin").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            // Pre-seed the persistent cache so no network request is ever started; the
            // selector must reuse these sprites and never blank the cards.
            var cache = (IDictionary)GetPrivateField(selector, "thumbnailCacheByUrl");
            var cachedSprites = new Dictionary<string, Sprite>();
            for (int i = 1; i <= 4; i++)
            {
                string url = catalog.ThumbnailUriTemplate + i + ".png";
                Sprite sprite = CreateTestSprite();
                cache.Add(url, sprite);
                cachedSprites[url] = sprite;
            }

            yield return RunShow(selector);

            AvatarCardUI[] cards = FindRenderedCards();
            Assert.AreEqual(5, cards.Length, "4 API products + 1 local Skin card.");
            GameObject panel = cards[0].transform.root.gameObject;
            Assert.AreEqual(0, ((IDictionary)GetPrivateField(selector, "thumbnailCtsMap")).Count,
                "Cached thumbnails must not restart network requests.");
            GameObject progress = FindChild(panel.transform, "DownloadProgress").gameObject;
            Slider progressSlider = progress.GetComponent<Slider>();
            Assert.IsNotNull(progressSlider);
            Assert.IsTrue(progress.activeSelf,
                "Cached browsing still shows the carousel position strip.");
            Assert.AreEqual(selector.CurrentCardIndex / (float)(selector.CardCount - 1), progressSlider.value, 0.001f,
                "The position strip reflects the focused cached card.");

            var cardsBefore = new Dictionary<string, AvatarCardUI>();
            var thumbsBefore = new Dictionary<string, Sprite>();
            foreach (AvatarCardUI card in panel.GetComponentsInChildren<AvatarCardUI>(true))
            {
                if (card == null) continue;
                cardsBefore[card.AvatarId] = card;
                thumbsBefore[card.AvatarId] = card.CurrentThumbnail;
                if (string.Equals(card.AvatarId, MetaAvatarSelectorUI.LocalSkinId, StringComparison.Ordinal)) continue;

                int productIndex = int.Parse(card.AvatarId) - 2000;
                string url = catalog.ThumbnailUriTemplate + (productIndex + 1) + ".png";
                Assert.AreSame(cachedSprites[url], card.CurrentThumbnail,
                    "Cached thumbnails must be shown immediately without a placeholder or download.");
            }

            // Refreshing the same catalog snapshot must keep the exact card objects and
            // their loaded images (no clear + recreate) while still resetting selection.
            yield return RunShow(selector);
            Assert.AreEqual(1, selector.CurrentCardIndex);
            Assert.AreEqual(5, FindRenderedCards().Length);
            Assert.AreEqual(0, ((IDictionary)GetPrivateField(selector, "thumbnailCtsMap")).Count);
            Assert.IsTrue(progress.activeSelf,
                "Refreshing with cached thumbnails keeps the position strip visible.");
            Assert.AreEqual(selector.CurrentCardIndex / (float)(selector.CardCount - 1), progressSlider.value, 0.001f,
                "The position strip stays accurate after a cached refresh.");

            foreach (AvatarCardUI card in panel.GetComponentsInChildren<AvatarCardUI>(true))
            {
                if (card == null) continue;
                Assert.IsTrue(cardsBefore.TryGetValue(card.AvatarId, out AvatarCardUI previousCard));
                Assert.AreSame(previousCard, card, "Refresh with an unchanged catalog must reuse card slots.");
                Assert.AreSame(thumbsBefore[card.AvatarId], card.CurrentThumbnail,
                    "Refresh must not blank already-loaded card thumbnails.");
            }
        }

        Sprite CreateTestSprite()
        {
            var texture = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            var pixels = new Color32[8 * 8];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(120, 90, 210, 255);
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            ownedAssets.Add(texture);

            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, 8f, 8f), new Vector2(0.5f, 0.5f));
            ownedAssets.Add(sprite);
            return sprite;
        }

        static object GetPrivateField(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "Missing private field " + fieldName);
            return field.GetValue(target);
        }

        [Test]
        public void FindLocalPlayer_ResolvesNestedLocalAvatarApplier()
        {
            var root = new GameObject("Dedicated_Players_Root");
            created.Add(root);
            var container = new GameObject("SpawnedPlayers");
            container.transform.SetParent(root.transform, false);
            var localPlayer = new GameObject("Local_Player_Test");
            localPlayer.transform.SetParent(container.transform, false);
            localPlayer.AddComponent<MetaAvatarApplier>();

            MethodInfo findLocalPlayer = typeof(MetaAvatarSelectorUI).GetMethod(
                "FindLocalPlayer", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(findLocalPlayer);
            Assert.AreSame(localPlayer, findLocalPlayer.Invoke(null, null));
        }

        [Test]
        public void FindLocalPlayer_UsesLocalPlayerNameOutsideDedicatedRootDuringNetworkInitialization()
        {
            var localPlayer = new GameObject("Local_Player_Runtime");
            created.Add(localPlayer);
            MetaverseNetworkIdentity identity = localPlayer.AddComponent<MetaverseNetworkIdentity>();
            localPlayer.AddComponent<MetaAvatarApplier>();
            Assert.IsFalse(identity.IsLocalPlayer,
                "The network identity may not yet be marked local during initialization.");

            MethodInfo findLocalPlayer = typeof(MetaAvatarSelectorUI).GetMethod(
                "FindLocalPlayer", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(findLocalPlayer);
            Assert.AreSame(localPlayer, findLocalPlayer.Invoke(null, null));
        }

        static Transform FindChild(Transform root, string childName)
        {
            if (root == null) return null;
            if (root.name == childName) return root;
            foreach (Transform child in root)
            {
                Transform found = FindChild(child, childName);
                if (found != null) return found;
            }
            return null;
        }

        static Texture2D ReadSpriteTexture(Sprite sprite, string label)
        {
            Assert.IsNotNull(sprite, label + " sprite is missing.");
            Assert.IsNotNull(sprite.texture, label + " sprite texture is missing.");
            Assert.IsTrue(sprite.texture.isReadable,
                label + " sprite texture must be readable for color verification.");
            return sprite.texture;
        }

        static void AssertNotPurple(Sprite sprite, string label, bool requireTranslucent)
        {
            Texture2D texture = ReadSpriteTexture(sprite, label);
            Color[] pixels = texture.GetPixels();
            Assert.Greater(pixels.Length, 0, label + " sprite has no pixels.");

            float sumR = 0f, sumG = 0f, sumB = 0f, maxAlpha = 0f;
            int visibleCount = 0;
            foreach (Color pixel in pixels)
            {
                if (pixel.a > 0.05f)
                {
                    visibleCount++;
                    sumR += pixel.r;
                    sumG += pixel.g;
                    sumB += pixel.b;
                    // Blue glass / blue gradient highlights are neutral-white at most;
                    // red must never outrun green (which would read violet/purple).
                    Assert.GreaterOrEqual(pixel.g + 0.01f, pixel.r,
                        label + " contains a violet/purple pixel instead of blue glass.");
                }
                if (pixel.a > maxAlpha) maxAlpha = pixel.a;
            }
            Assert.Greater(visibleCount, 0, label + " sprite must have visible pixels.");
            float avgR = sumR / visibleCount;
            float avgG = sumG / visibleCount;
            float avgB = sumB / visibleCount;
            Assert.Greater(avgG, avgR + 0.05f, label + " must be blue (green channel above red), not purple.");
            Assert.Greater(avgB, 0.85f, label + " must read as blue.");
            Assert.Less(avgR, avgB - 0.05f, label + " red must stay below blue (no purple/magenta cast).");

            Color center = texture.GetPixel(texture.width / 2, texture.height / 2);
            Assert.Greater(center.a, 0.35f, label + " center must be visibly rendered.");
            if (requireTranslucent)
            {
                Assert.Less(maxAlpha, 0.95f, label + " must stay translucent glass, never an opaque dark bar.");
                Assert.Greater(maxAlpha, 0.5f, label + " must remain readable on bright scene backgrounds.");
                Assert.Less(center.a, 0.8f, label + " must be a soft translucent track.");
            }
            else
            {
                Assert.Greater(center.a, 0.95f, label + " fill must be an opaque blue pill.");
            }
        }

        static void AssertBlueGradient(Sprite sprite, string label)
        {
            Texture2D texture = ReadSpriteTexture(sprite, label);
            int width = texture.width;
            int height = texture.height;
            int border = Mathf.RoundToInt(sprite.border.x);
            Assert.Greater(width, border * 2 + 6, label + " must be wide enough to show a horizontal gradient.");
            Assert.Greater(height, 8, label + " must be tall enough for an inner fill sample.");

            Color[] pixels = texture.GetPixels();
            float leftR = 0f, leftG = 0f, leftB = 0f;
            float rightR = 0f, rightG = 0f, rightB = 0f;
            int samples = 0;
            int leftStart = border + 1;
            int rightStart = width - border - 6;
            for (int y = height / 4; y < height - height / 4; y++)
            {
                for (int i = 0; i < 5; i++)
                {
                    Color l = pixels[y * width + leftStart + i];
                    Color r = pixels[y * width + rightStart + i];
                    leftR += l.r; leftG += l.g; leftB += l.b;
                    rightR += r.r; rightG += r.g; rightB += r.b;
                    samples++;
                }
            }
            Assert.Greater(samples, 0);
            leftR /= samples; leftG /= samples; leftB /= samples;
            rightR /= samples; rightG /= samples; rightB /= samples;

            float leftLuminance = 0.2126f * leftR + 0.7152f * leftG + 0.0722f * leftB;
            float rightLuminance = 0.2126f * rightR + 0.7152f * rightG + 0.0722f * rightB;
            Assert.Less(leftLuminance, rightLuminance - 0.08f,
                label + " must run from a deeper blue at the left/start to a lighter blue at the right/end.");
            Assert.Greater(rightG, leftG + 0.10f, label + " light side must lift toward sky blue.");
            Assert.Greater(leftB, 0.85f, label + " deep side must stay saturated blue.");
            Assert.Greater(rightB, 0.90f, label + " light side must stay bright blue.");
            Assert.Greater(leftG, leftR + 0.15f, label + " deep side must be blue, not violet.");
            Assert.Greater(rightG, rightR + 0.20f, label + " light side must be blue, not violet.");

            // Inner body pixels (between the rounded caps and away from the rim) must all
            // read as blue: green channel comfortably above red.
            for (int y = height / 3; y < height - height / 3; y++)
            {
                for (int x = border; x < width - border; x++)
                {
                    Color pixel = pixels[y * width + x];
                    if (pixel.a < 0.95f) continue;
                    Assert.Greater(pixel.g, pixel.r + 0.15f,
                        label + " inner fill must be blue, never the violet primary color.");
                    Assert.Greater(pixel.b, pixel.g, label + " inner fill must stay blue-dominant.");
                }
            }
        }

        static IEnumerator RunShow(MetaAvatarSelectorUI selector)
        {
            Task show = selector.ShowAsync();
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!show.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;

            Assert.IsTrue(show.IsCompleted, "ShowAsync did not complete.");
            Assert.IsFalse(show.IsFaulted, "ShowAsync failed: " + show.Exception);
            yield return null;
        }

        static AvatarCardUI[] FindRenderedCards()
        {
            return Object.FindObjectsByType<AvatarCardUI>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
        }

        static int CountProductCards(AvatarCardUI[] cards)
        {
            int count = 0;
            foreach (AvatarCardUI card in cards)
            {
                if (card != null && !string.Equals(card.AvatarId, MetaAvatarSelectorUI.LocalSkinId, StringComparison.Ordinal))
                    count++;
            }
            return count;
        }

        static int CountLocalSkinCards(AvatarCardUI[] cards)
        {
            int count = 0;
            foreach (AvatarCardUI card in cards)
            {
                if (card != null && string.Equals(card.AvatarId, MetaAvatarSelectorUI.LocalSkinId, StringComparison.Ordinal))
                    count++;
            }
            return count;
        }

        static void AssertSerializedReference(SerializedObject so, string propertyName)
        {
            SerializedProperty property = so.FindProperty(propertyName);
            Assert.IsNotNull(property, "AvatarCardUI serialized field missing: " + propertyName);
            Assert.IsNotNull(property.objectReferenceValue, "AvatarCardUI field not wired: " + propertyName);
        }
    }

    /// <summary>Deterministic offline catalog used by the selector rendering tests.</summary>
    public class TestMeta3dCatalog : MonoBehaviour, IMeta3dAvatarCatalog
    {
        public int EntryCount;
        public string ThumbnailUriTemplate;

        public Task<ApiResult<List<AvatarCatalogEntry>>> GetAvatarProductsAsync(CancellationToken cancellationToken)
        {
            var entries = new List<AvatarCatalogEntry>(Mathf.Max(0, EntryCount));
            for (int i = 0; i < EntryCount; i++)
            {
                entries.Add(new AvatarCatalogEntry
                {
                    ProductId = (2000 + i).ToString(),
                    DisplayName = "Test Avatar " + (i + 1),
                    ThumbnailUri = string.IsNullOrEmpty(ThumbnailUriTemplate)
                        ? null // offline by default: never starts a UnityWebRequest
                        : ThumbnailUriTemplate + (i + 1) + ".png"
                });
            }
            return Task.FromResult(ApiResult<List<AvatarCatalogEntry>>.Ok(entries));
        }

        public Task<ApiResult<AvatarProductDetails>> GetProductDetailsAsync(string productId, CancellationToken cancellationToken)
        {
            return Task.FromResult(ApiResult<AvatarProductDetails>.Ok(new AvatarProductDetails
            {
                ProductId = productId,
                DisplayName = "Test Avatar " + productId,
                DownloadUri = null,
                Version = null
            }));
        }
    }
}
