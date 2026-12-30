using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Network_A.Avatar;
using Network_A.GameIntegration.Movement;

namespace Network_A.Avatar.Editor
{
    public static class MetaSkinAvatarNetPrep
    {
        const string SourcePlayerPath = "Assets/Prefab/Grpc_Prefab/Player.prefab";
        const string SourceAvatarSelectPath = "Assets/Before/MainAssets/sources/Prefabes/Avatares/SkinAvatar/SkinAvatar.prefab";
        const string TargetPath = "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net_Player.prefab";
        const string UiPath = "Assets/Prefab/Grpc_Prefab/UI/AvatarSelect_FromSkinAvatar.prefab";

        static readonly string[] VisualNames =
        {
            "Visual", "SkinAvatar", "Mesh", "Avatar", "Body", "Model"
        };

        [MenuItem("Tools/Meta/Avatar/Prepare SkinAvatar_Net_Player", false, 22)]
        [MenuItem("Tools/Meta/Avatar/Prepare SkinAvatar_Net Prefab", false, 23)]
        public static void Prepare()
        {
            if (!File.Exists(SourcePlayerPath))
            {
                Debug.LogError($"[MetaSkinAvatarNetPrep] STOP: Network_A player source not found: {SourcePlayerPath}");
                return;
            }

            EnsureAssetFolder("Assets/Prefab/Grpc_Prefab/SkinAvatar_Net");
            AssetDatabase.DeleteAsset(TargetPath);
            if (!AssetDatabase.CopyAsset(SourcePlayerPath, TargetPath))
            {
                Debug.LogError($"[MetaSkinAvatarNetPrep] STOP: failed to copy player source to {TargetPath}");
                return;
            }
            AssetDatabase.Refresh();

            GameObject root = null;
            bool saved = false;
            int camerasRemoved = 0;
            int strippedCount = 0;
            string visualPath = null;

            try
            {
                root = PrefabUtility.LoadPrefabContents(TargetPath);
                if (!ValidateRoot(root, TargetPath))
                    return;

                if (root.transform.childCount == 0 ||
                    root.GetComponent<CharacterController>() == null ||
                    root.GetComponent<MetaverseNetworkIdentity>() == null)
                {
                    Debug.LogError(
                        $"[MetaSkinAvatarNetPrep] STOP: source is not the expected non-empty Network_A capsule player. " +
                        $"Root={root.name}, childCount={root.transform.childCount}, " +
                        $"CharacterController={root.GetComponent<CharacterController>() != null}, " +
                        $"MetaverseNetworkIdentity={root.GetComponent<MetaverseNetworkIdentity>() != null}, source={SourcePlayerPath}");
                    return;
                }

                root.name = "SkinAvatar_Net_Player";
                camerasRemoved = RemoveMainCameraCameras(root);
                strippedCount = StripUnwantedComponents(root);

                Transform visualRoot = FindVisualRoot(root);
                if (visualRoot == null)
                {
                    Debug.LogError(
                        $"[MetaSkinAvatarNetPrep] STOP: no visual/capsule root was found for runtime avatar downloads in {TargetPath}");
                    return;
                }
                visualPath = GetPath(visualRoot, root);

                AddNetworkAStack(root);
                MetaAvatarApplier applier = root.GetComponent<MetaAvatarApplier>();
                RealtimePlayerMovementSender movementSender = root.GetComponent<RealtimePlayerMovementSender>();
                MetaAvatarNetSync netSync = root.GetComponent<MetaAvatarNetSync>();
                applier.VisualRoot = visualRoot;
                netSync.MovementSender = movementSender;

                GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(root, TargetPath);
                if (savedPrefab == null)
                {
                    Debug.LogError($"[MetaSkinAvatarNetPrep] STOP: failed to save player prefab: {TargetPath}");
                    return;
                }
                saved = true;
            }
            finally
            {
                if (root != null)
                    PrefabUtility.UnloadPrefabContents(root);

                if (!saved)
                    AssetDatabase.DeleteAsset(TargetPath);
            }

            AssetDatabase.Refresh();
            if (!VerifyPlayerPrefab(TargetPath))
                return;

            Debug.Log(
                $"[MetaSkinAvatarNetPrep] PASS: player prefab={TargetPath}; source={SourcePlayerPath}; " +
                $"cameras removed={camerasRemoved}; components stripped={strippedCount}; " +
                $"Network_A stack=root only; VisualRoot={visualPath}; runtime avatar download visual is ready.");
        }

