using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;
using TMPro;
using RTLTMPro;

namespace Network_A.Avatar
{
    /// <summary>
    /// Dedicated SkinAvatar selector UI (category/type id "skin_avatar_1").
    ///
    /// Completely separate from the standard <see cref="MetaAvatarSelectorUI"/> flow:
    ///   - The catalog is <see cref="SkinAvatarCatalogService"/> over the verified /v1/avatars
    ///     paginator; cards are built for EXACTLY the valid API items (no local-skin card,
    ///     no card-count hardcoding, duplicates collapsed).
    ///   - Browsing (open, list retrieval, card generation, thumbnail preview images,
    ///     scrolling) never downloads a 3D model. The model download happens ONLY on an
    ///     explicit per-card Select through <see cref="SkinAvatarApplyFlow"/> (lazy loading).
    ///   - After a successful apply the selection is committed through the existing
    ///     <see cref="MetaAvatarNetSync.CommitSelectedProductId"/> (same path as the
    ///     standard AvatarSelectFlow); no new network fields are introduced.
    ///   - Grid layout is a 2-column <see cref="GridLayoutGroup"/> — unlike
    ///     MetaAvatarSelectorUI.ConfigureCarousel, the vertical list is NEVER re-imposed.
    ///   - Loading / Empty / Error / Applying / Success states via named overlays
    ///     ("OverlayLoading/Empty/Error/Success"), resolved by NAME like the standard UI.
    ///   - Reopen safety: every open rebuilds the catalog and clears all cards first, so
    ///     cards can never duplicate; per-card thumbnail requests are cancelled on Hide.
    /// </summary>
    [DisallowMultipleComponent]
    public class SkinAvatarSelectorUI : MonoBehaviour
    {
        public static SkinAvatarSelectorUI Instance { get; private set; }

        public const string LogPrefix = "[SkinAvatarSelectorUI]";

        [Header("SkinAvatar Selector")]
        [Tooltip("Mobile panel prefab (built by Tools ▸ Meta ▸ SkinAvatar ▸ Build SkinAvatar Selector Prefab). " +
                 "Contains its own Canvas; the instance is created disabled and shown by ShowAsync.")]
        [SerializeField] GameObject panelPrefab;

        [Tooltip("Optional placeholder sprite for cards/previews before real thumbnails load.")]
        [SerializeField] Sprite defaultThumbnail;

        [Tooltip("SkinAvatar configuration asset. Empty falls back to SkinAvatarConfig.Resolve().")]
        [SerializeField] SkinAvatarConfig config;

        GameObject instance;
        RectTransform grid;
        ScrollRect scrollRect;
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
        RTLTextMeshPro overErrorMsg;
        RTLTextMeshPro overEmptyMsg;
        RTLTextMeshPro overSuccessMsg;
        Image previewThumb;
        RTLTextMeshPro previewName;
        TMP_Text previewBadge;
        Slider progressBar;

        // Card fonts derived from the baked panel texts (BindChildren): Persian name/label
        // font from StatusText, latin id font from PreviewBadge.
        TMP_FontAsset rtlCardFont;
        TMP_FontAsset latinCardFont;

        readonly List<AvatarCatalogEntry> products = new List<AvatarCatalogEntry>();
        readonly List<SkinAvatarCardController> cards = new List<SkinAvatarCardController>();
        readonly HashSet<Sprite> downloadedSprites = new HashSet<Sprite>();
        readonly Dictionary<string, CancellationTokenSource> thumbnailCtsMap = new Dictionary<string, CancellationTokenSource>();

        CancellationTokenSource refreshCts;
        CancellationTokenSource applyCts;

        SkinAvatarConfig runtimeConfig;
        SkinAvatarCatalogService runtimeCatalog;
        string selectedProductId;
        int showGeneration;
        int applyOperationGeneration;
        bool isBusy;
        bool isApplying;
        bool autoCloseOnConfirm = true;

        // Thumbnail image limits to protect mobile memory (same caps as the standard selector).
        const int MaxImageBytes = 4 * 1024 * 1024;
        const int ImageTimeoutSeconds = 15;

        // Shared runtime fallback sprite (one Texture2D + one Sprite per session).
        static Texture2D defaultThumbnailTexture;
        static Sprite defaultThumbnailSprite;

        // ------------------------------------------------------------------ test surfaces

        /// <summary>Resolved SkinAvatar configuration (serialized asset wins, else Resolve()).</summary>
        public SkinAvatarConfig Config
        {
            get
            {
                if (runtimeConfig != null) return runtimeConfig;
                if (config != null) return config;
                runtimeConfig = SkinAvatarConfig.Resolve();
                return runtimeConfig;
            }
        }

        /// <summary>Test surface: injects an explicit configuration (wins over serialized).</summary>
        public void SetConfig(SkinAvatarConfig value)
        {
            runtimeConfig = value;
        }

