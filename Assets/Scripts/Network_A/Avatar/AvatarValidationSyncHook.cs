using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Network_A.DedicatedGameServer.Client;
using Network_A.Tests.Realtime;
using UnityEngine;

namespace Network_A.Avatar
{
    /// <summary>
    /// Validation-only, environment-gated harness for multiplayer avatar sync tests.
    /// It is completely inert unless METAVERSE_VALIDATION_CLIENT_HOOK is set for a client
    /// process. It only uses existing production avatar/apply/network paths:
    ///   product details API -> AvatarApplyService.ApplyWithResultAsync ->
    ///   MetaAvatarNetSync.CommitSelectedProductId -> existing player_state sender.
    /// It also opens a short, explicit window where outgoing player_state messages carry
    /// empty then omitted avatarId/avatarRev so preservation can be verified end-to-end.
    /// </summary>
    [DisallowMultipleComponent]
    public class AvatarValidationSyncHook : MonoBehaviour
    {
        public enum AvatarFieldMode
        {
            None,
            Empty,
            Omitted
        }

        private static readonly string TestRunIdValue = ReadEnv("METAVERSE_VALIDATION_TEST_RUN_ID");
        private static readonly int ClientProcessIdValue = ResolveProcessId();
        private static float staticEmptyWindowStart = -1f;
        private static float staticEmptyWindowEnd = -1f;

        private enum Phase
        {
            WaitReady,
            WaitDelay,
            Applying,
            WaitEmptyWindow,
            EmptyWindow,
            Done
        }

        private Phase phase = Phase.WaitReady;
        private string followupProductId = string.Empty;
        private string followupRevisionOverride = string.Empty;
        private float followupDelaySeconds = 8f;
        private float emptyFieldsDelaySeconds = 4f;
        private float emptyFieldsDurationSeconds = 12f;
        private float phaseStartTime;
        private float nextProbeTime;
        private float nextEmptyWindowStartTime = -1f;
        private bool contextLogged;
        private AvatarFieldMode lastLoggedOutgoingMode = AvatarFieldMode.None;

        public static bool CorrelationEnabled
        {
            get { return !string.IsNullOrEmpty(TestRunIdValue); }
        }

        public static string TestRunId
        {
            get { return TestRunIdValue ?? string.Empty; }
        }

        public static int ClientProcessId
        {
            get { return ClientProcessIdValue; }
        }

        public static AvatarFieldMode OutgoingAvatarFieldMode
        {
            get
            {
                if (staticEmptyWindowStart < 0f) return AvatarFieldMode.None;

                float now = Time.unscaledTime;
                if (now < staticEmptyWindowStart || now >= staticEmptyWindowEnd)
                    return AvatarFieldMode.None;

                float halfDuration = Mathf.Max(0f, (staticEmptyWindowEnd - staticEmptyWindowStart) * 0.5f);
                return now < staticEmptyWindowStart + halfDuration
                    ? AvatarFieldMode.Empty
                    : AvatarFieldMode.Omitted;
            }
        }

        public static string CorrelationSuffix(
            string playerId = null,
            string roomId = null,
            string sequence = null,
            string avatarId = null,
            string avatarRev = null,
            string extra = null)
        {
            if (!CorrelationEnabled) return string.Empty;

            string suffix = " | testRunId=" + TestRunIdValue +
                            " | clientProcessId=" + ClientProcessIdValue;

            if (!string.IsNullOrEmpty(playerId)) suffix += " | playerId=" + playerId;
            if (!string.IsNullOrEmpty(roomId)) suffix += " | roomId=" + roomId;
            if (!string.IsNullOrEmpty(sequence)) suffix += " | sequence=" + sequence;

            if (avatarId != null) suffix += " | avatarId=" + FormatValue(avatarId);
            if (avatarRev != null) suffix += " | avatarRev=" + FormatValue(avatarRev);
            if (!string.IsNullOrEmpty(extra)) suffix += " | " + extra;

            return suffix;
        }

        public static string FormatValue(string value)
        {
            return string.IsNullOrEmpty(value) ? "<empty>" : value;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (string.IsNullOrWhiteSpace(ReadEnv("METAVERSE_VALIDATION_CLIENT_HOOK"))) return;
            if (string.IsNullOrWhiteSpace(ReadEnv("METAVERSE_VALIDATION_FOLLOWUP_AVATAR_ID"))) return;
            if (FindObjectOfType<AvatarValidationSyncHook>() != null) return;

            GameObject host = new GameObject("AvatarValidationSyncHook");
            DontDestroyOnLoad(host);
            host.AddComponent<AvatarValidationSyncHook>();
        }