        [MenuItem("Tools/Meta/Avatar/Extract AvatarSelect UI", false, 24)]
        public static void ExtractAvatarSelectUi()
        {
            if (!File.Exists(SourceAvatarSelectPath))
            {
                Debug.LogError($"[MetaSkinAvatarNetPrep] STOP: avatar-select UI source not found: {SourceAvatarSelectPath}");
                return;
            }

            EnsureAssetFolder("Assets/Prefab/Grpc_Prefab/UI");
            AssetDatabase.DeleteAsset(UiPath);
            if (!AssetDatabase.CopyAsset(SourceAvatarSelectPath, UiPath))
            {
                Debug.LogError($"[MetaSkinAvatarNetPrep] UI extraction failed: could not copy source to {UiPath}");
                return;
            }
            AssetDatabase.Refresh();

            GameObject root = null;
            bool saved = false;
            try
            {
                root = PrefabUtility.LoadPrefabContents(UiPath);
                if (!ValidateRoot(root, UiPath))
                    return;

                root.name = "AvatarSelect_FromSkinAvatar";
                int camerasRemoved = RemoveMainCameraCameras(root);
                int strippedCount = StripUnwantedComponents(root);

                if (HasNetworkAComponents(root))
                {
                    Debug.LogError("[MetaSkinAvatarNetPrep] UI extraction stopped: Network_A player components remain in the UI hierarchy.");
                    return;
                }

                GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(root, UiPath);
                if (savedPrefab == null)
                {
                    Debug.LogError($"[MetaSkinAvatarNetPrep] UI extraction failed while saving {UiPath}");
                    return;
                }

                saved = true;
                Debug.Log(
                    $"[MetaSkinAvatarNetPrep] UI prefab saved: {UiPath}; cameras removed={camerasRemoved}; " +
                    $"network/movement components stripped={strippedCount}.");
            }
            finally
            {
                if (root != null)
                    PrefabUtility.UnloadPrefabContents(root);
                if (!saved)
                    AssetDatabase.DeleteAsset(UiPath);
            }
        }

        static bool ValidateRoot(GameObject root, string path)
        {
            if (root == null)
            {
                Debug.LogError($"[MetaSkinAvatarNetPrep] STOP: LoadPrefabContents returned null for {path}");
                return false;
            }

            if (root.transform.parent != null || root.transform.root != root.transform)
            {
                Debug.LogError($"[MetaSkinAvatarNetPrep] STOP: loaded prefab is not a single root: {path}");
                return false;
            }

            return true;
        }

        static void EnsureAssetFolder(string folderPath)
        {
            if (AssetDatabase.IsValidFolder(folderPath))
                return;

            string parent = Path.GetDirectoryName(folderPath)?.Replace('\\', '/');
            string folderName = Path.GetFileName(folderPath);
            if (!string.IsNullOrEmpty(parent) && AssetDatabase.IsValidFolder(parent))
                AssetDatabase.CreateFolder(parent, folderName);
        }

