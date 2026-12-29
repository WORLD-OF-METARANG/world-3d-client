using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Network_A.Avatar
{
    ///* Main avatar selection panel controller.
    ///* Manages card list, detail modal, and select flow.
    ///* Lives in separate prefab under UI/AvatarSelect/ — NOT under player spawn root.
    [RequireComponent(typeof(Canvas))]
    public class AvatarSelectPanelController : MonoBehaviour
    {
        [Header("UI References")]
        ScrollRect scrollRect;
        Transform gridContent;
        GameObject cardPrefab;
        AvatarDetailModalController detailModal;
        Text loadingText;
        Text errorText;

        [Header("API")]
        string apiBaseUrl = Model3dAvatarConfig.DefaultBaseUrl;
        int catalogPageSize = 100;
        int catalogMaxPages = 5;

        [Header("State")]
        List<AvatarCardView> cards = new List<AvatarCardView>();
        List<AvatarProductItem> products = new List<AvatarProductItem>();
        CancellationTokenSource activeCts;

        public event Action<AvatarProductItem> OnProductSelected;
        public event Action OnPanelClose;

        void Awake()
        {
            if (scrollRect != null && scrollRect.content == null)
                scrollRect.content = gridContent as RectTransform;
        }

        void OnEnable()
        {
            _ = LoadProductsAsync();
        }

        void OnDisable()
        {
            activeCts?.Cancel();
            activeCts?.Dispose();
            activeCts = null;
        }

        ///* Fetch the paginated avatar list from the real API and bind cards.
        async Task LoadProductsAsync()
        {
            if (products.Count > 0) return; // already loaded

            if (AvatarApiDevMode.IsEnabled)
            {
                Debug.Log(AvatarApiDevMode.SkipLogMessage);
                BindCards();
                return;
            }

            SetLoading(true);
            activeCts = new CancellationTokenSource();

            try
            {
                var config = Model3dAvatarConfig.Resolve();
                if (config != null)
                {
                    apiBaseUrl = config.baseUrl;
                    catalogPageSize = Mathf.Clamp(config.catalogPageSize, 1, 100);
                    catalogMaxPages = Mathf.Clamp(config.catalogMaxPages, 1, 20);
                }

                var tokenProvider = GameObject.FindFirstObjectByType<Meta3dAvatarTokenProvider>();
                var client = new Meta3dAvatarApiClient(apiBaseUrl, tokenProvider);

                // Same single source of truth as the main selector flow: the category selected
                // in the Inspector on Meta3dAvatarCatalog.CategorySlug. When no catalog is in
                // the scene, CategorySlug is null and the API returns all avatars.
                string categorySlug = ResolveInspectorCategorySlug();
                Debug.Log("[AvatarSelectPanelController] Avatar category resolved | slug=" +
                    (string.IsNullOrWhiteSpace(categorySlug) ? "<all>" : "'" + categorySlug + "'") +
                    " | source=" + (string.IsNullOrWhiteSpace(categorySlug)
                        ? "no Meta3dAvatarCatalog in scene; category omitted"
                        : "Inspector (Meta3dAvatarCatalog.CategorySlug)"));

                products.Clear();
                int lastPage = 1;

                for (int page = 1; page <= catalogMaxPages; page++)
                {
                    var result = await client.GetAvatarsAsync(
                        string.IsNullOrWhiteSpace(categorySlug) ? null : categorySlug.Trim(),
                        page, catalogPageSize, activeCts.Token);
                    if (!result.Success)
                    {
                        if (products.Count == 0)
                        {
                            if (AvatarApiDevMode.IsEnabled)
                            {
                                break;
                            }
                            SetError(result.Message ?? "Failed to load avatars");
                            return;
                        }
                        break; // keep partial results from earlier pages
                    }

                    var pageData = result.Data;
                    if (pageData.data != null)
                    {
                        foreach (var item in pageData.data)
                        {
                            if (item == null || string.IsNullOrWhiteSpace(item.id)) continue;
                            if (products.Exists(p => p.id == item.id)) continue;
                            products.Add(new AvatarProductItem
                            {
                                id = item.id,
                                title = item.name,
                                name = item.name,
                                thumbnailUrl = Model3dStorageUrlResolver.Resolve(item.thumbnail_url),
                                category = item.category,
                                description = ""
                            });
                        }
                    }

                    if (page == 1) lastPage = Mathf.Max(1, pageData.last_page);
                    if (page >= lastPage) break;
                }

                BindCards();
                SetLoading(false);
            }
            catch (OperationCanceledException)
            {
                // Cancelled — ignore
            }
            catch (Exception ex)
            {
                if (AvatarApiDevMode.IsEnabled)
                {
                    BindCards();
                    SetLoading(false);
                    return;
                }
                SetError("Error: " + ex.Message);
            }
        }

        static string ResolveInspectorCategorySlug()
        {
            Meta3dAvatarCatalog catalog = UnityEngine.Object.FindFirstObjectByType<Meta3dAvatarCatalog>(
                FindObjectsInactive.Include);
            return catalog != null ? catalog.CategorySlug : null;
        }

        void BindCards()
        {
            if (cardPrefab == null || gridContent == null)
            {
                SetError("UI references not assigned");
                return;
            }

            // Clear existing cards
            foreach (var card in cards)
            {
                if (card != null) Destroy(card.transform.parent == null ? card : card.transform.parent);
            }
            cards.Clear();

            foreach (var product in products)
            {
                var cardGo = Instantiate(cardPrefab, gridContent.transform, false);
                var card = cardGo.GetComponent<AvatarCardView>();
                if (card != null)
                {
                    card.Bind(product);
                    card.OnCardClick += OnCardClicked;
                    cards.Add(card);
                }
            }

            errorText.enabled = false;
            errorText.text = "";
        }

        void OnCardClicked(AvatarCardView card)
        {
            if (card == null) return;
            var product = products.FirstOrDefault(p => p.id == card.ProductId);
            if (product != null)
                ShowDetail(product);
        }

        void ShowDetail(AvatarProductItem product)
        {
            if (detailModal == null || product == null) return;
            detailModal.Show(product);
            detailModal.OnSelectRequested += OnDetailSelect;
            detailModal.OnCloseRequested += OnDetailClose;
        }

        void OnDetailSelect(AvatarProductItem product)
        {
            OnProductSelected?.Invoke(product);
            detailModal.OnSelectRequested -= OnDetailSelect;
            detailModal.OnCloseRequested -= OnDetailClose;
        }

        void OnDetailClose()
        {
            detailModal.OnCloseRequested -= OnDetailClose;
        }

        void SetLoading(bool loading)
        {
            if (loadingText != null)
            {
                loadingText.enabled = loading;
                loadingText.text = loading ? "Loading avatars..." : "";
            }
            if (scrollRect != null)
                scrollRect.enabled = !loading;
        }

        void SetError(string message)
        {
            if (errorText != null)
            {
                errorText.enabled = true;
                errorText.text = message;
            }
            SetLoading(false);
        }

        ///* Public API: close the panel.
        public void Close()
        {
            OnPanelClose?.Invoke();
            enabled = false;
        }

        ///* Public API: refresh the product list.
        public void Refresh()
        {
            products.Clear();
            _ = LoadProductsAsync();
        }
    }
}