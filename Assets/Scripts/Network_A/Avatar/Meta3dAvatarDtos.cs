using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Network_A.Avatar
{
    ///* DTOs for the Meta3D avatar API (https://dev-world-3d.metarang.com/model3d-api/v1).
    ///*
    ///* Real API shapes verified live (2026-11, OpenAPI spec + HTTP probes):
    ///*
    ///*   GET /v1/avatars?page=N&limit=L&category=slug
    ///*     -> { "data": { "data": [ { "id": "1422", "name": "...", "thumbnail_url": "...", "category": "woman" } ],
    ///*                    "current_page": 1, "last_page": 3, "per_page": 24, "total": 60,
    ///*                    "next_page_url": "...", "prev_page_url": null } }
    ///*
    ///*   GET /v1/avatars/{id}
    ///*     -> { "data": { "id": "1422", "name": "...", "thumbnail_url": "...", "category": "woman",
    ///*                    "format": "...", "file_size": 123, "attributes": [ { "id": 1, "name": "...", "slug": "...", "value": "..." } ],
    ///*                    "tags": [ "..." ], "files": [ { "name": "...", "size": 123, "format": "..." } ] } }
    ///*     Note: 404 responses return an HTML body (not JSON) and must be tolerated.
    ///*
    ///*   GET /v1/categories
    ///*     -> { "data": [ { "id": 3, "name": "Woman", "slug": "woman", "products_count": 12 } ] }
    ///*
    ///*   GET /v1/avatars/{id}/download
    ///*     -> binary ZIP archive (application/zip, Content-Disposition attachment).
    ///*
    ///*   Legacy /user/assets/* endpoints require HTTP Basic auth and are NOT used by this pipeline.

    // ---------------------------------------------------------------- real API DTOs

    [Serializable]
    public class Meta3dAvatarListItem
    {
        public string id;
        public string name;
        public string thumbnail_url;
        public string category;
    }

    ///* Laravel paginator payload for /v1/avatars.
    [Serializable]
    public class Meta3dAvatarPage
    {
        public List<Meta3dAvatarListItem> data;
        public int current_page;
        public int last_page;
        public int per_page;
        public int total;
        public string next_page_url;
        public string prev_page_url;
    }

    [Serializable]
    public class Meta3dAvatarListEnvelope
    {
        public Meta3dAvatarPage data;
        public string message;
    }

    [Serializable]
    public class Meta3dAttributeItem
    {
        public int id;
        public string name;
        public string slug;
        public string value;
    }

    [Serializable]
    public class Meta3dFileItem
    {
        public string name;
        public long size;
        public string format;
    }

    [Serializable]
    public class Meta3dAvatarDetailData
    {
        public string id;
        public string name;
        public string thumbnail_url;
        public string category;
        public string format;
        public long file_size;
        public List<Meta3dAttributeItem> attributes;
        public List<string> tags;
        public List<Meta3dFileItem> files;
    }

    [Serializable]
    public class Meta3dAvatarDetailEnvelope
    {
        public Meta3dAvatarDetailData data;
        public string message;
    }

    [Serializable]
    public class Meta3dCategoryItem
    {
        public int id;
        public string name;
        public string slug;
        public int products_count;
    }

    [Serializable]
    public class Meta3dCategoryListEnvelope
    {
        public List<Meta3dCategoryItem> data;
        public string message;
    }

    // ---------------------------------------------------------------- error envelope

    ///* Error envelope shape: { "message": "string", "errors": { "field": ["string"] } }
    ///* (Unity's JsonUtility cannot deserialize Dictionary fields; 'errors' is only surfaced
    ///* through the raw body string on ApiResult.Errors.)
    [Serializable]
    public class Meta3dApiEnvelope
    {
        public string message;
    }

    // ---------------------------------------------------------------- application-facing models

    ///* Legacy UI-facing product item (AvatarCardView / AvatarDetailModalController /
    ///* AvatarSelectPanelController bind to this).
    [Serializable]
    public class AvatarProductItem
    {
        public string id;
        public string title;
        public string name;
        public string thumbnailUrl;
        public string imageUrl;
        public string description;
        public string downloadUrl;
        public string modelUrl;
        public string bundleUrl;
        public string version;
        public string category;
        public string[] tags;
        public long updatedAtUnix;
        public Dictionary<string, string> metadata;
    }

    [Serializable]
    public class AvatarCatalogEntry
    {
        public string ProductId;
        public string DisplayName;
        public string ThumbnailUri;
    }

    [Serializable]
    public class AvatarProductDetails
    {
        public string ProductId;
        public string DisplayName;
        public string Description;
        public string PreviewImageUri;
        public string DownloadUri;
        public string Version;
    }

    public interface IMeta3dAvatarCatalog
    {
        // Implementations own their Inspector-configured category and verified response mapping; no category ID is supplied by the UI.
        Task<ApiResult<List<AvatarCatalogEntry>>> GetAvatarProductsAsync(CancellationToken cancellationToken);
        Task<ApiResult<AvatarProductDetails>> GetProductDetailsAsync(string productId, CancellationToken cancellationToken);
    }

    /// <summary>One paginator page of avatar catalog entries (lazy card loading).</summary>
    public class AvatarCatalogPage
    {
        public List<AvatarCatalogEntry> Entries = new List<AvatarCatalogEntry>();
        public int CurrentPage;
        public int LastPage;
        public int Total;
    }

    /// <summary>
    /// Optional paged catalog contract. The selector uses it to request one page at a time
    /// (visible/selected cards on demand). Catalogs that do not implement it keep using
    /// GetAvatarProductsAsync().
    /// </summary>
    public interface IMeta3dAvatarPagedCatalog
    {
        Task<ApiResult<AvatarCatalogPage>> GetAvatarProductsPageAsync(int page, CancellationToken cancellationToken);
    }

    ///* Parsed result from API — success flag + optional error message.
    public struct ApiResult<T>
    {
        public bool Success;
        public T Data;
        public string Message;
        public string Errors;
        public int StatusCode;

        public static ApiResult<T> Ok(T data) => new ApiResult<T> { Success = true, Data = data };
        public static ApiResult<T> Fail(string message, int statusCode = 0, string errors = null) =>
            new ApiResult<T> { Success = false, Message = message, StatusCode = statusCode, Errors = errors };
    }
}
