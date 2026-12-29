using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.UI;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using TMPro;
using RTLTMPro;

namespace Network_A.Avatar
{
    [DisallowMultipleComponent]
    public class MetaAvatarSelectorUI : MonoBehaviour
    {
        public const string LocalSkinId = "skin_avatar_1";
        public const string PreviewHostName = "Local_Player_Preview";
        const string PreviewModeStatus = "Preview mode: the selected avatar is saved for your next scene.";

        // Bottom carousel geometry (matches MetaAvatarSelectorMobileBuilder):
        // [PreviousButton | DownloadProgress | NextButton] share one band at the bottom of
        // ScrollRect (12..100 from its bottom edge), the card viewport stays above it
        // (120 inset), and Choose lives on its own row above the band. DownloadProgress
        // is the carousel position strip: empty on the first card, full on the last.
        const float CarouselArrowBottomOffset = -118f; // ScrollRect bottom(130) - 118 => arrow band 12..100.
        const float CarouselViewportBottomInset = 120f;
        // Choose row is above the arrow/progress band and directly under the cards:
        // Arrow/progress band sits at the very bottom: arrows = 12..100, progress center = 56.
        // cards bottom = 250, Choose = 130..226, arrow band top = 100.
        const float ChooseBottomBarBottomY = 122f;
        const float ChooseBottomBarHeight = 112f;
        const float ChooseBottomBarPaddingY = 8f;

        public static MetaAvatarSelectorUI Instance { get; private set; }
        public bool IsVisible => instance != null && instance.activeSelf;
        public event Action<bool> VisibilityChanged;

        public static string GetNextSceneAfterApply()
        {
            if (Instance != null && !string.IsNullOrWhiteSpace(Instance.nextSceneAfterApply))
                return Instance.nextSceneAfterApply.Trim();
            return string.Empty;
        }

        [Header("Selector Prefabs (Platform)")]
        [Tooltip("Complete Desktop selector prefab (Desktop textures already assigned). Loaded on non-mobile platforms.")]
        [SerializeField] GameObject desktopSelectorPrefab;
        [Tooltip("Complete Mobile selector prefab (Mobile textures already assigned). Loaded on Android/iPhone/mobile platforms.")]
        [SerializeField] GameObject mobileSelectorPrefab;
        [SerializeField] Sprite defaultThumbnail;
        [SerializeField] MonoBehaviour catalogProvider;

        [Header("Avatar Cards")]
        [Tooltip("Reusable AvatarCard prefab (Assets/Prefab/UI/Avatar/AvatarCard.prefab). " +
                 "One instance is created for every product returned by the catalog.")]
        [SerializeField] AvatarCardUI avatarCardPrefab;

        [Tooltip("Optional explicit card container (normally the ScrollRect content object named 'Grid'). " +
                 "When empty it is resolved from the instantiated selector prefab (Grid → ScrollRect.content).")]
        [SerializeField] Transform avatarCardsContainer;

        [Tooltip("Show the built-in local Skin entry in addition to the API products.")]
        [SerializeField] bool includeLocalSkin = true;

        [Header("Carousel Layout")]
        [SerializeField, Min(1f)] float cardWidth = 440f;
        [SerializeField, Min(1f)] float cardHeight = 586f;
        [SerializeField, Min(0f)] float horizontalSpacing = 28f;
        [SerializeField, Min(0f)] float carouselAnimationDuration = 0.32f;
        [SerializeField, Min(0f)] float sidePadding = 24f;
        [SerializeField] bool showAdjacentCards = true;
        [SerializeField, Range(1f, 1.25f)] float focusedCardScale = 1.06f;
        [SerializeField, Range(0.5f, 1f)] float adjacentCardScale = 0.82f;
        [SerializeField] AnimationCurve carouselEasing = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        [Header("Success Transition")]
        [SerializeField, Min(0f)] float successTransitionDelay = 2f;
        [Tooltip("Build Settings scene loaded after a successful selection when auto-close is enabled.")]
        [SerializeField] string nextSceneAfterApply = "Lobby 1 WebGL";

        [Header("Behavior")]
        [Tooltip("If false, Apply requires MetaAvatarNetSync on the local player. " +
                 "If true, Apply can proceed without network sync (avatar applies locally only).")]
        [SerializeField] bool allowLocalOnlyApply = false;

        [Header("Test Avatar")]
        [Tooltip("Optional avatar ID to directly select and apply (for testing / QA without browsing). Leave empty to use the focused catalog card.")]
        [SerializeField] string selectedTestAvatarId = "";

        [Header("Simulation Fallback (Test Only)")]
        [Tooltip("TEST-ONLY: when true and the real download/model-apply pipeline fails, complete the flow with a local mock avatar instead of erroring out. Production must keep this disabled.")]
        [SerializeField] bool enableSimulationFallback = false;

        [Tooltip("Mock avatar ID used by the simulation fallback.")]
        [SerializeField] string simulationMockAvatarId = "simulation_meta_rang_mock";

        [Tooltip("Optional mock model prefab used by the simulation fallback. If null, a plain placeholder GameObject is created.")]
        [SerializeField] GameObject simulationMockModelPrefab;

        MetaAvatarApplier applier;
        GameObject instance;
        GameObject instantiatedPrefab;
        RectTransform grid;
        RectTransform carouselViewport;
        ScrollRect scrollRect;
        Button previousButton;
        Button nextButton;
        HorizontalLayoutGroup carouselLayout;
        ContentSizeFitter carouselContentFitter;
        EventTrigger scrollDragTrigger;
        EventTrigger.Entry beginDragEntry;
        EventTrigger.Entry endDragEntry;
        Coroutine carouselMovement;
        Vector2 lastViewportSize;
        bool isSettingUpCarousel;
        RTLTextMeshPro statusText;
        Button selectButton;
        Button cancelButton;
        Button closeButton;
        Button backButton;
        Button retryButton;
        GameObject overLoading;
        RTLTextMeshPro overLoadingText;
        GameObject overEmpty;
        GameObject overError;
        GameObject overSuccess;
        GameObject detailsPanel;
        Image detailImage;
        RTLTextMeshPro detailName;
        TMP_Text detailId;
        RTLTextMeshPro detailDescription;
        TMP_Text detailVersion;
        TMP_Text detailDownloadInfo;
        Button detailSelectButton;
        Button detailBackButton;
        RTLTextMeshPro overErrorMsg;
        RTLTextMeshPro overEmptyMsg;
        RTLTextMeshPro overSuccessMsg;
        Image previewThumb;
        RTLTextMeshPro previewName;
        TMP_Text previewBadge;
        Slider progressBar;
        RectTransform carouselProgressTrack;
        RectTransform carouselProgressGlow;
        RectTransform carouselProgressPill;

        Image profileThumb;
        Image profileGlyph;
        Sprite profileGlyphDefaultSprite;
        SelectorState currentState = SelectorState.Selected;

        // Card fonts derived from the baked selector texts (set in BindChildren):
        // rtlCardFont -> Digi Lalezar Plus Unity SDF (Persian), latinCardFont -> LiberationSans SDF (IDs).
        TMP_FontAsset rtlCardFont;
        TMP_FontAsset latinCardFont;

        readonly List<AvatarCatalogEntry> products = new List<AvatarCatalogEntry>();
        readonly List<AvatarCardUI> cardInstances = new List<AvatarCardUI>();
        readonly HashSet<Sprite> downloadedSprites = new HashSet<Sprite>();
        readonly Dictionary<AvatarCardUI, CancellationTokenSource> thumbnailCtsMap =
            new Dictionary<AvatarCardUI, CancellationTokenSource>();
        // Persistent thumbnail cache: fetched sprites stay referenced for the lifetime of
        // this selector, so paging/scrolling/refreshing never clears or re-downloads cards
        // whose image is already available. Released only in OnDestroy.
        readonly Dictionary<string, Sprite> thumbnailCacheByUrl =
            new Dictionary<string, Sprite>(StringComparer.Ordinal);
        readonly HashSet<string> failedThumbnailUrls = new HashSet<string>(StringComparer.Ordinal);

        CancellationTokenSource activeCts;
        CancellationTokenSource detailCts;
        CancellationTokenSource applyCts;
        CancellationTokenSource imageDetailsCts;
        CancellationTokenSource catalogPageCts;

        Sprite detailOwnedSprite;

        IMeta3dAvatarCatalog runtimeCatalog;
        AvatarCatalogEntry selectedProduct;
        AvatarProductDetails selectedProductDetails;
        string selectedId;
        int detailRequestGeneration;
        int showGeneration;
        int thumbnailGeneration;
        int applyOperationGeneration;
        float nextLocalPlayerLookupTime;
        bool isBusy;
        bool isRefreshingCatalog;
        bool autoCloseOnConfirm = true;
        int currentCardIndex = -1;
        int loadedCatalogPage;
        int lastCatalogPage = 1;
        bool hasMoreCatalogPages;
        bool isLoadingCatalogPage;

        bool isPreparingApply;
        bool isApplying;
        bool isTransitioningAfterApply;
        bool catalogProviderTypeErrorLogged;

        // Image loading limits to protect mobile memory.
        const int MaxImageBytes = 4 * 1024 * 1024;
        const int MaxImagePixels = 4 * 1024 * 1024;
        const int ImageTimeoutSeconds = 15;
        const int MaxThumbnailRetries = 2;
        // Lazy loading: only the focused card and its visible neighbours request thumbnails,
        // and the next catalog page is fetched when focus gets this close to the loaded end.
        const int LazyVisibleCardRadius = 1;
        const int NextPagePrefetchThreshold = 2;

        // Shared runtime fallback sprite (one Texture2D + one Sprite per session; see
        // CreateDefaultThumbnail). Never per-instance: Awake of every singleton generation
        // reuses the same pair, and the pair is released only on singleton teardown.
        static Texture2D defaultThumbnailTexture;
        static Sprite defaultThumbnailSprite;

        // PlayMode-only stand-in for the local player in the UI-only selector scene.
        // Cleared when the owning selector host is destroyed (see OnDestroy).
        static GameObject previewHost;

        public int CurrentCardIndex => currentCardIndex;
        public int CardCount => cardInstances.Count;

        IMeta3dAvatarCatalog Catalog
        {
            get
            {
                runtimeCatalog = ValidateCatalog(runtimeCatalog);
                catalogProvider = ValidateProvider(catalogProvider);

                if (runtimeCatalog != null)
                    return runtimeCatalog;

                if (catalogProvider != null)
                {
                    if (catalogProvider is IMeta3dAvatarCatalog providerCatalog)
                        return providerCatalog;

                    if (!catalogProviderTypeErrorLogged)
                    {
                        catalogProviderTypeErrorLogged = true;
                        Debug.LogError("[MetaAvatarSelectorUI] catalogProvider '" + catalogProvider.name +
                                       "' does not implement IMeta3dAvatarCatalog. Assign a Meta3dAvatarCatalog component.");
                    }
                    return null;
                }

                // Convenience resolution of the existing production provider. This is only a
                // fallback: an explicitly assigned provider always wins, and wiring errors are
                // reported instead of being hidden.
                var found = UnityEngine.Object.FindFirstObjectByType<Meta3dAvatarCatalog>(FindObjectsInactive.Include);
                if (found != null)
                {
                    catalogProvider = found;
                    return found;
                }

                return null;
            }
        }

        static bool IsDestroyedCatalog(IMeta3dAvatarCatalog catalog)
        {
            return catalog is UnityEngine.Object unityObject && !unityObject;
        }

        static IMeta3dAvatarCatalog ValidateCatalog(IMeta3dAvatarCatalog catalog)
        {
            return catalog != null && IsDestroyedCatalog(catalog) ? null : catalog;
        }

        static MonoBehaviour ValidateProvider(MonoBehaviour provider)
        {
            if (ReferenceEquals(provider, null)) return null;
            if (provider == null) return null;
            return provider;
        }

        void Awake()
        {
            if (Instance != null && Instance != this)
            {
                // Issue #23 duplicate guard: a second selector host is a scene-setup
                // mistake. Destroy the newcomer so exactly one selector (and therefore
                // one runtime panel, one catalog request, one button subscription)
                // can ever be active.
                Debug.LogWarning("[MetaAvatarSelectorUI] Duplicate selector host '" + name +
                                 "' destroyed; the live instance is '" + Instance.name + "'.");
                DestroyRuntimeObject(gameObject);
                return;
            }

            Instance = this;

            // The selector is scene-scoped UI owned by the scene that places it.
            // It intentionally is NOT moved to DontDestroyOnLoad: doing so retained a
            // stale selector (and stale scene references) across scene loads, while the
            // freshly loaded scene kept instantiating its own panel. The launcher and
            // the selector always live in the same scene, so scene-scoped lifetime is
            // both sufficient and the only way to guarantee one active panel.
            if (defaultThumbnail == null)
            {
                // Unity 6 removed the builtin extra "UI/Skin/UISprite.psd"; use the shared
                // runtime-generated sprite instead (see CreateDefaultThumbnail).
                defaultThumbnail = CreateDefaultThumbnail();
                if (defaultThumbnail == null)
                    Debug.LogWarning("[MetaAvatarSelectorUI] No default thumbnail sprite available; placeholders stay empty until real thumbnails load.");
            }
        }

        void OnDestroy()
        {
            CancelAllOperations();
            StopCarouselMovement();
            RemoveScrollDragListeners();
            // Cards are destroyed first so nothing renders the shared sprite after release.
            ClearCards();
            ReleaseThumbnailCache();
            // Release the shared runtime sprite only when the REAL singleton goes down.
            // The duplicate-instance path in Awake destroys the new gameObject without ever
            // claiming Instance, so its OnDestroy must not tear down shared resources that
            // the surviving instance still renders.
            if (Instance == this)
            {
                Instance = null;

                // The panel is instantiated as a scene root (not a child of this host),
                // so it must be destroyed explicitly when the selector host goes away.
                if (instance != null)
                {
                    DestroyRuntimeObject(instance);
                    instance = null;
                }
                grid = null;
                carouselViewport = null;
                scrollRect = null;
                avatarCardsContainer = null;

                // The preview host is created by this selector for the UI-only scene.
                // Do not leave it behind when the selector host is destroyed.
                if (previewHost != null)
                {
                    DestroyRuntimeObject(previewHost);
                    previewHost = null;
                }

                ReleaseDefaultThumbnail();
            }
        }

