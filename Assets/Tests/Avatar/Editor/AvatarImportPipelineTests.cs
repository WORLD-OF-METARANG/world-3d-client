// ---------------------------------------------------------------------------
// AvatarImportPipelineTests.cs
//
// Issue 23 continuation: verifies the content-signature dispatch and the full
// download -> cache -> import -> instantiate -> apply pipeline in
// AvatarApplyService:
//   1. DetectContentFormat   - all content signatures (ZIP x3, GLB, AssetBundle
//                              x3, binary FBX, gzip, JSON glTF incl. BOM),
//                              garbage/empty/short inputs return null safely.
//   2. InstantiateFromBytes  - content wins over lying metadata (the real
//                              Meta3D products are ZIP+FBX even when metadata
//                              claims GLB), raw FBX routing, minimal valid GLB
//                              import (triangle), corrupted GLB, gzip and
//                              .gltf JSON meaningful failures, garbage with
//                              and without usable metadata.
//   3. InstantiateFromPath   - ZIP+FBX+texture file, missing/empty path,
//                              metadata-fallback on an unrecognized file.
//   4. Installation pipeline - ApplyAsync download failure PRESERVES the
//                              current avatar; ApplyAsync via file:// URL
//                              installs and swaps avatars; repeated selection
//                              creates no duplicates; ApplyRuntimeAvatar swap
//                              destroys the previous runtime instance.
//
// Uses the synthetic binary FBX builder from AvatarIssue23FbxArchiveTests
// (same test assembly). EditMode-safe: importers run on the editor
// synchronization context (Issue 23 fix) and every Unity object created here
// is cleaned up in TearDown.
// ---------------------------------------------------------------------------
using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Network_A.Avatar;

