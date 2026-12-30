using System.IO;
using UnityEditor;
using UnityEngine;

namespace Network_A.Avatar.Editor
{
    ///* Ensures the canonical Model3dAvatarConfig asset exists at
    ///* Assets/Scripts/Network_A/Avatar/Resources/Model3dAvatarConfig.asset
    ///* (inside a Resources folder so it resolves in the editor AND in player builds).
    ///*
    ///* Menu: Tools/Meta/Avatar/Ensure Model3dAvatarConfig Asset
    ///* Batch mode: Unity -batchmode -executeMethod Network_A.Avatar.Editor.Meta3dAvatarConfigAsset.EnsureAssetMenu
    public static class Meta3dAvatarConfigAsset
    {
        public const string AssetPath = "Assets/Scripts/Network_A/Avatar/Resources/Model3dAvatarConfig.asset";
        public const string ResourceKey = "Model3dAvatarConfig";

        [MenuItem("Tools/Meta/Avatar/Ensure Model3dAvatarConfig Asset", false, 20)]
        public static void EnsureAssetMenu()
        {
            bool created = EnsureAsset();
            Debug.Log("[Meta3dAvatarConfigAsset] " + (created
                ? "Created config asset at " + AssetPath
                : "Config asset already present at " + AssetPath));
        }

        ///* Creates the asset with verified production defaults if missing.
        ///* Returns true when the asset was created, false when it already existed.
        public static bool EnsureAsset()
        {
            if (AssetDatabase.LoadAssetAtPath<Model3dAvatarConfig>(AssetPath) != null)
                return false;

            string dir = Path.GetDirectoryName(AssetPath).Replace('\\', '/'); // .../Assets/Scripts/Network_A/Avatar/Resources
            EnsureFolderChain(dir);

            var config = ScriptableObject.CreateInstance<Model3dAvatarConfig>();
            config.baseUrl = Model3dAvatarConfig.DefaultBaseUrl;
            config.catalogPageSize = 100;
            config.catalogMaxPages = 5;
            config.cacheFolderName = "AvatarCache";
            config.requestTimeoutSeconds = 30;
            config.downloadTimeoutSeconds = 300;
            config.thumbnailTimeoutSeconds = 20;

            AssetDatabase.CreateAsset(config, AssetPath);
            AssetDatabase.SaveAssets();
            return true;
        }

        static void EnsureFolderChain(string assetPath)
        {
            string[] segments = assetPath.Split('/');
            string current = segments[0]; // "Assets"
            for (int i = 1; i < segments.Length; i++)
            {
                string next = current + "/" + segments[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, segments[i]);
                current = next;
            }
        }
    }
}