        ///* Fallback placeholder sprite for card thumbnails and the detail image.
        ///*
        ///* Unity 6 removed the builtin extra resource "UI/Skin/UISprite.psd"
        ///* (Resources.GetBuiltinResource<Sprite> threw "Failed to find UI/Skin/UISprite.psd"),
        ///* so the fallback is a runtime-generated sprite instead:
        ///*   - ONE Texture2D + ONE Sprite per session, shared by every card, preview and
        ///*     detail placeholder (no duplicates; opened/closed repeatedly reuses the pair),
        ///*   - white with anti-aliased rounded corners and a 9-slice border, so it also
        ///*     works as a Background sprite for plain UI elements,
        ///*   - released only when the singleton host is destroyed (see OnDestroy),
        ///*   - a serialized defaultThumbnail (Inspector) always wins and skips this path,
        ///*   - on any failure the error is logged and null is returned; callers only assign
        ///*     the sprite to Images, so null renders empty instead of throwing.
        static Sprite CreateDefaultThumbnail()
        {
            // Unity's overloaded null comparison also treats a DESTROYED sprite as null,
            // so a stale reference after teardown is safely rebuilt here.
            if (defaultThumbnailSprite != null) return defaultThumbnailSprite;

            const int size = 64;
            const int corner = 10;
            Texture2D texture = null;
            try
            {
                texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = "MetaAvatarSelectorDefaultThumbnail",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
#if UNITY_EDITOR
                texture.alphaIsTransparency = true;
#endif

                Color32[] pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        // Distance to the nearest edge; inside the corner box the pixel is
                        // tested against a disc centered at (corner, corner) with a 1-pixel
                        // anti-aliasing band, giving fully opaque interiors and smooth
                        // rounded corners.
                        int dx = Mathf.Min(x, size - 1 - x);
                        int dy = Mathf.Min(y, size - 1 - y);
                        byte alpha = 255;
                        if (dx < corner && dy < corner)
                        {
                            float ox = corner - dx;
                            float oy = corner - dy;
                            float coverage = Mathf.Clamp01(corner - Mathf.Sqrt(ox * ox + oy * oy));
                            alpha = (byte)(coverage * 255f + 0.5f);
                        }
                        pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                    }
                }

                texture.SetPixels32(pixels);
                // noMipmap + makeNoLongerReadable: GPU-only data, cannot leak via GetPixels,
                // smallest possible footprint for a placeholder.
                texture.Apply(false, true);

                Sprite sprite = Sprite.Create(
                    texture,
                    new Rect(0f, 0f, size, size),
                    new Vector2(0.5f, 0.5f),
                    100f,
                    0u,
                    SpriteMeshType.FullRect,
                    new Vector4(corner, corner, corner, corner));
                if (sprite == null)
                {
                    DestroyRuntimeObject(texture);
                    texture = null;
                    Debug.LogError("[MetaAvatarSelectorUI] Sprite.Create returned null for the default thumbnail sprite.");
                    return null;
                }

