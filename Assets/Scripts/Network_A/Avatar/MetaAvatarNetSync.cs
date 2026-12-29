using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Network_A.GameIntegration.Movement;

namespace Network_A.Avatar
{
    ///* connects MetaAvatarApplier (local visual) to RealtimePlayerMovementSender: whenever the avatar changes,
    ///* the new avatarId is persisted and an immediate player_state snapshot is sent so remote clients see it.
    ///* Phase 4: Replicates SelectedProductId over Network_A so other clients show the same avatar.
    //
    // Echo-suppression contract:
    //   - Applies driven by this component (local legacy selection and every remote apply)
    //     run with suppressEchoDepth > 0. While that is true, OnAvatarApplied events raised
    //     by the applier are NOT echoed back to the network.
    //   - SelectedProductId / SelectedProductRevision are committed only after the visual was
    //     actually applied, so a failed download or an unknown product id cannot poison the
    //     state and block later retries.
    //   - Duplicate detection compares both product id and revision.
    //
    // Remote concurrency:
    //   - Each remote apply increments remoteApplyGeneration. If a newer request starts
    //     while an older one is still in flight, the older one abandons its commit. This
    //     prevents a slow download from overwriting a newer selection.
    //
    // Local-only contract:
    //   - CommitSelectedProductId is only meaningful for the local player and is ignored
    //     (with a warning) for remote players.
    [DisallowMultipleComponent]
    public class MetaAvatarNetSync : MonoBehaviour
    {
        [Header("Refs")]
        [SerializeField] MetaAvatarApplier applier;
        [SerializeField] RealtimePlayerMovementSender movementSender;

        [Header("Network State")]
        public string SelectedProductId = "";
        public string SelectedProductRevision = "";

        string lastSentProductId;
        string lastSentProductRevision;

        int suppressEchoDepth;
        int remoteApplyGeneration;

        ///* Remote-download fallback state: identical in-flight selections are not re-launched.
        string inFlightProductId;
        string inFlightProductRevision;
        CancellationTokenSource remoteApplyCts;
        Task<bool> remoteApplyTask;

        // Issue #23: the dedicated-server controller owns the authoritative player_state
        // transport in the real gameplay scene. MetaAvatarNetSync publishes through it
        // instead of assuming a second RealtimePlayerMovementSender was initialized.
        ILocalAvatarPublisher localPublisher;
        MonoBehaviour localPublisherBehaviour;

        public event Action<string, string> RemoteAvatarSelectionReceived;

        public RealtimePlayerMovementSender MovementSender
        {
            get { ResolveRefs(); return movementSender; }
            set { movementSender = value; }
        }

        void ResolveRefs()
        {
            if (applier == null) applier = GetComponent<MetaAvatarApplier>();
            if (applier == null) applier = GetComponentInChildren<MetaAvatarApplier>(true);
            if (movementSender == null) movementSender = GetComponent<RealtimePlayerMovementSender>();
            if (movementSender == null) movementSender = GetComponentInChildren<RealtimePlayerMovementSender>(true);
        }

        /// <summary>
        /// Legacy entry point: applies the visual from static entries AND syncs.
        /// Kept for callers that pick an entry-based avatar (e.g. the default Skin).
        /// </summary>
        public void SetSelectedProductId(string productId, string revision = null)
        {
            if (string.IsNullOrEmpty(productId)) return;
            ResolveRefs();

            string effectiveRevision = string.IsNullOrWhiteSpace(revision) ? SelectedProductRevision : revision.Trim();

            if (ApplyLocalVisual(productId))
                CommitSelectedProductId(productId, effectiveRevision);
        }

        bool ApplyLocalVisual(string productId)
        {
            suppressEchoDepth++;
            try
            {
                applier?.ApplyAvatar(productId, savePersisted: true);

                if (applier == null) return true;

                return string.Equals(applier.CurrentAvatarId, productId, StringComparison.Ordinal);
            }
            finally
            {
                suppressEchoDepth--;
            }
        }

