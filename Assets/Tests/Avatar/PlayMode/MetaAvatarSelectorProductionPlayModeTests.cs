using System;
using System.Collections;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Network_A.Avatar.Tests
{
    public class MetaAvatarSelectorProductionPlayModeTests
    {
        const string ProductionScenePath = "Assets/Scenes/Grpc/Avatar Selector.unity";
        const string PersistedAvatarKey = "Meta3d_LastAvatarId";
        const int ExpectedCatalogCards = 42;
        const int ThumbnailTimeoutSeconds = 90;

        Component selector;
        string persistedAvatarBefore;
        bool persistedAvatarExisted;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // The selector centers the persisted product when one exists. Clear it so the
            // production assertions are deterministic, then restore it in TearDown.
            persistedAvatarExisted = PlayerPrefs.HasKey(PersistedAvatarKey);
            persistedAvatarBefore = persistedAvatarExisted
                ? PlayerPrefs.GetString(PersistedAvatarKey)
                : null;
            PlayerPrefs.DeleteKey(PersistedAvatarKey);
            PlayerPrefs.Save();
            yield break;
        }

        [UnityTest]
        public IEnumerator CatalogSelection_PrefersAProductWithAThumbnail()
        {
            var host = new GameObject("MetaAvatarSelectorThumbnailSelectionTestHost");
            Type selectorType = FindType("Network_A.Avatar.MetaAvatarSelectorUI");
            Assert.IsNotNull(selectorType);
            selector = host.AddComponent(selectorType);
            FieldInfo productsField = selectorType.GetField("products", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo selectedIdField = selectorType.GetField("selectedId", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo ensureSelection = selectorType.GetMethod(
                "EnsureSelectionMatchesCatalog", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(productsField);
            Assert.IsNotNull(selectedIdField);
            Assert.IsNotNull(ensureSelection);

            IList products = (IList)productsField.GetValue(selector);
            Type entryType = FindType("Network_A.Avatar.AvatarCatalogEntry");
            Assert.IsNotNull(entryType);
            object saved = Activator.CreateInstance(entryType);
            entryType.GetField("ProductId").SetValue(saved, "saved-without-thumbnail");
            entryType.GetField("DisplayName").SetValue(saved, "Saved avatar");
            products.Add(saved);
            object previewable = Activator.CreateInstance(entryType);
            entryType.GetField("ProductId").SetValue(previewable, "previewable-avatar");
            entryType.GetField("DisplayName").SetValue(previewable, "Previewable avatar");
            entryType.GetField("ThumbnailUri").SetValue(previewable, "https://example.invalid/avatar.png");
            products.Add(previewable);
            selectedIdField.SetValue(selector, "saved-without-thumbnail");

            ensureSelection.Invoke(selector, null);

            Assert.AreEqual("previewable-avatar", selectedIdField.GetValue(selector));
            yield return null;
        }

        [UnityTest]
        public IEnumerator ProductionScene_AutoOpensSelectorAndKeepsLegacyOpenButtonsHidden()
        {
            EditorSceneManager.LoadSceneInPlayMode(
                ProductionScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            yield return null;

            GameObject panel = GameObject.Find("AvatarSelector_Mobile");
            Assert.IsNotNull(panel, "The carousel must be visible immediately after entering the scene.");

            Button openSelectorButton = FindOpenSelectorButton();
            Assert.IsNotNull(openSelectorButton);
            Assert.IsFalse(openSelectorButton.gameObject.activeSelf,
                "The manual-open button must be hidden while the selector is open.");
            Assert.IsFalse(IsSceneObjectActive("OpenButton"),
                "The legacy SkinAvatar OpenButton must stay hidden.");
            Assert.IsFalse(IsSceneObjectActive("SkinAvatar Open Button"),
                "The legacy SkinAvatar open canvas must stay hidden.");

            Type selectorType = FindType("Network_A.Avatar.MetaAvatarSelectorUI");
            Assert.IsNotNull(selectorType);
            Component selectorComponent = FindSceneComponent(selectorType);
            Assert.IsNotNull(selectorComponent);
            selectorType.GetMethod("Hide", BindingFlags.Instance | BindingFlags.Public)
                .Invoke(selectorComponent, null);
            Assert.IsFalse(openSelectorButton.gameObject.activeSelf,
                "Closing the selector must not restore the legacy manual-open button.");
        }

        [UnityTest]
        public IEnumerator ProductionSelector_LoadsCatalogAndRendersRealThumbnails()
        {
            EditorSceneManager.LoadSceneInPlayMode(
                ProductionScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            yield return null;

            Button openSelectorButton = FindOpenSelectorButton();
            Assert.IsNotNull(openSelectorButton);
            GameObject openButton = openSelectorButton.gameObject;
            Assert.IsFalse(openButton.activeSelf,
                "The manual-open button must be hidden while the selector auto-opens.");
            Assert.IsNotNull(GameObject.Find("AvatarSelector_Mobile"),
                "The carousel must be visible immediately after entering the scene.");

            Type selectorType = FindType("Network_A.Avatar.MetaAvatarSelectorUI");
            Assert.IsNotNull(selectorType, "MetaAvatarSelectorUI must be compiled.");
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (behaviour != null && selectorType.IsInstanceOfType(behaviour))
                {
                    selector = behaviour;
                    break;
                }
            }
            Assert.IsNotNull(selector, "The production scene must contain its configured selector.");

            MethodInfo showMethod = selectorType.GetMethod("ShowAsync", BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(showMethod, "MetaAvatarSelectorUI.ShowAsync must exist.");
            Task showTask = (Task)showMethod.Invoke(selector, new object[] { null, true });
            yield return WaitForTask(showTask, 120f, "production catalog request");
            Assert.IsFalse(showTask.IsFaulted, "ShowAsync failed: " + showTask.Exception);

            GameObject panel = GameObject.Find("AvatarSelector_Mobile");
            Assert.IsNotNull(panel, "The configured runtime selector panel must be instantiated.");
            var cards = panel.GetComponentsInChildren<MonoBehaviour>(true);
            int cardCount = 0;
            int skinCount = 0;
            foreach (MonoBehaviour component in cards)
            {
                if (component == null || component.GetType().Name != "AvatarCardUI") continue;
                cardCount++;
                string id = (string)component.GetType().GetProperty("AvatarId").GetValue(component);
                Assert.IsFalse(string.IsNullOrWhiteSpace(id), "Every generated card must retain its product ID.");
                if (string.Equals(id, "skin_avatar_1", StringComparison.Ordinal))
                    skinCount++;
            }

            Assert.AreEqual(ExpectedCatalogCards + 1, cardCount,
                "The production woman catalog currently contains 42 API entries plus exactly one local Skin card.");
            Assert.AreEqual(1, skinCount, "The local Skin card must be generated exactly once.");

            ScrollRect[] scrollRects = panel.GetComponentsInChildren<ScrollRect>(true);
            Assert.AreEqual(1, scrollRects.Length, "The selector must use a single ScrollRect.");
            ScrollRect carousel = scrollRects[0];
            Assert.IsTrue(carousel.horizontal);
            Assert.IsFalse(carousel.vertical);
            Assert.AreSame(carousel.viewport, carousel.content.parent);
            Assert.IsNotNull(carousel.viewport.GetComponent<RectMask2D>());
            Assert.IsNotNull(carousel.content.GetComponent<HorizontalLayoutGroup>());
            Button previousButton = FindChild(panel.transform, "PreviousButton").GetComponent<Button>();
            Button nextButton = FindChild(panel.transform, "NextButton").GetComponent<Button>();
            Assert.IsNotNull(previousButton);
            Assert.IsNotNull(nextButton);
            Transform progressTransform = FindChild(panel.transform, "DownloadProgress");
            Assert.IsNotNull(progressTransform, "The carousel position strip must exist under the panel.");
            Slider positionStrip = progressTransform.GetComponent<Slider>();
            Assert.IsNotNull(positionStrip, "DownloadProgress must be a Slider used as the position strip.");
            Assert.IsTrue(progressTransform.gameObject.activeSelf,
                "The carousel position strip must be visible while the loaded cards are browsed.");
            Assert.IsTrue(previousButton.interactable,
                "The first real product is centered at index one, so Previous is available.");
            Assert.IsTrue(nextButton.interactable);
            Assert.Greater(carousel.viewport.rect.width, 1f);

            PropertyInfo currentIndexProperty = selectorType.GetProperty("CurrentCardIndex");
            MethodInfo goToNext = selectorType.GetMethod("GoToNextAvatar", BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(currentIndexProperty);
            Assert.IsNotNull(goToNext);
            Assert.AreEqual(1, currentIndexProperty.GetValue(selector),
                "The first real product is centered; Local Skin remains available at index zero.");
            Assert.AreEqual(1f / ExpectedCatalogCards, positionStrip.value, 0.002f,
                "The position strip must be index / (cardCount - 1), not a download progress value.");

            MonoBehaviour lastCard = null;
            foreach (MonoBehaviour component in cards)
            {
                if (component == null || component.GetType().Name != "AvatarCardUI") continue;
                string id = (string)component.GetType().GetProperty("AvatarId").GetValue(component);
                if (!string.Equals(id, "skin_avatar_1", StringComparison.Ordinal))
                    lastCard = component;
            }
            Assert.IsNotNull(lastCard, "The final catalog card must be present for carousel navigation.");
            Button lastCardButton = (Button)lastCard.GetType().GetProperty("SelectionButton").GetValue(lastCard);
            lastCardButton.onClick.Invoke();
            Assert.AreEqual(ExpectedCatalogCards, currentIndexProperty.GetValue(selector),
                "Selecting a card outside the current view must navigate to it.");
            Assert.IsFalse(nextButton.interactable, "Next must be disabled at the last card.");
            Assert.IsTrue((bool)lastCard.GetType().GetProperty("IsSelected").GetValue(lastCard));
            Assert.AreEqual(1f, positionStrip.value, 0.002f,
                "The last card must fill the carousel position strip.");
            goToNext.Invoke(selector, null);
            Assert.AreEqual(ExpectedCatalogCards, currentIndexProperty.GetValue(selector));

            for (int i = 0; i < ExpectedCatalogCards; i++)
                previousButton.onClick.Invoke();
            Assert.AreEqual(0, currentIndexProperty.GetValue(selector));
            Assert.IsFalse(previousButton.interactable, "Previous must be disabled at the first card.");
            Assert.AreEqual(0f, positionStrip.value, 0.002f,
                "The first card must leave the carousel position strip empty.");

            MonoBehaviour skinCard = null;
            foreach (MonoBehaviour component in cards)
            {
                if (component == null || component.GetType().Name != "AvatarCardUI") continue;
                string id = (string)component.GetType().GetProperty("AvatarId").GetValue(component);
                if (string.Equals(id, "skin_avatar_1", StringComparison.Ordinal))
                    skinCard = component;
            }
            Assert.IsNotNull(skinCard);
            ((Button)skinCard.GetType().GetProperty("SelectionButton").GetValue(skinCard)).onClick.Invoke();
            Assert.IsTrue((bool)skinCard.GetType().GetProperty("IsSelected").GetValue(skinCard));
            yield return new WaitForSecondsRealtime(0.45f);

            RectTransform skinCardRect = FindCardTransform(panel.transform, "skin_avatar_1");
            Assert.IsNotNull(skinCardRect);
            Vector3 visibleCenter = carousel.viewport.InverseTransformPoint(
                skinCardRect.TransformPoint(skinCardRect.rect.center));
            Assert.That(visibleCenter.x, Is.EqualTo(0f).Within(2f),
                "The settled card must be centered in the viewport.");
            Assert.That(skinCardRect.rect.width, Is.LessThanOrEqualTo(carousel.viewport.rect.width + 1f),
                "A card must fit inside the responsive viewport.");

            EventTrigger dragTrigger = carousel.GetComponent<EventTrigger>();
            Assert.IsNotNull(dragTrigger, "The ScrollRect must snap after pointer/touch drags.");
            EventTrigger.Entry beginDrag = null;
            EventTrigger.Entry endDrag = null;
            foreach (EventTrigger.Entry entry in dragTrigger.triggers)
            {
                if (entry.eventID == EventTriggerType.BeginDrag) beginDrag = entry;
                if (entry.eventID == EventTriggerType.EndDrag) endDrag = entry;
            }
            Assert.IsNotNull(beginDrag);
            Assert.IsNotNull(endDrag);
            RectTransform nextCardRect = carousel.content.GetChild(1) as RectTransform;
            Assert.IsNotNull(nextCardRect);
            float cardStride = nextCardRect.localPosition.x - skinCardRect.localPosition.x;
            beginDrag.callback.Invoke(null);
            Vector2 contentPosition = carousel.content.anchoredPosition;
            carousel.content.anchoredPosition = new Vector2(contentPosition.x - cardStride, contentPosition.y);
            endDrag.callback.Invoke(null);
            Assert.AreEqual(1, currentIndexProperty.GetValue(selector), "A horizontal swipe snaps to the nearest card.");
            Assert.AreEqual(1f / ExpectedCatalogCards, positionStrip.value, 0.002f,
                "A drag-snap must update the carousel position strip.");
            yield return new WaitForSecondsRealtime(0.45f);
            Vector3 nextVisibleCenter = carousel.viewport.InverseTransformPoint(
                nextCardRect.TransformPoint(nextCardRect.rect.center));
            Assert.That(nextVisibleCenter.x, Is.EqualTo(0f).Within(2f));
            previousButton.onClick.Invoke();
            yield return new WaitForSecondsRealtime(0.45f);
            Assert.AreEqual(0, currentIndexProperty.GetValue(selector));

            const int centerTestIndex = ExpectedCatalogCards / 2;
            for (int i = 0; i < centerTestIndex; i++)
                nextButton.onClick.Invoke();
            yield return new WaitForSecondsRealtime(0.45f);
            Assert.AreEqual(centerTestIndex, currentIndexProperty.GetValue(selector));
            Assert.AreEqual(centerTestIndex / (float)ExpectedCatalogCards, positionStrip.value, 0.002f,
                "The middle card must fill the carousel position strip halfway.");

            MonoBehaviour focusedCard = FindCardComponent(carousel.content.GetChild(centerTestIndex));
            PropertyInfo isFocusedProperty = focusedCard.GetType().GetProperty("IsFocused");
            Assert.IsNotNull(isFocusedProperty);
            Assert.IsTrue((bool)isFocusedProperty.GetValue(focusedCard));
            Assert.IsTrue(focusedCard.transform.localScale.x >
                          carousel.content.GetChild(centerTestIndex - 1).localScale.x,
                "The focused center card must be larger than its side cards.");
            Outline focusGlow = focusedCard.GetComponent<Outline>();
            Assert.IsNotNull(focusGlow);
            Assert.IsTrue(focusGlow.enabled, "The focused card must display its glow.");

            int visibleCardCount = 0;
            Vector3[] corners = new Vector3[4];
            foreach (MonoBehaviour component in cards)
            {
                if (component == null || component.GetType().Name != "AvatarCardUI") continue;
                RectTransform cardRect = component.transform as RectTransform;
                Assert.IsNotNull(cardRect);
                Assert.Greater(cardRect.rect.width, 1f);
                Assert.Greater(cardRect.rect.height, 1f);
                Image thumbnail = (Image)component.GetType().GetProperty("ThumbnailImage").GetValue(component);
                Assert.IsTrue(thumbnail.preserveAspect, "Downloaded thumbnails must preserve their aspect ratio.");

                cardRect.GetWorldCorners(corners);
                float minX = float.MaxValue;
                float maxX = float.MinValue;
                foreach (Vector3 corner in corners)
                {
                    float x = carousel.viewport.InverseTransformPoint(corner).x;
                    minX = Mathf.Min(minX, x);
                    maxX = Mathf.Max(maxX, x);
                }
                if (maxX > carousel.viewport.rect.xMin + 1f &&
                    minX < carousel.viewport.rect.xMax - 1f)
                    visibleCardCount++;
            }
            Assert.AreEqual(3, visibleCardCount,
                "Centered carousel layout must show the focused card and both adjacent cards.");

            FieldInfo fallbackField = selectorType.GetField(
                "defaultThumbnail", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(fallbackField);
            Sprite fallback = fallbackField.GetValue(selector) as Sprite;
            FieldInfo thumbnailRequestsField = selectorType.GetField(
                "thumbnailCtsMap", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(thumbnailRequestsField);
            var pendingRequests = (System.Collections.IDictionary)thumbnailRequestsField.GetValue(selector);

            float deadline = Time.realtimeSinceStartup + ThumbnailTimeoutSeconds;
            while (pendingRequests.Count > 0 && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.AreEqual(0, pendingRequests.Count,
                "Thumbnail requests must settle within the configured retry/timeout budget.");

            int loadedThumbnails = 0;
            foreach (MonoBehaviour component in cards)
            {
                if (component == null || component.GetType().Name != "AvatarCardUI") continue;
                string id = (string)component.GetType().GetProperty("AvatarId").GetValue(component);
                if (string.Equals(id, "skin_avatar_1", StringComparison.Ordinal)) continue;

                Sprite thumbnail = component.GetType().GetProperty("CurrentThumbnail").GetValue(component) as Sprite;
                if (thumbnail != null && thumbnail != fallback)
                    loadedThumbnails++;
            }

            Assert.Greater(loadedThumbnails, 0,
                "At least one production card must display a downloaded thumbnail, not its fallback.");
            Assert.AreEqual(centerTestIndex / (float)ExpectedCatalogCards, positionStrip.value, 0.002f,
                "Thumbnail download completion must not alter the carousel position strip.");

            MethodInfo hideMethod = selectorType.GetMethod("Hide", BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(hideMethod);
            hideMethod.Invoke(selector, null);
            Assert.IsFalse(openButton.activeSelf,
                "The legacy manual-open button must remain hidden after the selector is closed.");
            Debug.Log("[AvatarSelectorProductionPlayMode] catalogCards=" + cardCount +
                      " | skinCards=" + skinCount + " | renderedThumbnails=" + loadedThumbnails);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (selector != null)
            {
                MethodInfo hide = selector.GetType().GetMethod(
                    "Hide", BindingFlags.Instance | BindingFlags.Public);
                hide?.Invoke(selector, null);
                Object.Destroy(selector.gameObject);
                selector = null;
            }

            if (persistedAvatarExisted)
                PlayerPrefs.SetString(PersistedAvatarKey, persistedAvatarBefore);
            else
                PlayerPrefs.DeleteKey(PersistedAvatarKey);
            PlayerPrefs.Save();
            yield return null;
        }

        static IEnumerator WaitForTask(Task task, float timeoutSeconds, string operation)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(task.IsCompleted, operation + " timed out.");
        }

        static Type FindType(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(fullName, false);
                if (type != null) return type;
            }
            return null;
        }

        static Button FindOpenSelectorButton()
        {
            foreach (Button candidate in Object.FindObjectsByType<Button>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (candidate != null && candidate.name == "Open Avatar Selector" &&
                    candidate.gameObject.scene == SceneManager.GetActiveScene())
                    return candidate;
            }
            return null;
        }

        static bool IsSceneObjectActive(string objectName)
        {
            foreach (Transform candidate in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (candidate != null && candidate.name == objectName &&
                    candidate.gameObject.scene == SceneManager.GetActiveScene())
                    return candidate.gameObject.activeInHierarchy;
            }
            return false;
        }

        static Component FindSceneComponent(Type componentType)
        {
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (behaviour != null && componentType.IsInstanceOfType(behaviour) &&
                    behaviour.gameObject.scene == SceneManager.GetActiveScene())
                    return behaviour;
            return null;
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

        static RectTransform FindCardTransform(Transform root, string avatarId)
        {
            foreach (MonoBehaviour component in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null || component.GetType().Name != "AvatarCardUI") continue;
                string id = (string)component.GetType().GetProperty("AvatarId").GetValue(component);
                if (string.Equals(id, avatarId, StringComparison.Ordinal))
                    return component.transform as RectTransform;
            }
            return null;
        }

        static MonoBehaviour FindCardComponent(Transform cardRoot)
        {
            foreach (MonoBehaviour component in cardRoot.GetComponents<MonoBehaviour>())
            {
                if (component != null && component.GetType().Name == "AvatarCardUI")
                    return component;
            }
            return null;
        }
    }
}
