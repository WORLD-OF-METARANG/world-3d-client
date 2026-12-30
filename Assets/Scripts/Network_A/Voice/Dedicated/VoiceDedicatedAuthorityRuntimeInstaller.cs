#if UNITY_SERVER
using System;
using Network_A.GameServer;
using Network_A.GameServer.Gameplay;
using Network_A.GameServer.Players;
using UnityEngine;

namespace Network_A.Voice.Dedicated
{
    [DefaultExecutionOrder(11900)]
    [DisallowMultipleComponent]
    public sealed class VoiceDedicatedAuthorityRuntimeInstaller : MonoBehaviour
    {
        private const string RootName = "Voice_Dedicated_Authority_Runtime";
        private const long BenchmarkConfirmedStabilityDelayMs = 1000;
        private const float BindRetryIntervalSeconds = 0.5f;

        private float nextBindAt;
        private bool configured;

        //* این تابع ریشه نصب‌کننده را پس از بارگذاری صحنه سرور اختصاصی ایجاد می‌کند.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            VoiceDedicatedAuthorityRuntimeInstaller existing =
                FindFirstObjectByType<VoiceDedicatedAuthorityRuntimeInstaller>(
                    FindObjectsInactive.Include);
            if (existing != null) return;

            GameObject root = new GameObject(RootName);
            DontDestroyOnLoad(root);
            root.AddComponent<VoiceDedicatedAuthorityRuntimeInstaller>();

            Debug.Log(
                "VOICE_V3_DEDICATED_AUTHORITY_INSTALLER=READY" +
                " | wrapperOnly=True" +
                " | stabilityDelayMs=" + BenchmarkConfirmedStabilityDelayMs);
        }

        //* این تابع تا برقراری اتصال کامل اجزای صوت سرور اختصاصی تلاش را تکرار می‌کند.
        private void Update()
        {
            if (configured) return;
            if (Time.realtimeSinceStartup < nextBindAt) return;

            nextBindAt = Time.realtimeSinceStartup + BindRetryIntervalSeconds;
            TryBind();
        }

        //* این تابع وابستگی‌های صحنه را می‌یابد و سه جزء صوت سرور اختصاصی را پیکربندی می‌کند.
        private void TryBind()
        {
            DedicatedServerRuntime runtime =
                FindFirstObjectByType<DedicatedServerRuntime>(
                    FindObjectsInactive.Include);
            DedicatedPlayerRegistry playerRegistry =
                FindFirstObjectByType<DedicatedPlayerRegistry>(
                    FindObjectsInactive.Include);
            DedicatedPlayerStateStore playerStateStore =
                FindFirstObjectByType<DedicatedPlayerStateStore>(
                    FindObjectsInactive.Include);
            GameServerControlDedicatedClient controlClient =
                FindFirstObjectByType<GameServerControlDedicatedClient>(
                    FindObjectsInactive.Include);

            if (runtime == null ||
                playerRegistry == null ||
                playerStateStore == null ||
                controlClient == null)
            {
                return;
            }

            try
            {
                VoiceDedicatedAuthoritativePositionProvider positionProvider =
                    GetOrAddComponent<VoiceDedicatedAuthoritativePositionProvider>();
                VoiceDedicatedSessionDeltaSender deltaSender =
                    GetOrAddComponent<VoiceDedicatedSessionDeltaSender>();
                VoiceDedicatedAuthorityMonitor authorityMonitor =
                    GetOrAddComponent<VoiceDedicatedAuthorityMonitor>();

                positionProvider.Configure(playerStateStore);
                deltaSender.Configure(runtime, controlClient, true);
                authorityMonitor.Configure(
                    runtime,
                    playerRegistry,
                    positionProvider,
                    deltaSender,
                    BenchmarkConfirmedStabilityDelayMs);

                configured = true;

                Debug.Log(
                    "VOICE_V3_DEDICATED_AUTHORITY_INSTALLER_BIND=PASS" +
                    " | runtime=" + runtime.name +
                    " | playerRegistry=" + playerRegistry.name +
                    " | playerStateStore=" + playerStateStore.name +
                    " | controlClient=" + controlClient.name +
                    " | positionProvider=" + positionProvider.name +
                    " | deltaSender=" + deltaSender.name +
                    " | authorityMonitor=" + authorityMonitor.name +
                    " | stabilityDelayMs=" + BenchmarkConfirmedStabilityDelayMs);
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    "VOICE_V3_DEDICATED_AUTHORITY_INSTALLER_BIND=FAIL" +
                    " | error=" + exception);
            }
        }

        //* این تابع جزء موجود را برمی‌گرداند یا در صورت نبودن آن را زیر ریشه نصب می‌کند.
        private T GetOrAddComponent<T>() where T : Component
        {
            T existing = FindFirstObjectByType<T>(FindObjectsInactive.Include);
            if (existing != null) return existing;

            GameObject child = new GameObject(typeof(T).Name);
            child.transform.SetParent(transform, false);
            return child.AddComponent<T>();
        }
    }
}
#endif
