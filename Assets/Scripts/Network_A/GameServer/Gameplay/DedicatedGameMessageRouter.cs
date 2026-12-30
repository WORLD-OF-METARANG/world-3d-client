using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Network_A.GameServer.Players;
using Network_A.GameServer.Protocol;
using Network_A.GameServer.WebSocket;
using Network_A.Realtime.Protocol;
using UnityEngine;

namespace Network_A.GameServer.Gameplay
{
    public class DedicatedGameMessageRouter : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private DedicatedWebSocketServer webSocketServer;
        [SerializeField] private DedicatedPlayerRegistry playerRegistry;
        [SerializeField] private DedicatedPlayerStateStore playerStateStore;
        [SerializeField] private MetaverseSpawnNetworkBridge spawnNetworkBridge;
        [SerializeField] private MetaverseNetworkRpcBridge rpcNetworkBridge;
        [SerializeField] private MetaverseNetworkStateSyncBridge stateSyncBridge;
        [SerializeField] private MetaverseNetworkOwnershipBridge ownershipBridge;
        [SerializeField] private MetaverseNetworkPlayerMovementBridge playerMovementBridge;

        [Header("Rules")]
        [SerializeField] private bool sendStateAckToSender = true;
        [SerializeField] private bool broadcastStateToSender = false;
        [SerializeField] private bool broadcastPresenceEvents = true;
        [SerializeField] private bool dedupePlayerStateMessages = true;
        [SerializeField] private bool logDuplicatePlayerStateMessages = false;
        [SerializeField] private bool logPlayerStateMessages = true;

        [Header("Mirror-Like RPC Route")]
        [SerializeField] private bool logNetworkCommandMessages = true;
        [SerializeField] private bool logNetworkCommandRejects = true;
        [SerializeField] private bool useRpcBridgeRejectReasonForCommandErrors = true;

        [Header("Debug")]
        [SerializeField] private bool logMessageFormat = true;

        [Header("Bridge Discovery")]
        [SerializeField] private float bridgeDiscoveryIntervalSeconds = 1.5f;

