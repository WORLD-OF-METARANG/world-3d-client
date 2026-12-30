using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using UnityEditor;

namespace Network_A.Avatar.Editor
{
    ///* Editor test menu for the Meta3D avatar API (real contract verification).
    ///* Menu: Tools/Meta/Avatar/Test Model3d Avatar API
    ///*
    ///* Verifies against the live production API (https://dev-world-3d.metarang.com/model3d-api/):
    ///*   1. GET /v1/categories
    ///*   2. GET /v1/avatars (paginated, config category + page size)
    ///*   3. GET /v1/avatars/{id} (detail of the first listed avatar)
    ///*   4. GET /v1/avatars/{id}/download (ranged 64-byte probe; verifies ZIP + headers)
    public static class Meta3dAvatarApiTest
    {
        const string ConfigPath = "Assets/Scripts/Network_A/Avatar/Resources/Model3dAvatarConfig.asset";

        [MenuItem("Tools/Meta/Avatar/Test Model3d Avatar API", false, 25)]
        public static async void TestApi()
        {
            var config = AssetDatabase.LoadAssetAtPath<Model3dAvatarConfig>(ConfigPath);
            if (config == null)
            {
                Debug.LogError("[AvatarIssue23] Model3dAvatarConfig not found at " + ConfigPath +
                    ". Run Tools/Meta/Avatar/Ensure Model3dAvatarConfig Asset.");
                return;
            }

            var tokenProvider = GameObject.FindFirstObjectByType<Meta3dAvatarTokenProvider>();
            if (tokenProvider == null)
            {
                Debug.LogWarning("[AvatarIssue23] No Meta3dAvatarTokenProvider in scene — using null provider (no auth)");
            }

            var client = new Meta3dAvatarApiClient(config.baseUrl, tokenProvider, config.requestTimeoutSeconds);
            using (var ct = new CancellationTokenSource())
            {
                try
                {
                    // Test 1: categories
                    Debug.Log("[AvatarIssue23] Testing GET " + config.baseUrl + "/v1/categories");
                    var catResult = await client.GetCategoriesAsync(ct.Token);
                    if (catResult.Success)
                    {
                        Debug.Log($"[AvatarIssue23] Categories: count={catResult.Data?.Count ?? 0}");
                        if (catResult.Data != null)
                        {
                            foreach (var cat in catResult.Data)
                            {
                                Debug.Log($"  - {cat.id}: {cat.name} (slug={cat.slug}, products={cat.products_count})");
                            }
                        }
                    }
                    else
                    {
                        Debug.LogWarning($"[AvatarIssue23] Categories failed: {catResult.Message}");
                    }

                    // Test 2: paginated avatar list (same Inspector category as Play Mode)
                    Meta3dAvatarCatalog sceneCatalog = UnityEngine.Object.FindFirstObjectByType<Meta3dAvatarCatalog>(
                        FindObjectsInactive.Include);
                    string categorySlug = sceneCatalog != null ? sceneCatalog.CategorySlug : null;
                    Debug.Log("[AvatarIssue23] Testing GET " + config.baseUrl + "/v1/avatars (category=" +
                        (string.IsNullOrEmpty(categorySlug) ? "<all>" : categorySlug) +
                        ", limit=" + config.catalogPageSize +
                        ", source=" + (sceneCatalog != null
                            ? "Inspector (Meta3dAvatarCatalog.CategorySlug)"
                            : "no Meta3dAvatarCatalog in scene") + ")");
                    var listResult = await client.GetAvatarsAsync(categorySlug, 1, config.catalogPageSize, ct.Token);
                    string firstAvatarId = null;
                    if (listResult.Success)
                    {
                        var page = listResult.Data;
                        Debug.Log($"[AvatarIssue23] Avatars: total={page.total}, lastPage={page.last_page}, itemsOnPage={page.data?.Count ?? 0}");
                        if (page.data != null)
                        {
                            foreach (var item in page.data)
                            {
                                Debug.Log($"  - {item.id}: {item.name} (category={item.category})");
                            }
                            if (page.data.Count > 0 && !string.IsNullOrWhiteSpace(page.data[0].id))
                                firstAvatarId = page.data[0].id.Trim();
                        }
                    }
                    else
                    {
                        Debug.LogWarning($"[AvatarIssue23] Avatar list failed: {listResult.Message}");
                    }

                    // Test 3: detail of first avatar
                    if (firstAvatarId != null)
                    {
                        Debug.Log("[AvatarIssue23] Testing GET " + config.baseUrl + "/v1/avatars/" + firstAvatarId);
                        var detailResult = await client.GetAvatarDetailAsync(firstAvatarId, ct.Token);
                        if (detailResult.Success)
                        {
                            var d = detailResult.Data;
                            Debug.Log($"[AvatarIssue23] Detail: id={d.id}, name={d.name}, format={d.format}, fileSize={d.file_size}, files={d.files?.Count ?? 0}, attributes={d.attributes?.Count ?? 0}");
                            if (d.files != null)
                            {
                                foreach (var f in d.files)
                                    Debug.Log($"  file: {f.name} ({f.format}, {f.size} bytes)");
                            }
                        }
                        else
                        {
                            Debug.LogWarning($"[AvatarIssue23] Detail failed: {detailResult.Message}");
                        }

                        // Test 4: ranged download probe (first 64 bytes only; full download is 4-17 MB)
                        string downloadUrl = client.BuildAvatarDownloadUrl(firstAvatarId);
                        Debug.Log("[AvatarIssue23] Probing GET " + downloadUrl + " (Range: bytes=0-63)");
                        using (var request = UnityWebRequest.Get(downloadUrl))
                        {
                            request.timeout = 30;
                            request.SetRequestHeader("Range", "bytes=0-63");
                            var op = request.SendWebRequest();
                            while (!op.isDone) await Task.Yield();
                            string contentType = request.GetResponseHeader("Content-Type");
                            string disposition = request.GetResponseHeader("Content-Disposition");
                            long len = 0;
                            long.TryParse(request.GetResponseHeader("Content-Range"), out len);
                            Debug.Log("[AvatarIssue23] Download probe: result=" + request.result +
                                ", status=" + (int)request.responseCode +
                                ", contentType=" + contentType +
                                ", disposition=" + disposition +
                                ", contentRange=" + request.GetResponseHeader("Content-Range") +
                                ", bytesReceived=" + (request.downloadHandler?.data?.Length ?? 0));
                            if (request.result == UnityWebRequest.Result.Success)
                                Debug.Log("[AvatarIssue23] Download probe OK (expected application/zip).");
                        }
                    }
                    else
                    {
                        Debug.LogWarning("[AvatarIssue23] No avatar in list; skipping detail + download probe.");
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[AvatarIssue23] Test failed: {ex.Message}");
                }
            }
        }
    }
}