        private void Awake()
        {
            followupProductId = ReadEnv("METAVERSE_VALIDATION_FOLLOWUP_AVATAR_ID");
            followupRevisionOverride = ReadEnv("METAVERSE_VALIDATION_FOLLOWUP_AVATAR_REV");
            followupDelaySeconds = ReadFloatEnv("METAVERSE_VALIDATION_FOLLOWUP_DELAY_SECONDS", 8f);
            emptyFieldsDelaySeconds = ReadFloatEnv("METAVERSE_VALIDATION_EMPTY_FIELDS_DELAY_SECONDS", 4f);
            emptyFieldsDurationSeconds = ReadFloatEnv("METAVERSE_VALIDATION_EMPTY_FIELDS_DURATION_SECONDS", 12f);

            if (string.IsNullOrWhiteSpace(followupProductId))
            {
                enabled = false;
                return;
            }

            Debug.Log("[AvatarValidationSyncHook] armed | testRunId=" + FormatValue(TestRunIdValue) +
                      " | clientProcessId=" + ClientProcessIdValue +
                      " | followupProductId=" + followupProductId +
                      " | followupRevisionOverride=" + FormatValue(followupRevisionOverride) +
                      " | followupDelaySeconds=" + followupDelaySeconds.ToString("F1", CultureInfo.InvariantCulture) +
                      " | emptyFieldsDelaySeconds=" + emptyFieldsDelaySeconds.ToString("F1", CultureInfo.InvariantCulture) +
                      " | emptyFieldsDurationSeconds=" + emptyFieldsDurationSeconds.ToString("F1", CultureInfo.InvariantCulture));
        }

        private void Update()
        {
            if (phase == Phase.Done) return;
            if (Time.unscaledTime < nextProbeTime) return;
            nextProbeTime = Time.unscaledTime + 0.1f;

            DedicatedGameServerWsClient wsClient = DedicatedGameServerWsClient.Instance;
            if (wsClient == null) wsClient = FindObjectOfType<DedicatedGameServerWsClient>(true);
            if (wsClient == null || !wsClient.IsConnected || !wsClient.IsAuthenticated) return;

            switch (phase)
            {
                case Phase.WaitReady:
                {
                    G7ThreeDModeController modeController = FindObjectOfType<G7ThreeDModeController>(true);
                    Transform localTransform = modeController != null ? modeController.GetLocalPlayerTransform() : null;
                    if (localTransform == null) return;

                    DedicatedRemotePlayerStateReceiver receiver = FindObjectOfType<DedicatedRemotePlayerStateReceiver>(true);
                    if (receiver == null || receiver.RemotePlayerCount < 1) return;

                    if (!contextLogged)
                    {
                        contextLogged = true;
                        Debug.Log("[AvatarValidationSyncHook] context" +
                                  CorrelationSuffix(
                                      playerId: wsClient.PlayerId,
                                      roomId: wsClient.RoomId,
                                      extra: "userId=" + wsClient.UserId + " | serverId=" + wsClient.ServerId + " | remoteCount=" + receiver.RemotePlayerCount));
                    }

                    phase = Phase.WaitDelay;
                    phaseStartTime = Time.unscaledTime;
                    Debug.Log("[AvatarValidationSyncHook] followup_scheduled" +
                              CorrelationSuffix(
                                  playerId: wsClient.PlayerId,
                                  roomId: wsClient.RoomId,
                                  avatarId: followupProductId,
                                  avatarRev: followupRevisionOverride,
                                  extra: "delaySeconds=" + followupDelaySeconds.ToString("F1", CultureInfo.InvariantCulture)));
                    break;
                }

                case Phase.WaitDelay:
                {
                    G7ThreeDModeController modeController = FindObjectOfType<G7ThreeDModeController>(true);
                    Transform localTransform = modeController != null ? modeController.GetLocalPlayerTransform() : null;
                    if (localTransform == null) return;
                    if (Time.unscaledTime - phaseStartTime < followupDelaySeconds) return;

                    phase = Phase.Applying;
                    _ = RunFollowupAsync(wsClient, localTransform.gameObject);
                    break;
                }

                case Phase.WaitEmptyWindow:
                {
                    if (Time.unscaledTime < nextEmptyWindowStartTime) return;

                    staticEmptyWindowStart = Time.unscaledTime;
                    staticEmptyWindowEnd = staticEmptyWindowStart + emptyFieldsDurationSeconds;
                    lastLoggedOutgoingMode = AvatarFieldMode.None;
                    phase = Phase.EmptyWindow;
                    Debug.Log("[AvatarValidationSyncHook] empty_avatar_fields_window_start" +
                              CorrelationSuffix(
                                  playerId: wsClient.PlayerId,
                                  roomId: wsClient.RoomId,
                                  extra: "durationSeconds=" + emptyFieldsDurationSeconds.ToString("F1", CultureInfo.InvariantCulture) +
                                         " | halfPhaseSeconds=" + (emptyFieldsDurationSeconds * 0.5f).ToString("F1", CultureInfo.InvariantCulture)));
                    break;
                }

                case Phase.EmptyWindow:
                {
                    AvatarFieldMode mode = OutgoingAvatarFieldMode;
                    if (mode != AvatarFieldMode.None && mode != lastLoggedOutgoingMode)
                    {
                        lastLoggedOutgoingMode = mode;
                        Debug.Log("[AvatarValidationSyncHook] outgoing_avatar_fields_mode" +
                                  CorrelationSuffix(
                                      playerId: wsClient.PlayerId,
                                      roomId: wsClient.RoomId,
                                      extra: "avatarFieldMode=" + mode +
                                             " | sendsEmptyStrings=" + (mode == AvatarFieldMode.Empty) +
                                             " | omitsFields=" + (mode == AvatarFieldMode.Omitted)));
                    }

                    if (Time.unscaledTime < staticEmptyWindowEnd) return;

                    staticEmptyWindowStart = -1f;
                    staticEmptyWindowEnd = -1f;
                    lastLoggedOutgoingMode = AvatarFieldMode.None;
                    phase = Phase.Done;
                    Debug.Log("[AvatarValidationSyncHook] empty_avatar_fields_window_end" +
                              CorrelationSuffix(
                                  playerId: wsClient.PlayerId,
                                  roomId: wsClient.RoomId,
                                  extra: "normalAvatarFieldsRestored=True"));
                    LogSelectionSnapshot(wsClient, "post_empty_window");
                    break;
                }
            }
        }

