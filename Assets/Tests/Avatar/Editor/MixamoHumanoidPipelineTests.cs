// ---------------------------------------------------------------------------
// MixamoHumanoidPipelineTests.cs
//
// Runtime validation of the existing avatar pipeline against a properly rigged,
// publicly sourced Mixamo Humanoid FBX (X Bot, FBX 7.7 binary, mesh+skeleton).
// The resource is delivered through the production download/cache/import/apply
// path via a local file:/// ZIP URL (the same ZIP+FBX shape as Meta3D products):
//   AvatarApplyService.ApplyWithResultAsync
//     -> AvatarDownloadService (file:// download + cache + metadata)
//     -> AvatarArchiveService (ZIP extraction)
//     -> FbxImporter (runtime binary FBX import)
//     -> MetaAvatarApplier.ApplyRuntimeAvatar
//     -> G7PlayerLocomotionAnimator.EnableForAppliedAvatar
//     -> AvatarVisualInitializer.Initialize
//
// Test-only: no production code, production avatar record, or server behavior
// is modified. The Mixamo fixtures live under Assets/Tests/Avatar/Fixtures~
// (Unity ignores folders ending in '~'), and the ZIP is exercised as bytes,
// not through Unity's editor ModelImporter.
// ---------------------------------------------------------------------------
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Network_A.Avatar;

namespace Network_A.Avatar.Tests
{
    public class MixamoHumanoidPipelineTests
    {
        const string PlayerPrefabPath =
            "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net_Player.prefab";
        const string MixamoFixtureDir = "Assets/Tests/Avatar/Fixtures~/Mixamo";
        const string XBotZipName = "X_Bot.zip";
        const string TestCacheFolder = "AvatarCache_MixamoRigTests";

