using System;
using System.Threading;
using System.Threading.Tasks;
using Network_A.Auth;
using Network_A.Core;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using Network_A.DedicatedGameServer.Client;
#endif
using Network_A.UI;
using UnityEngine;
using UnityEngine.Networking;

namespace Network_A.Bootstrap
{
    //* Ø§ÛŒÙ† Ú©Ù„Ø§Ø³ Ø¯Ø± Ù‡Ø± ØµØ­Ù†Ù‡ ÙˆØ¶Ø¹ÛŒØª ÙˆØ§Ù‚Ø¹ÛŒ Ø§Ø±ØªØ¨Ø§Ø· Ø¨Ø±Ù†Ø§Ù…Ù‡ Ø¨Ø§ Ø³Ø±ÙˆØ± Ø±Ø§ Ø¨Ø±Ø±Ø³ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
    //* Ù‡Ù†Ú¯Ø§Ù… Ù‚Ø·Ø¹ ÛŒØ§ Ø¨Ø§Ø²ÛŒØ§Ø¨ÛŒ Ø§Ø±ØªØ¨Ø§Ø· ÙÙ‚Ø· ÙˆØ¶Ø¹ÛŒØª Ùˆ Ø±ÙˆÛŒØ¯Ø§Ø¯Ù‡Ø§ Ø±Ø§ Ø§Ø¹Ù„Ø§Ù… Ù…ÛŒâ€ŒÚ©Ù†Ø¯ Ùˆ Ù‡ÛŒÚ† ØµØ­Ù†Ù‡â€ŒØ§ÛŒ Ø±Ø§ ØªØºÛŒÛŒØ± Ù†Ù…ÛŒâ€ŒØ¯Ù‡Ø¯.
    [DefaultExecutionOrder(-8500)]
    public sealed class StartupNetworkSceneRouter : MonoBehaviour
    {
        #region ÙˆØ¶Ø¹ÛŒØª Ùˆ ØªÙ†Ø¸ÛŒÙ…Ø§Øª

        public enum NetworkState { Unknown, Checking, Online, InternetUnavailable, ServerUnavailable }

        public static StartupNetworkSceneRouter Instance { get; private set; }
        public static NetworkState CurrentState { get; private set; } = NetworkState.Unknown;
        public static bool IsOnline => CurrentState == NetworkState.Online;

        public static event Action<NetworkState> OnNetworkStateChanged;
        public static event Action OnNetworkLost;
        public static event Action OnNetworkRecovered;

        private const string NetworkStateMessageId = "GLOBAL_NETWORK_STATE";
        private const string NetworkCheckingMessageId = "GLOBAL_NETWORK_CHECKING";

        [Header("Ø¨Ø±Ø±Ø³ÛŒ Ø³Ù„Ø§Ù…Øª Ø³Ø±ÙˆØ±")]
        [SerializeField] private string fallbackHealthUrl = "https://dev-world-3d.metarang.com/health";
        [SerializeField, Min(3000)] private int requestTimeoutMs = 3000;
        [SerializeField, Min(10000)] private int totalDecisionTimeoutMs = 10000;
        [SerializeField, Min(0)] private int delayBetweenAttemptsMs = 200;
        [SerializeField, Min(0.5f)] private float monitorIntervalSeconds = 2f;

        private readonly SemaphoreSlim healthCheckGate = new SemaphoreSlim(1, 1);
        private CancellationTokenSource lifecycleCts;

        #endregion

        #region Ú†Ø±Ø®Ù‡ Ø­ÛŒØ§Øª

        //* Ù¾ÛŒØ´ Ø§Ø² Ø³Ø§Ø®ØªÙ‡â€ŒØ´Ø¯Ù† ØµØ­Ù†Ù‡ØŒ ÙˆØ¶Ø¹ÛŒØª Ùˆ Ø´Ù†ÙˆÙ†Ø¯Ù‡â€ŒÙ‡Ø§ÛŒ Ø¨Ø§Ù‚ÛŒâ€ŒÙ…Ø§Ù†Ø¯Ù‡ Ø§Ø² Ø§Ø¬Ø±Ø§ÛŒ Ù‚Ø¨Ù„ÛŒ Ø±Ø§ Ù¾Ø§Ú© Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Instance = null;
            CurrentState = NetworkState.Unknown;
            OnNetworkStateChanged = null;
            OnNetworkLost = null;
            OnNetworkRecovered = null;
        }

        //* ØªÙ†Ù‡Ø§ Ù†Ù…ÙˆÙ†Ù‡ Ù…Ø¹ØªØ¨Ø± Ù…Ø¯ÛŒØ± Ø´Ø¨Ú©Ù‡ Ø±Ø§ Ø¢Ù…Ø§Ø¯Ù‡ Ù…ÛŒâ€ŒÚ©Ù†Ø¯ Ùˆ Ø¢Ù† Ø±Ø§ Ù‡Ù†Ú¯Ø§Ù… ØªØºÛŒÛŒØ± ØµØ­Ù†Ù‡ Ù†Ú¯Ù‡ Ù…ÛŒâ€ŒØ¯Ø§Ø±Ø¯.
        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                NetworkFileLogger.Warning("GLOBAL_NETWORK", "Ù†Ù…ÙˆÙ†Ù‡ ØªÚ©Ø±Ø§Ø±ÛŒ Ù…Ø¯ÛŒØ± Ø³Ø±Ø§Ø³Ø±ÛŒ Ø´Ø¨Ú©Ù‡ Ø­Ø°Ù Ø´Ø¯.");

                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);
            lifecycleCts = new CancellationTokenSource();
            Application.runInBackground = true;

            NetworkFileLogger.Info("GLOBAL_NETWORK", "Ø±Ø§Ù‡â€ŒØ§Ù†Ø¯Ø§Ø²ÛŒ Ø´Ø¯ | ØªÙ†Ø¸ÛŒÙ…Ø§Øª Ø³Ø±ÙˆØ± Ø¢Ù…Ø§Ø¯Ù‡ Ø§Ø³Øª=" + ServerConfigBootstrap.HasAppliedConfiguration + " | Ù…Ø­ÛŒØ·=" + ServerConfigBootstrap.AppliedEnvironment + " | Ø±ÙˆØ´ Ø§Ø±ØªØ¨Ø§Ø·=" + ServerConfig.CurrentTransportKind + " | Ù†Ø´Ø§Ù†ÛŒ Ø³Ø±ÙˆØ±=" + ServerConfig.CurrentEndpoint + " | Ù†Ø´Ø§Ù†ÛŒ Ù¾Ø´ØªÛŒØ¨Ø§Ù†=" + fallbackHealthUrl + " | Ù…Ù‡Ù„Øª Ù‡Ø± Ø¯Ø±Ø®ÙˆØ§Ø³Øª=" + requestTimeoutMs + " | Ù…Ù‡Ù„Øª Ú©Ù„ ØªØµÙ…ÛŒÙ…=" + totalDecisionTimeoutMs);
        }

        //* Ø¯Ø± Ø´Ø±ÙˆØ¹ Ø¨Ø±Ù†Ø§Ù…Ù‡ Ø§Ø±ØªØ¨Ø§Ø· ÙˆØ§Ù‚Ø¹ÛŒ Ø¨Ø§ Ø³Ø±ÙˆØ± Ø±Ø§ Ø¨Ø±Ø±Ø³ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯ Ùˆ Ø³Ù¾Ø³ Ø¨Ø±Ø±Ø³ÛŒ Ø¯ÙˆØ±Ù‡â€ŒØ§ÛŒ Ø±Ø§ Ø¢ØºØ§Ø² Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private async void Start()
        {
            if (Instance != this) return;

            try
            {
                await CheckNowAsync();
                _ = MonitorLoopAsync(lifecycleCts.Token);
            }
            catch (OperationCanceledException)
            {
                NetworkFileLogger.Warning("GLOBAL_NETWORK", "Ø¬Ø±ÛŒØ§Ù† Ø¨Ø±Ø±Ø³ÛŒ Ø§ÙˆÙ„ÛŒÙ‡ Ø´Ø¨Ú©Ù‡ Ù„ØºÙˆ Ø´Ø¯.");
            }
            catch (Exception ex)
            {
                NetworkFileLogger.Exception("GLOBAL_NETWORK_START", ex);
            }
        }

        //* Ù‡Ù†Ú¯Ø§Ù… Ù†Ø§Ø¨ÙˆØ¯Ø´Ø¯Ù† Ù†Ù…ÙˆÙ†Ù‡ Ø§ØµÙ„ÛŒØŒ ØªÙ…Ø§Ù… Ø¹Ù…Ù„ÛŒØ§Øª Ø¯Ø± Ø­Ø§Ù„ Ø§Ø¬Ø±Ø§ Ø±Ø§ Ù„ØºÙˆ Ù…ÛŒâ€ŒÚ©Ù†Ø¯
        //* Ùˆ Ù…Ù†Ø§Ø¨Ø¹ Ù…Ø±Ø¨ÙˆØ· Ø¨Ù‡ Ù„ØºÙˆ Ø¹Ù…Ù„ÛŒØ§Øª Ø±Ø§ Ø¢Ø²Ø§Ø¯ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private void OnDestroy()
        {
            if (Instance != this) return;

            if (lifecycleCts != null)
            {
                if (!lifecycleCts.IsCancellationRequested) lifecycleCts.Cancel();

                lifecycleCts.Dispose();
                lifecycleCts = null;
            }

            Instance = null;
        }

        #endregion

        #region Ø¨Ø±Ø±Ø³ÛŒ Ø§Ø±ØªØ¨Ø§Ø·

        //* A fresh successful same-origin WebGL Health response is sufficient to wake network recovery.
        //* This confirms reachability only; Realtime/Dedicated auth and room join remain mandatory.
        public void ConfirmWebGLServerReachableFromHealth()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (Instance != this || lifecycleCts == null || lifecycleCts.IsCancellationRequested)
                return;

            SetNetworkState(NetworkState.Online, "webgl_dedicated_fresh_health_reachable");