        private FieldInfo connectionsField;
        private static readonly bool validationServerTrace =
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("METAVERSE_VALIDATION_SERVER_TRACE"));
        private bool eventsSubscribed;
        private MetaverseSpawnNetworkBridge subscribedSpawnNetworkBridge;
        private MetaverseNetworkRpcBridge subscribedRpcNetworkBridge;
        private MetaverseNetworkStateSyncBridge subscribedStateSyncBridge;
        private MetaverseNetworkOwnershipBridge subscribedOwnershipBridge;
        private bool attemptedSpawnBridgeAutoInstall;
        private bool loggedSpawnBridgeSubscription;
        private float nextBridgeDiscoveryTimeUnscaled;
        private bool bridgeDiscoveryForced = true;
        private int bridgeDiscoveryAttemptCount;
        private int bridgeGlobalFindOperationCount;
        private int bridgeDiscoverySuccessCount;
        private int bridgeDiscoveryFailureCount;
        private float lastBridgeDiscoveryAttemptTimeUnscaled = -1f;
        private float lastBridgeDiscoveryIntervalSeconds;
        private readonly ConcurrentDictionary<string, long> dict_lastStateSequenceByConnectionId =
            new ConcurrentDictionary<string, long>();

        public int BridgeDiscoveryAttemptCount => bridgeDiscoveryAttemptCount;
        public int BridgeGlobalFindOperationCount => bridgeGlobalFindOperationCount;
        public int BridgeDiscoverySuccessCount => bridgeDiscoverySuccessCount;
        public int BridgeDiscoveryFailureCount => bridgeDiscoveryFailureCount;
        public float LastBridgeDiscoveryIntervalSeconds => lastBridgeDiscoveryIntervalSeconds;
        public bool HasMissingBridgeReferences => AreBridgeReferencesMissing();

        private void Awake()
        {
            EnsureReferences();
            TryDiscoverBridges(force: true);
        }

        private void OnEnable()
        {
            EnsureReferences();
            Subscribe();
            TryDiscoverBridges(force: true);
        }

        private void Update()
        {
            if (!eventsSubscribed) return;
            if (!NeedsBridgeDiscovery()) return;
            if (!bridgeDiscoveryForced && Time.unscaledTime < nextBridgeDiscoveryTimeUnscaled) return;

            TryDiscoverBridges(force: bridgeDiscoveryForced);
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        [ContextMenu("Rebind Gameplay Router")]
        public void Rebind()
        {
            Unsubscribe();
            EnsureReferences();
            Subscribe();
            TryDiscoverBridges(force: true);

            Debug.Log("[DedicatedGameMessageRouter] Rebound | webSocketServer=" + BoolText(webSocketServer != null) +
                      " | playerRegistry=" + BoolText(playerRegistry != null) +
                      " | playerStateStore=" + BoolText(playerStateStore != null) +
                      " | spawnNetworkBridge=" + SpawnBridgeStatusText() +
                      " | rpcNetworkBridge=" + RpcBridgeStatusText() +
                      " | stateSyncBridge=" + StateSyncBridgeStatusText() +
                      " | ownershipBridge=" + OwnershipBridgeStatusText() +
                      " | playerMovementBridge=" + PlayerMovementBridgeStatusText());
        }

        private void EnsureReferences()
        {
            if (webSocketServer == null)
            {
                webSocketServer = GetComponent<DedicatedWebSocketServer>();
                if (webSocketServer == null) webSocketServer = GetComponentInChildren<DedicatedWebSocketServer>(true);
            }

            if (playerRegistry == null)
            {
                playerRegistry = GetComponent<DedicatedPlayerRegistry>();
                if (playerRegistry == null) playerRegistry = GetComponentInChildren<DedicatedPlayerRegistry>(true);
            }

            if (playerStateStore == null)
            {
                playerStateStore = GetComponent<DedicatedPlayerStateStore>();
                if (playerStateStore == null) playerStateStore = GetComponentInChildren<DedicatedPlayerStateStore>(true);
            }

            if (connectionsField == null)
            {
                connectionsField = typeof(DedicatedWebSocketServer).GetField(
                    "connections",
                    BindingFlags.Instance | BindingFlags.NonPublic);
            }
        }

        private bool AreBridgeReferencesMissing()
        {
            return spawnNetworkBridge == null ||
                   rpcNetworkBridge == null ||
                   stateSyncBridge == null ||
                   ownershipBridge == null ||
                   playerMovementBridge == null;
        }

        private bool NeedsBridgeDiscovery()
        {
            if (AreBridgeReferencesMissing()) return true;

            return (spawnNetworkBridge != null && subscribedSpawnNetworkBridge != spawnNetworkBridge) ||
                   (rpcNetworkBridge != null && subscribedRpcNetworkBridge != rpcNetworkBridge) ||
                   (stateSyncBridge != null && subscribedStateSyncBridge != stateSyncBridge) ||
                   (ownershipBridge != null && subscribedOwnershipBridge != ownershipBridge);
        }

        private void TryDiscoverBridges(bool force)
        {
            if (!force && !NeedsBridgeDiscovery()) return;
            if (!force && Time.unscaledTime < nextBridgeDiscoveryTimeUnscaled) return;

            float now = Time.unscaledTime;
            if (lastBridgeDiscoveryAttemptTimeUnscaled >= 0f)
            {
                lastBridgeDiscoveryIntervalSeconds = now - lastBridgeDiscoveryAttemptTimeUnscaled;
            }

            lastBridgeDiscoveryAttemptTimeUnscaled = now;
            bridgeDiscoveryAttemptCount++;
            bridgeDiscoveryForced = false;

            bool missingBefore = AreBridgeReferencesMissing();

            DiscoverBridgeReferences();

            bool missingAfter = AreBridgeReferencesMissing();
            if (!missingAfter)
            {
                bridgeDiscoverySuccessCount++;
            }
            else
            {
                bridgeDiscoveryFailureCount++;
                float interval = bridgeDiscoveryIntervalSeconds;
                if (interval < 0.1f) interval = 0.1f;
                nextBridgeDiscoveryTimeUnscaled = now + interval;
            }

            if (missingBefore || !missingAfter || force)
            {
                EnsureSpawnBridgeSubscription();
                EnsureRpcBridgeSubscription();
                EnsureStateSyncBridgeSubscription();
                EnsureOwnershipBridgeSubscription();
            }
        }

        private void DiscoverBridgeReferences()
        {
            FindSpawnNetworkBridge();
            FindRpcNetworkBridge();
            FindStateSyncBridge();
            FindOwnershipBridge();
            FindPlayerMovementBridge();

            if (AreBridgeReferencesMissing())
            {
                TryAutoInstallSpawnBridgeFromRuntimeConfig();
                if (AreBridgeReferencesMissing())
                {
                    FindSpawnNetworkBridge();
                    FindRpcNetworkBridge();
                    FindStateSyncBridge();
                    FindOwnershipBridge();
                    FindPlayerMovementBridge();
                }
            }
        }

        private void Subscribe()
        {
            if (eventsSubscribed) return;

            if (webSocketServer != null)
            {
                webSocketServer.TextMessageReceived -= HandleTextMessageReceived;
                webSocketServer.ClientDisconnected -= HandleClientDisconnected;
                webSocketServer.TextMessageReceived += HandleTextMessageReceived;
                webSocketServer.ClientDisconnected += HandleClientDisconnected;
            }

            if (playerRegistry != null)
            {
                playerRegistry.PlayerRegistered -= HandlePlayerRegistered;
                playerRegistry.PlayerRemoved -= HandlePlayerRemoved;
                playerRegistry.PlayerRegistered += HandlePlayerRegistered;
                playerRegistry.PlayerRemoved += HandlePlayerRemoved;
            }

            eventsSubscribed = true;
            EnsureSpawnBridgeSubscription();
            EnsureRpcBridgeSubscription();
            EnsureStateSyncBridgeSubscription();
            EnsureOwnershipBridgeSubscription();
        }


        //* این تابع رویداد بریج اسپاون را فقط یک بار به رُتر وصل می کند.
        private void EnsureSpawnBridgeSubscription()
        {
            if (!eventsSubscribed || spawnNetworkBridge == null) return;
            if (subscribedSpawnNetworkBridge == spawnNetworkBridge) return;

            if (subscribedSpawnNetworkBridge != null)
            {
                subscribedSpawnNetworkBridge.OutboundMessageReady -= HandleSpawnBridgeOutboundMessageReady;
            }

            spawnNetworkBridge.OutboundMessageReady -= HandleSpawnBridgeOutboundMessageReady;
            spawnNetworkBridge.OutboundMessageReady += HandleSpawnBridgeOutboundMessageReady;
            subscribedSpawnNetworkBridge = spawnNetworkBridge;

            if (!loggedSpawnBridgeSubscription)
            {
                loggedSpawnBridgeSubscription = true;
                Debug.Log("[DedicatedGameMessageRouter] Spawn bridge subscription ready | spawnNetworkBridge=OK");
            }
        }

        //* این تابع رویداد بریج کامند و آر پی سی را فقط یک بار به رُتر وصل می کند.
        private void EnsureRpcBridgeSubscription()
        {
            if (!eventsSubscribed || rpcNetworkBridge == null) return;
            if (subscribedRpcNetworkBridge == rpcNetworkBridge) return;

            if (subscribedRpcNetworkBridge != null)
            {
                subscribedRpcNetworkBridge.OutboundMessageReady -= HandleRpcBridgeOutboundMessageReady;
            }

            rpcNetworkBridge.OutboundMessageReady -= HandleRpcBridgeOutboundMessageReady;
            rpcNetworkBridge.OutboundMessageReady += HandleRpcBridgeOutboundMessageReady;
            subscribedRpcNetworkBridge = rpcNetworkBridge;

            Debug.Log("[DedicatedGameMessageRouter] RPC bridge subscription ready | rpcNetworkBridge=OK");
        }

        //* این تابع رویداد بریج سینک استیت را فقط یک بار به رُتر وصل می کند.
        private void EnsureStateSyncBridgeSubscription()
        {
            if (!eventsSubscribed || stateSyncBridge == null) return;
            if (subscribedStateSyncBridge == stateSyncBridge) return;

            if (subscribedStateSyncBridge != null)
            {
                subscribedStateSyncBridge.OutboundMessageReady -= HandleStateSyncBridgeOutboundMessageReady;
            }

            stateSyncBridge.OutboundMessageReady -= HandleStateSyncBridgeOutboundMessageReady;
            stateSyncBridge.OutboundMessageReady += HandleStateSyncBridgeOutboundMessageReady;
            subscribedStateSyncBridge = stateSyncBridge;

            Debug.Log("[DedicatedGameMessageRouter] StateSync bridge subscription ready | stateSyncBridge=OK");
        }

        //* این تابع رویداد بریج مالکیت را فقط یک بار به رُتر وصل می کند.
        private void EnsureOwnershipBridgeSubscription()
        {
            if (!eventsSubscribed || ownershipBridge == null) return;
            if (subscribedOwnershipBridge == ownershipBridge) return;

            if (subscribedOwnershipBridge != null)
            {
                subscribedOwnershipBridge.OutboundMessageReady -= HandleOwnershipBridgeOutboundMessageReady;
            }

            ownershipBridge.OutboundMessageReady -= HandleOwnershipBridgeOutboundMessageReady;
            ownershipBridge.OutboundMessageReady += HandleOwnershipBridgeOutboundMessageReady;
            subscribedOwnershipBridge = ownershipBridge;

            Debug.Log("[DedicatedGameMessageRouter] Ownership bridge subscription ready | ownershipBridge=OK");
        }

        //* این تابع بریج اسپاون را در صحنه پیدا می کند.
        private void FindSpawnNetworkBridge()
        {
            if (spawnNetworkBridge != null) return;

            spawnNetworkBridge = GetComponent<MetaverseSpawnNetworkBridge>();
            if (spawnNetworkBridge == null) spawnNetworkBridge = GetComponentInChildren<MetaverseSpawnNetworkBridge>(true);
            if (spawnNetworkBridge == null)
            {
                bridgeGlobalFindOperationCount++;
#if UNITY_2023_1_OR_NEWER
                spawnNetworkBridge = FindFirstObjectByType<MetaverseSpawnNetworkBridge>();
#else
                spawnNetworkBridge = FindObjectOfType<MetaverseSpawnNetworkBridge>();
#endif
            }
        }

        //* این تابع بریج کامند و آر پی سی را در صحنه پیدا می کند.
        private void FindRpcNetworkBridge()
        {
            if (rpcNetworkBridge != null) return;

            rpcNetworkBridge = GetComponent<MetaverseNetworkRpcBridge>();
            if (rpcNetworkBridge == null) rpcNetworkBridge = GetComponentInChildren<MetaverseNetworkRpcBridge>(true);
            if (rpcNetworkBridge == null)
            {
                bridgeGlobalFindOperationCount++;
#if UNITY_2023_1_OR_NEWER
                rpcNetworkBridge = FindFirstObjectByType<MetaverseNetworkRpcBridge>();
#else
                rpcNetworkBridge = FindObjectOfType<MetaverseNetworkRpcBridge>();
#endif
            }
        }

        //* این تابع بریج سینک استیت را در صحنه پیدا می کند.
        private void FindStateSyncBridge()
        {
            if (stateSyncBridge != null) return;

            stateSyncBridge = GetComponent<MetaverseNetworkStateSyncBridge>();
            if (stateSyncBridge == null) stateSyncBridge = GetComponentInChildren<MetaverseNetworkStateSyncBridge>(true);
            if (stateSyncBridge == null)
            {
                bridgeGlobalFindOperationCount++;
#if UNITY_2023_1_OR_NEWER
                stateSyncBridge = FindFirstObjectByType<MetaverseNetworkStateSyncBridge>();
#else
                stateSyncBridge = FindObjectOfType<MetaverseNetworkStateSyncBridge>();
#endif
            }
        }

        //* این تابع بریج مالکیت را در صحنه پیدا می کند.
        private void FindOwnershipBridge()
        {
            if (ownershipBridge != null) return;

            ownershipBridge = GetComponent<MetaverseNetworkOwnershipBridge>();
            if (ownershipBridge == null) ownershipBridge = GetComponentInChildren<MetaverseNetworkOwnershipBridge>(true);
            if (ownershipBridge == null)
            {
                bridgeGlobalFindOperationCount++;
#if UNITY_2023_1_OR_NEWER
                ownershipBridge = FindFirstObjectByType<MetaverseNetworkOwnershipBridge>();
#else
                ownershipBridge = FindObjectOfType<MetaverseNetworkOwnershipBridge>();
#endif
            }
        }

        //* این تابع بریج حرکت پلیر را در صحنه پیدا می کند.
        private void FindPlayerMovementBridge()
        {
            if (playerMovementBridge != null) return;

            playerMovementBridge = GetComponent<MetaverseNetworkPlayerMovementBridge>();
            if (playerMovementBridge == null) playerMovementBridge = GetComponentInChildren<MetaverseNetworkPlayerMovementBridge>(true);
            if (playerMovementBridge == null)
            {
                bridgeGlobalFindOperationCount++;
#if UNITY_2023_1_OR_NEWER
                playerMovementBridge = FindFirstObjectByType<MetaverseNetworkPlayerMovementBridge>();
#else
                playerMovementBridge = FindObjectOfType<MetaverseNetworkPlayerMovementBridge>();
#endif
            }
        }

        //* این تابع اگر بریج اسپاون هنوز ساخته نشده باشد، نصب اسپاون سیستم را زودتر اجرا می کند.
        private void TryAutoInstallSpawnBridgeFromRuntimeConfig()
        {
            if (attemptedSpawnBridgeAutoInstall) return;
            attemptedSpawnBridgeAutoInstall = true;

            MetaverseDedicatedServerRuntimeConfig config = MetaverseDedicatedServerRuntimeConfig.LoadDefault();
            if (config == null || !config.AutoInstallSpawnSystem || !config.AutoInstallSpawnNetworkBridge) return;

            MetaverseSpawnSystemInstaller.Install(config);
        }

        //* این تابع وضعیت بریج اسپاون را برای لاگ تمیز نشان می دهد.
        private string SpawnBridgeStatusText()
        {
            if (spawnNetworkBridge != null) return "OK";
            return attemptedSpawnBridgeAutoInstall ? "PENDING" : "NOT_READY";
        }

        //* این تابع وضعیت بریج کامند و آر پی سی را برای لاگ تمیز نشان می دهد.
        private string RpcBridgeStatusText()
        {
            if (rpcNetworkBridge != null) return "OK";
            return attemptedSpawnBridgeAutoInstall ? "PENDING" : "NOT_READY";
        }

        //* این تابع وضعیت بریج سینک استیت را برای لاگ تمیز نشان می دهد.
        private string StateSyncBridgeStatusText()
        {
            if (stateSyncBridge != null) return "OK";
            return attemptedSpawnBridgeAutoInstall ? "PENDING" : "NOT_READY";
        }

        //* این تابع وضعیت بریج مالکیت را برای لاگ تمیز نشان می دهد.
        private string OwnershipBridgeStatusText()
        {
            if (ownershipBridge != null) return "OK";
            return attemptedSpawnBridgeAutoInstall ? "PENDING" : "NOT_READY";
        }

        //* این تابع وضعیت بریج حرکت پلیر را برای لاگ تمیز نشان می دهد.
        private string PlayerMovementBridgeStatusText()
        {
            if (playerMovementBridge != null) return "OK";
            return attemptedSpawnBridgeAutoInstall ? "PENDING" : "NOT_READY";
        }

        //* این تابع رویدادهای قبلی را جدا می کند.
        private void Unsubscribe()
        {
            if (webSocketServer != null)
            {
                webSocketServer.TextMessageReceived -= HandleTextMessageReceived;
                webSocketServer.ClientDisconnected -= HandleClientDisconnected;
            }

            if (playerRegistry != null)
            {
                playerRegistry.PlayerRegistered -= HandlePlayerRegistered;
                playerRegistry.PlayerRemoved -= HandlePlayerRemoved;
            }

            if (subscribedSpawnNetworkBridge != null)
            {
                subscribedSpawnNetworkBridge.OutboundMessageReady -= HandleSpawnBridgeOutboundMessageReady;
                subscribedSpawnNetworkBridge = null;
            }

            if (subscribedRpcNetworkBridge != null)
            {
                subscribedRpcNetworkBridge.OutboundMessageReady -= HandleRpcBridgeOutboundMessageReady;
                subscribedRpcNetworkBridge = null;
            }

            if (subscribedStateSyncBridge != null)
            {
                subscribedStateSyncBridge.OutboundMessageReady -= HandleStateSyncBridgeOutboundMessageReady;
                subscribedStateSyncBridge = null;
            }

            if (subscribedOwnershipBridge != null)
            {
                subscribedOwnershipBridge.OutboundMessageReady -= HandleOwnershipBridgeOutboundMessageReady;
                subscribedOwnershipBridge = null;
            }

            eventsSubscribed = false;
        }

        //* این تابع پیام های متنی بعد از احراز را مسیریابی می کند.
        private async void HandleTextMessageReceived(DedicatedWebSocketConnection connection, string text)
        {
            if (connection == null) return;

            EnsureReferences();

            if (playerRegistry == null || playerStateStore == null)
            {
                await SendErrorAsync(connection, "game_router_not_ready", "Dedicated game router references are missing.");
                return;
            }

            string messageType = DedicatedRealtimeEnvelopeCodec.ReadMessageType(text);
            string messageFormat = DedicatedRealtimeEnvelopeCodec.ReadMessageFormat(text);
            string messageRoute = DedicatedRealtimeEnvelopeCodec.ReadRouteForLog(text);

            if (string.IsNullOrWhiteSpace(messageType))
            {
                return;
            }

            if (messageType == RealtimeMessageTypes.AuthTicket || messageType == "auth_ticket")
            {
                return;
            }

            bool isAuthenticated = playerRegistry.IsConnectionAuthenticated(connection.ConnectionId);

            if (!isAuthenticated)
            {
                return;
            }

            if (IsPlayerStateMessage(text, messageType))
            {
                await HandlePlayerStateAsync(connection, text, messageFormat, messageRoute);
                return;
            }

            if (IsNetworkPlayerInputRouteMessage(text, messageType))
            {
                await HandleNetworkPlayerInputAsync(connection, text, messageFormat, messageRoute);
                return;
            }

            if (IsNetworkCommandRouteMessage(text, messageType))
            {
                await HandleNetworkCommandAsync(connection, text, messageFormat, messageRoute);
                return;
            }

            if (IsNetworkRpcRouteMessage(text, messageType))
            {
                await SendErrorAsync(connection, "rpc_server_authoritative", "ClientRpc and TargetRpc are server-authoritative.");
                return;
            }

            if (IsNetworkOwnershipRouteMessage(text, messageType))
            {
                await SendErrorAsync(connection, "ownership_server_authoritative", "Network ownership is server-authoritative in this phase.");
                return;
            }

            if (IsNetworkStateSyncRouteMessage(text, messageType))
            {
                await SendErrorAsync(connection, "state_sync_server_authoritative", "SyncVar and NetworkTransform are server-authoritative in this phase.");
                return;
            }

            if (IsSpawnRouteMessage(text, messageType))
            {
                await SendErrorAsync(connection, "spawn_server_authoritative", "Spawn and despawn are server-authoritative in this phase.");
                return;
            }
        }

        //* این تابع ورودی حرکت مالک آبجکت را بعد از احراز به سرور تحویل می دهد.
        private async Task HandleNetworkPlayerInputAsync(DedicatedWebSocketConnection connection, string text, string messageFormat, string messageRoute)
        {
            DedicatedPlayerSession session = playerRegistry.GetByConnectionId(connection.ConnectionId);
            if (session == null)
            {
                await SendErrorAsync(connection, "session_missing", "Authenticated session was not found.");
                return;
            }

            if (playerMovementBridge == null)
            {
                await SendErrorAsync(connection, "player_movement_bridge_not_ready", "Network player movement bridge is not ready.");
                return;
            }

            if (!MetaverseNetworkPlayerInputMessageCodec.TryReadPlayerInputPayload(text, out MetaverseNetworkPlayerInputPayload payload) || payload == null)
            {
                await SendErrorAsync(connection, "player_input_parse_failed", "Player input payload could not be parsed.");
                return;
            }

            if (!string.IsNullOrWhiteSpace(payload.roomId) &&
                !string.Equals(payload.roomId.Trim(), session.roomId, StringComparison.Ordinal))
            {
                await SendErrorAsync(connection, "room_mismatch", "Player input room does not match authenticated session.");
                return;
            }

            bool handled = playerMovementBridge.HandleServerOwnerInput(session, payload);
            if (!handled)
            {
                await SendErrorAsync(connection, "player_input_not_handled", "Player input could not be handled on server.");
                return;
            }

            Debug.Log("[DedicatedGameMessageRouter] Player input handled | userId=" + session.userId +
                      " | roomId=" + session.roomId +
                      " | netId=" + payload.netId +
                      " | sequence=" + payload.sequence +
                      " | messageFormat=" + messageFormat +
                      " | route=" + messageRoute);
        }

        //* این تابع کامند کلاینت را بعد از احراز به آبجکت شبکه ای روی سرور تحویل می دهد.
        private async Task HandleNetworkCommandAsync(DedicatedWebSocketConnection connection, string text, string messageFormat, string messageRoute)
        {
            DedicatedPlayerSession session = playerRegistry.GetByConnectionId(connection.ConnectionId);
            if (session == null)
            {
                await SendErrorAsync(connection, "session_missing", "Authenticated session was not found.");
                return;
            }

            if (rpcNetworkBridge == null)
            {
                await SendErrorAsync(connection, "rpc_bridge_not_ready", "Network RPC bridge is not ready.");
                return;
            }

            if (!MetaverseNetworkRpcMessageCodec.TryReadCommandPayload(text, out MetaverseNetworkRpcPayload payload) || payload == null)
            {
                await SendNetworkCommandRejectedAsync(connection, session, null, "command_parse_failed");
                return;
            }

            NormalizeNetworkCommandPayload(payload, session);

            string preflightRejectReason = ValidateNetworkCommandPreflight(session, payload);
            if (!string.IsNullOrWhiteSpace(preflightRejectReason))
            {
                await SendNetworkCommandRejectedAsync(connection, session, payload, preflightRejectReason);
                return;
            }

            bool handled = rpcNetworkBridge.HandleServerCommand(session, payload);
            if (!handled)
            {
                string bridgeReason = ResolveRpcBridgeCommandRejectReason("command_not_handled");
                await SendNetworkCommandRejectedAsync(connection, session, payload, bridgeReason);
                return;
            }

            if (logNetworkCommandMessages)
            {
                Debug.Log("[DedicatedGameMessageRouter] Cmd handled | userId=" + session.userId +
                          " | playerId=" + session.playerId +
                          " | roomId=" + session.roomId +
                          " | netId=" + payload.netId +
                          " | command=" + SafeForLog(payload.methodName) +
                          " | messageFormat=" + messageFormat +
                          " | route=" + messageRoute +
                          " | mirrorRoute=Cmd/Command");
            }
        }

        //* این تابع پیام player_state را پردازش، ذخیره و برای بقیه پلیرهای همان روم پخش می کند.
        private async Task HandlePlayerStateAsync(DedicatedWebSocketConnection connection, string text, string messageFormat, string messageRoute)
        {
            DedicatedPlayerSession session = playerRegistry.GetByConnectionId(connection.ConnectionId);

            if (session == null)
            {
                await SendErrorAsync(connection, "session_missing", "Authenticated session was not found.");
                return;
            }

            DedicatedPlayerStateMessageDto message = ParsePlayerStateMessage(text);

            if (message == null)
            {
                await SendErrorAsync(connection, "player_state_parse_failed", "Player state message could not be parsed.");
                return;
            }

            if (!string.IsNullOrWhiteSpace(message.roomId) &&
                !string.Equals(message.roomId.Trim(), session.roomId, StringComparison.Ordinal))
            {
                await SendErrorAsync(connection, "room_mismatch", "Player state room does not match authenticated session.");
                return;
            }

            if (ShouldIgnoreDuplicatePlayerState(session, message))
            {
                return;
            }

            long serverTimeUnixMs = NowUnixMs();

            DedicatedPlayerStateRecord record = playerStateStore.UpdateState(session, message, serverTimeUnixMs);
            playerRegistry.TouchConnection(connection.ConnectionId);

            if (record == null)
            {
                await SendErrorAsync(connection, "state_store_failed", "Player state could not be stored.");
                return;
            }

            // Issue #23: the store may reject the message (stale/duplicate
            // sequence). In that case the previous record stays authoritative
            // and the stale message must NOT be rebroadcast.
            if (!string.IsNullOrEmpty(playerStateStore.LastStateRejectReason))
            {
                string rejectReason = playerStateStore.LastStateRejectReason;
                Debug.Log("[DedicatedGameMessageRouter] Player state rejected by store | userId=" +
                          session.userId + " | roomId=" + session.roomId +
                          " | sequence=" + message.sequence +
                          " | reason=" + rejectReason);
                await SendErrorAsync(connection, "player_state_rejected",
                    "Player state rejected by store: " + rejectReason);
                return;
            }

            if (validationServerTrace)
            {
                bool incomingAvatarIdPresent = !string.IsNullOrWhiteSpace(message.avatarId);
                bool incomingAvatarRevPresent = !string.IsNullOrWhiteSpace(message.avatarRev);
                Debug.Log("[DedicatedGameMessageRouter] SERVER_RECEIVE id=" +
                          (incomingAvatarIdPresent ? message.avatarId.Trim() : "<empty>") +
                          " avatarRev=" + (incomingAvatarRevPresent ? message.avatarRev.Trim() : "<empty>") +
                          " | userId=" + session.userId + " | roomId=" + session.roomId +
                          " | sequence=" + record.sequence + " | messageFormat=" + messageFormat +
                          " | route=" + messageRoute);
            }

            DedicatedPlayerStateBroadcastDto broadcast = DedicatedPlayerStateBroadcastDto.FromRecord(record);
            string broadcastJson = WrapPresenceEnvelope(RealtimeMessageTypes.PlayerState, JsonUtility.ToJson(broadcast), session.roomId);

            int sentCount = BroadcastToRoom(
                session.roomId,
                broadcastJson,
                broadcastStateToSender ? string.Empty : connection.ConnectionId);

            if (validationServerTrace)
            {
                bool broadcastAvatarIdPresent = !string.IsNullOrWhiteSpace(record.avatarId);
                bool broadcastAvatarRevPresent = !string.IsNullOrWhiteSpace(record.avatarRev);
                bool incomingAvatarIdPresent = !string.IsNullOrWhiteSpace(message.avatarId);
                bool incomingAvatarRevPresent = !string.IsNullOrWhiteSpace(message.avatarRev);
                string avatarIdSource = incomingAvatarIdPresent
                    ? "incoming"
                    : (broadcastAvatarIdPresent ? "preserved_previous" : "empty");
                string avatarRevSource = incomingAvatarRevPresent
                    ? "incoming"
                    : (broadcastAvatarRevPresent ? "preserved_previous" : "empty");
                Debug.Log("[DedicatedGameMessageRouter] SERVER_BROADCAST id=" +
                          (broadcastAvatarIdPresent ? record.avatarId.Trim() : "<empty>") +
                          " avatarRev=" + (broadcastAvatarRevPresent ? record.avatarRev.Trim() : "<empty>") +
                          " | userId=" + session.userId + " | roomId=" + record.roomId +
                          " | sequence=" + record.sequence + " | broadcastCount=" + sentCount +
                          " | avatarIdSource=" + avatarIdSource + " | avatarRevSource=" + avatarRevSource);
            }

            if (sendStateAckToSender)
            {
                DedicatedPlayerStateAcceptedDto accepted = new DedicatedPlayerStateAcceptedDto
                {
                    type = "player_state_accepted",
                    ok = true,
                    sequence = record.sequence,
                    roomId = record.roomId,
                    playerId = record.playerId,
                    serverTimeUnixMs = serverTimeUnixMs,
                    broadcastCount = sentCount
                };

                await connection.SendTextAsync(WrapPresenceEnvelope(RealtimeMessageTypes.PlayerStateAccepted, JsonUtility.ToJson(accepted), record.roomId));
            }

            if (logPlayerStateMessages || validationServerTrace)
            {
                string validationTraceSuffix = string.Empty;
                if (validationServerTrace)
                {
                    bool incomingAvatarIdPresent = !string.IsNullOrWhiteSpace(message.avatarId);
                    bool incomingAvatarRevPresent = !string.IsNullOrWhiteSpace(message.avatarRev);
                    string avatarIdSource = incomingAvatarIdPresent
                        ? "incoming"
                        : (!string.IsNullOrWhiteSpace(record.avatarId) ? "preserved_previous" : "empty");
                    string avatarRevSource = incomingAvatarRevPresent
                        ? "incoming"
                        : (!string.IsNullOrWhiteSpace(record.avatarRev) ? "preserved_previous" : "empty");

                    validationTraceSuffix =
                        " | avatarId=" + (string.IsNullOrWhiteSpace(record.avatarId) ? "<empty>" : record.avatarId) +
                        " | avatarRev=" + (string.IsNullOrWhiteSpace(record.avatarRev) ? "<empty>" : record.avatarRev) +
                        " | incomingAvatarId=" + (incomingAvatarIdPresent ? message.avatarId.Trim() : "<empty>") +
                        " | incomingAvatarRev=" + (incomingAvatarRevPresent ? message.avatarRev.Trim() : "<empty>") +
                        " | avatarIdSource=" + avatarIdSource +
                        " | avatarRevSource=" + avatarRevSource;
                }

                Debug.Log("[DedicatedGameMessageRouter] Player state handled | userId=" +
                          session.userId + " | roomId=" + session.roomId +
                          " | sequence=" + record.sequence + " | broadcastCount=" + sentCount +
                          " | messageFormat=" + messageFormat + " | route=" + messageRoute +
                          " | outgoingMessageFormat=envelope | outgoingRoute=" +
                          RealtimeChannels.Presence + "/" + RealtimeMessageTypes.PlayerState +
                          validationTraceSuffix);
            }
        }

        //* این تابع ورود پلیر را برای بقیه پلیرهای همان روم پخش می کند.
        private void HandlePlayerRegistered(DedicatedPlayerSession session)
        {
            if (session != null && !string.IsNullOrWhiteSpace(session.connectionId))
            {
                dict_lastStateSequenceByConnectionId.TryRemove(session.connectionId, out long _);
            }

            // Issue #23: a joining client must receive the current room state
            // (positions + avatar selections) even when presence events are not
            // broadcast, so late joiners see already-selected avatars.
            SendRoomStateSnapshotToSession(session);

            if (!broadcastPresenceEvents || session == null) return;

            DedicatedPresenceEventDto evt = new DedicatedPresenceEventDto
            {
                type = "player_joined",
                userId = session.userId,
                playerId = session.playerId,
                userName = session.userName,
                connectionId = session.connectionId,
                roomId = session.roomId,
                serverId = session.serverId,
                sessionId = session.sessionId,
                reason = "player_registered",
                serverTimeUnixMs = NowUnixMs()
            };

            int sentCount = BroadcastToRoom(session.roomId, WrapPresenceEnvelope(RealtimeMessageTypes.PlayerJoined, JsonUtility.ToJson(evt), session.roomId), session.connectionId);

            SendSpawnSnapshotToSession(session);

            Debug.Log("[DedicatedGameMessageRouter] Player joined broadcast | userId=" +
                      session.userId + " | sentCount=" + sentCount +
                      " | outgoingMessageFormat=envelope | outgoingRoute=" +
                      RealtimeChannels.Presence + "/" + RealtimeMessageTypes.PlayerJoined);
        }

        //* این تابع خروج پلیر را برای بقیه پلیرهای همان روم پخش می کند.
        private void HandlePlayerRemoved(DedicatedPlayerSession session, string reason)
        {
            if (session == null) return;

            if (!string.IsNullOrWhiteSpace(session.connectionId))
            {
                dict_lastStateSequenceByConnectionId.TryRemove(session.connectionId, out long _);
            }

            if (playerStateStore != null)
            {
                playerStateStore.RemoveByConnectionId(session.connectionId, reason);
            }

            if (!broadcastPresenceEvents) return;

            DedicatedPresenceEventDto evt = new DedicatedPresenceEventDto
            {
                type = "player_left",
                userId = session.userId,
                playerId = session.playerId,
                userName = session.userName,
                connectionId = session.connectionId,
                roomId = session.roomId,
                serverId = session.serverId,
                sessionId = session.sessionId,
                reason = reason,
                serverTimeUnixMs = NowUnixMs()
            };

            int sentCount = BroadcastToRoom(session.roomId, WrapPresenceEnvelope(RealtimeMessageTypes.PlayerLeft, JsonUtility.ToJson(evt), session.roomId), session.connectionId);

            Debug.Log("[DedicatedGameMessageRouter] Player left broadcast | userId=" +
                      session.userId + " | reason=" + reason + " | sentCount=" + sentCount +
                      " | outgoingMessageFormat=envelope | outgoingRoute=" +
                      RealtimeChannels.Presence + "/" + RealtimeMessageTypes.PlayerLeft);
        }


        //* این تابع پیام آماده اسپاون را از بریج می گیرد و برای کلاینت های همان روم پخش می کند.
        private void HandleSpawnBridgeOutboundMessageReady(string rawJson)
        {
            if (string.IsNullOrWhiteSpace(rawJson)) return;

            string roomId = ResolveBroadcastRoomId(rawJson);
            if (string.IsNullOrWhiteSpace(roomId))
            {
                Debug.LogWarning("[DedicatedGameMessageRouter] Spawn message ignored. Room is empty.");
                return;
            }

            string envelopeJson = EnsureGameEnvelopeRoom(rawJson, roomId);
            if (string.IsNullOrWhiteSpace(envelopeJson)) return;

            int sentCount = BroadcastToRoom(roomId, envelopeJson, string.Empty);

            Debug.Log("[DedicatedGameMessageRouter] Spawn route broadcast | sentCount=" + sentCount +
                      " | roomId=" + roomId +
                      " | outgoingMessageFormat=" + MetaverseSpawnMessageCodec.ReadMessageFormat(envelopeJson) +
                      " | outgoingRoute=" + MetaverseSpawnMessageCodec.ReadRouteForLog(envelopeJson));
        }

        //* این تابع پیام آماده آر پی سی را از بریج می گیرد و برای کلاینت های هدف ارسال می کند.
        private void HandleRpcBridgeOutboundMessageReady(string rawJson)
        {
            if (string.IsNullOrWhiteSpace(rawJson)) return;

            string roomId = ResolveBroadcastRoomId(rawJson);
            if (string.IsNullOrWhiteSpace(roomId))
            {
                Debug.LogWarning("[DedicatedGameMessageRouter] RPC message ignored. Room is empty.");
                return;
            }

            string envelopeJson = MetaverseNetworkRpcMessageCodec.EnsureGameEnvelopeRoom(rawJson, roomId);
            if (string.IsNullOrWhiteSpace(envelopeJson)) return;

            if (MetaverseNetworkRpcMessageCodec.TryReadTargetRpcPayload(envelopeJson, out MetaverseNetworkRpcPayload targetPayload))
            {
                int targetSent = SendTargetRpcToConnection(roomId, envelopeJson, targetPayload);
                Debug.Log("[DedicatedGameMessageRouter] TargetRpc route sent | sentCount=" + targetSent +
                          " | roomId=" + roomId +
                          " | targetConnectionId=" + SafeForLog(targetPayload != null ? targetPayload.targetConnectionId : string.Empty) +
                          " | outgoingMessageFormat=" + MetaverseNetworkRpcMessageCodec.ReadMessageFormat(envelopeJson) +
                          " | outgoingRoute=" + MetaverseNetworkRpcMessageCodec.ReadRouteForLog(envelopeJson));
                return;
            }

            int sentCount = BroadcastToRoom(roomId, envelopeJson, string.Empty);
            Debug.Log("[DedicatedGameMessageRouter] ClientRpc route broadcast | sentCount=" + sentCount +
                      " | roomId=" + roomId +
                      " | outgoingMessageFormat=" + MetaverseNetworkRpcMessageCodec.ReadMessageFormat(envelopeJson) +
                      " | outgoingRoute=" + MetaverseNetworkRpcMessageCodec.ReadRouteForLog(envelopeJson));
        }

        //* این تابع پیام آماده سینک ور یا ترنسفورم را از بریج می گیرد و برای کلاینت های همان روم پخش می کند.
        private void HandleStateSyncBridgeOutboundMessageReady(string rawJson)
        {
            if (string.IsNullOrWhiteSpace(rawJson)) return;

            string roomId = ResolveBroadcastRoomId(rawJson);
            if (string.IsNullOrWhiteSpace(roomId))
            {
                Debug.LogWarning("[DedicatedGameMessageRouter] State sync message ignored. Room is empty.");
                return;
            }

            string envelopeJson = MetaverseNetworkStateSyncMessageCodec.EnsureGameEnvelopeRoom(rawJson, roomId);
            if (string.IsNullOrWhiteSpace(envelopeJson)) return;

            int sentCount = BroadcastToRoom(roomId, envelopeJson, string.Empty);
            Debug.Log("[DedicatedGameMessageRouter] StateSync route broadcast | sentCount=" + sentCount +
                      " | roomId=" + roomId +
                      " | outgoingMessageFormat=" + MetaverseNetworkStateSyncMessageCodec.ReadMessageFormat(envelopeJson) +
                      " | outgoingRoute=" + MetaverseNetworkStateSyncMessageCodec.ReadRouteForLog(envelopeJson));
        }

        //* این تابع پیام آماده مالکیت را از بریج می گیرد و برای کلاینت های همان روم پخش می کند.
        private void HandleOwnershipBridgeOutboundMessageReady(string rawJson)
        {
            if (string.IsNullOrWhiteSpace(rawJson)) return;

            string roomId = ResolveBroadcastRoomId(rawJson);
            if (string.IsNullOrWhiteSpace(roomId))
            {
                Debug.LogWarning("[DedicatedGameMessageRouter] Ownership message ignored. Room is empty.");
                return;
            }

            string envelopeJson = MetaverseNetworkOwnershipMessageCodec.EnsureGameEnvelopeRoom(rawJson, roomId);
            if (string.IsNullOrWhiteSpace(envelopeJson)) return;

            int sentCount = BroadcastToRoom(roomId, envelopeJson, string.Empty);
            Debug.Log("[DedicatedGameMessageRouter] Ownership route broadcast | sentCount=" + sentCount +
                      " | roomId=" + roomId +
                      " | outgoingMessageFormat=" + MetaverseNetworkOwnershipMessageCodec.ReadMessageFormat(envelopeJson) +
                      " | outgoingRoute=" + MetaverseNetworkOwnershipMessageCodec.ReadRouteForLog(envelopeJson));
        }

        //* این تابع تارگت آر پی سی را فقط به کانکشن هدف همان روم می فرستد.
        private int SendTargetRpcToConnection(string roomId, string envelopeJson, MetaverseNetworkRpcPayload payload)
        {
            if (payload == null || string.IsNullOrWhiteSpace(envelopeJson)) return 0;

            string targetConnectionId = ResolveTargetConnectionId(payload);
            if (string.IsNullOrWhiteSpace(targetConnectionId)) return 0;

            ConcurrentDictionary<string, DedicatedWebSocketConnection> connections = GetConnections();
            if (connections == null || !connections.TryGetValue(targetConnectionId, out DedicatedWebSocketConnection connection)) return 0;
            if (connection == null || !connection.IsOpen) return 0;

            DedicatedPlayerSession targetSession = playerRegistry != null ? playerRegistry.GetByConnectionId(targetConnectionId) : null;
            if (targetSession == null) return 0;
            if (!string.Equals(targetSession.roomId, roomId, StringComparison.Ordinal)) return 0;

            _ = SendTextObservedAsync(connection, envelopeJson);
            return 1;
        }

        //* این تابع کانکشن هدف آر پی سی را از خود پِیلود یا رجیستری پیدا می کند.
        private string ResolveTargetConnectionId(MetaverseNetworkRpcPayload payload)
        {
            if (payload == null) return string.Empty;
            if (!string.IsNullOrWhiteSpace(payload.targetConnectionId)) return payload.targetConnectionId.Trim();

            if (playerRegistry == null) return string.Empty;
            System.Collections.Generic.List<DedicatedPlayerSession> sessions = playerRegistry.CreateSnapshot();
            if (sessions == null) return string.Empty;

            for (int i = 0; i < sessions.Count; i++)
            {
                DedicatedPlayerSession session = sessions[i];
                if (session == null) continue;

                if (!string.IsNullOrWhiteSpace(payload.targetUserId) &&
                    string.Equals(session.userId, payload.targetUserId.Trim(), StringComparison.Ordinal))
                {
                    return session.connectionId;
                }

                if (!string.IsNullOrWhiteSpace(payload.targetPlayerId) &&
                    string.Equals(session.playerId, payload.targetPlayerId.Trim(), StringComparison.Ordinal))
                {
                    return session.connectionId;
                }
            }

            return string.Empty;
        }

        //* این تابع بعد از ورود پلیر، اسنپ شات آبجکت های اسپاون شده را فقط برای همان کلاینت می فرستد.
        private void SendSpawnSnapshotToSession(DedicatedPlayerSession session)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.connectionId)) return;
            if (spawnNetworkBridge == null || MetaverseSpawnManager.Instance == null) return;

            ConcurrentDictionary<string, DedicatedWebSocketConnection> connections = GetConnections();
            if (connections == null) return;

            if (!connections.TryGetValue(session.connectionId, out DedicatedWebSocketConnection connection)) return;
            if (connection == null || !connection.IsOpen) return;

            MetaverseSpawnPayload[] payloads = MetaverseSpawnManager.Instance.BuildSnapshotPayloads();
            string json = MetaverseSpawnMessageCodec.CreateSpawnSnapshotEnvelopeJson(payloads, session.roomId);
            if (string.IsNullOrWhiteSpace(json)) return;

            _ = SendTextObservedAsync(connection, json);

            Debug.Log("[DedicatedGameMessageRouter] Spawn snapshot sent | connectionId=" + session.connectionId +
                      " | roomId=" + session.roomId +
                      " | count=" + (payloads != null ? payloads.Length : 0) +
                      " | outgoingMessageFormat=envelope | outgoingRoute=" +
                      RealtimeChannels.Game + "/" + RealtimeMessageTypes.Snapshot);
        }

        //* این تابع روم مناسب برای پخش پیام اسپاون را از اِنولوپ یا رجیستری پیدا می کند.
        private string ResolveBroadcastRoomId(string rawJson)
        {
            if (!string.IsNullOrWhiteSpace(rawJson))
            {
                RealtimeEnvelope envelope = RealtimeEnvelope.FromJson(rawJson);
                if (envelope != null && envelope.IsValidBasic() && !string.IsNullOrWhiteSpace(envelope.room))
                {
                    return envelope.room.Trim();
                }
            }

            return playerRegistry != null ? playerRegistry.GetPrimaryRoomId() : string.Empty;
        }

        //* این تابع پیام اسپاون را مطمئن می کند که داخل اِنولوپ گیم و روم درست قرار گرفته باشد.
        private string EnsureGameEnvelopeRoom(string rawJson, string roomId)
        {
            if (string.IsNullOrWhiteSpace(rawJson)) return string.Empty;

            RealtimeEnvelope envelope = RealtimeEnvelope.FromJson(rawJson);
            if (envelope != null && envelope.IsValidBasic())
            {
                envelope.room = string.IsNullOrWhiteSpace(roomId) ? envelope.room : roomId.Trim();
                envelope.EnsureDefaults();
                return envelope.ToJson();
            }

            if (!MetaverseSpawnMessageCodec.TryReadMessage(
                    rawJson,
                    out string messageType,
                    out MetaverseSpawnPayload spawnPayload,
                    out MetaverseDespawnPayload despawnPayload,
                    out MetaverseSpawnPayload[] snapshotPayloads))
            {
                return string.Empty;
            }

            if (messageType == RealtimeMessageTypes.Spawn && spawnPayload != null)
            {
                return MetaverseSpawnMessageCodec.CreateSpawnEnvelopeJson(spawnPayload, roomId);
            }

            if (messageType == RealtimeMessageTypes.Despawn && despawnPayload != null)
            {
                return MetaverseSpawnMessageCodec.CreateDespawnEnvelopeJson(despawnPayload.netId, despawnPayload.reason, roomId);
            }

            if (messageType == RealtimeMessageTypes.Snapshot || messageType == MetaverseDedicatedMessageTypes.LegacySpawnSnapshot)
            {
                return MetaverseSpawnMessageCodec.CreateSpawnSnapshotEnvelopeJson(snapshotPayloads, roomId);
            }

            return string.Empty;
        }

        //* این تابع هنگام قطع کانکشن، وضعیت ذخیره شده آن را پاک می کند.
        //* این ت-function وضعیت ذخیره شده روم را برای کلاینت یک کانکشن ارسال می کند.
        private void SendRoomStateSnapshotToSession(DedicatedPlayerSession session)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.connectionId)) return;
            if (playerStateStore == null) return;

            List<DedicatedPlayerStateRecord> records = playerStateStore.CreateRoomSnapshot(session.roomId);
            if (records == null || records.Count == 0) return;

            ConcurrentDictionary<string, DedicatedWebSocketConnection> connections = GetConnections();
            if (connections == null) return;

            if (!connections.TryGetValue(session.connectionId, out DedicatedWebSocketConnection connection)) return;
            if (connection == null || !connection.IsOpen) return;

            for (int i = 0; i < records.Count; i++)
            {
                DedicatedPlayerStateRecord record = records[i];
                if (record == null) continue;

                DedicatedPlayerStateBroadcastDto broadcast = DedicatedPlayerStateBroadcastDto.FromRecord(record);
                string json = WrapPresenceEnvelope(RealtimeMessageTypes.PlayerState, JsonUtility.ToJson(broadcast), record.roomId);
                _ = SendTextObservedAsync(connection, json);
            }

            Debug.Log("[DedicatedGameMessageRouter] Room state snapshot sent | connectionId=" +
                      session.connectionId + " | roomId=" + session.roomId +
                      " | count=" + records.Count);
        }

        private void HandleClientDisconnected(DedicatedWebSocketConnection connection, string reason)
        {
            if (connection == null) return;

            dict_lastStateSequenceByConnectionId.TryRemove(connection.ConnectionId, out long _);

            if (playerStateStore == null) return;

            playerStateStore.RemoveByConnectionId(connection.ConnectionId, reason);
        }


        //* این تابع جلوی پردازش دوباره یک player_state با همان sequence را می گیرد.
        private bool ShouldIgnoreDuplicatePlayerState(DedicatedPlayerSession session, DedicatedPlayerStateMessageDto message)
        {
            if (!dedupePlayerStateMessages) return false;
            if (session == null || message == null) return false;
            if (string.IsNullOrWhiteSpace(session.connectionId)) return false;
            if (message.sequence <= 0) return false;

            string key = session.connectionId.Trim();

            if (dict_lastStateSequenceByConnectionId.TryGetValue(key, out long lastSequence) &&
                message.sequence <= lastSequence)
            {
                if (logDuplicatePlayerStateMessages)
                {
                    Debug.Log("[DedicatedGameMessageRouter] Duplicate player_state ignored | connectionId=" +
                              key + " | playerId=" + SafeForLog(session.playerId) +
                              " | sequence=" + message.sequence + " | lastSequence=" + lastSequence);
                }

                return true;
            }

            dict_lastStateSequenceByConnectionId[key] = message.sequence;
            return false;
        }

        //* این تابع پیام را به همه کانکشن های احراز شده همان روم ارسال می کند.
        private int BroadcastToRoom(string roomId, string json, string excludeConnectionId)
        {
            if (string.IsNullOrWhiteSpace(roomId)) return 0;

            ConcurrentDictionary<string, DedicatedWebSocketConnection> connections = GetConnections();

            if (connections == null || playerRegistry == null) return 0;

            int sentCount = 0;

            foreach (DedicatedWebSocketConnection targetConnection in connections.Values)
            {
                if (targetConnection == null || !targetConnection.IsOpen) continue;

                if (!string.IsNullOrWhiteSpace(excludeConnectionId) &&
                    targetConnection.ConnectionId == excludeConnectionId)
                {
                    continue;
                }

                DedicatedPlayerSession targetSession = playerRegistry.GetByConnectionId(targetConnection.ConnectionId);

                if (targetSession == null) continue;

                if (!string.Equals(targetSession.roomId, roomId, StringComparison.Ordinal))
                {
                    continue;
                }

                _ = SendTextObservedAsync(targetConnection, json);
                sentCount++;
            }

            return sentCount;
        }

        //* این تابع دیکشنری کانکشن های وب سوکت سرور را با رفلکشن می خواند.
        private ConcurrentDictionary<string, DedicatedWebSocketConnection> GetConnections()
        {
            if (webSocketServer == null || connectionsField == null) return null;

            try
            {
                return connectionsField.GetValue(webSocketServer) as ConcurrentDictionary<string, DedicatedWebSocketConnection>;
            }
            catch (Exception ex)
            {
                Debug.LogError("[DedicatedGameMessageRouter] Could not read websocket connections | " + ex.Message);
                return null;
            }
        }

        //* این تابع پِیلود کامند را با سشن احراز شده هم راستا می کند.
        private void NormalizeNetworkCommandPayload(MetaverseNetworkRpcPayload payload, DedicatedPlayerSession session)
        {
            if (payload == null || session == null) return;

            payload.type = RealtimeMessageTypes.Command;
            payload.roomId = string.IsNullOrWhiteSpace(payload.roomId) ? SafeForLog(session.roomId) : SafeForLog(payload.roomId);
            payload.senderConnectionId = SafeForLog(session.connectionId);
            payload.senderUserId = SafeForLog(session.userId);
            payload.senderPlayerId = SafeForLog(session.playerId);
            payload.methodName = SafeForLog(payload.methodName);
            payload.prefabId = SafeForLog(payload.prefabId);
            payload.payloadJson = string.IsNullOrWhiteSpace(payload.payloadJson) ? "{}" : payload.payloadJson.Trim();
        }

        //* این تابع قبل از تحویل کامند به بریج، خطاهای پایه مسیر شبیه میرور را بررسی می کند.
        private string ValidateNetworkCommandPreflight(DedicatedPlayerSession session, MetaverseNetworkRpcPayload payload)
        {
            if (session == null) return "session_missing";
            if (!session.isAuthenticated) return "session_not_authenticated";
            if (payload == null) return "payload_missing";
            if (payload.netId <= 0) return "invalid_net_id";
            if (string.IsNullOrWhiteSpace(payload.methodName)) return "invalid_command_name";
            if (!string.IsNullOrWhiteSpace(payload.roomId) &&
                !string.Equals(payload.roomId.Trim(), session.roomId, StringComparison.Ordinal))
            {
                return "room_mismatch";
            }

            return string.Empty;
        }

        //* این تابع دلیل رد شدن کامند را از بریج آر پی سی یا مقدار جایگزین می خواند.
        private string ResolveRpcBridgeCommandRejectReason(string fallbackReason)
        {
            if (!useRpcBridgeRejectReasonForCommandErrors || rpcNetworkBridge == null)
            {
                return SafeReason(fallbackReason, "command_not_handled");
            }

            string bridgeReason = rpcNetworkBridge.LastServerCommandRejectReason;
            return string.IsNullOrWhiteSpace(bridgeReason) ? SafeReason(fallbackReason, "command_not_handled") : bridgeReason.Trim();
        }

        //* این تابع خطای دقیق کامند شبیه میرور را برای همان کلاینت برمی گرداند.
        private async Task SendNetworkCommandRejectedAsync(DedicatedWebSocketConnection connection, DedicatedPlayerSession session, MetaverseNetworkRpcPayload payload, string reason)
        {
            string safeReason = SafeReason(reason, "command_rejected");
            string messageText = BuildNetworkCommandRejectMessage(safeReason, payload);

            if (logNetworkCommandRejects)
            {
                Debug.LogWarning("[DedicatedGameMessageRouter] Cmd rejected | reason=" + safeReason +
                                 " | connectionId=" + (connection != null ? connection.ConnectionId : string.Empty) +
                                 " | userId=" + SafeForLog(session != null ? session.userId : string.Empty) +
                                 " | playerId=" + SafeForLog(session != null ? session.playerId : string.Empty) +
                                 " | roomId=" + SafeForLog(session != null ? session.roomId : string.Empty) +
                                 " | netId=" + (payload != null ? payload.netId : 0) +
                                 " | command=" + SafeForLog(payload != null ? payload.methodName : string.Empty) +
                                 " | mirrorRoute=Cmd/Command");
            }

            await SendErrorAsync(connection, safeReason, messageText);
        }

        //* این تابع متن خطای خوانا برای رد شدن کامند می سازد.
        private string BuildNetworkCommandRejectMessage(string reason, MetaverseNetworkRpcPayload payload)
        {
            string commandName = SafeForLog(payload != null ? payload.methodName : string.Empty);
            int netId = payload != null ? payload.netId : 0;

            switch (SafeReason(reason, "command_rejected"))
            {
                case "command_parse_failed":
                    return "Command payload could not be parsed.";
                case "session_missing":
                    return "Authenticated session was not found.";
                case "session_not_authenticated":
                    return "Command requires an authenticated session.";
                case "payload_missing":
                    return "Command payload is missing.";
                case "invalid_net_id":
                    return "Command requires a valid network identity netId.";
                case "invalid_command_name":
                    return "Command name is empty or invalid.";
                case "payload_too_large":
                    return "Command payload is larger than the allowed limit.";
                case "room_mismatch":
                    return "Command room does not match authenticated session.";
                case "spawn_manager_missing":
                    return "Spawn manager is not ready for Command dispatch.";
                case "net_id_not_found":
                    return "Command target network identity was not found on server.";
                case "prefab_mismatch":
                    return "Command prefabId does not match the server network identity.";
                case "authority_rejected":
                    return "Command was rejected because the sender does not own the network identity.";
                default:
                    return "Command could not be handled on server. netId=" + netId + " command=" + commandName;
            }
        }

        //* این تابع مقدار دلیل را امن و خوانا می کند.
        private string SafeReason(string value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        //* این تابع پیام خطای گیم را برای همان کانکشن ارسال می کند.
        private static async Task SendTextObservedAsync(
            DedicatedWebSocketConnection connection,
            string json)
        {
            if (connection == null) return;

            try
            {
                await connection.SendTextAsync(json);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                Debug.LogWarning(
                    "[DedicatedGameMessageRouter] Fire-and-forget send failed | connectionId=" +
                    connection.ConnectionId + " | " + exception.Message);
            }
        }

        private async Task SendErrorAsync(DedicatedWebSocketConnection connection, string reason, string messageText)
        {
            if (connection == null) return;

            DedicatedGameErrorDto error = new DedicatedGameErrorDto
            {
                type = "game_error",
                ok = false,
                reason = string.IsNullOrWhiteSpace(reason) ? "game_error" : reason,
                message = string.IsNullOrWhiteSpace(messageText) ? "Game message failed." : messageText
            };

            await connection.SendTextAsync(DedicatedRealtimeEnvelopeCodec.WrapSystemPayload(RealtimeMessageTypes.Error, JsonUtility.ToJson(error)));

            Debug.LogWarning("[DedicatedGameMessageRouter] Game error sent | connectionId=" +
                             connection.ConnectionId + " | reason=" + error.reason +
                             " | outgoingMessageFormat=envelope | outgoingRoute=" +
                             RealtimeChannels.System + "/" + RealtimeMessageTypes.Error);
        }

        //* این تابع متن امن برای لاگ می سازد.
        private string SafeForLog(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
        }

        //* این تابع تایپ پیام ورودی را از اِنولوپ یا پیام قدیمی خام می خواند.
        private DedicatedMessageTypeDto ParseMessageType(string text)
        {
            string messageType = DedicatedRealtimeEnvelopeCodec.ReadMessageType(text);
            return string.IsNullOrWhiteSpace(messageType) ? null : new DedicatedMessageTypeDto { type = messageType };
        }

        //* این تابع بررسی می کند پیام ورودی، وضعیت پلیر از مسیر استاندارد یا قدیمی است یا نه.
        private bool IsPlayerStateMessage(string text, string messageType)
        {
            if (string.Equals(messageType, RealtimeMessageTypes.PlayerState, StringComparison.Ordinal)) return true;
            if (string.Equals(messageType, "player_state", StringComparison.Ordinal)) return true;
            return DedicatedRealtimeEnvelopeCodec.Matches(text, RealtimeChannels.Presence, RealtimeMessageTypes.PlayerState);
        }

        //* این تابع بررسی می کند پیام ورودی ورودی حرکت مالک آبجکت است یا نه.
        private bool IsNetworkPlayerInputRouteMessage(string text, string messageType)
        {
            if (string.Equals(messageType, RealtimeMessageTypes.PlayerInput, StringComparison.Ordinal)) return true;
            return MetaverseNetworkPlayerInputMessageCodec.IsPlayerInputEnvelope(text);
        }

        //* این تابع بررسی می کند پیام ورودی یک کامند شبکه ای است یا نه.
        private bool IsNetworkCommandRouteMessage(string text, string messageType)
        {
            if (string.Equals(messageType, RealtimeMessageTypes.Command, StringComparison.Ordinal)) return true;
            return MetaverseNetworkRpcMessageCodec.IsCommandEnvelope(text);
        }

        //* این تابع بررسی می کند پیام ورودی از نوع آر پی سی سرور به کلاینت است یا نه.
        private bool IsNetworkRpcRouteMessage(string text, string messageType)
        {
            if (string.Equals(messageType, RealtimeMessageTypes.ClientRpc, StringComparison.Ordinal)) return true;
            if (string.Equals(messageType, RealtimeMessageTypes.TargetRpc, StringComparison.Ordinal)) return true;
            return MetaverseNetworkRpcMessageCodec.IsClientRpcEnvelope(text) ||
                   MetaverseNetworkRpcMessageCodec.IsTargetRpcEnvelope(text);
        }

        //* این تابع بررسی می کند پیام ورودی از نوع مالکیت سرور به کلاینت است یا نه.
        private bool IsNetworkOwnershipRouteMessage(string text, string messageType)
        {
            if (string.Equals(messageType, RealtimeMessageTypes.Ownership, StringComparison.Ordinal)) return true;
            return MetaverseNetworkOwnershipMessageCodec.IsOwnershipEnvelope(text);
        }

        //* این تابع بررسی می کند پیام ورودی از نوع سینک استیت سرور به کلاینت است یا نه.
        private bool IsNetworkStateSyncRouteMessage(string text, string messageType)
        {
            if (string.Equals(messageType, RealtimeMessageTypes.SyncVar, StringComparison.Ordinal)) return true;
            if (string.Equals(messageType, RealtimeMessageTypes.NetworkTransform, StringComparison.Ordinal)) return true;
            return MetaverseNetworkStateSyncMessageCodec.IsStateSyncEnvelope(text);
        }

        //* این تابع بررسی می کند پیام ورودی مربوط به اسپاون یا دیسپاون است یا نه.
        private bool IsSpawnRouteMessage(string text, string messageType)
        {
            if (string.Equals(messageType, RealtimeMessageTypes.Spawn, StringComparison.Ordinal)) return true;
            if (string.Equals(messageType, RealtimeMessageTypes.Despawn, StringComparison.Ordinal)) return true;
            if (string.Equals(messageType, RealtimeMessageTypes.Snapshot, StringComparison.Ordinal)) return true;
            if (string.Equals(messageType, MetaverseDedicatedMessageTypes.LegacySpawnSnapshot, StringComparison.Ordinal)) return true;
            if (MetaverseSpawnMessageCodec.IsRealtimeSpawnEnvelope(text)) return true;
            if (MetaverseSpawnMessageCodec.IsRealtimeDespawnEnvelope(text)) return true;
            if (MetaverseSpawnMessageCodec.IsRealtimeSpawnSnapshotEnvelope(text)) return true;
            return false;
        }

        //* این تابع پیام player_state را از پِیلود اِنولوپ یا پیام قدیمی خام می خواند.
        private DedicatedPlayerStateMessageDto ParsePlayerStateMessage(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            try
            {
                string payloadJson = DedicatedRealtimeEnvelopeCodec.ReadPayloadOrRawJson(text);
                DedicatedPlayerStateMessageDto dto = JsonUtility.FromJson<DedicatedPlayerStateMessageDto>(payloadJson);
                if (dto != null && string.IsNullOrEmpty(dto.avatarId))
                {
                    // Legacy flat/nested client format (RealtimeMovementPayloadJson):
                    // avatarCode is the documented alias for avatarId, and
                    // clientTimestampUnixMs is the fallback for timestampUnixMs.
                    Network_A.GameIntegration.Movement.RealtimeMovementSnapshot snapshot;
                    if (Network_A.GameIntegration.Movement.RealtimeMovementPayloadJson.TryParse(payloadJson, out snapshot))
                    {
                        if (string.IsNullOrEmpty(dto.avatarId) && !string.IsNullOrEmpty(snapshot.avatarId))
                            dto.avatarId = snapshot.avatarId;
                        if (string.IsNullOrEmpty(dto.avatarRev) && !string.IsNullOrEmpty(snapshot.avatarRev))
                            dto.avatarRev = snapshot.avatarRev;
                        if (dto.sequence <= 0) dto.sequence = snapshot.sequence;
                        if (dto.timestampUnixMs <= 0)
                            dto.timestampUnixMs = snapshot.sentAtMs > 0 ? snapshot.sentAtMs : snapshot.receivedAtMs;
                    }
                }
                return dto;
            }
            catch (Exception ex)
            {
                Debug.LogError("[DedicatedGameMessageRouter] Player state parse failed | " + ex.Message);
                return null;
            }
        }

        //* این تابع پیام پرزنس خروجی را داخل اِنولوپ استاندارد قرار می دهد.
        private string WrapPresenceEnvelope(string messageType, string payloadJson, string roomId)
        {
            return DedicatedRealtimeEnvelopeCodec.WrapPresencePayload(messageType, payloadJson, roomId);
        }

        //* این تابع زمان فعلی یونیکس میلی ثانیه را برمی گرداند.
        private long NowUnixMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        //* این تابع مقدار بول را به متن خوانا تبدیل می کند.
        private string BoolText(bool value)
        {
            return value ? "OK" : "MISSING";
        }

        /*
        توضیح مکتوب فایل:
        این اسکریپت مسیر پیام های گیم بعد از auth_ok را داخل یونیتی ددیکیتد سرور مدیریت می کند.
        فعلاً پیام player_state را می خواند، با session احراز شده تطبیق می دهد و آخرین وضعیت را ذخیره می کند.
        سپس player_state را برای بقیه کلاینت های احراز شده همان روم پخش می کند.
        برای تست تک کلاینت، پیام player_state_accepted به همان فرستنده برمی گردد.
        این فایل با GameServerClient قدیمی هیچ تداخلی ندارد.
        */
    }

    [Serializable]
    public class DedicatedPlayerStateMessageDto
    {
        public string type;
        public string userId;
        public string playerId;
        public string roomId;
        public string serverId;
        public string sessionId;
        public long sequence;
        public long timestampUnixMs;

        public float px;
        public float py;
        public float pz;

        public float rx;
        public float ry;
        public float rz;
        public float rw;
        public float vx;
        public float vy;
        public float vz;

        public string avatarId;
        public string avatarRev;
    }

    [Serializable]
    public class 