// Disambiguate from UnityEngine.CompressionLevel (texture compression enum).
using CompressionLevel = System.IO.Compression.CompressionLevel;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// Windows-flake robustness for test temp files: a freshly written file can be
    /// held briefly by an external handle (antivirus/indexer scan) when the test
    /// finally block deletes it, surfacing as "The process cannot access the file
    /// ... because it is being used by another process" (observed once as an
    /// IOException in Path_GarbageWithZipMetadata's finally block). A short bounded
    /// retry turns that environmental race into a clean cleanup.
    /// </summary>
    internal static class TestFileCleanup
    {
        public static void DeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            for (int attempt = 0; ; attempt++)
            {
                try { File.Delete(path); return; }
                catch (IOException) when (attempt < 4) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) when (attempt < 4) { Thread.Sleep(100); }
            }
        }
    }

    public class AvatarImportPipelineTests
    {
        const string TestCacheFolder = "AvatarCache_Issue23Tests";
        const string SkinAvatarPlayerPrefabPath =
            "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net_Player.prefab";
        const string SkinAvatarModelPrefabPath =
            "Assets/Prefab/Grpc_Prefab/Player/SkinAvatar/Avatar_1/Prefab/3DModelAvatar1.prefab";

        GameObject player;
        MetaAvatarApplier applier;
        Transform visualRoot;
        readonly System.Collections.Generic.List<UnityEngine.Object> ownedAssets =
            new System.Collections.Generic.List<UnityEngine.Object>();

        [SetUp]
        public void SetUp()
        {
            // Name convention makes IsLocalPlayer true (Local_Player_* prefix).
            player = new GameObject("Local_Player_Issue23PipelineTest");
            new GameObject("Visual").transform.SetParent(player.transform, false);

            applier = player.AddComponent<MetaAvatarApplier>();
            // Awake has already captured the empty Visual root.
            visualRoot = player.transform.Find("Visual");

            // Deterministic EditMode behavior: no PlayerPrefs writes, no Start-time
            // default avatar application.
            SetPrivate(applier, "persistLocalSelection", false);
            SetPrivate(applier, "initialized", true);
        }

        [TearDown]
        public void TearDown()
        {
            if (player != null) UnityEngine.Object.DestroyImmediate(player);
            foreach (var asset in ownedAssets)
            {
                if (asset != null) UnityEngine.Object.DestroyImmediate(asset);
            }
            ownedAssets.Clear();
        }

        static void SetPrivate(MetaAvatarApplier target, string field, bool value)
        {
            FieldInfo fi = typeof(MetaAvatarApplier).GetField(field,
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(fi, $"MetaAvatarApplier.{field} must exist for test isolation");
            fi.SetValue(target, value);
        }

        /// <summary>Tracks a generated asset so TearDown destroys it.</summary>
        T Track<T>(T asset) where T : UnityEngine.Object
        {
            if (asset != null) ownedAssets.Add(asset);
            return asset;
        }

        /// <summary>
        /// Writes a ZIP archive containing the synthetic binary FBX plus a real PNG
        /// texture (the actual Meta3D product shape: ZIP + binary FBX + texture).
        /// </summary>
        byte[] BuildZipWithFbxAndTexture()
        {
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    ZipArchiveEntry fbx = zip.CreateEntry("model.fbx", CompressionLevel.NoCompression);
                    using (Stream s = fbx.Open()) { byte[] fbxBytes = SyntheticFbx.BuildQuadFbx(7500); s.Write(fbxBytes, 0, fbxBytes.Length); }

                    // A real PNG produced by Unity itself (valid header, decodable).
                    ZipArchiveEntry png = zip.CreateEntry("textures/diffuse.png", CompressionLevel.NoCompression);
                    using (Stream s = png.Open()) { byte[] pngBytes = Track(new Texture2D(2, 2)).EncodeToPNG(); s.Write(pngBytes, 0, pngBytes.Length); }
                }
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Builds a minimal, structurally valid GLB: header + JSON chunk + BIN chunk
        /// with one triangle (3 POSITION floats, implicit indices, importer
        /// recalculates normals). Matches GlbImporter's validation exactly:
        /// 1 buffer without uri, byteLength == BIN length (+/-3), POSITION accessor
        /// VEC3/5126 non-normalized with 4-byte-aligned absolute offset, mode 4.
        /// </summary>
        static byte[] BuildTriangleGlb()
        {
            float[] positions = { -0.5f, -0.5f, 0f, 0.5f, -0.5f, 0f, 0f, 0.5f, 0f };
            byte[] bin = new byte[positions.Length * 4];
            for (int i = 0; i < positions.Length; i++)
                Array.Copy(BitConverter.GetBytes(positions[i]), 0, bin, i * 4, 4);

            string json = "{\"asset\":{\"version\":\"2.0\"},"
                + "\"scene\":0,"
                + "\"scenes\":[{\"nodes\":[0]}],"
                + "\"nodes\":[{\"mesh\":0,\"name\":\"Tri\"}],"
                + "\"meshes\":[{\"name\":\"TriMesh\",\"primitives\":[{\"attributes\":{\"POSITION\":0},\"mode\":4}]}],"
                + "\"buffers\":[{\"byteLength\":" + bin.Length + "}],"
                + "\"bufferViews\":[{\"buffer\":0,\"byteOffset\":0,\"byteLength\":" + bin.Length + "}],"
                + "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\","
                + "\"min\":[-0.5,-0.5,0],\"max\":[0.5,0.5,0]}]}";

            byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
            int jsonPadded = (jsonBytes.Length + 3) & ~3;
            int binPadded = (bin.Length + 3) & ~3;
            int totalLength = 12 + 8 + jsonPadded + 8 + binPadded;

            var buf = new MemoryStream(totalLength);
            var w = new BinaryWriter(buf);
            w.Write(0x46546C67u);      // "glTF"
            w.Write(2u);               // version
            w.Write((uint)totalLength);
            w.Write((uint)jsonPadded); // JSON chunk length
            w.Write(0x4E4F534Au);      // "JSON"
            w.Write(jsonBytes);
            for (int i = jsonBytes.Length; i < jsonPadded; i++) w.Write((byte)0x20); // space padding
            w.Write((uint)binPadded);  // BIN chunk length
            w.Write(0x004E4942u);      // "BIN\0"
            w.Write(bin);
            for (int i = bin.Length; i < binPadded; i++) w.Write((byte)0x00);
            w.Flush();
            Assert.AreEqual(totalLength, buf.Length, "GLB container length must match the header totalLength");
            return buf.ToArray();
        }

        /// <summary>Corrupt GLB: valid magic but version 0 -> deterministic import failure.</summary>
        static byte[] BuildCorruptGlb()
        {
            var buf = new MemoryStream();
            var w = new BinaryWriter(buf);
            w.Write(0x46546C67u); // "glTF" magic passes content detection
            w.Write(0u);          // unsupported version 0
            w.Write(24u);         // declared total length
            w.Write(new byte[12]);
            w.Flush();
            return buf.ToArray();
        }

        static void AssertCompletedAndNotNull(Task task, string context)
        {
            Assert.IsFalse(task.IsFaulted, $"{context} threw: {task.Exception}");
            Assert.IsTrue(task.IsCompleted, $"{context} did not complete");
        }

        /// <summary>Destroys an imported model root plus the meshes/materials it carries.</summary>
        void DestroyModel(GameObject root)
        {
            if (root == null) return;
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh != null) ownedAssets.Add(filter.sharedMesh);
            }
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                foreach (var mat in renderer.sharedMaterials)
                {
                    if (mat != null) ownedAssets.Add(mat);
                }
            }
            UnityEngine.Object.DestroyImmediate(root);
        }

        // -------------------------------------------------------------------
        // 1. DetectContentFormat (pure byte-level, no Unity state)
        // -------------------------------------------------------------------

        [Test]
        public void DetectContentFormat_ZipSignatures_AreDetected()
        {
            Assert.AreEqual("zip", AvatarApplyService.DetectContentFormat(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00 }), "local file header");
            Assert.AreEqual("zip", AvatarApplyService.DetectContentFormat(new byte[] { 0x50, 0x4B, 0x05, 0x06, 0x00, 0x00 }), "empty archive (EOCD)");
            Assert.AreEqual("zip", AvatarApplyService.DetectContentFormat(new byte[] { 0x50, 0x4B, 0x07, 0x08, 0x00, 0x00 }), "spanned marker");
        }

        [Test]
        public void DetectContentFormat_GlbMagic_IsDetected()
        {
            byte[] head = { 0x67, 0x6C, 0x54, 0x46, 0x02, 0x00, 0x00, 0x00 };
            Assert.AreEqual("glb", AvatarApplyService.DetectContentFormat(head));
        }

        [Test]
        public void DetectContentFormat_UnityAssetBundleSignatures_AreDetected()
        {
            Assert.AreEqual("assetbundle", AvatarApplyService.DetectContentFormat(Encoding.ASCII.GetBytes("UnityFS\0\0\0\0")));
            Assert.AreEqual("assetbundle", AvatarApplyService.DetectContentFormat(Encoding.ASCII.GetBytes("UnityRaw\0\0\0")));
            Assert.AreEqual("assetbundle", AvatarApplyService.DetectContentFormat(Encoding.ASCII.GetBytes("UnityWeb\0\0\0")));
        }

        [Test]
        public void DetectContentFormat_BinaryFbxMagic_IsDetected()
        {
            Assert.AreEqual("fbx", AvatarApplyService.DetectContentFormat(Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0")));
        }

        [Test]
        public void DetectContentFormat_Gzip_IsDetectedForMeaningfulError()
        {
            Assert.AreEqual("gzip", AvatarApplyService.DetectContentFormat(new byte[] { 0x1F, 0x8B, 0x08, 0x00 }));
        }

        [Test]
        public void DetectContentFormat_JsonObject_IsGltfJson()
        {
            // Issue 23: glTF JSON classification requires a structurally COMPLETE JSON
            // document that carries the spec-required asset.version member; a lone '{'
            // or a truncated document is insufficient evidence.
            Assert.AreEqual("gltf-json", AvatarApplyService.DetectContentFormat(
                Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"}}")));
            Assert.AreEqual("gltf-json", AvatarApplyService.DetectContentFormat(
                Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"scenes\":[],\"scene\":0}")));

            byte[] json = Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"}}");
            byte[] bomJson = new byte[3 + json.Length];
            bomJson[0] = 0xEF; bomJson[1] = 0xBB; bomJson[2] = 0xBF;
            Array.Copy(json, 0, bomJson, 3, json.Length);
            Assert.AreEqual("gltf-json", AvatarApplyService.DetectContentFormat(bomJson), "UTF-8 BOM + complete glTF JSON");
        }

        [Test]
        public void DetectContentFormat_GarbageEmptyAndShort_ReturnNullWithoutThrowing()
        {
            Assert.IsNull(AvatarApplyService.DetectContentFormat(null));
            Assert.IsNull(AvatarApplyService.DetectContentFormat(new byte[0]));
            Assert.IsNull(AvatarApplyService.DetectContentFormat(new byte[] { 0x12, 0x34, 0xAB, 0xCD, 0x00, 0xFF, 0x10, 0x20 }), "random garbage");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(new byte[] { 0x50, 0x4B }), "truncated ZIP prefix");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(new byte[] { 0x67, 0x6C }), "truncated GLB prefix");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(new byte[] { 0x7B }), "lone '{' (no BOM room)");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(Encoding.UTF8.GetBytes("{}")), "empty JSON object is not a glTF document");
        }

        [Test]
        public void DetectContentFormat_JsonEvidenceRegression_RequiresCompleteGltfDocument()
        {
            // Issue 23 regression cases for glTF JSON classification: a lone '{', an
            // empty object, and truncated JSON are NOT glTF (insufficient evidence);
            // a structurally valid minimal glTF JSON document IS classified; random
            // binary data is never classified.
            Assert.IsNull(AvatarApplyService.DetectContentFormat(Encoding.UTF8.GetBytes("{")), "lone '{'");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(Encoding.UTF8.GetBytes("{}")), "empty object");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"}")), "truncated JSON");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"scenes\":[")), "truncated JSON with glTF members");
            Assert.IsNull(AvatarApplyService.DetectContentFormat(Encoding.UTF8.GetBytes("{\"asset\":{}")), "truncated asset member");

            Assert.AreEqual("gltf-json", AvatarApplyService.DetectContentFormat(
                Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"}}")), "valid minimal glTF JSON");

            byte[] random = new byte[64];
            new System.Random(23).NextBytes(random);
            random[0] = 0x12; // deterministic: not '{' and not any known signature
            Assert.IsNull(AvatarApplyService.DetectContentFormat(random), "random binary data");
        }

        // -------------------------------------------------------------------
        // 2. InstantiateFromBytes - content signature beats metadata
        // -------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Bytes_MetadataClaimsGlb_ZipFbxContent_ImportsByContent()
        {
            // Regression for the reported validation failure: the real products are
            // ZIP+FBX while product metadata claims GLB. The old metadata-only
            // dispatch would route this to GlbImporter and fail; content detection
            // must route it to the ZIP/FBX pipeline instead.
            // Expected log (Issue 23): the deliberate metadata lie must produce exactly
            // this warning, in this order.
            LogAssert.Expect(LogType.Warning, new Regex(
                @"^\[AvatarIssue23\] Format mismatch for productId=issue23_meta_lie: metadata says 'glb' but the file content is 'zip'\. Using the content signature\.$"));
            byte[] zipBytes = BuildZipWithFbxAndTexture();
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(zipBytes, "glb", "issue23_meta_lie", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(ZIP+FBX as glb metadata)");
            GameObject model = task.Result;
            Assert.IsNotNull(model, "ZIP+FBX content must import even when metadata claims GLB");

            var filters = model.GetComponentsInChildren<MeshFilter>(true);
            Assert.GreaterOrEqual(filters.Length, 1, "imported model must contain a mesh");
            Assert.AreEqual(4, filters[0].sharedMesh.vertexCount, "synthetic quad mesh has 4 corners");

            DestroyModel(model);
        }

        [UnityTest]
        public IEnumerator Bytes_RawFbx_NoMetadata_ImportsUntextured()
        {
            byte[] fbxBytes = SyntheticFbx.BuildQuadFbx(7500);
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(fbxBytes, null, "issue23_raw_fbx", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(raw FBX)");
            GameObject model = task.Result;
            Assert.IsNotNull(model, "raw binary FBX bytes must import (untextured warning expected)");

            DestroyModel(model);
        }

        [UnityTest]
        public IEnumerator Bytes_RawFbx_MetadataLie_ImportsByContent()
        {
            LogAssert.Expect(LogType.Warning, new Regex(
                @"^\[AvatarIssue23\] Format mismatch for productId=issue23_fbx_lie: metadata says 'glb' but the file content is 'fbx'\. Using the content signature\.$"));
            byte[] fbxBytes = SyntheticFbx.BuildQuadFbx(7500);
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(fbxBytes, "glb", "issue23_fbx_lie", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(raw FBX as glb metadata)");
            GameObject model = task.Result;
            Assert.IsNotNull(model, "FBX content must win over GLB metadata");

            DestroyModel(model);
        }

        [UnityTest]
        public IEnumerator Bytes_MinimalGlb_ImportsTriangleMesh()
        {
            byte[] glbBytes = BuildTriangleGlb();
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(glbBytes, null, "issue23_glb_tri", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(minimal GLB)");
            GameObject model = task.Result;
            Assert.IsNotNull(model, $"minimal GLB must import: {task.Exception}");

            var filters = model.GetComponentsInChildren<MeshFilter>(true);
            Assert.AreEqual(1, filters.Length, "one primitive -> one MeshFilter");
            Assert.AreEqual(3, filters[0].sharedMesh.vertexCount, "triangle has 3 vertices");
            Assert.AreEqual(3, filters[0].sharedMesh.triangles.Length, "implicit indices -> 1 triangle");
            Assert.Greater(filters[0].sharedMesh.normals.Length, 0, "importer recalculates missing normals");

            DestroyModel(model);
        }

        [UnityTest]
        public IEnumerator Bytes_CorruptGlb_FailsWithNullAndError()
        {
            byte[] data = BuildCorruptGlb();
            Assert.AreEqual("glb", AvatarApplyService.DetectContentFormat(data), "precondition: magic routes to GLB");

            // Expected log (Issue 23): the corrupt GLB must fail with exactly this
            // logged error and return null.
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] GLB import failed for productId=issue23_glb_corrupt: Unsupported GLB version: 0 \(only version 2 supported\)$"));
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(data, null, "issue23_glb_corrupt", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(corrupt GLB) must fail gracefully");
            Assert.IsNull(task.Result, "corrupt GLB must return null (with logged error), never a broken model");
        }

        [UnityTest]
        public IEnumerator Bytes_GltfJson_FailsWithDedicatedError()
        {
            // Expected log (Issue 23): plain .gltf JSON must fail with the dedicated error.
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] InstantiateFromBytes: the file for productId=issue23_gltf_json is a plain \.gltf JSON scene\. JSON glTF references external buffers/textures and cannot be imported at runtime; use a GLB binary or a ZIP archive instead\.$"));
            byte[] data = Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"scenes\":[]}");
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(data, null, "issue23_gltf_json", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(gltf JSON)");
            Assert.IsNull(task.Result, "plain .gltf JSON is not runtime-importable and must fail explicitly");
        }

        [UnityTest]
        public IEnumerator Bytes_Gzip_FailsWithMeaningfulError()
        {
            // Expected log (Issue 23): gzip must fail with the meaningful dedicated error.
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] InstantiateFromBytes: the file for productId=issue23_gzip is gzip-compressed data\. Gzip streams are not an avatar model; the expected formats are ZIP \(FBX/textures or GLB\), GLB, or a Unity AssetBundle\.$"));
            byte[] data = { 0x1F, 0x8B, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03 };
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(data, null, "issue23_gzip", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(gzip)");
            Assert.IsNull(task.Result, "gzip is not an avatar model and must fail explicitly");
        }

        [UnityTest]
        public IEnumerator Bytes_Garbage_NoMetadata_FailsExplicitly()
        {
            byte[] garbage = new byte[64];
            new System.Random(99).NextBytes(garbage);

            // Expected log (Issue 23): unrecognized content without usable metadata.
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] Unsupported or corrupted file for productId=issue23_garbage: content signature unrecognized \(first bytes: [0-9A-F]{2}(?: [0-9A-F]{2})* \.\.\.\) and no usable format metadata\.$"));
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(garbage, null, "issue23_garbage", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(garbage, no metadata)");
            Assert.IsNull(task.Result, "unrecognized content without usable metadata must return null with a logged error");
        }

        [UnityTest]
        public IEnumerator Bytes_Garbage_UnusableMetadata_FailsExplicitly()
        {
            byte[] garbage = new byte[64];
            new System.Random(100).NextBytes(garbage);

            // Expected log (Issue 23): unrecognized content plus unsupported metadata.
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] Unsupported or corrupted file for productId=issue23_garbage_docx: content signature unrecognized \(first bytes: [0-9A-F]{2}(?: [0-9A-F]{2})* \.\.\.\) and metadata format 'docx' is not supported\.$"));
            Task<GameObject> task = AvatarApplyService.InstantiateFromBytes(garbage, "docx", "issue23_garbage_docx", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromBytes(garbage, unusable metadata)");
            Assert.IsNull(task.Result, "unrecognized content plus unsupported metadata must return null with a logged error");
        }

        [UnityTest]
        public IEnumerator Bytes_EmptyAndNull_FailExplicitly()
        {
            // Expected logs (Issue 23): both empty inputs must fail explicitly, in order.
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] InstantiateFromBytes: empty data for productId=issue23_null$"));
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] InstantiateFromBytes: empty data for productId=issue23_empty$"));
            Task<GameObject> nullTask = AvatarApplyService.InstantiateFromBytes(null, "glb", "issue23_null", CancellationToken.None);
            yield return new WaitUntil(() => nullTask.IsCompleted);
            AssertCompletedAndNotNull(nullTask, "InstantiateFromBytes(null)");
            Assert.IsNull(nullTask.Result);

            Task<GameObject> emptyTask = AvatarApplyService.InstantiateFromBytes(new byte[0], "glb", "issue23_empty", CancellationToken.None);
            yield return new WaitUntil(() => emptyTask.IsCompleted);
            AssertCompletedAndNotNull(emptyTask, "InstantiateFromBytes(empty)");
            Assert.IsNull(emptyTask.Result);
        }

        // -------------------------------------------------------------------
        // 3. InstantiateFromPath
        // -------------------------------------------------------------------

        static string TempPath(string ext) => Path.Combine(Application.temporaryCachePath,
            "issue23_pipeline_" + Guid.NewGuid().ToString("N") + ext);

        [UnityTest]
        public IEnumerator Path_ZipWithFbxAndTexture_Imports()
        {
            string zipPath = TempPath(".zip");
            File.WriteAllBytes(zipPath, BuildZipWithFbxAndTexture());
            try
            {
                // Metadata lie again ("glb") to prove content detection on the path route.
                // Expected log (Issue 23): the metadata lie must produce this warning.
                LogAssert.Expect(LogType.Warning, new Regex(
                    @"^\[AvatarIssue23\] Format mismatch for productId=issue23_zip_path: metadata says 'glb' but the file content is 'zip'\. Using the content signature\.$"));
                Task<GameObject> task = AvatarApplyService.InstantiateFromPath(zipPath, "glb", "issue23_zip_path", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                AssertCompletedAndNotNull(task, "InstantiateFromPath(ZIP+FBX+texture)");
                GameObject model = task.Result;
                Assert.IsNotNull(model, "ZIP+FBX+texture file must import from disk");

                var filters = model.GetComponentsInChildren<MeshFilter>(true);
                Assert.GreaterOrEqual(filters.Length, 1, "model must contain the quad mesh");

                DestroyModel(model);
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
            }
        }

        [UnityTest]
        public IEnumerator Path_MissingFile_FailsExplicitly()
        {
            string missing = TempPath(".zip"); // never written
            // Expected log (Issue 23): the missing file must be reported explicitly.
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] InstantiateFromPath: file not found at '.+' for productId=issue23_missing_path$"));
            Task<GameObject> task = AvatarApplyService.InstantiateFromPath(missing, "glb", "issue23_missing_path", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromPath(missing file)");
            Assert.IsNull(task.Result, "missing file must return null with a logged error");
        }

        [UnityTest]
        public IEnumerator Path_GarbageWithZipMetadata_FallsBackAndFailsMeaningfully()
        {
            string garbagePath = TempPath(".bin");
            byte[] garbage = new byte[256];
            new System.Random(101).NextBytes(garbage);
            File.WriteAllBytes(garbagePath, garbage);
            try
            {
                // Expected logs (Issue 23), in order: the metadata fallback warning
                // followed by the ZIP extraction failure.
                LogAssert.Expect(LogType.Warning, new Regex(
                    @"^\[AvatarIssue23\] Content signature unrecognized for productId=issue23_fallback \(first bytes: [0-9A-F]{2}(?: [0-9A-F]{2})* \.\.\.\); trusting the metadata format 'zip'\.$"));
                LogAssert.Expect(LogType.Error, new Regex(
                    @"^\[AvatarIssue23\] Archive extraction failed for productId=issue23_fallback: Archive is not a valid ZIP: .+$"));
                Task<GameObject> task = AvatarApplyService.InstantiateFromPath(garbagePath, "zip", "issue23_fallback", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                AssertCompletedAndNotNull(task, "InstantiateFromPath(garbage as zip metadata)");
                Assert.IsNull(task.Result, "metadata fallback routes to ZIP; extraction must fail with a meaningful error");
            }
            finally
            {
                if (File.Exists(garbagePath)) TestFileCleanup.DeleteFile(garbagePath);
            }
        }

        [UnityTest]
        public IEnumerator Path_EmptyPath_FailsExplicitly()
        {
            // Expected log (Issue 23): the empty path must be reported explicitly.
            LogAssert.Expect(LogType.Error, new Regex(
                @"^\[AvatarIssue23\] InstantiateFromPath: empty path for productId=issue23_empty_path$"));
            Task<GameObject> task = AvatarApplyService.InstantiateFromPath("   ", "glb", "issue23_empty_path", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            AssertCompletedAndNotNull(task, "InstantiateFromPath(whitespace path)");
            Assert.IsNull(task.Result);
        }

        // -------------------------------------------------------------------
        // 4. Installation pipeline: preservation, swap, no duplicates
        // -------------------------------------------------------------------

        /// <summary>Applies a primitive as the current avatar and asserts the swap-in.</summary>
        GameObject ApplyPrimitive(string avatarId)
        {
            GameObject primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
            primitive.name = "PrevAvatar_" + avatarId;
            bool applied = applier.ApplyRuntimeAvatar(avatarId, primitive);
            Assert.IsTrue(applied, $"ApplyRuntimeAvatar({avatarId}) must succeed");
            Assert.AreEqual(avatarId, applier.CurrentAvatarId);
            Assert.IsTrue(primitive.activeSelf, "applied avatar must be active");
            return primitive;
        }

        [Test]
        public void ApplyRuntimeAvatar_EnablesPlayerAnimatorAfterHumanoidRigIsApplied()
        {
            GameObject playerPrefab =
                AssetDatabase.LoadAssetAtPath<GameObject>(SkinAvatarPlayerPrefabPath);
            GameObject modelPrefab =
                AssetDatabase.LoadAssetAtPath<GameObject>(SkinAvatarModelPrefabPath);
            Assert.IsNotNull(playerPrefab, "SkinAvatar_Net_Player prefab must exist.");
            Assert.IsNotNull(modelPrefab, "Avatar_1 model prefab must exist.");

            GameObject productionPlayer =
                Track(UnityEngine.Object.Instantiate(playerPrefab));
            GameObject model = Track(UnityEngine.Object.Instantiate(modelPrefab));
            Invector.vCharacterController.vHeadTrack headTrack =
                model.AddComponent<Invector.vCharacterController.vHeadTrack>();
            headTrack.enabled = true;
            headTrack.followCamera = true;
            Animator animator = productionPlayer.GetComponent<Animator>();
            MetaAvatarApplier productionApplier =
                productionPlayer.GetComponent<MetaAvatarApplier>();

            Assert.IsNotNull(animator);
            Assert.IsNotNull(productionApplier);
            Assert.IsFalse(animator.enabled,
                "The player Animator must remain disabled before a compatible rig is applied.");
            Assert.IsNotNull(animator.avatar);
            Assert.IsTrue(animator.avatar.isValid, "The player Animator Avatar must be valid.");
            Assert.IsTrue(animator.avatar.isHuman, "The player Animator Avatar must be humanoid.");
            Assert.IsNotNull(animator.runtimeAnimatorController);
            Assert.IsTrue(animator.parameters.Any(parameter =>
                    parameter.name == "Speed" &&
                    parameter.type == AnimatorControllerParameterType.Float),
                "The player Animator controller must expose the Speed float.");
            Assert.IsTrue(animator.parameters.Any(parameter =>
                    parameter.name == "IsGrounded" &&
                    parameter.type == AnimatorControllerParameterType.Bool),
                "The player Animator controller must expose the IsGrounded bool.");
            Assert.IsTrue(model.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Any(renderer => renderer.sharedMesh != null &&
                                     renderer.rootBone != null &&
                                     renderer.rootBone.IsChildOf(model.transform) &&
                                     renderer.bones != null &&
                                     renderer.bones.Length > 0),
                "The applied model must have skinned meshes bound to its own rig.");

            Assert.IsTrue(productionApplier.ApplyRuntimeAvatar(
                    "test_skin_avatar", model, savePersisted: false),
                "The bundled humanoid SkinAvatar rig should apply successfully.");

            Animator appliedAnimator = model.GetComponent<Animator>();
            Assert.IsNotNull(appliedAnimator,
                "The applied model should own an Animator bound to its rig hierarchy.");
            Assert.IsTrue(appliedAnimator.enabled,
                "A valid applied humanoid rig should enable its Animator.");
            Assert.IsNotNull(appliedAnimator.GetBoneTransform(HumanBodyBones.Hips),
                "The enabled Animator should bind to the applied model's Hips.");
            Assert.IsFalse(animator.enabled,
                "The player-root Animator must remain disabled when it cannot bind to the applied rig.");
            Assert.IsFalse(headTrack.enabled,
                "Camera head tracking must remain disabled on the applied avatar.");
            Assert.IsFalse(headTrack.followCamera,
                "The applied avatar must not aim its head toward the camera.");
            Assert.AreEqual(0f, appliedAnimator.GetFloat("Speed"), 0.001f,
                "The applied avatar should start at the idle blend-tree speed.");
        }

        [Test]
        public void ApplyRuntimeAvatar_LeavesPlayerAnimatorDisabledWithoutSkinnedRig()
        {
            GameObject playerPrefab =
                AssetDatabase.LoadAssetAtPath<GameObject>(SkinAvatarPlayerPrefabPath);
            Assert.IsNotNull(playerPrefab, "SkinAvatar_Net_Player prefab must exist.");

            GameObject productionPlayer =
                Track(UnityEngine.Object.Instantiate(playerPrefab));
            GameObject model = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            Animator animator = productionPlayer.GetComponent<Animator>();
            MetaAvatarApplier productionApplier =
                productionPlayer.GetComponent<MetaAvatarApplier>();

            LogAssert.Expect(LogType.Warning, new Regex(
                @"^G7PlayerLocomotionAnimator on .* kept its Animator disabled because the applied avatar does not have a compatible humanoid rig\.$"));
            Assert.IsTrue(productionApplier.ApplyRuntimeAvatar(
                    "test_unrigged_avatar", model, savePersisted: false),
                "The visual can apply even when it has no animation rig.");

            Assert.IsFalse(animator.enabled,
                "An unrigged visual must not enable the player Animator.");
        }

        [UnityTest]
        public IEnumerator ApplyAsync_DownloadFailure_PreservesPreviousAvatar()
        {
            GameObject previous = ApplyPrimitive("preset_prev");
            int childrenBefore = visualRoot.childCount;

            // Whitespace URL -> AvatarDownloadService fails fast ("Download URL is
            // empty") without touching the network. The current avatar must remain
            // untouched: no import was attempted, nothing was destroyed.
            // Expected log (Issue 23): the download failure must be reported.
            LogAssert.Expect(LogType.Warning, new Regex(
                @"^\[AvatarIssue23\] Download failed: Download URL is empty$"));
            Task<bool> task = AvatarApplyService.ApplyAsync(
                player, "issue23_failed_product", "v1", "   ", TestCacheFolder, CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, $"ApplyAsync must fail gracefully, not throw: {task.Exception}");
            Assert.IsFalse(task.Result, "download failure must return false");

            Assert.IsNotNull(previous, "the previous avatar must survive a failed import");
            Assert.IsTrue(previous.activeSelf, "the previous avatar must stay active");
            Transform skinContainer = visualRoot.Find("SkinAvatar");
            Assert.IsNotNull(skinContainer, "the SkinAvatar container must exist under Visual");
            Assert.AreEqual(skinContainer, previous.transform.parent,
                "previous avatar stays parented under the SkinAvatar container");
            Assert.AreEqual(childrenBefore, visualRoot.childCount, "no new model may appear on failure");
            Assert.AreEqual("preset_prev", applier.CurrentAvatarId, "current avatar id must be unchanged");
        }

        [UnityTest]
        public IEnumerator ApplyWithResultAsync_DownloadFailure_IdentifiesStageAndReason()
        {
            LogAssert.Expect(LogType.Warning, new Regex(
                @"^\[AvatarIssue23\] Download failed: Download URL is empty$"));
            Task<AvatarApplyService.ApplyResult> task = AvatarApplyService.ApplyWithResultAsync(
                player, "issue23_failed_detailed_product", "v1", "   ", TestCacheFolder, CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, $"detailed apply must fail gracefully: {task.Exception}");
            Assert.IsFalse(task.Result.Success);
            Assert.AreEqual("download", task.Result.Stage);
            StringAssert.Contains("Download URL is empty", task.Result.Error);
        }

        [UnityTest]
        public IEnumerator ApplyAsync_FileUrl_FullPipeline_InstallsAndSwaps()
        {
            GameObject previous = ApplyPrimitive("preset_prev");

            string zipPath = TempPath(".zip");
            File.WriteAllBytes(zipPath, BuildZipWithFbxAndTexture());
            string productId = "issue23_pipeline_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string fileUrl = "file:///" + zipPath.Replace('\\', '/');
            try
            {
                // Full pipeline: download (file://) -> cache -> content-signature
                // detection -> ZIP extraction -> FBX import -> ApplyRuntimeAvatar.
                Task<bool> task = AvatarApplyService.ApplyAsync(
                    player, productId, "v1", fileUrl, TestCacheFolder, CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                Assert.IsFalse(task.IsFaulted, $"full pipeline must not throw: {task.Exception}");
                Assert.IsTrue(task.Result, "the full download->import->apply pipeline must succeed");
                Assert.AreEqual(productId, applier.CurrentAvatarId, "current avatar id must be the applied product");

                // Previous runtime avatar is destroyed (deferred Destroy in edit mode).
                for (int i = 0; i < 120 && previous != null; i++) yield return null;
                Assert.IsTrue(previous == null, "the previous runtime avatar must be destroyed after a successful swap");

                // Exactly one runtime visual remains under VisualRoot: the
                // SkinAvatar container, with the protected Fallback and the new
                // avatar model inside it.
                for (int i = 0; i < 10 && visualRoot.childCount != 1; i++) yield return null;
                Assert.AreEqual(1, visualRoot.childCount, "VisualRoot must contain only the SkinAvatar container");
                Transform container = visualRoot.GetChild(0);
                Assert.IsNotNull(container, "the SkinAvatar container must be the remaining VisualRoot child");
                Assert.AreEqual("SkinAvatar", container.name, "the container is named SkinAvatar");
                for (int i = 0; i < 10 && container.Find("Avatar_" + productId) == null; i++) yield return null;
                Assert.AreEqual(1, CountAvatarModelChildren(container),
                    "the SkinAvatar container must contain exactly the new avatar model (plus the protected Fallback)");
                Transform installedTransform = container.Find("Avatar_" + productId);
                Assert.IsNotNull(installedTransform, "the installed avatar is named Avatar_<productId>");
                GameObject installed = installedTransform.gameObject;
                Assert.Greater(installed.GetComponentsInChildren<MeshFilter>(true).Length, 0,
                    "the installed avatar must render an imported mesh");

                // Repeated selection of the same product: cache hit -> re-import -> swap.
                // The previous instance must be replaced, not stacked (no duplicates).
                Task<bool> reapply = AvatarApplyService.ApplyAsync(
                    player, productId, "v1", fileUrl, TestCacheFolder, CancellationToken.None);
                yield return new WaitUntil(() => reapply.IsCompleted);

                Assert.IsFalse(reapply.IsFaulted, $"re-apply must not throw: {reapply.Exception}");
                Assert.IsTrue(reapply.Result, "re-applying the same product (cache hit) must succeed");
                for (int i = 0; i < 120 && visualRoot.childCount != 1; i++) yield return null;
                Assert.AreEqual(1, visualRoot.childCount, "repeated selection must not create duplicate models");
                Transform repeatContainer = visualRoot.GetChild(0);
                for (int i = 0; i < 10 && (repeatContainer == null || repeatContainer.Find("Avatar_" + productId) == null || CountAvatarModelChildren(repeatContainer) != 1); i++) yield return null;
                Assert.IsNotNull(repeatContainer, "the SkinAvatar container must remain");
                Assert.AreEqual(1, repeatContainer != null ? CountAvatarModelChildren(repeatContainer) : -1,
                    "repeated selection must not create duplicate models under the SkinAvatar container");
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
                AvatarCacheService.Invalidate(productId, "v1", TestCacheFolder);
            }
        }

        [UnityTest]
        public IEnumerator ApplyWithResultAsync_PreviewHost_AppliesImportedModelUnderVisual()
        {
            var previewHost = new GameObject("Local_Player_Preview");
            var visual = new GameObject("Visual");
            visual.transform.SetParent(previewHost.transform, false);
            var previewApplier = previewHost.AddComponent<MetaAvatarApplier>();
            SetPrivate(previewApplier, "persistLocalSelection", false);
            SetPrivate(previewApplier, "initialized", true);

            string zipPath = TempPath(".zip");
            File.WriteAllBytes(zipPath, BuildZipWithFbxAndTexture());
            string productId = "issue23_preview_apply_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string fileUrl = "file:///" + zipPath.Replace('\\', '/');
            try
            {
                Task<AvatarApplyService.ApplyResult> task = AvatarApplyService.ApplyWithResultAsync(
                    previewHost, productId, "v1", fileUrl, TestCacheFolder, CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                Assert.IsFalse(task.IsFaulted, $"preview-host apply must not throw: {task.Exception}");
                Assert.IsTrue(task.Result.Success, task.Result.Error);
                Assert.AreEqual(productId, previewApplier.CurrentAvatarId);

                for (int i = 0; i < 10 && visual.transform.childCount != 1; i++) yield return null;
                Assert.AreEqual(1, visual.transform.childCount,
                    "the imported model must be parented beneath the preview host's Visual");
                Transform previewContainer = visual.transform.GetChild(0);
                Assert.IsNotNull(previewContainer, "the SkinAvatar container must exist under the Visual");
                for (int i = 0; i < 10 && (previewContainer == null || previewContainer.Find("Avatar_" + productId) == null || CountAvatarModelChildren(previewContainer) != 1); i++) yield return null;
                Assert.AreEqual("SkinAvatar", previewContainer != null ? previewContainer.name : null,
                    "the container under Visual must be named SkinAvatar");
                Assert.AreEqual(1, CountAvatarModelChildren(previewContainer),
                    "the preview host must receive exactly one imported model under the SkinAvatar container (plus the protected Fallback)");
                Transform previewModel = previewContainer != null ? previewContainer.Find("Avatar_" + productId) : null;
                Assert.IsNotNull(previewModel, "the preview model must be named Avatar_<productId> under SkinAvatar");
                Assert.Greater(previewModel.gameObject.GetComponentsInChildren<MeshFilter>(true).Length, 0,
                    "the preview host must receive a renderable imported model");
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
                AvatarCacheService.Invalidate(productId, "v1", TestCacheFolder);
                if (previewHost != null) UnityEngine.Object.DestroyImmediate(previewHost);
            }
        }

        [UnityTest]
        public IEnumerator ApplyAsync_ApplierOnChildVisual_ResolvesAndAppliesThere()
        {
            // Player_Remote.prefab keeps MetaAvatarApplier on the Visual child. ApplyAsync
            // must find it and use the applier's own VisualRoot instead of assuming the
            // component sits on the player root.
            var childApplierPlayer = new GameObject("Local_Player_Issue23ChildApplier");
            var visual = new GameObject("Visual");
            visual.transform.SetParent(childApplierPlayer.transform, false);
            var childApplier = visual.AddComponent<MetaAvatarApplier>();
            SetPrivate(childApplier, "persistLocalSelection", false);
            SetPrivate(childApplier, "initialized", true);

            string zipPath = TempPath(".zip");
            File.WriteAllBytes(zipPath, BuildZipWithFbxAndTexture());
            string productId = "issue23_child_applier_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string fileUrl = "file:///" + zipPath.Replace('\\', '/');
            try
            {
                Task<bool> task = AvatarApplyService.ApplyAsync(
                    childApplierPlayer, productId, "v1", fileUrl, TestCacheFolder, CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                Assert.IsFalse(task.IsFaulted, $"child-applier apply must not throw: {task.Exception}");
                Assert.IsTrue(task.Result, "ApplyAsync must resolve the applier on the Visual child");
                Assert.AreEqual(productId, childApplier.CurrentAvatarId);
                Assert.AreEqual(1, childApplierPlayer.transform.childCount,
                    "the player root must only contain the Visual container");

                for (int i = 0; i < 10 && visual.transform.childCount != 1; i++) yield return null;
                Assert.AreEqual(1, visual.transform.childCount,
                    "the imported model must be parented under the child applier's VisualRoot");
                Transform childContainer = visual.transform.GetChild(0);
                Assert.IsNotNull(childContainer, "the SkinAvatar container must exist under the child applier's VisualRoot");
                for (int i = 0; i < 10 && (childContainer == null || childContainer.Find("Avatar_" + productId) == null || CountAvatarModelChildren(childContainer) != 1); i++) yield return null;
                Assert.AreEqual("SkinAvatar", childContainer != null ? childContainer.name : null,
                    "the container under Visual must be named SkinAvatar");
                Assert.AreEqual(1, CountAvatarModelChildren(childContainer),
                    "the imported model must be the only avatar model under the SkinAvatar container (plus the protected Fallback)");
                Transform installedTransform = childContainer != null ? childContainer.Find("Avatar_" + productId) : null;
                Assert.IsNotNull(installedTransform, "the installed avatar must be named Avatar_<productId> under SkinAvatar");
                GameObject installed = installedTransform.gameObject;
                Assert.Greater(installed.GetComponentsInChildren<MeshFilter>(true).Length, 0,
                    "the installed avatar must render an imported mesh");
            }
            finally
            {
                if (File.Exists(zipPath)) TestFileCleanup.DeleteFile(zipPath);
                AvatarCacheService.Invalidate(productId, "v1", TestCacheFolder);
                if (childApplierPlayer != null) UnityEngine.Object.DestroyImmediate(childApplierPlayer);
            }
        }

        [UnityTest]
        public IEnumerator ApplyRuntimeAvatar_Reapply_DestroysPreviousWithoutDuplicates()
        {
            GameObject first = ApplyPrimitive("preset_a");
            GameObject second = GameObject.CreatePrimitive(PrimitiveType.Cube);
            second.name = "NextAvatar_preset_b";

            bool applied = applier.ApplyRuntimeAvatar("preset_b", second);
            Assert.IsTrue(applied, "second ApplyRuntimeAvatar must succeed");
            Assert.AreEqual("preset_b", applier.CurrentAvatarId);

            for (int i = 0; i < 120 && first != null; i++) yield return null;
            Assert.IsTrue(first == null, "the previous runtime instance must be destroyed on swap");

            for (int i = 0; i < 10 && visualRoot.childCount != 1; i++) yield return null;
            Assert.AreEqual(1, visualRoot.childCount, "only the SkinAvatar container remains under VisualRoot");
            Transform reapplyContainer = visualRoot.GetChild(0);
            Assert.IsNotNull(reapplyContainer, "the SkinAvatar container must remain");
            Assert.AreEqual("SkinAvatar", reapplyContainer.name, "the remaining container is named SkinAvatar");
            for (int i = 0; i < 10 && CountAvatarModelChildren(reapplyContainer) != 1; i++) yield return null;
            Assert.AreEqual(1, CountAvatarModelChildren(reapplyContainer),
                "the new avatar is the only avatar model under the SkinAvatar container (plus the protected Fallback)");
            Transform remaining = reapplyContainer.Find("Avatar_preset_b");
            Assert.AreEqual(second, remaining != null ? remaining.gameObject : null,
                "the new avatar is the remaining model under the SkinAvatar container");
            Assert.IsNotNull(reapplyContainer.Find("Fallback"),
                "the protected Fallback must remain under the SkinAvatar container");
        }

        static int CountAvatarModelChildren(Transform container)
        {
            if (container == null) return 0;
            int count = 0;
            for (int i = 0; i < container.childCount; i++)
            {
                Transform child = container.GetChild(i);
                if (child != null && child.name.StartsWith("Avatar_", StringComparison.Ordinal)) count++;
            }
            return count;
        }

        static Shader InvokeResolveFallbackShader(Func<string, Shader> findShader, bool urpActive)
        {
            MethodInfo mi = typeof(MetaAvatarApplier).GetMethod(
                "ResolveFallbackShader",
                BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[] { typeof(Func<string, Shader>), typeof(bool) },
                null);
            Assert.IsNotNull(mi, "MetaAvatarApplier.ResolveFallbackShader(Func<string, Shader>, bool) must exist");
            try
            {
                return (Shader)mi.Invoke(null, new object[] { findShader, urpActive });
            }
            catch (TargetInvocationException ex)
            {
                Assert.Fail("ResolveFallbackShader must never throw: " + ex.InnerException);
                return null;
            }
        }

        [Test]
        public void ResolveFallbackShader_MissingShaders_ReturnsNullWithoutThrowing()
        {
            Assert.IsNull(InvokeResolveFallbackShader(_ => null, urpActive: true),
                "a URP build without any candidate shader must return null instead of throwing");
            Assert.IsNull(InvokeResolveFallbackShader(_ => null, urpActive: false),
                "a built-in build without any candidate shader must return null instead of throwing");
            Assert.IsNull(InvokeResolveFallbackShader(null, urpActive: true),
                "a null shader finder must return null instead of throwing");
        }

        [Test]
        public void ResolveFallbackShader_UrpActive_NeverSelectsBuiltInStandard()
        {
            var requested = new System.Collections.Generic.List<string>();
            Func<string, Shader> standardOnly = name =>
            {
                requested.Add(name);
                return name == "Standard" ? Shader.Find("Standard") : null;
            };

            Assert.IsNull(InvokeResolveFallbackShader(standardOnly, urpActive: true),
                "URP builds strip Standard; the resolver must not select it as the fallback shader");
            CollectionAssert.DoesNotContain(requested, "Standard",
                "the URP resolver must not even query the built-in Standard shader");

            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit != null)
            {
                Assert.AreEqual(urpLit, InvokeResolveFallbackShader(
                    name => name == "Universal Render Pipeline/Lit" ? urpLit : null, urpActive: true));
            }

            Shader urpUnlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (urpUnlit != null)
            {
                Assert.AreEqual(urpUnlit, InvokeResolveFallbackShader(
                    name => name == "Universal Render Pipeline/Unlit" ? urpUnlit : null, urpActive: true),
                    "URP/Unlit must be used when URP/Lit is unavailable");
            }

            Shader standard = Shader.Find("Standard");
            if (standard != null)
            {
                Assert.AreEqual(standard, InvokeResolveFallbackShader(standardOnly, urpActive: false),
                    "the built-in pipeline keeps using Standard when available");
            }
        }

        [Test]
        public void PreviewHost_Awake_BuildsRedFallback_WithRenderPipelineShader()
        {
            var host = new GameObject("Local_Player_Preview_FallbackShaderTest");
            try
            {
                new GameObject("Visual").transform.SetParent(host.transform, false);
                MetaAvatarApplier previewApplier = host.AddComponent<MetaAvatarApplier>();
                SetPrivate(previewApplier, "persistLocalSelection", false);
                SetPrivate(previewApplier, "initialized", true);
                Assert.IsNotNull(previewApplier);

                // EditMode does not invoke Awake on AddComponent; call it explicitly,
                // exactly as Play Mode / the WebGL preview-host creation path does.
                MethodInfo awake = typeof(MetaAvatarApplier).GetMethod(
                    "Awake", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(awake, "MetaAvatarApplier.Awake must exist");
                awake.Invoke(previewApplier, null);

                Transform visual = host.transform.Find("Visual");
                Assert.IsNotNull(visual, "Visual must exist on the preview host");
                Transform container = visual.Find("SkinAvatar");
                Assert.IsNotNull(container, "Awake must create Visual/SkinAvatar without throwing");
                Transform fallback = container.Find("Fallback");
                Assert.IsNotNull(fallback, "Awake must create SkinAvatar/Fallback");

                Renderer fallbackRenderer = fallback.GetComponentInChildren<Renderer>(true);
                Assert.IsNotNull(fallbackRenderer, "the fallback capsule must have a Renderer");
                Material fallbackMaterial = fallbackRenderer.sharedMaterial;
                Assert.IsNotNull(fallbackMaterial, "the fallback capsule must receive a material");
                Assert.IsNotNull(fallbackMaterial.shader, "the fallback material must have a non-null shader");
                Track(fallbackMaterial);

                if (GraphicsSettings.currentRenderPipeline != null)
                {
                    Assert.AreNotEqual("Standard", fallbackMaterial.shader.name,
                        "URP builds strip Standard; the fallback material must use a pipeline-compatible shader");
                }
                if (Shader.Find("Unlit/Color") != null)
                {
                    Assert.AreEqual("Unlit/Color", fallbackMaterial.shader.name,
                        "the fallback must use the SVC-guaranteed Unlit/Color shader when it is available");
                }
                Assert.AreEqual(ShadowCastingMode.Off, fallbackRenderer.shadowCastingMode,
                    "the fallback must not require shadow-caster variants");

                Color fallbackColor = fallbackMaterial.HasProperty("_BaseColor")
                    ? fallbackMaterial.GetColor("_BaseColor")
                    : fallbackMaterial.color;
                Assert.Greater(fallbackColor.r, 0.9f, "fallback color must be red");
                Assert.Less(fallbackColor.g, 0.1f, "fallback color must be red");
                Assert.Less(fallbackColor.b, 0.1f, "fallback color must be red");

                // The fallback is infrastructure: applying a model must still work
                // and hide it without duplicating the SkinAvatar container.
                GameObject model = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Assert.IsTrue(previewApplier.ApplyRuntimeAvatar("fallback_shader_test", model, savePersisted: false),
                    "ApplyRuntimeAvatar must succeed on a freshly added MetaAvatarApplier");
                Assert.AreEqual(1, visual.childCount, "Visual must keep exactly one SkinAvatar container");
                Assert.AreEqual(container, model.transform.parent, "the model must be parented under SkinAvatar");
                Assert.AreEqual(1, CountAvatarModelChildren(container), "exactly one avatar model must be under SkinAvatar");
                Assert.IsFalse(fallback.gameObject.activeSelf, "the fallback must be hidden once a renderable model is applied");
            }
            finally
            {
                if (host != null) UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void ResolveFallbackShader_GuaranteedUnlitColor_IsPreferred()
        {
            Shader unlitColor = Shader.Find("Unlit/Color");
            Assert.IsNotNull(unlitColor, "Unlit/Color must be available in the Editor");

            var requested = new System.Collections.Generic.List<string>();
            Shader result = InvokeResolveFallbackShader(name =>
            {
                requested.Add(name);
                if (name == "Unlit/Color") return unlitColor;
                if (name == "Universal Render Pipeline/Unlit") return Shader.Find("Universal Render Pipeline/Unlit");
                if (name == "Universal Render Pipeline/Lit") return Shader.Find("Universal Render Pipeline/Lit");
                if (name == "Standard") return Shader.Find("Standard");
                return null;
            }, urpActive: true);

            Assert.AreEqual(unlitColor, result,
                "the SVC-guaranteed Unlit/Color shader must win over URP/Lit and URP/Unlit");
            Assert.AreEqual("Unlit/Color", requested[0],
                "Unlit/Color must be queried first so the fallback never depends on a heavy URP shader");
            CollectionAssert.DoesNotContain(requested, "Universal Render Pipeline/Lit",
                "URP/Lit must not be queried when the guaranteed fallback shader is available");
        }

        [Test]
        public void FallbackShaderVariantCollection_RetainsUnlitColor_AndIsPreloaded()
        {
            const string path = "Assets/Settings/AvatarFallbackVariants.shadervariants";
            ShaderVariantCollection collection = AssetDatabase.LoadAssetAtPath<ShaderVariantCollection>(path);
            Assert.IsNotNull(collection, "fallback ShaderVariantCollection asset must exist at " + path);
            Assert.AreEqual(1, collection.shaderCount, "the fallback SVC must reference exactly one shader");
            Assert.AreEqual(1, collection.variantCount, "the fallback SVC must retain exactly one shader variant");

            Shader unlitColor = Shader.Find("Unlit/Color");
            Assert.IsNotNull(unlitColor);
            Assert.IsTrue(collection.Contains(
                    new ShaderVariantCollection.ShaderVariant(unlitColor, PassType.Normal, new string[0])),
                "the SVC must retain the Unlit/Color Normal variant with no keywords");

            UnityEngine.Object[] settings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
            Assert.IsNotNull(settings);
            Assert.Greater(settings.Length, 0);
            var serialized = new SerializedObject(settings[0]);
            SerializedProperty preloaded = serialized.FindProperty("m_PreloadedShaders");
            Assert.IsNotNull(preloaded, "GraphicsSettings.m_PreloadedShaders must exist");

            bool found = false;
            for (int i = 0; i < preloaded.arraySize; i++)
            {
                if (preloaded.GetArrayElementAtIndex(i).objectReferenceValue == collection)
                {
                    found = true;
                    break;
                }
            }
            Assert.IsTrue(found, "AvatarFallbackVariants.shadervariants must be listed in GraphicsSettings Preloaded Shaders");
        }

        [Test]
        public void GraphicsSettings_AlwaysIncludedShaders_DoesNotForceHeavyUrpShaders()
        {
            UnityEngine.Object[] settings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
            Assert.IsNotNull(settings);
            Assert.Greater(settings.Length, 0);
            var serialized = new SerializedObject(settings[0]);
            SerializedProperty alwaysIncluded = serialized.FindProperty("m_AlwaysIncludedShaders");
            Assert.IsNotNull(alwaysIncluded, "GraphicsSettings.m_AlwaysIncludedShaders must exist");

            for (int i = 0; i < alwaysIncluded.arraySize; i++)
            {
                Shader shader = alwaysIncluded.GetArrayElementAtIndex(i).objectReferenceValue as Shader;
                if (shader == null) continue;
                Assert.AreNotEqual("Universal Render Pipeline/Lit", shader.name,
                    "URP/Lit must not be forced into Always Included Shaders (millions of variants)");
                Assert.AreNotEqual("Universal Render Pipeline/Unlit", shader.name,
                    "URP/Unlit must not be forced into Always Included Shaders");
            }
        }
    }
}
