using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Serialization;

namespace Network_A.Avatar
{
    ///* Production IMeta3dAvatarCatalog backed by the Meta3dAvatarApiClient (real API contract).
    ///*
    ///* Verified live contract (2026-11):
    ///*   GET /v1/avatars?page=N&limit=L&category=slug -> Laravel paginator of avatar products
    ///*       (id, name, thumbnail_url, category). limit <= 100 works; category slugs:
    ///*       woman, boy, man, girl, avatar.
    ///*   GET /v1/avatars/{id}   -> detail (attributes, tags, files). 404 = HTML body (handled).
    ///*   GET /v1/avatars/{id}/download -> binary ZIP; URL is deterministic from the base URL.
    ///*
    ///* Category: CategorySlug (Inspector) is sent as /v1/avatars?category=slug. Empty omits
    ///* the parameter (all avatars). It is never resolved from a hardcoded category name.
    ///*
    ///* GetAvatarProductsAsync() aggregates paginator pages (page 1..last_page, with a hard
    ///* safety cap) into one flat list. GetProductDetailsAsync() resolves one
    ///* avatar by ID and always produces the download URI from the verified endpoint.
    ///*
    ///* Download/cache/install remain owned by AvatarDownloadService / AvatarCacheService / AvatarApplyService.
    [DisallowMultipleComponent]
    [AddComponentMenu("Meta/Avatar/Meta3d Avatar Catalog")]
    public class Meta3dAvatarCatalog : MonoBehaviour, IMeta3dAvatarCatalog, IMeta3dAvatarPagedCatalog
    {
        [Header("API Configuration")]
        [Tooltip("Model3dAvatarConfig asset (baseUrl, page size, timeouts). Auto-resolved when empty.")]
        [SerializeField] private Model3dAvatarConfig config;

        [Header("Authentication")]
        [Tooltip("Scene token provider. If unset, the catalog finds Meta3dAvatarTokenProvider in the scene.")]
        [SerializeField] private MonoBehaviour tokenProvider;

        [Header("Catalog Category")]
        [Tooltip("API category slug used for avatar list requests (e.g. woman, avatar). Set in Inspector before Play. " +
                 "Example API slugs: woman, man, boy, girl, avatar, commercial. " +
                 "Leave empty to omit the category query parameter and load all avatars.")]
        [FormerlySerializedAs("categoryOverride")]
        [SerializeField] private string categorySlug = "";

        ///* Single source of truth for the category used by every catalog request.
        ///* Inspector value, trimmed; null when empty so GetAvatarsAsync omits the category
        ///* query parameter (all avatars). No category name is hardcoded anywhere else.
        public string CategorySlug
        {
            get { return NormalizeCategory(categorySlug); }
            set { categorySlug = NormalizeCategory(value); }
        }

        // Log the resolved category once per distinct value (not once per paginator page).
        private bool hasLoggedCategory;
        private string loggedCategorySlug;

        //* Production client. Can be replaced for unit tests via SetEndpointsForTesting so
        //* pagination can be exercised against canned pages without any network call.
        private IMeta3dAvatarEndpoints client;
        private bool clientPrepared;

        private IMeta3dAvatarEndpoints Client
        {
            get
            {
                EnsureClient();
                return client;
            }
        }

        private void Awake()
        {
            EnsureClient();
        }

        private void OnValidate()
        {
            if (config == null)
            {
                config = ResolveDefaultConfig();
            }
        }

