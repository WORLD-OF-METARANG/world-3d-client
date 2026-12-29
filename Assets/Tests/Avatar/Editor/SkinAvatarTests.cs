// ---------------------------------------------------------------------------
// SkinAvatarTests.cs
//
// Dedicated SkinAvatar feature (category/type id "skin_avatar_1") coverage:
//   1. SkinAvatarConfig      - local legacy identity ("skin_avatar_1"), dedicated
//                              cache folder, unsafe-folder normalization.
//   2. Meta3d DTO parsing    - REAL captured API JSON shapes (paginator, detail,
//                              empty result) round-trip through JsonUtility.
//   3. SkinAvatarCatalogService - pagination aggregation, dedupe, invalid-item
//                              skip, empty=Ok, partial success, hard failure,
//                              category filter, verified download URL, all via a
//                              fake IMeta3dAvatarEndpoints (no network).
//   4. SkinAvatarSelectorUI/SkinAvatarCardController - cards == exactly the valid
//                              API items, reopen dedupe, per-card Select button,
//                              NO model download during browsing.
//   5. SkinAvatarApplyFlow   - duplicate selection rejection, validation failures
//                              (previous visual preserved), cache-hit reuse
//                              (dummy URL never touched, file untouched).
//   6. Format + archive      - content-signature detection (FBX/ZIP/GLB) and
//                              AvatarArchiveService extraction classification.
//   7. Multiplayer           - MetaAvatarNetSync.CommitSelectedProductId →
//                              RealtimePlayerMovementSender.AvatarId.
//
// Log assertions: expected [SkinAvatar] report lines are captured through the
// public SkinAvatarApplyFlow.LogSink instead of the console (no LogAssert noise).
// ---------------------------------------------------------------------------
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Network_A.Avatar;
using Network_A.GameIntegration.Movement;

// Disambiguate from UnityEngine.CompressionLevel (texture compression enum).
using CompressionLevel = System.IO.Compression.CompressionLevel;

namespace Network_A.Avatar.Tests
{
    public class SkinAvatarTests
    {
        const string TestGlbPath = "Assets/Tests/Avatar/Fixtures/test_avatar.glb";
        const string TestCacheFolder = "SkinAvatarCache_SkinAvatarTests";

        readonly List<string> capturedFlowLogs = new List<string>();

        readonly List<UnityEngine.Object> testObjects = new List<UnityEngine.Object>();
        readonly List<GameObject> testSceneObjects = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            Assert.IsTrue(File.Exists(TestGlbPath), $"Test fixture missing: {TestGlbPath}");
            // Capture the SkinAvatar selection report lines through the public sink so
            // expected logs never trip LogAssert and unexpected ones can be asserted.
            SkinAvatarApplyFlow.LogSink = message => capturedFlowLogs.Add(message);
        }

        [TearDown]
        public void TearDown()
        {
            SkinAvatarApplyFlow.LogSink = null; // restore the Unity console default
            foreach (GameObject go in testSceneObjects)
            {
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
            testSceneObjects.Clear();
            foreach (UnityEngine.Object obj in testObjects)
            {
                if (obj != null) UnityEngine.Object.DestroyImmediate(obj);
            }
            testObjects.Clear();
        }

        GameObject TrackSceneObject(GameObject go)
        {
            testSceneObjects.Add(go);
            return go;
        }

        T Track<T>(T asset) where T : UnityEngine.Object
        {
            testObjects.Add(asset);
            return asset;
        }

        static AvatarCatalogEntry Entry(string id, string name = null, string thumb = null)
        {
            return new AvatarCatalogEntry { ProductId = id, DisplayName = name ?? id, ThumbnailUri = thumb };
        }

        static string PageJson(int lastPage, params AvatarCatalogEntry[] items)
        {
            var sb = new StringBuilder();
            sb.Append("{\"data\":{\"data\":[");
            for (int i = 0; i < items.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":\"").Append(items[i].ProductId).Append('"');
                if (!string.IsNullOrEmpty(items[i].DisplayName))
                    sb.Append(",\"name\":\"").Append(items[i].DisplayName).Append('"');
                if (!string.IsNullOrEmpty(items[i].ThumbnailUri))
                    sb.Append(",\"thumbnail_url\":\"").Append(items[i].ThumbnailUri).Append('"');
                sb.Append(",\"category\":\"woman\"}");
            }
            sb.Append("],\"current_page\":1,\"last_page\":").Append(lastPage)
              .Append(",\"per_page\":100,\"total\":").Append(items.Length * lastPage)
              .Append(",\"next_page_url\":null,\"prev_page_url\":null}}");
            return sb.ToString();
        }

        /// <summary>Fake IMeta3dAvatarEndpoints: canned JSON pages/details, call counters, no network.</summary>
        sealed class FakeAvatarEndpoints : IMeta3dAvatarEndpoints
        {
            public readonly List<string> Pages = new List<string>();
            public readonly HashSet<int> FailPages = new HashSet<int>();
            public string DetailJson;
            public bool DetailFails;

            public int GetAvatarsCalls;
            public int GetDetailCalls;
            public int BuildUrlCalls;
            public string LastCategory;
            public int LastPage;
            public int LastLimit;
            public string LastDetailId;