#endif
        }

        //* Ø§Ø±ØªØ¨Ø§Ø· Ø¨Ø±Ù†Ø§Ù…Ù‡ Ø¨Ø§ Ø³Ø±ÙˆØ± Ø±Ø§ Ø¨Ø±Ø±Ø³ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯ Ùˆ Ù†ØªÛŒØ¬Ù‡ Ø±Ø§ Ø¯Ø± ÙˆØ¶Ø¹ÛŒØª Ø³Ø±Ø§Ø³Ø±ÛŒ Ù‡Ù…ÛŒÙ† ØµØ­Ù†Ù‡ Ø«Ø¨Øª Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private async Task<bool> CheckNowAsync()
        {
            bool initialCheck = CurrentState == NetworkState.Unknown;
            if (initialCheck) SetNetworkState(NetworkState.Checking, "Ø¨Ø±Ø±Ø³ÛŒ Ø§ÙˆÙ„ÛŒÙ‡ Ø§Ø±ØªØ¨Ø§Ø· Ø¨Ø§ Ø³Ø±ÙˆØ± Ø¢ØºØ§Ø² Ø´Ø¯.");

            try
            {
                ConnectivityCheckResult connectivityResult = await RunConnectivityCheckAsync(CancellationToken.None, true);

                if (connectivityResult.IsSuccess)
                {
                    SetNetworkState(NetworkState.Online, connectivityResult.Details);
                    return true;
                }

                SetNetworkState(connectivityResult.FailureState, connectivityResult.Details);
                return false;
            }
            finally
            {
                GlobalMessageManager.Clear(NetworkCheckingMessageId);
            }
        }

        //* Ø§Ø±ØªØ¨Ø§Ø· ÙˆØ§Ù‚Ø¹ÛŒ Ø¨Ø§ Ø³Ø±ÙˆØ± Ø±Ø§ Ø¨Ø¯ÙˆÙ† Ù†Ù…Ø§ÛŒØ´ Ù¾ÛŒØ§Ù…ØŒ ØªØºÛŒÛŒØ± ØµØ­Ù†Ù‡ ÛŒØ§ ØªØºÛŒÛŒØ± ÙˆØ¶Ø¹ÛŒØª Ø¹Ù…ÙˆÙ…ÛŒ Ø¨Ø±Ø±Ø³ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        public async Task<bool> CheckNetFastSilentAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            if (lifecycleCts == null || lifecycleCts.IsCancellationRequested) return false;

            try
            {
                ConnectivityCheckResult connectivityResult = await RunConnectivityCheckAsync(cancellationToken, false);
                return connectivityResult.IsSuccess;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        //* Ù…Ø³ÛŒØ± Ù…Ø´ØªØ±Ú© Ø¨Ø±Ø±Ø³ÛŒ Ø³Ù„Ø§Ù…Øª Ø±Ø§ Ø§Ø¬Ø±Ø§ Ù…ÛŒâ€ŒÚ©Ù†Ø¯ ØªØ§ Ø¨Ø±Ø±Ø³ÛŒ Ø¹Ø§Ø¯ÛŒ Ùˆ Ø¨Ø±Ø±Ø³ÛŒ Ø¨ÛŒâ€ŒØµØ¯Ø§ Ù…Ù†Ø·Ù‚ ØªÚ©Ø±Ø§Ø±ÛŒ Ù†Ø¯Ø§Ø´ØªÙ‡ Ø¨Ø§Ø´Ù†Ø¯.
        private async Task<ConnectivityCheckResult> RunConnectivityCheckAsync(CancellationToken externalToken, bool showCheckingMessage)
        {
            if (lifecycleCts == null || lifecycleCts.IsCancellationRequested) return ConnectivityCheckResult.Failure("Ù…Ø¯ÛŒØ± Ø¨Ø±Ø±Ø³ÛŒ Ø´Ø¨Ú©Ù‡ Ø¯Ø± Ø­Ø§Ù„ Ù¾Ø§ÛŒØ§Ù† Ø§Ø³Øª.");

#if UNITY_WEBGL && !UNITY_EDITOR
            // A single HTTP-200 decision shared by the global monitor, Realtime,
            // Dedicated and the WebGL parity adapter. No gRPC-Web fallback chain.
            WebGLSingleHealthAuthority.Result health = await WebGLSingleHealthAuthority.ProbeAsync();
            externalToken.ThrowIfCancellationRequested();
            if (health.Reachable)
                ConfirmWebGLServerReachableFromHealth();
            return health.Reachable
                ? ConnectivityCheckResult.Success(health.Details)
                : ConnectivityCheckResult.Failure(health.Details);
#else
            CancellationToken lifecycleToken = lifecycleCts.Token;

            using (CancellationTokenSource gateCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleToken, externalToken))
            {
                await healthCheckGate.WaitAsync(gateCts.Token);

                try
                {
                    NetworkReachability reportedReachability = Application.internetReachability;
                    NetworkFileLogger.Info("GLOBAL_NETWORK_REACHABILITY", "Ú¯Ø²Ø§Ø±Ø´ Ø¯Ø³ØªØ±Ø³ÛŒ Ø¯Ø³ØªÚ¯Ø§Ù‡=" + reportedReachability + " | Ø§ÛŒÙ† Ù…Ù‚Ø¯Ø§Ø± ÙÙ‚Ø· Ø«Ø¨Øª Ù…ÛŒâ€ŒØ´ÙˆØ¯ Ùˆ Ù…Ù„Ø§Ú© Ù†Ù‡Ø§ÛŒÛŒ Ù†ÛŒØ³Øª.");

                    int safeTotalTimeoutMs = Mathf.Clamp(totalDecisionTimeoutMs, 10000, 15000);

                    using (CancellationTokenSource totalTimeoutCts = new CancellationTokenSource(safeTotalTimeoutMs))
                    using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleToken, externalToken, totalTimeoutCts.Token))
                    {
                        return await CheckServerWithConfirmationAsync(reportedReachability, linkedCts.Token, lifecycleToken, safeTotalTimeoutMs, showCheckingMessage);
                    }
                }
                finally
                {
                    healthCheckGate.Release();
                }
            }