        ///* Aggregates the paginated /v1/avatars endpoint into one flat catalog list.
        ///* Category comes from CategorySlug (Inspector); page size comes from Model3dAvatarConfig. The page count is
        ///* driven by the API's own last_page, so every reported page is fetched; a hard
        ///* safety cap (AbsoluteMaxPages) prevents infinite loops from invalid pagination
        ///* metadata. The catalogMaxPages config value is no longer a hard stop.
        public async Task<ApiResult<List<AvatarCatalogEntry>>> GetAvatarProductsAsync(CancellationToken cancellationToken)
        {
            var api = Client;
            if (api == null)
            {
                return ApiResult<List<AvatarCatalogEntry>>.Fail("Meta3dAvatarApiClient could not be created. Assign a Model3dAvatarConfig.");
            }

            var cfg = ResolveConfig();
            string categorySlug = ResolveCategorySlug();
            int pageSize = cfg != null ? Mathf.Clamp(cfg.catalogPageSize, 1, 100) : 100;

            // Hard safety cap: prevents infinite loops when pagination metadata is missing,
            // zero, negative, or absurdly large. The API's last_page drives the real count.
            const int AbsoluteMaxPages = 1000;

            var entries = new List<AvatarCatalogEntry>(pageSize);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            int lastPage = 1;
            int lastStatus = 0;
            int lastApiTotal = 0;
            int pagesRequested = 0;

            for (int page = 1; page <= lastPage && page <= AbsoluteMaxPages; page++)
            {
                pagesRequested++;
                ApiResult<Meta3dAvatarPage> result = await api.GetAvatarsAsync(categorySlug, page, pageSize, cancellationToken);
                // Ok() results do not carry a status code; a successful GET is HTTP 200.
                lastStatus = result.StatusCode != 0 ? result.StatusCode : (result.Success ? 200 : 0);
                if (!result.Success)
                {
                    if (entries.Count > 0)
                    {
                        // Partial result: keep what we already loaded and report success.
                        Debug.LogWarning("[Meta3dAvatarCatalog] Avatar list page " + page + " failed | category=" +
                            FormatCategory(categorySlug) + " | HTTP=" + result.StatusCode + " | " + result.Message +
                            "; returning " + entries.Count + " entries loaded so far.");
                        break;
                    }
                    Debug.LogWarning("[Meta3dAvatarCatalog] Avatar list request failed | category=" +
                        FormatCategory(categorySlug) + " | page=" + page + " | HTTP=" + result.StatusCode +
                        " | " + (result.Message ?? "Avatar list request failed."));
                    return ApiResult<List<AvatarCatalogEntry>>.Fail(
                        result.Message ?? "Avatar list request failed.", result.StatusCode, result.Errors);
                }

                Meta3dAvatarPage pageData = result.Data;
                if (pageData != null)
                {
                    lastApiTotal = pageData.total;
                    if (pageData.data != null)
                    {
                        foreach (Meta3dAvatarListItem item in pageData.data)
                        {
                            if (item == null || string.IsNullOrWhiteSpace(item.id)) continue;
                            string id = item.id.Trim();
                            if (!seenIds.Add(id)) continue;
                            entries.Add(new AvatarCatalogEntry
                            {
                                ProductId = id,
                                DisplayName = string.IsNullOrWhiteSpace(item.name) ? id : item.name,
                                ThumbnailUri = string.IsNullOrWhiteSpace(item.thumbnail_url)
                                    ? null
                                    : Model3dStorageUrlResolver.Resolve(item.thumbnail_url)
                            });
                        }
                    }

                    if (page == 1)
                    {
                        int reported = pageData.last_page;
                        // Trust the API's page count when it is sane; otherwise stop after page 1
                        // so missing/inconsistent pagination metadata cannot loop forever.
                        lastPage = (reported >= 1 && reported <= AbsoluteMaxPages) ? reported : 1;
                    }
                }

                if (page >= lastPage) break; // reached the end of the paginator
            }

            if (entries.Count == 0)
            {
                Debug.LogWarning("[Meta3dAvatarCatalog] Avatar list is empty | category=" +
                    FormatCategory(categorySlug) + " | HTTP=" + lastStatus + " | apiTotal=" + lastApiTotal +
                    " | pagesRequested=" + pagesRequested +
                    " | Check CategorySlug against GET /v1/categories (examples: woman, avatar, commercial).");
            }

            // An HTTP-200 response with zero items is a legitimate "no avatars" outcome,
            // not an error: surface Ok(empty) so the UI can show its Empty state.
            return ApiResult<List<AvatarCatalogEntry>>.Ok(entries);
        }

