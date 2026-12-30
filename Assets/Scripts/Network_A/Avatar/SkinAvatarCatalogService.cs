using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Network_A.Avatar
{
    /// <summary>
    /// Dedicated SkinAvatar catalog flow (category/type id "skin_avatar_1").
    ///
    /// Reuses the verified Meta3D endpoints through <see cref="IMeta3dAvatarEndpoints"/>
    /// (implemented by the production <see cref="Meta3dAvatarApiClient"/>). No new endpoint
    /// is invented: the SkinAvatar product set is the verified /v1/avatars paginator
    /// (standalone character models), the detail endpoint is /v1/avatars/{id}, and the
    /// download URL is the deterministic {base}/v1/avatars/{id}/download ZIP endpoint.
    ///
    /// Contract behaviors (all covered by tests):
    ///   - Pagination aggregation with the config page size and page cap.
    ///   - Duplicate ids collapse; items without an id are skipped (invalid data tolerated).
    ///   - Zero items on HTTP 200 is a legitimate empty result (Ok, not an error).
    ///   - A failed later page keeps earlier pages loaded (partial success) when at least
    ///     one page succeeded; a failed first page is a hard failure.
    ///   - Cancellation-safe: every await point checks the token.
    ///   - Download URLs are only BUILT here (pure string work) — the model download itself
    ///     happens exclusively in SkinAvatarApplyFlow on explicit selection (lazy loading).
    /// </summary>
    public sealed class SkinAvatarCatalogService
    {
        readonly SkinAvatarConfig config;
        readonly IMeta3dAvatarEndpoints endpoints;
        readonly IMeta3dAvatarTokenProvider tokenProvider;

        public SkinAvatarConfig Config { get { return config; } }

        public SkinAvatarCatalogService(SkinAvatarConfig config, IMeta3dAvatarEndpoints endpoints, IMeta3dAvatarTokenProvider tokenProvider = null)
        {
            this.config = config ?? SkinAvatarConfig.Resolve();
            this.endpoints = endpoints;
            this.tokenProvider = tokenProvider;
        }

        /// <summary>Production factory: config + real client + scene token provider (if any).</summary>
        public static SkinAvatarCatalogService CreateDefault()
        {
            SkinAvatarConfig config = SkinAvatarConfig.Resolve();
            IMeta3dAvatarTokenProvider tokenProvider = UnityEngine.Object.FindFirstObjectByType<Meta3dAvatarTokenProvider>();
            var client = new Meta3dAvatarApiClient(config.baseUrl, tokenProvider, config.requestTimeoutSeconds);
            return new SkinAvatarCatalogService(config, client, tokenProvider);
        }

        /// <summary>The SkinAvatar category/type id (config override supported, default "skin_avatar_1").</summary>
        public string TypeId
        {
            get { return config != null ? config.TypeId : SkinAvatarConfig.DefaultTypeId; }
        }

        /// <summary>Normalized category filter passed to /v1/avatars. Null/empty = all avatar products.</summary>
        public string CategoryFilter
        {
            get
            {
                string slug = config != null ? config.categorySlug : null;
                return string.IsNullOrWhiteSpace(slug) ? null : slug.Trim();
            }
        }

        /// <summary>
        /// Aggregates the paginated /v1/avatars endpoint into the flat SkinAvatar product list.
        /// Returns Ok(list) with zero items when the API legitimately has no products.
        /// </summary>
        public async Task<ApiResult<List<AvatarCatalogEntry>>> GetProductsAsync(CancellationToken cancellationToken)
        {
            if (endpoints == null)
                return ApiResult<List<AvatarCatalogEntry>>.Fail("SkinAvatar endpoints are not configured.");

            int pageSize = config != null ? Mathf.Clamp(config.catalogPageSize, 1, 100) : 100;
            int maxPages = config != null ? Mathf.Clamp(config.catalogMaxPages, 1, 20) : 5;

            var entries = new List<AvatarCatalogEntry>(pageSize);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            int lastPage = 1;

            for (int page = 1; page <= maxPages; page++)
            {
                ApiResult<Meta3dAvatarPage> result = await endpoints.GetAvatarsAsync(CategoryFilter, page, pageSize, cancellationToken);
                if (!result.Success)
                {
                    if (entries.Count > 0)
                    {
                        // Partial success: keep what already loaded and report success.
                        Debug.LogWarning("[SkinAvatar] Product list page " + page + " failed (" +
                            result.Message + "); returning " + entries.Count + " products loaded so far.");
                        break;
                    }
                    return ApiResult<List<AvatarCatalogEntry>>.Fail(
                        result.Message ?? "SkinAvatar product list request failed.", result.StatusCode, result.Errors);
                }

                Meta3dAvatarPage pageData = result.Data;
                if (pageData != null && pageData.data != null)
                {
                    foreach (Meta3dAvatarListItem item in pageData.data)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.id)) continue; // invalid item: skipped
                        string id = item.id.Trim();
                        if (!seenIds.Add(id)) continue; // duplicate id: collapsed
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

                if (page == 1 && pageData != null)
                {
                    lastPage = Mathf.Max(1, pageData.last_page);
                    if (lastPage > maxPages)
                    {
                        Debug.LogWarning("[SkinAvatar] API reports " + lastPage +
                            " pages; capped at " + maxPages + " (catalogMaxPages).");
                    }
                }

                if (page >= lastPage) break; // end of paginator
            }

            // HTTP-200 with zero valid items is a legitimate empty catalog, not an error.
            return ApiResult<List<AvatarCatalogEntry>>.Ok(entries);
        }

        /// <summary>
        /// Resolves product metadata for ONE product id via GET /v1/avatars/{id}. The download
        /// URI is always the verified deterministic ZIP endpoint; never a fabricated field.
        /// </summary>
        public async Task<ApiResult<AvatarProductDetails>> GetProductDetailsAsync(string productId, CancellationToken cancellationToken)
        {
            if (endpoints == null)
                return ApiResult<AvatarProductDetails>.Fail("SkinAvatar endpoints are not configured.");

            if (string.IsNullOrWhiteSpace(productId))
                return ApiResult<AvatarProductDetails>.Fail("SkinAvatar product id is required.");

            ApiResult<Meta3dAvatarDetailData> product = await endpoints.GetAvatarDetailAsync(productId.Trim(), cancellationToken);
            if (!product.Success || product.Data == null)
                return ApiResult<AvatarProductDetails>.Fail(
                    product.Message ?? "SkinAvatar product detail is empty.", product.StatusCode, product.Errors);

            Meta3dAvatarDetailData item = product.Data;
            if (string.IsNullOrEmpty(item.id))
                return ApiResult<AvatarProductDetails>.Fail("SkinAvatar product detail is missing the product id.", product.StatusCode);

            string downloadUrl = BuildDownloadUrl(item.id);
            if (string.IsNullOrEmpty(downloadUrl))
                return ApiResult<AvatarProductDetails>.Fail("Could not build the SkinAvatar download URL for product " + item.id + ".");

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

        /// <summary>Deterministic verified download endpoint: {base}/v1/avatars/{id}/download (binary ZIP).</summary>
        public string BuildDownloadUrl(string productId)
        {
            if (endpoints == null || string.IsNullOrWhiteSpace(productId)) return null;
            return endpoints.BuildAvatarDownloadUrl(productId.Trim());
        }

        static string BuildDescription(Meta3dAvatarDetailData item)
        {
            var parts = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(item.category)) parts.Add("Category: " + item.category);
            if (!string.IsNullOrWhiteSpace(item.format)) parts.Add("Format: " + item.format);
            if (item.files != null && item.files.Count > 0)
                parts.Add(item.files.Count + " file(s)");
            if (item.attributes != null && item.attributes.Count > 0)
                parts.Add(item.attributes.Count + " attribute(s)");
            return parts.Count > 0 ? string.Join(" • ", parts) : string.Empty;
        }
    }
}