        static Transform FindVisualRoot(GameObject root)
        {
            Transform namedVisual = root.transform.Find("Visual");
            if (namedVisual != null)
                return namedVisual;

            Transform[] candidates = root.GetComponentsInChildren<Transform>(true);
            foreach (string preferredName in VisualNames)
            {
                foreach (Transform candidate in candidates)
                {
                    if (candidate == root.transform ||
                        !string.Equals(candidate.name, preferredName, StringComparison.OrdinalIgnoreCase) ||
                        IsInsideUiBranch(candidate, root.transform) ||
                        (!string.Equals(candidate.name, "Visual", StringComparison.OrdinalIgnoreCase) &&
                         !HasVisualContent(candidate)))
                        continue;

                    return candidate;
                }
            }

            foreach (Transform candidate in candidates)
            {
                if (candidate != root.transform &&
                    !IsInsideUiBranch(candidate, root.transform) &&
                    HasVisualContent(candidate))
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

        static bool IsInsideUiBranch(Transform candidate, Transform root)
        {
            Transform branch = candidate;
            while (branch.parent != null && branch.parent != root)
                branch = branch.parent;

            if (branch.parent != root)
                return true;

            return branch.GetComponentInChildren<Canvas>(true) != null ||
                   branch.GetComponentInChildren<EventSystem>(true) != null ||
                   branch.GetComponentInChildren<Graphic>(true) != null;
        }

        static int RemoveMainCameraCameras(GameObject root)
        {
            Camera[] cameras = root.GetComponentsInChildren<Camera>(true);
            var cameraObjects = new HashSet<GameObject>();
            int removedCount = 0;

            foreach (Camera camera in cameras)
            {
                if (camera != null && camera.CompareTag("MainCamera"))
                {
                    cameraObjects.Add(camera.gameObject);
                    removedCount++;
                }
            }

            foreach (GameObject cameraObject in cameraObjects)
                UnityEngine.Object.DestroyImmediate(cameraObject);

            return removedCount;
        }

        static int StripUnwantedComponents(GameObject root)
        {
            Component[] allComponents = root.GetComponentsInChildren<Component>(true);
            int strippedCount = 0;

            foreach (Component component in allComponents)
            {
                if (component == null || component is Transform)
                    continue;

                Type type = component.GetType();
                string typeName = type.Name;
                string typeNamespace = type.Namespace ?? string.Empty;
                bool unwanted =
                    typeNamespace.IndexOf("Mirror", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    ContainsAny(typeName, "NetworkIdentity", "NetworkBehaviour", "NetworkAnimator", "NetworkTransform",
                        "PlayerMultiPlayer", "ControlOfCommunicationUsers", "DetectedListSpeakers") ||
                    typeNamespace.IndexOf("Invector", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    ContainsAny(typeName, "vThirdPersonController", "vThirdPersonInput", "vThirdPersonMotor",
                        "G7SimpleCylinderCharacterController", "G7PlayerLocomotionAnimator",
                        "RealtimePlayerMovementSender", "MetaverseNetworkIdentity", "MetaAvatarApplier",
                        "MetaAvatarNetSync", "AvatarSelectManager");

                if (!unwanted)
                    continue;

                UnityEngine.Object.DestroyImmediate(component);
                strippedCount++;
            }

            return strippedCount;
        }

        static bool ContainsAny(string value, params string[] fragments)
        {
            foreach (string fragment in fragments)
            {
                if (value.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        static void AddNetworkAStack(GameObject root)
        {
            AddIfMissing<MetaverseNetworkIdentity>(root);

            CharacterController characterController = AddIfMissing<CharacterController>(root);
            characterController.height = 2f;
            characterController.radius = 0.5f;

            AddIfMissing<G7SimpleCylinderCharacterController>(root);
            AddIfMissing<G7PlayerLocomotionAnimator>(root);
            RealtimePlayerMovementSender movementSender = AddIfMissing<RealtimePlayerMovementSender>(root);
            AddIfMissing<MetaAvatarApplier>(root);
            MetaAvatarNetSync netSync = AddIfMissing<MetaAvatarNetSync>(root);
            netSync.MovementSender = movementSender;
        }

        static T AddIfMissing<T>(GameObject gameObject) where T : Component
        {
            T existing = gameObject.GetComponent<T>();
            return existing != null ? existing : gameObject.AddComponent<T>();
        }

        static bool VerifyPlayerPrefab(string path)
        {
            GameObject root = null;
            try
            {
                root = PrefabUtility.LoadPrefabContents(path);
                if (!ValidateRoot(root, path) || root.transform.childCount == 0)
                {
                    Debug.LogError($"[MetaSkinAvatarNetPrep] Verification failed: invalid root/children in {path}");
                    return false;
                }

                if (root.name != "SkinAvatar_Net_Player" ||
                    root.GetComponent<MetaverseNetworkIdentity>() == null ||
                    root.GetComponent<CharacterController>() == null ||
                    root.GetComponent<G7SimpleCylinderCharacterController>() == null ||
                    root.GetComponent<G7PlayerLocomotionAnimator>() == null ||
                    root.GetComponent<RealtimePlayerMovementSender>() == null ||
                    root.GetComponent<MetaAvatarApplier>() == null ||
                    root.GetComponent<MetaAvatarNetSync>() == null)
                {
                    Debug.LogError("[MetaSkinAvatarNetPrep] Verification failed: root name or required Network_A player components are incorrect.");
                    return false;
                }

                if (HasNetworkAComponentsOnChildren(root))
                {
                    Debug.LogError("[MetaSkinAvatarNetPrep] Verification failed: Network_A player components are present below the root.");
                    return false;
                }

                if (HasMirrorNetworkComponents(root))
                {
                    Debug.LogError("[MetaSkinAvatarNetPrep] Verification failed: Mirror NetworkIdentity/NetworkBehaviour remains under the player root.");
                    return false;
                }

                foreach (Camera camera in root.GetComponentsInChildren<Camera>(true))
                {
                    if (camera.CompareTag("MainCamera"))
                    {
                        Debug.LogError("[MetaSkinAvatarNetPrep] Verification failed: a MainCamera-tagged camera remains.");
                        return false;
                    }
                }

                MetaAvatarApplier applier = root.GetComponent<MetaAvatarApplier>();
                MetaAvatarNetSync netSync = root.GetComponent<MetaAvatarNetSync>();
                if (applier.VisualRoot == null || applier.VisualRoot == root.transform ||
                    !applier.VisualRoot.IsChildOf(root.transform) ||
                    netSync.MovementSender != root.GetComponent<RealtimePlayerMovementSender>())
                {
                    Debug.LogError("[MetaSkinAvatarNetPrep] Verification failed: avatar visual or movement sender refs are not wired to the root.");
                    return false;
                }

                return true;
            }
            finally
            {
                if (root != null)
                    PrefabUtility.UnloadPrefabContents(root);
            }
        }

        static bool HasNetworkAComponents(GameObject root)
        {
            return root.GetComponentInChildren<MetaverseNetworkIdentity>(true) != null ||
                   root.GetComponentInChildren<G7SimpleCylinderCharacterController>(true) != null ||
                   root.GetComponentInChildren<G7PlayerLocomotionAnimator>(true) != null ||
                   root.GetComponentInChildren<RealtimePlayerMovementSender>(true) != null ||
                   root.GetComponentInChildren<MetaAvatarApplier>(true) != null ||
                   root.GetComponentInChildren<MetaAvatarNetSync>(true) != null;
        }

        static bool HasNetworkAComponentsOnChildren(GameObject root)
        {
            return HasChildComponent<MetaverseNetworkIdentity>(root) ||
                   HasChildComponent<G7SimpleCylinderCharacterController>(root) ||
                   HasChildComponent<G7PlayerLocomotionAnimator>(root) ||
                   HasChildComponent<RealtimePlayerMovementSender>(root) ||
                   HasChildComponent<MetaAvatarApplier>(root) ||
                   HasChildComponent<MetaAvatarNetSync>(root);
        }

        static bool HasChildComponent<T>(GameObject root) where T : Component
        {
            foreach (T component in root.GetComponentsInChildren<T>(true))
            {
                if (component.gameObject != root)
                    return true;
            }
            return false;
        }

        static bool HasMirrorNetworkComponents(GameObject root)
        {
            foreach (Component component in root.GetComponentsInChildren<Component>(true))
            {
                if (component == null)
                    continue;

                Type type = component.GetType();
                string typeNamespace = type.Namespace ?? string.Empty;
                if (typeNamespace.IndexOf("Mirror", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    ContainsAny(type.Name, "NetworkIdentity", "NetworkBehaviour"))
                    return true;
            }
            return false;
        }

        static string GetPath(Transform target, GameObject root)
        {
            var parts = new Stack<string>();
            Transform current = target;
            while (current != null)
            {
                parts.Push(current.name);
                if (current == root.transform)
                    break;
                current = current.parent;
            }
            return string.Join("/", parts.ToArray());
        }
    }
}
