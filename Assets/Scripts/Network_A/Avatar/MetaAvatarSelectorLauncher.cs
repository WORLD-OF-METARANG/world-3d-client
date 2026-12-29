using System;
using UnityEngine;
using UnityEngine.UI;

namespace Network_A.Avatar
{
    /// <summary>
    /// Isolated "Choose Avatar" entry point for the mobile avatar selector.
    /// Included in the Grpc "Avatar Selector" scene next to the existing platform UI.
    ///
    /// Issue #23 architecture: <see cref="MetaAvatarSelectorUI"/> is pre-placed in the scene
    /// (root GameObject "Meta Avatar Selector UI") with its Mobile Selector Prefab and Catalog
    /// Provider wired in the Inspector. The launcher no longer builds the UI at runtime — it
    /// only finds the existing instance (serialized reference → live singleton → scene search)
    /// and shows it with ShowAsync(). If no instance exists, a clear, recognizable error is
    /// logged and the open aborts; no hidden instance is ever created.
    /// </summary>
    [DisallowMultipleComponent]
    public class MetaAvatarSelectorLauncher : MonoBehaviour
    {
        // Path produced by MetaAvatarSelectorMobileBuilder; used only by the editor fallback below.
        public const string MobilePrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab";
        public const string DesktopPrefabPath = "Assets/Prefab/UI/Avatar/AvatarSelector_Desktop.prefab";
        public const string BuilderMenuPath = "Tools/Meta/Avatar/Build Mobile Avatar Selector Prefab";

        [Header("Wiring")]
        [Tooltip("Component implementing IMeta3dAvatarCatalog. Optional: the scene MetaAvatarSelectorUI carries its own catalogProvider; this only fills an unset one and keeps the editor-only preview catalog fallback working.")]
        [SerializeField] MonoBehaviour catalogProvider;

        [Tooltip("Desktop selector prefab (Desktop textures baked in). Loaded on desktop/Editor platforms. Optional: the scene MetaAvatarSelectorUI carries its own prefab; this only fills an unset one.")]
        [SerializeField] GameObject desktopSelectorPrefab;

        [Tooltip("Mobile selector prefab (Mobile textures baked in). Loaded on Android/iPhone/mobile platforms. Optional: the scene MetaAvatarSelectorUI carries its own prefab; this only fills an unset one. The editor fallback loads it from " + MobilePrefabPath + ".")]
        [SerializeField] GameObject mobileSelectorPrefab;

        [Tooltip("Scene-placed MetaAvatarSelectorUI. Wired in the scene to the 'Meta Avatar Selector UI' GameObject (Issue #23). EnsureSelector falls back to the live singleton / scene search when unset.")]
        [SerializeField] MetaAvatarSelectorUI selector;

        [SerializeField] bool openOnSceneStart = true;
        [Tooltip("Legacy manual-open button. When the selector auto-opens this button is hidden permanently so the scene shows only the carousel.")]
        [SerializeField] Button openSelectorButton;
        [Tooltip("When disabled (default), closing the selector does not bring the legacy manual-open button back. The production scene auto-opens the carousel.")]
        [SerializeField] bool showOpenButtonWhenClosed = false;

        static bool resolvingPrefabOnce;
        MetaAvatarSelectorUI visibilitySource;

        void Start()
        {
            MetaAvatarSelectorUI ui = EnsureSelector();
            if (ui == null) return;

            visibilitySource = ui;
            visibilitySource.VisibilityChanged += OnSelectorVisibilityChanged;

            if (openOnSceneStart)
                HideLegacyOpenEntryPoints();

            OnSelectorVisibilityChanged(ui.IsVisible);

            if (openOnSceneStart)
                OpenSelector();
        }

        void OnDestroy()
        {
            if (visibilitySource != null)
                visibilitySource.VisibilityChanged -= OnSelectorVisibilityChanged;
        }

        void OnSelectorVisibilityChanged(bool isVisible)
        {
            if (openSelectorButton != null)
                openSelectorButton.gameObject.SetActive(!isVisible && (showOpenButtonWhenClosed || !openOnSceneStart));
        }

        /// <summary>
        /// The production scene auto-opens the carousel, so the legacy manual entry points
        /// ("Open Avatar Selector" and the "SkinAvatar Open Button" canvas whose "OpenButton"
        /// child is the actual button) must not sit behind or beside it. Hide them once at
        /// scene start instead of toggling them with the panel visibility.
        /// </summary>
        void HideLegacyOpenEntryPoints()
        {
            HideSceneObject("Open Avatar Selector");
            HideSceneObject("SkinAvatar Open Button");
        }

        static void HideSceneObject(string objectName)
        {
            var activeScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            foreach (Transform candidate in FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (candidate != null && string.Equals(candidate.name, objectName, StringComparison.Ordinal) &&
                    candidate.gameObject.scene == activeScene)
                    candidate.gameObject.SetActive(false);
            }
        }

