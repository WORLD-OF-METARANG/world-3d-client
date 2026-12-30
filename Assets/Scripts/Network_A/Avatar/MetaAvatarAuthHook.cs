using System;
using UnityEngine;
using Network_A.Auth;

namespace Network_A.Avatar
{
    /// <summary>
    /// Optional bridge between the application login flow and a Meta3D access token.
    ///
    /// The production Meta3D catalog (https://dev-world-3d.metarang.com/model3d-api/v1) is publicly readable
    /// without a Bearer token (verified live: GET /v1/avatars returns HTTP 200 anonymously).
    /// No automatic token exchange is therefore required, and this project has no
    /// token-exchange endpoint to call.
    ///
    /// This hook only supports deployments that obtain a Meta3D token elsewhere:
    /// call <see cref="SetAcquiredToken"/> after login (or inject a provider through
    /// <see cref="Meta3dAvatarTokenProvider.SetToken"/>). Without a token the catalog
    /// and all downloads continue to work through anonymous public access.
    /// </summary>
    [DisallowMultipleComponent]
    public class MetaAvatarAuthHook : MonoBehaviour
    {
        public static MetaAvatarAuthHook Instance { get; private set; }

        [Header("Meta 3D")]
        [SerializeField] Meta3dAvatarTokenProvider tokenProvider;

        public event Action<string> OnTokenAcquired;

        /// <summary>
        /// Raised when login completed without an explicitly configured Meta3D token.
        /// This is informational, not an error: the public API works anonymously.
        /// </summary>
        public event Action OnTokenMissing;

        void Awake()
        {
            if (Instance == null)
            {
                Instance = this;
                DontDestroyOnLoad(gameObject);
            }
            else
            {
                Destroy(gameObject);
                return;
            }

            if (tokenProvider == null) tokenProvider = Meta3dAvatarTokenProvider.Instance;
        }

        void OnEnable()
        {
            AuthManager.OnLoginReady += HandleLoginReady;
        }

        void OnDisable()
        {
            AuthManager.OnLoginReady -= HandleLoginReady;
        }

        void HandleLoginReady(AuthUserDto user)
        {
            if (tokenProvider == null) tokenProvider = Meta3dAvatarTokenProvider.Instance;

            if (tokenProvider != null && tokenProvider.TryGetToken(out string token) && !string.IsNullOrEmpty(token))
            {
                Debug.Log("[MetaAvatarAuthHook] Login ready; using the explicitly configured Meta3D token (len=" + token.Length + ").");
                OnTokenAcquired?.Invoke(token);
                return;
            }

            // Expected production state: anonymous public API access. Do not log this as
            // a warning or a failure; the catalog and download endpoints need no token.
            Debug.Log("[MetaAvatarAuthHook] Login ready for userId=" +
                      (user != null && !string.IsNullOrEmpty(user.id) ? user.id : "unknown") +
                      "; no Meta3D token configured. Using anonymous public API access.");
            OnTokenMissing?.Invoke();
        }

        /// <summary>
        /// Stores a Meta3D token obtained by an external login/token service.
        /// Passing null/empty clears it and returns to anonymous public access.
        /// </summary>
        public void SetAcquiredToken(string token)
        {
            if (tokenProvider == null) tokenProvider = Meta3dAvatarTokenProvider.Instance;
            if (tokenProvider == null)
            {
                Debug.LogWarning("[MetaAvatarAuthHook] Cannot store a Meta3D token: no Meta3dAvatarTokenProvider in the scene.");
                return;
            }

            tokenProvider.SetToken(token);
            if (string.IsNullOrEmpty(token))
            {
                OnTokenMissing?.Invoke();
                return;
            }

            OnTokenAcquired?.Invoke(token);
        }
    }
}
