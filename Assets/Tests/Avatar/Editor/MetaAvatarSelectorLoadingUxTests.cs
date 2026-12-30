using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RTLTMPro;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// Regression coverage for the lightweight selector UX:
    ///   - DownloadProgress between the arrows is the carousel position indicator
    ///     (first card = 0/empty, last card = 1/full), never a download progress bar,
    ///   - catalog/thumbnail loading never shows the blocking center OverlayLoading dialog,
    ///   - selecting a card highlights it and updates the top-right profile thumbnail
    ///     immediately without starting the download/apply pipeline,
    ///   - Choose/apply download progress does not drive the carousel position strip,
    ///   - the failure path surfaces OverlayError with a working Retry button.
    /// </summary>
    public class MetaAvatarSelectorLoadingUxTests
    {
        const string SelectorPrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";
        const string CardPrefabPath = "Assets/Prefab/UI/Avatar/AvatarCard.prefab";

        readonly List<GameObject> created = new List<GameObject>();
        readonly List<UnityEngine.Object> ownedAssets = new List<UnityEngine.Object>();
        readonly HashSet<int> preexistingSelectorRoots = new HashSet<int>();

        [SetUp]
        public void SetUp()
        {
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
            for (int i = created.Count - 1; i >= 0; i--)
            {
                GameObject root = created[i];
                if (root == null) continue;

                MetaAvatarSelectorUI selector = root.GetComponent<MetaAvatarSelectorUI>();
                if (selector != null && MetaAvatarSelectorUI.Instance == selector)
                    InvokePrivate(selector, "OnDestroy");
                Object.DestroyImmediate(root);
            }
            created.Clear();

            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform != null && transform.parent == null && transform.name == "AvatarSelector_Mobile" &&
                    !preexistingSelectorRoots.Contains(transform.gameObject.GetInstanceID()))
                {
                    Object.DestroyImmediate(transform.gameObject);
                }
            }
            preexistingSelectorRoots.Clear();

            for (int i = ownedAssets.Count - 1; i >= 0; i--)
            {
                if (ownedAssets[i] != null) Object.DestroyImmediate(ownedAssets[i]);
            }
            ownedAssets.Clear();
        }

        [UnityTest]
        public IEnumerator CatalogLoad_ShowsCarouselPositionStrip_AndSelectionUpdatesProfileThumbImmediately()
        {
            LoadingUxCatalog catalog = CreateCatalog("Ux-2000", "Ux-2001");
            catalog.Gate = new TaskCompletionSource<bool>();
            MetaAvatarSelectorUI selector = CreateSelector(catalog);
            GameObject panel = null;

            Task show = selector.ShowAsync();
            yield return null;

            panel = FindRuntimePanel();
            Assert.IsNotNull(panel, "ShowAsync must instantiate and activate the selector panel.");

            GameObject overLoading = FindRequired(panel.transform, "OverlayLoading").gameObject;
            GameObject overError = FindRequired(panel.transform, "OverlayError").gameObject;
            GameObject overEmpty = FindRequired(panel.transform, "OverlayEmpty").gameObject;
            GameObject progress = FindRequired(panel.transform, "DownloadProgress").gameObject;
            Transform bottom = FindRequired(panel.transform, "BottomBar");
            Transform cancel = FindRequired(bottom, "CancelButton");
            Transform select = FindRequired(bottom, "SelectButton");

            // Stage A: while the catalog request is pending there are no cards yet, so
            // there is no carousel position to show; the full-screen loading modal is
            // never shown.
            Assert.IsFalse(show.IsCompleted, "The gated catalog must keep ShowAsync pending.");
            Assert.IsTrue(panel.activeSelf);
            Assert.IsFalse(overLoading.activeSelf, "Catalog loading must not activate OverlayLoading.");
            Assert.IsFalse(progress.activeSelf,
                "Before any card is focused there is no carousel position strip to show.");
            Assert.IsFalse(overError.activeSelf);
            Assert.IsFalse(overEmpty.activeSelf);
            Assert.IsFalse(cancel.gameObject.activeSelf, "Cancel pill stays hidden; Back closes the selector.");
            Assert.IsTrue(select.gameObject.activeSelf, "The Choose pill must stay visible.");
            Assert.IsTrue(FindRequired(panel.transform, "BackButton").gameObject.activeSelf);
            Assert.IsTrue(FindRequired(panel.transform, "CloseButton").gameObject.activeSelf);
            AssertBottomBandLayout(panel.transform, "catalog loading");

            catalog.Gate.TrySetResult(true);
            yield return WaitTask(show, "catalog load");
            yield return null;

            List<AvatarCardUI> cards = RenderedCards(panel);
            Assert.AreEqual(3, cards.Count, "2 API products + 1 local Skin card.");
            Assert.AreEqual(1, selector.CurrentCardIndex,
                "The first real catalog product must be centered; the local Skin card stays at index zero.");
            Assert.IsFalse(overLoading.activeSelf);
            Slider positionSlider = progress.GetComponent<Slider>();
            Assert.IsNotNull(positionSlider);
            Assert.IsTrue(progress.activeSelf,
                "The carousel position strip is visible while browsing the loaded cards.");
            Assert.AreEqual(1f / 2f, positionSlider.value, 0.001f,
                "Second of three cards must fill the strip to index / (count - 1).");
            Assert.IsFalse(overError.activeSelf);

            // Stage B: selecting a card highlights it, updates the top-right profile
            // thumbnail immediately and never shows a blocking modal or starts applying.
            AvatarCardUI targetCard = cards[2];
            Sprite thumb = CreateTestSprite();
            targetCard.SetThumbnail(thumb, false);

            targetCard.SelectionButton.onClick.Invoke();
            yield return null;

            Assert.AreEqual(2, selector.CurrentCardIndex);
            Assert.AreEqual(targetCard.AvatarId, GetPrivateField(selector, "selectedId"),
                "Clicking a card must select that product.");
            Assert.IsTrue(targetCard.IsSelected, "The selected card must show its checkmark.");
            Assert.IsFalse(cards[1].IsSelected, "The previous card checkmark must clear.");
            Assert.IsFalse(overLoading.activeSelf, "Selection must not show the blocking loading modal.");
            Assert.IsFalse(overError.activeSelf);
            Assert.IsTrue(progress.activeSelf,
                "Browsing/selecting keeps the carousel position strip visible.");
            Assert.AreEqual(1f, positionSlider.value, 0.001f,
                "Selecting the last card must fill the position strip to 1.");
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.IsFalse((bool)GetPrivateField(selector, "isPreparingApply"));
            Assert.AreEqual(1, catalog.DetailRequests.Count);
            Assert.AreEqual(targetCard.AvatarId, catalog.DetailRequests[0]);

            Transform close = FindRequired(panel.transform, "CloseButton");
            Image profileThumb = FindRequired(close, "ProfileThumb").GetComponent<Image>();
            Image profileGlyph = FindRequired(close, "Label").GetComponent<Image>();
            Assert.IsTrue(profileThumb.gameObject.activeSelf,
                "The top-right profile slot must switch to the selected card thumbnail.");
            Assert.IsTrue(profileThumb.enabled, "The profile thumbnail Image must be enabled at runtime.");
            Assert.AreSame(thumb, profileThumb.sprite,
                "The top-right profile icon must mirror the selected card's CurrentThumbnail.");
            Assert.IsFalse(profileGlyph.gameObject.activeSelf,
                "The fallback profile glyph hides while the selected thumbnail is shown.");

            // Selecting another product immediately swaps the top-right thumbnail.
            Sprite otherThumb = CreateTestSprite();
            AvatarCardUI otherCard = cards[1];
            otherCard.SetThumbnail(otherThumb, false);
            otherCard.SelectionButton.onClick.Invoke();
            yield return null;
            Assert.AreEqual(1, selector.CurrentCardIndex);
            Assert.IsTrue(otherCard.IsSelected);
            Assert.AreSame(otherThumb, profileThumb.sprite,
                "Selecting another card must update the profile thumbnail immediately.");
            Assert.AreEqual(0.5f, positionSlider.value, 0.001f,
                "Selecting the middle card must move the strip to index / (count - 1).");

            // First card is empty; navigating by arrow also moves the strip with no download running.
            selector.GoToAvatar(0);
            yield return null;
            Assert.AreEqual(0, selector.CurrentCardIndex);
            Assert.AreEqual(0f, positionSlider.value, 0.001f,
                "The first card must leave the carousel position strip empty.");
            Assert.IsTrue(progress.activeSelf);
            Button next = FindRequired(panel.transform, "NextButton").GetComponent<Button>();
            Assert.IsTrue(next.interactable);
            next.onClick.Invoke();
            yield return null;
            Assert.AreEqual(1, selector.CurrentCardIndex);
            Assert.AreEqual(0.5f, positionSlider.value, 0.001f,
                "Next must update the carousel position strip.");
            selector.GoToAvatar(2);
            yield return null;
            Assert.AreEqual(1f, positionSlider.value, 0.001f,
                "Programmatic GoToAvatar to the last card must fill the strip.");
        }

        [UnityTest]
        public IEnumerator ArrowNavigation_UpdatesCarouselPositionStrip_AndPendingThumbnailsDoNotDriveIt()
        {
            LoadingUxCatalog catalog = CreateCatalog("Ux-3000", "Ux-3001");
            MetaAvatarSelectorUI selector = CreateSelector(catalog);

            Task show = selector.ShowAsync();
            yield return WaitTask(show, "initial catalog load");
            yield return null;

            GameObject panel = FindRuntimePanel();
            Assert.IsNotNull(panel);
            List<AvatarCardUI> cards = RenderedCards(panel);
            Assert.AreEqual(3, cards.Count, "2 API products + 1 local Skin card.");
            GameObject progress = FindRequired(panel.transform, "DownloadProgress").gameObject;
            Slider slider = progress.GetComponent<Slider>();
            Assert.IsNotNull(slider);
            Assert.IsTrue(progress.activeSelf,
                "The carousel position strip is visible while browsing loaded cards.");
            Assert.AreEqual(0.5f, slider.value, 0.001f,
                "Second of three cards must fill the strip to 1 / (3 - 1).");

            // Both arrows and the visible position strip retain one shared control row.
            Transform scroll = FindRequired(panel.transform, "ScrollRect");
            Transform viewport = FindRequired(scroll, "Viewport");
            RectTransform previousRt = FindRequired(scroll, "PreviousButton") as RectTransform;
            RectTransform nextRt = FindRequired(scroll, "NextButton") as RectTransform;
            RectTransform progressRt = progress.transform as RectTransform;
            Assert.IsNotNull(previousRt);
            Assert.IsNotNull(nextRt);
            Assert.IsNotNull(progressRt);
            Assert.AreSame(scroll, previousRt.parent);
            Assert.AreSame(scroll, nextRt.parent);
            foreach (RectTransform arrow in new[] { previousRt, nextRt })
            {
                Assert.AreEqual(0f, arrow.anchorMin.y, 0.0001f);
                Assert.AreEqual(0f, arrow.anchorMax.y, 0.0001f);
                Assert.AreEqual(0f, arrow.pivot.y, 0.0001f);
                Assert.AreEqual(12f, arrow.anchoredPosition.y, 0.0001f);
            }
            // The slider stays under Content but is positioned from the ScrollRect's
            // arrow centers, not by reusing the unrelated Content-local y=12 offset.
            Assert.AreEqual(0.5f, progressRt.anchorMin.x, 0.0001f);
            Assert.AreEqual(0.5f, progressRt.anchorMax.x, 0.0001f);
            Assert.AreEqual(0f, progressRt.anchorMin.y, 0.0001f);
            Assert.AreEqual(0f, progressRt.anchorMax.y, 0.0001f);
            Assert.AreEqual(0.5f, progressRt.pivot.y, 0.0001f);
            Vector3 arrowRowCenter =
                (previousRt.TransformPoint(previousRt.rect.center) + nextRt.TransformPoint(nextRt.rect.center)) * 0.5f;
            Assert.Less(Vector3.Distance(arrowRowCenter, progressRt.TransformPoint(progressRt.rect.center)), 0.01f,
                "DownloadProgress must remain centered on the same row as both arrows.");
            RectTransform viewportRt = viewport as RectTransform;
            Assert.IsNotNull(viewportRt);
            Assert.AreEqual(0f, viewportRt.anchorMin.y, 0.0001f);
            Assert.AreEqual(1f, viewportRt.anchorMax.y, 0.0001f);
            Assert.AreEqual(120f, viewportRt.offsetMin.y, 0.0001f,
                "Card viewport must start above the arrow/progress control band.");
            Assert.AreEqual(0f, viewportRt.offsetMax.y, 0.0001f);
            AssertBottomBandLayout(panel.transform, "after catalog load");

            // Simulate in-flight thumbnail downloads (offline, no network): the strip is
            // the carousel position indicator and must not animate from thumbnail work.
            Sprite thumb1 = CreateTestSprite();
            Sprite thumb2 = CreateTestSprite();
            cards[1].SetThumbnail(thumb1, false);
            cards[2].SetThumbnail(thumb2, false);
            var pending = (IDictionary)GetPrivateField(selector, "thumbnailCtsMap");
            var pending1 = new CancellationTokenSource();
            var pending2 = new CancellationTokenSource();
            pending[cards[1]] = pending1;
            pending[cards[2]] = pending2;
            InvokePrivate(selector, "RefreshBottomProgress");
            InvokePrivate(selector, "AnimateBottomProgress");
            Assert.IsTrue(progress.activeSelf,
                "Pending thumbnail requests keep the carousel position strip mounted.");
            Assert.AreEqual(0.5f, slider.value, 0.001f,
                "Thumbnail downloads must not change the carousel position strip value.");
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.IsFalse((bool)GetPrivateField(selector, "isPreparingApply"));

            Button previous = FindRequired(panel.transform, "PreviousButton").GetComponent<Button>();
            Button next = FindRequired(panel.transform, "NextButton").GetComponent<Button>();
            Assert.IsNotNull(previous);
            Assert.IsNotNull(next);
            for (int step = 0; step < 40; step++)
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
                    "Arrow navigation must keep the carousel position strip visible.");
                Assert.AreEqual(selector.CurrentCardIndex / (float)(selector.CardCount - 1), slider.value, 0.001f,
                    "Arrow navigation must update the carousel position strip immediately.");
            }

            // Walk first -> middle -> last explicitly.
            selector.GoToAvatar(0);
            Assert.AreEqual(0f, slider.value, 0.001f, "First card must leave the position strip empty.");
            selector.GoToAvatar(1);
            Assert.AreEqual(0.5f, slider.value, 0.001f, "Middle card must sit at index / (count - 1).");
            selector.GoToAvatar(2);
            Assert.AreEqual(1f, slider.value, 0.001f, "Last card must fill the position strip.");

            Assert.AreEqual(3, selector.CardCount);
            List<AvatarCardUI> afterCards = RenderedCards(panel);
            Assert.AreEqual(3, afterCards.Count);
            Assert.AreSame(cards[0], afterCards[0], "Arrow spam must not destroy/recreate card slots.");
            Assert.AreSame(cards[1], afterCards[1]);
            Assert.AreSame(cards[2], afterCards[2]);
            Assert.AreSame(thumb1, cards[1].CurrentThumbnail, "Arrow spam must not clear card thumbnails.");
            Assert.AreSame(thumb2, cards[2].CurrentThumbnail);
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.IsFalse((bool)GetPrivateField(selector, "isPreparingApply"));
            Assert.IsFalse(FindRequired(panel.transform, "OverlayLoading").gameObject.activeSelf);
            Assert.AreEqual("Selected", GetPrivateField(selector, "currentState").ToString());

            pending.Remove(cards[1]);
            pending.Remove(cards[2]);
            InvokePrivate(selector, "RefreshBottomProgress");
            InvokePrivate(selector, "AnimateBottomProgress");
            Assert.IsTrue(progress.activeSelf,
                "Completing thumbnail work must not hide the carousel position strip.");
            Assert.AreEqual(1f, slider.value, 0.001f,
                "Completing thumbnail work must not alter the carousel position value.");
            pending1.Dispose();
            pending2.Dispose();
        }

        [UnityTest]
        public IEnumerator ChooseFailure_ShowsErrorDialogWithRetry_AndDownloadProgressDoesNotDrivePositionStrip()
        {
            LoadingUxCatalog catalog = CreateCatalog("Ux-Fail-1");
            catalog.DetailsDownloadUri = null;
            MetaAvatarSelectorUI selector = CreateSelector(catalog);

            Task show = selector.ShowAsync();
            yield return WaitTask(show, "initial catalog load");
            yield return null;

            GameObject panel = FindRuntimePanel();
            Assert.IsNotNull(panel);
            GameObject overLoading = FindRequired(panel.transform, "OverlayLoading").gameObject;
            GameObject overError = FindRequired(panel.transform, "OverlayError").gameObject;
            GameObject progress = FindRequired(panel.transform, "DownloadProgress").gameObject;
            Slider slider = progress.GetComponent<Slider>();
            Assert.IsNotNull(slider);
            Assert.IsTrue(progress.activeSelf);
            Assert.AreEqual(1f, slider.value, 0.001f,
                "The focused real product is the last of two cards, so the position strip starts full.");
            RTLTextMeshPro errorMessage = FindRequired(overError.transform, "MessageText").GetComponent<RTLTextMeshPro>();
            Transform retry = FindRequired(overError.transform, "RetryButton");

            // Stage C failure: Choose without a download URL must fail cleanly into
            // OverlayError (with a Retry button), never the blocking loading modal.
            selector.OnConfirm();
            yield return null;

            Assert.IsTrue(overError.activeSelf, "Choose failure must open OverlayError.");
            Assert.IsFalse(overLoading.activeSelf, "The blocking OverlayLoading must stay hidden.");
            string shownMessage = !string.IsNullOrEmpty(errorMessage.OriginalText)
                ? errorMessage.OriginalText
                : errorMessage.text;
            StringAssert.Contains("download URL", shownMessage,
                "The error dialog must show the pipeline failure reason.");
            Assert.IsTrue(retry.gameObject.activeSelf && retry.gameObject.activeInHierarchy,
                "OverlayError must expose a Retry button.");
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.IsFalse((bool)GetPrivateField(selector, "isPreparingApply"));
            Assert.IsTrue(progress.activeSelf,
                "The carousel position strip stays mounted behind the error overlay.");
            Assert.AreEqual(selector.CurrentCardIndex / (float)(selector.CardCount - 1), slider.value, 0.001f,
                "An error state must not alter the carousel position value.");

            // Retry re-runs the catalog flow and clears the error overlay.
            Button retryButton = retry.GetComponent<Button>();
            Assert.IsNotNull(retryButton);
            retryButton.onClick.Invoke();
            yield return null;
            yield return null;

            Assert.IsFalse(overError.activeSelf, "Retry must clear the error overlay while reloading.");
            Assert.IsFalse(overLoading.activeSelf, "Retry reload must not show the blocking loading modal.");
            Assert.AreEqual(2, RenderedCards(panel).Count);
            Assert.IsTrue(progress.activeSelf);
            Assert.AreEqual(selector.CurrentCardIndex / (float)(selector.CardCount - 1), slider.value, 0.001f,
                "Reloading the same catalog keeps the carousel position strip accurate.");

            // Applying state is not a position change; download progress values passed
            // to the old apply-progress hook must never move this strip either.
            Type selectorStateType = typeof(MetaAvatarSelectorUI).Assembly.GetType("Network_A.Avatar.SelectorState");
            Assert.IsNotNull(selectorStateType);
            float expectedPosition = selector.CurrentCardIndex / (float)(selector.CardCount - 1);
            object applyingState = Enum.Parse(selectorStateType, "Applying");
            InvokePrivate(selector, "SetState", applyingState, null);
            InvokePrivate(selector, "SetApplyProgress", 0.42f);
            InvokePrivate(selector, "AnimateBottomProgress");

            AssertBottomBandLayout(panel.transform, "applying");
            GameObject boundInstance = GetPrivateField(selector, "instance") as GameObject;
            Assert.IsTrue(progress.activeSelf,
                "Applying keeps the carousel position strip visible. state=" + GetPrivateField(selector, "currentState") +
                " transitioning=" + GetPrivateField(selector, "isTransitioningAfterApply") +
                " refreshing=" + GetPrivateField(selector, "isRefreshingCatalog") +
                " instanceActive=" + (boundInstance != null && boundInstance.activeSelf) +
                " boundProgress=" + (GetPrivateField(selector, "progressBar") != null) +
                " transformMatch=" + ReferenceEquals(progress.transform, (GetPrivateField(selector, "progressBar") as Slider)?.transform) +
                " instanceMatch=" + ReferenceEquals(panel, boundInstance));
            Assert.IsFalse(overLoading.activeSelf, "Applying must not show the blocking OverlayLoading.");
            Assert.IsFalse(overError.activeSelf);
            Assert.AreEqual(expectedPosition, slider.value, 0.02f,
                "Apply/download progress (0.42) must not drive the carousel position strip.");

            InvokePrivate(selector, "SetApplyProgress", 0.83f);
            InvokePrivate(selector, "AnimateBottomProgress");
            Assert.AreEqual(expectedPosition, slider.value, 0.02f,
                "Subsequent apply/download progress (0.83) must not move the carousel position strip.");

            object errorState = Enum.Parse(selectorStateType, "Error");
            InvokePrivate(selector, "SetState", errorState, "Avatar download failed. Keep the current Skin.");
            Assert.IsTrue(overError.activeSelf);
            Assert.IsTrue(progress.activeSelf,
                "The error state leaves the carousel position indicator untouched.");
            Assert.AreEqual(expectedPosition, slider.value, 0.001f,
                "The error state must not reset the carousel position strip.");
        }

        [UnityTest]
        public IEnumerator ChooseLocksCarouselArrowsAndDrag_ThenRestoresPagingAfterFailure()
        {
            LoadingUxCatalog catalog = CreateCatalog("Ux-Lock-1", "Ux-Lock-2");
            catalog.DetailsDownloadUri = null;
            catalog.DetailsGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            MetaAvatarSelectorUI selector = CreateSelector(catalog);

            Task show = selector.ShowAsync();
            yield return WaitTask(show, "initial catalog load");
            yield return null;

            GameObject panel = FindRuntimePanel();
            Assert.IsNotNull(panel);
            List<AvatarCardUI> cards = RenderedCards(panel);
            Assert.AreEqual(3, cards.Count, "2 API products + 1 local Skin card.");

            Transform scrollTransform = FindRequired(panel.transform, "ScrollRect");
            ScrollRect scrollRect = scrollTransform.GetComponent<ScrollRect>();
            EventTrigger dragTrigger = scrollTransform.GetComponent<EventTrigger>();
            Button previous = FindRequired(panel.transform, "PreviousButton").GetComponent<Button>();
            Button next = FindRequired(panel.transform, "NextButton").GetComponent<Button>();
            Slider strip = FindRequired(panel.transform, "DownloadProgress").GetComponent<Slider>();
            Assert.IsNotNull(scrollRect);
            Assert.IsNotNull(dragTrigger);
            Assert.IsNotNull(previous);
            Assert.IsNotNull(next);
            Assert.IsNotNull(strip);
            Assert.AreEqual(1, selector.CurrentCardIndex,
                "The first real product is focused between Previous and Next.");

            // Baseline: unlocked carousel exposes arrows, horizontal ScrollRect and snap listeners.
            Assert.IsTrue(previous.interactable);
            Assert.IsTrue(next.interactable);
            Assert.IsTrue(scrollRect.enabled);
            Assert.IsTrue(scrollRect.horizontal);
            Assert.AreEqual(1, CountDragEntries(dragTrigger, EventTriggerType.BeginDrag));
            Assert.AreEqual(1, CountDragEntries(dragTrigger, EventTriggerType.EndDrag));
            Assert.IsTrue(cards[1].SelectionButton.interactable);
            float unlockedStripValue = strip.value;

            // Choose starts the prepare/apply pipeline; details are gated so the lock
            // state remains observable for this frame.
            selector.OnConfirm();
            yield return null;

            Assert.IsTrue((bool)GetPrivateField(selector, "isPreparingApply"),
                "Choose must hold the prepare lock while product details are pending.");
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.AreEqual(1, catalog.DetailRequests.Count);
            Assert.IsFalse(previous.interactable, "Previous must be disabled while Choose prepares/applies.");
            Assert.IsFalse(next.interactable, "Next must be disabled while Choose prepares/applies.");
            Assert.IsFalse(scrollRect.enabled, "The card ScrollRect must stop handling drag while Choose prepares/applies.");
            Assert.IsFalse(scrollRect.horizontal, "Horizontal carousel scrolling must be disabled while locked.");
            Assert.AreEqual(0, CountDragEntries(dragTrigger, EventTriggerType.BeginDrag),
                "Snap drag listeners must be removed while locked.");
            Assert.AreEqual(0, CountDragEntries(dragTrigger, EventTriggerType.EndDrag),
                "Snap drag listeners must be removed while locked.");
            foreach (AvatarCardUI card in cards)
                Assert.IsFalse(card.SelectionButton.interactable, "Card buttons must be disabled while locked.");

            // Arrow clicks, swipe snap events, programmatic navigation and card clicks must
            // not change the focused card while the apply pipeline owns the selection.
            next.onClick.Invoke();
            previous.onClick.Invoke();
            selector.GoToNextAvatar();
            selector.GoToPreviousAvatar();
            selector.GoToAvatar(0);
            selector.GoToAvatar(2);
            foreach (AvatarCardUI card in cards)
                card.SelectionButton.onClick.Invoke();
            InvokePrivate(selector, "OnCarouselEndDrag");
            yield return null;

            Assert.AreEqual(1, selector.CurrentCardIndex,
                "No arrow/swipe/card action may change the focused card while locked.");
            Assert.AreEqual(1, catalog.DetailRequests.Count,
                "Card clicks during the lock must not start another details request.");
            Assert.AreEqual(unlockedStripValue, strip.value, 0.001f,
                "The position strip stays on the locked card.");

            // Cancel/failure path: detail gate resolves without a download URL, Choose
            // fails into OverlayError and the finally block must unlock the carousel.
            catalog.DetailsGate.TrySetResult(true);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (((bool)GetPrivateField(selector, "isPreparingApply") ||
                    (bool)GetPrivateField(selector, "isApplying")) &&
                   Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return null;

            Assert.IsFalse((bool)GetPrivateField(selector, "isPreparingApply"));
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.IsTrue(FindRequired(panel.transform, "OverlayError").gameObject.activeSelf,
                "Missing download URL keeps the expected Choose failure path.");
            Assert.IsTrue(previous.interactable, "Previous must be restored after the apply fails.");
            Assert.IsTrue(next.interactable, "Next must be restored after the apply fails.");
            Assert.IsTrue(scrollRect.enabled, "The card ScrollRect must be re-enabled after failure.");
            Assert.IsTrue(scrollRect.horizontal, "Horizontal carousel scrolling must be restored after failure.");
            Assert.AreEqual(1, CountDragEntries(dragTrigger, EventTriggerType.BeginDrag),
                "Snap drag listeners must be restored after failure.");
            Assert.AreEqual(1, CountDragEntries(dragTrigger, EventTriggerType.EndDrag),
                "Snap drag listeners must be restored after failure.");
            foreach (AvatarCardUI card in cards)
                Assert.IsTrue(card.SelectionButton.interactable, "Card buttons must be restored after failure.");

            // Paging works again after the lock is released.
            next.onClick.Invoke();
            Assert.AreEqual(2, selector.CurrentCardIndex, "Next must work again after unlock.");
            Assert.AreEqual(1f, strip.value, 0.001f);
            previous.onClick.Invoke();
            Assert.AreEqual(1, selector.CurrentCardIndex, "Previous must work again after unlock.");
            Assert.AreEqual(0.5f, strip.value, 0.001f);
        }

        [UnityTest]
        public IEnumerator ApplyingLockDisablesArrowsAndDrag_AndRestoresWhenApplyEnds()
        {
            LoadingUxCatalog catalog = CreateCatalog("Ux-Apply-Lock-1", "Ux-Apply-Lock-2");
            MetaAvatarSelectorUI selector = CreateSelector(catalog);
            Task show = selector.ShowAsync();
            yield return WaitTask(show, "initial catalog load");
            yield return null;

            GameObject panel = FindRuntimePanel();
            Assert.IsNotNull(panel);
            Transform scrollTransform = FindRequired(panel.transform, "ScrollRect");
            ScrollRect scrollRect = scrollTransform.GetComponent<ScrollRect>();
            EventTrigger dragTrigger = scrollTransform.GetComponent<EventTrigger>();
            Button previous = FindRequired(panel.transform, "PreviousButton").GetComponent<Button>();
            Button next = FindRequired(panel.transform, "NextButton").GetComponent<Button>();
            Assert.IsNotNull(scrollRect);
            Assert.IsNotNull(dragTrigger);
            Assert.AreEqual(1, selector.CurrentCardIndex);

            // Enter the Applying state exactly as OnConfirm does once the download starts.
            SetPrivateField(selector, "isPreparingApply", false);
            SetPrivateField(selector, "isApplying", true);
            selector.UpdateNavigationButtons();
            InvokePrivate(selector, "SyncCarouselDragListeners");
            InvokePrivate(selector, "UpdateSelectButton");
            yield return null;

            Assert.IsFalse(previous.interactable, "Previous must be disabled while applying/downloading.");
            Assert.IsFalse(next.interactable, "Next must be disabled while applying/downloading.");
            Assert.IsFalse(scrollRect.enabled, "The card ScrollRect must be disabled while applying/downloading.");
            Assert.IsFalse(scrollRect.horizontal, "Horizontal scroll must be disabled while applying/downloading.");
            Assert.AreEqual(0, CountDragEntries(dragTrigger, EventTriggerType.BeginDrag));
            Assert.AreEqual(0, CountDragEntries(dragTrigger, EventTriggerType.EndDrag));
            next.onClick.Invoke();
            previous.onClick.Invoke();
            selector.GoToAvatar(0);
            selector.GoToNextAvatar();
            InvokePrivate(selector, "OnCarouselEndDrag");
            Assert.AreEqual(1, selector.CurrentCardIndex,
                "Applying/downloading must prevent changing the focused card.");

            // Operation completion/cancellation clears the lock and restores paging.
            SetPrivateField(selector, "isApplying", false);
            selector.UpdateNavigationButtons();
            InvokePrivate(selector, "SyncCarouselDragListeners");
            InvokePrivate(selector, "UpdateSelectButton");
            yield return null;

            Assert.IsTrue(previous.interactable);
            Assert.IsTrue(next.interactable);
            Assert.IsTrue(scrollRect.enabled);
            Assert.IsTrue(scrollRect.horizontal);
            Assert.AreEqual(1, CountDragEntries(dragTrigger, EventTriggerType.BeginDrag));
            Assert.AreEqual(1, CountDragEntries(dragTrigger, EventTriggerType.EndDrag));
            next.onClick.Invoke();
            Assert.AreEqual(2, selector.CurrentCardIndex, "Paging must resume after apply unlock.");
        }

        [UnityTest]
        public IEnumerator HideDuringChooseLock_ReopenStartsUnlockedAndPagingWorks()
        {
            LoadingUxCatalog catalog = CreateCatalog("Ux-Reopen-1", "Ux-Reopen-2");
            catalog.DetailsGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            MetaAvatarSelectorUI selector = CreateSelector(catalog);

            Task show = selector.ShowAsync();
            yield return WaitTask(show, "initial catalog load");
            yield return null;

            GameObject panel = FindRuntimePanel();
            Assert.IsNotNull(panel);
            Transform scrollTransform = FindRequired(panel.transform, "ScrollRect");
            ScrollRect scrollRect = scrollTransform.GetComponent<ScrollRect>();
            EventTrigger dragTrigger = scrollTransform.GetComponent<EventTrigger>();
            Button previous = FindRequired(panel.transform, "PreviousButton").GetComponent<Button>();
            Button next = FindRequired(panel.transform, "NextButton").GetComponent<Button>();
            Assert.AreEqual(1, selector.CurrentCardIndex);

            selector.OnConfirm();
            yield return null;
            Assert.IsTrue((bool)GetPrivateField(selector, "isPreparingApply"));
            Assert.IsFalse(scrollRect.enabled, "Carousel must be locked while details are pending.");
            Assert.AreEqual(0, CountDragEntries(dragTrigger, EventTriggerType.BeginDrag));

            // Close the selector mid-Choose (Back / Close / Cancel). The lock must be
            // released before hiding so the reused panel reopens unlocked.
            selector.Hide();
            yield return null;
            Assert.IsFalse(panel.activeSelf, "Hide must close the panel.");
            Assert.IsFalse((bool)GetPrivateField(selector, "isPreparingApply"));
            Assert.IsFalse((bool)GetPrivateField(selector, "isApplying"));
            Assert.IsTrue(scrollRect.enabled, "Hide must release the ScrollRect lock.");
            Assert.IsTrue(scrollRect.horizontal, "Hide must restore horizontal carousel scrolling.");
            Assert.AreEqual(1, CountDragEntries(dragTrigger, EventTriggerType.BeginDrag),
                "Hide must restore the snap drag listeners.");

            catalog.DetailsGate = null;
            Task reopen = selector.ShowAsync();
            yield return WaitTask(reopen, "reopen catalog load");
            yield return null;

            GameObject reopened = FindRuntimePanel();
            Assert.IsNotNull(reopened);
            Assert.IsTrue(reopened.activeSelf, "Selector must reopen after Hide.");
            ScrollRect reopenedScroll = FindRequired(reopened.transform, "ScrollRect").GetComponent<ScrollRect>();
            EventTrigger reopenedTrigger = FindRequired(reopened.transform, "ScrollRect").GetComponent<EventTrigger>();
            Button reopenedPrevious = FindRequired(reopened.transform, "PreviousButton").GetComponent<Button>();
            Button reopenedNext = FindRequired(reopened.transform, "NextButton").GetComponent<Button>();
            Assert.IsTrue(reopenedScroll.enabled && reopenedScroll.horizontal,
                "Reopened selector must accept carousel scrolling.");
            Assert.AreEqual(1, CountDragEntries(reopenedTrigger, EventTriggerType.BeginDrag));
            Assert.AreEqual(1, CountDragEntries(reopenedTrigger, EventTriggerType.EndDrag));
            Assert.AreEqual(1, selector.CurrentCardIndex);
            Assert.IsTrue(reopenedPrevious.interactable);
            Assert.IsTrue(reopenedNext.interactable);
            foreach (AvatarCardUI card in RenderedCards(reopened))
                Assert.IsTrue(card.SelectionButton.interactable, "Cards must be interactive after reopening.");

            reopenedNext.onClick.Invoke();
            Assert.AreEqual(2, selector.CurrentCardIndex, "Paging must work after closing/reopening mid-Choose.");
            reopenedPrevious.onClick.Invoke();
            Assert.AreEqual(1, selector.CurrentCardIndex);
        }

        static int CountDragEntries(EventTrigger trigger, EventTriggerType type)
        {
            if (trigger == null || trigger.triggers == null) return 0;
            int count = 0;
            foreach (EventTrigger.Entry entry in trigger.triggers)
                if (entry != null && entry.eventID == type) count++;
            return count;
        }

        static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "Missing private field " + fieldName);
            field.SetValue(target, value);
        }

        LoadingUxCatalog CreateCatalog(params string[] productIds)
        {
            var host = new GameObject("LoadingUxCatalogHost");
            created.Add(host);
            var catalog = host.AddComponent<LoadingUxCatalog>();
            catalog.Entries = new List<AvatarCatalogEntry>();
            for (int i = 0; i < productIds.Length; i++)
            {
                catalog.Entries.Add(new AvatarCatalogEntry
                {
                    ProductId = productIds[i],
                    DisplayName = "آواتار تست " + (i + 1),
                    ThumbnailUri = null
                });
            }
            catalog.DetailsDownloadUri = "https://example.invalid/model.glb";
            return catalog;
        }

        MetaAvatarSelectorUI CreateSelector(LoadingUxCatalog catalog)
        {
            GameObject selectorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SelectorPrefabPath);
            GameObject cardPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CardPrefabPath);
            Assert.IsNotNull(selectorPrefab, "AvatarSelector_Mobile.prefab is missing.");
            Assert.IsNotNull(cardPrefab, "AvatarCard.prefab is missing.");

            var host = new GameObject("MetaAvatarSelectorLoadingUxHost");
            created.Add(host);
            MetaAvatarSelectorUI selector = host.AddComponent<MetaAvatarSelectorUI>();
            InvokePrivate(selector, "Awake");

            var so = new SerializedObject(selector);
            so.FindProperty("mobileSelectorPrefab").objectReferenceValue = selectorPrefab;
            so.FindProperty("avatarCardPrefab").objectReferenceValue = cardPrefab.GetComponent<AvatarCardUI>();
            so.FindProperty("catalogProvider").objectReferenceValue = catalog;
            so.FindProperty("includeLocalSkin").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();
            return selector;
        }

        GameObject FindRuntimePanel()
        {
            foreach (Transform transform in Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (transform != null && transform.parent == null && transform.name == "AvatarSelector_Mobile" &&
                    !preexistingSelectorRoots.Contains(transform.gameObject.GetInstanceID()))
                    return transform.gameObject;
            }
            return null;
        }

        static void AssertBottomBandLayout(Transform panel, string context)
        {
            Assert.IsNotNull(panel, context + ": selector panel is required.");
            Transform scroll = FindRequired(panel, "ScrollRect");
            RectTransform previousRt = FindRequired(scroll, "PreviousButton") as RectTransform;
            RectTransform nextRt = FindRequired(scroll, "NextButton") as RectTransform;
            RectTransform progressRt = FindRequired(panel, "DownloadProgress") as RectTransform;
            Transform bottom = FindRequired(panel, "BottomBar");
            RectTransform selectRt = FindRequired(bottom, "SelectButton") as RectTransform;
            RectTransform viewportRt = FindRequired(scroll, "Viewport") as RectTransform;
            Assert.IsNotNull(previousRt);
            Assert.IsNotNull(nextRt);
            Assert.IsNotNull(progressRt);
            Assert.IsNotNull(selectRt);
            Assert.IsNotNull(viewportRt);

            Vector3 previousCenter = previousRt.TransformPoint(previousRt.rect.center);
            Vector3 nextCenter = nextRt.TransformPoint(nextRt.rect.center);
            Vector3 arrowRowCenter = (previousCenter + nextCenter) * 0.5f;
            Vector3 progressCenter = progressRt.TransformPoint(progressRt.rect.center);
            Assert.Less(Vector3.Distance(arrowRowCenter, progressCenter), 0.01f,
                context + ": DownloadProgress must stay centered on the same row as PreviousButton and NextButton.");
            Assert.Greater(progressCenter.x, Mathf.Min(previousCenter.x, nextCenter.x),
                context + ": DownloadProgress must sit between the left and right arrows.");
            Assert.Less(progressCenter.x, Mathf.Max(previousCenter.x, nextCenter.x),
                context + ": DownloadProgress must sit between the left and right arrows.");

            var panelRt = panel as RectTransform;
            Assert.IsNotNull(panelRt);
            Bounds previousBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, previousRt);
            Bounds nextBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, nextRt);
            Bounds arrowBounds = previousBounds;
            arrowBounds.Encapsulate(nextBounds);
            Bounds progressBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, progressRt);
            Bounds chooseBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, selectRt);
            Bounds viewportBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(panelRt, viewportRt);
            Assert.Less(chooseBounds.max.y, arrowBounds.min.y,
                context + ": Choose must be on its own row BELOW the arrow band, not between the arrows.");
            Assert.Less(chooseBounds.max.y, progressBounds.min.y,
                context + ": Choose must be below the progress strip, not sharing its row.");
            Assert.GreaterOrEqual(viewportBounds.min.y, arrowBounds.max.y,
                context + ": The card viewport must sit above the bottom arrow/progress control band.");
        }

        static List<AvatarCardUI> RenderedCards(GameObject panel)
        {
            var cards = new List<AvatarCardUI>();
            if (panel == null) return cards;
            foreach (AvatarCardUI card in panel.GetComponentsInChildren<AvatarCardUI>(true))
            {
                if (card != null) cards.Add(card);
            }
            return cards;
        }

        Sprite CreateTestSprite()
        {
            var texture = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            var pixels = new Color32[8 * 8];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(90, 160, 220, 255);
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            ownedAssets.Add(texture);

            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, 8f, 8f), new Vector2(0.5f, 0.5f));
            ownedAssets.Add(sprite);
            return sprite;
        }

        static object GetPrivateField(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "Missing private field " + fieldName);
            return field.GetValue(target);
        }

        static void InvokePrivate(object target, string methodName, params object[] arguments)
        {
            Type type = target.GetType();
            MethodInfo method = null;
            foreach (MethodInfo candidate in type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (candidate.Name == methodName && candidate.GetParameters().Length == (arguments?.Length ?? 0))
                {
                    method = candidate;
                    break;
                }
            }
            Assert.IsNotNull(method, "Missing private method " + methodName);
            object result = method.Invoke(target, arguments);
            if (result is Task task)
                task.GetAwaiter().GetResult();
        }

        static Transform FindRequired(Transform root, string name)
        {
            Transform found = FindChildRecursive(root, name);
            Assert.IsNotNull(found, "Expected node '" + name + "' under '" + (root != null ? root.name : "<null>") + "'.");
            return found;
        }

        static Transform FindChildRecursive(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            foreach (Transform child in root)
            {
                Transform found = FindChildRecursive(child, name);
                if (found != null) return found;
            }
            return null;
        }

        static IEnumerator WaitTask(Task task, string label, float timeoutSeconds = 5f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(task.IsCompleted, label + " did not complete in time.");
            if (task.IsFaulted)
                Assert.Fail(label + " failed: " + task.Exception);
        }
    }

    public class LoadingUxCatalog : MonoBehaviour, IMeta3dAvatarCatalog
    {
        public List<AvatarCatalogEntry> Entries = new List<AvatarCatalogEntry>();
        public TaskCompletionSource<bool> Gate;
        public TaskCompletionSource<bool> DetailsGate;
        public string DetailsDownloadUri = "https://example.invalid/model.glb";
        public readonly List<string> DetailRequests = new List<string>();

        public async Task<ApiResult<List<AvatarCatalogEntry>>> GetAvatarProductsAsync(CancellationToken cancellationToken)
        {
            if (Gate != null)
            {
                using (cancellationToken.Register(() => Gate.TrySetCanceled()))
                    await Gate.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }
            return ApiResult<List<AvatarCatalogEntry>>.Ok(new List<AvatarCatalogEntry>(Entries));
        }

        public async Task<ApiResult<AvatarProductDetails>> GetProductDetailsAsync(
            string productId, CancellationToken cancellationToken)
        {
            DetailRequests.Add(productId);
            if (DetailsGate != null)
            {
                using (cancellationToken.Register(() => DetailsGate.TrySetCanceled()))
                    await DetailsGate.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }
            return ApiResult<AvatarProductDetails>.Ok(new AvatarProductDetails
            {
                ProductId = productId,
                DisplayName = "آواتار تست " + productId,
                DownloadUri = DetailsDownloadUri,
                Version = "1.0.0",
                Description = "توضیحات تست"
            });
        }
    }
}