        //* Bound from the scene: Button.onClick -> MetaAvatarSelectorLauncher.OpenSelector
        //*
        //* Order of operations — verified against the actual MetaAvatarSelectorUI source:
        //*   1. EnsureSelector() finds the EXISTING scene instance (serialized reference, then the
        //*      live static singleton, then FindFirstObjectByType incl. inactive) and fills unset
        //*      wiring on it via Configure(). Runtime creation was REMOVED (Issue #23): a missing
        //*      instance is a scene-setup error, logged clearly, and the open aborts.
        //*   2. Validate the catalog provider before showing. A MISSING provider is a supported
        //*      state: MetaAvatarSelectorUI.RefreshAsync has an explicit branch ("Avatar catalog
        //*      is not configured. The local Skin remains available.") and the local Skin stays
        //*      selectable, so the launcher warns and continues. A provider that does not
        //*      implement IMeta3dAvatarCatalog is a wiring error and is logged as an error, but
        //*      the selector still opens with that designed local-Skin fallback instead of
        //*      making the button silently dead.
        //*   3. ShowAsync manages its own cancellation internally (activeCts is cancelled in
        //*      RefreshAsync/Hide/OnDestroy; every new ShowAsync cancels the previous refresh)
        //*      and activates the existing mobile panel; the launcher adds no lifecycle handling
        //*      of its own.
        public void OpenSelector()
        {
            MetaAvatarSelectorUI ui = EnsureSelector();
            if (ui == null) return; // EnsureSelector logged a clear, actionable error.

            MonoBehaviour provider = ResolveCatalogProvider();
            IMeta3dAvatarCatalog catalog = provider as IMeta3dAvatarCatalog;
            if (provider != null && catalog == null)
                Debug.LogError("[MetaAvatarSelectorLauncher] catalogProvider '" + provider.name + "' does not implement IMeta3dAvatarCatalog. The selector will open with the local Skin only.");
            else if (provider == null && !ui.HasCatalog)
                Debug.LogWarning("[MetaAvatarSelectorLauncher] No catalog provider found. The selector will open with the local Skin only.");

            // Fire-and-forget: called from Button.onClick (void), cannot await. Passing the resolved
            // catalog keeps launchers wired to a provider working; when it is null the scene UI
            // uses its own Inspector-wired catalogProvider. ShowAsync manages its own
            // CancellationToken and shows the existing panel; nothing is created here.
#pragma warning disable CS4014
            ui.ShowAsync(catalog, closeOnConfirm: true);
#pragma warning restore CS4014
        }

        //* Finds the EXISTING MetaAvatarSelectorUI — the instance pre-placed in the scene (Issue #23).
        //* Resolution order: the serialized scene reference (its Inspector wiring is authoritative),
        //* then the live static singleton (its Awake already ran, so it is the instance that owns
        //* Instance/DontDestroyOnLoad state), then FindFirstObjectByType incl. inactive as a last
        //* fallback for hosts that lost their static reference. Configure() runs on EVERY path
        //* because it only fills unset fields and never overwrites existing values with null.
        //* The former AddComponent fallback was removed: if no instance exists this logs a
        //* distinctive error and returns null — no hidden runtime creation.
        MetaAvatarSelectorUI EnsureSelector()
        {
            if (selector == null) selector = MetaAvatarSelectorUI.Instance;
            if (selector == null) selector = FindFirstObjectByType<MetaAvatarSelectorUI>(FindObjectsInactive.Include);
            if (selector == null)
            {
                Debug.LogError("[MetaAvatarSelectorLauncher] No MetaAvatarSelectorUI found in the scene. " +
                               "Add a root GameObject with the MetaAvatarSelectorUI component ('Meta Avatar Selector UI') and wire its " +
                               "Mobile Selector Prefab + Catalog Provider in the Inspector. Runtime creation is disabled (Issue #23).");
                return null;
            }

            selector.Configure(ResolvePrefab(), ResolveCatalogProvider());
            return selector;
        }

        MetaAvatarSelectorUI GetSelector() => selector;

        GameObject ResolvePrefab()
        {
            GameObject wiredPrefab = AvatarSelectTextureTheme.SelectSelectorPrefab(desktopSelectorPrefab, mobileSelectorPrefab);
            if (wiredPrefab != null) return wiredPrefab;

#if UNITY_EDITOR
            bool mobile = AvatarSelectTextureTheme.IsMobileTextureSet;
            string platformPath = AvatarSelectTextureTheme.SelectorPrefabPath(mobile);
            GameObject prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(platformPath);
            if (prefab == null && mobile && !Application.isPlaying && !resolvingPrefabOnce)
            {
                // First run without a generated asset: build it once so the launcher works out of the box.
                // Safe since MetaAvatarSelectorMobileBuilder now creates the prefab only when it is
                // missing, never overwrites or deletes an existing one, never touches any Scene, and
                // never runs the launcher wiring automatically.
                resolvingPrefabOnce = true;
                Debug.Log("[MetaAvatarSelectorLauncher] Mobile prefab asset missing; running '" + BuilderMenuPath + "' once.");
                try { UnityEditor.EditorApplication.ExecuteMenuItem(BuilderMenuPath); }
                finally { resolvingPrefabOnce = false; }
                prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(platformPath);
            }
            if (prefab != null) return prefab;
#endif
            return null;
        }

        MonoBehaviour ResolveCatalogProvider()
        {
#if UNITY_EDITOR
            if (catalogProvider == null)
            {
                // The preview scene wires the provider in the scene file; the fallback only helps
                // when the object exists without wiring. The preview type is editor-only.
                var preview = FindFirstObjectByType<MetaAvatarSelectorPreviewCatalog>(FindObjectsInactive.Include);
                if (preview != null) catalogProvider = preview;
            }
#endif
            return catalogProvider;
        }
    }
}
