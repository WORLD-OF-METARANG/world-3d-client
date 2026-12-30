using System;
using UnityEngine;

namespace Network_A.Avatar
{
    /// <summary>
    /// Isolated "SkinAvatar" entry point for the dedicated SkinAvatar selector
    /// (category/type id "skin_avatar_1").
    ///
    /// Mirrors the verified <see cref="MetaAvatarSelectorLauncher"/> architecture (Issue #23):
    /// the <see cref="SkinAvatarSelectorUI"/> is pre-placed in the scene (root GameObject
    /// "Skin Avatar Selector UI") with its panel prefab and config wired in the Inspector.
    /// The launcher does NOT create the UI at runtime — it only finds the existing instance
    /// (serialized reference → live singleton → scene search incl. inactive), fills unset
    /// wiring via the public Set* surfaces, and opens it. A missing instance is a scene-setup
    /// error, logged clearly; the open aborts.
    /// </summary>
    [DisallowMultipleComponent]
    public class SkinAvatarSelectorLauncher : MonoBehaviour
    {
        // Path produced by SkinAvatarSelectorMobileBuilder; used by the editor fallback only.
        public const string PanelPrefabPath = "Assets/Prefab/UI/SkinAvatar/SkinAvatarSelector_Mobile.prefab";
        public const string BuilderMenuPath = "Tools/Meta/SkinAvatar/Build SkinAvatar Selector Prefab";

        [Header("Wiring")]
        [Tooltip("SkinAvatar configuration. Optional: the scene SkinAvatarSelectorUI carries its own config; this only fills an unset one.")]
        [SerializeField] SkinAvatarConfig config;

        [Tooltip("SkinAvatar panel prefab. Optional: the scene SkinAvatarSelectorUI carries its own prefab; this only fills an unset one. The editor fallback loads it from " + PanelPrefabPath + ".")]
        [SerializeField] GameObject panelPrefab;

        [Tooltip("Scene-placed SkinAvatarSelectorUI. Wired in the scene to the 'Skin Avatar Selector UI' GameObject. EnsureSelector falls back to the live singleton / scene search when unset.")]
        [SerializeField] SkinAvatarSelectorUI selector;

        static bool resolvingPrefabOnce;

        /// <summary>
        /// Bound from the scene: Button.onClick → SkinAvatarSelectorLauncher.OpenSelector.
        ///
        /// Order of operations (verified against the actual SkinAvatarSelectorUI source):
        ///   1. EnsureSelector() finds the EXISTING scene instance (serialized reference, then
        ///      the live static singleton, then FindFirstObjectByType incl. inactive) and fills
        ///      unset wiring on it via the public Set* surfaces. Runtime creation is disabled.
        ///   2. The catalog lives INSIDE SkinAvatarSelectorUI (SkinAvatarCatalogService over
        ///      the verified /v1/avatars paginator); a missing catalog is a supported, reported
        ///      state — RefreshAsync shows the designed error state, the button never dies silently.
        ///   3. OpenSelector → ShowAsync manages its own cancellation internally, activates the
        ///      panel and refreshes the catalog; the launcher adds no lifecycle handling of its own.
        /// </summary>
        public void OpenSelector()
        {
            SkinAvatarSelectorUI ui = EnsureSelector();
            if (ui == null) return; // EnsureSelector logged a clear, actionable error.

            // Fire-and-forget: called from Button.onClick (void), cannot await.
#pragma warning disable CS4014
            ui.ShowAsync();
#pragma warning restore CS4014
        }

        /// <summary>
        /// Finds the EXISTING SkinAvatarSelectorUI — the instance pre-placed in the scene.
        /// Resolution order: the serialized scene reference (Inspector wiring is authoritative),
        /// then the live static singleton (its Awake already ran), then FindFirstObjectByType
        /// incl. inactive as a last fallback. Unset wiring is filled on EVERY path; existing
        /// values are never overwritten with null. No hidden runtime creation.
        /// </summary>
        SkinAvatarSelectorUI EnsureSelector()
        {
            if (selector == null) selector = SkinAvatarSelectorUI.Instance;
            if (selector == null) selector = FindFirstObjectByType<SkinAvatarSelectorUI>(FindObjectsInactive.Include);
            if (selector == null)
            {
                Debug.LogError("[SkinAvatarSelectorLauncher] No SkinAvatarSelectorUI found in the scene. " +
                               "Add a root GameObject with the SkinAvatarSelectorUI component ('Skin Avatar Selector UI') and wire its " +
                               "Panel Prefab + Config in the Inspector. Runtime creation is disabled.");
                return null;
            }

            if (config != null) selector.SetConfig(config);
            selector.SetPanelPrefab(ResolvePrefab());
            return selector;
        }

        GameObject ResolvePrefab()
        {
            if (panelPrefab != null) return panelPrefab;

#if UNITY_EDITOR
            GameObject prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(PanelPrefabPath);
            if (prefab == null && !Application.isPlaying && !resolvingPrefabOnce)
            {
                // First run without a generated asset: build it once so the launcher works
                // out of the box. Safe since SkinAvatarSelectorMobileBuilder creates the prefab
                // only when missing, never overwrites or deletes an existing one, never touches
                // any Scene, and never runs scene wiring automatically.
                resolvingPrefabOnce = true;
                Debug.Log("[SkinAvatarSelectorLauncher] SkinAvatar panel prefab missing; running '" + BuilderMenuPath + "' once.");
                try { UnityEditor.EditorApplication.ExecuteMenuItem(BuilderMenuPath); }
                finally { resolvingPrefabOnce = false; }
                prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(PanelPrefabPath);
            }
            if (prefab != null) return prefab;
#endif
            return null;
        }
    }
}