        static string FixturePath(string fileName) =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "Tests/Avatar/Fixtures~/Mixamo", fileName));

        static string ToFileUrl(string path) => "file:///" + path.Replace('\\', '/');

        static void SetPrivate(MetaAvatarApplier target, string field, bool value)
        {
            FieldInfo fi = typeof(MetaAvatarApplier).GetField(field,
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(fi, $"MetaAvatarApplier.{field} must exist for test isolation");
            fi.SetValue(target, value);
        }

        static string RelativePath(Transform t, Transform root)
        {
            if (t == null) return "<null>";
            var parts = new List<string>();
            while (t != null)
            {
                parts.Add(t.name);
                if (t == root) break;
                t = t.parent;
            }
            if (t != root) return "<outside-model>:" + string.Join("/", Enumerable.Reverse(parts));
            parts.Reverse();
            return string.Join("/", parts);
        }

        sealed class RigObservation
        {
            public GameObject Player;
            public MetaAvatarApplier Applier;
            public GameObject Model;
            public Animator PlayerAnimator;
            public Animator AppliedAnimator;
            public AvatarVisualInitializer.Report InitializerReport;
            public int TransformCount;
            public int SkinnedMeshCount;
            public int MeshRendererCount;
            public int TotalVertices;
            public int TotalTriangles;
            public int TotalSkinnedBoneRefs;
            public int TotalWeightedBoneRefs;
            public int ValidSkinnedMeshes;
            public int InvalidSkinnedMeshes;
            public int UniqueBoneCount;
            public bool AllRootBonesInsideModel = true;
            public bool AllWeightsValid = true;
            public bool HasHipsTransform;
            public bool HasValidHumanoidAvatarOnModel;
            public bool HasBoundHips;
            public float WeightedBoundsHeight;
            public float WeightedBoundsWidth;
            public float WeightedBoundsDepth;
            public string SkeletonPaths;
            public string TopLevelChildren;
            public readonly List<string> SmrSummaries = new List<string>();
            public readonly List<Transform> AllTransforms = new List<Transform>();
        }

        static RigObservation Observe(GameObject player, MetaAvatarApplier applier, GameObject model)
        {
            var obs = new RigObservation
            {
                Player = player,
                Applier = applier,
                Model = model,
                PlayerAnimator = player.GetComponent<Animator>(),
                AppliedAnimator = model != null ? model.GetComponent<Animator>() : null,
            };
            if (model == null) return obs;

            obs.InitializerReport = model.GetComponent<AvatarVisualInitializer>() != null
                ? model.GetComponent<AvatarVisualInitializer>().LastReport
                : null;

            Transform[] transforms = model.GetComponentsInChildren<Transform>(true);
            obs.TransformCount = transforms.Length;
            obs.AllTransforms.AddRange(transforms);
            obs.TopLevelChildren = string.Join(", ", model.transform.Cast<Transform>().Select(t => t.name));
            obs.SkeletonPaths = string.Join("; ", transforms.Select(t => RelativePath(t, model.transform)));
            obs.HasHipsTransform = transforms.Any(t =>
                t.name.IndexOf("Hips", StringComparison.OrdinalIgnoreCase) >= 0);

            SkinnedMeshRenderer[] smrs = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            obs.SkinnedMeshCount = smrs.Length;
            obs.MeshRendererCount = model.GetComponentsInChildren<MeshRenderer>(true).Length;

            var uniqueBones = new HashSet<Transform>();
            bool boundsStarted = false;
            Bounds bounds = default;

            for (int i = 0; i < smrs.Length; i++)
            {
                SkinnedMeshRenderer smr = smrs[i];
                Mesh mesh = smr != null ? smr.sharedMesh : null;
                Transform[] bones = smr != null ? smr.bones : null;
                int boneCount = bones != null ? bones.Length : 0;
                int bindposeCount = mesh != null && mesh.bindposes != null ? mesh.bindposes.Length : 0;
                int boneWeightCount = mesh != null && mesh.boneWeights != null ? mesh.boneWeights.Length : 0;
                int vertexCount = mesh != null ? mesh.vertexCount : 0;
                int triangleCount = mesh != null && mesh.triangles != null ? mesh.triangles.Length / 3 : 0;

                bool valid = smr != null && mesh != null && vertexCount > 0 &&
                             boneCount > 0 && smr.rootBone != null &&
                             bindposeCount == boneCount && boneWeightCount == vertexCount;
                int badWeightVertices = 0;
                int weightedBones = 0;
                float minWeightSum = float.PositiveInfinity;
                float maxWeightSum = 0f;
                if (mesh != null && mesh.boneWeights != null)
                {
                    BoneWeight[] weights = mesh.boneWeights;
                    var weightedBoneSet = new HashSet<int>();
                    for (int v = 0; v < weights.Length; v++)
                    {
                        BoneWeight w = weights[v];
                        float sum = w.weight0 + w.weight1 + w.weight2 + w.weight3;
                        if (float.IsNaN(sum) || float.IsInfinity(sum)) { badWeightVertices++; continue; }
                        minWeightSum = Mathf.Min(minWeightSum, sum);
                        maxWeightSum = Mathf.Max(maxWeightSum, sum);
                        bool ok = sum >= 0.99f && sum <= 1.01f;
                        void Check(int idx, float value)
                        {
                            if (value <= 0f) return;
                            if (idx < 0 || idx >= boneCount) { ok = false; return; }
                            weightedBoneSet.Add(idx);
                        }
                        Check(w.boneIndex0, w.weight0);
                        Check(w.boneIndex1, w.weight1);
                        Check(w.boneIndex2, w.weight2);
                        Check(w.boneIndex3, w.weight3);
                        if (!ok) badWeightVertices++;
                    }
                    weightedBones = weightedBoneSet.Count;
                    if (badWeightVertices > 0) obs.AllWeightsValid = false;
                }
                else
                {
                    obs.AllWeightsValid = false;
                }

                if (smr != null && smr.rootBone != null && smr.rootBone.IsChildOf(model.transform))
                {
                    // valid rootBone location
                }
                else
                {
                    obs.AllRootBonesInsideModel = false;
                }

                if (bones != null)
                {
                    for (int b = 0; b < bones.Length; b++)
                    {
                        if (bones[b] == null) { valid = false; obs.AllRootBonesInsideModel = false; continue; }
                        uniqueBones.Add(bones[b]);
                    }
                }

                if (valid && badWeightVertices == 0 && smr.rootBone.IsChildOf(model.transform)) obs.ValidSkinnedMeshes++;
                else obs.InvalidSkinnedMeshes++;

                obs.TotalVertices += vertexCount;
                obs.TotalTriangles += triangleCount;
                obs.TotalSkinnedBoneRefs += boneCount;
                obs.TotalWeightedBoneRefs += weightedBones;

                if (smr != null && smr.enabled && smr.gameObject.activeInHierarchy)
                {
                    if (!boundsStarted) { bounds = smr.bounds; boundsStarted = true; }
                    else bounds.Encapsulate(smr.bounds);
                }

                string summary =
                    "SMR[" + i + "] | node=" + RelativePath(smr.transform, model.transform) +
                    " | mesh=" + (mesh != null ? mesh.name : "<null>") +
                    " | enabled=" + (smr != null && smr.enabled) +
                    " | vertices=" + vertexCount +
                    " | triangles=" + triangleCount +
                    " | bones=" + boneCount +
                    " | uniqueWeightedBones=" + weightedBones +
                    " | rootBone=" + (smr != null && smr.rootBone != null ? RelativePath(smr.rootBone, model.transform) : "<null>") +
                    " | rootBoneInsideModel=" + (smr != null && smr.rootBone != null && smr.rootBone.IsChildOf(model.transform)) +
                    " | bindposes=" + bindposeCount +
                    " | boneWeights=" + boneWeightCount +
                    " | badWeightVertices=" + badWeightVertices +
                    " | weightSum=[" + (float.IsInfinity(minWeightSum) ? 0f : minWeightSum).ToString("0.####") +
                    "," + maxWeightSum.ToString("0.####") + "]" +
                    " | meshBoundsSize=" + (mesh != null ? mesh.bounds.size.ToString("0.###") : "<null>");
                obs.SmrSummaries.Add(summary);
            }

            obs.UniqueBoneCount = uniqueBones.Count;
            if (boundsStarted)
            {
                obs.WeightedBoundsHeight = bounds.size.y;
                obs.WeightedBoundsWidth = bounds.size.x;
                obs.WeightedBoundsDepth = bounds.size.z;
            }

            if (obs.AppliedAnimator != null)
            {
                obs.HasValidHumanoidAvatarOnModel =
                    obs.AppliedAnimator.avatar != null &&
                    obs.AppliedAnimator.avatar.isValid &&
                    obs.AppliedAnimator.avatar.isHuman;
                Transform hips = obs.AppliedAnimator.GetBoneTransform(HumanBodyBones.Hips);
                obs.HasBoundHips = hips != null && hips.IsChildOf(model.transform);
            }

            return obs;
        }

        static void LogObservation(string prefix, RigObservation obs)
        {
            Debug.Log("[" + prefix + "] ===== MODEL HIERARCHY =====");
            Debug.Log("[" + prefix + "] model=" + (obs.Model != null ? obs.Model.name : "<null>") +
                      " | parent=" + (obs.Model != null ? RelativePath(obs.Model.transform.parent, obs.Player.transform) : "<null>") +
                      " | activeSelf=" + (obs.Model != null && obs.Model.activeSelf) +
                      " | transforms=" + obs.TransformCount +
                      " | topLevelChildren=[" + obs.TopLevelChildren + "]" +
                      " | hasHipsName=" + obs.HasHipsTransform);
            Debug.Log("[" + prefix + "] skeletonPaths=" + obs.SkeletonPaths);

            Debug.Log("[" + prefix + "] ===== SKINNING =====");
            Debug.Log("[" + prefix + "] renderers | total=" + (obs.Model != null ? obs.Model.GetComponentsInChildren<Renderer>(true).Length : 0) +
                      " | skinned=" + obs.SkinnedMeshCount +
                      " | meshRenderers=" + obs.MeshRendererCount +
                      " | validSkinned=" + obs.ValidSkinnedMeshes +
                      " | invalidSkinned=" + obs.InvalidSkinnedMeshes +
                      " | vertices=" + obs.TotalVertices +
                      " | triangles=" + obs.TotalTriangles +
                      " | uniqueBones=" + obs.UniqueBoneCount +
                      " | boneRefs=" + obs.TotalSkinnedBoneRefs +
                      " | weightedBoneRefs=" + obs.TotalWeightedBoneRefs +
                      " | allRootBonesInsideModel=" + obs.AllRootBonesInsideModel +
                      " | allWeightsValid=" + obs.AllWeightsValid +
                      " | weightedBoundsSize=" + obs.WeightedBoundsWidth.ToString("0.###") + "x" +
                      obs.WeightedBoundsHeight.ToString("0.###") + "x" + obs.WeightedBoundsDepth.ToString("0.###"));
            foreach (string summary in obs.SmrSummaries) Debug.Log("[" + prefix + "] " + summary);

            if (obs.InitializerReport != null)
            {
                var r = obs.InitializerReport;
                Debug.Log("[" + prefix + "] initializerReport | rig=" + r.RiggingStatus +
                          " | renderers=" + r.RendererCount +
                          " | skinned=" + r.SkinnedMeshRendererCount +
                          " | boneRefs=" + r.BoneReferenceCount +
                          " | hasAnimator=" + r.HasAnimator +
                          " | hasController=" + r.HasAnimatorController +
                          " | validSkinWeights=" + r.HasValidSkinWeights +
                          " | validHumanoidAvatar=" + r.HasValidHumanoidAvatar +
                          " | height=" + r.OriginalHeight.ToString("0.###") + "->" + r.NormalizedHeight.ToString("0.###") +
                          " | scale=" + r.ScaleMultiplier.ToString("0.####") +
                          " | groundOffset=" + r.GroundOffset.ToString("0.###"));
            }

            Debug.Log("[" + prefix + "] ===== ANIMATOR / HUMANOID =====");
            Debug.Log("[" + prefix + "] playerAnimator | present=" + (obs.PlayerAnimator != null) +
                      " | enabled=" + (obs.PlayerAnimator != null && obs.PlayerAnimator.enabled) +
                      " | avatar=" + (obs.PlayerAnimator != null && obs.PlayerAnimator.avatar != null ? obs.PlayerAnimator.avatar.name : "<null>") +
                      " | avatarValid=" + (obs.PlayerAnimator != null && obs.PlayerAnimator.avatar != null && obs.PlayerAnimator.avatar.isValid) +
                      " | avatarHuman=" + (obs.PlayerAnimator != null && obs.PlayerAnimator.avatar != null && obs.PlayerAnimator.avatar.isHuman));
            Debug.Log("[" + prefix + "] appliedAnimator | present=" + (obs.AppliedAnimator != null) +
                      " | enabled=" + (obs.AppliedAnimator != null && obs.AppliedAnimator.enabled) +
                      " | avatar=" + (obs.AppliedAnimator != null && obs.AppliedAnimator.avatar != null ? obs.AppliedAnimator.avatar.name : "<null>") +
                      " | avatarValid=" + (obs.AppliedAnimator != null && obs.AppliedAnimator.avatar != null && obs.AppliedAnimator.avatar.isValid) +
                      " | avatarHuman=" + (obs.AppliedAnimator != null && obs.AppliedAnimator.avatar != null && obs.AppliedAnimator.avatar.isHuman) +
                      " | controller=" + (obs.AppliedAnimator != null && obs.AppliedAnimator.runtimeAnimatorController != null ? obs.AppliedAnimator.runtimeAnimatorController.name : "<null>") +
                      " | hasBoundHips=" + obs.HasBoundHips +
                      " | hasValidHumanoidAvatarOnModel=" + obs.HasValidHumanoidAvatarOnModel);
            foreach (Animator a in obs.Model.GetComponentsInChildren<Animator>(true))
            {
                Transform hips = a.GetBoneTransform(HumanBodyBones.Hips);
                Debug.Log("[" + prefix + "] animatorComponent | node=" + RelativePath(a.transform, obs.Model.transform) +
                          " | active=" + a.gameObject.activeInHierarchy +
                          " | enabled=" + a.enabled +
                          " | avatar=" + (a.avatar != null ? a.avatar.name : "<null>") +
                          " | hips=" + (hips != null ? RelativePath(hips, obs.Model.transform) : "<not-bound>"));
            }
        }

        static IEnumerator RunApply(GameObject player, MetaAvatarApplier applier, string productId,
            CancellationToken ct, Action<AvatarApplyService.ApplyResult> onDone, float timeoutSeconds = 60f)
        {
            string zipPath = FixturePath(XBotZipName);
            Assert.IsTrue(File.Exists(zipPath), "Mixamo X Bot ZIP fixture must exist at " + zipPath);
            string fileUrl = ToFileUrl(zipPath);

            Task<AvatarApplyService.ApplyResult> task = AvatarApplyService.ApplyWithResultAsync(
                player, productId, "v1", fileUrl, TestCacheFolder, ct);

            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;

            Assert.IsTrue(task.IsCompleted, "ApplyWithResultAsync timed out after " + timeoutSeconds + "s");
            Assert.IsFalse(task.IsFaulted, "ApplyWithResultAsync faulted: " + task.Exception);
            onDone(task.Result);
        }

        [UnityTest]
        public IEnumerator MixamoXBot_DownloadCacheImportApply_SkinnedRigIntegrity()
        {
            string zipPath = FixturePath(XBotZipName);
            string playerPrefabPath = PlayerPrefabPath;
            Assert.IsTrue(File.Exists(zipPath), "Mixamo X Bot ZIP fixture must exist at " + zipPath);
            GameObject playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(playerPrefabPath);
            Assert.IsNotNull(playerPrefab, "Production player prefab must exist at " + playerPrefabPath);

            string productId = "mixamo_xbot_rig_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string cachePath = AvatarCacheService.GetCachePath(productId, "v1", TestCacheFolder);
            GameObject player = null;
            try
            {
                player = UnityEngine.Object.Instantiate(playerPrefab);
                player.name = "Local_Player_MixamoRigProbe";
                player.transform.position = new Vector3(2.5f, 0.25f, -1.75f);
                player.transform.rotation = Quaternion.Euler(0f, 37f, 0f);
                player.transform.localScale = new Vector3(1.1f, 1f, 0.9f);

                Vector3 rootPositionBefore = player.transform.position;
                Quaternion rootRotationBefore = player.transform.rotation;
                Vector3 rootScaleBefore = player.transform.localScale;
                CharacterController cc = player.GetComponent<CharacterController>();
                Assert.IsNotNull(cc, "Production player prefab must carry CharacterController");
                float ccHeightBefore = cc.height;
                float ccRadiusBefore = cc.radius;
                bool ccEnabledBefore = cc.enabled;

                MetaAvatarApplier applier = player.GetComponent<MetaAvatarApplier>();
                Assert.IsNotNull(applier, "Production player prefab must carry MetaAvatarApplier");
                SetPrivate(applier, "persistLocalSelection", false);
                SetPrivate(applier, "initialized", true);

                AvatarApplyService.ApplyResult result = default;
                yield return RunApply(player, applier, productId, CancellationToken.None, r => result = r);

                Debug.Log("[MixamoRigEdit] ApplyResult | productId=" + productId +
                          " | success=" + result.Success +
                          " | stage=" + result.Stage +
                          " | error=" + (result.Error ?? string.Empty) +
                          " | downloadUrl=" + ToFileUrl(zipPath));
                Assert.IsTrue(result.Success, "Mixamo X Bot apply must succeed: [" + result.Stage + "] " + result.Error);
                Assert.AreEqual(productId, applier.CurrentAvatarId, "Applier must report the applied Mixamo product ID");

                Transform skinAvatar = player.transform.Find("Visual/SkinAvatar");
                Assert.IsNotNull(skinAvatar, "Visual/SkinAvatar container must exist after apply");
                GameObject model = null;
                Transform installed = skinAvatar.Find("Avatar_" + productId);
                if (installed != null) model = installed.gameObject;
                Assert.IsNotNull(model, "Applied model must live under Visual/SkinAvatar/Avatar_<productId>");
                Assert.IsTrue(model.activeSelf, "Applied Mixamo model must be active");
                Assert.IsTrue(File.Exists(cachePath), "file:/// download must populate the production cache: " + cachePath);
                AvatarCacheService.CacheEntryMetadata meta =
                    AvatarCacheService.ReadMetadata(productId, "v1", TestCacheFolder);
                Assert.IsNotNull(meta, "Cache metadata must exist after download");
                Assert.AreEqual("zip", meta.Format, "Cache metadata must record the real ZIP format");
                Assert.AreEqual(new FileInfo(zipPath).Length, meta.FileSize, "Cache size must equal the fixture ZIP size");

                Vector3 rootPositionAfter = player.transform.position;
                Quaternion rootRotationAfter = player.transform.rotation;
                Vector3 rootScaleAfter = player.transform.localScale;
                Debug.Log("[MixamoRigEdit] rootPreservation | posBefore=" + rootPositionBefore.ToString("0.####") +
                          " | posAfter=" + rootPositionAfter.ToString("0.####") +
                          " | rotBefore=" + rootRotationBefore.eulerAngles.ToString("0.###") +
                          " | rotAfter=" + rootRotationAfter.eulerAngles.ToString("0.###") +
                          " | scaleBefore=" + rootScaleBefore.ToString("0.###") +
                          " | scaleAfter=" + rootScaleAfter.ToString("0.###") +
                          " | ccEnabled=" + cc.enabled + " | ccHeight=" + cc.height + " | ccRadius=" + cc.radius);

                RigObservation obs = Observe(player, applier, model);
                LogObservation("MixamoRigEdit", obs);

                Assert.AreEqual(rootPositionBefore.x, rootPositionAfter.x, 0.0001f, "Player root X must be unchanged");
                Assert.AreEqual(rootPositionBefore.y, rootPositionAfter.y, 0.0001f, "Player root Y must be unchanged");
                Assert.AreEqual(rootPositionBefore.z, rootPositionAfter.z, 0.0001f, "Player root Z must be unchanged");
                Assert.Less(Quaternion.Angle(rootRotationBefore, rootRotationAfter), 0.001f, "Player root rotation must be unchanged");
                Assert.AreEqual(rootScaleBefore, rootScaleAfter, "Player root scale must be unchanged");
                Assert.AreEqual(ccEnabledBefore, cc.enabled, "CharacterController enabled state must be unchanged");
                Assert.AreEqual(ccHeightBefore, cc.height, 0.0001f, "CharacterController height must be unchanged");
                Assert.AreEqual(ccRadiusBefore, cc.radius, 0.0001f, "CharacterController radius must be unchanged");

                Assert.GreaterOrEqual(obs.SkinnedMeshCount, 1, "Imported Mixamo model must have >=1 SkinnedMeshRenderer");
                Assert.AreEqual(obs.SkinnedMeshCount, obs.ValidSkinnedMeshes,
                    "Every SMR must have a mesh, bones, rootBone inside model, bindposes and weights");
                Assert.IsTrue(obs.AllWeightsValid, "Every vertex weight must normalize to ~1 with valid bone indices");
                Assert.IsTrue(obs.AllRootBonesInsideModel, "Every SMR rootBone must be inside the imported model");
                Assert.Greater(obs.UniqueBoneCount, 10, "Imported Mixamo skeleton must expose real bones");
                Assert.Greater(obs.TotalSkinnedBoneRefs, 10, "SMRs must reference the imported skeleton");
                Assert.Greater(obs.TotalVertices, 1000, "Imported Mixamo character mesh must be a real character, not a placeholder");
                Assert.Greater(obs.TotalTriangles, 100, "Imported Mixamo character must contain real geometry");
                Assert.IsTrue(obs.HasHipsTransform, "Imported Mixamo skeleton must contain a Hips bone");
                Assert.IsNotNull(obs.InitializerReport, "AvatarVisualInitializer must attach a report");
                Assert.AreEqual(obs.SkinnedMeshCount, obs.InitializerReport.SkinnedMeshRendererCount,
                    "Initializer report must count the imported skinned renderers");
                Assert.IsTrue(obs.InitializerReport.HasValidSkinWeights, "Initializer must validate the runtime skin weights");
                Assert.AreEqual(1.8f, obs.InitializerReport.NormalizedHeight, 0.03f,
                    "Initializer must normalize the imported character to ~1.8m");
                Assert.Greater(obs.InitializerReport.OriginalHeight, 0.2f, "Raw imported character must have real height");
                Assert.Greater(obs.WeightedBoundsHeight, 0.5f, "Skinned model must not be flattened into a static plane");
            }
            finally
            {
                if (player != null) UnityEngine.Object.DestroyImmediate(player);
                AvatarCacheService.Invalidate(productId, "v1", TestCacheFolder);
                TestFileCleanup.DeleteFile(cachePath);
            }
        }

        [UnityTest]
        public IEnumerator MixamoXBot_Apply_HumanoidAvatarIsValidAndAnimatorBound()
        {
            string playerPrefabPath = PlayerPrefabPath;
            GameObject playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(playerPrefabPath);
            Assert.IsNotNull(playerPrefab, "Production player prefab must exist at " + playerPrefabPath);

            string productId = "mixamo_xbot_humanoid_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string cachePath = AvatarCacheService.GetCachePath(productId, "v1", TestCacheFolder);
            GameObject player = null;
            try
            {
                player = UnityEngine.Object.Instantiate(playerPrefab);
                player.name = "Local_Player_MixamoHumanoidProbe";
                MetaAvatarApplier applier = player.GetComponent<MetaAvatarApplier>();
                Assert.IsNotNull(applier, "Production player prefab must carry MetaAvatarApplier");
                SetPrivate(applier, "persistLocalSelection", false);
                SetPrivate(applier, "initialized", true);

                AvatarApplyService.ApplyResult result = default;
                yield return RunApply(player, applier, productId, CancellationToken.None, r => result = r);

                Assert.IsTrue(result.Success, "Mixamo X Bot apply must succeed: [" + result.Stage + "] " + result.Error);
                Transform skinAvatar = player.transform.Find("Visual/SkinAvatar");
                Assert.IsNotNull(skinAvatar, "Visual/SkinAvatar container must exist after apply");
                Transform installed = skinAvatar.Find("Avatar_" + productId);
                Assert.IsNotNull(installed, "Applied model must exist under Visual/SkinAvatar/Avatar_<productId>");
                GameObject model = installed.gameObject;

                RigObservation obs = Observe(player, applier, model);
                LogObservation("MixamoRigEditHumanoid", obs);

                Assert.IsNotNull(obs.AppliedAnimator,
                    "Applied Mixamo model must have an Animator component created by G7PlayerLocomotionAnimator");
                Assert.IsTrue(obs.AppliedAnimator.enabled,
                    "Applied Mixamo model Animator must be enabled only when the Humanoid rig can bind");
                Assert.IsNotNull(obs.AppliedAnimator.avatar,
                    "Applied Mixamo model Animator must have a valid Humanoid Avatar");
                Assert.IsTrue(obs.AppliedAnimator.avatar.isValid,
                    "Applied Mixamo model Animator Avatar must be valid");
                Assert.IsTrue(obs.AppliedAnimator.avatar.isHuman,
                    "Applied Mixamo model Animator Avatar must be Humanoid");
                Assert.IsNotNull(obs.AppliedAnimator.runtimeAnimatorController,
                    "Applied Mixamo model Animator must carry the production locomotion controller");
                Assert.IsTrue(obs.HasBoundHips,
                    "Applied Mixamo model Animator must bind HumanBodyBones.Hips to my rig");
                if (obs.InitializerReport != null)
                {
                    Assert.IsTrue(obs.InitializerReport.HasValidHumanoidAvatar,
                        "AvatarVisualInitializer must report a valid Humanoid Avatar on the applied model");
                }
            }
            finally
            {
                if (player != null) UnityEngine.Object.DestroyImmediate(player);
                AvatarCacheService.Invalidate(productId, "v1", TestCacheFolder);
                TestFileCleanup.DeleteFile(cachePath);
            }
        }
    }
}
