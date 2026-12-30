using System;
using UnityEngine;

namespace Network_A.Avatar
{
    ///* Dedicated configuration for the SkinAvatar feature (category/type id "skin_avatar_1").
    ///*
    ///* Backend reality verified live (2026-11-15):
    ///*   - "skin_avatar_1" is NOT a backend entity: GET /v1/avatars/skin_avatar_1 returns HTTP 500,
    ///*     GET /v1/avatars?category=skin_avatar_1 returns an empty result (total: 0), and no category
    ///*     with that slug exists on any /v1/categories page.
    ///*   - It is the project's LOCAL SkinAvatar identifier (MetaAvatarApplier.DefaultAvatarId,
    ///*     RealtimePlayerMovementSender.avatarId default, legacy skin codes of AvatarSelectManager).
    ///*   - SkinAvatar products therefore come from the verified /v1/avatars catalog (standalone
    ///*     character models, ZIP = binary FBX + textures), NOT from a backend "skin" type.
    ///*
    ///* This config only carries the SkinAvatar-specific knobs (type id, dedicated cache folder,
    ///* page size, timeouts). The base URL default reuses the verified Model3dAvatarConfig value.
    ///*
    ///* Expected asset location (auto-created by Tools ▸ Meta ▸ SkinAvatar ▸ Ensure SkinAvatarConfig Asset):
    ///*   Assets/Scripts/Network_A/Avatar/Resources/SkinAvatarConfig.asset
    [CreateAssetMenu(fileName = "SkinAvatarConfig", menuName = "Network_A/Avatar/SkinAvatarConfig", order = 101)]
    public class SkinAvatarConfig : ScriptableObject
    {
        ///* The SkinAvatar feature's category/type id (local legacy identifier, preserved as-is).
        public const string DefaultTypeId = "skin_avatar_1";

        ///* Dedicated cache folder so SkinAvatar assets never share files with the standard AvatarCache.
        public const string DefaultCacheFolder = "SkinAvatarCache";

        [Header("API")]
        [Tooltip("Meta3D API base URL. Verified production value is https://dev-world-3d.metarang.com/model3d-api/")]
        public string baseUrl = Model3dAvatarConfig.DefaultBaseUrl;

        [Header("SkinAvatar identity")]
        [Tooltip("SkinAvatar category/type id. Verified reality: 'skin_avatar_1' is the project's local " +
                 "legacy skin identifier, not a backend category or product id.")]
        public string typeId = DefaultTypeId;

        [Tooltip("Optional /v1/avatars category slug filter for SkinAvatar products. " +
                 "Empty (default) = all avatar products, which is the verified SkinAvatar product set. " +
                 "'skin_avatar_1' is NOT a valid backend category (verified: total 0).")]
        public string categorySlug = "";

        [Header("Catalog")]
        [Tooltip("Products requested per /v1/avatars page (API accepts up to 100).")]
        [Range(1, 100)]
        public int catalogPageSize = 100;

        [Tooltip("Maximum number of /v1/avatars pages fetched when aggregating the SkinAvatar catalog (safety cap).")]
        [Range(1, 20)]
        public int catalogMaxPages = 5;

        [Tooltip("Thumbnail download timeout in seconds (card preview images only).")]
        public int thumbnailTimeoutSeconds = 20;

        [Header("Cache")]
        [Tooltip("Dedicated cache subfolder under Application.persistentDataPath.")]
        public string cacheFolderName = DefaultCacheFolder;

        [Header("Timeouts")]
        [Tooltip("HTTP request timeout in seconds (list/detail).")]
        public int requestTimeoutSeconds = 30;

        [Tooltip("Model download inactivity timeout in seconds (selected product only; total silence budget across automatic resumes).")]
        public int downloadTimeoutSeconds = 300;

        [Header("Behavior")]
        [Tooltip("If true, SkinAvatar selection may apply locally without MetaAvatarNetSync on the player.")]
        public bool allowLocalOnlyApply = false;

        ///* Normalized type id: never empty (falls back to the verified default).
        public string TypeId
        {
            get { return string.IsNullOrWhiteSpace(typeId) ? DefaultTypeId : typeId.Trim(); }
        }

        ///* Normalized cache folder: falls back to the SkinAvatar-specific default when empty/unsafe.
        public string CacheFolderName
        {
            get
            {
                string folder = string.IsNullOrWhiteSpace(cacheFolderName) ? DefaultCacheFolder : cacheFolderName.Trim();
                if (folder.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                    folder.IndexOf('/', StringComparison.Ordinal) >= 0 ||
                    folder.IndexOf('\\', StringComparison.Ordinal) >= 0 ||
                    System.IO.Path.IsPathRooted(folder))
                {
                    return DefaultCacheFolder;
                }
                return folder;
            }
        }

        ///* Resolves the config from the standard asset location:
        ///* 1) Resources.Load (works in editor + builds)
        ///* 2) Editor-only AssetDatabase lookup at the canonical path
        ///* 3) Transient in-memory instance with verified defaults (never null; logs a warning)
        public static SkinAvatarConfig Resolve()
        {
            SkinAvatarConfig loaded = Resources.Load<SkinAvatarConfig>("SkinAvatarConfig");
            if (loaded != null) return loaded;

#if UNITY_EDITOR
            loaded = UnityEditor.AssetDatabase.LoadAssetAtPath<SkinAvatarConfig>(
                "Assets/Scripts/Network_A/Avatar/Resources/SkinAvatarConfig.asset");
            if (loaded != null) return loaded;
#endif

            SkinAvatarConfig fallback = ScriptableObject.CreateInstance<SkinAvatarConfig>();
            fallback.name = "SkinAvatarConfig (runtime default)";
            Debug.LogWarning(
                "[SkinAvatar] SkinAvatarConfig asset not found at Assets/Scripts/Network_A/Avatar/Resources/. " +
                "Using built-in defaults (baseUrl=" + Model3dAvatarConfig.DefaultBaseUrl + ", typeId=" + DefaultTypeId + "). " +
                "Run Tools/Meta/SkinAvatar/Ensure SkinAvatarConfig Asset to create it.");
            return fallback;
        }
    }
}