        /// <summary>
        /// Binds the component that owns the local authoritative player_state transport.
        /// Called by DedicatedRemotePlayerViewController after the local player is spawned
        /// and on every dedicated authentication/rebind.
        /// </summary>
        public void BindLocalPublisher(ILocalAvatarPublisher publisher)
        {
            localPublisher = publisher;
            localPublisherBehaviour = publisher as MonoBehaviour;
        }

        /// <summary>
        /// Commits a local selection and syncs it to the network.
        /// For remote players this is a no-op (with a warning) — they receive their
        /// selection from the network and must not overwrite it locally.
        /// </summary>
        public void CommitSelectedProductId(string productId, string revision = null)
        {
            if (string.IsNullOrWhiteSpace(productId)) return;
            string safeProductId = productId.Trim();

            ResolveRefs();

            if (applier != null && !applier.IsLocalPlayer)
            {
                Debug.LogWarning($"[AvatarIssue23] CommitSelectedProductId ignored for non-local player '{gameObject.name}'.");
                return;
            }

            string safeRevision = revision?.Trim() ?? string.Empty;

            if (!string.IsNullOrEmpty(lastSentProductId) &&
                string.Equals(lastSentProductId, safeProductId, StringComparison.Ordinal) &&
                string.Equals(lastSentProductRevision, safeRevision, StringComparison.Ordinal))
            {
                SelectedProductId = safeProductId;
                SelectedProductRevision = safeRevision;
                return;
            }

            SelectedProductId = safeProductId;
            SelectedProductRevision = safeRevision;

            lastSentProductId = safeProductId;
            lastSentProductRevision = SelectedProductRevision;

            PublishLocalAvatar();
            Debug.Log("PUBLISH id=" + safeProductId);
            Debug.Log($"[AvatarIssue23] SelectedProductId committed (local): {safeProductId} rev={SelectedProductRevision}");
        }