        /// <summary>Test/launcher surface: injects the panel prefab (wins over serialized when set).</summary>
        public void SetPanelPrefab(GameObject prefab)
        {
            panelPrefab = prefab;
        }

        /// <summary>
        /// The SkinAvatar catalog. An injected service (SetCatalog / ShowAsync) wins; otherwise
        /// one is built lazily from Config + the production Meta3dAvatarApiClient.
        /// </summary>
        public SkinAvatarCatalogService Catalog
        {
            get
            {
                if (runtimeCatalog != null) return runtimeCatalog;
                SkinAvatarConfig cfg = Config;
                IMeta3dAvatarTokenProvider tokenProvider = UnityEngine.Object.FindFirstObjectByType<Meta3dAvatarTokenProvider>();
                var client = new Meta3dAvatarApiClient(cfg.baseUrl, tokenProvider, cfg.requestTimeoutSeconds);
                runtimeCatalog = new SkinAvatarCatalogService(cfg, client, tokenProvider);
                return runtimeCatalog;
            }
        }

        /// <summary>Test surface: injects a catalog (typically backed by fake endpoints in tests).</summary>
        public void SetCatalog(SkinAvatarCatalogService catalog)
        {
            runtimeCatalog = catalog;
        }

        /// <summary>Current cards (one per valid API item; read-only view for tests/diagnostics).</summary>
        public IReadOnlyList<SkinAvatarCardController> Cards
        {
            get { return cards; }
        }

        /// <summary>Currently highlighted product id (null until a card is clicked).</summary>
        public string SelectedProductId
        {
            get { return selectedProductId; }
        }

        /// <summary>True while the catalog is loading or a selection is in flight.</summary>
        public bool IsBusy
        {
            get { return isBusy || isApplying; }
        }

        /// <summary>The live panel instance (null until the first ShowAsync).</summary>
        public GameObject PanelInstance
        {
            get { return instance; }
        }

        // ------------------------------------------------------------------ lifecycle

        void Awake()
        {
            if (Instance != null && Instance != this)
            {
                SafeDestroy(gameObject);
                return;
            }

            Instance = this;
            if (Application.isPlaying) DontDestroyOnLoad(gameObject);
            if (defaultThumbnail == null)
                defaultThumbnail = CreateDefaultThumbnail();
        }

        void OnDestroy()
        {
            CancelAllOperations();
            // Cards first so nothing renders the shared sprite after release.
            ClearCards();
            if (Instance == this)
            {
                Instance = null;
                ReleaseDefaultThumbnail();
            }
        }

        /// <summary>Opens the selector (fire-and-forget entry point for Buttons/launchers).</summary>
        public void OpenSelector()
        {
#pragma warning disable CS4014
            ShowAsync();
#pragma warning restore CS4014
        }

        /// <summary>
        /// Shows the selector and (re)loads the SkinAvatar catalog. The panel instance is
        /// created disabled and only activated here, so nothing flashes before this call.
        /// </summary>
        public async Task ShowAsync(SkinAvatarCatalogService catalog = null, bool closeOnConfirm = true)
        {
            int myGeneration = ++showGeneration;
            CancelAllOperations();

            EnsureInstance();
            if (instance == null) return;

            if (catalog != null) runtimeCatalog = catalog;
            autoCloseOnConfirm = closeOnConfirm;

            instance.SetActive(true);
            selectedProductId = null;

            ConfigureGrid();
            await RefreshAsync();
            if (myGeneration != showGeneration) return;
        }

        /// <summary>
        /// Hides the selector: cancels every in-flight operation (refresh, apply, thumbnails),
        /// clears all cards and resets the state so a reopen starts clean (no duplicate cards).
        /// </summary>
        public void Hide()
        {
            if (instance == null) return;
            ++showGeneration;
            ++applyOperationGeneration;
            CancelAllOperations();
            instance.SetActive(false);
            ClearCards();
            SetState(SkinAvatarSelectorState.Selected);
            SetStatus(string.Empty);
            if (progressBar != null) progressBar.value = 0f;
            if (previewThumb != null) previewThumb.sprite = DefaultThumb;
            if (previewName != null) previewName.text = string.Empty;
            if (previewBadge != null) previewBadge.gameObject.SetActive(false);
            selectedProductId = null;
            products.Clear();
            isBusy = false;
            isApplying = false;
        }

        void EnsureInstance()
        {
            if (instance != null) return;
            if (panelPrefab == null)
            {
                Debug.LogError(LogPrefix + " SkinAvatar panel prefab is not assigned. " +
                               "Run 'Tools ▸ Meta ▸ SkinAvatar ▸ Build SkinAvatar Selector Prefab' and wire it on this component.");
                return;
            }

            instance = Instantiate(panelPrefab);
            instance.name = "SkinAvatarSelector_Panel";
            instance.SetActive(false);
            BindChildren(instance.transform);
        }