        ///* Fetches ONE paginator page of the avatar list. Used by the selector for lazy,
        ///* on-demand card loading; GetAvatarProductsAsync() remains the eager full-list API.
        public async Task<ApiResult<AvatarCatalogPage>> GetAvatarProductsPageAsync(int page, CancellationToken cancellationToken)
        {
            var api = Client;
            if (api == null)
            {
                return ApiResult<AvatarCatalogPage>.Fail("Meta3dAvatarApiClient could not be created. Assign a Model3dAvatarConfig.");
            }

            var cfg = ResolveConfig();
            string categorySlug = ResolveCategorySlug();
            int pageSize = cfg != null ? Mathf.Clamp(cfg.catalogPageSize, 1, 100) : 100;
            int requestedPage = Mathf.Max(1, page);
            const int AbsoluteMaxPages = 1000;

            ApiResult<Meta3dAvatarPage> result = await api.GetAvatarsAsync(categorySlug, requestedPage, pageSize, cancellationToken);
            if (!result.Success)
            {
                return ApiResult<AvatarCatalogPage>.Fail(result.Message ?? "Avatar list request failed.", result.StatusCode, result.Errors);
            }

            var catalogPage = new AvatarCatalogPage
            {
                CurrentPage = requestedPage,
                LastPage = requestedPage,
                Total = 0
            };
            Meta3dAvatarPage pageData = result.Data;
            if (pageData != null)
            {
                catalogPage.CurrentPage = pageData.current_page > 0 ? pageData.current_page : requestedPage;
                int reportedLastPage = pageData.last_page >= 1 ? pageData.last_page : catalogPage.CurrentPage;
                catalogPage.LastPage = Mathf.Min(reportedLastPage, AbsoluteMaxPages);
                catalogPage.Total = pageData.total;
                if (pageData.data != null)
                {
                    var seenIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (Meta3dAvatarListItem item in pageData.data)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.id)) continue;
                        string id = item.id.Trim();
                        if (!seenIds.Add(id)) continue;
                        catalogPage.Entries.Add(new AvatarCatalogEntry
                        {
                            ProductId = id,
                            DisplayName = string.IsNullOrWhiteSpace(item.name) ? id : item.name,
                            ThumbnailUri = string.IsNullOrWhiteSpace(item.thumbnail_url)
                                ? null
                                : Model3dStorageUrlResolver.Resolve(item.thumbnail_url)
                        });
                    }
                }
            }

            return ApiResult<AvatarCatalogPage>.Ok(catalogPage);
        }

        ///* Resolves avatar details for one product ID via GET /v1/avatars/{id}.
        ///* The download URI is always the verified deterministic endpoint
        ///* {base}/v1/avatars/{id}/download (binary ZIP), regardless of any advertised formats.
        public async Task<ApiResult<AvatarProductDetails>> GetProductDetailsAsync(string productId, CancellationToken cancellationToken)
        {
            var api = Client;
            if (api == null)
            {
                return ApiResult<AvatarProductDetails>.Fail("Meta3dAvatarApiClient could not be created. Assign a Model3dAvatarConfig.");
            }

            if (string.IsNullOrWhiteSpace(productId))
            {
                return ApiResult<AvatarProductDetails>.Fail("Product ID is required.");
            }

            ApiResult<Meta3dAvatarDetailData> product = await api.GetAvatarDetailAsync(productId, cancellationToken);
            if (!product.Success || product.Data == null)
            {
                return ApiResult<AvatarProductDetails>.Fail(product.Message ?? "Product detail is empty.", product.StatusCode, product.Errors);
            }

            Meta3dAvatarDetailData item = product.Data;
            string downloadUrl = api.BuildAvatarDownloadUrl(item.id);
            if (string.IsNullOrEmpty(downloadUrl))
            {
                return ApiResult<AvatarProductDetails>.Fail("Could not build download URL for avatar " + item.id + ".");
            }

            return ApiResult<AvatarProductDetails>.Ok(new AvatarProductDetails
            {
                ProductId = item.id,
                DisplayName = string.IsNullOrWhiteSpace(item.name) ? item.id : item.name,
                Description = BuildDescription(item),
                PreviewImageUri = string.IsNullOrWhiteSpace(item.thumbnail_url)
                    ? null
                    : Model3dStorageUrlResolver.Resolve(item.thumbnail_url),
                DownloadUri = downloadUrl,
                Version = string.IsNullOrWhiteSpace(item.format) ? string.Empty : item.format
            });
        }

        static string BuildDescription(Meta3dAvatarDetailData item)
        {
            var parts = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(item.category)) parts.Add("Category: " + item.category);
            if (!string.IsNullOrWhiteSpace(item.format)) parts.Add("Format: " + item.format);
            if (item.files != null && item.files.Count > 0)
            {
                long totalSize = 0;
                foreach (Meta3dFileItem f in item.files)
                {
                    if (f != null) totalSize += f.size;
                }
                parts.Add(item.files.Count + " file(s)" + (totalSize > 0 ? ", " + FormatSize(totalSize) : ""));
            }
            if (item.attributes != null && item.attributes.Count > 0)
            {
                var lines = new List<string>(item.attributes.Count);
                foreach (Meta3dAttributeItem attr in item.attributes)
                {
                    if (attr != null && !string.IsNullOrWhiteSpace(attr.name))
                        lines.Add(attr.name + (string.IsNullOrWhiteSpace(attr.value) ? "" : ": " + attr.value));
                }
                if (lines.Count > 0) parts.Add(string.Join("\n", lines));
            }
            return parts.Count > 0 ? string.Join(" • ", parts) : string.Empty;
        }

        static string FormatSize(long bytes)
        {
            double b = bytes;
            if (b >= 1024.0 * 1024.0) return (b / (1024.0 * 1024.0)).ToString("0.#") + " MB";
            if (b >= 1024.0) return (b / 1024.0).ToString("0.#") + " KB";
            return bytes + " B";
        }

        static string NormalizeCategory(string slug)
        {
            if (string.IsNullOrWhiteSpace(slug)) return null;
            return slug.Trim();
        }

        ///* Resolves the category slug used for catalog requests. The Inspector field
        ///* CategorySlug is the single source of truth; no category name is hardcoded.
        ///* Empty means "omit the category query parameter" (all avatars).
        public string ResolveCategorySlug()
        {
            string slug = CategorySlug;
            if (!hasLoggedCategory || !string.Equals(loggedCategorySlug, slug, StringComparison.Ordinal))
            {
                hasLoggedCategory = true;
                loggedCategorySlug = slug;
                Debug.Log("[Meta3dAvatarCatalog] Avatar category resolved | slug=" + FormatCategory(slug) +
                    " | source=Inspector (Meta3dAvatarCatalog.CategorySlug)" +
                    (string.IsNullOrEmpty(slug)
                        ? " | query=category omitted (all avatars)"
                        : " | query=category=" + slug));
            }
            return slug;
        }

        static string FormatCategory(string slug)
        {
            return string.IsNullOrWhiteSpace(slug) ? "<all>" : "'" + slug.Trim() + "'";
        }

        private void EnsureClient()
        {
            if (clientPrepared && client != null) return;

            if (config == null)
            {
                config = ResolveDefaultConfig();
            }

            if (config == null)
            {
                clientPrepared = true;
                client = null;
                Debug.LogWarning("[Meta3dAvatarCatalog] Model3dAvatarConfig could not be resolved. Create one via Assets ▸ Create ▸ Network_A ▸ Avatar ▸ Model3dAvatarConfig.");
                return;
            }

            IMeta3dAvatarTokenProvider provider = ResolveTokenProvider();
            client = new Meta3dAvatarApiClient(config.baseUrl, provider, config.requestTimeoutSeconds);
            clientPrepared = true;
        }

        private Model3dAvatarConfig ResolveDefaultConfig()
        {
            return Model3dAvatarConfig.Resolve();
        }

        private Model3dAvatarConfig ResolveConfig()
        {
            if (config != null) return config;
            config = ResolveDefaultConfig();
            return config;
        }

        private IMeta3dAvatarTokenProvider ResolveTokenProvider()
        {
            if (tokenProvider != null) return tokenProvider as IMeta3dAvatarTokenProvider;
            var found = UnityEngine.Object.FindFirstObjectByType<Meta3dAvatarTokenProvider>();
            return found;
        }

        ///* Test-only seam: inject a canned IMeta3dAvatarEndpoints so pagination can be
        ///* exercised against canned pages without any network call. Null restores the
        ///* production Meta3dAvatarApiClient on the next EnsureClient call.
        public void SetEndpointsForTesting(IMeta3dAvatarEndpoints endpoints)
        {
            client = endpoints;
            clientPrepared = endpoints != null;
        }
    }
}