            public Task<ApiResult<Meta3dAvatarPage>> GetAvatarsAsync(string categorySlug, int page, int limit, CancellationToken ct = default)
            {
                GetAvatarsCalls++;
                LastCategory = categorySlug;
                LastPage = page;
                LastLimit = limit;

                if (FailPages.Contains(page - 1))
                    return Task.FromResult(ApiResult<Meta3dAvatarPage>.Fail("page " + page + " failed", 500));

                int index = page - 1;
                if (index < 0 || index >= Pages.Count)
                    return Task.FromResult(ApiResult<Meta3dAvatarPage>.Fail("no page " + page, 404));

                Meta3dAvatarListEnvelope envelope = JsonUtility.FromJson<Meta3dAvatarListEnvelope>(Pages[index]);
                return Task.FromResult(ApiResult<Meta3dAvatarPage>.Ok(envelope != null ? envelope.data : null));
            }

            public Task<ApiResult<Meta3dAvatarDetailData>> GetAvatarDetailAsync(string avatarId, CancellationToken ct = default)
            {
                GetDetailCalls++;
                LastDetailId = avatarId;
                if (DetailFails)
                    return Task.FromResult(ApiResult<Meta3dAvatarDetailData>.Fail("detail failed", 500));
                Meta3dAvatarDetailEnvelope envelope = JsonUtility.FromJson<Meta3dAvatarDetailEnvelope>(DetailJson ?? "{}");
                return Task.FromResult(ApiResult<Meta3dAvatarDetailData>.Ok(envelope != null ? envelope.data : null));
            }

            public string BuildAvatarDownloadUrl(string avatarId)
            {
                BuildUrlCalls++;
                // Same deterministic shape as the production Meta3dAvatarApiClient.
                return "https://dev-world-3d.metarang.com/model3d-api/v1/avatars/" + avatarId + "/download";
            }
        }

        SkinAvatarConfig NewConfig(int pageSize = 100, int maxPages = 5, string categorySlug = "")
        {
            var config = ScriptableObject.CreateInstance<SkinAvatarConfig>();
            config.catalogPageSize = pageSize;
            config.catalogMaxPages = maxPages;
            config.categorySlug = categorySlug;
            return Track(config);
        }

        static async Task<ApiResult<List<AvatarCatalogEntry>>> AwaitCatalog(SkinAvatarCatalogService service)
        {
            // The fake endpoints complete synchronously (Task.FromResult); the state machine
            // never yields, so awaiting directly is safe and keeps the test on the main thread.
            return await service.GetProductsAsync(CancellationToken.None);
        }

        // =====================================================================
        // 1. SkinAvatarConfig — local legacy identity
        // =====================================================================

        [Test]
        public void SkinAvatarConfig_Defaults_CarrySkinAvatarIdentity()
        {
            Assert.AreEqual("skin_avatar_1", SkinAvatarConfig.DefaultTypeId);
            Assert.AreEqual("SkinAvatarCache", SkinAvatarConfig.DefaultCacheFolder);

            var config = Track(ScriptableObject.CreateInstance<SkinAvatarConfig>());
            Assert.AreEqual("skin_avatar_1", config.TypeId, "empty typeId must fall back to the verified default");
            Assert.AreEqual("SkinAvatarCache", config.CacheFolderName);
            Assert.AreEqual(Model3dAvatarConfig.DefaultBaseUrl, config.baseUrl);
        }

        [Test]
        public void SkinAvatarConfig_UnsafeCacheFolder_FallsBackToDefault()
        {
            var config = Track(ScriptableObject.CreateInstance<SkinAvatarConfig>());
            config.cacheFolderName = "../evil";
            Assert.AreEqual("SkinAvatarCache", config.CacheFolderName, "path traversal must not escape the cache folder");
            config.cacheFolderName = "a/b";
            Assert.AreEqual("SkinAvatarCache", config.CacheFolderName);
            config.cacheFolderName = "C:\\absolute";
            Assert.AreEqual("SkinAvatarCache", config.CacheFolderName);
            config.cacheFolderName = "  ";
            Assert.AreEqual("SkinAvatarCache", config.CacheFolderName);
            config.cacheFolderName = "SkinAvatarCache";
            Assert.AreEqual("SkinAvatarCache", config.CacheFolderName);
        }

        [Test]
        public void SkinAvatarConfig_TypeId_MatchesLegacyApplierDefault()
        {
            // "skin_avatar_1" is the project's LOCAL legacy skin id: it must stay the
            // MetaAvatarApplier serialized default so the SkinAvatar feature and the
            // local skin agree (the applier constant itself is private).
            var host = TrackSceneObject(new GameObject("Local_Player_ApplierDefaultCheck"));
            MetaAvatarApplier applier = host.AddComponent<MetaAvatarApplier>();
            var so = new UnityEditor.SerializedObject(applier);
            UnityEditor.SerializedProperty defaultId = so.FindProperty("defaultAvatarId");
            Assert.IsNotNull(defaultId, "the applier serialized default must be present");
            Assert.AreEqual(SkinAvatarConfig.DefaultTypeId, defaultId.stringValue,
                "SkinAvatarConfig.DefaultTypeId must equal the applier's default skin id");
        }

        [Test]
        public void LocalSkinWithoutVisual_IsSoftSuccessAndPersists()
        {
            var host = TrackSceneObject(new GameObject("Local_Player_LocalSkinWithoutVisual"));
            MetaAvatarApplier applier = host.AddComponent<MetaAvatarApplier>();
            Transform visualRoot = TrackSceneObject(new GameObject("Visual")).transform;
            visualRoot.SetParent(host.transform, false);
            applier.VisualRoot = visualRoot;

            applier.ApplyAvatar(SkinAvatarConfig.DefaultTypeId, savePersisted: true);

            Assert.AreEqual(SkinAvatarConfig.DefaultTypeId, applier.CurrentAvatarId,
                "a missing local skin visual must not block selection");
            Assert.AreEqual(SkinAvatarConfig.DefaultTypeId, MetaAvatarApplier.GetPersistedAvatarId(),
                "a local skin soft-success must persist its selection");
            Assert.IsTrue(MetaAvatarApplier.IsLocalSkinAvatarId(SkinAvatarConfig.DefaultTypeId));
        }

