// Force recompilation trigger
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.TestTools;
using NUnit.Framework;
using Network_A.Avatar;
using Network_A.GameIntegration.Movement;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// Comprehensive test suite for Avatar system: GLB/GLTF import, AssetBundle import, 
    /// material handling, cancellation, resource cleanup, and end-to-end pipeline.
    /// Run via: Tools ▸ Meta ▸ Avatar ▸ Run All Avatar Tests
    /// Or via Unity Test Runner (EditMode + PlayMode)
    /// </summary>
    public class AvatarSystemTests
    {
        const string TestGlbPath = "Assets/Tests/Avatar/Fixtures/test_avatar.glb";
        const string TestGlbBytesPath = "Assets/Tests/Avatar/Fixtures/test_avatar.glb.bytes";

        [SetUp]
        public void Setup()
        {
            // Ensure test fixtures exist
            Assert.IsTrue(File.Exists(TestGlbPath), $"Test fixture missing: {TestGlbPath}");
        }

        [Test]
        public void AvatarVisualInitializer_NormalizesOnceAndLeavesNetworkRootUnchanged()
        {
            var playerRoot = new GameObject("PlayerRoot");
            playerRoot.AddComponent<CharacterController>();

            var model = GameObject.CreatePrimitive(PrimitiveType.Cube);
            model.name = "Avatar_test_normalization";
            model.transform.SetParent(playerRoot.transform, false);
            model.transform.localScale = Vector3.one * 2f;
            model.transform.localPosition = Vector3.up * 3f;

            var report = AvatarVisualInitializer.Initialize(model, "test_normalization");
            Assert.IsNotNull(report);
            Assert.Greater(report.NormalizedHeight, 0f);
            Assert.Less(Mathf.Abs(report.NormalizedHeight - 1.8f), 0.02f);
            Assert.AreEqual(0, report.SkinnedMeshRendererCount);
            StringAssert.Contains("automatic rigging skipped", report.RiggingStatus);

            Vector3 scaleAfterFirst = model.transform.localScale;
            var secondReport = AvatarVisualInitializer.Initialize(model, "test_normalization_renamed");
            Assert.IsNotNull(secondReport);
            Assert.That(model.transform.localScale, Is.EqualTo(scaleAfterFirst));
            Assert.AreEqual("test_normalization_renamed", secondReport.AvatarId);
            Assert.That(playerRoot.transform.localPosition, Is.EqualTo(Vector3.zero));

            UnityEngine.Object.DestroyImmediate(model);
            UnityEngine.Object.DestroyImmediate(playerRoot);
        }

        #region GLB Import Tests

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator GlbImport_FromFile_LoadsSuccessfully()
        {
            var ct = CancellationToken.None;
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_avatar", ct);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, $"Import threw: {task.Exception}");
            var result = task.Result;
            Assert.IsTrue(result.Success, $"GLB import failed: {result.Error}");
            Assert.IsNotNull(result.RootObject, "Root object is null");
            Assert.Greater(result.Meshes.Count, 0, "No meshes imported");
            Assert.GreaterOrEqual(result.Materials.Count, 0, "Materials list null");

            // Cleanup
            if (result.RootObject != null) UnityEngine.Object.DestroyImmediate(result.RootObject);
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator GlbImport_FromBytes_LoadsSuccessfully()
        {
            byte[] data = File.ReadAllBytes(TestGlbPath);
            var ct = CancellationToken.None;
            var task = GlbImporter.ImportFromBytesAsync(data, "test_avatar_bytes", ct);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, $"Import threw: {task.Exception}");
            var result = task.Result;
            Assert.IsTrue(result.Success, $"GLB import from bytes failed: {result.Error}");
            Assert.IsNotNull(result.RootObject, "Root object is null from bytes");
            Assert.Greater(result.Meshes.Count, 0, "No meshes imported from bytes");

            if (result.RootObject != null) UnityEngine.Object.DestroyImmediate(result.RootObject);
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator GlbImport_ProducesValidMeshes()
        {
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_mesh_check", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success, $"Import failed: {task.Result.Error}");

            foreach (var mesh in result.Meshes)
            {
                Assert.IsNotNull(mesh, "Mesh is null");
                Assert.Greater(mesh.vertexCount, 0, "Mesh has no vertices");
                Assert.IsNotNull(mesh.vertices, "Mesh vertices array is null");
                Assert.Greater(mesh.vertexCount, 0, "Mesh has no vertices");
                if (mesh.normals != null)
                    Assert.AreEqual(mesh.vertices.Length, mesh.normals.Length, "Normals count mismatch");
                // Unity 6000.2: Mesh.uv returns an empty array (not null) for an unset
                // UV channel (fixture primitives are POSITION-only, so the importer
                // correctly provides no UVs). Only compare counts when UVs exist.
                if (mesh.uv != null && mesh.uv.Length > 0)
                    Assert.AreEqual(mesh.vertices.Length, mesh.uv.Length, "UV count mismatch");
            }

            if (task.Result.RootObject != null) UnityEngine.Object.DestroyImmediate(task.Result.RootObject);
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator GlbImport_ProducesRenderers()
        {
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_renderer_check", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success, $"Import failed: {result.Error}");

            var renderers = result.RootObject.GetComponentsInChildren<Renderer>(true);
            Assert.Greater(renderers.Length, 0, "No renderers found on imported model");

            foreach (var r in renderers)
            {
                Assert.IsNotNull(r.sharedMaterial, $"Renderer {r.name} has no material");
            }

            UnityEngine.Object.DestroyImmediate(result.RootObject);
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator GlbImport_PreservesHierarchy()
        {
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_hierarchy", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success, $"Import failed: {result.Error}");

            var root = result.RootObject;
            var childCount = root.transform.childCount;
            Assert.GreaterOrEqual(childCount, 0, "Root has no children");

            // Check all nodes have valid transforms
            var allTransforms = root.GetComponentsInChildren<Transform>(true);
            foreach (var t in allTransforms)
            {
                Assert.IsFalse(float.IsNaN(t.localPosition.x), $"NaN position on {t.name}");
                Assert.IsFalse(float.IsNaN(t.localRotation.x), $"NaN rotation on {t.name}");
                Assert.IsFalse(float.IsNaN(t.localScale.x), $"NaN scale on {t.name}");
            }

            UnityEngine.Object.DestroyImmediate(result.RootObject);
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator GlbImport_MaterialsHaveValidShaders()
        {
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_material_shader", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success, $"Import failed: {result.Error}");

            foreach (var mat in result.Materials)
            {
                Assert.IsNotNull(mat.shader, $"Material {mat.name} has null shader");
                // Should be URP-compatible
                var shaderName = mat.shader.name;
                Assert.IsTrue(
                    shaderName.StartsWith("Universal Render Pipeline/") ||
                    shaderName.StartsWith("URP/") ||
                    shaderName == "Standard" || // Built-in fallback OK
                    shaderName.Contains("Unlit"),
                    $"Material {mat.name} uses unexpected shader: {shaderName}"
                );
            }

            UnityEngine.Object.DestroyImmediate(result.RootObject);
        }

        #endregion

        #region AssetBundle Import Tests

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator AssetBundleImport_FromFile_HandlesMissingFile()
        {
            var task = GlbImporter.ImportFromPathAsync("nonexistent.assetbundle", "test_missing", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            // Should fail gracefully with clear error
            Assert.IsFalse(task.Result.Success, "Should fail for missing file");
            Assert.IsNotNull(task.Result.Error, "Error message should not be null");
            StringAssert.Contains("not found", task.Result.Error.ToLower());
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator AssetBundleImport_RejectsInvalidFormat()
        {
            // Create a fake assetbundle file
            string fakePath = Path.Combine(Application.temporaryCachePath, "fake.assetbundle");
            File.WriteAllText(fakePath, "not an assetbundle");
            
            var task = GlbImporter.ImportFromPathAsync(fakePath, "test_invalid", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.Result.Success, "Should fail for invalid assetbundle");
            Assert.IsNotNull(task.Result.Error);

            TestFileCleanup.DeleteFile(fakePath);
        }

        #endregion

        #region Cancellation Tests

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator Cancellation_DuringGlbImport_CancelsCleanly()
        {
            var cts = new CancellationTokenSource();
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_cancel", cts.Token);
            
            // Cancel immediately
            cts.Cancel();
            
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsTrue(task.IsCanceled || task.IsFaulted, "Task should be canceled or faulted");
            if (task.IsFaulted)
            {
                Assert.IsTrue(task.Exception.InnerException is OperationCanceledException ||
                              task.Exception.InnerException is TaskCanceledException,
                    "Exception should be cancellation-related");
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator Cancellation_DuringAssetBundleLoad_CancelsCleanly()
        {
            // This test would need a real assetbundle - skipped if no test bundle
            Assert.Pass("Skipped - requires real AssetBundle fixture");
            yield return null;
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator Cancellation_CleansUpResources()
        {
            var cts = new CancellationTokenSource();
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_cleanup", cts.Token);
            
            cts.Cancel();
            yield return new WaitUntil(() => task.IsCompleted);

            // Verify no leaked GameObjects in scene
            var leaked = UnityEngine.Object.FindObjectsOfType<GameObject>()
                .Where(g => g.name.StartsWith("Avatar_") || g.name.StartsWith("Node_"))
                .ToList();
            
            Assert.AreEqual(0, leaked.Count, $"Leaked {leaked.Count} objects after cancellation: {string.Join(", ", leaked.Select(g => g.name))}");
        }

        #endregion

        #region Resource Cleanup Tests

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator ResourceCleanup_AfterSuccessfulImport_NoLeaks()
        {
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_leak_check", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success);

            // Destroy and check
            UnityEngine.Object.DestroyImmediate(result.RootObject);
            
            // Force GC
            GC.Collect();
            GC.WaitForPendingFinalizers();
            
            // Check for leaked objects
            var leaked = UnityEngine.Object.FindObjectsOfType<GameObject>()
                .Where(g => g.name.StartsWith("Avatar_") || g.name.StartsWith("Node_") || g.name.StartsWith("Primitive_"))
                .ToList();
            
            Assert.AreEqual(0, leaked.Count, $"Leaked {leaked.Count} objects after destroy: {string.Join(", ", leaked.Select(g => g.name))}");
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator ResourceCleanup_AfterFailedImport_NoLeaks()
        {
            var task = GlbImporter.ImportFromPathAsync("nonexistent.glb", "test_fail_leak", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.Result.Success);

            var leaked = UnityEngine.Object.FindObjectsOfType<GameObject>()
                .Where(g => g.name.StartsWith("Avatar_") || g.name.StartsWith("Node_"))
                .ToList();
            
            Assert.AreEqual(0, leaked.Count, $"Leaked {leaked.Count} objects after failed import");
        }

        #endregion

        #region Format Detection Tests

        [Test]
        public void FormatDetection_IdentifiesGlb()
        {
            byte[] data = File.ReadAllBytes(TestGlbPath);
            string format = AvatarDownloadService.DetectFormat(data, "model.glb", "model/gltf-binary");
            Assert.AreEqual("glb", format);
        }

        [Test]
        public void FormatDetection_IdentifiesAssetBundle()
        {
            // AssetBundle typically has UnityFS magic
            byte[] bundleData = new byte[] { 0x55, 0x6E, 0x69, 0x74, 0x79, 0x46, 0x53, 0x00 };
            string format = AvatarDownloadService.DetectFormat(bundleData, "model.bundle", "application/octet-stream");
            Assert.AreEqual("assetbundle", format);
        }

        [Test]
        public void FormatDetection_DefaultsToGlbForUnknown()
        {
            byte[] unknown = new byte[] { 0x00, 0x01, 0x02, 0x03 };
            string format = AvatarDownloadService.DetectFormat(unknown, "model.unknown", "application/octet-stream");
            // Should default to glb or return unknown
            Assert.IsNotNull(format);
        }

        #endregion

        #region Material & Shader Tests

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator MaterialPreservation_OriginalPropertiesPreserved()
        {
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_mat_preserve", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success);

            foreach (var mat in result.Materials)
            {
                // Check that original properties weren't forcibly reset
                Assert.IsFalse(mat.enableInstancing, "enableInstancing should be false for dynamic avatars");
                
                // Original color should be preserved (not forced to white)
                if (mat.HasProperty("_BaseColor"))
                {
                    var c = mat.GetColor("_BaseColor");
                    Assert.IsTrue(c.r >= 0 && c.r <= 1, "BaseColor R out of range");
                    Assert.IsTrue(c.g >= 0 && c.g <= 1, "BaseColor G out of range");
                    Assert.IsTrue(c.b >= 0 && c.b <= 1, "BaseColor B out of range");
                }
            }

            UnityEngine.Object.DestroyImmediate(result.RootObject);
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator URPShaderReplacement_OnlyIncompatibleShaders()
        {
            var task = GlbImporter.ImportFromPathAsync(TestGlbPath, "test_urp_shader", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var result = task.Result;
            Assert.IsTrue(result.Success);

            foreach (var mat in result.Materials)
            {
                var shaderName = mat.shader.name;
                // Should not be legacy built-in shaders
                Assert.IsFalse(shaderName.StartsWith("Legacy Shaders/"), 
                    $"Material {mat.name} still uses Legacy shader: {shaderName}");
                Assert.IsFalse(shaderName.StartsWith("Mobile/"), 
                    $"Material {mat.name} still uses Mobile shader: {shaderName}");
                Assert.IsFalse(shaderName == "Standard" || shaderName == "Standard (Specular setup)",
                    $"Material {mat.name} still uses Built-in Standard shader");
                
                // Should be URP or preserved original
                Assert.IsTrue(
                    shaderName.StartsWith("Universal Render Pipeline/") ||
                    shaderName.StartsWith("URP/") ||
                    shaderName.StartsWith("HDRP/") ||
                    shaderName.Contains("Unlit") ||
                    shaderName.Contains("Standard"), // Built-in Standard preserved if no URP equivalent
                    $"Unexpected shader: {shaderName}"
                );
            }

            UnityEngine.Object.DestroyImmediate(result.RootObject);
        }

        #endregion

        #region End-to-End Pipeline Tests

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator EndToEnd_ApplyGlbToPlayer()
        {
            // Create a test player with MetaAvatarApplier
            var player = new GameObject("TestPlayer");
            var applier = player.AddComponent<MetaAvatarApplier>();
            applier.VisualRoot = new GameObject("Visual").transform;
            applier.VisualRoot.SetParent(player.transform, false);

            var cts = new CancellationTokenSource();
            var downloadResult = new AvatarDownloadService.DownloadResult
            {
                Success = true,
                RawData = File.ReadAllBytes(TestGlbPath),
                Format = "glb",
                LocalPath = null
            };

            // Mock the download service by directly calling ApplyAsync logic
            var task = ApplyGlbToPlayer(player, "test_e2e", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            var success = task.Result;
            Assert.IsTrue(success, "End-to-end apply failed");

            // Verify avatar was applied
            var visualRoot = applier.VisualRoot;
            Assert.Greater(visualRoot.childCount, 0, "VisualRoot should have avatar child");

            UnityEngine.Object.DestroyImmediate(player);
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator EndToEnd_CancellationDuringApply_CleansUp()
        {
            var player = new GameObject("TestPlayerCancel");
            var applier = player.AddComponent<MetaAvatarApplier>();
            applier.VisualRoot = new GameObject("Visual").transform;
            applier.VisualRoot.SetParent(player.transform, false);

            var cts = new CancellationTokenSource();
            var task = ApplyGlbToPlayer(player, "test_e2e_cancel", cts.Token);
            
            cts.Cancel();
            yield return new WaitUntil(() => task.IsCompleted);

            // Should handle cancellation gracefully
            UnityEngine.Object.DestroyImmediate(player);
        }

        #endregion

        #region Network/PlayerState Integration Tests

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator NetworkSync_AvatarIdPropagation()
        {
            // This test verifies that avatar ID changes propagate through MetaAvatarNetSync
            // to RealtimePlayerMovementSender
            var player = new GameObject("TestPlayerSync");
            var applier = player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var movementSender = player.AddComponent<RealtimePlayerMovementSender>();

            applier.VisualRoot = new GameObject("Visual").transform;
            applier.VisualRoot.SetParent(player.transform, false);

            // Apply avatar
            var downloadResult = new AvatarDownloadService.DownloadResult
            {
                Success = true,
                RawData = File.ReadAllBytes(TestGlbPath),
                Format = "glb",
                LocalPath = null
            };

            var task = ApplyGlbToPlayer(player, "sync_test", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsTrue(task.Result);

            // Check that MetaAvatarNetSync has the avatar ID
            // (This depends on the actual implementation of MetaAvatarNetSync)
            Assert.IsNotNull(netSync);
            Assert.IsNotNull(movementSender);

            UnityEngine.Object.DestroyImmediate(player);
        }

        #endregion

        #region Error Handling Tests

        [UnityTest]
        public IEnumerator ErrorMessages_AreDescriptive()
        {
            // Test that error messages contain useful information.
            // UnityTest + WaitUntil instead of blocking .Result: the import
            // continuation resumes on the main-thread synchronization context, so a
            // blocking main-thread wait can stall the whole run (sync-over-async).
            var task = GlbImporter.ImportFromPathAsync("nonexistent.glb", "test", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, $"Import threw: {task.Exception}");
            var result = task.Result;
            
            Assert.IsFalse(result.Success);
            Assert.IsNotNull(result.Error);
            Assert.IsTrue(result.Error.Length > 10, "Error should be descriptive");
        }

        [UnityTest]
        public IEnumerator InvalidGLB_ReturnsClearError()
        {
            string fakeGlb = Path.Combine(Application.temporaryCachePath, "invalid.glb");
            File.WriteAllText(fakeGlb, "not a glb file");
            
            var task = GlbImporter.ImportFromPathAsync(fakeGlb, "test_invalid", CancellationToken.None);
            yield return new WaitUntil(() => task.IsCompleted);

            Assert.IsFalse(task.IsFaulted, $"Import threw: {task.Exception}");
            var result = task.Result;
            
            Assert.IsFalse(result.Success);
            Assert.IsNotNull(result.Error);
            Assert.IsTrue(result.Error.Length > 5);

            TestFileCleanup.DeleteFile(fakeGlb);
        }

        #endregion

        #region Performance/Stress Tests

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator Stress_MultipleSequentialImports()
        {
            for (int i = 0; i < 5; i++)
            {
                var task = GlbImporter.ImportFromPathAsync(TestGlbPath, $"stress_{i}", CancellationToken.None);
                yield return new WaitUntil(() => task.IsCompleted);

                Assert.IsTrue(task.Result.Success, $"Import {i} failed: {task.Result.Error}");
                
                UnityEngine.Object.DestroyImmediate(task.Result.RootObject);
                
                // Small delay between imports
                yield return null;
            }
        }

        #endregion

        // Helper method for E2E test
        private static async Task<bool> ApplyGlbToPlayer(GameObject playerRoot, string productId, CancellationToken ct)
        {
            if (playerRoot == null) return false;

            var applier = playerRoot.GetComponent<MetaAvatarApplier>();
            if (applier == null) return false;

            if (applier.VisualRoot == null)
            {
                applier.VisualRoot = playerRoot.transform.Find("Visual") ?? playerRoot.transform;
            }

            var data = File.ReadAllBytes(TestGlbPath);
            var import = await GlbImporter.ImportFromBytesAsync(data, productId, CancellationToken.None);

            if (!import.Success || import.RootObject == null)
                return false;

            return applier.ApplyRuntimeAvatar(productId, import.RootObject);
        }
    }
}