        // ------------------------------------------------------------------ binding

        void BindChildren(Transform root)
        {
            grid = Find<RectTransform>(root, "Grid");
            scrollRect = Find<ScrollRect>(root, "ScrollRect");
            statusText = Find<RTLTextMeshPro>(root, "StatusText");
            selectButton = Find<Button>(root, "SelectButton");
            cancelButton = Find<Button>(root, "CancelButton");
            closeButton = Find<Button>(root, "CloseButton");
            backButton = Find<Button>(root, "BackButton");
            retryButton = Find<Button>(root, "RetryButton");
            overLoading = FindGameObject(root, "OverlayLoading");
            overLoadingText = Find<RTLTextMeshPro>(overLoading != null ? overLoading.transform : root, "TitleText");
            overEmpty = FindGameObject(root, "OverlayEmpty");
            overError = FindGameObject(root, "OverlayError");
            overSuccess = FindGameObject(root, "OverlaySuccess");
            overErrorMsg = Find<RTLTextMeshPro>(overError != null ? overError.transform : root, "MessageText");
            overEmptyMsg = Find<RTLTextMeshPro>(overEmpty != null ? overEmpty.transform : root, "MessageText");
            overSuccessMsg = Find<RTLTextMeshPro>(overSuccess != null ? overSuccess.transform : root, "MessageText");
            previewThumb = Find<Image>(root, "PreviewThumb");
            previewName = Find<RTLTextMeshPro>(root, "PreviewName");
            previewBadge = Find<TMP_Text>(root, "PreviewBadge");
            progressBar = Find<Slider>(root, "DownloadProgress");

            // Card fonts derived from the baked panel texts.
            rtlCardFont = statusText != null ? statusText.font : null;
            latinCardFont = previewBadge != null ? previewBadge.font : null;

            // Bake RTL shaping once per open (idempotent; required for static labels).
            foreach (RTLTextMeshPro rtlText in root.GetComponentsInChildren<RTLTextMeshPro>(true))
                rtlText.UpdateText();

            var missing = new List<string>();
            if (grid == null) missing.Add("Grid");
            if (scrollRect == null) missing.Add("ScrollRect");
            if (statusText == null) missing.Add("StatusText");
            if (selectButton == null) missing.Add("SelectButton");
            if (cancelButton == null) missing.Add("CancelButton");
            if (closeButton == null) missing.Add("CloseButton");
            if (missing.Count > 0)
                Debug.LogError(LogPrefix + " Panel prefab is incomplete. Missing required references: " + string.Join(", ", missing));

            ConfigureGrid();
            ClearButtonListeners();
            if (selectButton != null) selectButton.onClick.AddListener(OnConfirmApplySelected);
            if (cancelButton != null) cancelButton.onClick.AddListener(Hide);
            if (closeButton != null) closeButton.onClick.AddListener(Hide);
            if (backButton != null) backButton.onClick.AddListener(Hide);
            if (retryButton != null) retryButton.onClick.AddListener(OnRetry);
        }

        void ClearButtonListeners()
        {
            if (selectButton != null) selectButton.onClick.RemoveListener(OnConfirmApplySelected);
            if (cancelButton != null) cancelButton.onClick.RemoveListener(Hide);
            if (closeButton != null) closeButton.onClick.RemoveListener(Hide);
            if (backButton != null) backButton.onClick.RemoveListener(Hide);
            if (retryButton != null) retryButton.onClick.RemoveListener(OnRetry);
        }

        void OnRetry()
        {
#pragma warning disable CS4014
            ShowAsync();
#pragma warning restore CS4014
        }

        // ------------------------------------------------------------------ grid (2 columns)

        /// <summary>
        /// Enforces the SkinAvatar grid: a 2-column GridLayoutGroup. Unlike the standard
        /// selector, NO vertical list is ever re-imposed here; conflicting single-axis
        /// layout groups left by a legacy prefab are removed.
        /// </summary>
        void ConfigureGrid()
        {
            if (grid == null) return;

            var horizontal = grid.GetComponent<HorizontalLayoutGroup>();
            if (horizontal != null) SafeDestroy(horizontal);
            var vertical = grid.GetComponent<VerticalLayoutGroup>();
            if (vertical != null) SafeDestroy(vertical);

            var layout = grid.GetComponent<GridLayoutGroup>();
            if (layout == null)
            {
                layout = grid.gameObject.AddComponent<GridLayoutGroup>();
            }
            layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            layout.constraintCount = 2;
            layout.spacing = new Vector2(16f, 16f);
            layout.padding = new RectOffset(16, 16, 16, 16);
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.cellSize = ComputeCellSize();

            var fitter = grid.GetComponent<ContentSizeFitter>();
            if (fitter == null) fitter = grid.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            grid.anchorMin = new Vector2(0f, 1f);
            grid.anchorMax = new Vector2(1f, 1f);
            grid.pivot = new Vector2(0.5f, 1f);
            grid.offsetMin = Vector2.zero;
            grid.offsetMax = Vector2.zero;

            if (scrollRect != null)
            {
                scrollRect.horizontal = false;
                scrollRect.vertical = true;
                scrollRect.movementType = ScrollRect.MovementType.Elastic;
                scrollRect.inertia = true;

                RectTransform viewport = Find<RectTransform>(scrollRect.transform, "Viewport");
                if (viewport != null)
                {
                    if (grid.parent == scrollRect.transform)
                        grid.SetParent(viewport, false);
                    scrollRect.viewport = viewport;
                    scrollRect.content = grid;
                }
                else
                {
                    scrollRect.content = grid;
                }
            }
        }