        // =====================================================================
        // 2. DTO parsing — REAL captured API JSON (verified live)
        // =====================================================================

        [Test]
        public void DtoParsing_AvatarPage_RealCapturedJson()
        {
            // Shape captured live: GET https://dev-world-3d.metarang.com/model3d-api/v1/avatars?page=1&limit=5
            const string json =
                "{\"data\":{\"data\":[" +
                "{\"id\":\"1422\",\"name\":\"Character One\",\"thumbnail_url\":\"https://model3d.ir/storage/thumbs/1422.jpg\",\"category\":\"woman\"}," +
                "{\"id\":\"1425\",\"name\":\"Character Two\",\"thumbnail_url\":\"https://model3d.ir/storage/thumbs/1425.jpg\",\"category\":\"man\"}" +
                "],\"current_page\":1,\"last_page\":26,\"per_page\":5,\"total\":128," +
                "\"next_page_url\":\"https://dev-world-3d.metarang.com/model3d-api/v1/avatars?page=2\",\"prev_page_url\":null}}";

            Meta3dAvatarListEnvelope envelope = JsonUtility.FromJson<Meta3dAvatarListEnvelope>(json);
            Assert.IsNotNull(envelope);
            Assert.IsNotNull(envelope.data);
            Assert.AreEqual(2, envelope.data.data.Count);
            Assert.AreEqual("1422", envelope.data.data[0].id);
            Assert.AreEqual("Character One", envelope.data.data[0].name);
            Assert.AreEqual("woman", envelope.data.data[0].category);
            Assert.AreEqual(26, envelope.data.last_page);
            Assert.AreEqual(128, envelope.data.total);
            Assert.AreEqual(1, envelope.data.current_page);
        }

        [Test]
        public void DtoParsing_AvatarDetail_RealCapturedJson()
        {
            // Shape captured live: GET https://dev-world-3d.metarang.com/model3d-api/v1/avatars/{id}
            const string json =
                "{\"data\":{\"id\":\"1422\",\"name\":\"Character One\"," +
                "\"thumbnail_url\":\"https://model3d.ir/storage/thumbs/1422.jpg\",\"category\":\"woman\"," +
                "\"format\":\"zip\",\"file_size\":123456," +
                "\"attributes\":[{\"id\":1,\"name\":\"Hair\",\"slug\":\"hair\",\"value\":\"long\"}]," +
                "\"tags\":[\"woman\"]," +
                "\"files\":[{\"name\":\"model.zip\",\"size\":123456,\"format\":\"zip\"}]}}";

            Meta3dAvatarDetailEnvelope envelope = JsonUtility.FromJson<Meta3dAvatarDetailEnvelope>(json);
            Assert.IsNotNull(envelope);
            Assert.IsNotNull(envelope.data);
            Assert.AreEqual("1422", envelope.data.id);
            Assert.AreEqual("zip", envelope.data.format);
            Assert.AreEqual(123456, envelope.data.file_size);
            Assert.AreEqual(1, envelope.data.attributes.Count);
            Assert.AreEqual("hair", envelope.data.attributes[0].slug);
            Assert.AreEqual(1, envelope.data.files.Count);
            Assert.AreEqual("model.zip", envelope.data.files[0].name);
        }

        [Test]
        public void DtoParsing_EmptyPage_IsLegitimateEmptyResult()
        {
            // Verified live: GET /v1/avatars?category=skin_avatar_1 → total: 0, empty data array.
            const string json = "{\"data\":{\"data\":[],\"current_page\":1,\"last_page\":1,\"per_page\":5,\"total\":0}}";
            Meta3dAvatarListEnvelope envelope = JsonUtility.FromJson<Meta3dAvatarListEnvelope>(json);
            Assert.IsNotNull(envelope.data);
            Assert.AreEqual(0, envelope.data.data.Count);
            Assert.AreEqual(0, envelope.data.total);
        }

        // =====================================================================
        // 3. SkinAvatarCatalogService (fake endpoints, no network)
        // =====================================================================

        [UnityTest]
        public IEnumerator Catalog_PaginationAggregatesDedupesAndCapsPages()
        {
            SkinAvatarConfig config = NewConfig(pageSize: 100, maxPages: 2);
            var fake = new FakeAvatarEndpoints();
            fake.Pages.Add(PageJson(5, Entry("1422", "Product A"), Entry("1425", "Product B")));   // page 1 (last_page=5!)
            fake.Pages.Add(PageJson(5, Entry("1425", "Product B dup"), Entry("1430", "Product C"))); // page 2 (duplicate id)
            fake.Pages.Add(PageJson(5, Entry("1999", "Never loaded")));                            // page 3 beyond the cap
            var service = new SkinAvatarCatalogService(config, fake);

            Task<ApiResult<List<AvatarCatalogEntry>>> task = AwaitCatalog(service);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, task.Exception?.ToString());
            ApiResult<List<AvatarCatalogEntry>> result = task.Result;
            Assert.IsTrue(result.Success, result.Message);
            Assert.IsNotNull(result.Data);