        private async Task RunFollowupAsync(DedicatedGameServerWsClient wsClient, GameObject localPlayer)
        {
            string productId = followupProductId.Trim();
            string detailsVersion = string.Empty;
            string version = string.Empty;
            string downloadUrl = string.Empty;
            string detailsSource = "none";

            Debug.Log("[AvatarValidationSyncHook] followup_start" +
                      CorrelationSuffix(
                          playerId: wsClient != null ? wsClient.PlayerId : null,
                          roomId: wsClient != null ? wsClient.RoomId : null,
                          avatarId: productId,
                          avatarRev: followupRevisionOverride));

            try
            {
                Model3dAvatarConfig modelConfig = Model3dAvatarConfig.Resolve();
                string baseUrl = modelConfig != null ? modelConfig.baseUrl : null;
                int timeoutSeconds = modelConfig != null ? modelConfig.requestTimeoutSeconds : 30;
                Meta3dAvatarApiClient apiClient = new Meta3dAvatarApiClient(baseUrl, null, timeoutSeconds);
                downloadUrl = apiClient.BuildAvatarDownloadUrl(productId);

                ApiResult<Meta3dAvatarDetailData> details = await apiClient.GetAvatarDetailAsync(productId, CancellationToken.None);
                if (details.Success && details.Data != null &&
                    !string.IsNullOrWhiteSpace(details.Data.id) &&
                    string.Equals(details.Data.id.Trim(), productId, StringComparison.Ordinal))
                {
                    detailsVersion = string.IsNullOrWhiteSpace(details.Data.format) ? string.Empty : details.Data.format.Trim();
                    detailsSource = "product_details_api";
                }
                else
                {
                    string reason = string.IsNullOrWhiteSpace(details.Message) ? "details_unavailable" : details.Message;
                    detailsSource = "deterministic_url_fallback";
                    Debug.LogWarning("[AvatarValidationSyncHook] product details unavailable; using deterministic download URL" +
                                     CorrelationSuffix(
                                         playerId: wsClient != null ? wsClient.PlayerId : null,
                                         roomId: wsClient != null ? wsClient.RoomId : null,
                                         avatarId: productId,
                                         avatarRev: followupRevisionOverride,
                                         extra: "reason=" + reason.Replace(' ', '_')));
                }

                version = !string.IsNullOrEmpty(followupRevisionOverride)
                    ? followupRevisionOverride
                    : detailsVersion;

                if (localPlayer == null)
                {
                    Debug.LogError("[AvatarValidationSyncHook] followup_failed | reason=local_player_unavailable" +
                                   CorrelationSuffix(avatarId: productId, avatarRev: version));
                    phase = Phase.Done;
                    return;
                }

                SkinAvatarConfig skinConfig = SkinAvatarConfig.Resolve();
                string cacheFolderName = skinConfig != null ? skinConfig.CacheFolderName : null;

                AvatarApplyService.ApplyResult applyResult = await AvatarApplyService.ApplyWithResultAsync(
                    localPlayer,
                    productId,
                    version,
                    downloadUrl,
                    cacheFolderName,
                    CancellationToken.None);

                Debug.Log("[AvatarValidationSyncHook] followup_apply" +
                          CorrelationSuffix(
                              playerId: wsClient != null ? wsClient.PlayerId : null,
                              roomId: wsClient != null ? wsClient.RoomId : null,
                              avatarId: productId,
                              avatarRev: version,
                              extra: "success=" + (applyResult.Success) +
                                     " | stage=" + applyResult.Stage +
                                     " | detailsSource=" + detailsSource +
                                     " | detailsVersion=" + FormatValue(detailsVersion) +
                                     " | error=" + (string.IsNullOrEmpty(applyResult.Error) ? "<none>" : applyResult.Error)));

                if (!applyResult.Success)
                {
                    phase = Phase.Done;
                    return;
                }

                MetaAvatarNetSync netSync = localPlayer.GetComponent<MetaAvatarNetSync>();
                if (netSync == null) netSync = localPlayer.GetComponentInChildren<MetaAvatarNetSync>(true);
                if (netSync == null)
                {
                    Debug.LogError("[AvatarValidationSyncHook] followup_failed | reason=metavatar_net_sync_missing" +
                                   CorrelationSuffix(avatarId: productId, avatarRev: version));
                    phase = Phase.Done;
                    return;
                }

                netSync.CommitSelectedProductId(productId, version);
                Debug.Log("[AvatarValidationSyncHook] followup_committed" +
                          CorrelationSuffix(
                              playerId: wsClient != null ? wsClient.PlayerId : null,
                              roomId: wsClient != null ? wsClient.RoomId : null,
                              avatarId: productId,
                              avatarRev: version,
                              extra: "localSelectedProductId=" + FormatValue(netSync.SelectedProductId) +
                                     " | localSelectedProductRevision=" + FormatValue(netSync.SelectedProductRevision)));

                nextEmptyWindowStartTime = Time.unscaledTime + emptyFieldsDelaySeconds;
                phase = Phase.WaitEmptyWindow;
            }
            catch (Exception ex)
            {
                Debug.LogError("[AvatarValidationSyncHook] followup_exception | " + ex.GetType().Name + ": " + ex.Message +
                               CorrelationSuffix(avatarId: productId, avatarRev: version));
                phase = Phase.Done;
            }
        }