#endif
        }

        //* Ø§Ø¨ØªØ¯Ø§ Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒØŒ Ø³Ù¾Ø³ Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù† Ùˆ Ø¯Ø± Ù¾Ø§ÛŒØ§Ù† Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ Ø±Ø§ Ø¯ÙˆØ¨Ø§Ø±Ù‡ Ø¨Ø±Ø±Ø³ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        //* Ù¾Ø³ Ø§Ø² Ø§ÙˆÙ„ÛŒÙ† Ø´Ú©Ø³ØªØŒ ÙÙ‚Ø· Ø¯Ø± Ø¨Ø±Ø±Ø³ÛŒ Ø¹Ø§Ø¯ÛŒ Ù¾ÛŒØ§Ù… Ø¨Ø±Ø±Ø³ÛŒ Ø§Ø±ØªØ¨Ø§Ø· Ø±Ø§ Ù†Ù…Ø§ÛŒØ´ Ù…ÛŒâ€ŒØ¯Ù‡Ø¯ Ùˆ Ù…Ø³ÛŒØ± Ø¨ÛŒâ€ŒØµØ¯Ø§ Ø±Ø§Ø¨Ø· Ø±Ø§ ØªØºÛŒÛŒØ± Ù†Ù…ÛŒâ€ŒØ¯Ù‡Ø¯.
        //* Ú©Ù„ Ø§ÛŒÙ† Ø¬Ø±ÛŒØ§Ù† Ø¯Ø± Ù…Ù‡Ù„Øª Ú©Ù„ÛŒ ØªØ¹ÛŒÛŒÙ†â€ŒØ´Ø¯Ù‡ Ù…ØªÙˆÙ‚Ù Ù…ÛŒâ€ŒØ´ÙˆØ¯.
        private async Task<ConnectivityCheckResult> CheckServerWithConfirmationAsync(NetworkReachability reportedReachability, CancellationToken cancellationToken, CancellationToken lifecycleToken, int safeTotalTimeoutMs, bool showCheckingMessage)
        {
            if (GlobalAuthManager.ShouldBypassGrpcHealth || GlobalAuthManager.ShouldBypassHttpHealthBlock)
            {
                if (GlobalAuthManager.ShouldBypassGrpcHealth)
                {
                    try
                    {
                        ProbeResult devFallback = await CheckFallbackHealthAsync("GLOBAL_HEALTH_DEV_FALLBACK", cancellationToken, lifecycleToken);

                        if (devFallback.IsSuccess && devFallback.StatusCode == 200)
                        {
                            return ConnectivityCheckResult.Success(BuildSuccessDetails(reportedReachability, devFallback, 1));
                        }

                        NetworkFileLogger.Warning("GLOBAL_NETWORK_DEV_BYPASS_FORCED_ONLINE", "Global Auth dev bypass is active | HTTP /health fallback failed | forcing Online for local testing | details=" + devFallback.Details);
                        Debug.LogWarning("[DevLoginBypass] Global Auth dev bypass is active; HTTP /health fallback failed; forcing Online for local testing.");
                        return ConnectivityCheckResult.Success("Global Auth dev bypass is active | HTTP /health fallback unavailable | details=" + reportedReachability);
                    }
                    catch (OperationCanceledException)
                    {
                        if (lifecycleToken.IsCancellationRequested) throw;

                        Debug.LogWarning("[DevLoginBypass] Global Auth dev bypass is active; health check cancelled; forcing Online for local testing.");
                        return ConnectivityCheckResult.Success("Global Auth dev bypass is active | health check cancelled | details=" + reportedReachability);
                    }
                }
            }

            ProbeResult firstPrimary = null;
            ProbeResult fallback = null;
            ProbeResult finalPrimary = null;

            try
            {
                firstPrimary = await CheckPrimaryHealthAsync("GLOBAL_HEALTH_PRIMARY_1", cancellationToken, lifecycleToken);

                if (firstPrimary.IsSuccess) return ConnectivityCheckResult.Success(BuildSuccessDetails(reportedReachability, firstPrimary, 1));

                float currentDedicatedInboundAgeSeconds;
                string currentDedicatedInboundRoute;
                bool dedicatedTrafficIsRecent = TryGetWindowsDedicatedInboundEvidence(out currentDedicatedInboundAgeSeconds, out currentDedicatedInboundRoute);

                if (showCheckingMessage && !dedicatedTrafficIsRecent && (CurrentState == NetworkState.Online || CurrentState == NetworkState.Checking))
                {
                    // A single failed primary probe is only a pending check; do not turn it into a server-error popup.
                    NetworkFileLogger.Info("GLOBAL_NETWORK_PRIMARY_PENDING_CONFIRMATION", firstPrimary.Details ?? string.Empty);
                }

                await DelayBeforeNextAttemptAsync(cancellationToken);

                fallback = await CheckFallbackHealthAsync("GLOBAL_HEALTH_FALLBACK", cancellationToken, lifecycleToken);

                /*
                 * Ù¾Ø§Ø³Ø® Ù…Ø³ÛŒØ± Ø¹Ù…ÙˆÙ…ÛŒ ÙˆØ¨ ÙÙ‚Ø· Ø«Ø§Ø¨Øª Ù…ÛŒ Ú©Ù†Ø¯ Ø¯Ø§Ù…Ù†Ù‡ Ùˆ Ø§ÛŒÙ†ØªØ±Ù†Øª Ø¯Ø± Ø¯Ø³ØªØ±Ø³ Ù‡Ø³ØªÙ†Ø¯.
                 * Ø¨Ø±Ø§ÛŒ Online Ø´Ø¯Ù† Ø¨Ø±Ù†Ø§Ù…Ù‡ Ø¨Ø§ÛŒØ¯ Ù‡Ù…Ø§Ù† Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ Ù…ÙˆØ±Ø¯ Ø§Ø³ØªÙØ§Ø¯Ù‡ Ù¾Ù„ØªÙØ±Ù… Ù†ÛŒØ² Ù¾Ø§Ø³Ø® Ø¨Ø¯Ù‡Ø¯Ø›
                 * Ø¯Ø± ÙˆÛŒÙ†Ø¯ÙˆØ² Ø§ÛŒÙ† Ù…Ø³ÛŒØ± Ø¬ÛŒ Ø¢Ø± Ù¾ÛŒ Ø³ÛŒ Ù†ÛŒØªÛŒÙˆ Ø§Ø³Øª Ùˆ Ø¨Ø¯ÙˆÙ† Ø¢Ù† Auth Ùˆ Realtime Ú©Ø§Ø± Ù†Ù…ÛŒ Ú©Ù†Ù†Ø¯.
                 */
                await DelayBeforeNextAttemptAsync(cancellationToken);

                finalPrimary = await CheckPrimaryHealthAsync("GLOBAL_HEALTH_PRIMARY_2", cancellationToken, lifecycleToken);

                if (finalPrimary.IsSuccess) return ConnectivityCheckResult.Success(BuildSuccessDetails(reportedReachability, finalPrimary, 3));
            }
            catch (OperationCanceledException)
            {
                if (lifecycleToken.IsCancellationRequested) throw;
            }

            NetworkState failureState = fallback != null && fallback.IsSuccess
                ? NetworkState.ServerUnavailable
                : NetworkState.InternetUnavailable;

            string details = "Ø§Ø±ØªØ¨Ø§Ø· Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ Ø³Ø±ÙˆØ± Ù¾Ø³ Ø§Ø² Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ù‡Ø§ÛŒ ØªØ£ÛŒÛŒØ¯ÛŒ Ø¨Ø±Ù‚Ø±Ø§Ø± Ù†Ø´Ø¯ | ÙˆØ¶Ø¹ÛŒØª Ù†Ù‡Ø§ÛŒÛŒ=" + failureState + " | Ù…Ù‡Ù„Øª Ú©Ù„=" + safeTotalTimeoutMs + " | Ú¯Ø²Ø§Ø±Ø´ Ø¯Ø³ØªØ±Ø³ÛŒ Ø¯Ø³ØªÚ¯Ø§Ù‡=" + reportedReachability + " | ØªÙ„Ø§Ø´ Ù†Ø®Ø³Øª=" + FormatProbeResult(firstPrimary) + " | ØªÙ„Ø§Ø´ Ù¾Ø´ØªÛŒØ¨Ø§Ù†=" + FormatProbeResult(fallback) + " | ØªÙ„Ø§Ø´ Ù†Ù‡Ø§ÛŒÛŒ=" + FormatProbeResult(finalPrimary);

            float dedicatedInboundAgeSeconds;
            string dedicatedInboundRoute;

            if (showCheckingMessage && TryGetWindowsDedicatedInboundEvidence(out dedicatedInboundAgeSeconds, out dedicatedInboundRoute))
            {
                string preservedDetails = "Ø¯Ø±Ø®ÙˆØ§Ø³Øªâ€ŒÙ‡Ø§ÛŒ Ø³Ù„Ø§Ù…Øª Ù†Ø§Ù…ÙˆÙÙ‚ Ø¨ÙˆØ¯Ù†Ø¯ØŒ Ø§Ù…Ø§ Ø³Ø±ÙˆØ± Ø§Ø®ØªØµØ§ØµÛŒ Ù‡Ù…Ú†Ù†Ø§Ù† Ù¾Ø§Ø³Ø® Ù…ÛŒâ€ŒØ¯Ù‡Ø¯ | Ø³Ù† Ø¢Ø®Ø±ÛŒÙ† Ù¾ÛŒØ§Ù…=" + dedicatedInboundAgeSeconds.ToString("F2") + " Ø«Ø§Ù†ÛŒÙ‡ | Ù…Ø³ÛŒØ± Ø¢Ø®Ø±ÛŒÙ† Ù¾ÛŒØ§Ù…=" + dedicatedInboundRoute + " | Ø¬Ø²Ø¦ÛŒØ§Øª Ø¨Ø±Ø±Ø³ÛŒ Ø³Ù„Ø§Ù…Øª=" + details;
                NetworkFileLogger.Warning("GLOBAL_NETWORK_HEALTH_DEGRADED_DEDICATED_ACTIVE", preservedDetails);
                return ConnectivityCheckResult.Success(preservedDetails);
            }

            if (GlobalAuthManager.ShouldBypassHttpHealthBlock)
            {
                NetworkFileLogger.Warning("GLOBAL_NETWORK_DEV_BYPASS_HTTP_BLOCK", "Global Auth dev bypass: HTTP /health block disabled | details=" + details);
                Debug.LogWarning("[DevLoginBypass] Global Auth dev bypass: HTTP /health block disabled; ignoring network failure for local testing.");
                return ConnectivityCheckResult.Success("Global Auth dev bypass: HTTP /health block disabled | details=" + details);
            }

            NetworkFileLogger.Warning("GLOBAL_NETWORK_CONFIRMED_UNAVAILABLE", details);

            return ConnectivityCheckResult.Failure(details, failureState);
        }

        //* Ø¯Ø± ÙˆÛŒÙ†Ø¯ÙˆØ² ÙÙ‚Ø· Ø¯Ø±ÛŒØ§ÙØª Ù¾ÛŒØ§Ù… ØªØ§Ø²Ù‡ Ø§Ø² Ø³ÙˆÚ©Øª Ø§Ø­Ø±Ø§Ø²Ø´Ø¯Ù‡ Ø±Ø§ Ø´Ø§Ù‡Ø¯ Ø²Ù†Ø¯Ù‡â€ŒØ¨ÙˆØ¯Ù† Ø§Ø±ØªØ¨Ø§Ø· Ù…ÛŒâ€ŒØ¯Ø§Ù†Ø¯.
        private bool TryGetWindowsDedicatedInboundEvidence(out float inboundAgeSeconds, out string inboundRoute)
        {
            inboundAgeSeconds = float.PositiveInfinity;
            inboundRoute = string.Empty;

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            if (CurrentState != NetworkState.Online) return false;

            DedicatedGameServerWsClient dedicatedClient = DedicatedGameServerWsClient.Instance;
            if (dedicatedClient == null || !dedicatedClient.IsReady || !dedicatedClient.HasRecentInboundMessage(6f)) return false;

            inboundAgeSeconds = Mathf.Max(0f, Time.realtimeSinceStartup - dedicatedClient.LastInboundRealtimeSeconds);
            inboundRoute = dedicatedClient.LastInboundRoute ?? string.Empty;
            return true;
#else
            return false;
#endif
        }

        //* Ù¾ÛŒØ´ Ø§Ø² ØªÙ„Ø§Ø´ Ø¨Ø¹Ø¯ÛŒØŒ ÙØ§ØµÙ„Ù‡ Ú©ÙˆØªØ§Ù‡ ØªØ¹ÛŒÛŒÙ†â€ŒØ´Ø¯Ù‡ Ø±Ø§ Ø§Ø¹Ù…Ø§Ù„ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private async Task DelayBeforeNextAttemptAsync(CancellationToken cancellationToken)
        {
            int safeDelayMs = Mathf.Clamp(delayBetweenAttemptsMs, 0, 250);

            if (safeDelayMs <= 0) return;

            await Task.Delay(safeDelayMs, cancellationToken);
        }

        //* Ø³Ù„Ø§Ù…Øª Ø³Ø±ÙˆØ± Ø±Ø§ Ø¨Ø§ Ø±ÙˆØ´ Ø§ØµÙ„ÛŒ Ø§Ù†ØªØ®Ø§Ø¨â€ŒØ´Ø¯Ù‡ Ø¨Ø±Ø§ÛŒ Ù¾Ù„ØªÙØ±Ù… Ø¨Ø±Ø±Ø³ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private async Task<ProbeResult> CheckPrimaryHealthAsync(string logTag, CancellationToken externalToken, CancellationToken lifecycleToken)
        {
            int safeTimeoutMs = Mathf.Clamp(requestTimeoutMs, 3000, 5000);

            using (CancellationTokenSource timeoutCts = new CancellationTokenSource(safeTimeoutMs))
            using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, externalToken))
            {
                try
                {
                    if (!ServerConfigBootstrap.HasAppliedConfiguration) return ProbeResult.Failure("Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ", 0, "ØªÙ†Ø¸ÛŒÙ…Ø§Øª Ù…Ø±Ú©Ø²ÛŒ Ø³Ø±ÙˆØ± Ù‡Ù†ÙˆØ² Ø§Ø¹Ù…Ø§Ù„ Ù†Ø´Ø¯Ù‡ Ø§Ø³Øª.");

                    ApiResult<byte[]> result;

                    if (ServerConfig.IsGrpcNative())
                    {
#if UNITY_EDITOR || UNITY_STANDALONE_WIN || UNITY_ANDROID
                        result = await GrpcNativeUnaryClient.SendAsync(ServerConfig.HealthServiceName, "Check", AuthProtoMapper.EncodeEmptyRequest(), false, null, linkedCts.Token, logTag);
#else
                        result = ApiResult<byte[]>.Failure("Ø¨Ø±Ø±Ø³ÛŒ Ø³Ù„Ø§Ù…Øª Ø¨Ø§ Ø±ÙˆØ´ Ø§Ø±ØªØ¨Ø§Ø· Ø¨ÙˆÙ…ÛŒ Ø¨Ø±Ø§ÛŒ Ø§ÛŒÙ† Ù¾Ù„ØªÙØ±Ù… ÙØ¹Ø§Ù„ Ù†ÛŒØ³Øª.", 0, true);
#endif
                    }
                    else
                    {
                        byte[] frame = AuthProtoMapper.EncodeGrpcWebUnaryRequest(AuthProtoMapper.EncodeEmptyRequest());

                        result = await RequestManager.Send<byte[]>(ServerConfig.HealthUrl, UnityWebRequest.kHttpVerbPOST, frame, false, AuthService.BuildGrpcWebHeaders(), linkedCts.Token, logTag);
                    }

                    if (result != null && result.IsSuccess) return ProbeResult.Success("Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ", result.StatusCode, "Ø¨Ø±Ø±Ø³ÛŒ Ø³Ù„Ø§Ù…Øª Ø§ØµÙ„ÛŒ Ù…ÙˆÙÙ‚ Ø¨ÙˆØ¯.");

                    return ProbeResult.Failure("Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ", result != null ? result.StatusCode : 0, BuildPrimaryFailureReason(result));
                }
                catch (OperationCanceledException)
                {
                    if (lifecycleToken.IsCancellationRequested) throw;

                    return ProbeResult.Failure("Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ", 0, "Ù…Ù‡Ù„Øª Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ù¾Ø³ Ø§Ø² " + safeTimeoutMs + " Ù…ÛŒÙ„ÛŒâ€ŒØ«Ø§Ù†ÛŒÙ‡ Ù¾Ø§ÛŒØ§Ù† ÛŒØ§ÙØª.");
                }
                catch (Exception ex)
                {
                    return ProbeResult.Failure("Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ", 0, ex.Message);
                }
            }
        }

        //* Ù…Ø³ÛŒØ± Ø¹Ù…ÙˆÙ…ÛŒ Ø³Ù„Ø§Ù…Øª Ø³Ø±ÙˆØ± Ø±Ø§ Ø±ÙˆÛŒ Ø§Ø±ØªØ¨Ø§Ø· Ø§Ù…Ù† ÙˆØ¨ Ø¨Ø±Ø±Ø³ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        //* Ø¯Ø±ÛŒØ§ÙØª Ù‡Ø± Ù¾Ø§Ø³Ø® Ù…Ø¹ØªØ¨Ø± Ø§Ø² Ø³Ø±ÙˆØ±ØŒ Ø¨Ø±Ù‚Ø±Ø§Ø± Ø¨ÙˆØ¯Ù† Ù…Ø³ÛŒØ± Ø§Ø±ØªØ¨Ø§Ø·ÛŒ Ø±Ø§ Ø«Ø§Ø¨Øª Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private async Task<ProbeResult> CheckFallbackHealthAsync(string logTag, CancellationToken externalToken, CancellationToken lifecycleToken)
        {
            if (string.IsNullOrWhiteSpace(fallbackHealthUrl)) return ProbeResult.Failure("Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù†", 0, "Ù†Ø´Ø§Ù†ÛŒ Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù† Ø®Ø§Ù„ÛŒ Ø§Ø³Øª.");

            int safeTimeoutMs = Mathf.Clamp(requestTimeoutMs, 3000, 5000);

            using (CancellationTokenSource timeoutCts = new CancellationTokenSource(safeTimeoutMs))
            using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, externalToken))
            using (UnityWebRequest request = UnityWebRequest.Get(fallbackHealthUrl.Trim()))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = Mathf.Max(1, Mathf.CeilToInt(safeTimeoutMs / 1000f));

                request.SetRequestHeader("X-Metaverse-Client", Application.platform.ToString());
                request.SetRequestHeader("X-Metaverse-Version", Application.version);

                NetworkFileLogger.Info(logTag, "Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù† Ø§Ø±Ø³Ø§Ù„ Ø´Ø¯ | Ù†Ø´Ø§Ù†ÛŒ=" + fallbackHealthUrl + " | Ù…Ù‡Ù„Øª=" + safeTimeoutMs);

                try
                {
                    UnityWebRequestAsyncOperation operation = request.SendWebRequest();

                    while (!operation.isDone)
                    {
                        if (linkedCts.Token.IsCancellationRequested)
                        {
                            request.Abort();
                            linkedCts.Token.ThrowIfCancellationRequested();
                        }

                        await Task.Yield();
                    }

                    long responseCode = request.responseCode;

                    //* ÙˆØ¬ÙˆØ¯ Ú©Ø¯ Ù¾Ø§Ø³Ø® ÛŒØ¹Ù†ÛŒ Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ø¨Ù‡ ÛŒÚ© Ø³Ø±ÙˆØ± ÙˆØ¨ Ø±Ø³ÛŒØ¯Ù‡ Ø§Ø³Øª.
                    if (responseCode > 0)
                    {
                        string responseDetails = "Ø³Ø±ÙˆØ± Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù† Ù¾Ø§Ø³Ø® Ø¯Ø§Ø¯ | Ú©Ø¯ ÙˆØ¶Ø¹ÛŒØª=" + responseCode + " | Ù†ØªÛŒØ¬Ù‡=" + request.result;

                        NetworkFileLogger.Info(logTag, responseDetails);

                        return ProbeResult.Success("Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù†", (int)responseCode, responseDetails);
                    }

                    return ProbeResult.Failure("Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù†", 0, request.error ?? "Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù† Ø¨Ø¯ÙˆÙ† Ú©Ø¯ Ù¾Ø§Ø³Ø® Ù¾Ø§ÛŒØ§Ù† ÛŒØ§ÙØª.");
                }
                catch (OperationCanceledException)
                {
                    request.Abort();

                    if (lifecycleToken.IsCancellationRequested) throw;

                    return ProbeResult.Failure("Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù†", 0, "Ù…Ù‡Ù„Øª Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ù¾Ø³ Ø§Ø² " + safeTimeoutMs + " Ù…ÛŒÙ„ÛŒâ€ŒØ«Ø§Ù†ÛŒÙ‡ Ù¾Ø§ÛŒØ§Ù† ÛŒØ§ÙØª.");
                }
                catch (Exception ex)
                {
                    request.Abort();

                    return ProbeResult.Failure("Ù…Ø³ÛŒØ± Ù¾Ø´ØªÛŒØ¨Ø§Ù†", 0, ex.Message);
                }
            }
        }

        //* Ø¹Ù„Øª Ø´Ú©Ø³Øª Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ Ø±Ø§ Ø¨Ø±Ø§ÛŒ Ø«Ø¨Øª Ø¯Ø± Ú¯Ø²Ø§Ø±Ø´ Ø¢Ù…Ø§Ø¯Ù‡ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private string BuildPrimaryFailureReason(ApiResult<byte[]> result)
        {
            if (result == null) return "Ù†ØªÛŒØ¬Ù‡ Ø¨Ø±Ø±Ø³ÛŒ Ø³Ù„Ø§Ù…Øª Ø³Ø±ÙˆØ± Ø®Ø§Ù„ÛŒ Ø§Ø³Øª.";

            string error = result.ErrorMessage ?? string.Empty;
            string body = result.RawBody ?? string.Empty;

            if (string.IsNullOrWhiteSpace(body)) return string.IsNullOrWhiteSpace(error) ? "Ø¹Ù„Øª Ø´Ú©Ø³Øª Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ Ù…Ø´Ø®Øµ Ù†ÛŒØ³Øª." : error;

            if (string.IsNullOrWhiteSpace(error)) return body;

            return error + " | " + body;
        }

        //* Ù†ØªÛŒØ¬Ù‡ Ù…ÙˆÙÙ‚ Ø¨Ø±Ø±Ø³ÛŒ Ø±Ø§ Ù‡Ù…Ø±Ø§Ù‡ Ø¨Ø§ Ù…Ù†Ø¨Ø¹ Ù¾Ø§Ø³Ø® Ø¯Ø± Ú¯Ø²Ø§Ø±Ø´ Ø«Ø¨Øª Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private string BuildSuccessDetails(NetworkReachability reportedReachability, ProbeResult successfulProbe, int attemptNumber)
        {
            string details = "Ø§Ø±ØªØ¨Ø§Ø· Ø¨Ø§ Ø³Ø±ÙˆØ± ØªØ£ÛŒÛŒØ¯ Ø´Ø¯ | Ø´Ù…Ø§Ø±Ù‡ ØªÙ„Ø§Ø´=" + attemptNumber + " | Ù…Ù†Ø¨Ø¹ Ù¾Ø§Ø³Ø®=" + successfulProbe.Source + " | Ú©Ø¯ ÙˆØ¶Ø¹ÛŒØª=" + successfulProbe.StatusCode + " | Ú¯Ø²Ø§Ø±Ø´ Ø¯Ø³ØªØ±Ø³ÛŒ Ø¯Ø³ØªÚ¯Ø§Ù‡=" + reportedReachability + " | Ø¬Ø²Ø¦ÛŒØ§Øª=" + successfulProbe.Details;

            if (reportedReachability == NetworkReachability.NotReachable) NetworkFileLogger.Warning("GLOBAL_NETWORK_REACHABILITY_MISMATCH", "Ø¯Ø³ØªÚ¯Ø§Ù‡ Ù†Ø¨ÙˆØ¯ Ø¯Ø³ØªØ±Ø³ÛŒ Ø±Ø§ Ú¯Ø²Ø§Ø±Ø´ Ú©Ø±Ø¯ØŒ Ø§Ù…Ø§ Ø³Ø±ÙˆØ± Ù¾Ø§Ø³Ø® Ø¯Ø§Ø¯Ø› Ù¾Ø§Ø³Ø® Ø³Ø±ÙˆØ± Ù…Ù„Ø§Ú© Ù‚Ø±Ø§Ø± Ú¯Ø±ÙØª.");

            return details;
        }

        //* Ù†ØªÛŒØ¬Ù‡ Ù‡Ø± ØªÙ„Ø§Ø´ Ø±Ø§ Ø¨Ù‡ ÛŒÚ© Ù…ØªÙ† Ú©ÙˆØªØ§Ù‡ Ø¨Ø±Ø§ÛŒ Ú¯Ø²Ø§Ø±Ø´ Ù†Ù‡Ø§ÛŒÛŒ ØªØ¨Ø¯ÛŒÙ„ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private string FormatProbeResult(ProbeResult result)
        {
            if (result == null) return "Ø§Ø¬Ø±Ø§ Ù†Ø´Ø¯";

            return "Ù…Ù†Ø¨Ø¹=" + result.Source + ", Ù…ÙˆÙÙ‚=" + result.IsSuccess + ", Ú©Ø¯=" + result.StatusCode + ", Ø¹Ù„Øª=" + result.Details;
        }

        //* Ø¨Ø±Ø±Ø³ÛŒ Ø¯ÙˆØ±Ù‡â€ŒØ§ÛŒ Ø´Ø¨Ú©Ù‡ Ø±Ø§ Ø§Ø¬Ø±Ø§ Ù…ÛŒâ€ŒÚ©Ù†Ø¯ Ùˆ Ù¾ÛŒØ´ Ø§Ø² Ù‡Ø± Ø¨Ø±Ø±Ø³ÛŒ ØµØ¨Ø± Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        private async Task MonitorLoopAsync(CancellationToken cancellationToken)
        {
            NetworkFileLogger.Info("GLOBAL_NETWORK_MONITOR", "Ù…Ø§Ù†ÛŒØªÙˆØ± Ø¯ÙˆØ±Ù‡â€ŒØ§ÛŒ Ø´Ø¨Ú©Ù‡ Ø¢ØºØ§Ø² Ø´Ø¯.");

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    int delayMs = Mathf.RoundToInt(Mathf.Max(0.5f, monitorIntervalSeconds) * 1000f);

                    await Task.Delay(delayMs, cancellationToken);
                    await CheckNowAsync();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    NetworkFileLogger.Exception("GLOBAL_NETWORK_MONITOR", ex);
                }
            }

            NetworkFileLogger.Info("GLOBAL_NETWORK_MONITOR", "Ù…Ø§Ù†ÛŒØªÙˆØ± Ø¯ÙˆØ±Ù‡â€ŒØ§ÛŒ Ø´Ø¨Ú©Ù‡ Ù…ØªÙˆÙ‚Ù Ø´Ø¯.");
        }


        #endregion

        #region ÙˆØ¶Ø¹ÛŒØª Ùˆ Ø±ÙˆÛŒØ¯Ø§Ø¯Ù‡Ø§

        //* ÙˆØ¶Ø¹ÛŒØª Ø³Ø±Ø§Ø³Ø±ÛŒ Ø´Ø¨Ú©Ù‡ Ø±Ø§ ÙÙ‚Ø· Ù‡Ù†Ú¯Ø§Ù… ØªØºÛŒÛŒØ± ÙˆØ§Ù‚Ø¹ÛŒ Ø¨Ù‡â€ŒØ±ÙˆØ²Ø±Ø³Ø§Ù†ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.
        //* Ù¾ÛŒØ§Ù… Ø¨Ø±Ø±Ø³ÛŒ ÛŒØ§ Ù‚Ø·Ø¹ÛŒ Ø±Ø§ Ù¾ÛŒØ´ Ø§Ø² Ø¢Ú¯Ø§Ù‡â€ŒÚ©Ø±Ø¯Ù† Ø´Ù†ÙˆÙ†Ø¯Ù‡â€ŒÙ‡Ø§ Ù†Ù…Ø§ÛŒØ´ Ù…ÛŒâ€ŒØ¯Ù‡Ø¯ Ùˆ Ø³Ù¾Ø³ Ø±ÙˆÛŒØ¯Ø§Ø¯Ù‡Ø§ÛŒ Ù…Ø±Ø¨ÙˆØ· Ø±Ø§ Ù…ÛŒâ€ŒÙØ±Ø³ØªØ¯.
        private void SetNetworkState(NetworkState newState, string technicalDetails)
        {
            NetworkState previousState = CurrentState;

            if (previousState == newState) return;

            CurrentState = newState;
            bool networkLost = previousState == NetworkState.Online && (newState == NetworkState.InternetUnavailable || newState == NetworkState.ServerUnavailable);
            bool networkRecovered = (previousState == NetworkState.InternetUnavailable || previousState == NetworkState.ServerUnavailable) && newState == NetworkState.Online;

            NetworkFileLogger.Info("GLOBAL_NETWORK_STATE", "Ù‚Ø¨Ù„ÛŒ=" + previousState + " | ÙØ¹Ù„ÛŒ=" + newState + " | Ø±ÙˆØ´ Ø§Ø±ØªØ¨Ø§Ø·=" + ServerConfig.CurrentTransportKind + " | Ù†Ø´Ø§Ù†ÛŒ Ø³Ø±ÙˆØ±=" + ServerConfig.CurrentEndpoint + " | Ø¬Ø²Ø¦ÛŒØ§Øª=" + (technicalDetails ?? string.Empty));

#if UNITY_WEBGL && !UNITY_EDITOR
            // WebGL reachability has ONE HTTP authority and ONE gameplay UI owner.
            // Keep state/events for GlobalAuthManager, Realtime and Dedicated, but
            // do not let the Router show its own competing network popup.
            // The Dedicated binder may show the confirmed /health outage only.
            GlobalMessageManager.Clear(NetworkCheckingMessageId);
            GlobalMessageManager.Clear(NetworkStateMessageId);
#else
            if (newState == NetworkState.Checking)
            {
                GlobalMessageManager.ShowNetworkChecking(NetworkCheckingMessageId, "Ø¨Ø±Ø±Ø³ÛŒ Ø§Ø±ØªØ¨Ø§Ø·", "Ø§Ø±ØªØ¨Ø§Ø· Ø¨Ø§ Ø³Ø±ÙˆØ± Ø¯Ø± Ø­Ø§Ù„ Ø¨Ø±Ø±Ø³ÛŒ Ø§Ø³Øª. Ù„Ø·ÙØ§Ù‹ Ú†Ù†Ø¯ Ù„Ø­Ø¸Ù‡ Ù…Ù†ØªØ¸Ø± Ø¨Ù…Ø§Ù†ÛŒØ¯.", technicalDetails ?? string.Empty);
            }
            else if (newState == NetworkState.InternetUnavailable)
            {
                GlobalMessageManager.Clear(NetworkCheckingMessageId);
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                // HTTP status 0 is no HTTP response, NOT evidence that the user's Internet is off.
                // This changes only the visible message; the state and recovery events remain intact.
                bool noVerifiedHttpResponse = !string.IsNullOrEmpty(technicalDetails) &&
                    technicalDetails.StartsWith("windows_get_health_only | httpStatus=0", StringComparison.Ordinal);
                if (noVerifiedHttpResponse)
                {
                    GlobalMessageManager.ShowNetworkChecking(NetworkStateMessageId,
                        "Ø¯Ø± Ø­Ø§Ù„ Ø¨Ø±Ø±Ø³ÛŒ Ø§Ø±ØªØ¨Ø§Ø·",
                        "Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ø³Ù„Ø§Ù…Øª Ø³Ø±ÙˆØ± Ù‡Ù†ÙˆØ² Ù¾Ø§Ø³Ø® Ù…Ø¹ØªØ¨Ø± Ù†Ú¯Ø±ÙØªÙ‡ Ø§Ø³Øª. Ù‚Ø·Ø¹ Ø§ÛŒÙ†ØªØ±Ù†Øª ØªØ£ÛŒÛŒØ¯ Ù†Ø´Ø¯Ù‡Ø› Ø¨Ø±Ù†Ø§Ù…Ù‡ Ø®ÙˆØ¯Ú©Ø§Ø± Ø¯ÙˆØ¨Ø§Ø±Ù‡ Ø¨Ø±Ø±Ø³ÛŒ Ù…ÛŒâ€ŒÚ©Ù†Ø¯.",
                        technicalDetails);
                }
                else
#endif
                {
                    GlobalMessageManager.ShowInternetUnavailable(NetworkStateMessageId, "Ø§ÛŒÙ†ØªØ±Ù†Øª Ù‚Ø·Ø¹ Ø´Ø¯", "Ø§Ø±ØªØ¨Ø§Ø· Ø¨Ø§ Ø³Ø±ÙˆØ± Ø¨Ø±Ù‚Ø±Ø§Ø± Ù†ÛŒØ³Øª. Ù¾Ø³ Ø§Ø² Ø¨Ø§Ø²Ú¯Ø´Øª Ø§ÛŒÙ†ØªØ±Ù†Øª Ø¨Ø§Ø²ÛŒØ§Ø¨ÛŒ Ø¯Ø± Ù‡Ù…ÛŒÙ† ØµØ­Ù†Ù‡ Ø§Ù†Ø¬Ø§Ù… Ù…ÛŒâ€ŒØ´ÙˆØ¯.", technicalDetails ?? string.Empty, null);
                }
            }
            else if (newState == NetworkState.ServerUnavailable)
            {
                GlobalMessageManager.Clear(NetworkCheckingMessageId);
                GlobalMessageManager.ShowServerUnavailable(NetworkStateMessageId, "Ø³Ø±ÙˆØ± Ø¯Ø± Ø¯Ø³ØªØ±Ø³ Ù†ÛŒØ³Øª", "Ø§ÛŒÙ†ØªØ±Ù†Øª Ø¨Ø±Ù‚Ø±Ø§Ø± Ø§Ø³ØªØŒ Ø§Ù…Ø§ Ù…Ø³ÛŒØ± Ø§ØµÙ„ÛŒ Ø³Ø±ÙˆØ± Ù‡Ù†ÙˆØ² Ø¢Ù…Ø§Ø¯Ù‡ Ù†ÛŒØ³Øª. Ø¨Ø§Ø²ÛŒØ§Ø¨ÛŒ Ø¨Ù‡ ØµÙˆØ±Øª Ø®ÙˆØ¯Ú©Ø§Ø± Ø§Ø¯Ø§Ù…Ù‡ Ø¯Ø§Ø±Ø¯.", technicalDetails ?? string.Empty, null);
            }
            else if (networkRecovered)
            {
                GlobalMessageManager.Clear(NetworkCheckingMessageId);
                GlobalMessageManager.ShowNetworkRecovering(NetworkStateMessageId, "Ø¯Ø± Ø­Ø§Ù„ ÙˆØ±ÙˆØ¯ Ù…Ø¬Ø¯Ø¯", "Ø§Ø±ØªØ¨Ø§Ø· Ø¨Ø§ Ø³Ø±ÙˆØ± Ø¨Ø±Ù‚Ø±Ø§Ø± Ø´Ø¯. ÙˆØ±ÙˆØ¯ Ù…Ø¬Ø¯Ø¯ Ø¯Ø± Ø­Ø§Ù„ Ø§Ù†Ø¬Ø§Ù… Ø§Ø³Øª.", technicalDetails ?? string.Empty);
            }
            else if (newState == NetworkState.Online)
            {
                GlobalMessageManager.Clear(NetworkCheckingMessageId);
                GlobalMessageManager.Clear(NetworkStateMessageId);
            }
#endif

            Action<NetworkState> stateChangedHandler = OnNetworkStateChanged;

            if (stateChangedHandler != null)
            {
                try
                {
                    stateChangedHandler(newState);
                }
                catch (Exception ex)
                {
                    NetworkFileLogger.Exception("GLOBAL_NETWORK_STATE_EVENT", ex);
                }
            }

            if (networkLost)
            {
                Action lostHandler = OnNetworkLost;

                if (lostHandler != null)
                {
                    try
                    {
                        lostHandler();
                    }
                    catch (Exception ex)
                    {
                        NetworkFileLogger.Exception("GLOBAL_NETWORK_LOST_EVENT", ex);
                    }
                }

            }
            if (networkRecovered)
            {
                Action recoveredHandler = OnNetworkRecovered;

                if (recoveredHandler != null)
                {
                    try
                    {
                        recoveredHandler();
                    }
                    catch (Exception ex)
                    {
                        NetworkFileLogger.Exception("GLOBAL_NETWORK_RECOVERED_EVENT", ex);
                    }
                }
            }
        }

        #endregion

        #region Ù…Ø¯Ù„â€ŒÙ‡Ø§ÛŒ Ù†ØªÛŒØ¬Ù‡

        //* Ù†ØªÛŒØ¬Ù‡ ÛŒÚ© Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ù…Ù†ÙØ±Ø¯ Ø¨Ø±Ø±Ø³ÛŒ Ø³Ù„Ø§Ù…Øª Ø±Ø§ Ù†Ú¯Ù‡ Ù…ÛŒâ€ŒØ¯Ø§Ø±Ø¯.
        private sealed class ProbeResult
        {
            public bool IsSuccess;
            public string Source;
            public int StatusCode;
            public string Details;

            //* Ù†ØªÛŒØ¬Ù‡ Ù…ÙˆÙÙ‚ ÛŒÚ© Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ø³Ù„Ø§Ù…Øª Ø±Ø§ Ù‡Ù…Ø±Ø§Ù‡ Ø¨Ø§ Ù…Ù†Ø¨Ø¹ Ùˆ Ú©Ø¯ Ù¾Ø§Ø³Ø® Ù…ÛŒâ€ŒØ³Ø§Ø²Ø¯.
            public static ProbeResult Success(string source, int statusCode, string details) => new ProbeResult { IsSuccess = true, Source = source ?? string.Empty, StatusCode = statusCode, Details = details ?? string.Empty };

            //* Ù†ØªÛŒØ¬Ù‡ Ù†Ø§Ù…ÙˆÙÙ‚ ÛŒÚ© Ø¯Ø±Ø®ÙˆØ§Ø³Øª Ø³Ù„Ø§Ù…Øª Ø±Ø§ Ù‡Ù…Ø±Ø§Ù‡ Ø¨Ø§ Ù…Ù†Ø¨Ø¹ Ùˆ Ø¹Ù„Øª Ø´Ú©Ø³Øª Ù…ÛŒâ€ŒØ³Ø§Ø²Ø¯.
            public static ProbeResult Failure(string source, int statusCode, string details) => new ProbeResult { IsSuccess = false, Source = source ?? string.Empty, StatusCode = statusCode, Details = details ?? string.Empty };
        }

        //* Ù†ØªÛŒØ¬Ù‡ Ù†Ù‡Ø§ÛŒÛŒ Ø³Ù‡ Ø¯Ø±Ø®ÙˆØ§Ø³Øª ØªØ£ÛŒÛŒØ¯ÛŒ Ø±Ø§ Ù†Ú¯Ù‡ Ù…ÛŒâ€ŒØ¯Ø§Ø±Ø¯.
        private sealed class ConnectivityCheckResult
        {
            public bool IsSuccess;
            public string Details;
            public NetworkState FailureState;

            //* Ù†ØªÛŒØ¬Ù‡ Ù…ÙˆÙÙ‚ Ø¨Ø±Ø±Ø³ÛŒ Ú©Ø§Ù…Ù„ Ø§Ø±ØªØ¨Ø§Ø· Ø±Ø§ Ø¨Ø§ Ø¬Ø²Ø¦ÛŒØ§Øª Ù‚Ø·Ø¹ÛŒ Ù…ÛŒâ€ŒØ³Ø§Ø²Ø¯.
            public static ConnectivityCheckResult Success(string details) => new ConnectivityCheckResult { IsSuccess = true, Details = details ?? string.Empty, FailureState = NetworkState.Online };

            //* Ù†ØªÛŒØ¬Ù‡ Ù†Ø§Ù…ÙˆÙÙ‚ Ø¨Ø±Ø±Ø³ÛŒ Ú©Ø§Ù…Ù„ Ø§Ø±ØªØ¨Ø§Ø· Ø±Ø§ Ù‡Ù…Ø±Ø§Ù‡ Ø¨Ø§ Ù†ÙˆØ¹ ÙˆØ§Ù‚Ø¹ÛŒ Ù‚Ø·Ø¹ÛŒ Ù…ÛŒâ€ŒØ³Ø§Ø²Ø¯.
            public static ConnectivityCheckResult Failure(string details, NetworkState failureState = NetworkState.InternetUnavailable)
            {
                NetworkState safeFailureState = failureState == NetworkState.ServerUnavailable
                    ? NetworkState.ServerUnavailable
                    : NetworkState.InternetUnavailable;

                return new ConnectivityCheckResult
                {
                    IsSuccess = false,
                    Details = details ?? string.Empty,
                    FailureState = safeFailureState
                };
            }
        }

        #endregion

        //* Ù¾Ø§ÛŒØ§Ù† Ø§ÛŒÙ† Ø§Ø³Ú©Ø±ÛŒÙ¾Øª: Ø§ÛŒÙ† Ù…Ø¯ÛŒØ± ÙÙ‚Ø· Ø³Ù„Ø§Ù…Øª Ø§Ø±ØªØ¨Ø§Ø· Ø±Ø§ Ù…ÛŒâ€ŒØ³Ù†Ø¬Ø¯ØŒ ÙˆØ¶Ø¹ÛŒØª Ø³Ø±Ø§Ø³Ø±ÛŒ Ø±Ø§ Ø§Ø¹Ù„Ø§Ù… Ù…ÛŒâ€ŒÚ©Ù†Ø¯ Ùˆ Ù‡ÛŒÚ† ØµØ­Ù†Ù‡â€ŒØ§ÛŒ Ø±Ø§ ØªØºÛŒÛŒØ± Ù†Ù…ÛŒâ€ŒØ¯Ù‡Ø¯.
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    // The ONE reachability authority for the WebGL client. The endpoint is always
    // GET /health on the game's origin, and ONLY HTTP 200 counts as reachable.
    // All callers share one in-flight request and a short result cache.
    public static class WebGLSingleHealthAuthority
    {
        public struct Result
        {
            public bool Reachable;
            public int StatusCode;
            public string Url;
            public string HealthStatus;
            public string Details;
        }

        private const string FallbackUrl = "https://dev-world-3d.metarang.com/health";
        private const float TimeoutSeconds = 3f;
        private const float MinimumIntervalSeconds = 1f;
        private static Task<Result> inFlight;
        private static Result lastResult;
        private static float lastCompletedAt = -1f;
        private static bool hasLoggedStatus;
        private static bool lastLoggedReachable;
        private static float lastLoggedAt = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            inFlight = null;
            lastResult = default(Result);
            lastCompletedAt = -1f;
            hasLoggedStatus = false;
            lastLoggedReachable = false;
            lastLoggedAt = -1f;
        }

        public static Task<Result> ProbeAsync()
        {
            if (inFlight != null && !inFlight.IsCompleted)
                return inFlight;

            float now = Time.realtimeSinceStartup;
            if (lastCompletedAt >= 0f && now >= lastCompletedAt &&
                now - lastCompletedAt < MinimumIntervalSeconds)
                return Task.FromResult(lastResult);

            inFlight = SendOnceAsync();
            return inFlight;
        }

        private static string BuildUrl()
        {
            string url = FallbackUrl;
            if (Uri.TryCreate(Application.absoluteURL, UriKind.Absolute, out Uri pageUri) &&
                (pageUri.Scheme == Uri.UriSchemeHttps || pageUri.Scheme == Uri.UriSchemeHttp))
                url = pageUri.GetLeftPart(UriPartial.Authority) + "/health";

            return url + (url.Contains("?") ? "&" : "?") +
                   "healthProbe=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        [Serializable]
        private sealed class PublicHealthPayload
        {
            public bool success;
            public string status;
        }

        private static async Task<Result> SendOnceAsync()
        {
            string url = BuildUrl();
            float startedAt = Time.realtimeSinceStartup;
            Result result = new Result
            {
                Reachable = false,
                StatusCode = 0,
                Url = url,
                HealthStatus = string.Empty,
                Details = "webgl_single_health_no_response"
            };

            try
            {
                using (UnityWebRequest request = UnityWebRequest.Get(url))
                {
                    request.timeout = Mathf.CeilToInt(TimeoutSeconds);
                    request.SetRequestHeader("Accept", "application/json");
                    request.SetRequestHeader("Cache-Control", "no-cache, no-store, max-age=0");
                    request.SetRequestHeader("Pragma", "no-cache");
                    UnityWebRequestAsyncOperation operation = request.SendWebRequest();
                    float deadline = startedAt + TimeoutSeconds;
                    while (!operation.isDone && Time.realtimeSinceStartup < deadline)
                        await Task.Yield();

                    bool timedOut = !operation.isDone;
                    if (timedOut) request.Abort();
                    result.StatusCode = (int)request.responseCode;
                    result.Reachable = !timedOut && result.StatusCode == 200 &&
                                       request.result == UnityWebRequest.Result.Success;

                    if (result.Reachable && request.downloadHandler != null)
                    {
                        try
                        {
                            PublicHealthPayload payload =
                                JsonUtility.FromJson<PublicHealthPayload>(request.downloadHandler.text);
                            if (payload != null && payload.success)
                                result.HealthStatus = payload.status ?? string.Empty;
                        }
                        catch (Exception) { /* Status 200 remains the only decision. */ }
                    }

                    result.Details = "WEBGL_SINGLE_HEALTH | reachable=" + result.Reachable +
                        " | httpStatus=" + result.StatusCode +
                        " | timedOut=" + timedOut +
                        " | healthStatus=" + result.HealthStatus +
                        " | result=" + request.result +
                        " | error=" + (request.error ?? string.Empty) +
                        " | url=" + url;
                }
            }
            catch (Exception ex)
            {
                result.Details = "WEBGL_SINGLE_HEALTH | reachable=False | requestError=" +
                                 ex.Message + " | url=" + url;
            }
            finally
            {
                lastResult = result;
                lastCompletedAt = Time.realtimeSinceStartup;
                // Mobile logging stays low-volume: only a state change or
                // one periodic sample, never each probe or each consumer.
                if (!hasLoggedStatus || result.Reachable != lastLoggedReachable ||
                    lastLoggedAt < 0f || lastCompletedAt - lastLoggedAt >= 30f)
                {
                    Debug.Log(result.Details);
                    hasLoggedStatus = true;
                    lastLoggedReachable = result.Reachable;
                    lastLoggedAt = lastCompletedAt;
                }
            }

            return result;
        }
    }
#endif
}
