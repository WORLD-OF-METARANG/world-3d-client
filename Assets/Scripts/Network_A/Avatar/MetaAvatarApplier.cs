using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Network_A.Avatar
{
    /// <summary>
    /// Implemented by a component that exists only on the local player, or whose
    /// IsLocalPlayer property authoritatively reports locality. MetaAvatarApplier
    /// uses this to avoid persisting remote players' avatars.
    /// </summary>
    public interface ILocalPlayerMarker
    {
        bool IsLocalPlayer { get; }
    }

    // اعمال آواتار روی ریشه Visual پلیر (لوکال یا ریموت) بدون اشکال شدن CharacterController / دوربین / حرکت.
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Transform))]
    public class MetaAvatarApplier : MonoBehaviour
    {
        const string LastAvatarIdKey = "Meta3d_LastAvatarId";
        const string LastAvatarVersionKey = "Meta3d_LastAvatarVersion";
        const string DefaultAvatarId = "skin_avatar_1";

        [Serializable]
        public class AvatarVisualEntry
        {
            public string avatarId;
            public GameObject target;
            public bool instantiatePrefab = true;
        }

        [Header("Avatar Visuals")]
        [SerializeField] private AvatarVisualEntry[] entries = Array.Empty<AvatarVisualEntry>();
        [SerializeField] private string defaultAvatarId = DefaultAvatarId;
        [SerializeField] private Transform visualRoot;

        [Header("Persistence")]
        [Tooltip("Only the local player writes the selected avatar to PlayerPrefs. " +
                 "Remote players receive their avatar from the network and must not " +
                 "overwrite the local selection.")]
        [SerializeField] private bool persistLocalSelection = true;

        [Header("Local Player Detection")]
        [Tooltip("Optional: a component implementing ILocalPlayerMarker. " +
                 "If null, the applier falls back to inherited markers and then to the " +
                 "'Local_Player_*' name convention.")]
        [SerializeField] private MonoBehaviour localPlayerMarker;

        public Transform VisualRoot
        {
            get { return visualRoot; }
            set { visualRoot = value; }
        }

        readonly Dictionary<string, GameObject> liveById = new Dictionary<string, GameObject>();
        readonly HashSet<GameObject> createdPrefabInstances = new HashSet<GameObject>();
        readonly HashSet<GameObject> createdRuntimeInstances = new HashSet<GameObject>();
        readonly HashSet<GameObject> preexistingVisuals = new HashSet<GameObject>();

        // Issue #23: fixed network skin container (Visual/SkinAvatar) and the red
        // default fallback capsule. Both are infrastructure: they must never be
        // deactivated/destroyed by avatar swaps, and the fallback is only hidden
        // once a valid model is ready under the container.
        readonly HashSet<GameObject> skinAvatarContainerGameObjects = new HashSet<GameObject>();
        readonly HashSet<GameObject> fallbackVisuals = new HashSet<GameObject>();
        Transform skinAvatarContainer;

        // Bounded wait for the local player target to appear (scene transitions
        // can destroy the current target while an apply is in flight).
        static readonly TimeSpan PlayerRootWaitTimeout = TimeSpan.FromSeconds(30);

        string currentAvatarId;
        bool initialized;

        // Local persisted-avatar apply timing / early-kick state.
        bool persistedApplyKicked;
        long spawnMs = -1;
        long persistedApplyStartMs = -1;

        static long NowMs() => (long)(Time.realtimeSinceStartup * 1000.0);

        public string CurrentAvatarId => currentAvatarId;
        public event Action<string> OnAvatarApplied;

        // Public: MetaAvatarNetSync uses this to reject CommitSelectedProductId for remotes.
        public bool IsLocalPlayer
        {
            get
            {
                // Preferred: explicit marker — its verdict is authoritative.
                if (localPlayerMarker != null && localPlayerMarker is ILocalPlayerMarker explicitMarker)
                    return explicitMarker.IsLocalPlayer;

                // Inherited marker from a parent component.
                ILocalPlayerMarker inherited = GetComponentInParent<ILocalPlayerMarker>();
                if (inherited != null)
                    return inherited.IsLocalPlayer;

                // Last resort: naming convention.
                Transform t = transform;
                while (t != null)
                {
                    if (t.name.StartsWith("Local_Player_", StringComparison.Ordinal)) return true;
                    if (t.name == "Dedicated_Players_Root") return false;
                    t = t.parent;
                }
                return false;
            }
        }

        void Awake()
        {
            spawnMs = NowMs();

            if (visualRoot == null) visualRoot = transform.Find("Visual");
            if (visualRoot == null) visualRoot = transform;

            EnsureSkinAvatarHierarchy();
            DisableCameraHeadTrackingOn(gameObject);
            CapturePreexistingVisuals();
            ValidateEntries();
            EnsureDefaultEntry();
        }

        void OnEnable()
        {
            // Remote players never read the local PlayerPrefs or apply the local
            // persisted/default skin; their visual is driven only by the network.
            if (!IsLocalPlayer) return;
            if (initialized || persistedApplyKicked) return;
            if (!persistLocalSelection) return;

            string persisted = PlayerPrefs.GetString(LastAvatarIdKey, null);
            if (string.IsNullOrEmpty(persisted) || IsLocalSkinAvatarId(persisted)) return;

            KickPersistedRuntimeAvatarApply(persisted, GetPersistedAvatarVersion());
        }

        void KickPersistedRuntimeAvatarApply(string productId, string version)
        {
            if (persistedApplyKicked) return;
            persistedApplyKicked = true;
            persistedApplyStartMs = NowMs();
            Debug.Log("[MetaAvatarApplier] Persisted runtime avatar apply kick | spawn_ms=" + spawnMs +
                      " | apply_start_ms=" + persistedApplyStartMs + " | productId=" + productId);
            _ = ApplyPersistedRuntimeAvatarAsync(productId, version);
        }

        void Start()
        {
            if (initialized)
                return;

            // Remote players must never fall back to defaultAvatarId ("skin_avatar_1")
            // or local PlayerPrefs. They keep the fallback capsule visible until the
            // network delivers a non-empty avatarId for ApplyRemoteAvatarSelection.
            if (!IsLocalPlayer)
            {
                ShowRemoteWaitingVisual();
                return;
            }

            string initialId = defaultAvatarId;
            string initialVersion = null;
            bool usedPersisted = false;

            if (persistLocalSelection)
            {
                string persisted = PlayerPrefs.GetString(LastAvatarIdKey, null);
                if (!string.IsNullOrEmpty(persisted))
                {
                    initialId = persisted;
                    initialVersion = GetPersistedAvatarVersion();
                    usedPersisted = true;
                }
            }

            Debug.Log("[MetaAvatarApplier] Start | local=" + IsLocalPlayer + " | persistedAvatarId=" + initialId + " | persistedVersion=" + initialVersion);

            // A persisted RUNTIME avatar (Meta3D product id such as "1422") has no static
            // visual entry in the player prefab. Try the runtime pipeline FIRST (cache ->
            // import -> ApplyRuntimeAvatar) without waiting for unrelated UI/modules.
            if (usedPersisted && persistLocalSelection && IsLocalPlayer && !string.IsNullOrWhiteSpace(initialId))
            {
                if (IsLocalSkinAvatarId(initialId))
                {
                    // Static skin code -> resolve through the local visual entries below.
                }
                else
                {
                    KickPersistedRuntimeAvatarApply(initialId, initialVersion);
                    return;
                }
            }

            ApplyAvatar(initialId, savePersisted: false);
            initialized = true;
        }

        // Remote players have no network avatar when they spawn. Keep the protected
        // Fallback capsule visible and hide authored/local-skin visuals so the remote
        // never displays the local default skin ("skin_avatar_1") while waiting for
        // the server player_state avatarId.
        void ShowRemoteWaitingVisual()
        {
            DeactivateAllManagedVisuals();

            if (skinAvatarContainer != null && skinAvatarContainer.gameObject != null &&
                !skinAvatarContainer.gameObject.activeSelf)
            {
                skinAvatarContainer.gameObject.SetActive(true);
            }

            SetFallbackVisible(true);
            currentAvatarId = null;
            initialized = true;
            Debug.Log("[MetaAvatarApplier] Remote player waiting for network avatar | local=false | persistedAvatarId=<none> | fallback=visible");
        }

        /// <summary>
        /// Applies a persisted runtime avatar (Meta3D product id) through the full
        /// AvatarApplyService pipeline (cache-aware download -> archive extraction ->
        /// FBX/GLB import -> MetaAvatarApplier.ApplyRuntimeAvatar). Used when the local
        /// player spawns in a scene whose player prefab has no static visual entry for the
        /// persisted runtime avatar (for example the Lobby after a successful SkinAvatar
        /// selection committed through the preview host).
        /// </summary>
        async Task ApplyPersistedRuntimeAvatarAsync(string productId, string version)
        {
            GameObject playerRoot = null;
            long applyStartMs = persistedApplyStartMs > 0 ? persistedApplyStartMs : NowMs();
            if (persistedApplyStartMs <= 0) persistedApplyStartMs = applyStartMs;
            bool cacheHit = false;
            try
            {
                string cacheFolderName = SkinAvatarConfig.Resolve().CacheFolderName;
                cacheHit = IsPersistedAvatarCachedOnDisk(productId, cacheFolderName);

                // In-memory hit: the chosen product is already imported and live.
                if (liveById.TryGetValue(productId, out GameObject alreadyLive) &&
                    alreadyLive != null && HasRenderableModel(alreadyLive))
                {
                    cacheHit = true;
                    currentAvatarId = productId;
                    initialized = true;
                    return;
                }

                string downloadUrl = ResolvePersistedAvatarDownloadUrl(productId);

                Debug.Log("[MetaAvatarApplier] Persisted runtime avatar apply requested | productId=" + productId + " | version=" + version + " | cache=" + (cacheHit ? "hit" : "miss") + " | downloadUrl=" + downloadUrl);

                // Resolve the correct apply target: the real local player
                // (Local_Player_Cylinder under Dedicated_Players_Root) when it
                // exists or appears, otherwise this applier's own GameObject
                // (the selector's preview host in the UI-only scene). Never pin
                // the apply to a target that the scene transition is about to
                // destroy; wait for the real local player instead.
                playerRoot = ResolveApplyTarget();
                playerRoot = await WaitForApplyTargetAsync(playerRoot);

                if (playerRoot == null)
                {
                    LogApplyBlocker("player", productId, null, "The local player or preview host is unavailable.");
                    return;
                }

                // First attempt, then if in-flight/deferred/failed wait briefly and force
                // ONE retry on the live Local_Player_* (re-resolved fresh).
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    bool isRetry = attempt == 1;
                    if (isRetry)
                    {
                        await WaitForApplyLockReleaseAsync(playerRoot, 500);
                        GameObject liveLocal = FindLocalPlayerRoot();
                        if (liveLocal != null) playerRoot = liveLocal;
                        Debug.Log("[MetaAvatarApplier] Persisted runtime avatar retry (live local target) | productId=" + productId + " | parent=" + GetPlayerParentPath(playerRoot));
                    }

                    if (AvatarApplyService.IsApplyInFlight(playerRoot))
                    {
                        if (!isRetry)
                        {
                            Debug.Log("[MetaAvatarApplier] Persisted runtime avatar apply deferred | productId=" + productId + " | reason=another apply is already in progress for the local player; waiting then retrying once");
                            continue;
                        }

                        LogApplyBlocker("apply", productId, playerRoot, "Another avatar apply is still in progress for the local player.");
                        return;
                    }

                    AvatarApplyService.ApplyResult result = await AvatarApplyService.ApplyWithResultAsync(
                        playerRoot,
                        productId,
                        version,
                        downloadUrl,
                        cacheFolderName,
                        CancellationToken.None,
                        null,
                        () => FindLocalPlayerRoot() ?? gameObject);

                    if (result.Success)
                    {
                        GameObject liveLocal = FindLocalPlayerRoot();
                        GameObject appliedRoot = liveLocal != null ? liveLocal : playerRoot;
                        Debug.Log("[MetaAvatarApplier] Persisted runtime avatar APPLIED | productId=" + productId + " | parent=" + GetPlayerParentPath(appliedRoot));
                        return;
                    }

                    if (!isRetry)
                    {
                        Debug.Log("[MetaAvatarApplier] Persisted runtime avatar apply failed; retrying once on live Local_Player_* | productId=" + productId + " | stage=" + result.Stage + " | error=" + result.Error);
                        continue;
                    }

                    LogApplyBlocker(
                        NormalizeBlockerStage(result.Stage),
                        productId,
                        playerRoot,
                        string.IsNullOrWhiteSpace(result.Error) ? "Apply did not complete." : result.Error);
                    return;
                }
            }
            catch (Exception ex)
            {
                LogApplyBlocker("apply", productId, playerRoot, ex.Message);
            }
            finally
            {
                Debug.Log("[MetaAvatarTiming] spawn_ms=" + spawnMs +
                          " | apply_start_ms=" + applyStartMs +
                          " | apply_done_ms=" + NowMs() +
                          " | cache=" + (cacheHit ? "hit" : "miss") +
                          " | productId=" + productId);
            }
        }

        static bool IsPersistedAvatarCachedOnDisk(string productId, string cacheFolderName)
        {
            if (string.IsNullOrWhiteSpace(productId)) return false;
            try
            {
                string root = Application.persistentDataPath;
                if (string.IsNullOrEmpty(root)) return false;
                string cacheRoot = string.IsNullOrEmpty(cacheFolderName)
                    ? root
                    : System.IO.Path.Combine(root, cacheFolderName);
                if (!System.IO.Directory.Exists(cacheRoot)) return false;

                foreach (string dir in System.IO.Directory.GetDirectories(cacheRoot))
                {
                    string name = System.IO.Path.GetFileName(dir);
                    if (string.Equals(name, productId, StringComparison.Ordinal) ||
                        name.StartsWith(productId + "_", StringComparison.Ordinal) ||
                        name.EndsWith("_" + productId, StringComparison.Ordinal))
                        return true;
                }
                foreach (string file in System.IO.Directory.GetFiles(cacheRoot))
                {
                    if (System.IO.Path.GetFileName(file).IndexOf(productId, StringComparison.Ordinal) >= 0)
                        return true;
                }
            }
            catch { }
            return false;
        }

        static async Task WaitForApplyLockReleaseAsync(GameObject playerRoot, int timeoutMs)
        {
            int waitedMs = 0;
            while (playerRoot != null && AvatarApplyService.IsApplyInFlight(playerRoot) && waitedMs < timeoutMs)
            {
                await Task.Delay(50);
                waitedMs += 50;
            }
        }

        static string NormalizeBlockerStage(string stage)
        {
            if (string.IsNullOrWhiteSpace(stage)) return "apply";
            switch (stage.Trim().ToLowerInvariant())
            {
                case "player": return "player";
                case "download": return "download";
                case "import": return "import";
                default: return "apply";
            }
        }

        static string GetPlayerParentPath(GameObject playerRoot)
        {
            if (playerRoot == null) return "<null>";
            Transform visual = playerRoot.transform.Find("Visual");
            Transform skinAvatar = visual != null ? FindChildNamed(visual, "SkinAvatar") : null;
            if (skinAvatar != null) return GetHierarchyPath(skinAvatar);
            if (visual != null) return GetHierarchyPath(visual);
            return GetHierarchyPath(playerRoot.transform);
        }

        void LogApplyBlocker(string stage, string productId, GameObject playerRoot, string error)
        {
            string safeError = (error ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
            Debug.LogError("[MetaAvatarApplier] ApplyBlocker | stage=" + NormalizeBlockerStage(stage) +
                           " | productId=" + productId +
                           " | parent=" + GetPlayerParentPath(playerRoot) +
                           " | error=" + safeError);
        }

        // ---------------------------------------------------------------------------------
        // Persisted runtime avatar target resolution
        // ---------------------------------------------------------------------------------
        // Resolves the apply target for a persisted runtime avatar. Prefers the
        // real local player (Local_Player_* under Dedicated_Players_Root, or any
        // alive Local_Player_* GameObject except the selector preview host);
        // falls back to this applier's own GameObject (the selector preview
        // host in the UI-only scene).
        GameObject ResolveApplyTarget()
        {
            GameObject localPlayer = FindLocalPlayerRoot();
            if (localPlayer != null) return localPlayer;

            if (IsSelectorPreviewHost(gameObject)) return gameObject;

            // In an environment/lobby with a dedicated players root, never pin the
            // apply to an unrelated host: wait for the local player to spawn.
            if (GameObject.Find("Dedicated_Players_Root") != null) return null;

            if (gameObject != null && gameObject) return gameObject;
            return null;
        }

        static GameObject FindLocalPlayerRoot()
        {
            GameObject root = GameObject.Find("Dedicated_Players_Root");
            if (root != null)
            {
                foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                {
                    if (child == null || !child.gameObject) continue;
                    if (child.name.StartsWith("Local_Player_", StringComparison.Ordinal) &&
                        !IsSelectorPreviewHost(child.gameObject))
                        return child.gameObject;
                }
            }

            // Name-convention fallback: any alive Local_Player_* GameObject
            // (excluding the selector preview host).
            GameObject[] allPlayers = UnityEngine.Object.FindObjectsByType<GameObject>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (GameObject go in allPlayers)
            {
                if (go == null || !go) continue;
                if (go.name.StartsWith("Local_Player_", StringComparison.Ordinal) && !IsSelectorPreviewHost(go))
                    return go;
            }
            return null;
        }

        static bool IsSelectorPreviewHost(GameObject go)
        {
            return go != null && string.Equals(go.name, MetaAvatarSelectorUI.PreviewHostName, StringComparison.Ordinal);
        }

        // Waits (bounded) for the apply target to become available. Used when
        // the applier's own target is not ready yet (e.g. the local player
        // spawns after a scene transition).
        async Task<GameObject> WaitForApplyTargetAsync(GameObject initial)
        {
            GameObject target = initial;
            if (target != null) return target;

            var deadline = DateTime.UtcNow + PlayerRootWaitTimeout;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
                target = ResolveApplyTarget();
                if (target != null) return target;
            }
            return target;
        }

        public static bool IsLocalSkinAvatarId(string avatarId)
        {
            if (string.IsNullOrWhiteSpace(avatarId)) return false;
            if (string.Equals(avatarId, DefaultAvatarId, StringComparison.Ordinal)) return true;
            foreach (char c in avatarId)
            {
                if (!char.IsDigit(c)) return true;
            }
            return false;
        }

        static string ResolvePersistedAvatarDownloadUrl(string productId)
        {
            Model3dAvatarConfig config = Model3dAvatarConfig.Resolve();
            var client = new Meta3dAvatarApiClient(config.baseUrl, null, config.requestTimeoutSeconds);
            return client.BuildAvatarDownloadUrl(productId);
        }

        void CapturePreexistingVisuals()
        {
            preexistingVisuals.Clear();
            if (visualRoot == null) return;
            for (int i = 0; i < visualRoot.childCount; i++)
            {
                Transform child = visualRoot.GetChild(i);
                if (child == null) continue;
                GameObject go = child.gameObject;
                if (IsProtectedVisual(go)) continue;
                preexistingVisuals.Add(go);
            }
        }

        // ---------------------------------------------------------------------------------
        // Issue #23 hierarchy: Visual -> SkinAvatar (fixed container) -> Fallback + Avatar_<productId>
        // ---------------------------------------------------------------------------------

        static bool IsModelTransform(Transform t)
        {
            if (t == null) return false;
            if (t.childCount > 0) return true;
            if (t.GetComponent<Renderer>() != null) return true;
            if (t.GetComponentsInChildren<Renderer>(true).Length > 0) return true;
            for (int i = 0; i < t.childCount; i++)
            {
                Transform child = t.GetChild(i);
                if (child != null && child.childCount > 0) return true;
            }
            return false;
        }

        static Transform FindChildNamed(Transform parent, string name)
        {
            if (parent == null || string.IsNullOrEmpty(name)) return null;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child == null) continue;
                if (string.Equals(child.name, name, StringComparison.Ordinal)) return child;
            }
            return null;
        }

        static string SanitizeId(string value)
        {
            if (string.IsNullOrEmpty(value)) return "Avatar";
            StringBuilder sb = new StringBuilder();
            foreach (char c in value)
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.') sb.Append(c);
            }
            return sb.ToString();
        }

        static Transform CreateChildTransform(Transform parent, string name)
        {
            if (parent == null) return null;
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        bool IsProtectedVisual(GameObject go)
        {
            if (go == null) return false;
            if (skinAvatarContainerGameObjects.Contains(go)) return true;
            if (fallbackVisuals.Contains(go)) return true;
            return false;
        }

        Transform EnsureSkinAvatarHierarchy()
        {
            Transform visual = visualRoot != null ? visualRoot : transform;
            if (visual == null) return null;

            if (skinAvatarContainer != null && skinAvatarContainer.gameObject != null)
            {
                if (skinAvatarContainer.parent != visual)
                {
                    skinAvatarContainer.SetParent(visual, false);
                    skinAvatarContainer.localPosition = Vector3.zero;
                    skinAvatarContainer.localRotation = Quaternion.identity;
                    skinAvatarContainer.localScale = Vector3.one;
                }
                return skinAvatarContainer;
            }

            Transform container = FindChildNamed(visual, "SkinAvatar");
            Transform demoted = null;
            if (container != null && IsModelTransform(container))
            {
                // A child named "SkinAvatar" that actually carries a model (for
                // example the bundled 3DModelAvatar1 instance in
                // SkinAvatar_Net_Player.prefab) is demoted into the
                // Avatar_<id> naming contract; a real container is created.
                string safeName = container.name.StartsWith("Avatar_", StringComparison.OrdinalIgnoreCase)
                    ? container.name
                    : "Avatar_" + SanitizeId(container.name);
                container.gameObject.name = safeName;
                AddPreexistingVisual(container.gameObject);
                demoted = container;
                container = null;
            }

            if (container == null)
            {
                container = CreateChildTransform(visual, "SkinAvatar");
            }

            if (container == null || container.parent != visual) container.SetParent(visual, false);

            // The demoted bundled model moves under the fixed container.
            if (demoted != null) demoted.SetParent(container, false);

            // Register the container before building the fallback visual so a
            // non-fatal fallback problem can never leave the fixed container
            // untracked (which would make the next call demote it as a "model").
            skinAvatarContainer = container;
            skinAvatarContainerGameObjects.Add(container.gameObject);

            try
            {
                EnsureFallback(container);
            }
            catch (Exception ex)
            {
                // The fallback is cosmetic infrastructure; never let it abort
                // Awake (preview-host creation) or ApplyRuntimeAvatar.
                Debug.LogError("[MetaAvatarApplier] Failed to build the fallback visual under '" +
                               container.name + "': " + ex);
            }

            Debug.Log("[AvatarIssue23] SkinAvatar container ensured | visual=" +
                      (visual != null ? visual.name : "<null>") +
                      " | container=" + (container != null ? container.name : "<null>"));
            return container;
        }

        void EnsureFallback(Transform container)
        {
            if (container == null) return;

            // A pre-existing Fallback child (for example authored in a prefab or
            // left from an earlier initialization pass) must still be registered as
            // a protected fallback visual so it can be hidden/shown and is never
            // treated as a managed avatar.
            Transform existingFallback = FindChildNamed(container, "Fallback");
            if (existingFallback != null)
            {
                fallbackVisuals.Add(existingFallback.gameObject);
                BuildFallbackVisual(existingFallback);
                return;
            }

            GameObject fallback = new GameObject("Fallback");
            fallback.transform.SetParent(container, false);
            fallback.transform.localPosition = Vector3.zero;
            fallback.transform.localRotation = Quaternion.identity;
            fallback.transform.localScale = Vector3.one;
            fallback.SetActive(true);
            fallbackVisuals.Add(fallback);

            BuildFallbackVisual(fallback.transform);
        }

        // The fallback capsule only needs a plain opaque unlit material. It must
        // not depend on a heavy pipeline shader: URP/Lit under Always Included
        // Shaders explodes into millions of variants across the eight quality
        // pipelines, while the built-in "Standard" shader is stripped from URP
        // WebGL builds (Shader.Find returns null and new Material(null) throws).
        // "Unlit/Color" is the minimal shader for this fallback: one opaque pass,
        // no URP lighting keywords, and it renders through URP's SRPDefaultUnlit
        // pass. A one-variant ShaderVariantCollection guarantees it survives
        // stripping; see AvatarFallbackVariants.shadervariants.
        const string GuaranteedFallbackShaderName = "Unlit/Color";

        static readonly string[] UrpFallbackShaderNames =
        {
            "Universal Render Pipeline/Unlit",
            "Universal Render Pipeline/Lit"
        };

        static Shader ResolveFallbackShader()
        {
            return ResolveFallbackShader(Shader.Find, GraphicsSettings.currentRenderPipeline != null);
        }

        static Shader ResolveFallbackShader(Func<string, Shader> findShader, bool urpActive)
        {
            if (findShader == null) return null;

            // The SVC-guaranteed shader comes first so runtime always picks the
            // variant that was explicitly retained by the build.
            Shader guaranteed = findShader(GuaranteedFallbackShaderName);
            if (guaranteed != null) return guaranteed;

            if (urpActive)
            {
                // The built-in "Standard" shader is not usable (and is stripped)
                // in URP player builds, so only consider URP-compatible shaders.
                return FindFirstShader(findShader, UrpFallbackShaderNames);
            }

            Shader standard = findShader("Standard");
            if (standard != null) return standard;
            return FindFirstShader(findShader, UrpFallbackShaderNames);
        }

        static Shader FindFirstShader(Func<string, Shader> findShader, string[] shaderNames)
        {
            if (findShader == null || shaderNames == null) return null;
            for (int i = 0; i < shaderNames.Length; i++)
            {
                Shader shader = findShader(shaderNames[i]);
                if (shader != null) return shader;
            }
            return null;
        }

        static void BuildFallbackVisual(Transform fallback)
        {
            if (fallback == null) return;
            if (fallback.GetComponentInChildren<Renderer>(true) != null) return;

            // Red default capsule fallback visual (a red cube primitive used
            // as the placeholder capsule; red so it is clearly a fallback).
            GameObject capsule = GameObject.CreatePrimitive(PrimitiveType.Cube);
            capsule.name = "Fallback_Capsule";
            capsule.transform.SetParent(fallback, false);
            capsule.transform.localPosition = Vector3.zero;
            capsule.transform.localRotation = Quaternion.identity;
            capsule.transform.localScale = Vector3.one;

            var renderer = capsule.GetComponent<MeshRenderer>();
            if (renderer == null) return;

            // The fallback is a flat color marker; it does not need shadow or
            // probe variants. Keeping these off reduces the shader variants the
            // player must retain for the fallback.
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            Shader shader = ResolveFallbackShader();
            if (shader == null)
            {
                renderer.enabled = false;
                Debug.LogError("[MetaAvatarApplier] No usable fallback shader found (renderPipeline=" +
                               (GraphicsSettings.currentRenderPipeline != null
                                   ? GraphicsSettings.currentRenderPipeline.GetType().Name
                                   : "Built-in") +
                               "). Ensure 'Unlit/Color' is retained by " +
                               "AvatarFallbackVariants.shadervariants (Project Settings > Graphics > " +
                               "Preloaded Shaders). The fallback capsule is hidden.");
                return;
            }

            try
            {
                var red = new Material(shader) { name = "Fallback_Red" };
                Color redColor = Color.red;
                if (red.HasProperty("_BaseColor")) red.SetColor("_BaseColor", redColor);
                if (red.HasProperty("_Color")) red.SetColor("_Color", redColor);
                renderer.sharedMaterial = red;
            }
            catch (Exception ex)
            {
                renderer.enabled = false;
                Debug.LogError("[MetaAvatarApplier] Failed to create the fallback visual material with shader '" +
                               shader.name + "': " + ex);
            }
        }

        void AddPreexistingVisual(GameObject go)
        {
            if (go != null) preexistingVisuals.Add(go);
        }

        /// <summary>
        /// Resolves the parent for runtime avatar models: the fixed SkinAvatar
        /// container when it exists (Issue #23 hierarchy), otherwise the
        /// visual root.
        /// </summary>
        Transform ResolveModelParent()
        {
            Transform container = EnsureSkinAvatarHierarchy();
            if (container != null) return container;
            return visualRoot != null ? visualRoot : transform;
        }


        // Validates entries once at startup so misconfiguration is reported early.
        void ValidateEntries()
        {
            if (entries == null) return;

            var seenIds = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (entry == null) continue;

                if (string.IsNullOrEmpty(entry.avatarId))
                {
                    Debug.LogWarning($"[MetaAvatarApplier] Entry {i} has no avatarId; it will be ignored.");
                    continue;
                }

                if (!seenIds.Add(entry.avatarId))
                {
                    Debug.LogWarning($"[MetaAvatarApplier] Duplicate avatarId '{entry.avatarId}' in entries; only the first occurrence will be used.");
                }

                if (entry.target == null)
                {
                    Debug.LogWarning($"[MetaAvatarApplier] Entry '{entry.avatarId}' has no target; it will be ignored.");
                    continue;
                }

                // Reject entries whose target IS visualRoot or one of its ancestors.
                if (visualRoot != null)
                {
                    Transform t = visualRoot;
                    while (t != null)
                    {
                        if (t == entry.target.transform)
                        {
                            Debug.LogWarning($"[MetaAvatarApplier] Entry '{entry.avatarId}' targets visualRoot or its ancestor; it will be ignored.");
                            entry.target = null;
                            break;
                        }
                        t = t.parent;
                    }
                }
            }
        }

        void EnsureDefaultEntry()
        {
            if (entries == null) entries = new AvatarVisualEntry[0];
            if (entries.Length > 0) return;

            // Skip the fixed SkinAvatar container and the Fallback when scanning
            // direct children of the visual root (Issue #23 hierarchy).
            if (visualRoot != null)
            {
                for (int i = 0; i < visualRoot.childCount; i++)
                {
                    Transform child = visualRoot.GetChild(i);
                    if (child == null || IsProtectedVisual(child.gameObject)) continue;
                    string name = child.name;
                    if (name.Contains("SkinAvatar", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Avatar", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("3DModel", StringComparison.OrdinalIgnoreCase))
                    {
                        Array.Resize(ref entries, entries.Length + 1);
                        entries[entries.Length - 1] = new AvatarVisualEntry
                        {
                            avatarId = "skin_avatar_1",
                            target = child.gameObject,
                            instantiatePrefab = false
                        };
                        break;
                    }
                }
            }

            if (entries.Length > 0) return;

            // Fall back to an Avatar_<id> model child under the SkinAvatar container
            // (for example the demoted bundled 3DModelAvatar1 instance).
            Transform container = EnsureSkinAvatarHierarchy();
            if (container != null)
            {
                for (int i = 0; i < container.childCount; i++)
                {
                    Transform child = container.GetChild(i);
                    if (child == null) continue;
                    string name = child.name;
                    if (name.StartsWith("Avatar_", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("3DModel", StringComparison.OrdinalIgnoreCase))
                    {
                        Array.Resize(ref entries, entries.Length + 1);
                        entries[entries.Length - 1] = new AvatarVisualEntry
                        {
                            avatarId = "skin_avatar_1",
                            target = child.gameObject,
                            instantiatePrefab = false
                        };
                        break;
                    }
                }
            }

            if (entries.Length == 0 && visualRoot != null && visualRoot.childCount > 0)
            {
                Array.Resize(ref entries, entries.Length + 1);
                entries[entries.Length - 1] = new AvatarVisualEntry
                {
                    avatarId = "skin_avatar_1",
                    target = visualRoot.GetChild(0).gameObject,
                    instantiatePrefab = false
                };
            }
        }

        public void ApplyAvatar(string avatarId, bool savePersisted = true, string version = null)
        {
            if (string.IsNullOrEmpty(avatarId))
            {
                if (!IsLocalPlayer)
                {
                    Debug.LogWarning("[MetaAvatarApplier] Ignoring empty avatarId on remote player '" + name + "'; keeping the current/fallback visual.");
                    return;
                }
                avatarId = defaultAvatarId;
            }

            GameObject target = GetLiveTarget(avatarId);
            if (target == null)
            {
                if (IsLocalSkinAvatarId(avatarId))
                {
                    currentAvatarId = avatarId;
                    initialized = true;
                    SaveIfLocal(savePersisted, avatarId, version);
                    NotifyAvatarApplied(avatarId);
                    Debug.Log("[MetaAvatarApplier] Local skin has no static visual configured; treating apply as soft-success | avatarId=" +
                              avatarId + " | visualRoot=" + (visualRoot != null ? visualRoot.name : "<null>"));
                    return;
                }
                Debug.LogWarning("[MetaAvatarApplier] No visual is configured for avatarId=" + avatarId + ". Keeping the current visual active.");
                return;
            }

            DeactivateAllManagedVisuals();
            target.SetActive(true);
            AvatarVisualInitializer.Initialize(target, avatarId);
            EnableAnimatorForAppliedAvatar(target);
            UpdateFallbackForModel(target);
            GroundModelToFloor(target);

            currentAvatarId = avatarId;
            initialized = true;
            SaveIfLocal(savePersisted, avatarId, version);
            NotifyAvatarApplied(avatarId);
            Debug.Log("[MetaAvatarApplier] Applied avatarId=" + avatarId + " | active=" + (target != null));
            LogAvatarApplyState(avatarId, target);
            FinalizeAppliedAvatar(avatarId, target);
        }

        public void PreviewAvatar(string avatarId)
        {
            if (string.IsNullOrEmpty(avatarId))
            {
                if (!IsLocalPlayer)
                {
                    Debug.LogWarning("[MetaAvatarApplier] Ignoring empty preview avatarId on remote player '" + name + "'; keeping the current/fallback visual.");
                    return;
                }
                avatarId = defaultAvatarId;
            }

            GameObject target = GetLiveTarget(avatarId);
            if (target == null)
            {
                if (IsLocalSkinAvatarId(avatarId))
                {
                    currentAvatarId = avatarId;
                    initialized = true;
                    Debug.Log("[MetaAvatarApplier] Local skin preview has no visual configured; keeping preview soft-success | avatarId=" + avatarId);
                    return;
                }
                Debug.LogWarning("[MetaAvatarApplier] No visual is configured for preview avatarId=" + avatarId + ". Keeping the current visual active.");
                return;
            }

            DeactivateAllManagedVisuals();
            target.SetActive(true);
            currentAvatarId = avatarId;
            initialized = true;
        }

        public bool ApplyRuntimeAvatar(string avatarId, GameObject model, bool savePersisted = true, string version = null)
        {
            if (string.IsNullOrWhiteSpace(avatarId) || model == null)
            {
                Debug.LogWarning("[MetaAvatarApplier] Runtime avatar requires a product ID and an imported model.");
                return false;
            }

            if (visualRoot == null) visualRoot = transform.Find("Visual");
            if (visualRoot == null) visualRoot = transform;

            if (createdRuntimeInstances.Contains(model) || createdPrefabInstances.Contains(model) ||
                liveById.ContainsValue(model))
            {
                Debug.LogWarning("[MetaAvatarApplier] ApplyRuntimeAvatar: the provided model is already owned by this component. Rejecting.");
                return false;
            }

            Transform originalParent = model.transform.parent;
            Vector3 originalLocalPosition = model.transform.localPosition;
            Quaternion originalLocalRotation = model.transform.localRotation;
            Vector3 originalLocalScale = model.transform.localScale;
            bool originalActive = model.activeSelf;

            try
            {
                Transform modelParent = ResolveModelParent();
                model.transform.SetParent(modelParent, false);
                model.transform.name = "Avatar_" + avatarId;
                model.transform.localPosition = Vector3.zero;
                model.transform.localRotation = Quaternion.identity;
                model.transform.localScale = Vector3.one;
                model.SetActive(true);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                try
                {
                    if (model != null)
                    {
                        model.transform.SetParent(originalParent, false);
                        model.transform.localPosition = originalLocalPosition;
                        model.transform.localRotation = originalLocalRotation;
                        model.transform.localScale = originalLocalScale;
                        model.SetActive(originalActive);
                    }
                }
                catch { }
                return false;
            }

            createdRuntimeInstances.Add(model);
            liveById[avatarId] = model;
            currentAvatarId = avatarId;

            DeactivateAllManagedVisualsExcept(model);
            DestroyPreviousRuntimeAvatars(except: model);

            // Issue #23: the applied model must always live directly under the
            // fixed Visual/SkinAvatar container. Re-assert the parent right
            // before animation/grounding so a visual-root change cannot leave
            // the model as a sibling of SkinAvatar.
            Transform skinAvatar = EnsureSkinAvatarHierarchy();
            if (skinAvatar != null && model.transform.parent != skinAvatar)
            {
                model.transform.SetParent(skinAvatar, false);
                model.transform.localPosition = Vector3.zero;
                model.transform.localRotation = Quaternion.identity;
                model.transform.localScale = Vector3.one;
            }

            EnableAnimatorForAppliedAvatar(model);

            // Final visibility guarantee after successful apply:
            // Visual/SkinAvatar/Avatar_<productId> active, Fallback hidden, feet grounded.
            skinAvatar = EnsureSkinAvatarHierarchy();
            if (skinAvatar != null && model.transform.parent != skinAvatar)
                model.transform.SetParent(skinAvatar, false);
            model.transform.name = "Avatar_" + avatarId;
            model.SetActive(true);
            bool hasRenderableModel = HasRenderableModel(model);
            UpdateFallbackForModel(model);
            if (hasRenderableModel) SetFallbackVisible(false);
            AvatarVisualInitializer.Initialize(model, avatarId);
            GroundModelToFloor(model);

            initialized = true;
            SaveIfLocal(savePersisted, avatarId, version);
            NotifyAvatarApplied(avatarId);
            Debug.Log("[MetaAvatarApplier] Applied runtime visual for avatarId=" + avatarId +
                      " | visualRoot=" + (visualRoot != null ? visualRoot.name : "<null>") +
                      " | active=" + model.activeSelf.ToString() +
                      " | rendererCount=" + model.GetComponentsInChildren<Renderer>(true).Length);
            LogAvatarApplyState(avatarId, model);
            FinalizeAppliedAvatar(avatarId, model);
            return true;
        }

        void EnableAnimatorForAppliedAvatar(GameObject model)
        {
            // The applied hierarchy itself must never let a head-tracking
            // component aim the avatar's head at the local camera, even when
            // the model has no animator rig.
            DisableCameraHeadTrackingOn(model);

            G7PlayerLocomotionAnimator locomotionAnimator =
                GetComponent<G7PlayerLocomotionAnimator>();
            if (locomotionAnimator == null)
                locomotionAnimator = GetComponentInParent<G7PlayerLocomotionAnimator>();

            // If a source Animator exists on this player but the locomotion
            // bridge is missing, add it so the applied model gets its Animator.
            if (locomotionAnimator == null && GetComponent<Animator>() != null)
                locomotionAnimator = gameObject.AddComponent<G7PlayerLocomotionAnimator>();

            locomotionAnimator?.EnableForAppliedAvatar(model);
        }

        static string GetHierarchyPath(Transform t)
        {
            if (t == null) return "<null>";
            var parts = new List<string>();
            while (t != null)
            {
                parts.Add(t.name);
                t = t.parent;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        void LogAvatarApplyState(string productId, GameObject model)
        {
            if (model == null) return;

            Animator appliedAnimator = model.GetComponent<Animator>();
            if (appliedAnimator == null)
                appliedAnimator = model.GetComponentInChildren<Animator>(true);

            bool animatorOnModel = appliedAnimator != null && appliedAnimator.enabled &&
                                   appliedAnimator.gameObject == model;
            float speed = 0f;
            bool isGrounded = true;
            string stateName = "none";
            if (animatorOnModel)
            {
                int speedHash = Animator.StringToHash("Speed");
                int groundedHash = Animator.StringToHash("IsGrounded");
                foreach (AnimatorControllerParameter parameter in appliedAnimator.parameters)
                {
                    if (parameter.nameHash == speedHash) speed = appliedAnimator.GetFloat(speedHash);
                    if (parameter.nameHash == groundedHash) isGrounded = appliedAnimator.GetBool(groundedHash);
                }

                stateName = ResolveAnimatorStateName(appliedAnimator);
            }

            bool fallbackVisible = false;
            foreach (GameObject fallback in fallbackVisuals)
            {
                if (fallback != null && fallback.activeInHierarchy)
                {
                    fallbackVisible = true;
                    break;
                }
            }

            Debug.Log("[MetaAvatarApplier] ApplyVerify | productId=" + productId +
                      " | parent=" + GetHierarchyPath(model.transform.parent) +
                      " | hierarchy=" + GetHierarchyPath(model.transform) +
                      " | Animator=" + (animatorOnModel ? "on:" + appliedAnimator.gameObject.name : "none") +
                      " | State=" + stateName +
                      " | Speed=" + speed.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                      " | IsGrounded=" + isGrounded +
                      " | localY=" + model.transform.localPosition.y.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) +
                      " | Fallback=" + (fallbackVisible ? "visible" : "hidden"));
        }

        static string ResolveAnimatorStateName(Animator animator)
        {
            if (animator == null || animator.runtimeAnimatorController == null) return "none";
            if (Application.isPlaying && animator.isInitialized && animator.layerCount > 0)
            {
                AnimatorStateInfo stateInfo = animator.IsInTransition(0)
                    ? animator.GetNextAnimatorStateInfo(0)
                    : animator.GetCurrentAnimatorStateInfo(0);
                if (stateInfo.IsName("Locomotion")) return "Locomotion";
                if (stateInfo.shortNameHash != 0) return "hash:" + stateInfo.shortNameHash;
            }
#if UNITY_EDITOR
            if (animator.runtimeAnimatorController is UnityEditor.Animations.AnimatorController controller &&
                controller.layers != null && controller.layers.Length > 0 &&
                controller.layers[0].stateMachine != null &&
                controller.layers[0].stateMachine.defaultState != null)
            {
                return controller.layers[0].stateMachine.defaultState.name;
            }
#endif
            return animator.runtimeAnimatorController.name;
        }

        void DeactivateAllManagedVisuals() => DeactivateAllManagedVisualsExcept(null);

        void DeactivateAllManagedVisualsExcept(GameObject except)
        {
            var handled = new HashSet<GameObject>();

            foreach (var kvp in liveById)
            {
                GameObject go = kvp.Value;
                if (go == null || go == except) continue;
                if (handled.Add(go) && !IsProtectedVisual(go)) go.SetActive(false);
            }

            foreach (GameObject go in preexistingVisuals)
            {
                if (go == null || go == except) continue;
                if (handled.Add(go) && !IsProtectedVisual(go)) go.SetActive(false);
            }

            foreach (GameObject go in createdPrefabInstances)
            {
                if (go == null || go == except) continue;
                if (handled.Add(go) && !IsProtectedVisual(go)) go.SetActive(false);
            }

            foreach (GameObject go in createdRuntimeInstances)
            {
                if (go == null || go == except) continue;
                if (handled.Add(go) && !IsProtectedVisual(go)) go.SetActive(false);
            }
        }

        // ---------------------------------------------------------------------------------
        // Fallback visibility (red default capsule under SkinAvatar/Fallback).
        // The fallback is visible until a valid model is ready under the container.
        // ---------------------------------------------------------------------------------

        void UpdateFallbackForModel(GameObject model)
        {
            bool hasModel = model != null && model.activeInHierarchy && HasRenderableModel(model);
            SetFallbackVisible(!hasModel);
        }

        bool HasRenderableModel(GameObject model)
        {
            if (model == null || !model.activeInHierarchy) return false;

            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;

                // Bundled/runtime humanoid avatars use SkinnedMeshRenderer (no
                // MeshFilter); static FBX/GLB scans use MeshFilter + MeshRenderer.
                SkinnedMeshRenderer skinned = renderer as SkinnedMeshRenderer;
                if (skinned != null)
                {
                    if (skinned.sharedMesh != null) return true;
                    continue;
                }

                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) return true;
            }
            return false;
        }

        void SetFallbackVisible(bool visible)
        {
            foreach (GameObject fallback in fallbackVisuals)
            {
                if (fallback != null) fallback.SetActive(visible);
            }
            if (!visible && skinAvatarContainer != null)
            {
                Transform fallbackTransform = FindChildNamed(skinAvatarContainer, "Fallback");
                if (fallbackTransform != null && fallbackTransform.gameObject != null)
                    fallbackTransform.gameObject.SetActive(false);
            }
        }

        // After a successful apply of a productId, only the applied model
        // (Avatar_<productId>) stays visible under the fixed SkinAvatar
        // container. The default Avatar_SkinAvatar keeps its ModelAvatar
        // component alive (renderers disabled) so the gameplay stack can be
        // rebound to the applied rig.
        void HideNonAppliedModelsUnderSkinAvatar(GameObject appliedModel)
        {
            Transform container = skinAvatarContainer;
            if (container == null) return;

            for (int i = 0; i < container.childCount; i++)
            {
                Transform child = container.GetChild(i);
                if (child == null) continue;
                GameObject go = child.gameObject;
                if (go == null || go == appliedModel) continue;
                if (IsProtectedVisual(go)) continue;

                bool carriesModelAvatar = go.GetComponent<ModelAvatar>() != null ||
                                          go.GetComponentInChildren<ModelAvatar>(true) != null;

                Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
                for (int r = 0; r < renderers.Length; r++)
                {
                    if (renderers[r] != null) renderers[r].enabled = false;
                }

                foreach (Animator animator in go.GetComponentsInChildren<Animator>(true))
                    animator.enabled = false;

                // Keep the default object active when it owns the ModelAvatar
                // gameplay component so its leg colliders stay usable;
                // otherwise it can be fully hidden.
                if (carriesModelAvatar)
                    go.SetActive(true);
                else
                    go.SetActive(false);
            }
        }

        ModelAvatar FindModelAvatarUnderSkinAvatar(GameObject appliedModel)
        {
            Transform container = skinAvatarContainer;
            if (container == null) return null;

            for (int i = 0; i < container.childCount; i++)
            {
                Transform child = container.GetChild(i);
                if (child == null || child.gameObject == appliedModel) continue;
                ModelAvatar modelAvatar = child.GetComponent<ModelAvatar>();
                if (modelAvatar == null)
                    modelAvatar = child.GetComponentInChildren<ModelAvatar>(true);
                if (modelAvatar != null) return modelAvatar;
            }
            return null;
        }

        // Integrates the applied model into the default ModelAvatar gameplay
        // stack (SkinnedMeshRenderers + humanoid avatar), forces the idle
        // pose on the applied rig, and logs the single ApplyIdle line.
        void FinalizeAppliedAvatar(string productId, GameObject model)
        {
            ModelAvatar modelAvatar = FindModelAvatarUnderSkinAvatar(model);
            bool modelAvatarRebound = modelAvatar != null && modelAvatar.RebindSkinnedMeshRenderers(model);

            HideNonAppliedModelsUnderSkinAvatar(model);

            Animator appliedAnimator = null;
            if (model != null)
            {
                appliedAnimator = model.GetComponent<Animator>();
                if (appliedAnimator == null)
                    appliedAnimator = model.GetComponentInChildren<Animator>(true);
            }

            bool animatorOnModel = appliedAnimator != null && appliedAnimator.enabled &&
                                   appliedAnimator.gameObject == model;
            bool hasSpeed = false;
            bool hasGrounded = false;
            if (animatorOnModel)
            {
                int speedHash = Animator.StringToHash("Speed");
                int groundedHash = Animator.StringToHash("IsGrounded");
                foreach (AnimatorControllerParameter parameter in appliedAnimator.parameters)
                {
                    if (parameter.nameHash == speedHash && parameter.type == AnimatorControllerParameterType.Float)
                        hasSpeed = true;
                    if (parameter.nameHash == groundedHash && parameter.type == AnimatorControllerParameterType.Bool)
                        hasGrounded = true;
                }

                if (hasSpeed) appliedAnimator.SetFloat(Animator.StringToHash("Speed"), 0f);
                if (hasGrounded) appliedAnimator.SetBool(Animator.StringToHash("IsGrounded"), true);
                appliedAnimator.Update(0f);
            }

            int smrCount = model != null ? model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length : 0;
            bool canWalk = animatorOnModel && hasSpeed && hasGrounded && smrCount > 0;

            Debug.Log("[MetaAvatarApplier] ApplyIdle | productId=" + productId +
                      " | model=" + (model != null ? GetHierarchyPath(model.transform) : "<null>") +
                      " | modelAvatarRebound=" + (modelAvatarRebound ? "True" : "False") +
                      " | smrCount=" + smrCount +
                      " | animatorOn=" + (animatorOnModel ? "on:" + appliedAnimator.gameObject.name : "none") +
                      " | canWalk=" + (canWalk ? "True" : "False"));
        }

        // ---------------------------------------------------------------------------------
        // Camera head tracking: disable vHeadTrack / followCamera so the avatar
        // head does not aim at the local camera (Issue #23 requirement).
        // ---------------------------------------------------------------------------------

        static void DisableCameraHeadTrackingOn(GameObject root)
        {
            if (root == null) return;

            Invector.vCharacterController.vHeadTrack[] headTracks =
                root.GetComponentsInChildren<Invector.vCharacterController.vHeadTrack>(true);
            foreach (Invector.vCharacterController.vHeadTrack headTrack in headTracks)
            {
                headTrack.followCamera = false;
                headTrack.enabled = false;
            }
        }

        // ---------------------------------------------------------------------------------
        // Grounding: place the applied model's soles on the CharacterController
        // floor so the avatar does not hover above the ground (Issue #23).
        // ---------------------------------------------------------------------------------

        float GetModelMinLocalY(GameObject model, Transform parent)
        {
            if (model == null) return float.PositiveInfinity;

            float minY = float.PositiveInfinity;
            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;

                Bounds localBounds = renderer.localBounds;
                if (localBounds.size.x <= 0f && localBounds.size.y <= 0f && localBounds.size.z <= 0f) continue;

                Matrix4x4 toParent = parent != null
                    ? parent.worldToLocalMatrix * renderer.localToWorldMatrix
                    : renderer.localToWorldMatrix;
                Vector3 center = localBounds.center;
                Vector3 extents = localBounds.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sy = -1; sy <= 1; sy += 2)
                    {
                        for (int sz = -1; sz <= 1; sz += 2)
                        {
                            Vector3 corner = center + new Vector3(sx * extents.x, sy * extents.y, sz * extents.z);
                            float localY = toParent.MultiplyPoint3x4(corner).y;
                            if (localY < minY) minY = localY;
                        }
                    }
                }
            }
            return minY;
        }

        bool TryResolveFloorWorldY(GameObject model, out Vector3 floorY)
        {
            CharacterController cc = null;
            if (model != null) cc = model.GetComponent<CharacterController>();
            if (cc == null && model != null) cc = model.GetComponentInParent<CharacterController>(true);
            if (cc == null && transform != null) cc = transform.GetComponentInParent<CharacterController>(true);
            if (cc == null)
            {
                floorY = Vector3.zero;
                return false;
            }
            floorY = cc.transform.position;
            floorY.y += cc.center.y - cc.height * 0.5f;
            return true;
        }

        void GroundModelToFloor(GameObject model)
        {
            if (model == null) return;

            Transform parent = model.transform.parent;
            float minLocalY = GetModelMinLocalY(model, parent);
            if (float.IsInfinity(minLocalY)) return;

            // Floor plane in the model parent's local space. When no
            // CharacterController exists (selector preview host), the floor is
            // the parent's local y=0 plane. Adjusting localPosition.y (instead of
            // world position) keeps the model grounded in both preview and player
            // hierarchies regardless of parent scale/rotation.
            float floorLocalY = 0f;
            Vector3 floorWorld;
            if (TryResolveFloorWorldY(model, out floorWorld))
            {
                Vector3 floorWorldPoint = new Vector3(
                    model.transform.position.x,
                    floorWorld.y,
                    model.transform.position.z);
                floorLocalY = parent != null
                    ? parent.InverseTransformPoint(floorWorldPoint).y
                    : floorWorld.y;
            }

            float deltaLocalY = floorLocalY - minLocalY;
            AvatarVisualInitializer.RecordGroundAlignment(model, deltaLocalY);
            if (Mathf.Abs(deltaLocalY) < 0.0001f) return;

            Vector3 localPosition = model.transform.localPosition;
            localPosition.y += deltaLocalY;
            model.transform.localPosition = localPosition;
        }

        void DestroyPreviousRuntimeAvatars(GameObject except)
        {
            if (createdRuntimeInstances.Count == 0) return;

            var previousInstances = new List<GameObject>(createdRuntimeInstances);
            foreach (GameObject previous in previousInstances)
            {
                if (previous == null) { createdRuntimeInstances.Remove(previous); continue; }
                if (previous == except) continue;

                foreach (string id in new List<string>(liveById.Keys))
                {
                    if (liveById[id] == previous) liveById.Remove(id);
                }

                createdRuntimeInstances.Remove(previous);
                DestroyNow(previous);
            }
        }

        /// <summary>
        /// Lifecycle-aware destruction of the GameObjects this component created
        /// (Issue 23). UnityEngine.Object.Destroy is deferred and rejected in the
        /// editor's EditMode ("Destroy may not be called from edit mode!"), which
        /// left previous avatars alive in EditMode tests; PlayMode keeps the
        /// existing deferred Destroy behavior. Unity's overloaded == null also
        /// covers already-destroyed objects, preventing double destruction, and
        /// only instances this component created are ever passed here (never
        /// persistent assets or unrelated scene objects).
        /// </summary>
        static void DestroyNow(GameObject go)
        {
            if (go == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEngine.Object.DestroyImmediate(go);
                return;
            }
#endif
            UnityEngine.Object.Destroy(go);
        }

        /// <summary>
        /// Reads the avatar ID persisted by the last successful local selection. The
        /// UI-only Avatar Selector scene uses this to center the previously chosen avatar
        /// before a player exists.
        /// </summary>
        public static string GetPersistedAvatarId()
        {
            string persisted = PlayerPrefs.GetString(LastAvatarIdKey, null);
            return string.IsNullOrWhiteSpace(persisted) ? null : persisted;
        }

        /// <summary>
        /// Reads the model version persisted together with the avatar id (written by the
        /// runtime apply pipeline so a later scene spawn can resolve the SAME cached model).
        /// </summary>
        public static string GetPersistedAvatarVersion()
        {
            string persisted = PlayerPrefs.GetString(LastAvatarVersionKey, null);
            return string.IsNullOrWhiteSpace(persisted) ? null : persisted.Trim();
        }

        /// <summary>
        /// Persists a local selection (avatar id + optional model version) without requiring a
        /// player visual. Used by the selector's preview host so the player spawned in the next
        /// scene starts with it.
        /// </summary>
        public static void PersistLocalSelection(string avatarId, string version = null)
        {
            if (string.IsNullOrWhiteSpace(avatarId)) avatarId = DefaultAvatarId;
            PlayerPrefs.SetString(LastAvatarIdKey, avatarId);
            PlayerPrefs.SetString(LastAvatarVersionKey, string.IsNullOrWhiteSpace(version) ? string.Empty : version.Trim());
            PlayerPrefs.Save();
        }

        void SaveIfLocal(bool savePersisted, string avatarId, string version = null)
        {
            if (!savePersisted || !persistLocalSelection) return;
            if (!IsLocalPlayer) return;

            PersistLocalSelection(avatarId, version);
        }

        void NotifyAvatarApplied(string avatarId)
        {
            var handlers = OnAvatarApplied;
            if (handlers == null) return;

            foreach (Action<string> handler in handlers.GetInvocationList())
            {
                try { handler(avatarId); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        GameObject GetLiveTarget(string avatarId)
        {
            if (liveById.TryGetValue(avatarId, out GameObject live) && live != null) return live;

            AvatarVisualEntry entry = FindEntry(avatarId);
            if (entry == null || entry.target == null) return null;

            GameObject instance;
            Transform modelParent = ResolveModelParent();
            if (entry.instantiatePrefab && IsPrefabAsset(entry.target))
            {
                instance = Instantiate(entry.target, modelParent, false);
                instance.name = entry.target.name;
                instance.transform.localPosition = Vector3.zero;
                instance.transform.localRotation = Quaternion.identity;
                instance.transform.localScale = Vector3.one;
                createdPrefabInstances.Add(instance);
            }
            else
            {
                instance = entry.target;
                instance.transform.SetParent(modelParent, false);
                instance.transform.name = "Avatar_" + avatarId;
                preexistingVisuals.Add(instance);
            }

            UpdateFallbackForModel(instance);

            liveById[avatarId] = instance;
            return instance;
        }

        AvatarVisualEntry FindEntry(string avatarId)
        {
            if (entries == null) return null;
            for (int i = 0; i < entries.Length; i++)
            {
                if (!string.IsNullOrEmpty(entries[i].avatarId) &&
                    entries[i].avatarId.Equals(avatarId, StringComparison.Ordinal)) return entries[i];
            }
            return null;
        }

        static bool IsPrefabAsset(GameObject go)
        {
            return go != null && !go.scene.IsValid();
        }

        void OnDestroy()
        {
            foreach (GameObject go in createdPrefabInstances)
            {
                if (go != null) DestroyNow(go);
            }
            createdPrefabInstances.Clear();

            foreach (GameObject go in createdRuntimeInstances)
            {
                if (go != null) DestroyNow(go);
            }
            createdRuntimeInstances.Clear();

            liveById.Clear();
            preexistingVisuals.Clear();
        }
    }
}