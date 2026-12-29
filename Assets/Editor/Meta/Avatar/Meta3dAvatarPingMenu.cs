using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;

namespace Network_A.Avatar
{
    //* Editor test menu: Tools/Meta/Avatar/Ping Meta3d API.
    //* Pings the configured base URL (default https://dev-world-3d.metarang.com/model3d-api/) using the avatar API client and logs OK/FAIL without crashing.
    public static class Meta3dAvatarPingMenu
    {
        const string BaseUrlKey = "Meta3dAvatarApi_BaseUrl";
        static string lastBaseUrl;

        [MenuItem("Tools/Meta/Avatar/Ping Meta3d API", false, 10)]
        public static async void PingMeta3dApi()
        {
            lastBaseUrl = EditorPrefs.GetString(BaseUrlKey, Model3dAvatarConfig.DefaultBaseUrl);

            var client = new Meta3dAvatarApiClient(lastBaseUrl, null, timeoutSeconds: 10);
            try
            {
                // One-page, one-item avatar list probe (public endpoint; no auth required).
                var listResult = await client.GetAvatarsAsync(null, 1, 1, default);
                var errorMessage = listResult.Success
                    ? $"Success (total={listResult.Data?.total}, page={listResult.Data?.current_page})"
                    : $"Failed: {listResult.Message}";
                Debug.Log("[Meta3dAvatarPingMenu] " + (listResult.Success ? "OK" : "FAIL") +
                    " | baseUrl=" + lastBaseUrl + " | result=" + errorMessage);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Meta3dAvatarPingMenu] FAIL | baseUrl=" + lastBaseUrl + " | exception=" + ex.Message);
            }
        }

        [MenuItem("Tools/Meta/Avatar/Set Meta3d Base URL", false, 11)]
        public static void SetBaseUrl()
        {
            bool saved = UnityEditor.EditorUtility.DisplayDialog("Meta 3D Base URL", lastBaseUrl, "Save", "Cancel");
            if (saved)
            {
                EditorPrefs.SetString(BaseUrlKey, lastBaseUrl);
                Debug.Log("[Meta3dAvatarPingMenu] Base URL saved: " + lastBaseUrl);
            }
        }

        [MenuItem("Tools/Meta/Avatar/Select Stored Meta3d Token", false, 12)]
        public static void SelectStoredToken()
        {
            var provider = UnityEngine.Object.FindObjectOfType<Meta3dAvatarTokenProvider>();
            if (provider == null)
            {
                Debug.LogWarning("[Meta3dAvatarPingMenu] Meta3dAvatarTokenProvider not found in scene.");
                return;
            }
            bool has = provider.TryGetToken(out string token);
            Debug.Log("[Meta3dAvatarPingMenu] Stored Meta3d token present=" + has + " (len=" + (token ?? string.Empty).Length + ").");
        }

        [MenuItem("Tools/Meta/Avatar/Apply Local SkinAvatar", false, 13)]
        public static void ApplyLocalSkinAvatar()
        {
            var applier = UnityEngine.Object.FindObjectOfType<MetaAvatarApplier>();
            if (applier == null)
            {
                Debug.LogWarning("[Meta3dAvatarPingMenu] MetaAvatarApplier not found in scene.");
                return;
            }
            applier.ApplyAvatar("skin_avatar_1", savePersisted: true);
        }

        [MenuItem("Tools/Meta/Avatar/Show Avatar Selector", false, 14)]
        public static void ShowAvatarSelector()
        {
            var selector = UnityEngine.Object.FindObjectOfType<MetaAvatarSelectorUI>();
            if (selector == null)
            {
                Debug.LogWarning("[Meta3dAvatarPingMenu] MetaAvatarSelectorUI not found in scene.");
                return;
            }
            _ = selector.ShowAsync(null);
        }

        [MenuItem("Tools/Meta/Avatar/Open Mobile Selector After Login", false, 15)]
        public static void OpenSelectorAfterLogin()
        {
            var hook = UnityEngine.Object.FindObjectOfType<MetaAvatarAuthHook>();
            if (hook == null)
            {
                Debug.LogWarning("[Meta3dAvatarPingMenu] MetaAvatarAuthHook not found in scene.");
                return;
            }
            var selector = UnityEngine.Object.FindObjectOfType<MetaAvatarSelectorUI>();
            if (selector == null)
            {
                Debug.LogWarning("[Meta3dAvatarPingMenu] MetaAvatarSelectorUI not found in scene.");
                return;
            }
            selector.OpenSelector();
        }
    }
}
