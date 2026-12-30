using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Network_A.Avatar
{
    ///* Configuration ScriptableObject for the Meta3D avatar API (https://dev-world-3d.metarang.com/model3d-api/).
    ///*
    ///* Verified live contract (2026-11):
    ///*   Base URL:              https://dev-world-3d.metarang.com/model3d-api/   (api.model3d.ir only serves Swagger UI)
    ///*   GET /v1/avatars           paginated avatar products (page, limit<=100, category=slug)
    ///*   GET /v1/avatars/{id}      avatar detail (attributes, tags, files)
    ///*   GET /v1/avatars/{id}/download  binary ZIP archive
    ///*   GET /v1/categories        avatar categories (woman, boy, man, girl, avatar, ...)
    ///*
    ///* Expected asset location (auto-created):
    ///*   Assets/Scripts/Network_A/Avatar/Resources/Model3dAvatarConfig.asset
    ///* (inside a Resources folder so it resolves both in the editor and in player builds)
    [CreateAssetMenu(fileName = "Model3dAvatarConfig", menuName = "Network_A/Avatar/Model3dAvatarConfig", order = 100)]
    public class Model3dAvatarConfig : ScriptableObject
    {
        ///* Verified production base URL for the real Meta3D API.
        public const string DefaultBaseUrl = "https://dev-world-3d.metarang.com/model3d-api/";

        [Header("API")]
        [Tooltip("Meta3D API base URL. The verified production value is https://dev-world-3d.metarang.com/model3d-api/")]
        public string baseUrl = DefaultBaseUrl;

        // The avatar list category is configured per scene on Meta3dAvatarCatalog.CategorySlug
        // (Inspector before Play). It is intentionally NOT stored here: that one serialized
        // field is the single source of truth for avatar catalog requests.

        [Header("Catalog")]
        [Tooltip("Products requested per /v1/avatars page (API accepts up to 100).")]
        [Range(1, 100)]
        public int catalogPageSize = 100;

        [Tooltip("Maximum number of /v1/avatars pages fetched when aggregating the full catalog (safety cap).")]
        [Range(1, 20)]
        public int catalogMaxPages = 5;

        [Tooltip("Thumbnail download timeout in seconds (card images).")]
        public int thumbnailTimeoutSeconds = 20;

        [Header("Cache")]
        [Tooltip("Subfolder name under Application.persistentDataPath")]
        public string cacheFolderName = "AvatarCache";

        [Header("Timeouts")]
        [Tooltip("HTTP request timeout in seconds")]
        public int requestTimeoutSeconds = 30;

        [Tooltip("Download inactivity timeout in seconds (total silence budget). The downloader reconnects and resumes from the partial file after 30 s without data.")]
        public int downloadTimeoutSeconds = 300;

        ///* Resolves the config from the standard asset location.
        ///* 1) Resources.Load (works in editor + builds; asset ships inside a Resources folder)
        ///* 2) Editor-only AssetDatabase lookup at the canonical path
        ///* 3) Transient in-memory instance with verified defaults (never null; logged warning)
        public static Model3dAvatarConfig Resolve()
        {
            Model3dAvatarConfig loaded = Resources.Load<Model3dAvatarConfig>("Model3dAvatarConfig");
            if (loaded != null) return loaded;

#if UNITY_EDITOR
            loaded = UnityEditor.AssetDatabase.LoadAssetAtPath<Model3dAvatarConfig>(
                "Assets/Scripts/Network_A/Avatar/Resources/Model3dAvatarConfig.asset");
            if (loaded != null) return loaded;
#endif

            Model3dAvatarConfig fallback = ScriptableObject.CreateInstance<Model3dAvatarConfig>();
            fallback.name = "Model3dAvatarConfig (runtime default)";
            Debug.LogWarning(
                "[AvatarIssue23] Model3dAvatarConfig asset not found at Assets/Scripts/Network_A/Avatar/Resources/. " +
                "Using built-in defaults (baseUrl=" + DefaultBaseUrl + "). " +
                "Run Tools/Meta/Avatar/Ensure Model3dAvatarConfig Asset to create it.");
            return fallback;
        }
    }
}