        /// <summary>2-column cell size from the live grid width (reference fallback 1032px).</summary>
        Vector2 ComputeCellSize()
        {
            float width = grid != null ? grid.rect.width : 0f;
            if (width <= 1f) width = 1032f; // 1080 reference canvas minus side margins
            const float spacing = 16f;
            const float padding = 16f;
            float cellX = Mathf.Max(120f, (width - padding * 2f - spacing) / 2f);
            float cellY = Mathf.Round(cellX * 1.30f);
            return new Vector2(cellX, cellY);
        }

        // ------------------------------------------------------------------ catalog refresh

        async Task RefreshAsync()
        {
            CancelRefreshOperation();
            refreshCts = new CancellationTokenSource();
            CancellationToken token = refreshCts.Token;
            CancellationTokenSource myCts = refreshCts;
            int generation = showGeneration;
            products.Clear();
            SetState(SkinAvatarSelectorState.Loading);

            isBusy = true;
            try
            {
                if (AvatarApiDevMode.IsEnabled)
                {
                    ProceedWithoutModels();
                    return;
                }

                SkinAvatarCatalogService catalog = Catalog;
                if (catalog == null)
                {
                    SetState(SkinAvatarSelectorState.Error, "SkinAvatar catalog is not configured.");
                    return;
                }

                ApiResult<List<AvatarCatalogEntry>> result = await catalog.GetProductsAsync(token);
                if (token.IsCancellationRequested) return;
                if (generation != showGeneration) return;

                if (!result.Success)
                {
                    if (AvatarApiDevMode.IsEnabled)
                    {
                        ProceedWithoutModels();
                        return;
                    }
                    SetState(SkinAvatarSelectorState.Error,
                        result.Message ?? "Could not load SkinAvatar products. Check the connection and try again.");
                    return;
                }

                if (result.Data != null)
                {
                    foreach (AvatarCatalogEntry item in result.Data)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.ProductId)) continue; // invalid: skipped
                        if (products.Exists(existing => string.Equals(existing.ProductId, item.ProductId, StringComparison.Ordinal)))
                            continue; // duplicate: collapsed
                        products.Add(item);
                    }
                }