                sprite.name = "MetaAvatarSelectorDefaultThumbnail";
                defaultThumbnailTexture = texture;
                texture = null; // ownership moved to the static fields
                defaultThumbnailSprite = sprite;
                return sprite;
            }
            catch (Exception ex)
            {
                if (texture != null)
                {
                    DestroyRuntimeObject(texture);
                    texture = null;
                }
                Debug.LogError("[MetaAvatarSelectorUI] Creating the default thumbnail sprite failed: " + ex.Message);
                return null;
            }
        }

        ///* Releases the shared fallback sprite + texture; called only from the singleton
        ///* teardown path in OnDestroy (Instance == this), never from duplicate instances.
        static void ReleaseDefaultThumbnail()
        {

            if (defaultThumbnailSprite != null)
            {
                DestroyRuntimeObject(defaultThumbnailSprite);
                defaultThumbnailSprite = null;
            }
            if (defaultThumbnailTexture != null)
            {
                DestroyRuntimeObject(defaultThumbnailTexture);
                defaultThumbnailTexture = null;
            }
        }

        public async Task ShowAsync(IMeta3dAvatarCatalog catalog = null, bool closeOnConfirm = true)
        {
            int myGeneration = ++showGeneration;
            CancelAllOperations();
            isBusy = false;
            isPreparingApply = false;
            isApplying = false;
            isTransitioningAfterApply = false;
            SyncCarouselDragListeners();
            EnsureEventSystem();

            EnsureInstance();
            if (instance == null) return;

            // EditMode does not deliver Awake for non-ExecuteInEditMode components, and the
            // launcher may also be exercised on a host added at runtime. The instance that
            // is actually showing must own the singleton for scene-facing selector actions.
            if (Instance == null)
                Instance = this;

            if (catalog != null && !IsDestroyedCatalog(catalog))
                runtimeCatalog = catalog;

            GameObject localPlayer = ResolveLocalOrPreviewPlayer();
            applier = FindApplier(localPlayer);
            autoCloseOnConfirm = closeOnConfirm;

            instance.SetActive(true);
            VisibilityChanged?.Invoke(true);
            selectedId = !string.IsNullOrEmpty(applier?.CurrentAvatarId)
                ? applier.CurrentAvatarId
                : Application.isPlaying ? MetaAvatarApplier.GetPersistedAvatarId() : null;
            selectedProduct = null;
            selectedProductDetails = null;

            await RefreshAsync();
            if (myGeneration != showGeneration) return;
            localPlayer = ResolveLocalOrPreviewPlayer();
            applier = FindApplier(localPlayer);
            RenderList();

            if (!string.IsNullOrWhiteSpace(selectedTestAvatarId))
                SelectTestAvatar(selectedTestAvatarId);
            UpdatePreview();
            UpdateSelectButton();

            if (localPlayer == null)
                SetStatus("No local player is available in this scene. Choose cannot apply an avatar here.");
            else if (applier == null)
                SetStatus("MetaAvatarApplier is missing from the local player. Choose cannot apply an avatar.");
            else if (!allowLocalOnlyApply && !IsPreviewHost(localPlayer) && FindNetSync(localPlayer) == null)
                SetStatus("MetaAvatarNetSync is missing on the local player. Choose cannot apply an avatar.");
            else if (IsPreviewHost(localPlayer))
                SetStatus(PreviewModeStatus);
            else
                SetStatus(string.Empty);
        }

        void EnsureEventSystem()
        {
            if (EventSystem.current != null)
            {
                // The project uses the new Input System; without an InputSystemUIInputModule
                // on the EventSystem, UI (and Button) clicks are not delivered.
                if (EventSystem.current.gameObject.GetComponent<InputSystemUIInputModule>() == null)
                    EventSystem.current.gameObject.AddComponent<InputSystemUIInputModule>();
                return;
            }

            GameObject go = new GameObject("EventSystem");
            go.AddComponent<EventSystem>();
            go.AddComponent<InputSystemUIInputModule>();
        }

        public void Hide()
        {
            if (instance == null) return;
            ++showGeneration;
            ++detailRequestGeneration;
            ++applyOperationGeneration;
            isRefreshingCatalog = false;
            CancelAllOperations();
            isBusy = false;
            isPreparingApply = false;
            isApplying = false;
            isTransitioningAfterApply = false;
            // Release any carousel lock before the panel is hidden so reopening the
            // selector (which reuses this instance without re-running ConfigureCarousel)
            // starts with an unlocked ScrollRect and drag listeners restored.
            SyncCarouselDragListeners();
            HideDetails();
            instance.SetActive(false);
            VisibilityChanged?.Invoke(false);
            ClearCards();
            SetState(SelectorState.Selected);
            SetStatus(string.Empty);
            if (progressBar != null)
            {
                progressBar.value = 0f;
                progressBar.gameObject.SetActive(false);
            }
            if (previewThumb != null) previewThumb.sprite = defaultThumbnail;
            ResetProfileIcon();
            if (previewName != null) previewName.text = string.Empty;
            if (previewBadge != null) previewBadge.gameObject.SetActive(false);
            selectedProductDetails = null;
            ReleaseDetailOwnedSprite();
            if (detailImage != null) detailImage.sprite = null;
            UpdateSelectButton();
        }

        public void Configure(GameObject selectorPrefab, MonoBehaviour provider)
        {
            // Launcher-provided prefab only fills an unset slot for the current platform; the
            // prefab wired on the scene selector stays authoritative.
            if (selectorPrefab != null)
            {
                if (AvatarSelectTextureTheme.IsMobileTextureSet)
                {
                    if (mobileSelectorPrefab == null) mobileSelectorPrefab = selectorPrefab;
                }
                else if (desktopSelectorPrefab == null)
                {
                    desktopSelectorPrefab = selectorPrefab;
                }
            }
            if (provider != null) catalogProvider = provider;

            GameObject selectedPrefab = ResolvePlatformPrefab();
            bool prefabChanged = selectedPrefab != null && instance != null &&
                                 !ReferenceEquals(selectedPrefab, instantiatedPrefab);

            if (prefabChanged)
            {
                // A container resolved from the previous prefab instance is about to be
                // destroyed with it. A developer-assigned external container is preserved.
                if (avatarCardsContainer != null && avatarCardsContainer.IsChildOf(instance.transform))
                    avatarCardsContainer = null;

                ClearButtonListeners();
                Hide();
                DestroyRuntimeObject(instance);
                instance = null;
                instantiatedPrefab = null;
                grid = null;
                carouselViewport = null;
                carouselLayout = null;
                carouselContentFitter = null;
                scrollRect = null;
            }

            if (instance != null && (grid == null || scrollRect == null))
            {
                BindChildren(instance.transform);
            }
        }

        void ClearButtonListeners()
        {
            if (selectButton != null) selectButton.onClick.RemoveListener(OnConfirm);
            if (cancelButton != null) cancelButton.onClick.RemoveListener(Hide);
            if (closeButton != null) closeButton.onClick.RemoveListener(Hide);
            if (backButton != null) backButton.onClick.RemoveListener(Hide);
            if (retryButton != null) retryButton.onClick.RemoveListener(OnRetry);
            if (previousButton != null) previousButton.onClick.RemoveListener(GoToPreviousAvatar);
            if (nextButton != null) nextButton.onClick.RemoveListener(GoToNextAvatar);
            if (detailSelectButton != null) detailSelectButton.onClick.RemoveListener(OnConfirm);
            if (detailBackButton != null) detailBackButton.onClick.RemoveListener(HideDetails);
            RemoveScrollDragListeners();
        }

        public void OpenSelector() => _ = ShowAsync();

        /// <summary>
        /// True when a catalog provider is wired on this instance (serialized provider, a
        /// still-valid runtime catalog, or a discoverable Meta3dAvatarCatalog). Lets
        /// <see cref="MetaAvatarSelectorLauncher"/> skip its "no catalog provider" warning
        /// when the scene-placed UI is already wired via the Inspector (Issue #23).
        /// </summary>
        public bool HasCatalog => Catalog != null;

        GameObject ResolvePlatformPrefab()
        {
            return AvatarSelectTextureTheme.SelectSelectorPrefab(desktopSelectorPrefab, mobileSelectorPrefab);
        }

        void EnsureInstance()
        {
            if (instance != null) return;

            GameObject prefab = ResolvePlatformPrefab();
            if (prefab == null)
            {
                Debug.LogError("[MetaAvatarSelectorUI] No selector prefab is assigned for this platform. " +
                               (AvatarSelectTextureTheme.IsMobileTextureSet
                                   ? "Assign Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab in the Inspector."
                                   : "Assign Assets/Prefab/UI/Avatar/AvatarSelector_Desktop.prefab in the Inspector."));
                return;
            }

            instantiatedPrefab = prefab;
            instance = Instantiate(prefab);
            // Keep the prefab's own identity (AvatarSelector_Mobile / AvatarSelector_Desktop).
            instance.name = prefab.name;
            // Issue #23: the panel starts DISABLED. ShowAsync activates it explicitly, so the
            // selector never flashes on screen before that call and no other code path can
            // surface a half-initialized panel.
            instance.SetActive(false);
            BindChildren(instance.transform);
        }

        void BindChildren(Transform root)
        {
            grid = Find<RectTransform>(root, "Grid");
            scrollRect = Find<ScrollRect>(root, "ScrollRect");
            statusText = Find<RTLTextMeshPro>(root, "StatusText");
            selectButton = FindButtonInActiveBranch(root, "SelectButton");
            cancelButton = Find<Button>(root, "CancelButton");
            closeButton = Find<Button>(root, "CloseButton");
            BindProfileIcon();
            backButton = Find<Button>(root, "BackButton");
            retryButton = Find<Button>(root, "RetryButton");
            previousButton = Find<Button>(root, "PreviousButton");
            nextButton = Find<Button>(root, "NextButton");
            overLoading = FindGameObject(root, "OverlayLoading");
            overLoadingText = Find<RTLTextMeshPro>(overLoading != null ? overLoading.transform : root, "TitleText");
            overEmpty = FindGameObject(root, "OverlayEmpty");
            overError = FindGameObject(root, "OverlayError");
            overSuccess = FindGameObject(root, "OverlaySuccess");
            detailsPanel = FindGameObject(root, "OverlayDetails");
            overErrorMsg = Find<RTLTextMeshPro>(overError != null ? overError.transform : root, "MessageText");
            overEmptyMsg = Find<RTLTextMeshPro>(overEmpty != null ? overEmpty.transform : root, "MessageText");
            overSuccessMsg = Find<RTLTextMeshPro>(overSuccess != null ? overSuccess.transform : root, "MessageText");
            previewThumb = Find<Image>(root, "PreviewThumb");
            previewName = Find<RTLTextMeshPro>(root, "PreviewName");
            previewBadge = Find<TMP_Text>(root, "PreviewBadge");
            progressBar = Find<Slider>(root, "DownloadProgress");
            BindCarouselProgressVisuals();
            detailImage = Find<Image>(root, "DetailImage");
            detailName = Find<RTLTextMeshPro>(root, "DetailName");
            detailId = Find<TMP_Text>(root, "DetailId");
            detailDescription = Find<RTLTextMeshPro>(root, "DetailDescription");
            detailVersion = Find<TMP_Text>(root, "DetailVersion");
            detailDownloadInfo = Find<TMP_Text>(root, "DetailDownloadInfo");
            detailSelectButton = Find<Button>(root, "DetailSelectButton");
            detailBackButton = Find<Button>(root, "DetailBackButton");

            grid = ResolveCardContainer(root, scrollRect);

            // Card fonts are derived from the baked selector texts: the Persian texts carry the
            // Digi Lalezar Plus SDF font, the Latin/ID texts carry LiberationSans SDF.
            rtlCardFont = statusText != null ? statusText.font : null;
            latinCardFont = previewBadge != null ? previewBadge.font : null;

            // Bake RTL shaping once per open: the prefab stores the raw Persian strings, and
            // UpdateText() shapes/reorders them (idempotent; required for the static labels
            // which no runtime code reassigns).
            foreach (RTLTextMeshPro rtlText in root.GetComponentsInChildren<RTLTextMeshPro>(true))
                rtlText.UpdateText();

            var missing = new List<string>();
            if (grid == null) missing.Add("Avatar Cards Container (Grid)");
            if (scrollRect == null) missing.Add("ScrollRect");
            if (statusText == null) missing.Add("StatusText");
            if (selectButton == null) missing.Add("SelectButton");
            if (cancelButton == null) missing.Add("CancelButton");
            // CloseButton/BackButton are optional: some selector variants close through
            // CancelButton or the system back gesture. Their listeners are null-safe.
            if (missing.Count > 0)
                Debug.LogError($"[MetaAvatarSelectorUI] Prefab is incomplete. Missing required references: {string.Join(", ", missing)}");

            if (avatarCardPrefab == null)
            {
                Debug.LogError("[MetaAvatarSelectorUI] Avatar Card Prefab is not assigned. " +
                               "Assign Assets/Prefab/UI/Avatar/AvatarCard.prefab (Tools ▸ Meta Avatar ▸ Create Avatar Card Prefab). " +
                               "No avatar cards can be rendered until this reference is set.");
            }

            ClearButtonListeners();
            ConfigureCarousel();
            selectButton?.onClick.AddListener(OnConfirm);
            cancelButton?.onClick.AddListener(Hide);
            closeButton?.onClick.AddListener(Hide);
            backButton?.onClick.AddListener(Hide);
            retryButton?.onClick.AddListener(OnRetry);
            previousButton?.onClick.AddListener(GoToPreviousAvatar);
            nextButton?.onClick.AddListener(GoToNextAvatar);
            detailSelectButton?.onClick.AddListener(OnConfirm);
            detailBackButton?.onClick.AddListener(HideDetails);
            ResetProfileIcon();
            RefreshBottomProgress();
            UpdateNavigationButtons();
        }

        void LateUpdate()
        {
            AnimateBottomProgress();
            if (instance != null && instance.activeSelf && applier == null &&
                Time.unscaledTime >= nextLocalPlayerLookupTime)
            {
                nextLocalPlayerLookupTime = Time.unscaledTime + 0.5f;
                GameObject player = ResolveLocalOrPreviewPlayer();
                MetaAvatarApplier foundApplier = FindApplier(player);
                if (foundApplier != null)
                {
                    applier = foundApplier;
                    UpdatePreview();
                    UpdateSelectButton();
                    SetStatus(IsPreviewHost(player)
                        ? PreviewModeStatus
                        : !allowLocalOnlyApply && FindNetSync(player) == null
                            ? "MetaAvatarNetSync is missing on the local player. Choose cannot apply an avatar."
                            : string.Empty);
                }
            }

            if (carouselViewport == null || grid == null || isSettingUpCarousel) return;
            if ((carouselViewport.rect.size - lastViewportSize).sqrMagnitude > 0.25f)
                UpdateCarouselLayout();
        }

        RectTransform ResolveCardContainer(Transform root, ScrollRect scroll)
        {
            RectTransform container = avatarCardsContainer as RectTransform;

            if (container == null)
                container = Find<RectTransform>(root, "Grid");

            if (container == null && scroll != null)
                container = scroll.content;

            if (container != null && avatarCardsContainer == null)
                avatarCardsContainer = container;

            return container;
        }

        void OnRetry()
        {
            _ = ShowAsync();
        }

        void ConfigureCarousel()
        {
            if (isSettingUpCarousel) return;
            isSettingUpCarousel = true;

            if (grid == null)
                grid = ResolveCardContainer(instance != null ? instance.transform : null, scrollRect);

            carouselViewport = scrollRect != null
                ? Find<RectTransform>(scrollRect.transform, "Viewport")
                : null;

            if (scrollRect != null)
            {
                scrollRect.horizontal = !IsCarouselLocked();
                scrollRect.vertical = false;
                scrollRect.movementType = ScrollRect.MovementType.Clamped;
                scrollRect.inertia = true;
                scrollRect.decelerationRate = 0.12f;
                scrollRect.scrollSensitivity = 40f;
                if (carouselViewport != null)
                    scrollRect.viewport = carouselViewport;
            }

            if (carouselViewport != null)
            {
                if (carouselViewport.GetComponent<RectMask2D>() == null)
                    carouselViewport.gameObject.AddComponent<RectMask2D>();
                Mask legacyMask = carouselViewport.GetComponent<Mask>();
                if (legacyMask != null) UnityEngine.Object.DestroyImmediate(legacyMask);
            }

            if (grid != null)
            {
                if (carouselViewport != null && grid.parent != carouselViewport)
                    grid.SetParent(carouselViewport, false);

                if (scrollRect != null)
                {
                    scrollRect.content = grid;
                    if (carouselViewport != null) scrollRect.viewport = carouselViewport;
                }

                foreach (LayoutGroup oldLayout in grid.GetComponents<LayoutGroup>())
                {
                    if (oldLayout != null && !(oldLayout is HorizontalLayoutGroup))
                        UnityEngine.Object.DestroyImmediate(oldLayout);
                }

                carouselLayout = grid.GetComponent<HorizontalLayoutGroup>();
                if (carouselLayout == null) carouselLayout = grid.gameObject.AddComponent<HorizontalLayoutGroup>();
                carouselLayout.childAlignment = TextAnchor.MiddleCenter;
                carouselLayout.childControlWidth = true;
                carouselLayout.childControlHeight = true;
                carouselLayout.childForceExpandWidth = false;
                carouselLayout.childForceExpandHeight = false;
                carouselLayout.childScaleWidth = false;
                carouselLayout.childScaleHeight = false;

                carouselContentFitter = grid.GetComponent<ContentSizeFitter>();
                if (carouselContentFitter == null) carouselContentFitter = grid.gameObject.AddComponent<ContentSizeFitter>();
                carouselContentFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
                carouselContentFitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

                grid.anchorMin = new Vector2(0f, 0.5f);
                grid.anchorMax = new Vector2(0f, 0.5f);
                grid.pivot = new Vector2(0f, 0.5f);
                grid.anchoredPosition = Vector2.zero;
                UpdateCarouselLayout();
            }

            SyncCarouselDragListeners();
            isSettingUpCarousel = false;
            UpdateNavigationButtons();
        }

        void UpdateCarouselLayout()
        {
            if (grid == null || carouselLayout == null || carouselViewport == null) return;

            Vector2 viewportSize = carouselViewport.rect.size;
            if (viewportSize.x <= 1f || viewportSize.y <= 1f) return;

            float availableWidth = Mathf.Max(1f, viewportSize.x - 2f * sidePadding);
            float maxCardWidth = showAdjacentCards ? viewportSize.x * 0.62f : availableWidth;
            float width = Mathf.Max(1f, Mathf.Min(cardWidth, Mathf.Min(availableWidth, maxCardWidth)));
            float height = Mathf.Max(1f, Mathf.Min(cardHeight, viewportSize.y - 2f * sidePadding));
            int horizontalPadding = Mathf.RoundToInt(Mathf.Max(sidePadding, (viewportSize.x - width) * 0.5f));

            carouselLayout.padding = new RectOffset(horizontalPadding, horizontalPadding, 0, 0);
            carouselLayout.spacing = showAdjacentCards
                ? Mathf.Max(0f, horizontalSpacing)
                : Mathf.Max(horizontalSpacing, (viewportSize.x - width) * 0.5f);
            grid.sizeDelta = new Vector2(grid.sizeDelta.x, viewportSize.y);

            foreach (AvatarCardUI card in cardInstances)
            {
                if (card == null) continue;
                LayoutElement element = card.GetComponent<LayoutElement>();
                if (element == null) element = card.gameObject.AddComponent<LayoutElement>();
                element.minWidth = width;
                element.preferredWidth = width;
                element.flexibleWidth = 0f;
                element.minHeight = height;
                element.preferredHeight = height;
                element.flexibleHeight = 0f;
            }

            lastViewportSize = viewportSize;
            LayoutRebuilder.ForceRebuildLayoutImmediate(grid);
            UpdateCarouselPosition();
        }

        public void GoToNextAvatar()
        {
            if (IsCarouselLocked()) return;
            GoToAvatar(currentCardIndex + 1);
        }

        public void GoToPreviousAvatar()
        {
            if (IsCarouselLocked()) return;
            GoToAvatar(currentCardIndex - 1);
        }

        public void GoToAvatar(int index)
        {
            if (IsCarouselLocked()) return;
            if (cardInstances.Count == 0)
            {
                currentCardIndex = -1;
                selectedId = null;
                selectedProduct = null;
                selectedProductDetails = null;
                UpdateNavigationButtons();
                StopCarouselMovement();
                if (grid != null) grid.anchoredPosition = Vector2.zero;
                RefreshBottomProgress();
                UpdateSelectButton();
                return;
            }

            currentCardIndex = Mathf.Clamp(index, 0, cardInstances.Count - 1);
            UpdateNavigationButtons();
            SynchronizeSelectionToFocusedCard(cardInstances[currentCardIndex]);
            UpdateFocusedCardVisuals();
            UpdateCarouselPosition();
            RefreshBottomProgress();
        }

        bool IsCarouselLocked()
        {
            return isPreparingApply || isApplying || isTransitioningAfterApply;
        }

        public void UpdateNavigationButtons()
        {
            // During the Choose (download/apply) pipeline the prev/next buttons are
            // disabled: the card row is not interactive while an avatar is being
            // prepared or applied.
            bool carouselLocked = IsCarouselLocked();
            bool hasPrevious = !carouselLocked && currentCardIndex > 0 && cardInstances.Count > 0;
            bool hasNext = !carouselLocked && currentCardIndex >= 0 && currentCardIndex < cardInstances.Count - 1;
            if (previousButton != null) previousButton.interactable = hasPrevious;
            if (nextButton != null) nextButton.interactable = hasNext;
        }

        void UpdateFocusedCardVisuals()
        {
            for (int i = 0; i < cardInstances.Count; i++)
            {
                AvatarCardUI card = cardInstances[i];
                if (card != null)
                    card.SetFocused(i == currentCardIndex, focusedCardScale, adjacentCardScale);
            }
        }

        public void UpdateCarouselPosition()
        {
            if (grid == null || carouselViewport == null) return;

            // Lazy triggers: load thumbnails only for the focused card and its visible
            // neighbours, and request the next catalog page near the loaded end.
            EnsureVisibleCardThumbnails();
            RequestNextCatalogPageIfNeeded();

            LayoutRebuilder.ForceRebuildLayoutImmediate(grid);
            float targetX = 0f;
            if (currentCardIndex >= 0 && currentCardIndex < cardInstances.Count)
            {
                RectTransform cardRect = cardInstances[currentCardIndex] != null
                    ? cardInstances[currentCardIndex].transform as RectTransform
                    : null;
                if (cardRect != null)
                {
                    float cardCenter = cardRect.localPosition.x +
                                       (0.5f - cardRect.pivot.x) * cardRect.rect.width;
                    targetX = carouselViewport.rect.width * 0.5f - cardCenter;
                    targetX = Mathf.Clamp(targetX,
                        Mathf.Min(0f, carouselViewport.rect.width - grid.rect.width), 0f);
                }
            }

            StopCarouselMovement();
            if (scrollRect != null) scrollRect.StopMovement();
            float duration = Mathf.Max(0f, carouselAnimationDuration);
            if (!Application.isPlaying || duration <= 0f)
            {
                grid.anchoredPosition = new Vector2(targetX, grid.anchoredPosition.y);
                return;
            }

            carouselMovement = StartCoroutine(AnimateCarouselPosition(targetX, duration));
        }

        IEnumerator AnimateCarouselPosition(float targetX, float duration)
        {
            Vector2 start = grid.anchoredPosition;
            float elapsed = 0f;
            while (elapsed < duration && grid != null)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float eased = carouselEasing != null ? carouselEasing.Evaluate(t) : t;
                grid.anchoredPosition = new Vector2(Mathf.LerpUnclamped(start.x, targetX, eased), start.y);
                yield return null;
            }

            if (grid != null)
                grid.anchoredPosition = new Vector2(targetX, grid.anchoredPosition.y);
            carouselMovement = null;
        }

        void StopCarouselMovement()
        {
            if (carouselMovement == null) return;
            StopCoroutine(carouselMovement);
            carouselMovement = null;
        }

        void SetupScrollDragListeners()
        {
            if (scrollRect == null) return;
            RemoveScrollDragListeners();
            scrollDragTrigger = scrollRect.GetComponent<EventTrigger>();
            if (scrollDragTrigger == null) scrollDragTrigger = scrollRect.gameObject.AddComponent<EventTrigger>();
            if (scrollDragTrigger.triggers == null) scrollDragTrigger.triggers = new List<EventTrigger.Entry>();

            beginDragEntry = new EventTrigger.Entry { eventID = EventTriggerType.BeginDrag };
            beginDragEntry.callback.AddListener(_ => OnCarouselBeginDrag());
            endDragEntry = new EventTrigger.Entry { eventID = EventTriggerType.EndDrag };
            endDragEntry.callback.AddListener(_ => OnCarouselEndDrag());
            scrollDragTrigger.triggers.Add(beginDragEntry);
            scrollDragTrigger.triggers.Add(endDragEntry);
        }

        void RemoveScrollDragListeners()
        {
            if (scrollDragTrigger != null && scrollDragTrigger.triggers != null)
            {
                if (beginDragEntry != null) scrollDragTrigger.triggers.Remove(beginDragEntry);
                if (endDragEntry != null) scrollDragTrigger.triggers.Remove(endDragEntry);
            }
            beginDragEntry = null;
            endDragEntry = null;
            scrollDragTrigger = null;
        }

        void OnCarouselBeginDrag()
        {
            StopCarouselMovement();
            if (scrollRect != null) scrollRect.StopMovement();
        }

        void OnCarouselEndDrag()
        {
            if (IsCarouselLocked()) return;
            if (cardInstances.Count == 0 || grid == null || carouselViewport == null) return;

            float nearestDistance = float.MaxValue;
            int nearestIndex = 0;
            float viewportCenter = carouselViewport.rect.width * 0.5f;
            for (int i = 0; i < cardInstances.Count; i++)
            {
                if (cardInstances[i] == null) continue;
                RectTransform card = cardInstances[i].transform as RectTransform;
                if (card == null) continue;
                float center = grid.anchoredPosition.x + card.localPosition.x +
                               (0.5f - card.pivot.x) * card.rect.width;
                float distance = Mathf.Abs(center - viewportCenter);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearestIndex = i;
                }
            }
            GoToAvatar(nearestIndex);
        }

        async Task RefreshAsync()
        {
            CancelRefreshOperation();
            CancelCatalogPageOperation();
            activeCts = new CancellationTokenSource();
            CancellationToken token = activeCts.Token;
            CancellationTokenSource myCts = activeCts;
            int generation = showGeneration;
            products.Clear();
            loadedCatalogPage = 0;
            lastCatalogPage = 1;
            hasMoreCatalogPages = false;
            isRefreshingCatalog = true;
            SetState(SelectorState.Loading);
            SetStatus(string.Empty);

            var catalog = Catalog;
            isBusy = true;
            // The catalog owns the category (Meta3dAvatarCatalog.CategorySlug, set in the
            // Inspector before Play) and logs the resolved value once per request cycle.
            try
            {
                if (AvatarApiDevMode.IsEnabled)
                {
                    ProceedWithoutModels();
                    return;
                }

                if (catalog == null)
                {
                    selectedId = LocalSkinId;
                    SetState(SelectorState.Error, "Avatar catalog is not configured. The local Skin remains available.");
                    return;
                }

                IMeta3dAvatarPagedCatalog pagedCatalog = catalog as IMeta3dAvatarPagedCatalog;
                if (pagedCatalog != null)
                {
                    // Lazy catalog: only the first page is requested on open; later pages are
                    // fetched on demand when the carousel approaches the end of the loaded cards.
                    ApiResult<AvatarCatalogPage> pageResult = await pagedCatalog.GetAvatarProductsPageAsync(1, token);
                    if (token.IsCancellationRequested) return;
                    if (generation != showGeneration) return;
                    if (!pageResult.Success)
                    {
                        if (AvatarApiDevMode.IsEnabled)
                        {
                            ProceedWithoutModels();
                            return;
                        }
                        selectedId = LocalSkinId;
                        SetState(SelectorState.Error, pageResult.Message ?? "Could not load avatars. The local Skin remains available.");
                        return;
                    }

                    loadedCatalogPage = pageResult.Data != null && pageResult.Data.CurrentPage > 0 ? pageResult.Data.CurrentPage : 1;
                    lastCatalogPage = pageResult.Data != null && pageResult.Data.LastPage >= loadedCatalogPage
                        ? pageResult.Data.LastPage
                        : loadedCatalogPage;
                    hasMoreCatalogPages = loadedCatalogPage < lastCatalogPage;
                    if (pageResult.Data != null)
                    {
                        AddUniqueProducts(pageResult.Data.Entries);
                    }
                }
                else
                {
                    ApiResult<List<AvatarCatalogEntry>> result = await catalog.GetAvatarProductsAsync(token);
                    if (token.IsCancellationRequested) return;
                    if (generation != showGeneration) return;
                    if (!result.Success)
                    {
                        if (AvatarApiDevMode.IsEnabled)
                        {
                            ProceedWithoutModels();
                            return;
                        }
                        selectedId = LocalSkinId;
                        SetState(SelectorState.Error, result.Message ?? "Could not load avatars. The local Skin remains available.");
                        return;
                    }

                    loadedCatalogPage = 1;
                    lastCatalogPage = 1;
                    hasMoreCatalogPages = false;
                    if (result.Data != null)
                    {
                        AddUniqueProducts(result.Data);
                    }
                }

                EnsureSelectionMatchesCatalog();

                if (products.Count == 0)
                {
                    Debug.LogWarning("[MetaAvatarSelectorUI] Avatar catalog returned 0 products | catalog=" +
                                     catalog.GetType().Name + " | includeLocalSkin=" + includeLocalSkin);
                    if (includeLocalSkin)
                        SetState(SelectorState.Selected, "No avatars were returned by the catalog. The local Skin is available.");
                    else
                        SetState(SelectorState.Empty);
                }
                else
                {
                    SetState(SelectorState.Selected);
                }
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested) return;
                SetStatus("Avatar list request cancelled.");
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                if (generation != showGeneration) return;
                if (AvatarApiDevMode.IsEnabled)
                {
                    ProceedWithoutModels();
                    return;
                }
                selectedId = LocalSkinId;
                SetState(SelectorState.Error, "Avatar list request failed: " + ex.Message);
            }
            finally
            {
                if (ReferenceEquals(activeCts, myCts))
                {
                    isRefreshingCatalog = false;
                    if (!token.IsCancellationRequested)
                    {
                        isBusy = false;
                        UpdateSelectButton();
                    }
                    activeCts = null;
                    RefreshBottomProgress();
                }
                myCts.Dispose();
            }
        }

        void ProceedWithoutModels()
        {
            Debug.Log(AvatarApiDevMode.SkipLogMessage);
            selectedId = LocalSkinId;
            if (includeLocalSkin)
                SetState(SelectorState.Selected, "Dev bypass active: avatar catalog skipped; using the default local skin.");
            else
                SetState(SelectorState.Empty);
        }

        void RenderList()
        {
            if (grid == null)
                grid = ResolveCardContainer(instance != null ? instance.transform : null, scrollRect);

            if (grid == null)
            {
                ClearCards();
                Debug.LogError("[MetaAvatarSelectorUI] Avatar Cards Container is not configured. " +
                               "Assign the ScrollRect content (normally the object named 'Grid') or keep the standard selector prefab hierarchy.");
                SetStatus("Avatar card container is missing. Check the selector prefab hierarchy.");
                UpdatePreview();
                UpdateSelectButton();
                return;
            }

            if (avatarCardPrefab == null)
            {
                ClearCards();
                Debug.LogError("[MetaAvatarSelectorUI] Cannot render avatars: Avatar Card Prefab is not assigned. " +
                               "Run Tools ▸ Meta Avatar ▸ Create Avatar Card Prefab and assign the generated prefab.");
                SetStatus("Avatar Card Prefab is missing. Cards cannot be displayed.");
                UpdatePreview();
                UpdateSelectButton();
                return;
            }

            // A real catalog refresh may retry previously failed thumbnails. Arrow navigation
            // never reaches RenderList, so it never clears cached images or retries anything.
            failedThumbnailUrls.Clear();

            // Keep the exact card slots and their loaded thumbnails when the refreshed catalog
            // matches the rendered one; only rebuild slots when the catalog actually changed.
            if (!TryReuseExistingCards())
            {
                ClearCards();
                if (includeLocalSkin)
                    CreateAvatarCard(null);

                for (int i = 0; i < products.Count; i++)
                    CreateAvatarCard(products[i]);
            }

            UpdateCarouselLayout();
            if (products.Count == 0 && includeLocalSkin)
                SelectCard(LocalSkinId);
            else
                SelectCard(selectedId);
            RefreshBottomProgress();
            EnsureVisibleCardThumbnails();
            RequestNextCatalogPageIfNeeded();
        }

        bool TryReuseExistingCards()
        {
            int desiredCount = (includeLocalSkin ? 1 : 0) + products.Count;
            if (desiredCount <= 0 || cardInstances.Count != desiredCount)
                return false;

            int index = 0;
            if (includeLocalSkin)
            {
                AvatarCardUI skinCard = cardInstances[index];
                if (skinCard == null ||
                    !string.Equals(skinCard.AvatarId, LocalSkinId, StringComparison.Ordinal))
                    return false;
                index++;
            }

            for (int i = 0; i < products.Count; i++, index++)
            {
                AvatarCatalogEntry product = products[i];
                AvatarCardUI card = cardInstances[index];
                AvatarCatalogEntry current = card != null ? card.Entry : null;
                if (product == null || card == null || current == null)
                    return false;
                if (!string.Equals(card.AvatarId, product.ProductId, StringComparison.Ordinal))
                    return false;
                if (!string.Equals(current.DisplayName ?? string.Empty, product.DisplayName ?? string.Empty, StringComparison.Ordinal) ||
                    !string.Equals(current.ThumbnailUri ?? string.Empty, product.ThumbnailUri ?? string.Empty, StringComparison.Ordinal))
                    return false;
            }

            // Same catalog snapshot: preserve every rendered card/thumbnail. Thumbnails are
            // requested lazily by EnsureVisibleCardThumbnails() for visible/selected cards only.
            return true;
        }

        void EnsureCardThumbnail(AvatarCardUI card, AvatarCatalogEntry entry)
        {
            if (card == null || entry == null) return;
            string url = Model3dStorageUrlResolver.Resolve(entry.ThumbnailUri);
            if (string.IsNullOrWhiteSpace(url)) return;

            if (thumbnailCacheByUrl.TryGetValue(url, out Sprite cachedSprite))
            {
                if (cachedSprite != null)
                {
                    card.SetLoading(false);
                    card.SetThumbnail(cachedSprite, false);
                    UpdatePreviewThumbnailForCard(card);
                    return;
                }
                thumbnailCacheByUrl.Remove(url);
            }

            if (failedThumbnailUrls.Contains(url)) return;
            if (thumbnailCtsMap.ContainsKey(card)) return;
            // A non-placeholder sprite is not proof of a loaded product thumbnail: the
            // platform texture theme can put card art on this Image. Only sprites that
            // came from the thumbnail cache count as loaded.
            Sprite current = card.CurrentThumbnail;
            bool loadedFromCache = current != null && downloadedSprites.Contains(current);
            if (!loadedFromCache && !ReferenceEquals(current, defaultThumbnail))
                card.SetThumbnail(defaultThumbnail, false);
            if (loadedFromCache)
                return;

            var thumbCts = new CancellationTokenSource();
            thumbnailCtsMap[card] = thumbCts;
            card.SetLoading(true);
            _ = LoadThumbnailAsync(url, card, thumbCts, thumbnailGeneration);
            RefreshBottomProgress();
        }

        // Lazy thumbnail trigger: only the focused/selected card and its visible neighbours
        // request thumbnails; off-screen cards keep the placeholder until they become visible.
        void EnsureVisibleCardThumbnails()
        {
            if (cardInstances.Count == 0) return;
            int focus = currentCardIndex >= 0 && currentCardIndex < cardInstances.Count ? currentCardIndex : 0;
            int radius = showAdjacentCards ? LazyVisibleCardRadius : 0;
            for (int i = focus - radius; i <= focus + radius; i++)
            {
                if (i < 0 || i >= cardInstances.Count) continue;
                AvatarCardUI card = cardInstances[i];
                if (card == null) continue;
                EnsureCardThumbnail(card, card.Entry);
            }
        }

        // Lazy catalog trigger: fetch the next page only when the visible window approaches
        // the end of the cards loaded so far (never preload the whole catalog on open).
        void RequestNextCatalogPageIfNeeded()
        {
            if (!hasMoreCatalogPages || isLoadingCatalogPage) return;
            if (!(Catalog is IMeta3dAvatarPagedCatalog)) return;
            if (cardInstances.Count == 0) return;
            int focus = currentCardIndex >= 0 && currentCardIndex < cardInstances.Count ? currentCardIndex : 0;
            int lookAhead = (showAdjacentCards ? LazyVisibleCardRadius : 0) + NextPagePrefetchThreshold;
            if (focus + lookAhead < cardInstances.Count - 1) return;
            _ = LoadNextCatalogPageAsync();
        }

        async Task LoadNextCatalogPageAsync()
        {
            if (isLoadingCatalogPage || !hasMoreCatalogPages) return;
            IMeta3dAvatarPagedCatalog pagedCatalog = Catalog as IMeta3dAvatarPagedCatalog;
            if (pagedCatalog == null) return;

            int generation = showGeneration;
            int nextPage = loadedCatalogPage + 1;
            if (nextPage > lastCatalogPage)
            {
                hasMoreCatalogPages = false;
                return;
            }

            CancelCatalogPageOperation();
            catalogPageCts = new CancellationTokenSource();
            CancellationTokenSource myCts = catalogPageCts;
            CancellationToken token = myCts.Token;
            isLoadingCatalogPage = true;
            try
            {
                ApiResult<AvatarCatalogPage> pageResult = await pagedCatalog.GetAvatarProductsPageAsync(nextPage, token);
                if (token.IsCancellationRequested) return;
                if (generation != showGeneration) return;
                if (!ReferenceEquals(catalogPageCts, myCts)) return;
                if (!pageResult.Success || pageResult.Data == null)
                {
                    Debug.LogWarning("[MetaAvatarSelectorUI] Lazy catalog page failed | page=" + nextPage +
                                     " | message=" + (pageResult.Message ?? "<none>"));
                    hasMoreCatalogPages = false;
                    return;
                }

                loadedCatalogPage = pageResult.Data.CurrentPage > 0 ? pageResult.Data.CurrentPage : nextPage;
                lastCatalogPage = pageResult.Data.LastPage >= loadedCatalogPage ? pageResult.Data.LastPage : loadedCatalogPage;
                hasMoreCatalogPages = loadedCatalogPage < lastCatalogPage;
                AppendCatalogEntries(pageResult.Data.Entries);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    Debug.LogWarning("[MetaAvatarSelectorUI] Lazy catalog page failed | page=" + nextPage + " | error=" + ex.Message);
                    hasMoreCatalogPages = false;
                }
            }
            finally
            {
                bool prefetchAgain = false;
                if (ReferenceEquals(catalogPageCts, myCts))
                {
                    catalogPageCts = null;
                    isLoadingCatalogPage = false;
                    prefetchAgain = !token.IsCancellationRequested && generation == showGeneration;
                }
                try { myCts.Cancel(); } catch (ObjectDisposedException) { }
                myCts.Dispose();
                if (prefetchAgain) RequestNextCatalogPageIfNeeded();
            }
        }

        int AddUniqueProducts(List<AvatarCatalogEntry> entries)
        {
            if (entries == null) return 0;
            int added = 0;
            foreach (AvatarCatalogEntry item in entries)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.ProductId)) continue;
                if (products.Exists(existing => string.Equals(existing.ProductId, item.ProductId, StringComparison.Ordinal))) continue;
                products.Add(item);
                added++;
            }
            return added;
        }

        int AppendCatalogEntries(List<AvatarCatalogEntry> entries)
        {
            if (entries == null || entries.Count == 0) return 0;
            int added = 0;
            foreach (AvatarCatalogEntry item in entries)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.ProductId)) continue;
                if (products.Exists(existing => string.Equals(existing.ProductId, item.ProductId, StringComparison.Ordinal))) continue;
                products.Add(item);
                if (avatarCardPrefab != null && grid != null)
                {
                    CreateAvatarCard(item);
                    added++;
                }
            }
            if (added > 0)
            {
                UpdateCarouselLayout();
                UpdateFocusedCardVisuals();
                UpdateNavigationButtons();
                RefreshBottomProgress();
                EnsureVisibleCardThumbnails();
            }
            return added;
        }

        void CreateAvatarCard(AvatarCatalogEntry entry)
        {
            if (avatarCardPrefab == null || grid == null) return;

            AvatarCatalogEntry safeEntry = entry;
            bool isLocalSkin = entry == null;
            if (isLocalSkin)
            {
                safeEntry = new AvatarCatalogEntry
                {
                    ProductId = LocalSkinId,
                    DisplayName = "اسکین محلی",
                    ThumbnailUri = null
                };
            }

            // avatarCardsContainer is resolved to the same Grid that ConfigureCarousel lays out;
            // fall back to the resolved layout target if the serialized field was left empty.
            if (avatarCardsContainer == null && grid != null)
                avatarCardsContainer = grid;
            if (avatarCardsContainer == null)
            {
                Debug.LogError("[MetaAvatarSelectorUI] Avatar Cards Container is not available.");
                return;
            }

            AvatarCardUI card = Instantiate(avatarCardPrefab, avatarCardsContainer, false);
            if (card == null)
            {
                Debug.LogError("[MetaAvatarSelectorUI] Instantiate(AvatarCard prefab) returned null.");
                return;
            }

            string id = safeEntry.ProductId;
            card.name = "AvatarCard_" + id;
            card.Bind(safeEntry, defaultThumbnail, OnAvatarCardSelected);
            if (isLocalSkin)
                card.SetIdDisplay("Local Skin");
            card.SetSelected(false);
            card.SetLoading(false);
            card.SetInteractable(!IsCarouselLocked());
            cardInstances.Add(card);
            // Thumbnail loading is deferred until the card is visible/selected
            // (EnsureVisibleCardThumbnails); the card shows its loading placeholder meanwhile.
        }

        async Task LoadThumbnailAsync(string url, AvatarCardUI card, CancellationTokenSource cts, int requestGeneration)
        {
            CancellationToken token = cts.Token;
            UnityWebRequest request = null;
            Texture2D createdTexture = null;
            Sprite createdSprite = null;
            bool permanentlyFailed = false;
            try
            {
                url = Model3dStorageUrlResolver.Resolve(url);
                if (card == null || string.IsNullOrWhiteSpace(url)) return;

                for (int attempt = 0; attempt <= MaxThumbnailRetries; attempt++)
                {
                    request = UnityWebRequestTexture.GetTexture(url);
                    request.timeout = ImageTimeoutSeconds;
                    request.SetRequestHeader("Accept", "image/*");
                    var operation = request.SendWebRequest();
                    while (!operation.isDone)
                    {
                        if (token.IsCancellationRequested)
                        {
                            request.Abort();
                            return;
                        }
                        await Task.Yield();
                    }

                    if (token.IsCancellationRequested) return;
                    // Card/token checks below decide whether the finished download is still valid.
                    if (card == null) return;

                    if (request.result == UnityWebRequest.Result.Success)
                        break;

                    long statusCode = request.responseCode;
                    bool retryable = request.result == UnityWebRequest.Result.ConnectionError ||
                                     statusCode == 408 ||
                                     statusCode == 429 ||
                                     statusCode >= 500;
                    Debug.LogWarning("[MetaAvatarSelectorUI] Thumbnail request failed for '" + card.AvatarId +
                                     "' (HTTP " + statusCode + ", attempt " + (attempt + 1) + "/" +
                                     (MaxThumbnailRetries + 1) + ", host=" + GetThumbnailHost(url) +
                                     "): " + request.error);

                    request.Dispose();
                    request = null;
                    if (!retryable || attempt == MaxThumbnailRetries)
                    {
                        permanentlyFailed = true;
                        return;
                    }

                    await Task.Delay(250 * (attempt + 1), token);
                }

                if (request == null || request.result != UnityWebRequest.Result.Success)
                {
                    permanentlyFailed = true;
                    return;
                }

                // Reject oversized payloads before decoding them into a texture.
                if (request.downloadedBytes > MaxImageBytes)
                {
                    Debug.LogWarning($"[MetaAvatarSelectorUI] Thumbnail for '{card.AvatarId}' is too large " +
                                     $"({request.downloadedBytes} bytes > {MaxImageBytes}); discarding.");
                    permanentlyFailed = true;
                    return;
                }

                createdTexture = DownloadHandlerTexture.GetContent(request);
                if (createdTexture == null)
                {
                    permanentlyFailed = true;
                    return;
                }

                if (createdTexture.width * createdTexture.height > MaxImagePixels)
                {
                    Debug.LogWarning($"[MetaAvatarSelectorUI] Thumbnail for '{card.AvatarId}' has too many pixels " +
                                     $"({createdTexture.width}x{createdTexture.height}); discarding.");
                    DestroyRuntimeObject(createdTexture);
                    createdTexture = null;
                    permanentlyFailed = true;
                    return;
                }

                if (token.IsCancellationRequested || card == null)
                {
                    DestroyRuntimeObject(createdTexture);
                    createdTexture = null;
                    return;
                }

                // Another card finished downloading the same URL while this request was in
                // flight: reuse the cached sprite instead of keeping a duplicate texture.
                if (thumbnailCacheByUrl.TryGetValue(url, out Sprite cachedSprite) && cachedSprite != null)
                {
                    DestroyRuntimeObject(createdTexture);
                    createdTexture = null;
                    failedThumbnailUrls.Remove(url);
                    card.SetThumbnail(cachedSprite, false);
                    UpdatePreviewThumbnailForCard(card);
                    return;
                }

                createdSprite = Sprite.Create(
                    createdTexture,
                    new Rect(0f, 0f, createdTexture.width, createdTexture.height),
                    new Vector2(0.5f, 0.5f),
                    100f,
                    0u,
                    SpriteMeshType.FullRect);
                if (createdSprite == null)
                {
                    DestroyRuntimeObject(createdTexture);
                    createdTexture = null;
                    permanentlyFailed = true;
                    return;
                }
                createdTexture = null;

                if (token.IsCancellationRequested || card == null)
                {
                    DestroySprite(createdSprite);
                    createdSprite = null;
                    return;
                }

                downloadedSprites.Add(createdSprite);
                thumbnailCacheByUrl[url] = createdSprite;
                failedThumbnailUrls.Remove(url);
                card.SetThumbnail(createdSprite, false);
                UpdatePreviewThumbnailForCard(card);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    permanentlyFailed = true;
                    Debug.LogWarning("[MetaAvatarSelectorUI] Thumbnail load error: " + ex.Message);
                }
            }
            finally
            {
                if (request != null) request.Dispose();

                if (createdTexture != null)
                    DestroyRuntimeObject(createdTexture);

                if (createdSprite != null && !downloadedSprites.Contains(createdSprite))
                    DestroySprite(createdSprite);

                if (permanentlyFailed && !token.IsCancellationRequested && card != null)
                    failedThumbnailUrls.Add(url);

                if (card != null)
                    card.SetLoading(false);

                if (card != null && thumbnailCtsMap.TryGetValue(card, out var existing) && existing == cts)
                    thumbnailCtsMap.Remove(card);

                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                cts.Dispose();
                RefreshBottomProgress();
            }
        }

        static string GetThumbnailHost(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ? uri.Host : "unknown";
        }

        void UpdatePreviewThumbnailForCard(AvatarCardUI card)
        {
            if (card == null) return;
            if (!string.Equals(selectedId, card.AvatarId, StringComparison.Ordinal)) return;

            if (previewThumb != null)
                previewThumb.sprite = card.CurrentThumbnail != null ? card.CurrentThumbnail : defaultThumbnail;

            if (detailImage != null && detailsPanel != null && detailsPanel.activeSelf &&
                detailOwnedSprite == null && imageDetailsCts == null)
                detailImage.sprite = card.CurrentThumbnail != null ? card.CurrentThumbnail : defaultThumbnail;

            UpdateProfileThumb();
        }

        void ClearCards()
        {
            ++thumbnailGeneration;
            StopCarouselMovement();
            currentCardIndex = -1;

            foreach (var kvp in thumbnailCtsMap)
            {
                try { kvp.Value.Cancel(); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
            thumbnailCtsMap.Clear();

            if (detailImage != null) detailImage.sprite = null;
            ReleaseDetailOwnedSprite();

            if (previewThumb != null) previewThumb.sprite = defaultThumbnail;

            foreach (AvatarCardUI card in cardInstances)
            {
                if (card == null) continue;
                card.gameObject.SetActive(false);
                DestroyRuntimeObject(card.gameObject);
            }
            cardInstances.Clear();
            UpdateNavigationButtons();
            if (grid != null) grid.anchoredPosition = Vector2.zero;

            // Downloaded thumbnails stay owned by the persistent cache (released in
            // OnDestroy) so a refresh reuses them instead of blanking the cards.
            ResetProfileIcon();
            RefreshBottomProgress();
        }

        void ReleaseThumbnailCache()
        {
            foreach (Sprite sprite in downloadedSprites)
                DestroySprite(sprite);
            downloadedSprites.Clear();
            thumbnailCacheByUrl.Clear();
            failedThumbnailUrls.Clear();
        }

        /// <summary>
        /// Keeps the initial/refreshed selection on a real catalog product whenever one is
        /// available. The synthetic local-Skin card has no thumbnail, so selecting it as the
        /// default produced the empty white center card reported at runtime.
        /// </summary>
        void EnsureSelectionMatchesCatalog()
        {
            AvatarCatalogEntry selected = products.Find(item =>
                !string.IsNullOrWhiteSpace(selectedId) &&
                string.Equals(item.ProductId, selectedId, StringComparison.Ordinal));
            if (selected != null && !string.IsNullOrWhiteSpace(selected.ThumbnailUri))
                return;

            AvatarCatalogEntry firstWithThumbnail = products.Find(item =>
                !string.IsNullOrWhiteSpace(item.ThumbnailUri));
            if (firstWithThumbnail != null)
                selectedId = firstWithThumbnail.ProductId;
            else if (selected == null)
                selectedId = products.Count > 0 ? products[0].ProductId : LocalSkinId;
        }

        void SelectCard(string avatarId)
        {
            if (IsCarouselLocked()) return;
            selectedId = string.IsNullOrWhiteSpace(avatarId) ? LocalSkinId : avatarId;
            selectedProduct = products.Find(item => string.Equals(item.ProductId, selectedId, StringComparison.Ordinal));
            selectedProductDetails = null;

            foreach (AvatarCardUI card in cardInstances)
            {
                if (card == null) continue;
                card.SetSelected(string.Equals(card.AvatarId, selectedId, StringComparison.Ordinal));
            }

            int selectedIndex = cardInstances.FindIndex(card =>
                card != null && string.Equals(card.AvatarId, selectedId, StringComparison.Ordinal));
            if (selectedIndex >= 0)
                GoToAvatar(selectedIndex);
            else
            {
                currentCardIndex = -1;
                selectedId = null;
                selectedProduct = null;
                selectedProductDetails = null;
                foreach (AvatarCardUI card in cardInstances)
                    if (card != null)
                        card.SetSelected(false);
                UpdateNavigationButtons();
                UpdateFocusedCardVisuals();
                RefreshBottomProgress();
                UpdatePreview();
                UpdateSelectButton();
            }

            UpdatePreview();
            UpdateSelectButton();
        }

        /// <summary>Button/card callback: starts the selection flow without blocking the UI event.</summary>
        void OnAvatarCardSelected(string avatarId)
        {
            _ = OnAvatarCardSelectedAsync(avatarId);
        }

        async Task OnAvatarCardSelectedAsync(string avatarId)
        {
            // Cards are locked during apply/prepare; this guard is defense-in-depth.
            if (IsCarouselLocked())
                return;

            if (string.IsNullOrWhiteSpace(avatarId))
                return;

            // Cancel any in-flight detail image from a previous selection.
            CancelImageDetailsOperation();
            ReleaseDetailOwnedSprite();

            int requestGeneration = ++detailRequestGeneration;
            HideDetails();
            SelectCard(avatarId);

            if (selectedProduct == null)
            {
                CancelDetailOperation();
                if (detailImage != null) detailImage.sprite = defaultThumbnail;
                applier?.PreviewAvatar(LocalSkinId);
                isBusy = false;
                UpdateSelectButton();
                SetStatus("Local Skin selected.");
                return;
            }

            if (Catalog == null)
            {
                SetState(SelectorState.Error, "Avatar catalog is not configured. Details cannot be loaded.");
                isBusy = false;
                UpdateSelectButton();
                return;
            }

            isBusy = true;
            UpdateSelectButton();

            CancelDetailOperation();
            detailCts = new CancellationTokenSource();
            CancellationToken token = detailCts.Token;
            CancellationTokenSource myDetailCts = detailCts;

            try
            {
                ApiResult<AvatarProductDetails> result = await Catalog.GetProductDetailsAsync(avatarId, token);
                if (token.IsCancellationRequested) return;
                if (requestGeneration != detailRequestGeneration ||
                    !string.Equals(selectedId, avatarId, StringComparison.Ordinal))
                    return;
                if (!result.Success || result.Data == null)
                {
                    SetState(SelectorState.Error, result.Message ?? "Could not load avatar details.");
                    return;
                }

                if (requestGeneration != detailRequestGeneration ||
                    !string.Equals(selectedId, avatarId, StringComparison.Ordinal))
                    return;
                if (Catalog == null) return;

                selectedProductDetails = result.Data;
                string displayName = selectedProductDetails.DisplayName ?? selectedProduct.DisplayName ?? avatarId;
                if (previewName != null) previewName.text = displayName;
                if (detailName != null) detailName.text = displayName;
                if (detailId != null) detailId.text = "ID: " + selectedProduct.ProductId;
                if (detailDescription != null) detailDescription.text = selectedProductDetails.Description ?? string.Empty;
                if (detailVersion != null) detailVersion.text = string.IsNullOrWhiteSpace(selectedProductDetails.Version)
                    ? string.Empty
                    : "Version: " + selectedProductDetails.Version;
                if (detailDownloadInfo != null)
                    detailDownloadInfo.text = string.IsNullOrWhiteSpace(selectedProductDetails.DownloadUri)
                        ? "No model download file is available."
                        : "Model file is available for download.";

                AvatarCardUI card = FindCard(selectedProduct.ProductId);
                if (detailImage != null)
                {
                    ReleaseDetailOwnedSprite();
                    detailImage.sprite = card != null && card.CurrentThumbnail != null
                        ? card.CurrentThumbnail
                        : defaultThumbnail;
                    if (!string.IsNullOrWhiteSpace(selectedProductDetails.PreviewImageUri))
                    {
                        CancelImageDetailsOperation();
                        imageDetailsCts = new CancellationTokenSource();
                        CancellationToken imageToken = imageDetailsCts.Token;
                        int imageGeneration = detailRequestGeneration;
                        _ = LoadDetailImageAsync(selectedProductDetails.PreviewImageUri, detailImage, imageDetailsCts, imageToken, imageGeneration);
                    }
                }

                // The redesigned selector is a single-screen carousel: selecting a card only
                // highlights it and updates the preview data. The legacy full-screen detail
                // overlay stays hidden unless something explicitly opens it.
                SetStatus("Avatar details loaded. Confirm to apply.");
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested) return;
                if (requestGeneration != detailRequestGeneration) return;
                SetStatus("Avatar detail request cancelled.");
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                if (requestGeneration != detailRequestGeneration) return;
                if (!string.Equals(selectedId, avatarId, StringComparison.Ordinal)) return;
                SetState(SelectorState.Error, "Avatar detail request failed: " + ex.Message);
            }
            finally
            {
                if (ReferenceEquals(detailCts, myDetailCts) && !token.IsCancellationRequested && requestGeneration == detailRequestGeneration)
                {
                    isBusy = false;
                    UpdateSelectButton();
                }

                if (ReferenceEquals(detailCts, myDetailCts)) detailCts = null;
                myDetailCts.Cancel();
                myDetailCts.Dispose();
            }
        }

        async Task LoadDetailImageAsync(string url, Image target, CancellationTokenSource cts, CancellationToken token, int requestGeneration)
        {
            UnityWebRequest request = null;
            Texture2D createdTexture = null;
            Sprite createdSprite = null;
            try
            {
                url = Model3dStorageUrlResolver.Resolve(url);
                request = UnityWebRequestTexture.GetTexture(url);
                request.timeout = ImageTimeoutSeconds;
                var operation = request.SendWebRequest();
                while (!operation.isDone)
                {
                    if (token.IsCancellationRequested)
                    {
                        request.Abort();
                        return;
                    }
                    await Task.Yield();
                }

                if (token.IsCancellationRequested) return;
                if (target == null || request.result != UnityWebRequest.Result.Success) return;
                if (request.downloadedBytes > MaxImageBytes) return;

                createdTexture = DownloadHandlerTexture.GetContent(request);
                if (createdTexture == null) return;

                if (createdTexture.width * createdTexture.height > MaxImagePixels)
                {
                    Debug.LogWarning($"[MetaAvatarSelectorUI] Detail image too large ({createdTexture.width}x{createdTexture.height}); discarding.");
                    DestroyRuntimeObject(createdTexture);
                    createdTexture = null;
                    return;
                }

                if (target == null || token.IsCancellationRequested)
                {
                    DestroyRuntimeObject(createdTexture);
                    createdTexture = null;
                    return;
                }
                if (requestGeneration != detailRequestGeneration)
                {
                    DestroyRuntimeObject(createdTexture);
                    createdTexture = null;
                    return;
                }

                createdSprite = Sprite.Create(
                    createdTexture,
                    new Rect(0f, 0f, createdTexture.width, createdTexture.height),
                    new Vector2(0.5f, 0.5f),
                    100f,
                    0u,
                    SpriteMeshType.FullRect);

                if (createdSprite == null)
                {
                    DestroyRuntimeObject(createdTexture);
                    createdTexture = null;
                    return;
                }
                createdTexture = null;

                if (imageDetailsCts != cts)
                {
                    DestroySprite(createdSprite);
                    createdSprite = null;
                    return;
                }

                if (detailOwnedSprite != null)
                    DestroySprite(detailOwnedSprite);

                detailOwnedSprite = createdSprite;
                target.sprite = createdSprite;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Debug.LogWarning("[MetaAvatarSelectorUI] Detail image load error: " + ex.Message);
            }
            finally
            {
                if (request != null) request.Dispose();

                if (createdTexture != null)
                    DestroyRuntimeObject(createdTexture);

                if (createdSprite != null && !ReferenceEquals(detailOwnedSprite, createdSprite))
                    DestroySprite(createdSprite);

                if (ReferenceEquals(imageDetailsCts, cts)) imageDetailsCts = null;
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                cts.Dispose();
            }
        }

        bool SyncSelectionToFocusedCard(out AvatarCardUI focusedCard)
        {
            focusedCard = currentCardIndex >= 0 && currentCardIndex < cardInstances.Count
                ? cardInstances[currentCardIndex]
                : null;
            if (focusedCard == null || string.IsNullOrWhiteSpace(focusedCard.AvatarId))
                return false;

            SynchronizeSelectionToFocusedCard(focusedCard);
            return true;
        }

        void SynchronizeSelectionToFocusedCard(AvatarCardUI focusedCard)
        {
            if (focusedCard == null || string.IsNullOrWhiteSpace(focusedCard.AvatarId)) return;

            bool selectionChanged = !string.Equals(selectedId, focusedCard.AvatarId, StringComparison.Ordinal);
            if (selectionChanged)
            {
                ++detailRequestGeneration;
                CancelDetailOperation();
                CancelImageDetailsOperation();
                ReleaseDetailOwnedSprite();
                HideDetails();
                selectedId = focusedCard.AvatarId;
                selectedProductDetails = null;
            }

            selectedId = focusedCard.AvatarId;
            selectedProduct = products.Find(item =>
                string.Equals(item.ProductId, selectedId, StringComparison.Ordinal));

            if (selectedProduct == null && string.Equals(selectedId, LocalSkinId, StringComparison.Ordinal))
                applier?.PreviewAvatar(LocalSkinId);

            foreach (AvatarCardUI card in cardInstances)
                if (card != null)
                    card.SetSelected(card == focusedCard);

            UpdatePreview();
            UpdateSelectButton();
        }

        public async void OnConfirm()
        {
            Debug.Log("[MetaAvatarSelectorUI] Choose clicked | platform=" + Application.platform + " | selectedId=" + selectedId);
            if (isPreparingApply || isApplying || isTransitioningAfterApply) return;
            bool syncOk = SyncSelectionToFocusedCard(out AvatarCardUI focusedCard);
            if (!syncOk)
            {
                Debug.LogWarning("[MetaAvatarSelectorUI] Choose failed: no avatar card is focused | selectedId=" +
                                 selectedId + " | cardCount=" + cardInstances.Count +
                                 " | currentCardIndex=" + currentCardIndex);
                SetState(SelectorState.Error, "No avatar card is focused. Swipe to a card and try again.");
                return;
            }

            string targetId = focusedCard.AvatarId;
            int generation = showGeneration;

            // Local skin soft-succeed: persist the local selection without a download and
            // close only when auto-close is enabled. This applies ONLY to skin_avatar_1;
            // remote products always go through the real download/import/apply pipeline.
            if (string.Equals(targetId, LocalSkinId, StringComparison.Ordinal))
            {
                Debug.Log("[MetaAvatarSelectorUI] Local skin selected — skip avatar download and apply");
                HideDetails();
                MetaAvatarApplier.PersistLocalSelection(LocalSkinId);
                SetApplySuccess("Local Skin selected for your next scene.");
                if (autoCloseOnConfirm)
                {
                    Debug.Log("[MetaAvatarSelectorUI] Local skin closing selector | generation=" + generation);
                    await CloseAfterSuccess(generation);
                    Debug.Log("[MetaAvatarSelectorUI] Local skin close flow returned | generation=" + generation);
                }
                return;
            }

            AvatarCatalogEntry targetProduct = products.Find(item =>
                string.Equals(item.ProductId, targetId, StringComparison.Ordinal));
            if (targetProduct == null)
            {
                Debug.LogWarning("[MetaAvatarSelectorUI] Choose failed: focused avatar '" + targetId +
                                 "' is no longer in the catalog | productCount=" + products.Count);
                SetState(SelectorState.Error, "The focused avatar is no longer available in the catalog.");
                return;
            }

            HideDetails();

            if (targetProduct == null)
            {
                GameObject localForSkin = ResolveLocalOrPreviewPlayer();
                MetaAvatarApplier applierForSkin = FindApplier(localForSkin);
                if (applierForSkin == null)
                {
                    MetaAvatarApplier.PersistLocalSelection(LocalSkinId);
                    Debug.Log("[MetaAvatarSelectorUI] Local skin selected with no MetaAvatarApplier; persisted soft-success.");
                    SetApplySuccess("Local Skin selected for your next scene.");
                    if (autoCloseOnConfirm) await CloseAfterSuccess(generation);
                    return;
                }
                if (!string.Equals(selectedId, targetId, StringComparison.Ordinal)) return;

                // The UI-only selector scene has no player visual to switch to the local
                // Skin. Persist the choice so the player spawned in the next scene starts
                // with it instead of failing with a "local player not found" error.
                if (IsPreviewHost(localForSkin))
                {
                    MetaAvatarApplier.PersistLocalSelection(LocalSkinId);
                    SetApplySuccess("Local Skin selected for your next scene.");
                    if (autoCloseOnConfirm) await CloseAfterSuccess(generation);
                    return;
                }

                MetaAvatarNetSync netSyncForSkin = FindNetSync(localForSkin);
                if (netSyncForSkin == null && !allowLocalOnlyApply)
                {
                    applierForSkin.ApplyAvatar(LocalSkinId, savePersisted: true);
                    Debug.Log("[MetaAvatarSelectorUI] Local skin selected without MetaAvatarNetSync; persisted and continuing.");
                    SetApplySuccess("Local Skin selected.");
                    if (autoCloseOnConfirm) await CloseAfterSuccess(generation);
                    return;
                }

                if (netSyncForSkin != null)
                {
                    netSyncForSkin.SetSelectedProductId(LocalSkinId, string.Empty);
                    MetaAvatarApplier.PersistLocalSelection(LocalSkinId);
                    SetApplySuccess("Local Skin applied and synchronized.");
                }
                else
                {
                    applierForSkin.ApplyAvatar(LocalSkinId, savePersisted: true);
                    MetaAvatarApplier.PersistLocalSelection(LocalSkinId);
                    SetApplySuccess("Local Skin selected.");
                }

                if (autoCloseOnConfirm) await CloseAfterSuccess(generation);
                return;
            }

            isPreparingApply = true;
            UpdateSelectButton();
            UpdateNavigationButtons();
            SyncCarouselDragListeners();
            RefreshBottomProgress();
            int myOperation = ++applyOperationGeneration;
            CancellationTokenSource myCts = null;
            CancellationTokenSource prepareCts = null;
            CancellationToken myToken = default;
            bool ownPrepare = true;
            bool ownApplyState = false;
            try
            {
                if (selectedProductDetails == null)
                {
                    prepareCts = new CancellationTokenSource();
                    await EnsureDetailsForApply(targetId, prepareCts.Token, prepareCts, myOperation, generation);
                    if (myOperation != applyOperationGeneration) return;
                    if (generation != showGeneration) return;
                    if (!string.Equals(selectedId, targetId, StringComparison.Ordinal)) return;
                    if (selectedProductDetails == null)
                    {
                        Debug.LogError("[MetaAvatarSelectorUI] Choose aborted: product details are unavailable | productId=" +
                                       targetId + " | generation=" + generation + " | showGeneration=" + showGeneration);
                        return;
                    }
                }

                if (myOperation != applyOperationGeneration) return;
                if (generation != showGeneration) return;
                if (!string.Equals(selectedId, targetId, StringComparison.Ordinal)) return;
                if (selectedProduct == null || !string.Equals(selectedProduct.ProductId, targetId, StringComparison.Ordinal))
                {
                    Debug.LogError("[MetaAvatarSelectorUI] Choose aborted: selected product does not match the focused card | focusedCardId=" +
                                   targetId + " | selectedProductId=" +
                                   (selectedProduct != null ? selectedProduct.ProductId : "<null>") +
                                   " | selectedId=" + selectedId);
                    return;
                }

                // Product ID consistency: details response must match the selected product.
                if (!string.IsNullOrWhiteSpace(selectedProductDetails.ProductId) &&
                    !string.Equals(selectedProductDetails.ProductId, targetProduct.ProductId, StringComparison.Ordinal))
                {
                    Debug.LogError("[MetaAvatarSelectorUI] Choose aborted: product details ID mismatch | focusedCardId=" +
                                   targetId + " | selectedProductId=" + targetProduct.ProductId +
                                   " | detailsProductId=" + selectedProductDetails.ProductId);
                    SetState(SelectorState.Error,
                        $"Product ID mismatch: selected '{targetProduct.ProductId}', details returned '{selectedProductDetails.ProductId}'.");
                    return;
                }

                if (string.IsNullOrWhiteSpace(selectedProductDetails.DownloadUri))
                {
                    Debug.LogWarning("[MetaAvatarSelectorUI] Choose cannot download: product response did not provide a model download URL | productId=" +
                                     targetProduct.ProductId + " | detailsProductId=" + selectedProductDetails.ProductId +
                                     " | version=" + selectedProductDetails.Version);
                    SetState(SelectorState.Error, "The product response did not provide a model download URL.");
                    return;
                }

                GameObject localPlayer = ResolveLocalOrPreviewPlayer();
                MetaAvatarApplier applierForApply = FindApplier(localPlayer);
                if (applierForApply == null)
                {
                    Debug.LogError("[MetaAvatarSelectorUI] Choose cannot apply: local player or MetaAvatarApplier is not available | productId=" +
                                   targetProduct.ProductId + " | downloadUrl=" + selectedProductDetails.DownloadUri);
                    SetState(SelectorState.Error, "Local player or MetaAvatarApplier is not available.");
                    return;
                }

                // Pre-check NetSync requirement. The preview host is intentionally local-only:
                // the next scene's real player performs the network commit from PlayerPrefs.
                MetaAvatarNetSync netSyncPre = FindNetSync(localPlayer);
                if (!allowLocalOnlyApply && !IsPreviewHost(localPlayer) && netSyncPre == null)
                {
                    Debug.LogError("[MetaAvatarSelectorUI] Choose cannot apply: MetaAvatarNetSync is not available on the local player | productId=" +
                                   targetProduct.ProductId + " | downloadUrl=" + selectedProductDetails.DownloadUri);
                    SetState(SelectorState.Error, "MetaAvatarNetSync is not available on the local player. Choose cannot apply an avatar.");
                    return;
                }

                ownPrepare = false;
                isPreparingApply = false;
                isApplying = true;
                ownApplyState = true;
                isBusy = true;
                SetState(SelectorState.Applying);
                SetStatus("Downloading and applying avatar...");

                CancelApplyOperation();
                myCts = new CancellationTokenSource();
                applyCts = myCts;
                myToken = myCts.Token;
                CancellationToken applyToken = myToken;

                string productIdToApply = targetProduct.ProductId;
                string versionToApply = selectedProductDetails.Version;
                string downloadUri = selectedProductDetails.DownloadUri;

                AvatarApplyService.ApplyResult applyResult = await AvatarApplyService.ApplyWithResultAsync(
                    localPlayer,
                    productIdToApply,
                    versionToApply,
                    downloadUri,
                    ResolveSharedAvatarCacheFolderName(),
                    applyToken);

                if (applyToken.IsCancellationRequested) return;
                if (!string.Equals(selectedId, targetId, StringComparison.Ordinal)) return;
                if (generation != showGeneration) return;

                if (!applyResult.Success)
                {
                    // Simulation fallback (TEST ONLY): when the real server download / runtime import
                    // / apply pipeline failed (server down, timeout, bad file, ...), complete the
                    // Choose → Apply flow with a local mock avatar so QA/dev testing is never blocked.
                    // Only active when enableSimulationFallback (Inspector) is true; production must
                    // keep it disabled.
                    if (enableSimulationFallback)
                    {
                        bool simulated = await ApplySimulationAsync(applierForApply, localPlayer, productIdToApply, versionToApply, generation, applyToken);
                        if (simulated) return;
                    }

                    string stage = string.IsNullOrWhiteSpace(applyResult.Stage)
                        ? "apply"
                        : applyResult.Stage.Trim();
                    string reason = string.IsNullOrWhiteSpace(applyResult.Error)
                        ? "The avatar pipeline did not provide a failure reason."
                        : applyResult.Error.Trim();
                    if (!reason.EndsWith(".", StringComparison.Ordinal) &&
                        !reason.EndsWith("!", StringComparison.Ordinal) &&
                        !reason.EndsWith("?", StringComparison.Ordinal))
                        reason += ".";

                    bool downloadStage = string.Equals(stage, "download", StringComparison.Ordinal);
                    bool missingDownload = reason.IndexOf("HTTP 404", StringComparison.OrdinalIgnoreCase) >= 0;
                    string action = downloadStage
                        ? (missingDownload ? "Pick another avatar." : "Press Choose again to retry.")
                        : "Press Choose again to retry, or pick another avatar.";

                    Debug.LogError($"[MetaAvatarSelectorUI] Avatar apply failed | stage={stage} | productId={productIdToApply} | version={versionToApply} | downloadUrl={downloadUri} | error={reason}");
                    string failureText = downloadStage
                        ? $"Avatar download failed. {reason} The current Skin was kept. {action}"
                        : $"Avatar {stage} failed: {reason} The current Skin was kept. {action}";
                    SetState(SelectorState.Error, failureText);
                    return;
                }

                GameObject localForSync = ResolveLocalOrPreviewPlayer();
                if (localForSync == null)
                {
                    Debug.LogError("[MetaAvatarSelectorUI] Choose failed after apply: local player became unavailable before synchronization | productId=" +
                                   productIdToApply + " | downloadUrl=" + downloadUri);
                    SetState(SelectorState.Error, "Local player became unavailable before synchronization.");
                    return;
                }

                MetaAvatarNetSync netSync = FindNetSync(localForSync);
                if (netSync != null)
                {
                    netSync.CommitSelectedProductId(productIdToApply, versionToApply);
                    SetApplySuccess("Avatar applied and synchronized.");
                }
                else if (IsPreviewHost(localForSync))
                {
                    SetApplySuccess("Avatar applied to preview and saved for your next scene.");
                }
                else
                {
                    SetApplySuccess("Avatar applied locally (network sync not available).");
                }

                if (autoCloseOnConfirm) await CloseAfterSuccess(generation);
            }
            catch (OperationCanceledException)
            {
                if (myToken.IsCancellationRequested)
                    SetStatus("Avatar application cancelled.");
            }
            catch (Exception ex)
            {
                if (!myToken.IsCancellationRequested && generation == showGeneration)
                {
                    Debug.LogError("[MetaAvatarSelectorUI] Avatar application failed with an exception | focusedCardId=" +
                                   targetId + " | selectedProductId=" +
                                   (selectedProduct != null ? selectedProduct.ProductId : "<null>") +
                                   " | downloadUrl=" +
                                   (selectedProductDetails != null ? selectedProductDetails.DownloadUri : "<null>") +
                                   " | exception=" + ex);
                    SetState(SelectorState.Error, "Avatar application failed: " + ex.Message);
                }
            }
            finally
            {
                if (ownApplyState && myCts != null && ReferenceEquals(applyCts, myCts))
                {
                    isApplying = false;
                    isPreparingApply = false;
                    isBusy = false;
                }
                else if (ownPrepare && myOperation == applyOperationGeneration)
                {
                    isPreparingApply = false;
                }

                UpdateSelectButton();
                UpdateNavigationButtons();
                SyncCarouselDragListeners();

                RefreshBottomProgress();

                if (myCts != null)
                {
                    if (ReferenceEquals(applyCts, myCts)) applyCts = null;
                    myCts.Cancel();
                    myCts.Dispose();
                }
                if (prepareCts != null)
                {
                    prepareCts.Cancel();
                    prepareCts.Dispose();
                }
            }
        }

        public void SelectFocusedCard()
        {
            OnConfirm();
        }

        ///* Test-only: directly select a catalog avatar by its product ID (Inspector-driven QA path).
        ///* Finds the matching card and moves the carousel focus to it, which triggers the normal
        ///* Choose → Download → Import → Apply pipeline. Returns false when the avatar is not in the list.
        public bool SelectTestAvatar(string avatarId)
        {
            if (string.IsNullOrWhiteSpace(avatarId)) return false;

            for (int i = 0; i < cardInstances.Count; i++)
            {
                AvatarCardUI card = cardInstances[i];
                if (card == null || string.IsNullOrWhiteSpace(card.AvatarId)) continue;
                if (string.Equals(card.AvatarId, avatarId, StringComparison.Ordinal))
                {
                    GoToAvatar(i);
                    return true;
                }
            }

            Debug.LogWarning("[MetaAvatarSelectorUI] Test avatar '" + avatarId + "' was not found in the catalog. Swipe to browse instead.");
            return false;
        }

        async Task EnsureDetailsForApply(string targetId, CancellationToken token, CancellationTokenSource ownedCts, int operation, int generation)
        {
            if (Catalog == null)
            {
                Debug.LogError("[MetaAvatarSelectorUI] Cannot load product details: avatar catalog is not available | productId=" + targetId);
                if (operation == applyOperationGeneration && generation == showGeneration)
                    SetState(SelectorState.Error, "Avatar catalog is not available. Cannot fetch product details.");
                return;
            }
            if (ownedCts == null) return;

            CancelDetailOperation();
            detailCts = ownedCts;

            CancellationTokenSource myDetailsCts = ownedCts;
            try
            {
                ApiResult<AvatarProductDetails> result = await Catalog.GetProductDetailsAsync(targetId, token);
                if (token.IsCancellationRequested) return;
                if (!ReferenceEquals(detailCts, myDetailsCts)) return;
                if (!string.Equals(selectedId, targetId, StringComparison.Ordinal)) return;
                if (result.Success && result.Data != null)
                {
                    selectedProductDetails = result.Data;
                }
                else
                {
                    Debug.LogError("[MetaAvatarSelectorUI] Failed to load product details | productId=" + targetId +
                                   " | statusCode=" + result.StatusCode +
                                   " | message=" + (result.Message ?? "<none>") +
                                   " | errors=" + (result.Errors ?? "<none>"));
                    if (operation == applyOperationGeneration && generation == showGeneration)
                        SetState(SelectorState.Error,
                            result.Message ?? "Failed to load product details. Cannot apply.");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && operation == applyOperationGeneration && generation == showGeneration)
                {
                    Debug.LogError("[MetaAvatarSelectorUI] Product details request failed | productId=" + targetId +
                                   " | exception=" + ex);
                    SetState(SelectorState.Error, "Product details request failed: " + ex.Message);
                }
                else
                {
                    Debug.LogWarning("[MetaAvatarSelectorUI] Detail prefetch failed for product '" + targetId + "': " + ex.Message);
                }
            }
            finally
            {
                if (ReferenceEquals(detailCts, myDetailsCts)) detailCts = null;
            }
        }

        static void RetireDetailSprite(Image detailImage, ref Sprite detailOwnedSprite)
        {
            if (detailOwnedSprite == null) return;
            DestroySprite(detailOwnedSprite);
            detailOwnedSprite = null;
            if (detailImage != null) detailImage.sprite = null;
        }

        void ReleaseDetailOwnedSprite()
        {
            RetireDetailSprite(detailImage, ref detailOwnedSprite);
        }

        bool CanApplyAvatar()
        {
            if (string.IsNullOrEmpty(selectedId)) return false;

            // Do not disable Choose just because the local player lookup is pending or the
            // UI-only selector scene has no player. Availability is validated on click and
            // reported with a clear message (and a preview host handles the UI-only scene).
            return true;
        }

        void SetApplySuccess(string message)
        {
            SetState(autoCloseOnConfirm ? SelectorState.Selected : SelectorState.Success, message);
        }

        async Task CloseAfterSuccess(int generation)
        {
            Debug.Log("[MetaAvatarSelectorUI] CloseAfterSuccess entry | generation=" + generation +
                      " | showGeneration=" + showGeneration +
                      " | isTransitioningAfterApply=" + isTransitioningAfterApply +
                      " | nextSceneAfterApply=" + nextSceneAfterApply +
                      " | successTransitionDelay=" + successTransitionDelay +
                      " | autoCloseOnConfirm=" + autoCloseOnConfirm);

            if (!autoCloseOnConfirm) return;

            isTransitioningAfterApply = true;
            UpdateNavigationButtons();
            SyncCarouselDragListeners();
            RefreshBottomProgress();
            UpdateSelectButton();

            // Uniform transition delay from the Inspector for every success path (local or remote).
            // WebGL-safe wait: WaitForSecondsRealtime coroutine in PlayMode, Task.Delay fallback.
            float effectiveDelay = Mathf.Max(0f, successTransitionDelay);
            await WaitForTransitionDelayAsync(effectiveDelay);

            bool generationMatches = (generation == showGeneration);
            Debug.Log("[MetaAvatarSelectorUI] CloseAfterSuccess after delay | generation=" + generation +
                      " | showGeneration=" + showGeneration + " | cancelled=" + !generationMatches);
            if (!generationMatches)
            {
                Debug.LogWarning("[MetaAvatarSelectorUI] CloseAfterSuccess cancelled because generation changed | generation=" +
                                 generation + " | showGeneration=" + showGeneration);
                isTransitioningAfterApply = false;
                UpdateNavigationButtons();
                SyncCarouselDragListeners();
                UpdateSelectButton();
                return;
            }

            string sceneName = string.IsNullOrWhiteSpace(nextSceneAfterApply)
                ? string.Empty
                : nextSceneAfterApply.Trim();
            if (string.IsNullOrEmpty(sceneName))
            {
                isTransitioningAfterApply = false;
                UpdateNavigationButtons();
                SyncCarouselDragListeners();
                UpdateSelectButton();
                SetState(SelectorState.Error, "Avatar applied, but nextSceneAfterApply is empty.");
                return;
            }

            bool nextSceneCanStream = Application.CanStreamedLevelBeLoaded(sceneName);
            if (!nextSceneCanStream)
            {
                isTransitioningAfterApply = false;
                UpdateNavigationButtons();
                SyncCarouselDragListeners();
                UpdateSelectButton();
                Debug.LogError("[MetaAvatarSelectorUI] Next scene not available in Build Settings | nextScene=" + sceneName +
                               " | canStream=" + nextSceneCanStream);
                SetState(SelectorState.Error,
                    "Avatar applied, but the next scene is not available in Build Settings: '" + sceneName + "'.");
                return;
            }

            int nextSceneBuildIndex = SceneUtility.GetBuildIndexByScenePath(sceneName);
            Debug.Log("[MetaAvatarSelectorUI] Loading next scene after avatar apply | nextScene=" + sceneName +
                      " | buildIndex=" + nextSceneBuildIndex);

            try
            {
                AsyncOperation loadOperation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
                if (loadOperation == null)
                {
                    throw new InvalidOperationException("Unity did not start loading scene '" + sceneName + "'.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError("[MetaAvatarSelectorUI] LoadSceneAsync failed | nextScene=" + sceneName +
                               " | exception=" + ex);
                if (generation != showGeneration) return;
                isTransitioningAfterApply = false;
                UpdateNavigationButtons();
                SyncCarouselDragListeners();
                UpdateSelectButton();
                SetState(SelectorState.Error, "Avatar applied, but scene transition failed: " + ex.Message);
            }
        }

        async Task WaitForTransitionDelayAsync(float seconds)
        {
            if (seconds <= 0f)
            {
                await Task.Yield();
                return;
            }

            if (Application.isPlaying && isActiveAndEnabled)
            {
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                StartCoroutine(WaitForTransitionDelayRoutine(seconds, completion));
                await completion.Task;
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(seconds));
        }

        IEnumerator WaitForTransitionDelayRoutine(float seconds, TaskCompletionSource<bool> completion)
        {
            yield return new WaitForSecondsRealtime(seconds);
            completion.TrySetResult(true);
        }

        ///* TEST-ONLY simulation fallback: completes the Choose → Apply flow with a local mock
        ///* model when the real download / runtime import / apply pipeline fails.
        ///* Runs only when MetaAvatarSelectorUI.enableSimulationFallback (Inspector) is enabled and
        ///* the real apply reported failure. The flow still ends in the success UI + scene transition.
        ///* Returns true when the simulation completed the flow (caller should stop the real path).
        async Task<bool> ApplySimulationAsync(MetaAvatarApplier applier, GameObject localPlayer, string productId, string version, int generation, CancellationToken token)
        {
            if (token.IsCancellationRequested) return false;
            if (string.IsNullOrWhiteSpace(productId)) return false;

            string mockAvatarId = string.IsNullOrWhiteSpace(simulationMockAvatarId) ? "simulation_" + productId : simulationMockAvatarId;
            GameObject mockModel = simulationMockModelPrefab != null
                ? Instantiate(simulationMockModelPrefab, applier.VisualRoot, false)
                : CreateSimulationMockModel(applier, productId);
            if (mockModel == null)
            {
                Debug.LogError("[MetaAvatarSelectorUI] Simulation fallback: mock model could not be created.");
                return false;
            }

            bool applied = applier.ApplyRuntimeAvatar(productId, mockModel, savePersisted: true);
            if (!applied)
            {
                if (simulationMockModelPrefab == null) DestroyRuntimeObject(mockModel);
                Debug.LogError("[MetaAvatarSelectorUI] Simulation fallback: mock apply failed; simulation aborted.");
                return false;
            }

            Debug.Log("[MetaAvatarSelectorUI] [SIMULATION] Local mock avatar '" + mockAvatarId + "' applied for product " + productId + " (test-only simulation fallback).");

            MetaAvatarNetSync netSync = FindNetSync(localPlayer);
            if (netSync != null)
            {
                netSync.CommitSelectedProductId(productId, version);
            }

            SetApplySuccess("[SIMULATION] Avatar '" + productId + "' applied through the local mock model (test-only simulation).");
            if (autoCloseOnConfirm) await CloseAfterSuccess(generation);
            return true;
        }

        GameObject CreateSimulationMockModel(MetaAvatarApplier applier, string productId)
        {
            GameObject mock = new GameObject("MockAvatar_" + productId);
            if (applier != null && applier.VisualRoot != null)
            {
                mock.transform.SetParent(applier.VisualRoot, false);
            }
            else if (instance != null)
            {
                mock.transform.SetParent(instance.transform, false);
            }
            return mock;
        }

        void UpdatePreview()
        {
            UpdateProfileThumb();
            if (selectedProduct == null)
            {
                if (string.IsNullOrWhiteSpace(selectedId))
                {
                    if (previewName != null) previewName.text = string.Empty;
                    if (previewThumb != null) previewThumb.sprite = defaultThumbnail;
                    if (previewBadge != null) previewBadge.gameObject.SetActive(false);
                    return;
                }

                if (previewName != null) previewName.text = "اسکین محلی";
                if (previewThumb != null) previewThumb.sprite = defaultThumbnail;
                if (previewBadge != null) previewBadge.gameObject.SetActive(false);
                return;
            }

            if (previewName != null) previewName.text = selectedProduct.DisplayName ?? selectedProduct.ProductId;

            AvatarCardUI selectedCard = FindCard(selectedProduct.ProductId);
            if (previewThumb != null)
            {
                previewThumb.sprite = selectedCard != null && selectedCard.CurrentThumbnail != null
                    ? selectedCard.CurrentThumbnail
                    : defaultThumbnail;
            }

            if (previewBadge != null) previewBadge.gameObject.SetActive(true);
        }

        void UpdateSelectButton()
        {
            bool canApply = CanApplyAvatar();
            bool busy = isBusy || isPreparingApply || isApplying || isTransitioningAfterApply;
            bool hasSelection = !string.IsNullOrEmpty(selectedId);

            if (selectButton != null)
                selectButton.interactable = canApply && !busy && hasSelection;
            if (detailSelectButton != null)
                detailSelectButton.interactable = canApply && !busy && hasSelection;

            bool cardsLocked = IsCarouselLocked();
            foreach (AvatarCardUI card in cardInstances)
            {
                if (card != null)
                    card.SetInteractable(!cardsLocked);
            }
        }

        void SetStatus(string text)
        {
            if (statusText != null) statusText.text = text;
        }

        void SetState(SelectorState state, string message = null)
        {
            currentState = state;

            // Loading/Applying never activate the blocking full-screen OverlayLoading
            // dialog. The bottom strip between the arrows is only the carousel position
            // indicator, so loading/download state must not alter its value.
            if (overLoading != null) overLoading.SetActive(false);
            if (overEmpty != null) overEmpty.SetActive(state == SelectorState.Empty);
            if (overError != null) overError.SetActive(state == SelectorState.Error);
            if (overSuccess != null) overSuccess.SetActive(state == SelectorState.Success);
            if (overLoadingText != null)
                overLoadingText.text = state == SelectorState.Applying ? "در حال دریافت و اعمال آواتار..." : "در حال بارگذاری...";

            // Only overwrite the baked overlay texts when a real message was supplied;
            // a null message must preserve the designer's prefab strings.
            if (overErrorMsg != null && state == SelectorState.Error && !string.IsNullOrEmpty(message))
                overErrorMsg.text = message;
            if (overEmptyMsg != null && state == SelectorState.Empty && !string.IsNullOrEmpty(message))
                overEmptyMsg.text = message;
            if (overSuccessMsg != null && state == SelectorState.Success && !string.IsNullOrEmpty(message))
                overSuccessMsg.text = message;
            if (!string.IsNullOrEmpty(message)) SetStatus(message);
            RefreshBottomProgress();
            UpdateSelectButton();
            UpdateNavigationButtons();
            SyncCarouselDragListeners();
        }

        /// <summary>
        /// Keeps the carousel fully locked while the Choose (download/apply) pipeline
        /// owns the selected card: arrows are disabled by UpdateNavigationButtons, the
        /// card ScrollRect ignores pointer/touch scrolling (disabled + horizontal off +
        /// StopMovement) and its snap drag listeners are removed. When the operation
        /// finishes, fails or is cancelled the ScrollRect and drag listeners are
        /// restored if the selector stays open.
        /// </summary>
        void SyncCarouselDragListeners()
        {
            bool locked = IsCarouselLocked();
            if (scrollRect != null)
            {
                if (locked) scrollRect.StopMovement();
                scrollRect.horizontal = !locked;
                scrollRect.enabled = !locked;
            }

            if (locked)
            {
                RemoveScrollDragListeners();
                return;
            }
            if (scrollRect != null) SetupScrollDragListeners();
        }

        bool ShouldShowBottomProgress()
        {
            // The strip between the arrows is purely a carousel position indicator:
            // it is visible whenever the open panel has a focused card and never
            // depends on catalog/thumbnail/apply download progress.
            if (instance == null || !instance.activeSelf) return false;
            return cardInstances.Count > 0 && currentCardIndex >= 0;
        }

        float CarouselPositionValue()
        {
            int count = cardInstances.Count;
            if (count <= 1 || currentCardIndex < 0) return 0f;
            return Mathf.Clamp01((float)currentCardIndex / (count - 1));
        }

        void BindCarouselProgressVisuals()
        {
            if (progressBar == null) return;

            progressBar.transition = Selectable.Transition.None;
            progressBar.minValue = 0f;
            progressBar.maxValue = 1f;
            progressBar.fillRect = null;
            progressBar.handleRect = null;

            // Prefab-owned chrome: bind only to the serialized track and pill. Nothing is
            // created, hidden, recolored, or regenerated at runtime.
            carouselProgressTrack = Find<RectTransform>(progressBar.transform, "CarouselProgressTrack");
            if (carouselProgressTrack == null) carouselProgressTrack = progressBar.transform as RectTransform;
            carouselProgressGlow = Find<RectTransform>(progressBar.transform, "CarouselProgressGlow");
            carouselProgressPill = Find<RectTransform>(progressBar.transform, "CarouselProgressPill");

            UpdateCarouselProgressVisuals(progressBar.value);
        }

        void UpdateCarouselProgressVisuals(float value)
        {
            if (progressBar == null || carouselProgressPill == null) return;

            RectTransform progressRect = progressBar.transform as RectTransform;
            if (progressRect == null) return;

            float width = progressRect.rect.width;
            if (width <= 1f) width = progressRect.sizeDelta.x;
            if (width <= 1f) return;

            float pillWidth = carouselProgressPill.sizeDelta.x;
            float maxX = Mathf.Max(0f, (width - pillWidth) * 0.5f);
            float t = cardInstances.Count <= 1 ? 0.5f : Mathf.Clamp01(value);
            float x = Mathf.Lerp(-maxX, maxX, t);

            Vector2 pillPosition = carouselProgressPill.anchoredPosition;
            pillPosition.x = x;
            carouselProgressPill.anchoredPosition = pillPosition;

            if (carouselProgressGlow != null)
            {
                Vector2 glowPosition = carouselProgressGlow.anchoredPosition;
                glowPosition.x = x;
                carouselProgressGlow.anchoredPosition = glowPosition;
            }
        }

        void RefreshBottomProgress()
        {
            if (progressBar == null) return;

            bool visible = ShouldShowBottomProgress();
            if (progressBar.gameObject.activeSelf != visible)
                progressBar.gameObject.SetActive(visible);

            progressBar.value = visible ? CarouselPositionValue() : 0f;
            UpdateCarouselProgressVisuals(progressBar.value);
        }

        void SetApplyProgress(float value)
        {
            // Intentionally does not touch DownloadProgress: the strip between the
            // arrows is the carousel position indicator, never a download bar. Kept
            // so apply/download progress can never drive this strip; a future
            // dedicated download indicator can consume value separately.
            _ = value;
        }

        void AnimateBottomProgress()
        {
            if (progressBar == null || !progressBar.gameObject.activeInHierarchy) return;

            // The strip follows the focused card position only: first card = 0,
            // last card = 1, middle cards = index / (count - 1).
            float target = CarouselPositionValue();
            if (Mathf.Abs(progressBar.value - target) > 0.0001f)
                progressBar.value = target;
            UpdateCarouselProgressVisuals(progressBar.value);
        }

        void BindProfileIcon()
        {
            profileThumb = null;
            profileGlyph = null;
            profileGlyphDefaultSprite = null;

            Transform close = closeButton != null ? closeButton.transform : null;
            if (close == null && instance != null)
            {
                GameObject closeObject = FindGameObject(instance.transform, "CloseButton");
                if (closeObject != null) close = closeObject.transform;
            }
            if (close == null) return;

            Transform glyph = close.Find("Label");
            if (glyph == null) glyph = close.Find("Icon");
            if (glyph != null)
            {
                profileGlyph = glyph.GetComponent<Image>();
                if (profileGlyph == null) profileGlyph = glyph.GetComponentInChildren<Image>(true);
            }
            if (profileGlyph != null)
            {
                profileGlyphDefaultSprite = profileGlyph.sprite;
                profileGlyph.raycastTarget = false;
            }

            Transform thumb = close.Find("ProfileThumb");
            if (thumb == null) thumb = close.Find("PreviewThumb");
            if (thumb != null) profileThumb = thumb.GetComponent<Image>();
            // Older prefabs without a dedicated thumbnail node reuse the icon image as
            // the avatar slot so the profile icon still updates on selection.
            if (profileThumb == null) profileThumb = profileGlyph;
            if (profileThumb != null) profileThumb.raycastTarget = false;

            ResetProfileIcon();
        }

        void ResetProfileIcon()
        {
            if (profileGlyph != null)
            {
                profileGlyph.sprite = profileGlyphDefaultSprite;
                profileGlyph.color = Color.white;
                profileGlyph.preserveAspect = true;
                profileGlyph.gameObject.SetActive(true);
            }

            if (profileThumb != null && !ReferenceEquals(profileThumb, profileGlyph))
            {
                profileThumb.sprite = null;
                profileThumb.enabled = false;
                profileThumb.gameObject.SetActive(false);
            }
        }

        void UpdateProfileThumb()
        {
            if (profileThumb == null && profileGlyph == null) return;

            AvatarCardUI card = string.IsNullOrWhiteSpace(selectedId) ? null : FindCard(selectedId);
            Sprite thumb = card != null ? card.CurrentThumbnail : null;

            if (ReferenceEquals(profileThumb, profileGlyph))
            {
                if (profileGlyph == null) return;
                profileGlyph.sprite = thumb != null ? thumb : profileGlyphDefaultSprite;
                profileGlyph.color = thumb == null
                    ? Color.white
                    : ReferenceEquals(thumb, defaultThumbnail) ? new Color(1f, 1f, 1f, 0.35f) : Color.white;
                profileGlyph.preserveAspect = true;
                return;
            }

            if (thumb != null)
            {
                if (profileThumb != null)
                {
                    profileThumb.sprite = thumb;
                    profileThumb.color = ReferenceEquals(thumb, defaultThumbnail)
                        ? new Color(1f, 1f, 1f, 0.35f)
                        : Color.white;
                    profileThumb.preserveAspect = true;
                    profileThumb.enabled = true;
                    profileThumb.gameObject.SetActive(true);
                }
                if (profileGlyph != null) profileGlyph.gameObject.SetActive(false);
                return;
            }

            if (profileThumb != null)
            {
                profileThumb.sprite = null;
                profileThumb.enabled = false;
                profileThumb.gameObject.SetActive(false);
            }
            if (profileGlyph != null)
            {
                profileGlyph.sprite = profileGlyphDefaultSprite;
                profileGlyph.color = Color.white;
                profileGlyph.preserveAspect = true;
                profileGlyph.gameObject.SetActive(true);
            }
        }

        void CancelRefreshOperation()
        {
            try { activeCts?.Cancel(); } catch (ObjectDisposedException) { }
            activeCts = null;
        }

        void CancelDetailOperation()
        {
            try { detailCts?.Cancel(); } catch (ObjectDisposedException) { }
            detailCts = null;
        }

        void CancelApplyOperation()
        {
            try { applyCts?.Cancel(); } catch (ObjectDisposedException) { }
            applyCts = null;
        }

        void CancelImageDetailsOperation()
        {
            try { imageDetailsCts?.Cancel(); } catch (ObjectDisposedException) { }
            imageDetailsCts = null;
        }

        void CancelCatalogPageOperation()
        {
            try { catalogPageCts?.Cancel(); } catch (ObjectDisposedException) { }
            catalogPageCts = null;
            isLoadingCatalogPage = false;
        }

        void CancelAllOperations()
        {
            CancelRefreshOperation();
            CancelCatalogPageOperation();
            CancelDetailOperation();
            CancelApplyOperation();
            CancelImageDetailsOperation();
        }

        static void DestroySprite(Sprite sprite)
        {
            if (sprite == null) return;
            Texture2D texture = sprite.texture;
            DestroyRuntimeObject(sprite);
            if (texture != null) DestroyRuntimeObject(texture);
        }

        static void DestroyRuntimeObject(UnityEngine.Object target)
        {
            if (target == null) return;

            if (Application.isPlaying)
                UnityEngine.Object.Destroy(target);
            else
                UnityEngine.Object.DestroyImmediate(target);
        }

        static void DestroyComponent<T>(Component target) where T : Component
        {
            if (target == null) return;
            T component = target.GetComponent<T>();
            if (component == null) return;
            DestroyRuntimeObject(component);
        }

        void HideDetails()
        {
            if (detailsPanel != null)
                detailsPanel.SetActive(false);
        }

        AvatarCardUI FindCard(string productId)
        {
            foreach (AvatarCardUI card in cardInstances)
            {
                if (card != null && string.Equals(card.AvatarId, productId, StringComparison.Ordinal))
                    return card;
            }
            return null;
        }

        /// <summary>
        /// Shared cache folder used by both local selection and remote replication.
        /// One folder means the same product is downloaded once per client no matter
        /// whether it arrived from the selector or from another player's player_state.
        /// </summary>
        static string ResolveSharedAvatarCacheFolderName()
        {
            SkinAvatarConfig config = SkinAvatarConfig.Resolve();
            return config != null ? config.CacheFolderName : SkinAvatarConfig.DefaultCacheFolder;
        }

        /// <summary>
        /// Resolves the applier on the player root first, then on its children. Some
        /// player prefabs place the visual rig (and its applier) below the networked
        /// root; the selector and AvatarApplyService must support both layouts.
        /// </summary>
        static MetaAvatarApplier FindApplier(GameObject player)
        {
            if (player == null) return null;
            MetaAvatarApplier found = player.GetComponent<MetaAvatarApplier>();
            if (found != null) return found;
            found = player.GetComponentInChildren<MetaAvatarApplier>(true);
            return found != null ? found : player.GetComponentInParent<MetaAvatarApplier>();
        }

        /// <summary>Resolves the sync component on the player root first, then on its children.</summary>
        static MetaAvatarNetSync FindNetSync(GameObject player)
        {
            if (player == null) return null;
            MetaAvatarNetSync found = player.GetComponent<MetaAvatarNetSync>();
            if (found != null) return found;
            found = player.GetComponentInChildren<MetaAvatarNetSync>(true);
            if (found != null) return found;

            Transform parent = player.transform.parent;
            while (parent != null && parent.name != "Dedicated_Players_Root")
            {
                found = parent.GetComponent<MetaAvatarNetSync>();
                if (found != null) return found;
                parent = parent.parent;
            }
            return null;
        }

        /// <summary>
        /// Returns the real local player when one exists. The Grpc "Avatar Selector" scene
        /// is UI-only (no player is spawned there), so in Play Mode it falls back to a local
        /// preview host. That host keeps the normal download/cache/apply/persist pipeline
        /// working and saves the chosen product for the player spawned in the next scene.
        /// </summary>
        static GameObject ResolveLocalOrPreviewPlayer()
        {
            GameObject player = FindLocalPlayer();
            return player != null ? player : EnsurePreviewHost();
        }

        static bool IsPreviewHost(GameObject player)
        {
            return player != null &&
                   string.Equals(player.name, PreviewHostName, StringComparison.Ordinal);
        }

        static GameObject EnsurePreviewHost()
        {
            if (!Application.isPlaying) return null;
            if (previewHost != null) return previewHost;

            GameObject existing = GameObject.Find(PreviewHostName);
            if (existing != null)
            {
                previewHost = existing;
                EnsurePreviewHostComponents(existing);
                return existing;
            }

            GameObject host = new GameObject(PreviewHostName);
            GameObject skinPreview = GameObject.Find("Skin Preview");
            if (skinPreview != null)
            {
                host.transform.SetParent(skinPreview.transform, false);
                host.transform.localPosition = Vector3.zero;
                host.transform.localRotation = Quaternion.identity;
                host.transform.localScale = Vector3.one;
            }

            EnsurePreviewHostComponents(host);
            previewHost = host;
            Debug.Log("[MetaAvatarSelectorUI] No local player found; created preview host '" +
                      PreviewHostName + "' for the selector apply flow.");
            return host;
        }

        static void EnsurePreviewHostComponents(GameObject host)
        {
            if (host == null) return;

            Transform visual = host.transform.Find("Visual");
            if (visual == null)
            {
                GameObject visualObject = new GameObject("Visual");
                visualObject.transform.SetParent(host.transform, false);
            }

            if (host.GetComponent<MetaAvatarApplier>() == null &&
                host.GetComponentInChildren<MetaAvatarApplier>(true) == null)
                host.AddComponent<MetaAvatarApplier>();
        }

        static GameObject FindLocalPlayer()
        {
            GameObject root = GameObject.Find("Dedicated_Players_Root");
            if (root != null)
            {
                foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                {
                    if (child != root.transform &&
                        child.name.StartsWith("Local_Player_", StringComparison.Ordinal))
                        return child.gameObject;
                }
            }

            // Some runtime spawners place the local player outside Dedicated_Players_Root.
            // Preserve the established name convention before consulting network markers,
            // which can still be unset while a player is being initialized.
            var namedPlayers = UnityEngine.Object.FindObjectsByType<Transform>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (Transform candidate in namedPlayers)
                if (candidate != null && candidate.name.StartsWith("Local_Player_", StringComparison.Ordinal) &&
                    !IsPreviewHost(candidate.gameObject))
                    return candidate.gameObject;

            // Explicit player markers are authoritative even when the hierarchy uses a
            // different root or names the player below an intermediate container.
            var markers = UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var mb in markers)
            {
                if (mb is ILocalPlayerMarker marker && marker.IsLocalPlayer)
                    return ResolvePlayerRoot(mb.transform);
            }

            // MetaAvatarApplier already implements the project's marker/name-based
            // locality rules; use that authority instead of requiring a separate marker.
            var appliers = UnityEngine.Object.FindObjectsByType<MetaAvatarApplier>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (MetaAvatarApplier candidate in appliers)
                if (candidate != null && candidate.IsLocalPlayer && !IsPreviewHost(candidate.gameObject))
                    return ResolvePlayerRoot(candidate.transform);

            // Last resort: the UI-only selector scene's preview host.
            GameObject previewHost = GameObject.Find(PreviewHostName);
            return previewHost;
        }

        static GameObject ResolvePlayerRoot(Transform candidate)
        {
            if (candidate == null) return null;
            Transform current = candidate;
            while (current != null)
            {
                if (current.name.StartsWith("Local_Player_", StringComparison.Ordinal))
                    return current.gameObject;
                current = current.parent;
            }

            MetaAvatarApplier applier = candidate.GetComponentInParent<MetaAvatarApplier>();
            return applier != null ? applier.gameObject : candidate.gameObject;
        }

        static T Find<T>(Transform root, string name) where T : Component
        {
            if (root == null) return null;
            if (root.name == name)
                return root.GetComponent<T>();
            foreach (Transform child in root)
            {
                T result = Find<T>(child, name);
                if (result != null) return result;
            }
            return null;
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

        static GameObject FindGameObject(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root.gameObject;
            foreach (Transform child in root)
            {
                GameObject result = FindGameObject(child, name);
                if (result != null) return result;
            }
            return null;
        }
    }

    enum SelectorState { Loading, Empty, Error, Selected, Applying, Success }
}