DedicatedPlayerStateBroadcastDto
    {
        public string type;
        public string userId;
        public string playerId;
        public string userName;
        public string connectionId;
        public string roomId;
        public string serverId;
        public string sessionId;

        public long sequence;
        public long clientTimestampUnixMs;
        public long serverTimestampUnixMs;

        public float px;
        public float py;
        public float pz;

        public float rx;
        public float ry;
        public float rz;
        public float rw;

        public float vx;
        public float vy;
        public float vz;

        public string avatarId;
        public string avatarRev;

        //* این تابع پیام قابل پخش player_state را از رکورد ذخیره شده می سازد.
        public static DedicatedPlayerStateBroadcastDto FromRecord(DedicatedPlayerStateRecord record)
        {
            return new DedicatedPlayerStateBroadcastDto
            {
                type = "player_state",
                userId = record.userId,
                playerId = record.playerId,
                userName = record.userName,
                connectionId = record.connectionId,
                roomId = record.roomId,
                serverId = record.serverId,
                sessionId = record.sessionId,

                sequence = record.sequence,
                clientTimestampUnixMs = record.clientTimestampUnixMs,
                serverTimestampUnixMs = record.serverTimestampUnixMs,

                px = record.px,
                py = record.py,
                pz = record.pz,

                rx = record.rx,
                ry = record.ry,
                rz = record.rz,
                rw = record.rw,

                vx = record.vx,
                vy = record.vy,
                vz = record.vz,

                avatarId = record.avatarId,
                avatarRev = record.avatarRev
            };
        }
    }

    [Serializable]
    public class DedicatedPlayerStateAcceptedDto
    {
        public string type;
        public bool ok;
        public long sequence;
        public string roomId;
        public string playerId;
        public long serverTimeUnixMs;
        public int broadcastCount;
    }

    [Serializable]
    public class DedicatedPresenceEventDto
    {
        public string type;
        public string userId;
        public string playerId;
        public string userName;
        public string connectionId;
        public string roomId;
        public string serverId;
        public string sessionId;
        public string reason;
        public long serverTimeUnixMs;
    }

    [Serializable]
    public class DedicatedGameErrorDto
    {
        public string type;
        public bool ok;
        public string reason;
        public string message;
    }
}
