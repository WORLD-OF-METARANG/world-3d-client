using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Network_A.Avatar;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// Focused pagination tests for Meta3dAvatarCatalog.GetAvatarProductsAsync.
    /// Uses a canned IMeta3dAvatarEndpoints (no network) and the catalog's public
    /// SetEndpointsForTesting seam. Covers the confirmed defect: pages beyond the old
    /// catalogMaxPages cap (default 5) must still be fetched when the API reports them.
    /// </summary>
    public class Meta3dAvatarCatalogPaginationTests
    {
        readonly List<GameObject> sceneObjects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var go in sceneObjects)
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            sceneObjects.Clear();
        }

        Meta3dAvatarCatalog CreateCatalogWithEndpoints(IMeta3dAvatarEndpoints endpoints)
        {
            var go = new GameObject("TestCatalog");
            sceneObjects.Add(go);
            var catalog = go.AddComponent<Meta3dAvatarCatalog>();
            catalog.SetEndpointsForTesting(endpoints);
            return catalog;
        }

        static string PageJson(int currentPage, int lastPage, params (string id, string name)[] items)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("{\"data\":{\"data\":[");
            for (int i = 0; i < items.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":\"").Append(items[i].id).Append("\",\"name\":\"").Append(items[i].name)
                  .Append("\",\"category\":\"woman\"}");
            }
            sb.Append("],\"current_page\":").Append(currentPage);
            sb.Append(",\"last_page\":").Append(lastPage);
            sb.Append(",\"per_page\":100,\"total\":").Append(items.Length).Append("}}");
            return sb.ToString();
        }

        /// <summary>Fake IMeta3dAvatarEndpoints: canned JSON pages, call counters, no network.</summary>
        sealed class FakeEndpoints : IMeta3dAvatarEndpoints
        {
            public readonly List<string> Pages = new List<string>();
            public int GetAvatarsCalls;
            public int LastPage;
            public int LastLimit;
            public string LastCategory;
            public CancellationToken LastToken;

            public Task<ApiResult<Meta3dAvatarPage>> GetAvatarsAsync(string categorySlug, int page, int limit, CancellationToken ct = default)
            {
                GetAvatarsCalls++;
                LastCategory = categorySlug;
                LastPage = page;
                LastLimit = limit;
                LastToken = ct;

                int index = page - 1;
                if (index < 0 || index >= Pages.Count)
                    return Task.FromResult(ApiResult<Meta3dAvatarPage>.Fail("no page " + page, 404));

                Meta3dAvatarListEnvelope envelope = JsonUtility.FromJson<Meta3dAvatarListEnvelope>(Pages[index]);
                return Task.FromResult(ApiResult<Meta3dAvatarPage>.Ok(envelope != null ? envelope.data : null));
            }

            public Task<ApiResult<Meta3dAvatarDetailData>> GetAvatarDetailAsync(string avatarId, CancellationToken ct = default)
                => Task.FromResult(ApiResult<Meta3dAvatarDetailData>.Fail("not used by pagination tests", 0));

            public string BuildAvatarDownloadUrl(string avatarId) => null;
        }

        // =====================================================================
        // Pagination — page count driven by API last_page, not the old maxPages cap
        // =====================================================================

        [UnityTest]
        public IEnumerator Pagination_FetchesEveryReportedPage_BeyondOldCap()
        {
            // 7 pages (> old cap of 5), 2 unique ids each = 14 entries.
            var fake = new FakeEndpoints();
            for (int p = 1; p <= 7; p++)
                fake.Pages.Add(PageJson(p, 7, (id: "p" + p + "_a", "A" + p), (id: "p" + p + "_b", "B" + p)));
            var catalog = CreateCatalogWithEndpoints(fake);

            var task = catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, task.Exception?.ToString());
            var result = task.Result;
            Assert.IsTrue(result.Success, result.Message);
            Assert.IsNotNull(result.Data);
            Assert.AreEqual(14, result.Data.Count, "every reported page must be fetched");
            Assert.AreEqual(7, fake.GetAvatarsCalls, "all 7 pages must be requested, not capped at 5");
        }

        [UnityTest]
        public IEnumerator Pagination_RespectsSmallLastPage()
        {
            var fake = new FakeEndpoints();
            fake.Pages.Add(PageJson(1, 2, ("1", "One")));
            fake.Pages.Add(PageJson(2, 2, ("2", "Two")));
            var catalog = CreateCatalogWithEndpoints(fake);

            var task = catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success);
            Assert.AreEqual(2, result.Data.Count);
            Assert.AreEqual(2, fake.GetAvatarsCalls, "must stop at last_page=2, not fetch extra pages");
        }

        [UnityTest]
        public IEnumerator Pagination_MissingLastPage_FetchesOnlyPage1()
        {
            // last_page = 0 (missing) -> must not loop; only page 1 fetched.
            var fake = new FakeEndpoints();
            fake.Pages.Add("{\"data\":{\"data\":[{\"id\":\"1\",\"name\":\"One\",\"category\":\"woman\"}],\"current_page\":1,\"last_page\":0,\"per_page\":100,\"total\":1}}");
            var catalog = CreateCatalogWithEndpoints(fake);

            var task = catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success);
            Assert.AreEqual(1, result.Data.Count);
            Assert.AreEqual(1, fake.GetAvatarsCalls);
        }

        [UnityTest]
        public IEnumerator Pagination_AbsurdLastPage_NoInfiniteLoop()
        {
            // Absurd last_page (int.MaxValue) must not loop forever; fall back to page 1 only.
            var fake = new FakeEndpoints();
            fake.Pages.Add(PageJson(1, int.MaxValue, ("1", "One")));
            var catalog = CreateCatalogWithEndpoints(fake);

            var task = catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success);
            Assert.AreEqual(1, result.Data.Count);
            Assert.AreEqual(1, fake.GetAvatarsCalls);
        }

        [UnityTest]
        public IEnumerator Pagination_EmptyResult_OkNotError()
        {
            var fake = new FakeEndpoints();
            fake.Pages.Add("{\"data\":{\"data\":[],\"current_page\":1,\"last_page\":1,\"per_page\":100,\"total\":0}}");
            var catalog = CreateCatalogWithEndpoints(fake);

            var task = catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success, "HTTP 200 with zero items must be Ok, not an error");
            Assert.IsNotNull(result.Data);
            Assert.AreEqual(0, result.Data.Count);
            Assert.AreEqual(1, fake.GetAvatarsCalls);
        }

        [UnityTest]
        public IEnumerator Pagination_DedupeAcrossPages()
        {
            // "1425" appears on both pages; must collapse to one entry.
            var fake = new FakeEndpoints();
            fake.Pages.Add(PageJson(1, 3, ("1422", "A"), ("1425", "B")));
            fake.Pages.Add(PageJson(2, 3, ("1425", "B dup"), ("1430", "C")));
            fake.Pages.Add(PageJson(3, 3, ("1440", "D")));
            var catalog = CreateCatalogWithEndpoints(fake);

            var task = catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success);
            CollectionAssert.AreEqual(new[] { "1422", "1425", "1430", "1440" },
                result.Data.Select(e => e.ProductId).ToArray());
            Assert.AreEqual(3, fake.GetAvatarsCalls);
        }

        [UnityTest]
        public IEnumerator Pagination_CancellationTokenForwarded()
        {
            var cts = new CancellationTokenSource();
            var fake = new FakeEndpoints();
            fake.Pages.Add(PageJson(1, 2, ("1", "One")));
            fake.Pages.Add(PageJson(2, 2, ("2", "Two")));
            var catalog = CreateCatalogWithEndpoints(fake);

            var task = catalog.GetAvatarProductsAsync(cts.Token);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success);
            Assert.AreEqual(2, fake.GetAvatarsCalls);
            Assert.AreEqual(cts.Token, fake.LastToken, "cancellation token must be forwarded to every page request");
            cts.Dispose();
        }

        // =====================================================================
        // Category — one Inspector field, forwarded as the category= query value
        // =====================================================================

        [UnityTest]
        public IEnumerator Category_InspectorSlug_IsForwardedToEveryPage()
        {
            var fake = new FakeEndpoints();
            fake.Pages.Add(PageJson(1, 2, ("1", "One")));
            fake.Pages.Add(PageJson(2, 2, ("2", "Two")));
            var catalog = CreateCatalogWithEndpoints(fake);
            catalog.CategorySlug = "woman";

            var task = catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsTrue(task.Result.Success, task.Result.Message);
            Assert.AreEqual(2, fake.GetAvatarsCalls);
            Assert.AreEqual("woman", fake.LastCategory,
                "the Inspector CategorySlug must be sent as category=woman on every page");
        }

        [UnityTest]
        public IEnumerator Category_Empty_OmitsCategoryQueryParameter()
        {
            var fake = new FakeEndpoints();
            fake.Pages.Add(PageJson(1, 1, ("1", "One")));
            var catalog = CreateCatalogWithEndpoints(fake);
            catalog.CategorySlug = "";

            var task = catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsTrue(task.Result.Success, task.Result.Message);
            Assert.IsNull(fake.LastCategory,
                "an empty CategorySlug must omit the category parameter (all avatars)");
        }
    }
}