                // Cards == exactly the valid API items (no local-skin card, no hardcoding).
                RenderCards(products);
                SetState(products.Count == 0
                    ? SkinAvatarSelectorState.Empty
                    : SkinAvatarSelectorState.Selected);
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested) return;
                SetStatus("SkinAvatar product list request cancelled.");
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
                SetState(SkinAvatarSelectorState.Error, "SkinAvatar product list request failed: " + ex.Message);
            }
            finally
            {
                if (ReferenceEquals(refreshCts, myCts) && !token.IsCancellationRequested)
                {
                    isBusy = false;
                    UpdateButtons();
                }
                if (ReferenceEquals(refreshCts, myCts)) refreshCts = null;
                myCts.Dispose();
            }
        }

        void ProceedWithoutModels()
        {
            Debug.Log(AvatarApiDevMode.SkipLogMessage);
            RenderCards(products);
            SetState(SkinAvatarSelectorState.Empty);
        }

        // ------------------------------------------------------------------ cards

        /// <summary>
        /// Builds the card grid from the given entries. Public production + test surface:
        /// cards are created for EXACTLY the valid items (null/id-less entries skipped,
        /// duplicate ids collapsed), no local-skin card, no card-count hardcoding.
        /// Every previous card is cleared first, so re-calling can never duplicate cards.
        /// Returns the number of cards created. Thumbnails are only fetched in Play Mode
        /// (Edit Mode tests never touch the network from this method).
        /// </summary>
        public int RenderCards(IList<AvatarCatalogEntry> entries, RectTransform gridOverride = null)
        {
            ClearCards();
            RectTransform target = grid != null ? grid : gridOverride;
            if (target == null) return 0;

            int added = 0;
            if (entries != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (AvatarCatalogEntry entry in entries)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.ProductId)) continue;
                    string productId = entry.ProductId.Trim();
                    if (!seen.Add(productId)) continue;

                    SkinAvatarCardController card = SkinAvatarCardController.Create(
                        target, productId, rtlCardFont, latinCardFont, DefaultThumb);
                    if (card == null) continue;

                    card.Bind(entry);
                    card.CardSelected += OnCardBodyClicked;
                    card.SelectRequested += OnCardSelectRequested;
                    cards.Add(card);
                    added++;

                    BeginThumbnailLoad(entry, card);
                }
            }

            SetCardsLocked(isApplying);
            ApplySelectionVisuals();
            return added;
        }

        /// <summary>Thumbnail preview images only — lazy, capped, cancellable, Play Mode only.</summary>
        void BeginThumbnailLoad(AvatarCatalogEntry entry, SkinAvatarCardController card)
        {
            if (entry == null || card == null) return;
            if (string.IsNullOrWhiteSpace(entry.ThumbnailUri)) return;
            if (!Application.isPlaying) return; // Edit Mode tests never fetch preview images
            if (thumbnailCtsMap.ContainsKey(entry.ProductId)) return;

            var cts = new CancellationTokenSource();
            thumbnailCtsMap[entry.ProductId] = cts;
#pragma warning disable CS4014
            LoadThumbnailAsync(entry.ThumbnailUri, card, cts, entry.ProductId);
#pragma warning restore CS4014
        }

        async Task LoadThumbnailAsync(string url, SkinAvatarCardController card, CancellationTokenSource cts, string productId)
        {
            CancellationToken token = cts.Token;
            UnityWebRequest request = null;
            Sprite createdSprite = null;
            try
            {
                string resolvedUrl = Model3dStorageUrlResolver.Resolve(url);
                request = UnityWebRequestTexture.GetTexture(resolvedUrl);
                request.timeout = ImageTimeoutSeconds;
                UnityWebRequestAsyncOperation operation = request.SendWebRequest();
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
                Image target = card != null ? card.Thumbnail : null;
                if (target == null || request.result != UnityWebRequest.Result.Success)
                {
                    if (request.result != UnityWebRequest.Result.Success)
                        Debug.LogWarning(LogPrefix + " Thumbnail request failed for product " + productId + ": " + request.error);
                    return;
                }

                Texture2D texture = DownloadHandlerTexture.GetContent(request);
                if (texture == null) return;

                if (texture.width * texture.height > MaxImageBytes / 4)
                {
                    Debug.LogWarning(LogPrefix + " Thumbnail too large for product " + productId +
                                     " (" + texture.width + "x" + texture.height + "); discarding.");
                    SafeDestroy(texture);
                    return;
                }

                if (card == null || token.IsCancellationRequested)
                {
                    SafeDestroy(texture);
                    return;
                }

                createdSprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                downloadedSprites.Add(createdSprite);
                card.SetThumbnailSprite(createdSprite);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Debug.LogWarning(LogPrefix + " Thumbnail load error for product " + productId + ": " + ex.Message);
            }
            finally
            {
                if (request != null) request.Dispose();

                if (createdSprite != null && !downloadedSprites.Contains(createdSprite))
                    DestroySprite(createdSprite);

                if (thumbnailCtsMap.TryGetValue(productId, out CancellationTokenSource existing) && existing == cts)
                    thumbnailCtsMap.Remove(productId);

                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                cts.Dispose();
            }
        }

        void ClearCards()
        {
            foreach (var kvp in thumbnailCtsMap)
            {
                try { kvp.Value.Cancel(); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
            thumbnailCtsMap.Clear();

            foreach (SkinAvatarCardController card in cards)
            {
                if (card == null) continue;
                card.CardSelected -= OnCardBodyClicked;
                card.SelectRequested -= OnCardSelectRequested;
                SafeDestroy(card.gameObject);
            }
            cards.Clear();

            foreach (Sprite sprite in downloadedSprites)
                DestroySprite(sprite);
            downloadedSprites.Clear();
        }

        void SetCardsLocked(bool locked)
        {
            foreach (SkinAvatarCardController card in cards)
            {
                if (card != null) card.SetInteractable(!locked);
            }
        }

        SkinAvatarCardController FindCard(string productId)
        {
            foreach (SkinAvatarCardController card in cards)
            {
                if (card != null && string.Equals(card.ProductId, productId, StringComparison.Ordinal))
                    return card;
            }
            return null;
        }

        // ------------------------------------------------------------------ selection

        void OnCardBodyClicked(SkinAvatarCardController card)
        {
            if (card == null || isApplying) return;
            SelectCard(card.ProductId);
        }

        void OnCardSelectRequested(SkinAvatarCardController card)
        {
            if (card == null) return;
#pragma warning disable CS4014
            ApplyProductAsync(card.ProductId);
#pragma warning restore CS4014
        }

        /// <summary>Global Select button: applies the currently highlighted card.</summary>
        void OnConfirmApplySelected()
        {
            if (string.IsNullOrWhiteSpace(selectedProductId)) return;
#pragma warning disable CS4014
            ApplyProductAsync(selectedProductId);
#pragma warning restore CS4014
        }

        void SelectCard(string productId)
        {
            selectedProductId = productId;
            ApplySelectionVisuals();
            UpdatePreview();
            UpdateButtons();
            SetStatus("محصول انتخاب شد. برای اعمال، دکمه «انتخاب» را بزنید.");
        }

        void ApplySelectionVisuals()
        {
            foreach (SkinAvatarCardController card in cards)
            {
                if (card == null) continue;
                card.SetSelected(!string.IsNullOrEmpty(selectedProductId) &&
                                 string.Equals(card.ProductId, selectedProductId, StringComparison.Ordinal));
            }
        }

        void UpdatePreview()
        {
            SkinAvatarCardController card = string.IsNullOrEmpty(selectedProductId) ? null : FindCard(selectedProductId);
            if (previewName != null)
            {
                string name = card != null && card.Entry != null && !string.IsNullOrWhiteSpace(card.Entry.DisplayName)
                    ? card.Entry.DisplayName
                    : selectedProductId ?? string.Empty;
                previewName.text = name;
            }
            if (previewThumb != null)
            {
                Sprite cardSprite = card != null && card.Thumbnail != null ? card.Thumbnail.sprite : null;
                previewThumb.sprite = cardSprite != null ? cardSprite : DefaultThumb;
            }
            if (previewBadge != null) previewBadge.gameObject.SetActive(card != null);
        }

        // ------------------------------------------------------------------ apply (lazy model download)

        /// <summary>
        /// The ONLY path that downloads a SkinAvatar model: product details (version +
        /// verified download URL) → SkinAvatarApplyFlow.SelectAndApplyAsync (cache reuse →
        /// selected-asset download → ZIP verify/extract → FBX/GLB import → apply) →
        /// MetaAvatarNetSync.CommitSelectedProductId. Every failure keeps the previous
        /// avatar and reports an error state; duplicate button events are rejected.
        /// </summary>
        async Task ApplyProductAsync(string productId)
        {
            if (string.IsNullOrWhiteSpace(productId)) return;
            if (isApplying)
            {
                SetStatus("یک اسکین در حال اعمال است. لطفاً صبر کنید.");
                return;
            }
            if (isBusy)
            {
                SetStatus("فهرست محصولات در حال بارگذاری است. لطفاً صبر کنید.");
                return;
            }

            int generation = showGeneration;
            int operation = ++applyOperationGeneration;

            // Player + component validation BEFORE any network work.
            GameObject player = FindLocalPlayer();
            if (player == null)
            {
                SetState(SkinAvatarSelectorState.Error, "بازیکن محلی پیدا نشد. اعمال اسکین غیرفعال است.");
                return;
            }
            if (player.GetComponent<MetaAvatarApplier>() == null)
            {
                SetState(SkinAvatarSelectorState.Error, "MetaAvatarApplier روی بازیکن محلی یافت نشد.");
                return;
            }
            MetaAvatarNetSync netSync = player.GetComponent<MetaAvatarNetSync>();
            SkinAvatarConfig cfg = Config;
            bool allowLocalOnly = cfg != null && cfg.allowLocalOnlyApply;
            if (!allowLocalOnly && netSync == null)
            {
                SetState(SkinAvatarSelectorState.Error, "MetaAvatarNetSync روی بازیکن محلی یافت نشد. اعمال غیرفعال است.");
                return;
            }

            SkinAvatarCatalogService catalog = Catalog;
            if (catalog == null)
            {
                SetState(SkinAvatarSelectorState.Error, "SkinAvatar catalog is not configured.");
                return;
            }

            isApplying = true;
            isBusy = true;
            SetCardsLocked(true);
            UpdateButtons();

            CancelApplyOperation();
            applyCts = new CancellationTokenSource();
            CancellationTokenSource myCts = applyCts;
            CancellationToken token = myCts.Token;

            try
            {
                SetState(SkinAvatarSelectorState.Applying);
                if (progressBar != null)
                {
                    progressBar.value = 0f;
                    progressBar.gameObject.SetActive(true);
                }
                var progress = new Progress<float>(value =>
                {
                    if (!token.IsCancellationRequested && progressBar != null)
                        progressBar.value = Mathf.Clamp01(value);
                });

                // Product details: the version + verified deterministic download URL.
                ApiResult<AvatarProductDetails> detailsResult = await catalog.GetProductDetailsAsync(productId, token);
                if (token.IsCancellationRequested) return;
                if (operation != applyOperationGeneration || generation != showGeneration) return;

                if (!detailsResult.Success || detailsResult.Data == null)
                {
                    SetState(SkinAvatarSelectorState.Error,
                        detailsResult.Message ?? "Could not load the SkinAvatar product details.");
                    return;
                }

                AvatarProductDetails details = detailsResult.Data;

                // Product ID consistency: details must match the selected product.
                if (!string.IsNullOrWhiteSpace(details.ProductId) &&
                    !string.Equals(details.ProductId, productId, StringComparison.Ordinal))
                {
                    SetState(SkinAvatarSelectorState.Error,
                        "Product ID mismatch: selected '" + productId + "', details returned '" + details.ProductId + "'.");
                    return;
                }

                if (string.IsNullOrWhiteSpace(details.DownloadUri))
                {
                    SetState(SkinAvatarSelectorState.Error, "The product response did not provide a model download URL.");
                    return;
                }

                // Lazy selection: cache reuse → download (selected asset ONLY) → ZIP
                // verify/extract → import → apply. The previous visual stays until success.
                bool applied = await SkinAvatarApplyFlow.SelectAndApplyAsync(
                    player,
                    productId,
                    details.Version,
                    details.DownloadUri,
                    cfg.CacheFolderName,
                    token,
                    progress);

                if (token.IsCancellationRequested) return;
                if (operation != applyOperationGeneration || generation != showGeneration) return;

                if (!applied)
                {
                    string reason = SkinAvatarApplyFlow.LastFailureMessage;
                    SetState(SkinAvatarSelectorState.Error,
                        string.IsNullOrWhiteSpace(reason)
                            ? "دانلود یا واردکردن مدل ناموفق بود. اسکین قبلی حفظ شد. دوباره تلاش کنید."
                            : "اعمال اسکین ناموفق بود: " + reason + " اسکین قبلی حفظ شد. دوباره تلاش کنید.");
                    return;
                }

                // Multiplayer commit: the SAME path as the standard AvatarSelectFlow.
                if (netSync != null)
                {
                    netSync.CommitSelectedProductId(productId, details.Version);
                    SetState(SkinAvatarSelectorState.Success, "اسکین انتخاب‌شده اعمال و همگام‌سازی شد.");
                }
                else
                {
                    SetState(SkinAvatarSelectorState.Success, "اسکین اعمال شد (همگام‌سازی شبکه در دسترس نیست).");
                }

                if (autoCloseOnConfirm) await CloseAfterSuccess(generation);
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested && generation == showGeneration)
                    SetStatus("اعمال اسکین لغو شد.");
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && generation == showGeneration && operation == applyOperationGeneration)
                    SetState(SkinAvatarSelectorState.Error, "SkinAvatar apply failed: " + ex.Message);
            }
            finally
            {
                if (ReferenceEquals(applyCts, myCts)) applyCts = null;
                try { myCts.Cancel(); } catch (ObjectDisposedException) { }
                myCts.Dispose();

                if (operation == applyOperationGeneration)
                {
                    isApplying = false;
                    isBusy = false;
                    SetCardsLocked(false);
                    UpdateButtons();
                }
            }
        }

        async Task CloseAfterSuccess(int generation)
        {
            await Task.Delay(800);
            if (generation != showGeneration) return;
            Hide();
        }

        // ------------------------------------------------------------------ state / status

        void SetStatus(string text)
        {
            if (statusText != null) statusText.text = text;
        }

        void SetState(SkinAvatarSelectorState state, string message = null)
        {
            if (overLoading != null) overLoading.SetActive(state == SkinAvatarSelectorState.Loading || state == SkinAvatarSelectorState.Applying);
            if (overEmpty != null) overEmpty.SetActive(state == SkinAvatarSelectorState.Empty);
            if (overError != null) overError.SetActive(state == SkinAvatarSelectorState.Error);
            if (overSuccess != null) overSuccess.SetActive(state == SkinAvatarSelectorState.Success);
            if (overLoadingText != null)
                overLoadingText.text = state == SkinAvatarSelectorState.Applying
                    ? "در حال دریافت و اعمال اسکین..."
                    : "در حال بارگذاری...";
            if (progressBar != null)
            {
                if (state == SkinAvatarSelectorState.Loading) progressBar.value = 0f;
                progressBar.gameObject.SetActive(state == SkinAvatarSelectorState.Loading || state == SkinAvatarSelectorState.Applying);
            }

            // Only overwrite the baked overlay texts when a real message was supplied.
            if (overErrorMsg != null && state == SkinAvatarSelectorState.Error && !string.IsNullOrEmpty(message))
                overErrorMsg.text = message;
            if (overEmptyMsg != null && state == SkinAvatarSelectorState.Empty && !string.IsNullOrEmpty(message))
                overEmptyMsg.text = message;
            if (overSuccessMsg != null && state == SkinAvatarSelectorState.Success && !string.IsNullOrEmpty(message))
                overSuccessMsg.text = message;
            if (!string.IsNullOrEmpty(message)) SetStatus(message);
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool busy = isBusy || isApplying;
            bool hasSelection = !string.IsNullOrEmpty(selectedProductId);
            if (selectButton != null) selectButton.interactable = !busy && hasSelection;
            SetCardsLocked(isApplying);
        }

        void CancelRefreshOperation()
        {
            try { refreshCts?.Cancel(); } catch (ObjectDisposedException) { }
            refreshCts = null;
        }

        void CancelApplyOperation()
        {
            try { applyCts?.Cancel(); } catch (ObjectDisposedException) { }
            applyCts = null;
        }

        void CancelAllOperations()
        {
            CancelRefreshOperation();
            CancelApplyOperation();
            foreach (var kvp in thumbnailCtsMap)
            {
                try { kvp.Value.Cancel(); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
            thumbnailCtsMap.Clear();
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Placeholder sprite for cards/previews: serialized asset wins, else the shared runtime sprite.</summary>
        public Sprite DefaultThumb
        {
            get
            {
                if (defaultThumbnail != null) return defaultThumbnail;
                if (defaultThumbnailSprite == null) CreateDefaultThumbnail();
                return defaultThumbnailSprite;
            }
        }

        /// <summary>
        /// Fallback placeholder sprite (Unity 6 removed the builtin "UI/Skin/UISprite.psd").
        /// ONE Texture2D + ONE Sprite per session, shared by every card/preview; released
        /// only when the real singleton is destroyed.
        /// </summary>
        static Sprite CreateDefaultThumbnail()
        {
            if (defaultThumbnailSprite != null) return defaultThumbnailSprite;

            const int size = 64;
            const int corner = 10;
            Texture2D texture = null;
            try
            {
                texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = "SkinAvatarSelectorDefaultThumbnail",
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
                    SafeDestroy(texture);
                    texture = null;
                    Debug.LogError(LogPrefix + " Sprite.Create returned null for the default thumbnail sprite.");
                    return null;
                }

                sprite.name = "SkinAvatarSelectorDefaultThumbnail";
                defaultThumbnailTexture = texture;
                texture = null; // ownership moved to the static fields
                defaultThumbnailSprite = sprite;
                return sprite;
            }
            catch (Exception ex)
            {
                if (texture != null)
                {
                    SafeDestroy(texture);
                    texture = null;
                }
                Debug.LogError(LogPrefix + " Creating the default thumbnail sprite failed: " + ex.Message);
                return null;
            }
        }

        static void ReleaseDefaultThumbnail()
        {
            if (defaultThumbnailSprite != null)
            {
                SafeDestroy(defaultThumbnailSprite);
                defaultThumbnailSprite = null;
            }
            if (defaultThumbnailTexture != null)
            {
                SafeDestroy(defaultThumbnailTexture);
                defaultThumbnailTexture = null;
            }
        }

        static void DestroySprite(Sprite sprite)
        {
            if (sprite == null) return;
            Texture2D texture = sprite.texture;
            SafeDestroy(sprite);
            if (texture != null) SafeDestroy(texture);
        }

        /// <summary>
        /// Destroy that is valid in BOTH Play and Edit Mode (tests): runtime uses the
        /// deferred Destroy, Edit Mode uses DestroyImmediate.
        /// </summary>
        public static void SafeDestroy(UnityEngine.Object target)
        {
            if (target == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEngine.Object.DestroyImmediate(target);
                return;
            }
#endif
            UnityEngine.Object.Destroy(target);
        }

        /// <summary>
        /// Local player discovery (same contract as MetaAvatarSelectorUI): child with the
        /// "Local_Player_" prefix under "Dedicated_Players_Root", else any ILocalPlayerMarker.
        /// </summary>
        static GameObject FindLocalPlayer()
        {
            GameObject root = GameObject.Find("Dedicated_Players_Root");
            if (root != null)
            {
                foreach (Transform child in root.transform)
                {
                    if (child.name.StartsWith("Local_Player_", StringComparison.Ordinal))
                        return child.gameObject;
                }
            }

            var markers = UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var mb in markers)
            {
                if (mb is ILocalPlayerMarker marker && marker.IsLocalPlayer)
                    return mb.gameObject;
            }
            return null;
        }

        static T Find<T>(Transform root, string name) where T : Component
        {
            if (root == null) return null;
            if (root.name == name) return root.GetComponent<T>();
            foreach (Transform child in root)
            {
                T result = Find<T>(child, name);
                if (result != null) return result;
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

    /// <summary>SkinAvatar selector states (mirrors the standard SelectorState).</summary>
    public enum SkinAvatarSelectorState { Loading, Empty, Error, Selected, Applying, Success }
}
