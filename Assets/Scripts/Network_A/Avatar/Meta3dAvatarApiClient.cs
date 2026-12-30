using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Network_A.Avatar
{
    ///* HTTP client for the Meta3D avatar API (https://dev-world-3d.metarang.com/model3d-api/).
    ///*
    ///* Dev bypass / Dev Login only bypasses *application* authentication; it never
    ///* installs a same-origin /model3d gateway on the game origin. The Dev avatar
    ///* flow additionally skips avatar catalog/download requests entirely (see
    ///* AvatarApiDevMode). Editor and production builds keep the configured direct base URL (https://dev-world-3d.metarang.com/model3d-api/).
    ///*
    ///* Contract verified live against the production server (2026-11) from the published
    ///* OpenAPI spec (https://api.model3d.ir/docs/openapi.yaml) plus HTTP probes:
    ///*   GET /v1/categories       -> { data: [ { id, name, slug, products_count } ] }
    ///*   GET /v1/avatars          -> Laravel paginator { data: { data: [...], current_page, last_page, per_page, total, ... } }
    ///*      query: page (1-based), limit (<= 100), category (slug; optional)
    ///*   GET /v1/avatars/{id}     -> { data: { id, name, thumbnail_url, category, format, file_size, attributes, tags, files } }
    ///*      404 returns an HTML body (not JSON) — tolerated explicitly.
    ///*   GET /v1/avatars/{id}/download  -> binary ZIP (application/zip)
    ///*
    ///* Public endpoints need no auth; an optional Bearer token is attached when a token
    ///* provider is available (harmless; legacy /user/assets/* Basic-auth endpoints are not used).
    ///* Endpoint surface used by SkinAvatarCatalogService (SkinAvatar flow). Implemented by
    ///* Meta3dAvatarApiClient; kept as a separate seam so dedicated flows can substitute a
    ///* test double without touching the production client.
    public interface IMeta3dAvatarEndpoints
    {
        Task<ApiResult<Meta3dAvatarPage>> GetAvatarsAsync(string categorySlug, int page, int limit, CancellationToken ct = default);
        Task<ApiResult<Meta3dAvatarDetailData>> GetAvatarDetailAsync(string avatarId, CancellationToken ct = default);
        string BuildAvatarDownloadUrl(string avatarId);
    }

    public class Meta3dAvatarApiClient : IMeta3dAvatarEndpoints
    {
        readonly string baseUrl;
        readonly IMeta3dAvatarTokenProvider tokenProvider;
        readonly int timeoutSeconds;

        public string BaseUrl => baseUrl;

        public Meta3dAvatarApiClient(string baseUrl, IMeta3dAvatarTokenProvider tokenProvider, int timeoutSeconds = 30)
        {
            string requestedBaseUrl = string.IsNullOrWhiteSpace(baseUrl)
                ? Model3dAvatarConfig.DefaultBaseUrl
                : baseUrl.TrimEnd('/');
            this.baseUrl = AvatarApiEndpointResolver.ResolveBaseUrl(requestedBaseUrl);
            this.tokenProvider = tokenProvider;
            this.timeoutSeconds = Mathf.Clamp(timeoutSeconds, 5, 600);
            Debug.Log("[AvatarApi] baseUrl=" + this.baseUrl);
        }

        // ---------------------------------------------------------------- endpoints

        ///* GET /v1/categories — avatar category list (verified slugs: woman, boy, man, girl, avatar, ...).
        public async Task<ApiResult<List<Meta3dCategoryItem>>> GetCategoriesAsync(CancellationToken ct = default)
        {
            var result = await GetAsync<Meta3dCategoryListEnvelope>("/v1/categories", ct);
            if (!result.Success)
                return ApiResult<List<Meta3dCategoryItem>>.Fail(result.Message, result.StatusCode, result.Errors);

            var data = result.Data?.data;
            if (data == null || data.Count == 0)
                return ApiResult<List<Meta3dCategoryItem>>.Fail("Empty category list response", result.StatusCode);

            return ApiResult<List<Meta3dCategoryItem>>.Ok(data);
        }

        ///* GET /v1/avatars?category=&page=&limit= — one paginator page of avatar products.
        ///* categorySlug: null/empty = all avatars. page is 1-based. limit is clamped to [1,100].
        public async Task<ApiResult<Meta3dAvatarPage>> GetAvatarsAsync(string categorySlug, int page, int limit, CancellationToken ct = default)
        {
            page = Mathf.Max(1, page);
            limit = Mathf.Clamp(limit, 1, 100);

            var sb = new StringBuilder("/v1/avatars?page=").Append(page).Append("&limit=").Append(limit);
            if (!string.IsNullOrWhiteSpace(categorySlug))
                sb.Append("&category=").Append(UnityWebRequest.EscapeURL(categorySlug.Trim()));

            var result = await GetAsync<Meta3dAvatarListEnvelope>(sb.ToString(), ct);
            if (!result.Success)
                return ApiResult<Meta3dAvatarPage>.Fail(result.Message, result.StatusCode, result.Errors);

            var data = result.Data?.data;
            if (data == null || data.data == null)
                return ApiResult<Meta3dAvatarPage>.Fail("Empty avatar list response", result.StatusCode);

            return ApiResult<Meta3dAvatarPage>.Ok(data);
        }

        ///* GET /v1/avatars/{id} — avatar product detail (attributes, tags, files).
        public async Task<ApiResult<Meta3dAvatarDetailData>> GetAvatarDetailAsync(string avatarId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(avatarId))
                return ApiResult<Meta3dAvatarDetailData>.Fail("Avatar ID is required", 0);

            string path = "/v1/avatars/" + UnityWebRequest.EscapeURL(avatarId.Trim());
            var result = await GetAsync<Meta3dAvatarDetailEnvelope>(path, ct);
            if (!result.Success)
                return ApiResult<Meta3dAvatarDetailData>.Fail(result.Message, result.StatusCode, result.Errors);

            var data = result.Data?.data;
            if (data == null || string.IsNullOrEmpty(data.id))
                return ApiResult<Meta3dAvatarDetailData>.Fail("Empty avatar detail response", result.StatusCode);

            return ApiResult<Meta3dAvatarDetailData>.Ok(data);
        }

        ///* The download endpoint is deterministic: GET {base}/v1/avatars/{id}/download (binary ZIP).
        public string BuildAvatarDownloadUrl(string avatarId)
        {
            if (string.IsNullOrWhiteSpace(avatarId)) return null;
            return baseUrl + "/v1/avatars/" + UnityWebRequest.EscapeURL(avatarId.Trim()) + "/download";
        }

        ///* Raw GET of any relative path (used by ping/diagnostic tooling).
        public async Task<ApiResult<string>> GetRawAsync(string relativePath, CancellationToken ct = default)
        {
            using (var request = UnityWebRequest.Get(baseUrl + relativePath))
            {
                request.timeout = timeoutSeconds;
                SetAuthHeaders(request);

                var op = request.SendWebRequest();
                while (!op.isDone)
                {
                    if (ct.IsCancellationRequested)
                    {
                        request.Abort();
                        return ApiResult<string>.Fail("Request cancelled", 0);
                    }
                    await Task.Yield();
                }

                string body = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
                int status = (int)request.responseCode;
                Debug.Log("[AvatarApi] GET " + baseUrl + relativePath + " -> HTTP " + status + " | result=" + request.result);
                if (request.result != UnityWebRequest.Result.Success)
                    return ApiResult<string>.Fail(request.error ?? "Request failed", status, body);

                return ApiResult<string>.Ok(body);
            }
        }

        // ---------------------------------------------------------------- transport

        async Task<ApiResult<T>> GetAsync<T>(string relativePath, CancellationToken ct) where T : class, new()
        {
            string url = baseUrl + relativePath;

            using (var request = UnityWebRequest.Get(url))
            {
                request.timeout = timeoutSeconds;
                SetAuthHeaders(request);

                var op = request.SendWebRequest();
                while (!op.isDone)
                {
                    if (ct.IsCancellationRequested)
                    {
                        request.Abort();
                        return ApiResult<T>.Fail("Request cancelled", 0);
                    }
                    await Task.Yield();
                }

                int status = (int)request.responseCode;
                string body = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;

                Debug.Log("[AvatarApi] GET " + url + " -> HTTP " + status + " | result=" + request.result);

                if (request.result != UnityWebRequest.Result.Success)
                {
                    if (status == 401)
                        tokenProvider?.ClearToken();
                    if (status == 404)
                        return ApiResult<T>.Fail("Not found (HTTP 404): " + relativePath, status, body);

                    string errorMsg = ExtractErrorMessage(body) ?? (request.error ?? "Request failed");
                    if (status <= 0 || string.IsNullOrWhiteSpace(errorMsg) || string.Equals(errorMsg, "Request failed", StringComparison.Ordinal))
                    {
                        // No usable error payload AND/OR no HTTP response (status 0) means the
                        // request never completed — normally a network or server-side CORS block.
                        // Surface actionable guidance instead of a bare "Unknown Error".
                        errorMsg = "The avatar service could not be reached (HTTP " + status + "). " +
                                   "This is commonly a network or server-side CORS issue: the avatar server " +
                                   "(dev-world-3d.metarang.com/model3d-api) must send the header " +
                                   "'Access-Control-Allow-Origin: https://dev-world-3d.metarang.com' " +
                                   "for the client origin 'dev-world-3d.metarang.com'. " +
                                   "Check the connection and press Retry.";
                    }
                    return ApiResult<T>.Fail(errorMsg, status, body);
                }

                // Tolerance: some error paths (and 404s) return HTML instead of JSON.
                if (string.IsNullOrEmpty(body) || !LooksLikeJson(body))
                    return ApiResult<T>.Fail("Non-JSON response (HTTP " + status + ") from " + relativePath, status, body);

                try
                {
                    var response = JsonUtility.FromJson<T>(body);
                    return ApiResult<T>.Ok(response);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[AvatarIssue23] Failed to parse JSON: {ex.Message}\nRaw: {Truncate(body, 400)}");
                    return ApiResult<T>.Fail("Failed to parse response: " + ex.Message, status, body);
                }
            }
        }

        static bool LooksLikeJson(string body)
        {
            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (char.IsWhiteSpace(c)) continue;
                return c == '{' || c == '[';
            }
            return false;
        }

        static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max) return value;
            return value.Substring(0, max) + "...";
        }

        static string ExtractErrorMessage(string json)
        {
            if (string.IsNullOrEmpty(json) || !LooksLikeJson(json)) return null;
            try
            {
                var envelope = JsonUtility.FromJson<Meta3dApiEnvelope>(json);
                if (envelope == null) return null;
                if (!string.IsNullOrEmpty(envelope.message)) return envelope.message;
            }
            catch { /* ignore parse errors */ }
            return null;
        }

        void SetAuthHeaders(UnityWebRequest request)
        {
            request.SetRequestHeader("Accept", "application/json");
            request.SetRequestHeader("X-Metaverse-Client", Application.platform.ToString());
            request.SetRequestHeader("X-Metaverse-Version", Application.version);
            if (tokenProvider != null && tokenProvider.TryGetToken(out string token) && !string.IsNullOrEmpty(token))
            {
                request.SetRequestHeader("Authorization", "Bearer " + token);
            }
        }
    }
}