            // Dedupe + aggregation: ids 1422, 1425, 1430 (duplicate 1425 collapsed).
            CollectionAssert.AreEqual(
                new[] { "1422", "1425", "1430" },
                result.Data.Select(e => e.ProductId).ToArray(),
                "catalog must aggregate pages and collapse duplicate ids");
            Assert.AreEqual("Product A", result.Data[0].DisplayName);

            // Page cap honored: only pages 1 and 2 were requested (config.catalogMaxPages = 2).
            Assert.AreEqual(2, fake.GetAvatarsCalls);
            Assert.AreEqual(100, fake.LastLimit);
        }

        [UnityTest]
        public IEnumerator Catalog_EmptyResult_IsOkNotError()
        {
            SkinAvatarConfig config = NewConfig();
            var fake = new FakeAvatarEndpoints();
            fake.Pages.Add("{\"data\":{\"data\":[],\"current_page\":1,\"last_page\":1,\"per_page\":100,\"total\":0}}");
            var service = new SkinAvatarCatalogService(config, fake);

            Task<ApiResult<List<AvatarCatalogEntry>>> task = AwaitCatalog(service);
            yield return new WaitUntil(() => task.IsCompleted);

            ApiResult<List<AvatarCatalogEntry>> result = task.Result;
            Assert.IsTrue(result.Success, "HTTP 200 with zero items is a legitimate empty catalog, not an error");
            Assert.IsNotNull(result.Data);
            Assert.AreEqual(0, result.Data.Count);
        }

        [UnityTest]
        public IEnumerator Catalog_InvalidItemsSkipped()
        {
            SkinAvatarConfig config = NewConfig();
            var fake = new FakeAvatarEndpoints();
            // One item without an id and one with an empty id must be skipped; only "1422" survives.
            fake.Pages.Add("{\"data\":{\"data\":[" +
                           "{\"name\":\"no-id\"}," +
                           "{\"id\":\"\",\"name\":\"empty-id\"}," +
                           "{\"id\":\"1422\",\"name\":\"Valid Product\"}" +
                           "],\"last_page\":1,\"total\":3}}");
            var service = new SkinAvatarCatalogService(config, fake);

            Task<ApiResult<List<AvatarCatalogEntry>>> task = AwaitCatalog(service);
            yield return new WaitUntil(() => task.IsCompleted);

            ApiResult<List<AvatarCatalogEntry>> result = task.Result;
            Assert.IsTrue(result.Success);
            Assert.AreEqual(1, result.Data.Count, "invalid items (no/empty id) must be skipped");
            Assert.AreEqual("1422", result.Data[0].ProductId);
            Assert.AreEqual("Valid Product", result.Data[0].DisplayName);
        }

        [UnityTest]
        public IEnumerator Catalog_FirstPageFailure_IsHardError()
        {
            SkinAvatarConfig config = NewConfig();
            var fake = new FakeAvatarEndpoints { FailPages = { 0 } };
            var service = new SkinAvatarCatalogService(config, fake);

            Task<ApiResult<List<AvatarCatalogEntry>>> task = AwaitCatalog(service);
            yield return new WaitUntil(() => task.IsCompleted);

            ApiResult<List<AvatarCatalogEntry>> result = task.Result;
            Assert.IsFalse(result.Success, "a failed FIRST page is a hard failure");
            Assert.AreEqual(500, result.StatusCode);
            Assert.AreEqual(1, fake.GetAvatarsCalls, "no further pages may be requested after a first-page failure");
        }

        [UnityTest]
        public IEnumerator Catalog_LaterPageFailure_PartialSuccess()
        {
            SkinAvatarConfig config = NewConfig();
            var fake = new FakeAvatarEndpoints { FailPages = { 1 } };
            fake.Pages.Add(PageJson(3, Entry("1422", "Product A"), Entry("1425", "Product B")));
            fake.Pages.Add(null); // page 2 fails (flagged); page 3 must not be requested
            var service = new SkinAvatarCatalogService(config, fake);

            Task<ApiResult<List<AvatarCatalogEntry>>> task = AwaitCatalog(service);
            yield return new WaitUntil(() => task.IsCompleted);

            ApiResult<List<AvatarCatalogEntry>> result = task.Result;
            Assert.IsTrue(result.Success, "a failed LATER page keeps earlier pages (partial success)");
            Assert.AreEqual(2, result.Data.Count);
            Assert.AreEqual(2, fake.GetAvatarsCalls, "page 3 must not be requested after a later-page failure");
        }

        [UnityTest]
        public IEnumerator Catalog_Details_BuildsVerifiedDownloadUrlAndVersion()
        {
            SkinAvatarConfig config = NewConfig();
            var fake = new FakeAvatarEndpoints
            {
                DetailJson = "{\"data\":{\"id\":\"1422\",\"name\":\"Character One\",\"format\":\"zip\"," +
                             "\"category\":\"woman\",\"files\":[{\"name\":\"model.zip\",\"size\":1,\"format\":\"zip\"}]}}"
            };
            var service = new SkinAvatarCatalogService(config, fake);

            Task<ApiResult<AvatarProductDetails>> task = service.GetProductDetailsAsync("1422", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            ApiResult<AvatarProductDetails> result = task.Result;
            Assert.IsTrue(result.Success, result.Message);
            Assert.IsNotNull(result.Data);
            Assert.AreEqual("1422", result.Data.ProductId);
            Assert.AreEqual("zip", result.Data.Version, "the product format maps to the apply version");
            StringAssert.EndsWith("/v1/avatars/1422/download", result.Data.DownloadUri,
                "the download URL must be the verified deterministic endpoint");
            StringAssert.StartsWith("https://dev-world-3d.metarang.com/model3d-api/v1", result.Data.DownloadUri);
            StringAssert.Contains("Category: woman", result.Data.Description);
            Assert.AreEqual(1, fake.GetDetailCalls);
            Assert.AreEqual(0, fake.GetAvatarsCalls, "browsing details must not re-fetch the whole catalog");
        }

        [UnityTest]
        public IEnumerator Catalog_CategoryFilterAndTypeId()
        {
            // Default: empty slug → null filter (all avatar products = verified SkinAvatar set).
            var fakeEmpty = new FakeAvatarEndpoints();
            fakeEmpty.Pages.Add(PageJson(1, Entry("1422")));
            var serviceEmpty = new SkinAvatarCatalogService(NewConfig(), fakeEmpty);
            Task<ApiResult<List<AvatarCatalogEntry>>> t1 = AwaitCatalog(serviceEmpty);
            yield return new WaitUntil(() => t1.IsCompleted);
            Assert.IsNull(fakeEmpty.LastCategory, "empty categorySlug must pass a null category filter");
            Assert.AreEqual("skin_avatar_1", serviceEmpty.TypeId);

            // Explicit slug is passed through untouched.
            var fakeFiltered = new FakeAvatarEndpoints();
            fakeFiltered.Pages.Add(PageJson(1, Entry("1422")));
            var serviceFiltered = new SkinAvatarCatalogService(NewConfig(categorySlug: "woman"), fakeFiltered);
            Task<ApiResult<List<AvatarCatalogEntry>>> t2 = AwaitCatalog(serviceFiltered);
            yield return new WaitUntil(() => t2.IsCompleted);
            Assert.AreEqual("woman", fakeFiltered.LastCategory);
        }

        [Test]
        public void Catalog_ProductionDownloadUrl_IsDeterministic()
        {
            // The production client builds the verified endpoint shape (pure string work).
            var client = new Meta3dAvatarApiClient(Model3dAvatarConfig.DefaultBaseUrl, null, 30);
            Assert.AreEqual("https://dev-world-3d.metarang.com/model3d-api/v1/avatars/1422/download",
                client.BuildAvatarDownloadUrl("1422"));
            Assert.IsNull(client.BuildAvatarDownloadUrl(" "));
        }

        // =====================================================================
        // 4. SkinAvatarCardController + SkinAvatarSelectorUI (cards == items)
        // =====================================================================

        [Test]
        public void CardController_CreateBindAndStates()
        {
            var parent = TrackSceneObject(new GameObject("CardParent", typeof(RectTransform)));
            RectTransform parentRect = parent.GetComponent<RectTransform>();

            SkinAvatarCardController card = SkinAvatarCardController.Create(parentRect, "1422", null, null, null);
            TrackSceneObject(card.gameObject);
            Assert.IsNotNull(card, "card creation must succeed");
            Assert.AreEqual("Card_1422", card.gameObject.name);

            card.Bind(Entry("1422", "Product"));
            Assert.AreEqual("1422", card.ProductId);
            StringAssert.Contains("Product", card.NameText.OriginalText, "the bound display name must be stored unshaped");
            StringAssert.Contains("1422", card.IdText.text);

            // Every card carries its own Select button; the card body only highlights.
            Assert.IsNotNull(card.SelectButton, "per-card Select button is required");
            Assert.IsNotNull(card.CardButton);

            int selectEvents = 0;
            int cardSelectedEvents = 0;
            card.SelectRequested += c => selectEvents++;
            card.CardSelected += c => cardSelectedEvents++;

            card.SelectButton.onClick.Invoke();
            card.CardButton.onClick.Invoke();
            Assert.AreEqual(1, selectEvents, "SelectButton must raise SelectRequested");
            Assert.AreEqual(1, cardSelectedEvents, "card body must raise CardSelected");

            card.SetSelected(true);
            Assert.IsTrue(card.Check.gameObject.activeSelf, "selection badge must show when selected");
            card.SetSelected(false);
            Assert.IsFalse(card.Check.gameObject.activeSelf);

            card.SetInteractable(false);
            Assert.IsFalse(card.SelectButton.interactable, "locked card must disable its Select button");
            card.SetInteractable(true);
            Assert.IsTrue(card.SelectButton.interactable);
        }

        [Test]
        public void Selector_Cards_RenderExactlyValidItems()
        {
            var host = TrackSceneObject(new GameObject("SkinAvatarSelectorUITest"));
            SkinAvatarSelectorUI ui = host.AddComponent<SkinAvatarSelectorUI>();
            var grid = TrackSceneObject(new GameObject("Grid", typeof(RectTransform)));
            RectTransform gridRect = grid.GetComponent<RectTransform>();

            // NOTE: cards == exactly the valid API items — no local-skin card, no hardcoding.
            var entries = new List<AvatarCatalogEntry>
            {
                Entry("1422", "Product A"),
                Entry("1425", "Product B"),
                Entry("1430", "Product C")
            };

            int created = ui.RenderCards(entries, gridRect);
            Assert.AreEqual(3, created, "one card per valid API item");
            Assert.AreEqual(3, ui.Cards.Count);
            CollectionAssert.AreEqual(
                new[] { "1422", "1425", "1430" },
                ui.Cards.Select(c => c.ProductId).ToArray());
            Assert.IsTrue(ui.Cards.All(c => c.gameObject.name.StartsWith("Card_", StringComparison.Ordinal)));
            Assert.IsFalse(ui.Cards.Any(c => c.ProductId == "skin_avatar_1"),
                "the grid must NOT contain a local-skin card");
        }

        [Test]
        public void Selector_Cards_ReopenDoesNotDuplicate()
        {
            var host = TrackSceneObject(new GameObject("SkinAvatarSelectorUITest"));
            SkinAvatarSelectorUI ui = host.AddComponent<SkinAvatarSelectorUI>();
            RectTransform gridRect = TrackSceneObject(new GameObject("Grid", typeof(RectTransform))).GetComponent<RectTransform>();

            var entries = new List<AvatarCatalogEntry> { Entry("1422"), Entry("1425"), Entry("1430") };

            ui.RenderCards(entries, gridRect);
            int afterFirstOpen = ui.Cards.Count;

            // Reopen path: RenderCards always clears previous cards first.
            ui.RenderCards(entries, gridRect);
            Assert.AreEqual(afterFirstOpen, ui.Cards.Count, "re-rendering must never duplicate cards");

            // Same list containing duplicates collapses to one card per id.
            var withDuplicates = new List<AvatarCatalogEntry> { Entry("1422"), Entry("1422"), Entry("1430"), Entry("1430") };
            ui.RenderCards(withDuplicates, gridRect);
            Assert.AreEqual(2, ui.Cards.Count, "duplicate ids must collapse to a single card");
        }

        [UnityTest]
        public IEnumerator Selector_Browse_DoesNotDownloadModelsOrStartSelection()
        {
            SkinAvatarConfig config = NewConfig();
            var fake = new FakeAvatarEndpoints();
            fake.Pages.Add(PageJson(1, Entry("1422", "Product A"), Entry("1425", "Product B")));
            var catalog = new SkinAvatarCatalogService(config, fake);

            var host = TrackSceneObject(new GameObject("SkinAvatarSelectorUITest"));
            SkinAvatarSelectorUI ui = host.AddComponent<SkinAvatarSelectorUI>();
            ui.SetCatalog(catalog);
            RectTransform gridRect = TrackSceneObject(new GameObject("Grid", typeof(RectTransform))).GetComponent<RectTransform>();

            ApiResult<List<AvatarCatalogEntry>> result = default;
            Task<ApiResult<List<AvatarCatalogEntry>>> catalogTask = catalog.GetProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => catalogTask.IsCompleted);
            result = catalogTask.Result;

            Assert.IsTrue(result.Success);
            int created = ui.RenderCards(result.Data, gridRect);
            Assert.AreEqual(2, created);

            // Lazy-loading contract: browsing built cards but performed ZERO detail
            // requests, built ZERO download URLs, and started ZERO selections.
            Assert.AreEqual(1, fake.GetAvatarsCalls, "only the product list was fetched");
            Assert.AreEqual(0, fake.GetDetailCalls, "product details are fetched only on explicit Select");
            Assert.AreEqual(0, fake.BuildUrlCalls, "download URLs are only built for a selection");
            Assert.AreEqual(0, SkinAvatarApplyFlow.ActiveSelectionCount, "no selection may be in flight while browsing");
            Assert.IsFalse(ui.IsBusy);
        }

        // =====================================================================
        // 5. SkinAvatarApplyFlow — duplicate guard, validation, cache reuse
        // =====================================================================

        [Test]
        public void ApplyFlow_DuplicateSelectionRejected()
        {
            var player = TrackSceneObject(new GameObject("Local_Player_SkinAvatarDupTest"));
            var other = TrackSceneObject(new GameObject("Local_Player_Other"));
            Assert.IsFalse(SkinAvatarApplyFlow.TryBeginSelection(null, "1422"), "null player can never start a selection");

            // First claim wins.
            Assert.IsTrue(SkinAvatarApplyFlow.TryBeginSelection(player, "1422"));
            Assert.IsTrue(SkinAvatarApplyFlow.IsInFlight(player, "1422"));

            // Duplicate button event for the same player+product+version must be rejected.
            Assert.IsFalse(SkinAvatarApplyFlow.TryBeginSelection(player, "1422"));

            // A different version, a different product, or a different player each get
            // their OWN slot (the in-flight key is player|product|version).
            Assert.IsTrue(SkinAvatarApplyFlow.TryBeginSelection(player, "1422", "glb"));
            Assert.IsTrue(SkinAvatarApplyFlow.TryBeginSelection(player, "1430"));
            Assert.IsTrue(SkinAvatarApplyFlow.TryBeginSelection(other, "1422"));
            Assert.AreEqual(4, SkinAvatarApplyFlow.ActiveSelectionCount);

            // Releasing a slot only clears THAT slot.
            SkinAvatarApplyFlow.EndSelection(player, "1422");
            Assert.IsFalse(SkinAvatarApplyFlow.IsInFlight(player, "1422"), "the versionless slot is released");
            Assert.IsTrue(SkinAvatarApplyFlow.IsInFlight(player, "1422", "glb"), "the glb-versioned slot is still held");

            SkinAvatarApplyFlow.EndSelection(player, "1422", "glb");
            SkinAvatarApplyFlow.EndSelection(player, "1430");
            SkinAvatarApplyFlow.EndSelection(other, "1422");
            Assert.AreEqual(0, SkinAvatarApplyFlow.ActiveSelectionCount, "every Begin must be released by its End");
        }

        [UnityTest]
        public IEnumerator ApplyFlow_ValidationFailures_KeepPreviousVisual()
        {
            var player = TrackSceneObject(new GameObject("Local_Player_SkinAvatarValidation"));
            MetaAvatarApplier applier = player.AddComponent<MetaAvatarApplier>();
            Transform visualRoot = TrackSceneObject(new GameObject("Visual")).transform;
            visualRoot.SetParent(player.transform, false);
            applier.VisualRoot = visualRoot;

            // "Previous visual": the legacy local skin, applied as a simple object.
            var previous = TrackSceneObject(new GameObject("PreviousVisual"));
            previous.transform.SetParent(visualRoot, false);
            Assert.IsTrue(applier.ApplyRuntimeAvatar("skin_avatar_1", previous));
            Assert.AreEqual("skin_avatar_1", applier.CurrentAvatarId);

            // Null player → validation failure.
            Task<bool> t1 = SkinAvatarApplyFlow.SelectAndApplyAsync(
                null, "1422", "glb", "https://dev-world-3d.metarang.com/model3d-api/v1/avatars/1422/download", TestCacheFolder, CancellationToken.None);
            yield return new WaitUntil(() => t1.IsCompleted);
            Assert.IsFalse(t1.Result, "no player target → selection must fail closed");

            // Empty product id → validation failure.
            Task<bool> t2 = SkinAvatarApplyFlow.SelectAndApplyAsync(
                player, "  ", "glb", "https://dev-world-3d.metarang.com/model3d-api/v1/avatars/1422/download", TestCacheFolder, CancellationToken.None);
            yield return new WaitUntil(() => t2.IsCompleted);
            Assert.IsFalse(t2.Result);

            // Empty download URL → validation failure (nothing may be downloaded).
            Task<bool> t3 = SkinAvatarApplyFlow.SelectAndApplyAsync(
                player, "1422", "glb", "", TestCacheFolder, CancellationToken.None);
            yield return new WaitUntil(() => t3.IsCompleted);
            Assert.IsFalse(t3.Result);

            // The previous visual must be preserved after every failure.
            Assert.AreEqual("skin_avatar_1", applier.CurrentAvatarId, "failed apply must keep the previous avatar id");
            Assert.IsTrue(previous.activeSelf, "failed apply must keep the previous visual in place");
            Assert.AreEqual(0, SkinAvatarApplyFlow.ActiveSelectionCount, "failed selections must release their in-flight slot");

            Assert.IsNotEmpty(capturedFlowLogs, "every validation failure must produce a [SkinAvatar] report line");
            StringAssert.Contains("[SkinAvatar]", capturedFlowLogs[0], "flow failures are reported under the [SkinAvatar] prefix");
        }

        [UnityTest]
        public IEnumerator ApplyFlow_CacheHit_ReusesCacheAppliesModel()
        {
            string productId = "skin_avatar_cache_test";
            string version = "glb";
            byte[] glbBytes = File.ReadAllBytes(TestGlbPath);

            // Pre-seed the dedicated SkinAvatar cache exactly like a prior download would:
            // file + checksum sidecar + metadata (format glb, size matching).
            AvatarCacheService.WriteCache(productId, version, glbBytes, TestCacheFolder);
            AvatarCacheService.WriteMetadata(productId, version, new AvatarCacheService.CacheEntryMetadata
            {
                ProductId = productId,
                Version = version,
                Format = "glb",
                FileSize = glbBytes.Length
            }, TestCacheFolder);
            Assert.IsTrue(AvatarCacheService.IsCached(productId, version, TestCacheFolder), "pre-seeded cache entry must validate");

            string cachePath = AvatarCacheService.GetCachePath(productId, version, TestCacheFolder);
            StringAssert.Contains("SkinAvatarCache_SkinAvatarTests", cachePath, "the SkinAvatar cache is a dedicated folder");
            DateTime before = File.GetLastWriteTimeUtc(cachePath);

            var player = TrackSceneObject(new GameObject("Local_Player_SkinAvatarCacheTest"));
            MetaAvatarApplier applier = player.AddComponent<MetaAvatarApplier>();
            Transform visualRoot = TrackSceneObject(new GameObject("Visual")).transform;
            visualRoot.SetParent(player.transform, false);
            applier.VisualRoot = visualRoot;

            // The URL is deliberately unroutable: on a cache hit it is NEVER touched.
            Task<bool> task = SkinAvatarApplyFlow.SelectAndApplyAsync(
                player, productId, version, "https://invalid.invalid/never-used.zip", TestCacheFolder, CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);
            Assert.IsFalse(task.IsFaulted, task.Exception?.ToString());
            Assert.IsTrue(task.Result, "cache-hit apply must succeed without any network access");

            // Applied to the player: the imported GLB model lives under the Visual root.
            Assert.AreEqual(productId, applier.CurrentAvatarId);
            Assert.Greater(visualRoot.childCount, 0, "the applied model must be parented under VisualRoot");
            GameObject model = visualRoot.GetChild(0).gameObject;

            // Cache reuse proof: the cache file was NOT rewritten (no re-download).
            Assert.AreEqual(before, File.GetLastWriteTimeUtc(cachePath), "cache hit must reuse the file byte-for-byte");

            // Selection report was logged under the [SkinAvatar] prefix.
            Assert.IsTrue(capturedFlowLogs.Any(l => l.Contains("[SkinAvatar]") && l.Contains("cache hit")),
                "the selection report must state the cache hit; logs: " + string.Join(" | ", capturedFlowLogs));

            AvatarCacheService.Invalidate(productId, version, TestCacheFolder);
            if (model != null) UnityEngine.Object.DestroyImmediate(model);
        }

        [UnityTest]
        public IEnumerator ApplyFlow_CacheMiss_InvalidProductFailsClosed()
        {
            // No cache entry + unroutable URL: the flow must fail cleanly (no exception,
            // no in-flight leak, previous visual untouched) — the lazy download failure path.
            string productId = "skin_avatar_never_downloaded";
            AvatarCacheService.Invalidate(productId, "glb", TestCacheFolder);
            Assert.IsFalse(AvatarCacheService.IsCached(productId, "glb", TestCacheFolder));

            var player = TrackSceneObject(new GameObject("Local_Player_SkinAvatarMissTest"));
            MetaAvatarApplier applier = player.AddComponent<MetaAvatarApplier>();
            Transform visualRoot = TrackSceneObject(new GameObject("Visual")).transform;
            visualRoot.SetParent(player.transform, false);
            applier.VisualRoot = visualRoot;
            var previous = TrackSceneObject(new GameObject("PreviousVisual"));
            previous.transform.SetParent(visualRoot, false);
            applier.ApplyRuntimeAvatar("skin_avatar_1", previous);

            Task<bool> task = SkinAvatarApplyFlow.SelectAndApplyAsync(
                player, productId, "glb", "https://invalid.invalid/never-used.zip", TestCacheFolder, CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, task.Exception?.ToString());
            Assert.IsFalse(task.Result, "an unreachable model must fail closed");
            Assert.AreEqual("skin_avatar_1", applier.CurrentAvatarId, "failed download must keep the previous avatar");
            Assert.IsTrue(previous.activeSelf, "failed download must keep the previous visual");
            Assert.AreEqual(0, SkinAvatarApplyFlow.ActiveSelectionCount);
        }

        // =====================================================================
        // 6. Format detection + ZIP extraction
        // =====================================================================

        [Test]
        public void FormatDetection_ContentSignaturesWin()
        {
            byte[] fbx = Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0\0\0\0");
            Assert.AreEqual("fbx", AvatarApplyService.DetectContentFormat(fbx));

            byte[] zip = { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00 };
            Assert.AreEqual("zip", AvatarApplyService.DetectContentFormat(zip));

            byte[] glb = Encoding.ASCII.GetBytes("glTF");
            Assert.AreEqual("glb", AvatarApplyService.DetectContentFormat(glb));

            byte[] gzip = { 0x1F, 0x8B, 0x08 };
            Assert.AreEqual("gzip", AvatarApplyService.DetectContentFormat(gzip));

            // A lone '{' is NOT glTF (Issue 23: insufficient evidence).
            byte[] loneBrace = Encoding.ASCII.GetBytes("{\"something\":");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(loneBrace));

            Assert.IsNull(AvatarApplyService.DetectContentFormat(null));
            Assert.IsNull(AvatarApplyService.DetectContentFormat(new byte[0]));
        }

        [UnityTest]
        public IEnumerator Archive_ZipWithFbxAndTextures_ClassifiesAndCleansUp()
        {
            string zipPath = Path.Combine(Path.GetTempPath(), "skin_avatar_" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    ZipArchiveEntry modelEntry = zip.CreateEntry("model.fbx", CompressionLevel.NoCompression);
                    byte[] fbx = SyntheticFbx.BuildQuadFbx(7500);
                    using (Stream stream = modelEntry.Open()) stream.Write(fbx, 0, fbx.Length);

                    ZipArchiveEntry textureEntry = zip.CreateEntry("textures/diffuse.jpg", CompressionLevel.NoCompression);
                    byte[] texture = { 1, 2, 3, 4 };
                    using (Stream stream = textureEntry.Open()) stream.Write(texture, 0, texture.Length);
                }

                Task<AvatarArchiveService.ArchiveInspection> task =
                    AvatarArchiveService.ExtractAsync(zipPath, "skin_avatar_zip_test", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);
                Assert.IsFalse(task.IsFaulted, task.Exception?.ToString());

                AvatarArchiveService.ArchiveInspection inspection = task.Result;
                Assert.IsTrue(inspection.Success, inspection.Error);
                Assert.AreEqual(1, inspection.FbxCount, "the binary FBX must be classified");
                Assert.AreEqual(1, inspection.TextureCount, "the texture must be classified");
                Assert.AreEqual(0, inspection.GlbCount);
                StringAssert.EndsWith("model.fbx", inspection.FbxPath);
                Assert.IsTrue(Directory.Exists(inspection.ExtractDir));

                AvatarArchiveService.CleanUp(inspection);
                Assert.IsFalse(Directory.Exists(inspection.ExtractDir), "CleanUp must delete the extraction directory");
            }
            finally
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
            }
        }

        // =====================================================================
        // 7. Multiplayer — commit path
        // =====================================================================

        [Test]
        public void NetSync_CommitSelectedProductId_PropagatesToMovementSender()
        {
            var player = TrackSceneObject(new GameObject("Local_Player_SkinAvatarNetSyncTest"));
            player.AddComponent<MetaAvatarApplier>();
            MetaAvatarNetSync netSync = player.AddComponent<MetaAvatarNetSync>();
            RealtimePlayerMovementSender sender = player.AddComponent<RealtimePlayerMovementSender>();

            // EditMode never runs Awake, so the serialized ref is wired via the public setter
            // (exactly what the production scene wiring achieves through the Inspector).
            netSync.MovementSender = sender;

            // Same commit path SkinAvatarSelectorUI uses after a successful apply.
            netSync.CommitSelectedProductId("1422", "7");

            Assert.AreEqual("1422", netSync.SelectedProductId);
            Assert.AreEqual("7", netSync.SelectedProductRevision);
            Assert.AreEqual("1422", sender.AvatarId, "the movement snapshot must carry the committed product id");
            Assert.AreEqual("7", sender.AvatarRevision);
        }
    }
}