        private void LogSelectionSnapshot(DedicatedGameServerWsClient wsClient, string label)
        {
            string localPlayerId = wsClient != null ? wsClient.PlayerId : null;
            string roomId = wsClient != null ? wsClient.RoomId : null;
            MetaAvatarNetSync[] all = FindObjectsOfType<MetaAvatarNetSync>(true);
            int logged = 0;

            for (int i = 0; i < all.Length; i++)
            {
                MetaAvatarNetSync netSync = all[i];
                if (netSync == null) continue;

                MetaAvatarApplier applier = netSync.GetComponent<MetaAvatarApplier>();
                if (applier == null) applier = netSync.GetComponentInChildren<MetaAvatarApplier>(true);
                bool isLocal = applier != null && applier.IsLocalPlayer;

                Debug.Log("[AvatarValidationSyncHook] " + label +
                          CorrelationSuffix(
                              playerId: localPlayerId,
                              roomId: roomId,
                              avatarId: netSync.SelectedProductId,
                              avatarRev: netSync.SelectedProductRevision,
                              extra: "selectionOwner=" + (isLocal ? "local" : "remote") +
                                     " | visualAvatarId=" + FormatValue(applier != null ? applier.CurrentAvatarId : null) +
                                     " | selectionObject=" + netSync.gameObject.name));
                logged++;
            }

            Debug.Log("[AvatarValidationSyncHook] " + label + "_summary" +
                      CorrelationSuffix(
                          playerId: localPlayerId,
                          roomId: roomId,
                          extra: "netSyncCount=" + logged));
        }

        private static string ReadEnv(string key)
        {
            string value = Environment.GetEnvironmentVariable(key);
            return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
        }

        private static float ReadFloatEnv(string key, float fallback)
        {
            string raw = ReadEnv(key);
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                return Mathf.Max(0f, parsed);
            return fallback;
        }

        private static int ResolveProcessId()
        {
            try { return System.Diagnostics.Process.GetCurrentProcess().Id; }
            catch { return 0; }
        }
    }
}
