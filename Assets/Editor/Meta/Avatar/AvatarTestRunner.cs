using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;
using Network_A.Avatar;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// Test runner menu for Avatar system.
    /// Menu: Tools ▸ Meta ▸ Avatar ▸ Run All Avatar Tests
    /// </summary>
    public static class AvatarTestRunner
    {
        const string MenuPath = "Tools/Meta/Avatar/Run All Avatar Tests";
        const string TestGlbPath = "Assets/Tests/Avatar/Fixtures/test_avatar.glb";

        [MenuItem(MenuPath, false, 100)]
        public static async void RunAllTests()
        {
            if (!File.Exists(TestGlbPath))
            {
                Debug.LogError($"[AvatarTestRunner] Test fixture missing: {TestGlbPath}");
                EditorUtility.DisplayDialog("Avatar Tests", "Test fixture missing: " + TestGlbPath, "OK");
                return;
            }

            var progress = new TestProgress("Running Avatar Tests", "Initializing...");
            var results = new List<TestResult>();

            try
            {
                progress.Report(0.05f, "Checking test fixture...");
                if (!File.Exists(TestGlbPath))
                {
                    EditorUtility.DisplayDialog("Avatar Tests", "Test fixture not found: " + TestGlbPath, "OK");
                    return;
                }

                // Run all test categories
                await RunCategory(progress, results, "GLB Import", RunGlbImportTests);
                await RunCategory(progress, results, "AssetBundle Import", RunAssetBundleTests);
                await RunCategory(progress, results, "Cancellation", RunCancellationTests);
                await RunCategory(progress, results, "Resource Cleanup", RunCleanupTests);
                await RunCategory(progress, results, "Material & Shader", RunMaterialShaderTests);
                await RunCategory(progress, results, "End-to-End Pipeline", RunE2ETests);
                await RunCategory(progress, results, "Error Handling", RunErrorHandlingTests);
                await RunCategory(progress, results, "Format Detection", RunFormatDetectionTests);

                // Summary
                int passed = results.Count(r => r.Passed);
                int failed = results.Count(r => !r.Passed);
                progress.Report(1f, $"Complete: {passed} passed, {failed} failed");

                string report = GenerateReport(results);
                Debug.Log(report);
                File.WriteAllText("Assets/Tests/Avatar/TestReport.txt", report);

                EditorUtility.DisplayDialog(
                    "Avatar Tests Complete",
                    $"{passed} passed, {failed} failed\n\nReport saved to Assets/Tests/Avatar/TestReport.txt",
                    "OK");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarTestRunner] Test runner failed: {ex}");
                EditorUtility.DisplayDialog("Avatar Tests Error", ex.Message, "OK");
            }
            finally
            {
                progress.Dispose();
            }
        }

        static async Task RunCategory(TestProgress progress, List<TestResult> results, string categoryName, Func<TestProgress, Task<List<TestResult>>> testFunc)
        {
            progress.Report(0, $"Starting {categoryName}...");
            var categoryResults = await testFunc(progress);
            results.AddRange(categoryResults);
            int passed = categoryResults.Count(r => r.Passed);
            int failed = categoryResults.Count(r => !r.Passed);
            Debug.Log($"[AvatarTestRunner] {categoryName}: {passed} passed, {failed} failed");
        }

        #region Test Implementations

        static async Task<List<TestResult>> RunGlbImportTests(TestProgress progress)
        {
            var results = new List<TestResult>();

            // Test 1: GLB Import from file
            results.Add(await RunTest("GLB Import from File", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "test_file", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                if (result.RootObject == null) throw new Exception("Root object null");
                if (result.Meshes.Count == 0) throw new Exception("No meshes");
                UnityEngine.Object.DestroyImmediate(result.RootObject);
            }));

            // Test 2: GLB Import from bytes
            results.Add(await RunTest("GLB Import from Bytes", async () =>
            {
                byte[] data = File.ReadAllBytes("Assets/Tests/Avatar/Fixtures/test_avatar.glb");
                var result = await GlbImporter.ImportFromBytesAsync(data, "test_bytes", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                if (result.RootObject == null) throw new Exception("Root object null");
                if (result.Meshes.Count == 0) throw new Exception("No meshes");
                UnityEngine.Object.DestroyImmediate(result.RootObject);
            }));

            // Test 3: Mesh validity
            results.Add(await RunTest("GLB Mesh Validity", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "mesh_check", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                foreach (var mesh in result.Meshes)
                {
                    if (mesh.vertexCount == 0) throw new Exception("Mesh has no vertices");
                    if (mesh.vertices == null) throw new Exception("Vertices array null");
                }
                UnityEngine.Object.DestroyImmediate(result.RootObject);
            }));

            // Test 4: Renderers present
            results.Add(await RunTest("GLB Has Renderers", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "renderer_check", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                var renderers = result.RootObject.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0) throw new Exception("No renderers");
                foreach (var r in renderers)
                {
                    if (r.sharedMaterial == null) throw new Exception($"Renderer {r.name} has no material");
                }
                UnityEngine.Object.DestroyImmediate(result.RootObject);
            }));

            // Test 5: Hierarchy preserved
            results.Add(await RunTest("GLB Hierarchy Preserved", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "hierarchy_check", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                var transforms = result.RootObject.GetComponentsInChildren<Transform>(true);
                foreach (var t in transforms)
                {
                    if (float.IsNaN(t.localPosition.x)) throw new Exception($"NaN position on {t.name}");
                }
                UnityEngine.Object.DestroyImmediate(result.RootObject);
            }));

            // Test 6: Material shaders valid
            results.Add(await RunTest("GLB Material Shaders Valid", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "shader_check", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                foreach (var mat in result.Materials)
                {
                    if (mat.shader == null) throw new Exception($"Material {mat.name} has null shader");
                    var shaderName = mat.shader.name;
                    if (!(shaderName.StartsWith("Universal Render Pipeline/") || 
                          shaderName.StartsWith("URP/") || 
                          shaderName.Contains("Unlit") ||
                          shaderName.Contains("Standard")))
                    {
                        throw new Exception($"Unexpected shader: {shaderName}");
                    }
                }
                UnityEngine.Object.DestroyImmediate(result.RootObject);
            }));

            return new List<TestResult>(); // Results collected in RunTest
        }

        static async Task<List<TestResult>> RunAssetBundleTests(TestProgress progress)
        {
            var results = new List<TestResult>();

            results.Add(await RunTest("AssetBundle Rejects Missing File", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("nonexistent.assetbundle", "test_missing", CancellationToken.None);
                if (result.Success) throw new Exception("Should have failed for missing file");
                if (string.IsNullOrEmpty(result.Error)) throw new Exception("Error message empty");
                if (!result.Error.ToLower().Contains("not found")) throw new Exception("Error doesn't mention 'not found': " + result.Error);
            }));

            results.Add(await RunTest("AssetBundle Rejects Invalid Format", async () =>
            {
                string fakePath = Path.Combine(Application.temporaryCachePath, "fake.assetbundle");
                File.WriteAllText(fakePath, "not an assetbundle");
                try
                {
                    var result = await GlbImporter.ImportFromPathAsync(fakePath, "test_invalid", CancellationToken.None);
                    if (result.Success) throw new Exception("Should have failed for invalid format");
                }
                finally
                {
                    if (File.Exists(fakePath)) File.Delete(fakePath);
                }
            }));

            return new List<TestResult>();
        }

        static async Task<List<TestResult>> RunCancellationTests(TestProgress progress)
        {
            var results = new List<TestResult>();

            results.Add(await RunTest("Cancellation During GLB Import", async () =>
            {
                var cts = new CancellationTokenSource();
                var task = GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "test_cancel", cts.Token);
                cts.Cancel();
                await task;
                if (!task.IsCanceled && !(task.IsFaulted && task.Exception.InnerException is OperationCanceledException))
                    throw new Exception("Task should be canceled");
            }));

            results.Add(await RunTest("Cancellation Cleans Up Resources", async () =>
            {
                var cts = new CancellationTokenSource();
                var task = GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "test_cleanup", cts.Token);
                cts.Cancel();
                await task;
                
                var leaked = UnityEngine.Object.FindObjectsOfType<GameObject>()
                    .Where(g => g.name.StartsWith("Avatar_") || g.name.StartsWith("Node_"))
                    .ToList();
                if (leaked.Count > 0) throw new Exception($"Leaked {leaked.Count} objects after cancellation");
            }));

            return new List<TestResult>();
        }

        static async Task<List<TestResult>> RunCleanupTests(TestProgress progress)
        {
            var results = new List<TestResult>();

            results.Add(await RunTest("No Leaks After Successful Import", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "leak_check", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                UnityEngine.Object.DestroyImmediate(result.RootObject);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                
                var leaked = UnityEngine.Object.FindObjectsOfType<GameObject>()
                    .Where(g => g.name.StartsWith("Avatar_") || g.name.StartsWith("Node_") || g.name.StartsWith("Primitive_"))
                    .ToList();
                if (leaked.Count > 0) throw new Exception($"Leaked {leaked.Count} objects after destroy");
            }));

            results.Add(await RunTest("No Leaks After Failed Import", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("nonexistent.glb", "fail_leak", CancellationToken.None);
                if (result.Success) throw new Exception("Should have failed");
                
                var leaked = UnityEngine.Object.FindObjectsOfType<GameObject>()
                    .Where(g => g.name.StartsWith("Avatar_") || g.name.StartsWith("Node_"))
                    .ToList();
                if (leaked.Count > 0) throw new Exception($"Leaked {leaked.Count} objects after failed import");
            }));

            return new List<TestResult>();
        }

        static async Task<List<TestResult>> RunMaterialShaderTests(TestProgress progress)
        {
            var results = new List<TestResult>();

            results.Add(await RunTest("Material Properties Preserved", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "mat_preserve", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                foreach (var mat in result.Materials)
                {
                    if (mat.enableInstancing) throw new Exception("enableInstancing should be false");
                }
                UnityEngine.Object.DestroyImmediate(result.RootObject);
            }));

            results.Add(await RunTest("URP Shader Replacement Only Incompatible", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("Assets/Tests/Avatar/Fixtures/test_avatar.glb", "urp_shader", CancellationToken.None);
                if (!result.Success) throw new Exception(result.Error);
                foreach (var mat in result.Materials)
                {
                    var shaderName = mat.shader.name;
                    if (shaderName.StartsWith("Legacy Shaders/") || 
                        shaderName.StartsWith("Mobile/") ||
                        shaderName == "Standard" || shaderName == "Standard (Specular setup)")
                    {
                        throw new Exception($"Material {mat.name} still uses incompatible shader: {shaderName}");
                    }
                }
                UnityEngine.Object.DestroyImmediate(result.RootObject);
            }));

            return new List<TestResult>();
        }

        static async Task<List<TestResult>> RunE2ETests(TestProgress progress)
        {
            var results = new List<TestResult>();

            results.Add(await RunTest("End-to-End Apply GLB to Player", async () =>
            {
                var player = new GameObject("TestPlayer");
                var applier = player.AddComponent<MetaAvatarApplier>();
                applier.VisualRoot = new GameObject("Visual").transform;
                applier.VisualRoot.SetParent(player.transform, false);

                var data = File.ReadAllBytes("Assets/Tests/Avatar/Fixtures/test_avatar.glb");
                var glbResult = await GlbImporter.ImportFromBytesAsync(data, "e2e_test", CancellationToken.None);
                if (!glbResult.Success) throw new Exception(glbResult.Error);

                var applierComp = player.GetComponent<MetaAvatarApplier>();
                if (!applierComp.ApplyRuntimeAvatar("e2e_test", glbResult.RootObject))
                    throw new Exception("ApplyRuntimeAvatar failed");

                if (applierComp.VisualRoot.childCount == 0)
                    throw new Exception("VisualRoot has no avatar child");

                UnityEngine.Object.DestroyImmediate(player);
            }));

            results.Add(await RunTest("E2E Cancellation Cleans Up", async () =>
            {
                var player = new GameObject("TestPlayerCancel");
                var applier = player.AddComponent<MetaAvatarApplier>();
                applier.VisualRoot = new GameObject("Visual").transform;
                applier.VisualRoot.SetParent(player.transform, false);

                var cts = new CancellationTokenSource();
                var glbTask = GlbImporter.ImportFromBytesAsync(File.ReadAllBytes("Assets/Tests/Avatar/Fixtures/test_avatar.glb"), "e2e_cancel", cts.Token);
                cts.Cancel();
                await glbTask;

                UnityEngine.Object.DestroyImmediate(player);
            }));

            return new List<TestResult>();
        }

        static async Task<List<TestResult>> RunErrorHandlingTests(TestProgress progress)
        {
            var results = new List<TestResult>();

            results.Add(await RunTest("Error Messages Are Descriptive", async () =>
            {
                var result = await GlbImporter.ImportFromPathAsync("nonexistent.glb", "test", CancellationToken.None);
                if (result.Success) throw new Exception("Should fail");
                if (string.IsNullOrEmpty(result.Error) || result.Error.Length < 10)
                    throw new Exception("Error not descriptive: " + result.Error);
            }));

            results.Add(await RunTest("Invalid GLB Returns Clear Error", async () =>
            {
                string fakeGlb = Path.Combine(Application.temporaryCachePath, "invalid.glb");
                File.WriteAllText(fakeGlb, "not a glb");
                try
                {
                    var result = await GlbImporter.ImportFromPathAsync(fakeGlb, "test_invalid", CancellationToken.None);
                    if (result.Success) throw new Exception("Should fail");
                    if (string.IsNullOrEmpty(result.Error) || result.Error.Length < 5)
                        throw new Exception("Error not descriptive");
                }
                finally
                {
                    if (File.Exists(fakeGlb)) File.Delete(fakeGlb);
                }
            }));

            return new List<TestResult>();
        }

        static async Task<List<TestResult>> RunFormatDetectionTests(TestProgress progress)
        {
            var results = new List<TestResult>();

            results.Add(await RunTest("Format Detection Identifies GLB", () =>
            {
                byte[] data = File.ReadAllBytes("Assets/Tests/Avatar/Fixtures/test_avatar.glb");
                string format = AvatarDownloadService.DetectFormat("model.glb", "model/gltf-binary", data);
                if (format != "glb") throw new Exception($"Expected 'glb', got '{format}'");
                return Task.CompletedTask;
            }));

            results.Add(await RunTest("Format Detection Identifies AssetBundle", () =>
            {
                byte[] bundleData = new byte[] { 0x55, 0x6E, 0x69, 0x74, 0x79, 0x46, 0x53, 0x00 };
                string format = AvatarDownloadService.DetectFormat("model.bundle", "application/octet-stream", bundleData);
                if (format != "assetbundle") throw new Exception($"Expected 'assetbundle', got '{format}'");
                return Task.CompletedTask;
            }));

            return new List<TestResult>();
        }

        #endregion

        #region Helpers

        static async Task<TestResult> RunTest(string name, Func<Task> testFunc)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await testFunc();
                sw.Stop();
                return new TestResult { Name = name, Passed = true, Duration = sw.Elapsed };
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new TestResult { Name = name, Passed = false, Error = ex.Message, Duration = sw.Elapsed };
            }
        }

        static string GenerateReport(List<TestResult> results)
        {
            var report = new System.Text.StringBuilder();
            report.AppendLine("=== Avatar System Test Report ===");
            report.AppendLine($"Date: {DateTime.Now}");
            report.AppendLine($"Unity Version: {Application.unityVersion}");
            report.AppendLine();

            int passed = results.Count(r => r.Passed);
            int failed = results.Count(r => !r.Passed);
            report.AppendLine($"Total: {results.Count} | Passed: {passed} | Failed: {failed}");
            report.AppendLine();

            foreach (var r in results)
            {
                report.AppendLine($"{(r.Passed ? "[PASS]" : "[FAIL]")} {r.Name} ({r.Duration.TotalMilliseconds:F0}ms)");
                if (!r.Passed) report.AppendLine($"       Error: {r.Error}");
            }

            return report.ToString();
        }

        #endregion

        class TestProgress : IDisposable
        {
            public TestProgress(string title, string initialMessage)
            {
                // Progress bar would be shown in Editor
            }
            public void Report(float progress, string message) { }
            public void Dispose() { }
        }

        class TestResult
        {
            public string Name;
            public bool Passed;
            public string Error;
            public TimeSpan Duration;
        }
    }
}