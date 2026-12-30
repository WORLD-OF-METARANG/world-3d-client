using System;
using UnityEngine;

namespace Network_A.Avatar
{
    /// <summary>
    /// Idempotent runtime normalization for downloaded avatar models.
    /// It never moves or scales the network player root.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AvatarVisualInitializer : MonoBehaviour
    {
        [Serializable]
        public sealed class Report
        {
            public string AvatarId;
            public string PrefabName;
            public string RiggingStatus;
            public int RendererCount;
            public int SkinnedMeshRendererCount;
            public int BoneReferenceCount;
            public bool HasAnimator;
            public bool HasAnimatorController;
            public bool HasValidSkinWeights;
            public bool HasValidHumanoidAvatar;
            public float OriginalHeight;
            public float NormalizedHeight;
            public float ScaleMultiplier;
            public float GroundOffset;
            public Vector3 OriginalLocalPosition;
            public Quaternion OriginalLocalRotation;
            public Vector3 OriginalLocalScale;
        }

        const float TargetHeight = 1.8f;
        const float MinimumHeight = 0.0001f;

        public string AvatarId { get; private set; }
        public Report LastReport { get; private set; }

        public static void RecordGroundAlignment(GameObject model, float localOffset)
        {
            if (model == null) return;
            AvatarVisualInitializer state = model.GetComponent<AvatarVisualInitializer>();
            if (state == null || state.LastReport == null) return;

            Transform parent = model.transform.parent;
            Vector3 worldOffset = parent != null
                ? parent.TransformVector(Vector3.up * localOffset)
                : Vector3.up * localOffset;
            state.LastReport.GroundOffset = worldOffset.y;
        }

        public static Report Initialize(GameObject model, string avatarId)
        {
            if (model == null)
                return null;

            AvatarVisualInitializer state = model.GetComponent<AvatarVisualInitializer>();
            if (state == null)
            {
                state = model.AddComponent<AvatarVisualInitializer>();
                state.AvatarId = avatarId;
                state.CaptureAndNormalize(model);
            }
            else if (!string.Equals(state.AvatarId, avatarId, StringComparison.Ordinal))
            {
                state.AvatarId = avatarId;
                if (state.LastReport != null)
                    state.LastReport.AvatarId = avatarId;
            }

            return state.LastReport;
        }

        void CaptureAndNormalize(GameObject model)
        {
            Report report = new Report
            {
                AvatarId = AvatarId,
                PrefabName = model.name,
                OriginalLocalPosition = model.transform.localPosition,
                OriginalLocalRotation = model.transform.localRotation,
                OriginalLocalScale = model.transform.localScale
            };

            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            report.RendererCount = renderers.Length;

            if (!TryGetVisualBounds(model, out Bounds bounds))
            {
                LastReport = report;
                Debug.LogWarning("[AvatarVisualInitializer] No usable visible mesh bounds | avatarId=" + AvatarId +
                                 " | prefab=" + model.name);
                return;
            }

            report.OriginalHeight = bounds.size.y;
            report.NormalizedHeight = report.OriginalHeight;

            if (report.OriginalHeight > MinimumHeight && IsFinite(report.OriginalHeight))
            {
                float scale = TargetHeight / report.OriginalHeight;
                model.transform.localScale *= scale;
                report.ScaleMultiplier = scale;

                if (TryGetVisualBounds(model, out Bounds normalizedBounds))
                    report.NormalizedHeight = normalizedBounds.size.y;
            }

            CountRig(model, report);

            LastReport = report;
            Debug.Log("[AvatarVisualInitializer] Initialized | avatarId=" + report.AvatarId +
                      " | prefab=" + report.PrefabName +
                      " | renderers=" + report.RendererCount +
                      " | skinned=" + report.SkinnedMeshRendererCount +
                      " | bones=" + report.BoneReferenceCount +
                      " | rig=" + report.RiggingStatus +
                      " | animator=" + (report.HasAnimator ? "present" : "none") +
                      " | controller=" + (report.HasAnimatorController ? "present" : "none") +
                      " | skinWeights=" + (report.HasValidSkinWeights ? "valid" : "missing/invalid") +
                      " | humanoidAvatar=" + (report.HasValidHumanoidAvatar ? "valid" : "unavailable") +
                      " | height=" + report.OriginalHeight.ToString("0.###") +
                      " -> " + report.NormalizedHeight.ToString("0.###") +
                      " | scale=" + report.ScaleMultiplier.ToString("0.###") +
                      " | groundOffset=" + report.GroundOffset.ToString("0.###") +
                      " | originalLocalRotation=" + report.OriginalLocalRotation.eulerAngles.ToString("0.##"));
        }

        static void CountRig(GameObject model, Report report)
        {
            SkinnedMeshRenderer[] skinnedRenderers =
                model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            report.SkinnedMeshRendererCount = skinnedRenderers.Length;
            bool hasValidSkinWeights = skinnedRenderers.Length > 0;

            foreach (SkinnedMeshRenderer skinned in skinnedRenderers)
            {
                if (skinned == null || skinned.sharedMesh == null ||
                    skinned.bones == null || skinned.bones.Length == 0 ||
                    skinned.rootBone == null)
                {
                    hasValidSkinWeights = false;
                    continue;
                }

                Mesh mesh = skinned.sharedMesh;
                report.BoneReferenceCount += skinned.bones.Length;
                if (mesh.bindposes == null || mesh.bindposes.Length != skinned.bones.Length ||
                    mesh.boneWeights == null || mesh.boneWeights.Length != mesh.vertexCount)
                {
                    hasValidSkinWeights = false;
                    continue;
                }

                BoneWeight[] weights = mesh.boneWeights;
                for (int i = 0; i < weights.Length; i++)
                {
                    BoneWeight weight = weights[i];
                    float total = weight.weight0 + weight.weight1 + weight.weight2 + weight.weight3;
                    if (!IsFinite(total) || total < 0.99f || total > 1.01f ||
                        !IsValidInfluence(weight.boneIndex0, weight.weight0, skinned.bones.Length) ||
                        !IsValidInfluence(weight.boneIndex1, weight.weight1, skinned.bones.Length) ||
                        !IsValidInfluence(weight.boneIndex2, weight.weight2, skinned.bones.Length) ||
                        !IsValidInfluence(weight.boneIndex3, weight.weight3, skinned.bones.Length))
                    {
                        hasValidSkinWeights = false;
                        break;
                    }
                }
            }

            Animator animator = model.GetComponent<Animator>();
            if (animator == null)
                animator = model.GetComponentInChildren<Animator>(true);

            if (animator != null)
            {
                report.HasAnimator = true;
                report.HasAnimatorController = animator.runtimeAnimatorController != null;
                report.HasValidHumanoidAvatar =
                    animator.avatar != null &&
                    animator.avatar.isValid &&
                    animator.avatar.isHuman;
            }

            report.HasValidSkinWeights = hasValidSkinWeights;
            if (skinnedRenderers.Length == 0)
            {
                report.RiggingStatus =
                    "Static mesh; automatic rigging skipped because this geometry has no skeleton, weights, or neutral-pose semantics.";
            }
            else if (!hasValidSkinWeights)
            {
                report.RiggingStatus = "Skinned renderer detected, but bones, bind poses, or normalized weights are invalid.";
            }
            else
            {
                report.RiggingStatus = "Existing skinning data detected.";
            }
        }

        static bool IsValidInfluence(int boneIndex, float weight, int boneCount)
        {
            return IsFinite(weight) && weight >= 0f &&
                   (weight <= 0f || (boneIndex >= 0 && boneIndex < boneCount));
        }

        static bool TryGetVisualBounds(GameObject model, out Bounds bounds)
        {
            bool found = false;
            bounds = default;

            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || !renderer.enabled ||
                    !renderer.gameObject.activeInHierarchy)
                    continue;

                if (renderer is SkinnedMeshRenderer &&
                    ((SkinnedMeshRenderer)renderer).sharedMesh == null)
                    continue;
                if (renderer is MeshRenderer &&
                    renderer.GetComponent<MeshFilter>()?.sharedMesh == null)
                    continue;

                Bounds localBounds = renderer.localBounds;
                Matrix4x4 localToWorld = renderer.localToWorldMatrix;
                Vector3 center = localBounds.center;
                Vector3 extents = localBounds.extents;
                for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                for (int z = -1; z <= 1; z += 2)
                {
                    Vector3 corner = center + Vector3.Scale(extents, new Vector3(x, y, z));
                    Vector3 worldCorner = localToWorld.MultiplyPoint3x4(corner);
                    found = MergeBounds(
                        ref bounds,
                        new Bounds(worldCorner, Vector3.zero),
                        found);
                }
            }

            return found && IsFinite(bounds.size.y);
        }

        static bool MergeBounds(ref Bounds aggregate, Bounds next, bool found)
        {
            if (!found)
            {
                aggregate = next;
                return true;
            }
            aggregate.Encapsulate(next);
            return true;
        }

        static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

    }
}
