using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Network_A.Avatar.Tests
{
    public class Model3dStorageUrlResolverTests
    {
        const string UpstreamSample =
            "https://model3d.ir/storage/products/1403/avatar/woman/3D-1314.jpg";
        const string ProxiedSample =
            "https://dev-world-3d.metarang.com/model3d-storage/products/1403/avatar/woman/3D-1314.jpg";

        readonly List<UnityEngine.Object> ownedObjects = new List<UnityEngine.Object>();
        readonly List<GameObject> sceneObjects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (int i = sceneObjects.Count - 1; i >= 0; i--)
            {
                if (sceneObjects[i] != null) UnityEngine.Object.DestroyImmediate(sceneObjects[i]);
            }
            sceneObjects.Clear();

            for (int i = ownedObjects.Count - 1; i >= 0; i--)
            {
                if (ownedObjects[i] != null) UnityEngine.Object.DestroyImmediate(ownedObjects[i]);
            }
            ownedObjects.Clear();
        }

        [Test]
        public void Resolve_RoutesExampleStorageUrlThroughMetarangProxy()
        {
            Assert.AreEqual(ProxiedSample, Model3dStorageUrlResolver.Resolve(UpstreamSample));
            Assert.AreEqual(
                "https://dev-world-3d.metarang.com/model3d-storage/products/1403/avatar/woman/3D-1317.jpg",
                Model3dStorageUrlResolver.Resolve(
                    "https://model3d.ir/storage/products/1403/avatar/woman/3D-1317.jpg"));
        }

        [Test]
        public void Resolve_PreservesPathQueryEncodingAndFragmentVerbatim()
        {
            const string upstream =
                "https://model3d.ir/storage/products/a%20b/%D8%AA%D8%B5%D9%88%DB%8C%D8%B1%2F1.jpg" +
                "?token=a%2Fb&x=1%202&empty=#frag%20ment";
            const string expected =
                "https://dev-world-3d.metarang.com/model3d-storage/products/a%20b/%D8%AA%D8%B5%D9%88%DB%8C%D8%B1%2F1.jpg" +
                "?token=a%2Fb&x=1%202&empty=#frag%20ment";

            Assert.AreEqual(expected, Model3dStorageUrlResolver.Resolve(upstream));
        }

        [Test]
        public void Resolve_IsIdempotentAndNeverDoubleConverts()
        {
            string resolved = Model3dStorageUrlResolver.Resolve(UpstreamSample);
            Assert.AreEqual(ProxiedSample, resolved);
            Assert.AreEqual(ProxiedSample, Model3dStorageUrlResolver.Resolve(resolved));
            string nested = Model3dStorageUrlResolver.Resolve(
                "https://model3d.ir/storage/https://model3d.ir/storage/a.jpg");
            Assert.AreEqual(
                "https://dev-world-3d.metarang.com/model3d-storage/https://model3d.ir/storage/a.jpg",
                nested,
                "suffix must be preserved verbatim without recursive rewriting");
            Assert.AreEqual(nested, Model3dStorageUrlResolver.Resolve(nested));
        }

        [Test]
        public void Resolve_LeavesApiEndpointsAndUnrelatedUrlsUntouched()
        {
            string[] untouched =
            {
                "https://model3d.ir/api/v1/avatars/1422/download",
                "https://model3d.ir/api/v1/avatars?page=1",
                "https://api.model3d.ir/docs/openapi.yaml",
                "https://dev-world-3d.metarang.com/model3d-api/v1/avatars/1422/download",
                "https://example.com/storage/products/1403/avatar/woman/3D-1314.jpg",
                "https://cdn.model3d.ir/storage/products/1.jpg",
                "https://model3d.ir.evil.example/storage/products/1.jpg",
                "https://notmodel3d.ir/storage/products/1.jpg",
                "https://model3d.ir/storages/products/1.jpg",
                "https://model3d.ir/storage-other/products/1.jpg",
                "https://model3d.ir:8443/storage/products/1.jpg",
                "ftp://model3d.ir/storage/products/1.jpg"
            };

            foreach (string url in untouched)
            {
                Assert.AreEqual(url, Model3dStorageUrlResolver.Resolve(url),
                    "unrelated or API URL must not be modified: " + url);
                Assert.IsFalse(Model3dStorageUrlResolver.IsModel3dStorageUrl(url),
                    "must not identify as Model3D storage: " + url);
            }
        }

        [Test]
        public void Resolve_HandlesNullEmptyWhitespaceAndStorageRoots()
        {
            Assert.IsNull(Model3dStorageUrlResolver.Resolve(null));
            Assert.AreEqual(string.Empty, Model3dStorageUrlResolver.Resolve(string.Empty));
            Assert.AreEqual("   ", Model3dStorageUrlResolver.Resolve("   "));
            Assert.AreEqual(ProxiedSample,
                Model3dStorageUrlResolver.Resolve("  " + UpstreamSample + "  "));

            Assert.AreEqual("https://dev-world-3d.metarang.com/model3d-storage/",
                Model3dStorageUrlResolver.Resolve("https://model3d.ir/storage/"));
            Assert.AreEqual("https://dev-world-3d.metarang.com/model3d-storage/",
                Model3dStorageUrlResolver.Resolve("https://model3d.ir/storage"));
            Assert.AreEqual("https://dev-world-3d.metarang.com/model3d-storage/?token=a%2Fb",
                Model3dStorageUrlResolver.Resolve("https://model3d.ir/storage?token=a%2Fb"));
        }

        [Test]
        public void Resolve_HandlesHttpUppercaseHostAndExplicitDefaultPort()
        {
            Assert.AreEqual("https://dev-world-3d.metarang.com/model3d-storage/file.glb",
                Model3dStorageUrlResolver.Resolve("http://model3d.ir/storage/file.glb"));
            Assert.AreEqual("https://dev-world-3d.metarang.com/model3d-storage/file.glb",
                Model3dStorageUrlResolver.Resolve("HTTPS://MODEL3D.IR/storage/file.glb"));
            Assert.AreEqual("https://dev-world-3d.metarang.com/model3d-storage/file.zip?x=1",
                Model3dStorageUrlResolver.Resolve("https://model3d.ir:443/storage/file.zip?x=1"));
            Assert.AreEqual("https://dev-world-3d.metarang.com/model3d-storage/file.zip",
                Model3dStorageUrlResolver.Resolve("http://model3d.ir:80/storage/file.zip"));
        }

        sealed class FakeEndpoints : IMeta3dAvatarEndpoints
        {
            public string ThumbnailUrl =
                "https://model3d.ir/storage/products/1403/avatar/woman/3D-1314.jpg?token=a%2Fb&size=1#frag";
            public int GetAvatarsCalls;

            public Task<ApiResult<Meta3dAvatarPage>> GetAvatarsAsync(
                string categorySlug, int page, int limit, CancellationToken ct = default)
            {
                GetAvatarsCalls++;
                var pageData = new Meta3dAvatarPage
                {
                    current_page = page,
                    last_page = 1,
                    per_page = 100,
                    total = 1,
                    data = new List<Meta3dAvatarListItem>
                    {
                        new Meta3dAvatarListItem
                        {
                            id = "1422",
                            name = "Character One",
                            thumbnail_url = ThumbnailUrl,
                            category = "woman"
                        }
                    }
                };
                return Task.FromResult(ApiResult<Meta3dAvatarPage>.Ok(pageData));
            }

            public Task<ApiResult<Meta3dAvatarDetailData>> GetAvatarDetailAsync(
                string avatarId, CancellationToken ct = default)
            {
                var detail = new Meta3dAvatarDetailData
                {
                    id = avatarId,
                    name = "Character One",
                    thumbnail_url = ThumbnailUrl,
                    category = "woman",
                    format = "zip"
                };
                return Task.FromResult(ApiResult<Meta3dAvatarDetailData>.Ok(detail));
            }

            public string BuildAvatarDownloadUrl(string avatarId)
            {
                return "https://dev-world-3d.metarang.com/model3d-api/v1/avatars/" + avatarId + "/download";
            }
        }

        [UnityTest]
        public IEnumerator Meta3dAvatarCatalog_RoutesThumbnailFieldsThroughProxyAndKeepsApiDownload()
        {
            var go = new GameObject("ResolverCatalogTest");
            sceneObjects.Add(go);
            var catalog = go.AddComponent<Meta3dAvatarCatalog>();
            var fake = new FakeEndpoints();
            catalog.SetEndpointsForTesting(fake);

            const string expectedThumbnail =
                "https://dev-world-3d.metarang.com/model3d-storage/products/1403/avatar/woman/3D-1314.jpg" +
                "?token=a%2Fb&size=1#frag";

            Task<ApiResult<List<AvatarCatalogEntry>>> listTask =
                catalog.GetAvatarProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => listTask.IsCompleted);

            Assert.IsFalse(listTask.IsFaulted, listTask.Exception?.ToString());
            Assert.IsTrue(listTask.Result.Success, listTask.Result.Message);
            Assert.AreEqual(1, listTask.Result.Data.Count);
            Assert.AreEqual(expectedThumbnail, listTask.Result.Data[0].ThumbnailUri);

            Task<ApiResult<AvatarProductDetails>> detailTask =
                catalog.GetProductDetailsAsync("1422", CancellationToken.None);
            yield return new WaitUntil(() => detailTask.IsCompleted);

            Assert.IsFalse(detailTask.IsFaulted, detailTask.Exception?.ToString());
            Assert.IsTrue(detailTask.Result.Success, detailTask.Result.Message);
            Assert.AreEqual(expectedThumbnail, detailTask.Result.Data.PreviewImageUri);
            Assert.AreEqual(
                "https://dev-world-3d.metarang.com/model3d-api/v1/avatars/1422/download",
                detailTask.Result.Data.DownloadUri,
                "API download endpoint must stay untouched");
        }

        [UnityTest]
        public IEnumerator SkinAvatarCatalogService_RoutesThumbnailFieldsThroughProxyAndKeepsApiDownload()
        {
            var config = ScriptableObject.CreateInstance<SkinAvatarConfig>();
            ownedObjects.Add(config);
            var fake = new FakeEndpoints();
            var service = new SkinAvatarCatalogService(config, fake);

            const string expectedThumbnail =
                "https://dev-world-3d.metarang.com/model3d-storage/products/1403/avatar/woman/3D-1314.jpg" +
                "?token=a%2Fb&size=1#frag";

            Task<ApiResult<List<AvatarCatalogEntry>>> listTask =
                service.GetProductsAsync(CancellationToken.None);
            yield return new WaitUntil(() => listTask.IsCompleted);

            Assert.IsFalse(listTask.IsFaulted, listTask.Exception?.ToString());
            Assert.IsTrue(listTask.Result.Success, listTask.Result.Message);
            Assert.AreEqual(1, listTask.Result.Data.Count);
            Assert.AreEqual(expectedThumbnail, listTask.Result.Data[0].ThumbnailUri);

            Task<ApiResult<AvatarProductDetails>> detailTask =
                service.GetProductDetailsAsync("1422", CancellationToken.None);
            yield return new WaitUntil(() => detailTask.IsCompleted);

            Assert.IsFalse(detailTask.IsFaulted, detailTask.Exception?.ToString());
            Assert.IsTrue(detailTask.Result.Success, detailTask.Result.Message);
            Assert.AreEqual(expectedThumbnail, detailTask.Result.Data.PreviewImageUri);
            Assert.AreEqual(
                "https://dev-world-3d.metarang.com/model3d-api/v1/avatars/1422/download",
                detailTask.Result.Data.DownloadUri,
                "API download endpoint must stay untouched");
        }
    }
}
