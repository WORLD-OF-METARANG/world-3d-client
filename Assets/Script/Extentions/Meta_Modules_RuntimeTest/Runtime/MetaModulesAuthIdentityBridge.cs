using UnityEngine;
using UnityEngine.SceneManagement;
using Network_A.Auth;

namespace Meta
{
    [AddComponentMenu("Meta/Runtime/Modules Auth Identity Bridge")]
    [DefaultExecutionOrder(-500)]
    public class MetaModulesAuthIdentityBridge : MonoBehaviour
    {
        [SerializeField] private string fallbackCitizenId = "qa_citizen_1";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (FindObjectOfType<MetaModulesAuthIdentityBridge>() != null) return;

            var host = new GameObject("~MetaModulesAuthIdentityBridge");
            host.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(host);
            host.AddComponent<MetaModulesAuthIdentityBridge>();
        }

        private void OnEnable()
        {
            GlobalAuthManager.OnLoginReady += HandleLoginReady;
            AuthManager.OnLoginReady += HandleLoginReady;
            SceneManager.sceneLoaded += HandleSceneLoaded;
            ApplyCurrentIdentity();
        }

        private void OnDisable()
        {
            GlobalAuthManager.OnLoginReady -= HandleLoginReady;
            AuthManager.OnLoginReady -= HandleLoginReady;
            SceneManager.sceneLoaded -= HandleSceneLoaded;
        }

        private void HandleSceneLoaded(Scene scene)
        {
            ApplyCurrentIdentity();
        }

        private void HandleLoginReady(AuthUserDto user)
        {
            ApplyIdentity(user);
        }

        private void ApplyCurrentIdentity()
        {
            AuthUserDto user = GlobalAuthManager.Instance != null
                ? GlobalAuthManager.Instance.CurrentUser
                : null;

            if (user == null && AuthManager.Instance != null)
                user = AuthManager.Instance.CurrentUser;

            ApplyIdentity(user);
        }

        private void ApplyIdentity(AuthUserDto user)
        {
            string stableId = user != null && !string.IsNullOrWhiteSpace(user.id)
                ? user.id.Trim()
                : string.Empty;
            string userName = user != null && !string.IsNullOrWhiteSpace(user.emailOrUsername)
                ? user.emailOrUsername.Trim()
                : string.Empty;
            string citizenId = !string.IsNullOrEmpty(stableId)
                ? stableId
                : (!string.IsNullOrEmpty(userName) ? userName : fallbackCitizenId);

            foreach (var miniMap in FindObjectsByType<Meta_MiniMap>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (miniMap != null)
                    miniMap.SetCitizenId(citizenId);
            }

            string updatedBy = !string.IsNullOrEmpty(stableId)
                ? stableId
                : (!string.IsNullOrEmpty(userName) ? userName : string.Empty);

            foreach (var dayNight in FindObjectsByType<Meta_DayNightCycle>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (dayNight != null)
                    dayNight.UpdatedBy = updatedBy;
            }

            Debug.Log($"[MetaModulesAuth] Identity applied citizen='{citizenId}'" +
                      (string.IsNullOrEmpty(updatedBy) ? " source=fallback" : $" updatedBy='{updatedBy}'"));
        }
    }
}
