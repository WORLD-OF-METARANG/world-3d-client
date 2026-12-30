using System;
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Network_A.Avatar;
using Network_A.GameIntegration.Movement;

namespace Network_A.Avatar.Editor
{
    public static class WireSkinAvatarNetRefs
    {
        const string PlayerPath = "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net_Player.prefab";
        const string LegacyPlayerPath = "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net.prefab";

        [MenuItem("Tools/Meta/Avatar/Wire SkinAvatar_Net Refs", false, 25)]
        public static void Wire()
        {
            string prefabPath = File.Exists(PlayerPath) ? PlayerPath : LegacyPlayerPath;
            if (!File.Exists(prefabPath))
            {
                Debug.LogError($"[WireSkinAvatarNetRefs] Player prefab not found: {PlayerPath} or {LegacyPlayerPath}");
                return;
            }

            GameObject root = null;
            try
            {
                root = PrefabUtility.LoadPrefabContents(prefabPath);
                if (root == null)
                {
                    Debug.LogError($"[WireSkinAvatarNetRefs] Failed to load prefab contents: {prefabPath}");
                    return;
                }

                if (root.transform.parent != null || root.transform.root != root.transform ||
                    root.transform.childCount == 0)
                {
                    Debug.LogError($"[WireSkinAvatarNetRefs] STOP: prefab is not a single non-empty root: {prefabPath}");
                    return;
                }

                MetaAvatarApplier applier = root.GetComponent<MetaAvatarApplier>();
                MetaAvatarNetSync netSync = root.GetComponent<MetaAvatarNetSync>();
                RealtimePlayerMovementSender movementSender = root.GetComponent<RealtimePlayerMovementSender>();
                Transform visualRoot = root.transform.Find("Visual");
                if (visualRoot == null && applier != null && IsValidVisual(applier.VisualRoot, root.transform))
                    visualRoot = applier.VisualRoot;
                if (visualRoot == null)
                    visualRoot = FindVisualRoot(root);

                if (applier == null || netSync == null || movementSender == null || visualRoot == null)
                {
                    Debug.LogError(
                        $"[WireSkinAvatarNetRefs] STOP: required root reference missing. " +
                        $"applier={applier != null}, netSync={netSync != null}, movementSender={movementSender != null}, " +
                        $"visualRoot={visualRoot != null}, prefab={prefabPath}");
                    return;
                }

                applier.VisualRoot = visualRoot;
                netSync.MovementSender = movementSender;

                GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
                if (savedPrefab == null)
                {
                    Debug.LogError($"[WireSkinAvatarNetRefs] Failed to save wired prefab: {prefabPath}");
                    return;
                }

                Debug.Log(
                    $"[WireSkinAvatarNetRefs] PASS: saved {prefabPath}; " +
                    $"VisualRoot={GetPath(visualRoot, root.transform)}; MovementSender={movementSender.GetType().Name}.");
            }
            finally
            {
                if (root != null)
                    PrefabUtility.UnloadPrefabContents(root);
            }
        }

        static Transform FindVisualRoot(GameObject root)
        {
            Transform namedVisual = root.transform.Find("Visual");
            if (namedVisual != null)
                return namedVisual;

            Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
            string[] priorityNames = { "Visual", "SkinAvatar", "Mesh", "Avatar", "Body", "Model" };

            foreach (string priorityName in priorityNames)
            {
                foreach (Transform candidate in transforms)
                {
                    if (candidate == root.transform ||
                        !string.Equals(candidate.name, priorityName, StringComparison.OrdinalIgnoreCase) ||
                        (!string.Equals(candidate.name, "Visual", StringComparison.OrdinalIgnoreCase) &&
                         !HasVisualContent(candidate)) ||
                        IsInsideUi(candidate, root.transform))
                        continue;

                    return candidate;
                }
            }

            foreach (Transform candidate in transforms)
            {
                if (candidate != root.transform && HasVisualContent(candidate) &&
                    !IsInsideUi(candidate, root.transform))
                    return candidate;
            }

            return null;
        }

        static bool HasVisualContent(Transform candidate)
        {
            return candidate.GetComponentInChildren<MeshRenderer>(true) != null ||
                   candidate.GetComponentInChildren<SkinnedMeshRenderer>(true) != null ||
                   candidate.GetComponentInChildren<Animator>(true) != null;
        }

        static bool IsInsideUi(Transform candidate, Transform root)
        {
            Transform current = candidate;
            while (current != null && current != root)
            {
                if (current.GetComponent<Canvas>() != null ||
                    current.GetComponent<EventSystem>() != null ||
                    IsPureUi(current))
                    return true;
                current = current.parent;
            }
            return false;
        }

        static bool IsPureUi(Transform transform)
        {
            bool hasGraphic = transform.GetComponent<Graphic>() != null;
            bool hasWorldVisual =
                transform.GetComponent<MeshRenderer>() != null ||
                transform.GetComponent<SkinnedMeshRenderer>() != null ||
                transform.GetComponent<Animator>() != null;
            return hasGraphic && !hasWorldVisual;
        }

        static bool IsValidVisual(Transform candidate, Transform root)
        {
            return candidate != null && candidate != root && candidate.IsChildOf(root) &&
                   (string.Equals(candidate.name, "Visual", StringComparison.OrdinalIgnoreCase) ||
                    HasVisualContent(candidate)) &&
                   !IsInsideUi(candidate, root);
        }

        static string GetPath(Transform target, Transform root)
        {
            var parts = new Stack<string>();
            Transform current = target;
            while (current != null)
            {
                parts.Push(current.name);
                if (current == root)
                    break;
                current = current.parent;
            }
            return string.Join("/", parts.ToArray());
        }
    }
}
