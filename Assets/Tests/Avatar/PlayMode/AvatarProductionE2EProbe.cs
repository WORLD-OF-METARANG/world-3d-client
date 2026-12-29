using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// FINAL PRODUCTION end-to-end probe for the Avatar system — the previously NOT VERIFIED
    /// runtime areas, automated against the REAL production services and the REAL live API
    /// (no test-only mocks, no fake tokens, no fake servers).
    ///
    /// What this probe adds beyond the EditMode suite and the UI journey probe:
    ///   1. Prod1 — live catalogs + "browsing downloads nothing":
    ///      the production SkinAvatarCatalogService (CreateDefault → paginated /v1/avatars)
    ///      must return EXACTLY the item count an independent live fetch of the same
    ///      paginator yields (page size 100, max 5 pages — count > 100 proves pagination),
    ///      the product details path must produce the deterministic
    ///      {base}/v1/avatars/{id}/download URI with a live HTTP 200 + Content-Length,
    ///      and BOTH levels of browsing (catalog service AND the real selector UI in the
    ///      production scene with all 128 cards + thumbnails) must leave the MODEL cache
    ///      directory bit-for-bit unchanged (no model file, no temp .part_/.part file).
    ///   2. Prod2 — real download → real import → apply to a REAL player rig:
    ///      the EXACT production select path (SkinAvatarSelectorUI lines 803-840:
    ///      GetProductDetailsAsync → details.Version + details.DownloadUri →
    ///      SkinAvatarApplyFlow.SelectAndApplyAsync) runs against the REAL
    ///      SkinAvatar_Net_Player prefab with its MetaAvatarApplier/CharacterController.
    ///      Verified: fresh download of product 1424 (3,884,344 bytes, live-verified),
    ///      SHA256 sidecar == independently recomputed hash, cache metadata
    ///      (ProductId/Version/Format=zip/FileSize), NO leftover temp files, the Visual
    ///      root ends with EXACTLY ONE active model child (real meshes ≥ 1000 vertices,
    ///      real materials, real bound textures — the placeholder Cube is deactivated and
    ///      no duplicate hierarchy remains), player root transform/CharacterController
    ///      untouched, selection persisted (Meta3d_LastAvatarId == "1424").
    ///   3. Prod3 — cancellation, shared-download deduplication, cache reuse on real
    ///      network traffic (product 1423, 11,187,400 bytes, live-verified):
    ///      cancelling the LAST caller mid-download throws OperationCanceledException,
    ///      keeps the previous visual, releases the in-flight slot AND actually aborts the
    ///      underlying transfer (no cache entry, no temp file) — the pre-Issue-23 code
    ///      leaked the transfer and populated the cache after the user had cancelled.
    ///      Two concurrent DownloadAsync callers share EXACTLY ONE in-flight entry and both
    ///      receive the identical cache file; a subsequent production-flow apply is a cache
    ///      hit (DownloadedAtUtc + file write time unchanged — no re-download) and re-applies
    ///      a real model.
    ///
    /// Per-download evidence (Product ID / URL / HTTP status / size / format / SHA256 /
    /// cache path / duration) is logged as [AvatarProdE2E][EVIDENCE-...] lines.
    /// Transient network failures use bounded user-style retries (≤ 2) and are reported
    /// in the log; the assertions still require the full result unless the failure is
    /// explicitly environmental (HEAD probe availability only).
    /// </summary>
    public class AvatarProductionE2EProbe
    {
        const string ProductionScenePath = "Assets/Scenes/Grpc/Avatar Selector.unity";
        const string SkinUiRootName = "Skin Avatar Selector UI";
        const string SkinOpenButtonRootName = "SkinAvatar Open Button";
        const string SkinPanelInstanceName = "SkinAvatarSelector_Panel";
        const string PlayerPrefabPath = "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net_Player.prefab";
        const string GridName = "Grid";
        const string LegacyTypeId = "skin_avatar_1";
        const string PersistKey = "Meta3d_LastAvatarId";

        // Live-verified on the production server (HEAD probes + full GETs, this campaign):
        //   1424 → 3,884,344 bytes ZIP (smallest product — chosen for the primary E2E run)
        //   1423 → 11,187,400 bytes ZIP, sha256 c684d62e…857b4a4 (full GET today)
        const string Prod1ProductId = "1424";
        const long Prod1ExpectedFileSize = 3884344;
        const string Prod2ProductId = "1423";
        const long Prod2ExpectedFileSize = 11187400;
        const string Prod2RecordedLiveSha256 = "c684d62e4c9d3a6fb9bbf31a2001378b2d99114c9f764040fad0195ab857b4a4";
        const string DedupSlotVersion = "prod-e2e-dedup";

        const int PageSize = 100;
        const int MaxPages = 5;
        const int MaxDownloadProbeBytes = 104857600; // 100 MB, matches the production cap

        const float PageTimeoutSeconds = 30f;
        const float CatalogTimeoutSeconds = 150f;
        const float UiFlowTimeoutSeconds = 150f;
        const float FlowTimeoutSeconds = 480f;

        static readonly List<GameObject> CreatedPlayers = new List<GameObject>();

        readonly List<string> errorLogs = new List<string>();
        readonly List<string> livePageTexts = new List<string>();

        int liveApiExpectedCards;
        bool liveApiReachable;
        long headContentLength;
        int headStatus;

        string persistOriginalValue;
        bool persistOriginalExisted;

        static FieldInfo inFlightFieldCache;

        // ------------------------------------------------------------------ lifecycle

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Application.logMessageReceived += OnLogMessage;
            errorLogs.Clear();

            persistOriginalExisted = PlayerPrefs.HasKey(PersistKey);
            persistOriginalValue = persistOriginalExisted ? PlayerPrefs.GetString(PersistKey) : null;

            // Clean-session isolation (same reasoning as the journey probe): DontDestroyOnLoad
            // selector singletons from a previous test/scene load must not survive.
            DestroySelectorLeftovers();
            yield break;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (GameObject player in CreatedPlayers)
                if (player != null)
                    UnityEngine.Object.Destroy(player);
            CreatedPlayers.Clear();

            if (persistOriginalExisted) PlayerPrefs.SetString(PersistKey, persistOriginalValue);
            else PlayerPrefs.DeleteKey(PersistKey);
            PlayerPrefs.Save();

            Application.logMessageReceived -= OnLogMessage;
            yield break;
        }

        void OnLogMessage(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                errorLogs.Add(type + ": " + condition);
        }

        // ------------------------------------------------------------------ Prod 1

        [UnityTest]
        public IEnumerator Prod1_LiveCatalogs_BrowseDownloadsNothing()
        {
            // The scene the game really loads after login (production buttons included).
            EditorSceneManager.LoadSceneInPlayMode(
                ProductionScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            yield return null;

            // Bit-for-bit snapshot of the MODEL cache dir BEFORE any production call.
            Dictionary<string, string> cacheBefore = SnapshotCacheDir();

            // ---- independent live API baseline (never the game code) -----------------
            yield return FetchLiveCatalogBaseline();
            Assert.IsTrue(liveApiReachable,
                "the live catalog API must be reachable to run the production E2E probe");
            Assert.Greater(liveApiExpectedCards, 0,
                "the live SkinAvatar catalog must be non-empty");
            Assert.Greater(liveApiExpectedCards, PageSize,
                "pagination proof: item count must exceed ONE page of " + PageSize +
                " (got " + liveApiExpectedCards + " across ≤ " + MaxPages + " pages)");
            string joinedPages = string.Join("", livePageTexts);
            Assert.IsTrue(joinedPages.Contains("\"id\":\"" + Prod1ProductId + "\""),
                "live baseline must contain product " + Prod1ProductId);
            Assert.IsTrue(joinedPages.Contains("\"id\":\"" + Prod2ProductId + "\""),
                "live baseline must contain product " + Prod2ProductId);
            Debug.Log("[AvatarProdE2E] independent live baseline: " + liveApiExpectedCards +
                      " products across the paginator (page size " + PageSize + ", cap " + MaxPages + ")");

            // ---- production catalog service ------------------------------------------
            object config = InvokeStatic(SkinConfigType(), "Resolve");
            string folder = (string)GetMemberValue(config, "CacheFolderName");
            string typeId = (string)GetMemberValue(config, "TypeId");
            Assert.AreEqual(LegacyTypeId, typeId,
                "the SkinAvatar catalog identity must be the local type id '" + LegacyTypeId + "'");

            object service = InvokeStatic(GameType("SkinAvatarCatalogService"), "CreateDefault");
            Task productsTask = (Task)InvokeInstance(service, "GetProductsAsync", CancellationToken.None);
            yield return WaitTask(productsTask, CatalogTimeoutSeconds, "GetProductsAsync (live)");
            Assert.IsFalse(productsTask.IsFaulted,
                "GetProductsAsync must not fault: " + TaskError(productsTask));
            object productsResult = TaskResult(productsTask);
            Assert.IsTrue((bool)GetMemberValue(productsResult, "Success"),
                "production catalog fetch must succeed: " + GetMemberValue(productsResult, "Message"));
            IEnumerable data = (IEnumerable)GetMemberValue(productsResult, "Data");
            List<string> serviceIds = data.Cast<object>()
                .Select(e => (string)GetMemberValue(e, "ProductId"))
                .ToList();
            Assert.AreEqual(liveApiExpectedCards, serviceIds.Count,
                "the production SkinAvatar catalog must equal the independent live API count " +
                "(all pages aggregated; no hardcoded count)");
            Assert.IsTrue(serviceIds.Contains(Prod1ProductId),
                "the production catalog must contain product " + Prod1ProductId);
            Assert.IsTrue(serviceIds.Contains(Prod2ProductId),
                "the production catalog must contain product " + Prod2ProductId);
            Debug.Log("[AvatarProdE2E] production SkinAvatar catalog: " + serviceIds.Count +
                      " products (== independent live baseline), TypeId=" + typeId);

            // ---- production details path (the EXACT source of the select arguments) ---
            Task detailsTask = (Task)InvokeInstance(service, "GetProductDetailsAsync", Prod1ProductId, CancellationToken.None);
            yield return WaitTask(detailsTask, 60f, "GetProductDetailsAsync(" + Prod1ProductId + ")");
            Assert.IsFalse(detailsTask.IsFaulted,
                "GetProductDetailsAsync must not fault: " + TaskError(detailsTask));
            object detailsResult = TaskResult(detailsTask);
            Assert.IsTrue((bool)GetMemberValue(detailsResult, "Success"),
                "details fetch must succeed: " + GetMemberValue(detailsResult, "Message"));
            object detailsData = GetMemberValue(detailsResult, "Data");
            string detailsUri = (string)GetMemberValue(detailsData, "DownloadUri");
            string detailsVersion = (string)GetMemberValue(detailsData, "Version");
            string detailsId = (string)GetMemberValue(detailsData, "ProductId");
            Assert.AreEqual(Prod1ProductId, detailsId,
                "details must match the selected product (production UI consistency rule)");
            Assert.IsFalse(string.IsNullOrWhiteSpace(detailsUri),
                "details must carry the model download URI (production select precondition)");
            Assert.IsTrue(detailsUri.EndsWith("/download", StringComparison.Ordinal),
                "the download URI must be the deterministic ZIP endpoint, got: " + detailsUri);
            string builtUri = (string)InvokeInstance(service, "BuildDownloadUrl", Prod1ProductId);
            Assert.AreEqual(builtUri, detailsUri,
                "the details URI must be the deterministic {base}/v1/avatars/{id}/download endpoint");
            Assert.IsNotNull(detailsVersion,
                "Version must not be null (production passes it to the flow)");
            Debug.Log("[AvatarProdE2E] production details path: id=" + detailsId +
                      " version='" + detailsVersion + "' uri=" + detailsUri);

            // ---- live HTTP HEAD on the exact production URL ---------------------------
            yield return HeadDownload(detailsUri);
            if (headStatus == 200)
            {
                Assert.AreEqual(Prod1ExpectedFileSize, headContentLength,
                    "live Content-Length of the production download URL must equal the " +
                    "recorded live-verified size " + Prod1ExpectedFileSize);
                Debug.Log("[AvatarProdE2E][EVIDENCE] productId=" + Prod1ProductId +
                          " | url=" + detailsUri + " | httpStatus=200 (HEAD) | fileSize=" +
                          headContentLength + " | format=zip (live-verified)");
            }
            else
            {
                Debug.LogWarning("[AvatarProdE2E] HEAD probe unavailable after bounded retries " +
                                 "(status=" + headStatus + "). The file-size assertion falls back to the " +
                                 "recorded live-verified constant. This is ENVIRONMENTAL, not an application defect.");
            }

            // ---- service-level browsing must download NOTHING --------------------------
            Dictionary<string, string> cacheAfterService = SnapshotCacheDir();
            List<string> serviceDelta = SnapshotDiff(cacheBefore, cacheAfterService);
            Assert.IsEmpty(serviceDelta,
                "catalog browsing (service level) must not touch the model cache: " + string.Join(" | ", serviceDelta));

            // ---- REAL UI browse: all cards + thumbnails, still zero model downloads ----
            // The production selector auto-opens and hides the legacy SkinAvatar button;
            // re-activate the legacy entry point to audit its manual path.
            GameObject skinButtonRoot = FindSceneObjectIncludingInactive(SkinOpenButtonRootName);
            Assert.IsNotNull(skinButtonRoot, "the production scene must contain the SkinAvatar open button");
            Assert.IsFalse(skinButtonRoot.activeInHierarchy,
                "the legacy SkinAvatar open button must be hidden by the auto-open selector");
            Button skinButton = skinButtonRoot.GetComponentInChildren<Button>(true);
            Assert.IsNotNull(skinButton);
            skinButtonRoot.SetActive(true);
            skinButton.onClick.Invoke();

            float deadline = Time.realtimeSinceStartup + UiFlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && SkinIsBusy())
                yield return null;
            Assert.IsFalse(SkinIsBusy(), "the SkinAvatar catalog flow must settle");
            yield return null;
            yield return null;

            GameObject skinPanel = GameObject.Find(SkinPanelInstanceName);
            Assert.IsNotNull(skinPanel, "clicking the production button must instantiate the SkinAvatar panel");
            Assert.IsTrue(skinPanel.activeInHierarchy, "the SkinAvatar panel must be visible");
            int cards = CountCards(skinPanel);
            Assert.AreEqual(liveApiExpectedCards, cards,
                "the grid must render EXACTLY the live API item count (dynamic, not hardcoded)");
            Assert.AreEqual(1, CountSceneRootsNamed(SkinPanelInstanceName),
                "exactly one SkinAvatar panel instance may exist");

            Dictionary<string, string> cacheAfterUi = SnapshotCacheDir();
            List<string> uiDelta = SnapshotDiff(cacheBefore, cacheAfterUi);
            Assert.IsEmpty(uiDelta,
                "browsing the full card grid (including thumbnails) must not download any MODEL file: " +
                string.Join(" | ", uiDelta));
            Assert.AreEqual(0, CountPartFiles(),
                "no temp download artifacts may exist after pure browsing");

            Transform closeButtonTransform = FindChildRecursive(skinPanel.transform, "CloseButton");
            Assert.IsNotNull(closeButtonTransform, "the panel must have a CloseButton");
            Button closeButton = closeButtonTransform.GetComponent<Button>();
            Assert.IsNotNull(closeButton);
            closeButton.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + UiFlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && skinPanel.activeInHierarchy)
                yield return null;
            Assert.IsFalse(skinPanel.activeInHierarchy, "CloseButton must deactivate the panel");

            Assert.IsEmpty(errorLogs,
                "the live-catalog production flow must run without Unity errors; got: " + JoinErrors());
        }

        // ------------------------------------------------------------------ Prod 2

        [UnityTest]
        public IEnumerator Prod2_Download_Import_Apply_Product1424_OnRealPlayer()
        {
            object config = InvokeStatic(SkinConfigType(), "Resolve");
            string folder = (string)GetMemberValue(config, "CacheFolderName");

            // Deterministic pre-state: clear the persisted selection around the test player
            // (TearDown restores the original value).
            PlayerPrefs.DeleteKey(PersistKey);
            PlayerPrefs.Save();

            // ---- REAL player rig from the REAL production prefab ----------------------
            GameObject player = CreateProdPlayer("Local_Player_ProdE2E_1424");
            yield return SettleOnGround(player);

            Transform visual = player.transform.Find("Visual");
            Assert.IsNotNull(visual, "the real player rig must contain the Visual root");
            List<GameObject> preActive = ActiveVisualChildren(visual);
            Assert.AreEqual(1, preActive.Count,
                "pre-apply: exactly one active visual (the placeholder) must exist");
            GameObject placeholder = preActive[0];
            Debug.Log("[AvatarProdE2E] pre-apply placeholder visual: name='" + placeholder.name +
                      "' (the production rig's placeholder child under Visual)");
            ModelStats preStats = InspectModel(visual.gameObject);
            Assert.Less(preStats.VertexCount, 200,
                "pre-apply visual must be the placeholder, not a character model — " + preStats.Summary());
            Vector3 pos0 = player.transform.position;
            Quaternion rot0 = player.transform.rotation;
            int visualChildCount0 = visual.childCount;
            Assert.AreEqual(1.0f, pos0.y, 0.1f,
                "the real player must stand on the thick test ground (CharacterController bottom at y=0, allowing skinWidth), not tunnel through it");

            // ---- EXACT production select path ------------------------------------------
            object service = InvokeStatic(GameType("SkinAvatarCatalogService"), "CreateDefault");
            Task detailsTask = (Task)InvokeInstance(service, "GetProductDetailsAsync", Prod1ProductId, CancellationToken.None);
            yield return WaitTask(detailsTask, 60f, "GetProductDetailsAsync(" + Prod1ProductId + ")");
            Assert.IsFalse(detailsTask.IsFaulted, "details must not fault: " + TaskError(detailsTask));
            object detailsResult = TaskResult(detailsTask);
            Assert.IsTrue((bool)GetMemberValue(detailsResult, "Success"),
                "details fetch must succeed: " + GetMemberValue(detailsResult, "Message"));
            object detailsData = GetMemberValue(detailsResult, "Data");
            string detailsUri = (string)GetMemberValue(detailsData, "DownloadUri");
            string version = (string)GetMemberValue(detailsData, "Version");
            Assert.IsFalse(string.IsNullOrWhiteSpace(detailsUri), "production select requires details.DownloadUri");
            Assert.AreEqual(Prod1ProductId, (string)GetMemberValue(detailsData, "ProductId"));

            yield return HeadDownload(detailsUri); // evidence only; non-fatal if unreachable
            long liveLength = headContentLength;

            // Force a FRESH download so the primary run is the real network path.
            InvalidateFor(Prod1ProductId, version, folder);
            Assert.IsFalse(IsCachedFor(Prod1ProductId, version, folder),
                "fresh-download precondition: the cache slot must be empty before the flow");

            var stopwatch = Stopwatch.StartNew();
            Task flow = (Task)InvokeStatic(GameType("SkinAvatarApplyFlow"), "SelectAndApplyAsync",
                player, Prod1ProductId, version, detailsUri, folder, CancellationToken.None, null);
            yield return WaitTask(flow, FlowTimeoutSeconds, "SelectAndApplyAsync(" + Prod1ProductId + " fresh download)");
            stopwatch.Stop();
            Assert.IsFalse(flow.IsFaulted, "the flow must not fault: " + TaskError(flow));
            Assert.IsTrue((bool)TaskResult(flow),
                "the production selection flow must return true (download → extract → import → apply)");

            // ---- cache integrity --------------------------------------------------------
            string cachePath = CachePathFor(Prod1ProductId, version, folder);
            Assert.IsTrue(File.Exists(cachePath), "the downloaded model must be cached at " + cachePath);
            var info = new FileInfo(cachePath);
            Assert.AreEqual(Prod1ExpectedFileSize, info.Length,
                "cached file size must equal the live-verified size (live HEAD today: " +
                (headStatus == 200 ? liveLength.ToString() : "unavailable") + ")");
            string checksumPath = cachePath + ".sha256";
            Assert.IsTrue(File.Exists(checksumPath), "the SHA256 sidecar must exist next to the cached file");
            string stored = File.ReadAllText(checksumPath).Trim();
            string recomputed = Sha256Hex(cachePath);
            Assert.AreEqual(recomputed.ToLowerInvariant(), stored.ToLowerInvariant(),
                "the SHA256 sidecar must equal an INDEPENDENTLY recomputed hash of the cached file");
            Assert.AreEqual(0, CountPartFiles(),
                "no leftover temp files (.part_/.part) may remain after a successful download");

            object meta = InvokeStatic(GameType("AvatarCacheService"), "ReadMetadata", Prod1ProductId, version, folder);
            Assert.IsNotNull(meta, "cache metadata must exist after download");
            Assert.AreEqual(Prod1ProductId, (string)GetMemberValue(meta, "ProductId"), "metadata ProductId");
            Assert.AreEqual(version, (string)GetMemberValue(meta, "Version"), "metadata Version");
            Assert.AreEqual("zip", (string)GetMemberValue(meta, "Format"), "metadata Format");
            Assert.AreEqual(Prod1ExpectedFileSize, (long)GetMemberValue(meta, "FileSize"), "metadata FileSize");
            string downloadedAt = (string)GetMemberValue(meta, "DownloadedAtUtc");
            DateTime parsedAt;
            Assert.IsTrue(DateTime.TryParse(downloadedAt, out parsedAt),
                "metadata DownloadedAtUtc must be parseable, got: " + downloadedAt);

            Debug.Log("[AvatarProdE2E][EVIDENCE-DOWNLOAD] productId=" + Prod1ProductId +
                      " | url=" + detailsUri +
                      " | httpStatus=" + (headStatus == 200 ? "200 (HEAD)" : "n/a (HEAD unavailable)") +
                      " | fileSize=" + info.Length +
                      " | format=zip" +
                      " | sha256=" + recomputed.ToLowerInvariant() +
                      " | cachePath=" + cachePath +
                      " | durationMs=" + stopwatch.ElapsedMilliseconds);

            // ---- the applied model is REAL (no placeholder-as-model) -------------------
            List<GameObject> postActive = ActiveVisualChildren(visual);
            Assert.AreEqual(1, postActive.Count,
                "after apply EXACTLY ONE model child may be active (no duplicates)");
            GameObject model = postActive[0];
            Assert.AreNotSame(placeholder, model,
                "the applied model must be the NEW imported model, not the pre-existing placeholder");
            Assert.IsNotNull(placeholder, "the pre-existing placeholder must still exist (prefab data preserved)");
            Assert.IsFalse(placeholder.activeSelf,
                "the pre-existing placeholder must be deactivated after the real model is applied");
            Assert.AreEqual(visualChildCount0 + 1, visual.childCount,
                "Visual must hold exactly placeholder + the new model (no duplicate hierarchy)");

            ModelStats stats = InspectModel(model);
            Debug.Log("[AvatarProdE2E][EVIDENCE-MODEL] root=" + model.name +
                      " | " + stats.Summary());
            Assert.GreaterOrEqual(stats.RendererCount, 1, "the imported model must contain renderers");
            Assert.GreaterOrEqual(stats.VertexCount, 1000,
                "the imported model must be a REAL character mesh (placeholder cube has 24 vertices)");
            Assert.GreaterOrEqual(stats.TriangleCount, 100, "the imported model must contain real triangles");
            Assert.GreaterOrEqual(stats.MaterialCount, 1, "the imported model must have materials");
            Assert.AreEqual(0, stats.FallbackMaterialCount,
                "every renderer material must come from the FBX Material connection, not FBX_Fallback — " + stats.Summary());
            Assert.GreaterOrEqual(stats.TextureCount, 1,
                "the FBX importer must bind textures from the ZIP extract directory");
            float height = stats.BoundsMaxY - stats.BoundsMinY;
            Assert.AreEqual(1.8f, height, 0.03f,
                "the imported avatar must be normalized to the canonical 1.8 m height");
            Assert.Less(Vector3.Distance(stats.BoundsCenter, model.transform.position), 0.1f,
                "the imported avatar bounds must be centered at its root");
            Debug.Log("[AvatarProdE2E][EVIDENCE] model world height=" + height.ToString("F3") + " units");

            // ---- player state untouched -------------------------------------------------
            Assert.AreEqual(pos0.x, player.transform.position.x, 0.001f, "player X must not move");
            Assert.AreEqual(pos0.z, player.transform.position.z, 0.001f, "player Z must not move");
            Assert.AreEqual(pos0.y, player.transform.position.y, 0.01f,
                "player Y must stay grounded (deterministic thick-ground rig; no tunnel/drift)");
            Assert.Less(Quaternion.Angle(rot0, player.transform.rotation), 0.1f,
                "player rotation must not change");
            CharacterController cc = player.GetComponent<CharacterController>();
            Assert.IsNotNull(cc, "CharacterController must remain present");
            Assert.IsTrue(cc.enabled, "CharacterController must remain enabled");

            Assert.AreEqual(Prod1ProductId, PlayerPrefs.GetString(PersistKey),
                "the selection must be persisted for the local player (" + PersistKey + ")");
            Component applier = player.GetComponentInChildren(GameType("MetaAvatarApplier"), true);
            Assert.IsNotNull(applier, "the player must carry MetaAvatarApplier");
            Assert.AreEqual(Prod1ProductId, (string)GetMemberValue(applier, "CurrentAvatarId"),
                "the applier must report the applied avatar id");

            Assert.IsEmpty(errorLogs,
                "the full production download/import/apply flow must run without Unity errors; got: " + JoinErrors());
        }

        // ------------------------------------------------------------------ Prod 3

        [UnityTest]
        public IEnumerator Prod3_Cancel_Dedup_CacheReuse_Product1423()
        {
            object config = InvokeStatic(SkinConfigType(), "Resolve");
            string folder = (string)GetMemberValue(config, "CacheFolderName");
            int downloadTimeout = (int)GetMemberValue(config, "downloadTimeoutSeconds");

            // Deterministic pre-state: clear the persisted selection around the test player
            // (TearDown restores the original value).
            PlayerPrefs.DeleteKey(PersistKey);
            PlayerPrefs.Save();

            object service = InvokeStatic(GameType("SkinAvatarCatalogService"), "CreateDefault");
            Task detailsTask = (Task)InvokeInstance(service, "GetProductDetailsAsync", Prod2ProductId, CancellationToken.None);
            yield return WaitTask(detailsTask, 60f, "GetProductDetailsAsync(" + Prod2ProductId + ")");
            Assert.IsFalse(detailsTask.IsFaulted, "details must not fault: " + TaskError(detailsTask));
            object detailsResult = TaskResult(detailsTask);
            Assert.IsTrue((bool)GetMemberValue(detailsResult, "Success"),
                "details fetch must succeed: " + GetMemberValue(detailsResult, "Message"));
            object detailsData = GetMemberValue(detailsResult, "Data");
            string detailsUri = (string)GetMemberValue(detailsData, "DownloadUri");
            string version = (string)GetMemberValue(detailsData, "Version");
            Assert.IsFalse(string.IsNullOrWhiteSpace(detailsUri), "production select requires details.DownloadUri");

            // ================= PART A — cancellation on the REAL production flow =========
            InvalidateFor(Prod2ProductId, version, folder);
            Assert.IsFalse(IsCachedFor(Prod2ProductId, version, folder),
                "cancel-test precondition: slot must be empty so the flow really downloads");

            GameObject player = CreateProdPlayer("Local_Player_ProdE2E_1423");
            yield return SettleOnGround(player);

            Transform visual = player.transform.Find("Visual");
            Assert.IsNotNull(visual, "the real player rig must contain the Visual root");
            List<GameObject> preActive = ActiveVisualChildren(visual);
            Assert.AreEqual(1, preActive.Count, "pre-state: one active placeholder visual");
            GameObject placeholder = preActive[0];
            Assert.Less(InspectModel(visual.gameObject).VertexCount, 200, "pre-state: placeholder only");
            Vector3 pos0 = player.transform.position;
            Quaternion rot0 = player.transform.rotation;
            int visualChildCount0 = visual.childCount;
            Assert.AreEqual(1.0f, pos0.y, 0.1f,
                "the cancel-test player must stand on the thick test ground before the flow starts (allowing CharacterController skinWidth)");

            var cts = new CancellationTokenSource();
            Task flow = (Task)InvokeStatic(GameType("SkinAvatarApplyFlow"), "SelectAndApplyAsync",
                player, Prod2ProductId, version, detailsUri, folder, cts.Token, null);

            // Wait for a REAL in-flight transfer: the selection claim is held, the shared
            // download is registered for this exact cache slot, and bytes are flowing
            // (progress > 0 or the .part file exists). This does not rely on the whole
            // 11 MB transfer taking longer than a fixed number of frames.
            float deadline = Time.realtimeSinceStartup + 45f;
            bool midFlight = false;
            float observedProgress = -1f;
            while (Time.realtimeSinceStartup < deadline)
            {
                bool selectionInFlight = (bool)InvokeStatic(GameType("SkinAvatarApplyFlow"), "IsInFlight",
                    player, Prod2ProductId, version);
                bool downloadInFlight = (bool)InvokeStatic(GameType("AvatarDownloadService"), "IsDownloadInFlight",
                    Prod2ProductId, version, folder);
                observedProgress = (float)InvokeStatic(GameType("AvatarDownloadService"), "GetDownloadProgress",
                    Prod2ProductId, version, folder);

                if (!flow.IsCompleted && selectionInFlight && downloadInFlight &&
                    (observedProgress > 0f || CountPartFiles() > 0))
                {
                    midFlight = true;
                    break;
                }
                if (flow.IsCompleted) break;
                yield return null;
            }
            Assert.IsTrue(midFlight,
                "the selection must reach a REAL mid-download state before the cancel " +
                "(selection claim + shared download registration + moving bytes); flow completed=" +
                flow.IsCompleted + " progress=" + observedProgress.ToString("F3") +
                " partFiles=" + CountPartFiles());

            cts.Cancel();
            yield return WaitTask(flow, 20f, "cancelled SelectAndApplyAsync");
            Assert.IsTrue(TaskEndedCanceled(flow),
                "the cancelled caller's task must end cancelled (OperationCanceledException), not successful — " +
                "state=" + flow.Status + " error=" + TaskError(flow));

            // The previous avatar is untouched, no partial model attached.
            Assert.AreEqual(1, ActiveVisualChildren(visual).Count,
                "after cancel: exactly one active visual (the placeholder)");
            Assert.IsNotNull(placeholder, "after cancel: the previous visual must still exist");
            Assert.IsTrue(placeholder.activeSelf,
                "after cancel: the previous visual must remain ACTIVE");
            Assert.AreEqual(visualChildCount0, visual.childCount,
                "after cancel: no partial model may remain attached to the player");
            Assert.Less(InspectModel(visual.gameObject).VertexCount, 200,
                "after cancel: no character model may have been applied");

            // Player root untouched by the apply pipeline on the deterministic thick ground.
            Assert.AreEqual(pos0.x, player.transform.position.x, 0.001f, "player X must not move");
            Assert.AreEqual(pos0.z, player.transform.position.z, 0.001f, "player Z must not move");
            Assert.AreEqual(pos0.y, player.transform.position.y, 0.01f,
                "player Y must stay grounded during the cancelled flow");
            Assert.Less(Quaternion.Angle(rot0, player.transform.rotation), 0.1f,
                "player rotation must not change");

            // The selection slot is released (finally) …
            Assert.IsFalse((bool)InvokeStatic(GameType("SkinAvatarApplyFlow"), "IsInFlight",
                    player, Prod2ProductId, version),
                "cancelling must release the per-player in-flight selection slot");

            // … and because this was the LAST (only) waiter, Issue 23 cancellation must
            // actually abort the transfer: no lingering shared download, no temp file and
            // NO cache entry. Pre-fix code continued the download and populated the cache.
            deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline)
            {
                bool stillInFlight = (bool)InvokeStatic(GameType("AvatarDownloadService"), "IsDownloadInFlight",
                    Prod2ProductId, version, folder);
                if (!stillInFlight && CountPartFiles() == 0) break;
                yield return null;
            }
            Assert.IsFalse((bool)InvokeStatic(GameType("AvatarDownloadService"), "IsDownloadInFlight",
                    Prod2ProductId, version, folder),
                "cancelling the last caller must unregister the aborted shared download");
            Assert.AreEqual(0, CountPartFiles(),
                "cancelling the last caller must delete the in-progress .part file");
            Assert.IsFalse(IsCachedFor(Prod2ProductId, version, folder),
                "a cancelled download must NOT be committed into the cache");
            Debug.Log("[AvatarProdE2E][EVIDENCE-CANCEL] product=" + Prod2ProductId +
                      " cancelled at progress=" + observedProgress.ToString("F3") +
                      " | OperationCanceledException | previous visual kept | selection slot released | " +
                      "shared download aborted | no cache entry | no temp file");

            // ================= PART A2 — complete a REAL download/apply ==================
            // The cancelled download intentionally left the slot empty; populate the real
            // production cache entry with a normal (non-cancelled) selection so Part C can
            // prove cache reuse without a re-download.
            var applyStopwatch = Stopwatch.StartNew();
            Task applyFlow = (Task)InvokeStatic(GameType("SkinAvatarApplyFlow"), "SelectAndApplyAsync",
                player, Prod2ProductId, version, detailsUri, folder, CancellationToken.None, null);
            yield return WaitTask(applyFlow, FlowTimeoutSeconds, "SelectAndApplyAsync(" + Prod2ProductId + " download)");
            applyStopwatch.Stop();
            Assert.IsFalse(applyFlow.IsFaulted, "the post-cancel apply must not fault: " + TaskError(applyFlow));
            Assert.IsTrue((bool)TaskResult(applyFlow),
                "a normal selection after the cancelled one must download/import/apply successfully");

            string cachePath1423 = CachePathFor(Prod2ProductId, version, folder);
            Assert.IsTrue(File.Exists(cachePath1423), "the completed download must be cached at " + cachePath1423);
            Assert.AreEqual(Prod2ExpectedFileSize, new FileInfo(cachePath1423).Length,
                "the completed download must be the live-verified file size");
            string recomputed1423 = Sha256Hex(cachePath1423);
            Assert.AreEqual(recomputed1423.ToLowerInvariant(),
                File.ReadAllText(cachePath1423 + ".sha256").Trim().ToLowerInvariant(),
                "SHA256 sidecar must match the recomputed hash of the completed download");
            Assert.AreEqual(Prod2RecordedLiveSha256, recomputed1423.ToLowerInvariant(),
                "the completed download must be byte-identical to today's live GET of product " + Prod2ProductId);
            Assert.AreEqual(0, CountPartFiles(), "no temp files may remain after the completed download");
            Debug.Log("[AvatarProdE2E][EVIDENCE-DOWNLOAD] productId=" + Prod2ProductId +
                      " | url=" + detailsUri + " | fileSize=" + new FileInfo(cachePath1423).Length +
                      " | format=zip | sha256=" + recomputed1423.ToLowerInvariant() +
                      " | cachePath=" + cachePath1423 +
                      " | durationMs=" + applyStopwatch.ElapsedMilliseconds);

            List<GameObject> afterDownload = ActiveVisualChildren(visual);
            Assert.AreEqual(1, afterDownload.Count, "after download: exactly one active model");
            GameObject downloadedModel = afterDownload[0];
            Assert.AreNotSame(placeholder, downloadedModel,
                "after download: the active model must be the newly imported model");
            Assert.IsFalse(placeholder.activeSelf, "after download: the placeholder must be deactivated");
            ModelStats downloadedStats = InspectModel(downloadedModel);
            Assert.GreaterOrEqual(downloadedStats.VertexCount, 1000,
                "after download: a real character mesh must be applied — " + downloadedStats.Summary());
            Assert.GreaterOrEqual(downloadedStats.MaterialCount, 1, "after download: materials must be present");
            Assert.AreEqual(0, downloadedStats.FallbackMaterialCount,
                "after download: the real FBX material must be bound, not FBX_Fallback — " + downloadedStats.Summary());
            Assert.GreaterOrEqual(downloadedStats.TextureCount, 1, "after download: the FBX diffuse texture must be bound");
            Assert.AreEqual(1.8f, downloadedStats.BoundsMaxY - downloadedStats.BoundsMinY, 0.03f,
                "after download: the imported avatar must be normalized to 1.8 m");
            Assert.Less(Vector3.Distance(downloadedStats.BoundsCenter, downloadedModel.transform.position), 0.1f,
                "after download: the imported avatar bounds must be centered at its root");

            // ================= PART B — shared in-flight deduplication ===================
            InvalidateFor(Prod2ProductId, DedupSlotVersion, folder);
            Task taskA = (Task)InvokeStatic(GameType("AvatarDownloadService"), "DownloadAsync",
                detailsUri, Prod2ProductId, DedupSlotVersion, folder, downloadTimeout,
                CancellationToken.None, null, MaxDownloadProbeBytes, null);

            deadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < deadline && InFlightCount() == 0)
                yield return null;
            Assert.Greater(InFlightCount(), 0,
                "the first caller must register a shared in-flight download entry");

            Task taskB = (Task)InvokeStatic(GameType("AvatarDownloadService"), "DownloadAsync",
                detailsUri, Prod2ProductId, DedupSlotVersion, folder, downloadTimeout,
                CancellationToken.None, null, MaxDownloadProbeBytes, null);

            int maxSeen = 0;
            deadline = Time.realtimeSinceStartup + 300f;
            while (Time.realtimeSinceStartup < deadline && !(taskA.IsCompleted && taskB.IsCompleted))
            {
                int n = InFlightCount();
                if (n > maxSeen) maxSeen = n;
                yield return null;
            }
            Assert.IsTrue(taskA.IsCompleted && taskB.IsCompleted,
                "both concurrent callers must complete within the budget (stateA=" + taskA.Status +
                ", stateB=" + taskB.Status + ")");
            Assert.LessOrEqual(maxSeen, 1,
                "concurrent callers must share EXACTLY ONE in-flight download entry (dedup); max observed=" + maxSeen);

            object resultA = TaskResult(taskA);
            object resultB = TaskResult(taskB);
            Assert.IsTrue((bool)GetMemberValue(resultA, "Success"), "caller A must succeed");
            Assert.IsTrue((bool)GetMemberValue(resultB, "Success"), "caller B must succeed");
            string pathA = (string)GetMemberValue(resultA, "LocalPath");
            string pathB = (string)GetMemberValue(resultB, "LocalPath");
            Assert.AreEqual(pathA, pathB, "both concurrent callers must receive the SAME cache file");
            Assert.AreEqual("zip", (string)GetMemberValue(resultA, "Format"), "dedup download must detect the zip format");
            Assert.AreEqual(0, InFlightCount(), "the in-flight slot must be released after completion");
            InvalidateFor(Prod2ProductId, DedupSlotVersion, folder); // probe slot cleanup
            Debug.Log("[AvatarProdE2E][EVIDENCE-DEDUP] two concurrent callers shared one download → " + pathA);

            // ================= PART C — cache reuse through the production flow ==========
            object metaBefore = InvokeStatic(GameType("AvatarCacheService"), "ReadMetadata",
                Prod2ProductId, version, folder);
            Assert.IsNotNull(metaBefore, "metadata must exist before the reuse run");
            string downloadedAtBefore = (string)GetMemberValue(metaBefore, "DownloadedAtUtc");
            long writeBefore = File.GetLastWriteTimeUtc(cachePath1423).Ticks;

            var stopwatch = Stopwatch.StartNew();
            Task flow2 = (Task)InvokeStatic(GameType("SkinAvatarApplyFlow"), "SelectAndApplyAsync",
                player, Prod2ProductId, version, detailsUri, folder, CancellationToken.None, null);
            yield return WaitTask(flow2, FlowTimeoutSeconds, "cache-reuse SelectAndApplyAsync(" + Prod2ProductId + ")");
            stopwatch.Stop();
            Assert.IsFalse(flow2.IsFaulted, "cache-reuse flow must not fault: " + TaskError(flow2));
            Assert.IsTrue((bool)TaskResult(flow2), "the cache-reuse apply must succeed");

            object metaAfter = InvokeStatic(GameType("AvatarCacheService"), "ReadMetadata",
                Prod2ProductId, version, folder);
            Assert.AreEqual(downloadedAtBefore, (string)GetMemberValue(metaAfter, "DownloadedAtUtc"),
                "cache reuse must NOT re-download (metadata DownloadedAtUtc must be unchanged)");
            Assert.AreEqual(writeBefore, File.GetLastWriteTimeUtc(cachePath1423).Ticks,
                "the cache file must be untouched during reuse (no re-download)");
            Assert.AreEqual(0, CountPartFiles(), "no temp files may appear during cache reuse");
            Debug.Log("[AvatarProdE2E][EVIDENCE-CACHEREUSE] product=" + Prod2ProductId +
                      " re-applied from cache without re-download | durationMs=" + stopwatch.ElapsedMilliseconds);

            // The reused model is a REAL applied model (import runs again, download does not).
            List<GameObject> postActive = ActiveVisualChildren(visual);
            Assert.AreEqual(1, postActive.Count, "after reuse: exactly one active model");
            GameObject model = postActive[0];
            Assert.AreNotSame(placeholder, model,
                "after reuse: the active model must be the NEW imported model");
            Assert.IsNotNull(placeholder, "after reuse: the placeholder must still exist");
            Assert.IsFalse(placeholder.activeSelf, "after reuse: the placeholder must be deactivated");
            Assert.AreEqual(visualChildCount0 + 1, visual.childCount, "after reuse: no duplicate hierarchy");
            ModelStats stats = InspectModel(model);
            Assert.GreaterOrEqual(stats.VertexCount, 1000, "after reuse: a real character mesh must be applied — " + stats.Summary());
            Assert.GreaterOrEqual(stats.TextureCount, 1, "after reuse: textures must be bound again");
            Assert.GreaterOrEqual(stats.MaterialCount, 1, "after reuse: materials must be present");
            Assert.AreEqual(1.8f, stats.BoundsMaxY - stats.BoundsMinY, 0.03f,
                "after reuse: the imported avatar must retain the canonical height");
            Assert.Less(Vector3.Distance(stats.BoundsCenter, model.transform.position), 0.1f,
                "after reuse: the imported avatar bounds must be centered at its root");

            Assert.AreEqual(Prod2ProductId, PlayerPrefs.GetString(PersistKey),
                "the reuse selection must be persisted (" + PersistKey + ")");
            Component applier = player.GetComponentInChildren(GameType("MetaAvatarApplier"), true);
            Assert.AreEqual(Prod2ProductId, (string)GetMemberValue(applier, "CurrentAvatarId"),
                "the applier must report the reused avatar id");

            Assert.IsEmpty(errorLogs,
                "cancel + dedup + cache reuse must run without Unity errors; got: " + JoinErrors());
        }

        // ------------------------------------------------------------------ live API

        IEnumerator FetchLiveCatalogBaseline()
        {
            liveApiExpectedCards = 0;
            liveApiReachable = false;
            livePageTexts.Clear();

            for (int page = 1; page <= MaxPages; page++)
            {
                string url = "https://dev-world-3d.metarang.com/model3d-api/v1/avatars?page=" + page + "&limit=" + PageSize;
                string body = null;
                for (int attempt = 0; attempt <= 2 && body == null; attempt++)
                {
                    using (UnityWebRequest request = UnityWebRequest.Get(url))
                    {
                        UnityWebRequestAsyncOperation op = request.SendWebRequest();
                        float deadline = Time.realtimeSinceStartup + PageTimeoutSeconds;
                        while (!op.isDone && Time.realtimeSinceStartup < deadline)
                            yield return null;

                        if (op.isDone && !request.isNetworkError && !request.isHttpError)
                        {
                            body = request.downloadHandler.text;
                            liveApiReachable = true;
                            break;
                        }
                        Debug.LogWarning("[AvatarProdE2E] live baseline page " + page + " attempt " + attempt +
                                         " failed (transient retry): " + request.error);
                        yield return new WaitForSeconds(1.5f);
                    }
                }
                if (body == null) yield break; // page failed after bounded retries

                livePageTexts.Add(body);
                int items = CountItemsInPageJson(body);
                if (items == 0) yield break; // end of the paginator
                liveApiExpectedCards += items;
            }
        }

        static int CountItemsInPageJson(string json)
        {
            const string marker = "\"id\":\"";
            int index = 0, count = 0;
            while ((index = json.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += marker.Length;
            }
            return count;
        }

        IEnumerator HeadDownload(string url)
        {
            headContentLength = 0;
            headStatus = 0;
            for (int attempt = 0; attempt <= 2; attempt++)
            {
                using (UnityWebRequest request = UnityWebRequest.Head(url))
                {
                    UnityWebRequestAsyncOperation op = request.SendWebRequest();
                    float deadline = Time.realtimeSinceStartup + PageTimeoutSeconds;
                    while (!op.isDone && Time.realtimeSinceStartup < deadline)
                        yield return null;

                    if (op.isDone && !request.isNetworkError && !request.isHttpError && request.responseCode == 200)
                    {
                        headStatus = 200;
                        long.TryParse(request.GetResponseHeader("Content-Length"), out headContentLength);
                        yield break;
                    }
                    Debug.LogWarning("[AvatarProdE2E] HEAD attempt " + attempt + " failed: code=" +
                                     (op.isDone ? request.responseCode.ToString() : "timeout") +
                                     " err=" + request.error);
                    yield return new WaitForSeconds(1.5f);
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        static Type GameType(string name) => GetComponentTypeByName(name);

        static Type SkinConfigType() => GetComponentTypeByName("SkinAvatarConfig");

        static Type GetComponentTypeByName(string typeName)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = assembly.GetType("Network_A.Avatar." + typeName);
                if (t != null) return t;
            }
            return null;
        }

        static Type GetGlobalTypeByName(string typeName)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = assembly.GetType(typeName);
                if (t != null) return t;
            }
            return null;
        }

        static object InvokeStatic(Type type, string method, params object[] args)
        {
            MethodInfo chosen = FindMethod(type, method, args, BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(chosen,
                "no compatible static method " + type.Name + "." + method + " with " + args.Length + " parameters");
            return chosen.Invoke(null, args);
        }

        static object InvokeInstance(object target, string method, params object[] args)
        {
            Type type = target.GetType();
            MethodInfo chosen = FindMethod(type, method, args, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(chosen,
                "no compatible instance method " + type.Name + "." + method + " with " + args.Length + " parameters");
            return chosen.Invoke(target, args);
        }

        static MethodInfo FindMethod(Type type, string method, object[] args, BindingFlags flags)
        {
            MethodInfo chosen = null;
            foreach (MethodInfo mi in type.GetMethods(flags))
            {
                if (mi.Name != method || mi.IsSpecialName) continue;
                ParameterInfo[] ps = mi.GetParameters();
                if (ps.Length != args.Length) continue;
                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    object a = args[i];
                    Type pt = ps[i].ParameterType;
                    if (a == null)
                    {
                        if (pt.IsValueType && Nullable.GetUnderlyingType(pt) == null)
                        {
                            ok = false;
                            break;
                        }
                    }
                    else if (!pt.IsInstanceOfType(a))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok)
                {
                    chosen = mi;
                    break;
                }
            }
            return chosen;
        }

        static object GetMemberValue(object obj, string name)
        {
            if (obj == null) return null;
            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null) return f.GetValue(obj);
            PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return p != null ? p.GetValue(obj, null) : null;
        }

        static object TaskResult(Task task)
        {
            PropertyInfo result = task.GetType().GetProperty("Result");
            return result != null ? result.GetValue(task, null) : null;
        }

        static string TaskError(Task task)
        {
            if (task == null || task.Exception == null) return "<none>";
            return task.Exception.InnerException != null
                ? task.Exception.InnerException.Message
                : task.Exception.Message;
        }

        static IEnumerator WaitTask(Task task, float timeoutSeconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(task.IsCompleted, what + " exceeded " + timeoutSeconds + "s");
        }

        static bool TaskEndedCanceled(Task task)
        {
            if (task.IsCanceled) return true;
            if (!task.IsFaulted) return false;
            var stack = new Stack<Exception>();
            stack.Push(task.Exception);
            while (stack.Count > 0)
            {
                Exception ex = stack.Pop();
                if (ex is OperationCanceledException) return true;
                var agg = ex as AggregateException;
                if (agg != null)
                {
                    foreach (Exception inner in agg.InnerExceptions) stack.Push(inner);
                    continue;
                }
                if (ex.InnerException != null) stack.Push(ex.InnerException);
            }
            return false;
        }

        static FieldInfo InFlightField()
        {
            if (inFlightFieldCache == null)
            {
                Type t = GetComponentTypeByName("AvatarDownloadService");
                Assert.IsNotNull(t, "AvatarDownloadService type must exist");
                inFlightFieldCache = t.GetField("InFlight", BindingFlags.NonPublic | BindingFlags.Static);
            }
            Assert.IsNotNull(inFlightFieldCache,
                "AvatarDownloadService.InFlight must exist (shared-download dedup state)");
            return inFlightFieldCache;
        }

        static int InFlightCount()
        {
            IDictionary dict = InFlightField().GetValue(null) as IDictionary;
            return dict == null ? 0 : dict.Count;
        }

        static string CacheDir()
        {
            // Issue #23: the production SkinAvatar flow writes to
            // SkinAvatarConfig.CacheFolderName ("SkinAvatarCache"), NOT the legacy
            // AvatarCache default. Inspecting the wrong folder made the cache and
            // mid-download assertions vacuous (a real defect in this probe).
            object config = InvokeStatic(SkinConfigType(), "Resolve");
            string folder = config != null ? (string)GetMemberValue(config, "CacheFolderName") : null;
            return (string)InvokeStatic(GetComponentTypeByName("AvatarCacheService"), "GetCacheDir",
                string.IsNullOrEmpty(folder) ? (object)null : folder);
        }

        static string CachePathFor(string productId, string version, string folder)
        {
            return (string)InvokeStatic(GetComponentTypeByName("AvatarCacheService"), "GetCachePath",
                productId, version, folder);
        }

        static bool IsCachedFor(string productId, string version, string folder)
        {
            return (bool)InvokeStatic(GetComponentTypeByName("AvatarCacheService"), "IsCached",
                productId, version, folder);
        }

        static void InvalidateFor(string productId, string version, string folder)
        {
            InvokeStatic(GetComponentTypeByName("AvatarCacheService"), "Invalidate", productId, version, folder);
        }

        static string Sha256Hex(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
        }

        static Dictionary<string, string> SnapshotCacheDir()
        {
            var map = new Dictionary<string, string>();
            string dir = CacheDir();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return map;
            foreach (string path in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                var fi = new FileInfo(path);
                map[path] = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            }
            return map;
        }

        static List<string> SnapshotDiff(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            var diffs = new List<string>();
            foreach (KeyValuePair<string, string> kvp in before)
            {
                string v;
                if (!after.TryGetValue(kvp.Key, out v)) diffs.Add("removed: " + kvp.Key);
                else if (v != kvp.Value) diffs.Add("modified: " + kvp.Key);
            }
            foreach (KeyValuePair<string, string> kvp in after)
                if (!before.ContainsKey(kvp.Key)) diffs.Add("added: " + kvp.Key);
            return diffs;
        }

        static int CountPartFiles()
        {
            string dir = CacheDir();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            return Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .Count(p => p.IndexOf(".part", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            p.IndexOf(".tmp", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static GameObject CreateProdPlayer(string name)
        {
            var ground = new GameObject(name + "_TestGround");
            ground.transform.position = new Vector3(0f, -0.05f, 0f);
            ground.AddComponent<BoxCollider>().size = new Vector3(100f, 0.1f, 100f);
            CreatedPlayers.Add(ground);

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.IsNotNull(prefab, "the real SkinAvatar_Net_Player prefab must exist at " + PlayerPrefabPath);
            GameObject player = UnityEngine.Object.Instantiate(prefab);
            player.name = name;
            player.transform.position = new Vector3(0f, 1.05f, 0f);
            player.transform.rotation = Quaternion.identity;
            CreatedPlayers.Add(player);

            // The production spawn path (G7ThreeDModeController) marks the local rig
            // through the same API; this probe instantiates the prefab directly.
            Type identityType = GetGlobalTypeByName("MetaverseNetworkIdentity");
            Assert.IsNotNull(identityType, "the real player prefab type must be available");
            Component identity = player.GetComponent(identityType);
            Assert.IsNotNull(identity, "the real player prefab must carry MetaverseNetworkIdentity");
            MethodInfo setLocalPlayer = identityType.GetMethod("SetLocalPlayer",
                BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(setLocalPlayer, "MetaverseNetworkIdentity.SetLocalPlayer must exist");
            setLocalPlayer.Invoke(identity, new object[] { true });

            Assert.IsNotNull(player.GetComponentInChildren(GetComponentTypeByName("MetaAvatarApplier"), true),
                "the real player prefab must carry MetaAvatarApplier");
            Assert.IsNotNull(player.GetComponent<CharacterController>(),
                "the real player prefab must carry a CharacterController");
            return player;
        }

        // Drops the real player rig onto the probe ground using the production
        // CharacterController. The controller is placed with its bottom exactly on
        // the ground surface (center at groundY + height/2), so later assertions can
        // distinguish avatar application from movement/drift.
        static IEnumerator SettleOnGround(GameObject player)
        {
            Assert.IsNotNull(player, "SettleOnGround requires a player");
            CharacterController controller = player.GetComponent<CharacterController>();
            Assert.IsNotNull(controller, "SettleOnGround requires a CharacterController");

            Physics.SyncTransforms();
            yield return null;

            Vector3 origin = player.transform.position + Vector3.up * 5f;
            RaycastHit[] hits = Physics.RaycastAll(
                origin, Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore);

            float groundY = float.NaN;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider collider = hits[i].collider;
                if (collider == null) continue;
                if (collider.transform == player.transform ||
                    collider.transform.IsChildOf(player.transform))
                    continue;
                if (hits[i].distance < bestDistance)
                {
                    bestDistance = hits[i].distance;
                    groundY = hits[i].point.y;
                }
            }

            Assert.IsFalse(float.IsNaN(groundY), "SettleOnGround requires a ground collider beneath the player");

            float halfHeight = Mathf.Max(controller.height * 0.5f, controller.radius);
            player.transform.position = new Vector3(
                player.transform.position.x,
                groundY + halfHeight,
                player.transform.position.z);

            Physics.SyncTransforms();
            yield return null;
            yield return null;
        }

        static List<GameObject> ActiveVisualChildren(Transform visual)
        {
            var list = new List<GameObject>();
            for (int i = 0; i < visual.childCount; i++)
            {
                Transform child = visual.GetChild(i);
                if (child.gameObject.activeSelf) list.Add(child.gameObject);
            }
            return list;
        }

        static int CountDescendants(Transform root)
        {
            int count = 0;
            foreach (Transform _ in root) count += 1 + CountDescendants(_);
            return count;
        }

        static ModelStats InspectModel(GameObject root)
        {
            var stats = new ModelStats();
            stats.ChildCount = CountDescendants(root.transform);

            bool boundsStarted = false;
            Bounds bounds = new Bounds(Vector3.zero, Vector3.zero);

            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                stats.RendererCount++;
                if (boundsStarted) bounds.Encapsulate(renderer.bounds);
                else
                {
                    bounds = renderer.bounds;
                    boundsStarted = true;
                }

                Mesh mesh = null;
                var skinned = renderer as SkinnedMeshRenderer;
                if (skinned != null) mesh = skinned.sharedMesh;
                else
                {
                    MeshFilter filter = renderer.GetComponent<MeshFilter>();
                    if (filter != null) mesh = filter.sharedMesh;
                }
                if (mesh != null)
                {
                    stats.MeshCount++;
                    stats.VertexCount += mesh.vertexCount;
                    stats.TriangleCount += mesh.triangles.Length / 3;
                }

                foreach (Material material in renderer.sharedMaterials)
                {
                    if (material == null) continue;
                    stats.MaterialCount++;
                    if (material.name != null &&
                        material.name.StartsWith("FBX_Fallback", StringComparison.OrdinalIgnoreCase))
                    {
                        stats.FallbackMaterialCount++;
                    }
                    if (material.mainTexture != null)
                    {
                        stats.TextureCount++;
                        continue;
                    }
                    if (material.HasProperty("_BaseMap") && material.GetTexture("_BaseMap") != null)
                    {
                        stats.TextureCount++;
                        continue;
                    }
                    if (material.HasProperty("_MainTex") && material.GetTexture("_MainTex") != null)
                        stats.TextureCount++;
                }
            }

            stats.BoundsMinY = boundsStarted ? bounds.min.y : 0f;
            stats.BoundsMaxY = boundsStarted ? bounds.max.y : 0f;
            stats.BoundsCenter = boundsStarted ? bounds.center : Vector3.zero;
            return stats;
        }

        struct ModelStats
        {
            public int RendererCount, MeshCount, VertexCount, TriangleCount, MaterialCount, TextureCount, ChildCount;
            public int FallbackMaterialCount;
            public float BoundsMinY, BoundsMaxY;
            public Vector3 BoundsCenter;

            public string Summary()
            {
                return "renderers=" + RendererCount +
                       " meshes=" + MeshCount +
                       " vertices=" + VertexCount +
                       " triangles=" + TriangleCount +
                       " materials=" + MaterialCount +
                       " fallbackMaterials=" + FallbackMaterialCount +
                       " textures=" + TextureCount +
                       " transforms=" + ChildCount +
                       " boundsY=[" + BoundsMinY.ToString("F2") + ".." + BoundsMaxY.ToString("F2") + "]" +
                       " boundsCenter=" + BoundsCenter.ToString("F2");
            }
        }

        // ------------------------------------------------------------------ journey helpers

        static void DestroySelectorLeftovers()
        {
            string[] leftovers =
            {
                "Meta Avatar Selector UI",
                "Skin Avatar Selector UI",
                "AvatarSelector_Mobile",
                "SkinAvatarSelector_Panel"
            };
            foreach (string leftover in leftovers)
            {
                GameObject go = GameObject.Find(leftover);
                if (go != null) UnityEngine.Object.Destroy(go);
            }
        }

        static Component FindSkinSelectorUi()
        {
            Type uiType = GetComponentTypeByName("SkinAvatarSelectorUI");
            if (uiType == null) return null;
            GameObject root = GameObject.Find(SkinUiRootName);
            return root != null ? root.GetComponentInChildren(uiType, true) : null;
        }

        static bool SkinIsBusy()
        {
            Component ui = FindSkinSelectorUi();
            if (ui == null) return false;
            PropertyInfo prop = ui.GetType().GetProperty("IsBusy");
            return prop != null && Equals(prop.GetValue(ui, null), true);
        }

        static int CountCards(GameObject panel)
        {
            Transform grid = FindChildRecursive(panel.transform, GridName);
            if (grid == null) return 0;
            int count = 0;
            foreach (Transform child in grid)
                if (child.name.StartsWith("Card_", StringComparison.Ordinal)) count++;
            return count;
        }

        static int CountSceneRootsNamed(string name)
        {
            int count = 0;
            Scene scene = SceneManager.GetActiveScene();
            foreach (GameObject root in scene.GetRootGameObjects())
                if (root.name == name) count++;
            return count;
        }

        static Transform FindChildRecursive(Transform parent, string name)
        {
            if (parent.name == name) return parent;
            foreach (Transform child in parent)
            {
                Transform found = FindChildRecursive(child, name);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>
        /// GameObject.Find only returns active objects. The launcher now hides the legacy
        /// SkinAvatar open button, so this probe must find it while inactive.
        /// </summary>
        static GameObject FindSceneObjectIncludingInactive(string name)
        {
            Scene scene = SceneManager.GetActiveScene();
            foreach (Transform candidate in UnityEngine.Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (candidate != null && candidate.name == name && candidate.gameObject.scene == scene)
                    return candidate.gameObject;
            }
            return null;
        }

        string JoinErrors() => string.Join(" | ", errorLogs);
    }
}