        /// <summary>
        /// Applies a remote selection: tries a local (entry/cache) visual apply first;
        /// when the product is not available locally and the ID is a Meta3D product ID
        /// (numeric), downloads it via the deterministic
        /// {base}/v1/avatars/{id}/download endpoint and applies it through AvatarApplyService.
        /// </summary>
        public void ApplyRemoteAvatarSelection(string productId, string revision)
        {
            if (string.IsNullOrWhiteSpace(productId)) return;
            ResolveRefs();

            // Ownership validation: remote selections must never be applied to the local
            // player. A mis-wired remote view must not overwrite the local selection.
            if (applier != null && applier.IsLocalPlayer)
            {
                Debug.LogWarning($"[AvatarIssue23] Remote avatar selection ignored for local player '{gameObject.name}'.");
                return;
            }

            string safeProductId = productId.Trim();
            string safeRevision = revision?.Trim() ?? string.Empty;
            if (IsRedundantRemoteSelection(safeProductId, safeRevision))
                return;

            // A repeated snapshot for the same in-flight selection must not invalidate
            // the generation that owns its download.
            if (string.Equals(safeProductId, inFlightProductId, StringComparison.Ordinal) &&
                string.Equals(safeRevision, inFlightProductRevision, StringComparison.Ordinal) &&
                remoteApplyTask != null && !remoteApplyTask.IsCompleted)
                return;

            Task<bool> previousApply = remoteApplyTask;
            if (remoteApplyCts != null)
            {
                try { remoteApplyCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            int generation = ++remoteApplyGeneration;
            var operationCts = new CancellationTokenSource();
            remoteApplyCts = operationCts;
            inFlightProductId = safeProductId;
            inFlightProductRevision = safeRevision;
            remoteApplyTask = DownloadAndApplyRemoteAvatarAsync(
                safeProductId, safeRevision, generation, previousApply, operationCts);
        }

        ///* Meta3D product IDs are numeric strings (e.g. "1422"); skin codes are not.
        static bool IsMeta3dProductId(string productId)
        {
            for (int i = 0; i < productId.Length; i++)
            {
                if (!char.IsDigit(productId[i])) return false;
            }
            return productId.Length > 0;
        }

        void ClearRemoteDownloadInFlight()
        {
            inFlightProductId = null;
            inFlightProductRevision = null;
        }

        async Task<bool> DownloadAndApplyRemoteAvatarAsync(
            string productId,
            string safeRevision,
            int generation,
            Task<bool> previousApply,
            CancellationTokenSource operationCts)
        {
            CancellationToken ct = operationCts.Token;
            try
            {
                // AvatarApplyService intentionally rejects concurrent applies per player.
                // Wait for the superseded request to release that per-player lock before
                // starting the latest selection.
                if (previousApply != null)
                    await previousApply;

                ct.ThrowIfCancellationRequested();
                if (generation != remoteApplyGeneration) return false;

                if (ApplyRemoteVisualOnly(productId, safeRevision))
                {
                    NotifyRemoteSelectionReceived(productId, safeRevision);
                    return true;
                }

                // Not available locally. Only Meta3D product IDs (numeric) can be downloaded;
                // legacy skin codes are expected to be registered as visual entries.
                if (!IsMeta3dProductId(productId))
                {
                    Debug.Log("FAIL id=" + productId + " reason=no_local_visual");
                    Debug.LogWarning($"[AvatarIssue23] Remote avatar '{productId}' has no local visual and is not a Meta3D product ID; keeping the current visual.");
                    return false;
                }

                string downloadUrl = ResolveRemoteDownloadUrl(productId);
                if (string.IsNullOrEmpty(downloadUrl))
                {
                    Debug.Log("FAIL id=" + productId + " reason=download_url_unresolved");
                    Debug.LogWarning($"[AvatarIssue23] Remote avatar '{productId}' could not be resolved to a download URL (no Model3dAvatarConfig?); keeping the current visual.");
                    return false;
                }

                bool applied = await ApplyRemoteAvatarAsync(productId, downloadUrl, safeRevision, ct);
                if (!applied)
                {
                    Debug.Log("FAIL id=" + productId + " reason=remote_apply_failed");
                    Debug.LogWarning($"[AvatarIssue23] Remote download/apply for '{productId}' did not complete; keeping the current visual.");
                }
                return applied;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                Debug.Log("FAIL id=" + productId + " reason=" + ex.Message);
                Debug.LogWarning($"[AvatarIssue23] Remote download/apply for '{productId}' failed: {ex.Message}");
                return false;
            }
            finally
            {
                if (ReferenceEquals(remoteApplyCts, operationCts))
                {
                    remoteApplyCts = null;
                    remoteApplyTask = null;
                    ClearRemoteDownloadInFlight();
                }
                operationCts.Dispose();
            }
        }

        ///* Shared production cache folder: the same folder the SkinAvatar selector writes to.
        static string ResolveSharedAvatarCacheFolderName()
        {
            SkinAvatarConfig config = SkinAvatarConfig.Resolve();
            return config != null ? config.CacheFolderName : null;
        }

        ///* Deterministic Meta3D download endpoint {baseUrl}/v1/avatars/{id}/download.
        string ResolveRemoteDownloadUrl(string productId)
        {
            Model3dAvatarConfig config = Model3dAvatarConfig.Resolve();
            if (config == null) return null;
            var client = new Meta3dAvatarApiClient(config.baseUrl, null, config.requestTimeoutSeconds);
            return client.BuildAvatarDownloadUrl(productId);
        }

        public async Task<bool> ApplyRemoteAvatarAsync(
            string productId,
            string downloadUrl = null,
            string version = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(productId))
                return false;

            ResolveRefs();
            if (applier != null && applier.IsLocalPlayer)
            {
                Debug.LogWarning($"[AvatarIssue23] Remote avatar apply ignored for local player '{gameObject.name}'.");
                return false;
            }

            string safeProductId = productId.Trim();
            string safeRevision = version?.Trim() ?? string.Empty;
            if (IsRedundantRemoteSelection(safeProductId, safeRevision))
                return true;

            int myGeneration = ++remoteApplyGeneration;

            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                bool appliedLocally = ApplyRemoteVisualOnly(safeProductId, safeRevision);
                if (appliedLocally)
                    NotifyRemoteSelectionReceived(safeProductId, safeRevision);
                return appliedLocally;
            }

            suppressEchoDepth++;
            try
            {
                // Issue #23: remote downloads share the production SkinAvatar cache
                // folder (SkinAvatarCache). Using the legacy "AvatarCache" folder made
                // the same product download twice (local selection + remote peers) and
                // bypassed the SkinAvatar cache invariants.
                bool applied = await AvatarApplyService.ApplyAsync(
                    gameObject,
                    safeProductId,
                    safeRevision,
                    downloadUrl,
                    ResolveSharedAvatarCacheFolderName(),
                    ct);

                // A newer remote apply started while this one was in flight.
                // Abandon commit — the newer request owns the selection.
                if (myGeneration != remoteApplyGeneration)
                {
                    Debug.Log($"[AvatarIssue23] Remote apply for '{safeProductId}' superseded by a newer request; skipping commit.");
                    return false;
                }

                if (!applied)
                    return false;

                SelectedProductId = safeProductId;
                SelectedProductRevision = safeRevision;
                lastSentProductId = safeProductId;
                lastSentProductRevision = safeRevision;
                NotifyRemoteSelectionReceived(safeProductId, safeRevision);
                return true;
            }
            finally
            {
                suppressEchoDepth--;
            }
        }

