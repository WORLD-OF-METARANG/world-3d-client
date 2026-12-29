// using System;
// using UnityEngine;
// using UnityEngine.SceneManagement;
// using Mirror;
// using Network_A.Auth;
// using Network_A.Avatar;

// namespace Meta
// {
//     [AddComponentMenu("Meta/Meta_AutoStart")]
//     [HelpURL("https://google.com")]
//     public class Meta_AutoStart : MonoBehaviour
//     {
//         [Header("Optional: Delay startup")]
//         public float StartupDelay = 0.1f;
//         public bool AutoStart;

//         private static bool devBypassEnterInvoked;

//         private void Start()
//         {
//             if (AutoStart) Invoke(nameof(StartNetwork), StartupDelay);
//             //NetworkManager.singleton.StartHost();

//         }

//         public void StartNetwork()
//         {
//             if (GlobalAuthManager.ShouldBypassGrpcAuth || GlobalAuthManager.ShouldBypassGrpcHealth || GlobalAuthManager.ShouldBypassHttpHealthBlock)
//             {
//                 if (devBypassEnterInvoked) return;
//                 devBypassEnterInvoked = true;
//                 Debug.Log("[DevLoginBypass] Enter path forced under Dev bypass.");
//                 MetaAvatarSelectorUI selector = MetaAvatarSelectorUI.Instance;
//                 if (selector != null)
//                 {
//                     Debug.Log("[DevLoginBypass] Enter path invokes MetaAvatarSelectorUI.SelectFocusedCard() (apply + next scene transition).");
//                     selector.SelectFocusedCard();
//                     return;
//                 }

//                 string sceneName = MetaAvatarSelectorUI.GetNextSceneAfterApply();
//                 if (string.IsNullOrEmpty(sceneName))
//                 {
//                     Debug.LogWarning("[DevLoginBypass] Enter path forced under Dev bypass; no next scene after apply is configured.");
//                     return;
//                 }

//                 if (Application.CanStreamedLevelBeLoaded(sceneName))
//                 {
//                     AsyncOperation loadOperation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
//                     if (loadOperation == null)
//                         throw new InvalidOperationException("Unity did not start loading scene '" + sceneName + "'.");
//                 }
//                 else
//                 {
//                     Debug.LogWarning("[DevLoginBypass] Enter path forced under Dev bypass; next scene '" + sceneName + "' is not in Build Settings.");
//                 }

//                 return;
//             }

// #if UNITY_SERVER
//             // ---- SERVER BUILD ----
//             if (NetworkManager.singleton != null)
//             {
//                 NetworkManager.singleton.StartServer();
//                 Debug.Log("[Meta_AutoStart] Server started automatically.");
//             }

// #elif UNITY_WEBGL
//             // ---- WEBGL BUILD ----
//             if (NetworkManager.singleton != null)
//             {
//                 NetworkManager.singleton.networkAddress = "3ddevelop.irpsc.com/game";
//                 NetworkManager.singleton.StartClient();
//                 Debug.Log("[Meta_AutoStart] WebGL client started automatically (address: /game).");
//             }

// #else
//             // ---- DESKTOP / MOBILE CLIENT ----
//             if (NetworkManager.singleton != null)
//             {
//                 NetworkManager.singleton.networkAddress = "3ddevelop.irpsc.com";
//                 NetworkManager.singleton.StartClient();
//                 //NetworkManager.singleton.StartHost();


//                 Debug.Log("[Meta_AutoStart] Client started automatically (address: root).");
//             }
// #endif
//         }
//     }
// }
using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using Mirror;
#if META_NETWORK_A_DEV_BYPASS
using Network_A.Auth;
using Network_A.Avatar;
#endif

namespace Meta
{
    [AddComponentMenu("Meta/Meta_AutoStart")]
    [HelpURL("https://google.com")]
    public class Meta_AutoStart : MonoBehaviour
    {
        [Header("Optional: Delay startup")]
        public float StartupDelay = 0.1f;
        public bool AutoStart;

        [Header("Dev Bypass Enter")]
        [Tooltip("Fallback if nextSceneAfterApply is empty")]
        public string devBypassFallbackScene = "Lobby 1 WebGL";

        private static bool devBypassEnterInvoked;

        private void Start()
        {
            if (AutoStart) Invoke(nameof(StartNetwork), StartupDelay);
        }

        public void StartNetwork()
        {
#if META_NETWORK_A_DEV_BYPASS
            if (GlobalAuthManager.ShouldBypassGrpcAuth
                || GlobalAuthManager.ShouldBypassGrpcHealth
                || GlobalAuthManager.ShouldBypassHttpHealthBlock)
            {
                if (devBypassEnterInvoked) return;
                devBypassEnterInvoked = true;

                Debug.Log("[DevLoginBypass] Enter path forced under Dev bypass.");

                // Optional: try normal choose (may fail if no focus/catalog)
                MetaAvatarSelectorUI selector = MetaAvatarSelectorUI.Instance;
                if (selector != null)
                {
                    try
                    {
                        // Persist local skin so next scene has a selection
                        MetaAvatarApplier.PersistLocalSelection(MetaAvatarSelectorUI.LocalSkinId);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[DevLoginBypass] PersistLocalSelection: " + ex.Message);
                    }
                }

                // ALWAYS load next scene under Dev bypass (do not depend on SelectFocusedCard)
                string sceneName = MetaAvatarSelectorUI.GetNextSceneAfterApply();
                if (string.IsNullOrWhiteSpace(sceneName))
                    sceneName = devBypassFallbackScene;

                sceneName = sceneName != null ? sceneName.Trim() : string.Empty;

                if (string.IsNullOrEmpty(sceneName))
                {
                    Debug.LogError("[DevLoginBypass] No next scene configured and fallback empty.");
                    devBypassEnterInvoked = false; // allow retry
                    return;
                }

                if (!Application.CanStreamedLevelBeLoaded(sceneName))
                {
                    Debug.LogError("[DevLoginBypass] Scene not in Build Settings: '" + sceneName + "'");
                    devBypassEnterInvoked = false;
                    return;
                }

                Debug.Log("[DevLoginBypass] Loading scene: " + sceneName);
                AsyncOperation op = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
                if (op == null)
                {
                    Debug.LogError("[DevLoginBypass] LoadSceneAsync returned null for '" + sceneName + "'");
                    devBypassEnterInvoked = false;
                }
                return;
            }
#endif

#if UNITY_SERVER
            if (NetworkManager.singleton != null)
            {
                NetworkManager.singleton.StartServer();
                Debug.Log("[Meta_AutoStart] Server started automatically.");
            }
#elif UNITY_WEBGL
            if (NetworkManager.singleton != null)
            {
                NetworkManager.singleton.networkAddress = "3ddevelop.irpsc.com/game";
                NetworkManager.singleton.StartClient();
                Debug.Log("[Meta_AutoStart] WebGL client started automatically (address: /game).");
            }
#else
            if (NetworkManager.singleton != null)
            {
                NetworkManager.singleton.networkAddress = "3ddevelop.irpsc.com";
                NetworkManager.singleton.StartClient();
                Debug.Log("[Meta_AutoStart] Client started automatically (address: root).");
            }
#endif
        }
    }
}