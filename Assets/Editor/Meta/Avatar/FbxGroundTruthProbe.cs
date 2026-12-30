using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Network_A.Avatar;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Debug = UnityEngine.Debug;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// GROUND-TRUTH probe for the two Phase-4 defects the production E2E probe (Prod2)
    /// found in the runtime FBX import path:
    ///   1. the applied renderer ends with a material that has NO bound texture
    ///      (the importer created materials + textures, but the renderer's material is untextured);
    ///   2. the imported mesh renders far from the origin (world Y ≈ -2320 for product 1424).
    ///
    /// This tool runs the REAL importer against the REAL downloaded products
    /// (1422 from the earlier live GET copy in %TEMP%, 1423/1424 from the production cache)
    /// and prints, per file: archive inspection, per-mesh vertex-space bounds (size + center),
    /// per-model-GO local transform, renderer material/texture binding, and the model's
    /// world-space bounds at identity — so the pivot/scale/texture fixes can be verified
    /// offline (no network, no play mode, no player).
    ///
    /// Invoke: Unity -batchmode -projectPath ... -executeMethod
    /// Network_A.Avatar.Editor.FbxGroundTruthProbe.Run -quit
    /// Report: Library/FbxGroundTruth_report.txt
    /// </summary>
    public static class FbxGroundTruthProbe
    {
        const string ReportPath = "Library/FbxGroundTruth_report.txt";

        public static void Run()
        {
            var report = new StringBuilder();
            report.AppendLine("=== FBX GROUND TRUTH PROBE " + DateTime.UtcNow.ToString("o") + " ===");
            string folder = SkinAvatarConfig.Resolve().CacheFolderName;

            string temp1422 = Path.Combine(Environment.GetEnvironmentVariable("TEMP") ?? ".", "avdl_1422.bin");
            string cache1422 = AvatarCacheService.GetCachePath("1422", string.Empty, folder);
            var candidates = new[]
            {
                new { Id = "1422", Source = File.Exists(cache1422) ? "production cache" : "temp (live GET copy)",
                      Path = File.Exists(cache1422) ? cache1422 : temp1422 },
                new { Id = "1423", Source = "production cache",
                      Path = AvatarCacheService.GetCachePath("1423", string.Empty, folder) },
                new { Id = "1424", Source = "production cache",
                      Path = AvatarCacheService.GetCachePath("1424", string.Empty, folder) },
                new { Id = "1430", Source = "production cache (renamed texture folder)",
                      Path = AvatarCacheService.GetCachePath("1430", string.Empty, folder) },
            };

            foreach (var candidate in candidates)
            {
                report.AppendLine();
                report.AppendLine("---- product " + candidate.Id + " (" + candidate.Source + ") ----");
                if (!File.Exists(candidate.Path))
                {
                    report.AppendLine("source file missing: " + candidate.Path);
                    continue;
                }

                AvatarArchiveService.ArchiveInspection inspection = null;
                try
                {
                    inspection = AvatarArchiveService
                        .ExtractAsync(candidate.Path, candidate.Id, CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                }
                catch (Exception ex)
                {
                    report.AppendLine("extract exception: " + ex.Message);
                    continue;
                }

                report.AppendLine("archive: success=" + inspection.Success +
                                  " fbx=" + inspection.FbxCount +
                                  " glb=" + inspection.GlbCount +
                                  " textures=" + inspection.TextureCount +
                                  " extractDir=" + inspection.ExtractDir);
                if (!inspection.Success || string.IsNullOrEmpty(inspection.FbxPath))
                {
                    report.AppendLine("extract error: " + inspection.Error);
                    continue;
                }

                string[] fbxs = Directory.GetFiles(inspection.ExtractDir, "*.fbx", SearchOption.AllDirectories)
                    .OrderBy(f => new FileInfo(f).Length)
                    .ToArray();
                report.AppendLine("fbx files: " + string.Join(" | ",
                    fbxs.Select(f => Path.GetFileName(f) + " (" + new FileInfo(f).Length + "B)")));

                foreach (string fbx in fbxs)
                {
                    report.AppendLine();
                    report.AppendLine(">> import " + Path.GetFileName(fbx) +
                                      " (" + new FileInfo(fbx).Length + " bytes)");
                    try
                    {
                        byte[] data = File.ReadAllBytes(fbx);
                        FbxImporter.ImportResult result = FbxImporter
                            .ImportFromBytesAsync(data, inspection.ExtractDir,
                                candidate.Id + "_" + Path.GetFileNameWithoutExtension(fbx),
                                CancellationToken.None)
                            .GetAwaiter()
                            .GetResult();

                        if (result.RootObject == null)
                        {
                            report.AppendLine("import FAILED: " + result.Error);
                            continue;
                        }

                        report.AppendLine("import: success=" + result.Success +
                                          " | skinned=" + result.Skinned +
                                          " | boneCount=" + result.BoneCount +
                                          " | materials=" + result.Materials.Count +
                                          " | textures=" + result.Textures.Count +
                                          " | textureAssigned=" + result.TextureAssigned +
                                          " | root='" + result.RootObject.name + "'");
                        report.AppendLine("result.materials: " + DescribeMaterials(result));
                        report.AppendLine("result.textures: " +
                                          string.Join(" | ", result.Textures.Select(t => t.name + " " + t.width + "x" + t.height)));

                        foreach (Transform child in result.RootObject.transform)
                        {
                            report.AppendLine("child '" + child.name + "'" +
                                              " localPos=" + child.localPosition.ToString("F4") +
                                              " localScale=" + child.localScale.ToString("F4") +
                                              " localRot=" + child.localRotation.eulerAngles.ToString("F1"));
                            Renderer renderer = child.GetComponent<Renderer>();
                            MeshFilter filter = child.GetComponent<MeshFilter>();
                            if (filter != null && filter.sharedMesh != null)
                            {
                                Bounds b = filter.sharedMesh.bounds;
                                report.AppendLine("  mesh.bounds size=" + b.size.ToString("F4") +
                                                  " center=" + b.center.ToString("F4") +
                                                  " min=" + b.min.ToString("F4") + " max=" + b.max.ToString("F4"));
                            }
                            if (renderer != null)
                            {
                                report.AppendLine("  renderer.type=" + renderer.GetType().Name +
                                                  " sharedMaterials=" + DescribeRendererMaterials(renderer));
                                if (renderer is SkinnedMeshRenderer smr)
                                {
                                    report.AppendLine("  skinned.bones=" + (smr.bones != null ? smr.bones.Length : 0) +
                                                      " bindposes=" + (smr.sharedMesh != null && smr.sharedMesh.bindposes != null ? smr.sharedMesh.bindposes.Length : 0) +
                                                      " weights=" + (smr.sharedMesh != null && smr.sharedMesh.boneWeights != null ? smr.sharedMesh.boneWeights.Length : 0) +
                                                      " rootBone='" + (smr.rootBone != null ? smr.rootBone.name : "<none>") + "'");
                                }
                                Bounds world = GetRendererWorldBounds(renderer);
                                report.AppendLine("  renderer.worldBounds size=" + world.size.ToString("F4") +
                                                  " center=" + world.center.ToString("F4"));
                            }
                        }

                        // Clean up the imported objects (editor scene must stay clean).
                        Object.DestroyImmediate(result.RootObject);
                    }
                    catch (Exception ex)
                    {
                        report.AppendLine("import exception: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }

                AvatarArchiveService.CleanUp(inspection);
            }

            // Real skinned fixture: 9 meshes, 52 bones, 468 clusters. Product 1430 is a
            // static scan with no skin data, so this fixture is the regression guard for
            // the bone/weight/bind-pose import path.
            report.AppendLine();
            report.AppendLine("---- skinned fixture Avatar_1.fbx ----");
            string skinnedFixture = Path.GetFullPath(Path.Combine(
                Application.dataPath,
                "Prefab/Grpc_Prefab/Player/SkinAvatar/Avatar_1/Model/Avatar_1.fbx"));
            report.AppendLine("path: " + skinnedFixture);
            if (!File.Exists(skinnedFixture))
            {
                report.AppendLine("skinned fixture missing");
            }
            else
            {
                try
                {
                    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                    FbxImporter.ImportResult skinnedResult = ImportWithTimeout(
                        FbxImporter.ImportFromPathAsync(skinnedFixture, Path.GetDirectoryName(skinnedFixture),
                            "fixture_avatar1", CancellationToken.None),
                        300);
                    stopwatch.Stop();
                    if (skinnedResult == null)
                    {
                        report.AppendLine("import: TIMED OUT after 300s");
                    }

                    if (skinnedResult != null)
                    {
                        report.AppendLine("import: success=" + skinnedResult.Success +
                                          " | skinned=" + skinnedResult.Skinned +
                                          " | boneCount=" + skinnedResult.BoneCount +
                                          " | materials=" + skinnedResult.Materials.Count +
                                          " | textures=" + skinnedResult.Textures.Count +
                                          " | textureAssigned=" + skinnedResult.TextureAssigned +
                                          " | elapsedMs=" + stopwatch.ElapsedMilliseconds);
                        if (skinnedResult.RootObject != null)
                        {
                            foreach (Renderer renderer in skinnedResult.RootObject.GetComponentsInChildren<Renderer>(true))
                            {
                                string path = renderer.transform.name;
                                for (Transform t = renderer.transform.parent; t != null; t = t.parent)
                                    path = t.name + "/" + path;
                                report.AppendLine("renderer '" + path + "' type=" + renderer.GetType().Name +
                                                  " enabled=" + renderer.enabled + " active=" + renderer.gameObject.activeInHierarchy);
                                var smr = renderer as SkinnedMeshRenderer;
                                if (smr != null)
                                {
                                    report.AppendLine("  bones=" + (smr.bones != null ? smr.bones.Length : 0) +
                                                      " bindposes=" + (smr.sharedMesh != null && smr.sharedMesh.bindposes != null ? smr.sharedMesh.bindposes.Length : 0) +
                                                      " weights=" + (smr.sharedMesh != null && smr.sharedMesh.boneWeights != null ? smr.sharedMesh.boneWeights.Length : 0) +
                                                      " rootBone='" + (smr.rootBone != null ? smr.rootBone.name : "<none>") + "'");
                                }
                                Bounds world = GetRendererWorldBounds(renderer);
                                report.AppendLine("  worldBounds size=" + world.size.ToString("F4") +
                                                  " center=" + world.center.ToString("F4") +
                                                  " materials=" + DescribeRendererMaterials(renderer));
                            }
                            Object.DestroyImmediate(skinnedResult.RootObject);
                        }
                        else
                        {
                            report.AppendLine("import FAILED: " + skinnedResult.Error);
                        }
                    }
                }
                catch (Exception ex)
                {
                    report.AppendLine("import exception: " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            report.AppendLine();
            report.AppendLine("=== GROUND TRUTH END ===");
            File.WriteAllText(ReportPath, report.ToString());
            Debug.Log(report.ToString());
        }

        static FbxImporter.ImportResult ImportWithTimeout(
            System.Threading.Tasks.Task<FbxImporter.ImportResult> importTask, int timeoutSeconds)
        {
            if (importTask != null && importTask.Wait(TimeSpan.FromSeconds(timeoutSeconds)))
                return importTask.Result;
            return null;
        }

        static Bounds GetRendererWorldBounds(Renderer renderer)
        {
            var skinned = renderer as SkinnedMeshRenderer;
            if (skinned != null && skinned.sharedMesh != null)
            {
                Bounds local = skinned.sharedMesh.bounds;
                Vector3 scale = skinned.transform.lossyScale;
                return new Bounds(
                    skinned.transform.TransformPoint(local.center),
                    new Vector3(
                        Mathf.Abs(scale.x) * local.size.x,
                        Mathf.Abs(scale.y) * local.size.y,
                        Mathf.Abs(scale.z) * local.size.z));
            }
            return renderer.bounds;
        }

        static string DescribeMaterials(FbxImporter.ImportResult result)
        {
            var parts = new StringBuilder();
            foreach (Material material in result.Materials)
            {
                if (parts.Length > 0) parts.Append(" | ");
                parts.Append("'" + material.name + "'");
                Texture main = material.HasProperty("_BaseMap")
                    ? material.GetTexture("_BaseMap")
                    : material.mainTexture;
                parts.Append(main != null ? "[tex:" + main.name + "]" : "[NO-TEXTURE]");
                Texture normal = material.HasProperty("_BumpMap") ? material.GetTexture("_BumpMap") : null;
                if (normal != null) parts.Append("[nrm:" + normal.name + "]");
            }
            return parts.ToString();
        }

        static string DescribeRendererMaterials(Renderer renderer)
        {
            var parts = new StringBuilder();
            foreach (Material material in renderer.sharedMaterials)
            {
                if (material == null) { parts.Append("<null> "); continue; }
                parts.Append("'" + material.name + "'");
                Texture main = material.HasProperty("_BaseMap")
                    ? material.GetTexture("_BaseMap")
                    : material.mainTexture;
                parts.Append(main != null ? "[tex:" + main.name + "]" : "[NO-TEXTURE]");
                Texture normal = material.HasProperty("_BumpMap") ? material.GetTexture("_BumpMap") : null;
                if (normal != null) parts.Append("[nrm:" + normal.name + "]");
                parts.Append(" ");
            }
            return parts.ToString();
        }
    }
}