        bool ApplyRemoteVisualOnly(string productId, string safeRevision)
        {
            suppressEchoDepth++;
            try
            {
                applier?.ApplyAvatar(productId, savePersisted: false);

                if (applier == null || !string.Equals(applier.CurrentAvatarId, productId, StringComparison.Ordinal))
                    return false;

                SelectedProductId = productId;
                SelectedProductRevision = safeRevision;
                lastSentProductId = productId;
                lastSentProductRevision = safeRevision;
                return true;
            }
            finally
            {
                suppressEchoDepth--;
            }
        }

        bool IsRedundantRemoteSelection(string productId, string safeRevision)
        {
            return string.Equals(productId, SelectedProductId, StringComparison.Ordinal) &&
                   string.Equals(safeRevision, SelectedProductRevision, StringComparison.Ordinal);
        }

        ILocalAvatarPublisher ResolveLocalPublisher()
        {
            if (localPublisherBehaviour != null) return localPublisher;

            MonoBehaviour[] behaviours = FindObjectsOfType<MonoBehaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                if (behaviours[i] is ILocalAvatarPublisher publisher)
                {
                    localPublisher = publisher;
                    localPublisherBehaviour = behaviours[i];
                    return publisher;
                }
            }

            return null;
        }

        //* This is only called for the local player. Remote selections never publish.
        void PublishLocalAvatar(bool forceSnapshot = false)
        {
            if (applier != null && !applier.IsLocalPlayer) return;
            if (string.IsNullOrEmpty(SelectedProductId)) return;

            lastSentProductId = SelectedProductId;
            lastSentProductRevision = SelectedProductRevision;

            ILocalAvatarPublisher publisher = ResolveLocalPublisher();
            if (publisher != null)
            {
                publisher.PublishLocalAvatar(SelectedProductId, SelectedProductRevision);
                return;
            }

            // Compatibility fallback for scenes/tests that still initialize the
            // prefab-level sender instead of the dedicated view controller.
            movementSender?.SetAvatarId(SelectedProductId, SelectedProductRevision);
            if (forceSnapshot) _ = movementSender?.ForceSendSnapshotAsync();
        }

        void Awake()
        {
            ResolveRefs();
        }

        void OnEnable()
        {
            ResolveRefs();

            if (applier != null) applier.OnAvatarApplied += HandleAvatarApplied;

            // Only the local player can seed a selection from the applier. A remote
            // player's state comes strictly from network player_state messages.
            if (applier != null && applier.IsLocalPlayer && !string.IsNullOrEmpty(applier.CurrentAvatarId))
            {
                lastSentProductId = applier.CurrentAvatarId;
                SelectedProductId = applier.CurrentAvatarId;
                if (movementSender != null && !string.IsNullOrWhiteSpace(movementSender.AvatarRevision))
                {
                    SelectedProductRevision = movementSender.AvatarRevision.Trim();
                }
                lastSentProductRevision = SelectedProductRevision;
                PublishLocalAvatar(forceSnapshot: true);
            }
        }

