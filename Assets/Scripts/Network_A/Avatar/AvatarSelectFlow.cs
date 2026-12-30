using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Network_A.Avatar
{
    ///* Orchestrates the avatar selection flow after login.
    ///* 1. Show panel + loading
    ///* 2. Fetch category list
    ///* 3. Bind cards
    ///* 4. On card → fetch product → open modal
    ///* 5. On Select → download async → Apply local → close all → continue into world
    public static class AvatarSelectFlow
    {
        const string PanelResourceKey = "UI/Avatar/AvatarSelector_Mobile";
        const string CacheFolder = "AvatarCache";

        static GameObject panelInstance;
        static CancellationTokenSource activeCts;

        ///* Shows the avatar selection panel.
        public static void Show()
        {
            if (panelInstance != null)
            {
                panelInstance.SetActive(true);
                return;
            }

            // The panel prefab must live inside a Resources folder to load at runtime;
            // copy it under a Resources/ folder (e.g. Assets/Prefab/UI/Avatar/Resources/)
            // or register another path here when the UI is restructured.
            var panelPrefab = Resources.Load<GameObject>(PanelResourceKey);
            if (panelPrefab == null)
            {
                Debug.LogWarning($"[AvatarIssue23] AvatarSelectPanel prefab not found under a Resources folder with key '{PanelResourceKey}'. " +
                    "The production entry point is MetaAvatarSelectorLauncher (see Tools/Meta/Avatar Selector Setup).");
                return;
            }

            panelInstance = GameObject.Instantiate(panelPrefab);
            panelInstance.name = "AvatarSelectPanel";
            var controller = panelInstance.GetComponent<AvatarSelectPanelController>();
            if (controller != null)
            {
                controller.OnProductSelected += OnProductSelected;
            }
        }

        ///* Hides the avatar selection panel.
        public static void Hide()
        {
            if (panelInstance != null)
            {
                panelInstance.SetActive(false);
            }
        }

        ///* Called when user selects a product from the detail modal.
        static async void OnProductSelected(AvatarProductItem product)
        {
            if (product == null) return;

            // Find local player
            var localPlayer = FindLocalPlayer();
            if (localPlayer == null)
            {
                Debug.LogWarning("[AvatarIssue23] Local player not found");
                return;
            }

            // Download + apply async. The real API has no per-product downloadUrl field:
            // the endpoint is deterministic ({base}/v1/avatars/{id}/download), so resolve it
            // from the config when the item does not carry one.
            activeCts = new CancellationTokenSource();
            try
            {
                string downloadUrl = product.downloadUrl;
                if (string.IsNullOrWhiteSpace(downloadUrl) && !string.IsNullOrWhiteSpace(product.modelUrl))
                    downloadUrl = product.modelUrl;
                if (string.IsNullOrWhiteSpace(downloadUrl))
                {
                    var config = Model3dAvatarConfig.Resolve();
                    var client = new Meta3dAvatarApiClient(config.baseUrl, null, config.requestTimeoutSeconds);
                    downloadUrl = client.BuildAvatarDownloadUrl(product.id);
                }
                downloadUrl = Model3dStorageUrlResolver.Resolve(downloadUrl);

                var success = await AvatarApplyService.ApplyAsync(
                    localPlayer,
                    product.id,
                    product.version,
                    downloadUrl,
                    CacheFolder,
                    activeCts.Token);

                if (success)
                {
                    // Sync to network
                    var netSync = localPlayer.GetComponent<MetaAvatarNetSync>();
                    if (netSync != null)
                    {
                        // The model is already applied by AvatarApplyService: only commit the
                    // selection and sync it. SetSelectedProductId would look the product up
                    // in the static entries list, fail, and skip the sync.
                    netSync.CommitSelectedProductId(product.id, product.version);
                    }

                    // Close UI
                    Hide();
                    Debug.Log($"[AvatarIssue23] Avatar {product.id} applied and synced");
                }
            }
            catch (OperationCanceledException)
            {
                Debug.Log("[AvatarIssue23] Avatar selection cancelled");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] Apply failed: {ex.Message}");
            }
            finally
            {
                activeCts?.Dispose();
                activeCts = null;
            }
        }

        static GameObject FindLocalPlayer()
        {
            var root = GameObject.Find("Dedicated_Players_Root");
            if (root == null) return null;
            foreach (Transform child in root.transform)
            {
                if (child.name.StartsWith("Local_Player_", StringComparison.Ordinal))
                    return child.gameObject;
            }
            return null;
        }
    }
}