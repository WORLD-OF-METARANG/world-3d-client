using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace Network_A.Avatar.Editor
{
    //* Points G7ThreeDModeController localPlayerPrefab / remotePlayerPrefab at SkinAvatar_Net.prefab
    //* so spawn uses SkinAvatar instead of the cylinder Player. Menu: Tools ▸ Meta ▸ Avatar ▸ Wire Spawn to SkinAvatar_Net.
    public static class MetaSkinAvatarNetSpawnWiring
    {
        const string SkinAvatarNetPath = "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net.prefab";

        [MenuItem("Tools/Meta/Avatar/Wire Spawn to SkinAvatar_Net", false, 23)]
        public static void Wire()
        {
            var skinPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SkinAvatarNetPath);
            if (skinPrefab == null)
            {
                Debug.LogError("[MetaSkinAvatarNetSpawnWiring] SkinAvatar_Net.prefab not found at " + SkinAvatarNetPath);
                return;
            }

            int wired = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Scene"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                var controllers = scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<G7ThreeDModeController>(true)).ToArray();
                foreach (var c in controllers)
                {
                    var so = new SerializedObject(c);
                    var localProp = so.FindProperty("localPlayerPrefab");
                    var remoteProp = so.FindProperty("remotePlayerPrefab");
                    bool changed = false;
                    if (localProp != null && localProp.objectReferenceValue != skinPrefab)
                    {
                        localProp.objectReferenceValue = skinPrefab; changed = true;
                    }
                    if (remoteProp != null && remoteProp.objectReferenceValue != skinPrefab)
                    {
                        remoteProp.objectReferenceValue = skinPrefab; changed = true;
                    }
                    if (changed)
                    {
                        so.ApplyModifiedPropertiesWithoutUndo();
                        wired++;
                        Debug.Log("[MetaSkinAvatarNetSpawnWiring] Wired " + c.gameObject.name + " in " + path);
                    }
                }
                EditorSceneManager.CloseScene(scene, true);
            }

            Debug.Log("[MetaSkinAvatarNetSpawnWiring] Wired " + wired + " G7ThreeDModeController(s) to SkinAvatar_Net.prefab");
        }
    }
}