        void OnDisable()
        {
            if (applier != null) applier.OnAvatarApplied -= HandleAvatarApplied;

            // Cancel any in-flight remote download/apply for this (possibly remote) player.
            if (remoteApplyCts != null)
            {
                try { remoteApplyCts.Cancel(); } catch (ObjectDisposedException) { }
            }
            ClearRemoteDownloadInFlight();
        }

        void OnDestroy()
        {
            if (remoteApplyCts != null)
            {
                try { remoteApplyCts.Cancel(); } catch (ObjectDisposedException) { }
                remoteApplyCts = null;
            }
        }

        void HandleAvatarApplied(string avatarId)
        {
            if (suppressEchoDepth > 0) return;

            if (string.Equals(avatarId, lastSentProductId, StringComparison.Ordinal) &&
                string.Equals(SelectedProductRevision, lastSentProductRevision, StringComparison.Ordinal))
                return;

            lastSentProductId = avatarId;
            SelectedProductId = avatarId;
            lastSentProductRevision = SelectedProductRevision;
            PublishLocalAvatar();
        }

        void NotifyRemoteSelectionReceived(string productId, string safeRevision)
        {
            HideRemoteCapsuleWhenModelReady(productId);
            Debug.Log("REMOTE_APPLY id=" + productId);

            if (AvatarValidationSyncHook.CorrelationEnabled)
            {
                Debug.Log("[AvatarValidationSyncHook] remote_selection_committed" +
                          AvatarValidationSyncHook.CorrelationSuffix(
                              avatarId: productId,
                              avatarRev: safeRevision,
                              extra: "visualAvatarId=" + AvatarValidationSyncHook.FormatValue(applier != null ? applier.CurrentAvatarId : null) +
                                     " | isLocalPlayer=" + (applier != null && applier.IsLocalPlayer) +
                                     " | selectionObject=" + gameObject.name));
            }

            var handlers = RemoteAvatarSelectionReceived;
            if (handlers == null) return;

            foreach (Action<string, string> handler in handlers.GetInvocationList())
            {
                try { handler(productId, safeRevision); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        /// <summary>
        /// Remote players start with the prefab's placeholder capsule/model. Once the
        /// remote model is actually live under Visual/SkinAvatar/Avatar_&lt;id&gt;, hide
        /// any leftover capsule/fallback or pink (missing-shader) placeholder renderers
        /// that belong to the remote player.
        /// </summary>
        void HideRemoteCapsuleWhenModelReady(string productId)
        {
            if (string.IsNullOrWhiteSpace(productId)) return;

            Transform visual = applier != null && applier.VisualRoot != null ? applier.VisualRoot : transform;
            Transform container = FindDeepChild(visual, "SkinAvatar");
            if (container == null) return;

            Transform appliedModel = FindDeepChild(container, "Avatar_" + productId);
            if (appliedModel == null || !appliedModel.gameObject.activeInHierarchy) return;

            Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || renderer.transform == null) continue;
                if (renderer.transform == appliedModel || renderer.transform.IsChildOf(appliedModel)) continue;

                GameObject go = renderer.gameObject;
                bool looksLikeCapsule =
                    go.name.IndexOf("capsule", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    string.Equals(go.name, "Cube", StringComparison.OrdinalIgnoreCase) ||
                    go.name.StartsWith("Fallback", StringComparison.OrdinalIgnoreCase);

                if (appliedModel.IsChildOf(renderer.transform)) continue;

                bool pinkPlaceholder = false;
                Material shared = renderer.sharedMaterial;
                if (shared == null || shared.shader == null ||
                    shared.shader.name.IndexOf("InternalErrorShader", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    shared.name.IndexOf("InternalError", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    pinkPlaceholder = true;
                }

                if ((looksLikeCapsule || pinkPlaceholder) && go.activeSelf)
                    go.SetActive(false);
            }
        }

        static Transform FindDeepChild(Transform parent, string name)
        {
            if (parent == null || string.IsNullOrEmpty(name)) return null;

            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child == null) continue;
                if (string.Equals(child.name, name, StringComparison.Ordinal)) return child;
            }

            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child == null) continue;
                Transform found = FindDeepChild(child, name);
                if (found != null) return found;
            }

            return null;
        }
    }
}