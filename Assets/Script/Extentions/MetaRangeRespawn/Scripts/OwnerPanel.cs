using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;   // DllImport برای پل WebGL
using System.Text;   // UTF8Encoding برای ذخیرهٔ فایل لینک
using TMPro;
using RTLTMPro;   // پکیج com.nosuchstudio.rtltmpro — نمایش صحیح فارسی
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace MetaRange.Avatar
{
    public class OwnerPanel : MonoBehaviour
    {
        [Header("Owner")]
        [SerializeField] private Toggle ownerToggle;
        [SerializeField] private Transform avatar;

        [Header("Live Position")]
        [SerializeField] private RTLTextMeshPro livePosText;

        [Header("Register")]
        [Tooltip("نام یونیک موقعیت — اختیاری؛ خالی = نام خودکار pos_xxxxxx")]
        [SerializeField] private TMP_InputField positionNameInput;
        [SerializeField] private Button registerButton;
        [SerializeField] private RTLTextMeshPro registerStatusText;

        [Header("Result")]
        [SerializeField] private GameObject sectionResult;
        [SerializeField] private RTLTextMeshPro linkText;
        [SerializeField] private RawImage qrImage;
        [SerializeField] private Button downloadQrButton;
        [SerializeField] private Button copyLinkButton;
        [SerializeField] private Button downloadLinkButton;
        [SerializeField] private RTLTextMeshPro linkStatusText;

        [Header("Position List")]
        [SerializeField] private GameObject sectionPositionList;
        [SerializeField] private RTLTextMeshPro emptyListText;
        [SerializeField] private Transform cardContainer;
        [SerializeField] private GameObject cardPrefab;

        // آدرس سرور و پایهٔ لینک از تنظیم مرکزی می‌آیند: MetaRangeConfigSource
        // (تنها جای ویرایش در صحنه — یک‌بار با Tools ▸ متارنج ▸ راه‌اندازی ساخته می‌شود)

        [Header("QR Service")]
        [Tooltip("منبع اول: QR روی سرور خودمان (پیشنهادی — بدون وابستگی به سرویس بیرونی)")]
        [SerializeField] private bool useLocalServerQr = true;
        [Tooltip("سرویس اصلی QR — {DATA} با لینک Escape-شده جایگزین می‌شود")]
        [SerializeField] private string qrPrimaryTemplate =
            "https://api.qrserver.com/v1/create-qr-code/?size=256x256&data={DATA}";
        [Tooltip("سرویس جایگزین در صورت خطای سرویس اصلی")]
        [SerializeField] private string qrFallbackTemplate =
            "https://quickchart.io/qr?size=256&margin=2&text={DATA}";

        private bool isOwner;
        private string currentLink;
        private string currentSpawnId = "";
        private readonly List<GameObject> spawnedCards = new List<GameObject>();
        private readonly HashSet<string> knownIds = new HashSet<string>();

        /// <summary>شمارندهٔ backoff برای poll آواتار (join با تأخیر)</summary>
        private float avatarRetryAt;

        /// <summary>از کِی منتظر local player شبکه هستیم (برای پیام تشخیصی بعد از ۶ ثانیه)</summary>
        private float waitSince = -1f;

        /// <summary>مرجع فعلی از fallback آفلاین (نام/تگ/CharacterController) آمده و باید با local player شبکه جایگزین شود</summary>
        private bool avatarFromOfflineFallback;

        /// <summary>آخرین Transformی که لاگ «Avatar resolved» برایش ثبت شده (جلوگیری از لاگ تکراری)</summary>
        private Transform lastResolutionLogged;

        /// <summary>کارتِ در حال ویرایش — استاتیک تا بین نمونه‌های مختلف OwnerPanel هم مشترک باشد</summary>
        private static PositionCardUI editingCard;

        private void Start()
        {
            if (ownerToggle != null) ownerToggle.onValueChanged.AddListener(OnOwnerChanged);
            if (registerButton != null) registerButton.onClick.AddListener(OnRegister);
            if (downloadQrButton != null) downloadQrButton.onClick.AddListener(OnDownloadQr);
            if (copyLinkButton != null) copyLinkButton.onClick.AddListener(OnCopyLink);
            if (downloadLinkButton != null) downloadLinkButton.onClick.AddListener(OnDownloadLink);

            SetOwnerUI(false);
            UpdateLinkButtonsState(false);

            // اگر Tool ادیتور آواتاری را از قبل bind کرده باشد، تا آماده‌شدن local player شبکه
            // آن را موقت بدان تا در Update خودکار روی آواتار شبکه سوییچ شود.
            if (avatar != null && !MetaverseNetworkHooks.IsInvalidAvatar(avatar))
                avatarFromOfflineFallback = MetaverseNetworkHooks.Available &&
                                            !MetaverseNetworkHooks.IsLocalPlayerTransform(avatar);

            EnsureAvatar("Start");

#if UNITY_WEBGL && !UNITY_EDITOR
            webglStarted = true;
            InitWebGLBridge();
#endif
        }

        /// <summary>
        /// اطمینان از وجود آواتار معتبر.
        /// اولویت قطعی:
        /// ① local player شبکه (MetaverseNetworkClient.TryGetLocalPlayer + IsLocalPlayer/IsLocalOwner
        ///    + IdentityScan + G7ThreeDModeController.LocalPlayer)
        /// ② نام دقیق SkinAvatar_Net_Player ③ تگ Player ④ سایر نام‌های رایج — ②..④ فقط fallback آفلاین
        /// (وقتی Network_A در دسترس نیست یا بعد از ۵ ثانیه انتظار).
        /// Light/Camera/AudioListener/Canvas/EventSystem هرگز مرجع آواتار نمی‌شوند.
        /// اگر Tool ادیتور کپسولی را bind کرده باشد و بعداً آواتار شبکه ظاهر شود،
        /// همین‌جا یک‌بار روی آن سوییچ می‌کنیم تا مالک مختصات = آواتار آنلاین باشد.
        /// </summary>
        void EnsureAvatar(string reason)
        {
            // ⛔ اگر مرجع فعلی یک Canvas/UI/Light/Camera است (مثلاً MainCanvas که مختصات صفحه می‌دهد)،
            //    فوراً باطل می‌شود تا دوباره درست resolve شود.
            if (avatar != null && MetaverseNetworkHooks.IsInvalidAvatar(avatar))
            {
                Debug.LogWarning("[OwnerPanel] مرجع آواتار نامعتبر بود (Light/Camera/UI): " + avatar.name +
                                 " ⇒ invalidate و resolve دوباره (" + reason + ")");
                avatar = null;
                avatarFromOfflineFallback = false;
                lastResolutionLogged = null;
                waitSince = -1f;
                lastLivePos = Vector3.zero;
                lastLiveRot = Vector3.zero;
                livePosIdleTime = 0f;
                livePosStaleLogged = false;
            }

            // ① local player شبکه — منبع حقیقت (لایه‌های A/B/C در MetaverseNetworkHooks)
            bool networkReady = MetaverseNetworkHooks.TryGetLocalPlayerDeep(out Transform netPlayer, out string src);
            if (networkReady && netPlayer != null)
            {
                bool switching = avatar != null && avatar != netPlayer;
                bool first = avatar == null;
                bool wasOfflineFallback = avatarFromOfflineFallback;

                if (!switching && !first)
                {
                    avatarFromOfflineFallback = false;
                    if (wasOfflineFallback || lastResolutionLogged != netPlayer)
                    {
                        lastResolutionLogged = netPlayer;
                        Debug.Log("[OwnerPanel] Avatar resolved = network local player / " + netPlayer.name +
                                  " | source=" + src +
                                  (wasOfflineFallback ? " | upgradedFrom=offline fallback" : "") +
                                  " | reason=" + reason);
                    }
                    return;
                }

                if (switching)
                    Debug.LogWarning("[OwnerPanel] تعویض مرجع آواتار روی local player شبکه (" + reason +
                                     " / " + src + "): " + avatar.name + " ⇒ " + netPlayer.name +
                                     "  |  " + MetaverseNetworkHooks.Describe());

                Debug.Log("[OwnerPanel] Avatar resolved = network local player / " + netPlayer.name +
                          " | source=" + src + " | reason=" + reason +
                          (switching ? " | switchedFrom=" + avatar.name : ""));

                avatar = netPlayer;
                avatarFromOfflineFallback = false;
                lastResolutionLogged = netPlayer;
                if (spawnedCards.Count > 0) ClearCards();
                waitSince = -1f;
                RefreshLivePositionNow();
                return;
            }

            // ② fallback آفلاین: فقط وقتی شبکه در دسترس نیست، یا بعد از timeout ۵ ثانیه‌ای
            //    (join شبکه با تاخیر عادی است — نباید فوراً کپسول/آبجکت صحنه قفل شود)
            bool firstWait = waitSince < 0f;
            if (waitSince < 0f) waitSince = Time.time;
            bool networkUnavailable = !MetaverseNetworkHooks.Available;
            bool allowOfflineFallback = networkUnavailable ||
                                        (Time.time - waitSince) > 5f;
            if (!allowOfflineFallback)
            {
                if (avatar == null && firstWait)
                    Debug.Log("[OwnerPanel] منتظر local player شبکه… " +
                              "(fallback آفلاین فقط بعد از ۵ ثانیه یا نبود شبکه) | hooks: " +
                              MetaverseNetworkHooks.Describe());
                return;
            }

            if (avatar != null && !avatarFromOfflineFallback && !IsOfflineAvatar(avatar)) return;

            // ② نام دقیق SkinAvatar_Net_Player ③ تگ Player ④ سایر نام‌های رایج
            GameObject found = FindOfflineAvatar(out string resolvedBy, out string fallbackDetail);
            if (found != null && !MetaverseNetworkHooks.IsInvalidAvatar(found.transform))
            {
                bool same = avatar == found.transform;
                avatar = found.transform;
                // اگر Network_A در پروژه هست، fallback را موقت بدان تا با آماده‌شدن شبکه سوییچ شود
                avatarFromOfflineFallback = MetaverseNetworkHooks.Available;
                if (!same)
                {
                    waitSince = -1f;
                    RefreshLivePositionNow();
                }
                if (!same || lastResolutionLogged != found.transform)
                {
                    lastResolutionLogged = found.transform;
                    Debug.Log("[OwnerPanel] Avatar resolved = " + resolvedBy + " / " + found.name +
                              " | " + fallbackDetail +
                              " | " + (networkUnavailable ? "network unavailable" : "waited 5s for network local player") +
                              " | reason=" + reason +
                              " | pos=" + avatar.position.ToString("F2") +
                              " | hooks: " + MetaverseNetworkHooks.Describe());
                }
                return;
            }

            // ⑤ آخرین راه برای رفع بن‌بست UI (نه آواتار جدید):
            //    اگر دقیقاً یک CharacterController فعال در صحنه باشد، همان را می‌گیریم.
            //    (فقط در همان حالت allowOfflineFallback — همچنان که شبکه local player دارد اولویت با شبکه است)
            CharacterController cc = FindSoleCharacterController();
            if (cc != null && !MetaverseNetworkHooks.IsInvalidAvatar(cc.transform))
            {
                bool same = avatar == cc.transform;
                avatar = cc.transform;
                avatarFromOfflineFallback = MetaverseNetworkHooks.Available;
                if (!same)
                {
                    waitSince = -1f;
                    RefreshLivePositionNow();
                }
                if (!same || lastResolutionLogged != cc.transform)
                {
                    lastResolutionLogged = cc.transform;
                    Debug.Log("[OwnerPanel] Avatar resolved = by fallback CharacterController / " + cc.name +
                              " | " + (networkUnavailable ? "network unavailable" : "waited 5s for network local player") +
                              " | reason=" + reason +
                              " | hooks: " + MetaverseNetworkHooks.Describe());
                }
                return;
            }

            // ⑥ هیچ چیز پیدا نشد ⇒ منتظر می‌مانیم، ولی دقیق می‌گوییم چه چیزی کم است
            if (avatar == null)
            {
                if (firstWait) LogSceneRootNames();
            }
        }

        /// <summary>
        /// ترتیب resolve آفلاین (فقط وقتی شبکه در دسترس نیست یا ۵ ثانیه انتظار گذشته):
        /// ① نام دقیق SkinAvatar_Net_Player ② تگ Player ③ سایر نام‌های رایج
        /// (Light/Camera/AudioListener/Canvas/EventSystem همیشه رد می‌شوند)
        /// </summary>
        GameObject FindOfflineAvatar(out string resolvedBy, out string detail)
        {
            if (MetaverseNetworkHooks.TryFindFallbackAvatar(out Transform t, out resolvedBy, out detail) && t != null)
                return t.gameObject;
            resolvedBy = "none";
            detail = string.Empty;
            return null;
        }

        /// <summary>
        /// فقط وقتی *دقیقاً یک* CharacterController فعال در صحنه باشد آن را برمی‌گرداند.
        /// چندتا بودن یعنی نمی‌توان با اطمینان گفت کدام آواتار محلی است ⇒ null.
        /// </summary>
        CharacterController FindSoleCharacterController()
        {
            CharacterController[] all = FindObjectsByType<CharacterController>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            CharacterController only = null;
            for (int i = 0; i < all.Length; i++)
            {
                CharacterController c = all[i];
                if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                if (c.gameObject.scene.IsValid() == false) continue;
                if (only != null) return null;      // مبهم ⇒ استفاده نکن
                only = c;
            }
            return only;
        }

        /// <summary>به‌روزرسانی فوری متن موقعیت زنده (بدون انتظار فریم بعد)</summary>
        void RefreshLivePositionNow()
        {
            if (livePosText == null || avatar == null) return;
            if (livePosText.gameObject == null) return;
            // مرجع نامعتبر (مثلاً Light) هر فریم دوباره باطل شود، نه اینکه مختصاتش چاپ شود
            if (MetaverseNetworkHooks.IsInvalidAvatar(avatar))
            {
                Debug.LogWarning("[OwnerPanel] مرجع نامعتبر (Light/Camera/UI): " + avatar.name + " ⇒ باطل شد");
                avatar = null;
                avatarFromOfflineFallback = false;
                lastResolutionLogged = null;
                livePosText.text = "موقعیت زنده: منتظر آواتار شبکه…\n(بعد از join خودکار وصل می‌شود)";
                return;
            }

            // throttle را دور بزن تا پنل همان لحظه مختصات تازه را نشان دهد
            livePosNextAt = 0f;
            lastLivePos = avatar.position;
            lastLiveRot = avatar.eulerAngles;
            livePosIdleTime = 0f;
            livePosStaleLogged = false;

            Vector3 p = avatar.position;
            Vector3 e = avatar.eulerAngles;
            livePosText.text = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "موقعیت زنده ({0})\nX: {1:F2}   Y: {2:F2}   Z: {3:F2}\nچرخش: {4:F1} / {5:F1} / {6:F1}",
                avatar.name, p.x, p.y, p.z, e.x, e.y, e.z);
        }

        /// <summary>
        /// آیا این مرجع فقط یک کپسول/آبجکت آفلاین است (نه آواتار شبکه)؟
        /// چنین مرجعی در اولویت پایین است و باید با local player شبکه جایگزین شود.
        /// </summary>
        static bool IsOfflineAvatar(Transform t)
        {
            if (t == null) return false;

            // Canvas/UI همیشه «نیازمند resolve مجدد» است، حتی اگر نامش کپسول/تست نباشد
            if (MetaverseNetworkHooks.IsInvalidAvatar(t)) return true;

            string n = t.name.ToLowerInvariant();
            return n.Contains("capsule") || n.Contains("کپسول") || n.Contains("placeholder") ||
                   n.Contains("test") || n.Contains("temp") || n.Contains("dummy");
        }

        /// <summary>
        /// پیشنهاد همان Transform آواتار شبکه به OwnerPanel — بعد از ApplyPose صدا زده می‌شود
        /// تا پنل مالک و اعمال پوز روی «یک» آواتار باشند (هرگز آواتار دوم ساخته نمی‌شود).
        /// </summary>
        public void AdoptAvatar(Transform t, string reason)
        {
            if (t == null) return;

            // Canvas/UI و Light/Camera را هرگز به‌عنوان آواتار نپذیر
            if (MetaverseNetworkHooks.IsInvalidAvatar(t))
            {
                Debug.LogWarning("[OwnerPanel] AdoptAvatar نادیده گرفته شد (Light/Camera/UI): " + t.name +
                                 "  ⇒ این مرجع، آواتار شبکه نیست.");
                return;
            }

            bool same = avatar == t;
            bool wasFallback = avatarFromOfflineFallback;
            bool needLog = !same || wasFallback || lastResolutionLogged != t;

            if (avatar != null && !same)
                Debug.LogWarning("[OwnerPanel] پذیرش آواتار شبکه (" + reason + "): " + avatar.name + " ⇒ " + t.name);
            else if (!same)
                Debug.Log("[OwnerPanel] پذیرش آواتار شبکه (" + reason + "): " + t.name);

            avatar = t;
            avatarFromOfflineFallback = false;
            lastResolutionLogged = t;
            waitSince = -1f;
            if (!same && spawnedCards.Count > 0) ClearCards();

            if (needLog)
                Debug.Log("[OwnerPanel] Avatar resolved = network local player / " + t.name +
                          " | source=AdoptAvatar:" + reason);

            // پنل از حالت «منتظر…» خارج شد ⇒ همان فریم مختصات را نشان بده
            RefreshLivePositionNow();
        }

        /// <summary>مرجع آواتار فعلی (پنل مالک) — برای هماهنگی بین پنل‌ها</summary>
        public Transform AvatarRef { get { return avatar; } }

        /// <summary>فهرست آبجکت‌های ریشهٔ صحنه — برای تشخیص سریع مشکل</summary>
        void LogSceneRootNames()
        {
            var roots = SceneManager.GetActiveScene().GetRootGameObjects();
            var names = new System.Text.StringBuilder();
            int n = 0;
            for (int i = 0; i < roots.Length && n < 8; i++)
            {
                names.Append(roots[i].name);
                names.Append(roots[i].CompareTag("Player") ? "(Player*)" : "");
                names.Append(", ");
                n++;
            }
            Debug.Log("[OwnerPanel] آبجکت‌های ریشهٔ صحنه: " + names);
        }

        /// <summary>
        /// اتصال آواتار در زمان اجرا (از MetaRangeNetworkSpawnBridge.SetAvatar یا اسکریپت بازی).
        /// فقط همان Transform موجود را bind می‌کند؛ هیچ آواتار دومی ساخته نمی‌شود.
        /// </summary>
        public void SetAvatar(Transform t)
        {
            if (t != null && MetaverseNetworkHooks.IsInvalidAvatar(t))
            {
                Debug.LogWarning("[OwnerPanel] SetAvatar رد شد (Light/Camera/UI): " + t.name);
                return;
            }

            if (t == null)
            {
                avatar = null;
                avatarFromOfflineFallback = false;
                lastResolutionLogged = null;
                waitSince = -1f;
                Debug.Log("[OwnerPanel] SetAvatar(null) ⇒ مرجع آواتار پاک شد.");
                return;
            }

            bool same = avatar == t;
            bool wasFallback = avatarFromOfflineFallback;
            string prevName = avatar != null ? avatar.name : "null";

            avatar = t;
            avatarFromOfflineFallback = false;
            waitSince = -1f;
            if (!same && spawnedCards.Count > 0) ClearCards();

            // اگر همان مرجع قبلاً bind و لاگ شده، فقط مختصات را تازه کن (بدون لاگ تکراری در reassert)
            if (same && !wasFallback && lastResolutionLogged == t)
            {
                RefreshLivePositionNow();
                return;
            }
            lastResolutionLogged = t;

            // منبع را دقیق گزارش بده: network local player / by name / by tag / offline fallback
            bool isNetworkLocal = MetaverseNetworkHooks.TryGetLocalPlayerDeep(out Transform net, out string src) &&
                                  net == t;
            bool isFallbackName = false;
            string[] fallbackNames = MetaverseNetworkHooks.FallbackAvatarNames;
            for (int i = 0; i < fallbackNames.Length; i++)
            {
                if (string.Equals(fallbackNames[i], t.name, StringComparison.Ordinal))
                {
                    isFallbackName = true;
                    break;
                }
            }
            bool isPlayerTag = false;
            try { isPlayerTag = t.CompareTag("Player"); } catch { }

            string resolvedBy;
            if (isNetworkLocal) resolvedBy = "network local player";
            else if (isFallbackName) resolvedBy = "by name";
            else if (isPlayerTag) resolvedBy = "by tag";
            else resolvedBy = MetaverseNetworkHooks.Available ? "by explicit binding" : "offline fallback";

            Debug.Log("[OwnerPanel] Avatar resolved = " + resolvedBy + " / " + t.name +
                      " | source=SetAvatar" +
                      (isNetworkLocal ? " (" + src + ")" : "") +
                      (isFallbackName ? " | matched=name:" + t.name : "") +
                      (isPlayerTag ? " | matched=tag:Player" : "") +
                      (same ? " | refreshed" : " | prev=" + prevName) +
                      (wasFallback ? " | upgradedFrom=offline fallback" : ""));

            // پنل همان فریم مختصات آواتار جدید را نشان دهد
            RefreshLivePositionNow();
        }

        /// <summary>اتصال خودکار آواتار با تگ Player (منوی راست‌کلیک در Inspector)</summary>
        [UnityEngine.ContextMenu("MetaRange/اتصال آواتار با تگ Player")]
        public void RebindAvatarByTag()
        {
            avatar = null;
            EnsureAvatar("RebindByTag");
        }

        /// <summary>آواتار فعلی (برای کارت‌های ویرایش)</summary>
        public bool HasAvatar => avatar != null;
        public Vector3 AvatarPosition => avatar != null ? avatar.position : Vector3.zero;
        /// <summary>چرخش آواتار بر حسب درجه — برای پیش‌نمایش زندهٔ Rx/Ry/Rz در کارت ویرایش</summary>
        public Vector3 AvatarRotation => avatar != null ? avatar.eulerAngles : Vector3.zero;
        public string AvatarName => avatar != null ? avatar.name : "—";

        private void OnDestroy()
        {
            if (ownerToggle != null) ownerToggle.onValueChanged.RemoveListener(OnOwnerChanged);
            if (registerButton != null) registerButton.onClick.RemoveListener(OnRegister);
            if (downloadQrButton != null) downloadQrButton.onClick.RemoveListener(OnDownloadQr);
            if (copyLinkButton != null) copyLinkButton.onClick.RemoveListener(OnCopyLink);
            if (downloadLinkButton != null) downloadLinkButton.onClick.RemoveListener(OnDownloadLink);

#if UNITY_WEBGL && !UNITY_EDITOR
            DetachWebGLBridge();
#endif
        }

        private void Update()
        {
            if (livePosText == null) return;

            // وضعیت واقعی تیک (نه پروندهٔ داخلی) — تا با Inspector هم‌خوان باشد
            bool ownerOn = ownerToggle != null ? ownerToggle.isOn : isOwner;
            if (!ownerOn) return;

            // مرجع نامعتبر یا fallback موقت ⇒ همان لحظه دوباره پیدا شود (بدون throttle تا UI یخ نزند)
            if (avatar == null || avatarFromOfflineFallback || IsOfflineAvatar(avatar))
            {
                avatarRetryAt -= Time.unscaledDeltaTime;
                if (avatarRetryAt <= 0f)
                {
                    avatarRetryAt = 0.35f;
                    bool had = avatar != null;
                    EnsureAvatar(had ? "Update-switch" : "Update");
                }
            }

            TickLivePosition();
        }

        /// <summary>بازهٔ به‌روزرسانی متن زنده (۱۰ بار در ثانیه ⇒ نرم و ارزان)</summary>
        const float LivePositionInterval = 0.1f;
        float livePosNextAt;
        Vector3 lastLivePos;
        Vector3 lastLiveRot;
        float livePosIdleTime;
        bool livePosStaleLogged;

        /// <summary>
        /// خواندن مختصات/چرخش از Transform آواتار و نوشتن در متن پنل.
        /// - خواندن پوز هر فریم (ارزان) تا «یخ‌زدگی» قابل تشخیص باشد.
        /// - نوشتن متن حداکثر هر ۰٫۱ ثانیه تا TMP بی‌جهت کار نکند.
        /// - کل بدنه داخل try/catch است تا یک استثنای گذرا نتواند نمایش را برای همیشه متوقف کند.
        /// </summary>
        void TickLivePosition()
        {
            try
            {
                if (avatar != null && MetaverseNetworkHooks.IsInvalidAvatar(avatar))
                {
                    Debug.LogWarning("[OwnerPanel] مرجع آواتار نامعتبر (Light/Camera/UI): " + avatar.name + " ⇒ باطل شد");
                    avatar = null;
                    avatarFromOfflineFallback = false;
                    lastResolutionLogged = null;
                }

                if (avatar == null)
                {
                    livePosIdleTime = 0f;

                    // بعد از ~۶ ثانیه، پیام دقیق با وضعیت hooks به‌جای «منتظر» بی‌پایان
                    bool verbose = waitSince >= 0f && Time.time - waitSince > 6f;
                    livePosText.text = verbose
                        ? "موقعیت زنده: local player شبکه پیدا نشد\n" +
                          "(نه local player شبکه، نه SkinAvatar_Net_Player، نه تگ Player، نه CharacterController یکتا)\n" +
                          "hooks: " + MetaverseNetworkHooks.Describe()
                        : "موقعیت زنده: منتظر آواتار شبکه…\n(بعد از join خودکار وصل می‌شود)";
                    return;
                }

                Vector3 p = avatar.position;
                Vector3 e = avatar.eulerAngles;

                // ── تشخیص یخ‌زدگی: مرجع معتبر است ولی حرکتی نمی‌کند ──
                bool moved = (p - lastLivePos).sqrMagnitude > 0.000001f ||
                             (e - lastLiveRot).sqrMagnitude > 0.0001f;
                if (moved)
                {
                    lastLivePos = p;
                    lastLiveRot = e;
                    livePosIdleTime = 0f;
                    livePosStaleLogged = false;
                }
                else
                {
                    livePosIdleTime += Time.unscaledDeltaTime;
                    if (!livePosStaleLogged && livePosIdleTime > 2f)
                    {
                        livePosStaleLogged = true;
                        Debug.LogWarning("[OwnerPanel] مرجع آواتار «" + avatar.name +
                                         "» بیش از ۲ ثانیه تغییری نکرد | pos=" + p.ToString("F2") +
                                         " | hooks: " + MetaverseNetworkHooks.Describe() +
                                         "  ⇒ اگر آواتار روی صفحه حرکت می‌کند ولی عددها ثابت است، " +
                                         "Transform متحرک احتمالاً والد این آبجکت است.");
                    }
                }

                // نوشتن متن با throttle (بعد از تازه‌شدن مرجع، فوری)
                if (Time.unscaledTime < livePosNextAt) return;
                livePosNextAt = Time.unscaledTime + LivePositionInterval;

                // InvariantCulture ⇒ همیشه نقطهٔ اعشار و رقم لاتین (بدون به‌هم‌ریختگی RTL)
                livePosText.text = string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "موقعیت زنده ({0})\nX: {1:F2}   Y: {2:F2}   Z: {3:F2}\nچرخش: {4:F1} / {5:F1} / {6:F1}",
                    avatar.name, p.x, p.y, p.z, e.x, e.y, e.z);
            }
            catch (System.Exception ex)
            {
                if (livePosStaleLogged) return;
                livePosStaleLogged = true;
                Debug.LogError("[OwnerPanel] خطا در به‌روزرسانی موقعیت زنده (یک‌بار گزارش شد): " + ex.Message);
            }
        }

        private void OnOwnerChanged(bool on)
        {
            isOwner = on;
            SetOwnerUI(on);
            if (on)
            {
                EnsureAvatar("OwnerToggle");
                StartCoroutine(RefreshList());
            }
        }

        private void SetOwnerUI(bool on)
        {
            if (livePosText != null) livePosText.gameObject.SetActive(on);
            if (registerButton != null) registerButton.gameObject.SetActive(on);
            if (sectionPositionList != null) sectionPositionList.SetActive(on);
            if (!on && sectionResult != null) sectionResult.SetActive(false);
        }

        private void OnRegister()
        {
            if (avatar == null)
            {
                const string msg = "آواتار پیدا نشد (local player شبکه / SkinAvatar_Net_Player)";
                Debug.LogWarning("[OwnerPanel] " + msg);
                SetRegisterStatus(msg, new Color(1f, 0.4f, 0.4f));
                EnsureAvatar("Register-retry");
                return;
            }

            StartCoroutine(RegisterRoutine());
        }

        /// <summary>
        /// منطق دکمهٔ «ثبت موقعیت» (Register Position):
        /// ۱) محیط باید قبلاً از بخش «ساخت فایل محیط» (بالای همین ماژول) ساخته شده باشد
        /// ۲) نام یونیک موقعیت از `positionNameInput` گرفته می‌شود (خالی ⇒ خودکار)
        /// ۳) سپس add-position با همان شناسه زده می‌شود
        /// </summary>
        private IEnumerator RegisterRoutine()
        {
            string env = EnvironmentCreator.StoredEnvironmentName;
            if (string.IsNullOrEmpty(env))
            {
                const string msg = "اول از بخش «ساخت فایل محیط» در بالای همین ماژول استفاده کنید";
                Debug.LogWarning("[OwnerPanel] " + msg);
                SetRegisterStatus(msg, new Color(1f, 0.75f, 0.3f));
                yield break;
            }

            // نام یونیک کاربر (یا خودکار) — همان کلید JSON و بخش spawn لینک
            string typed = positionNameInput != null ? positionNameInput.text : null;
            string posId = SanitizePositionName(typed);
            bool auto = string.IsNullOrEmpty(posId);
            if (auto) posId = "pos_" + Guid.NewGuid().ToString("N").Substring(0, 6);

            if (!auto && knownIds.Contains(posId))
            {
                const string msg = "نام تکراری است";
                Debug.LogWarning("[OwnerPanel] " + msg + ": " + posId);
                SetRegisterStatus(msg + " — یک نام دیگر انتخاب کنید", new Color(1f, 0.4f, 0.4f));
                yield break;
            }

            SetRegisterStatus("در حال ثبت…", new Color(0.8f, 0.9f, 1f));
            Debug.Log("[OwnerPanel] ثبت موقعیت: env=" + env + "  posId=" + posId + (auto ? "  (خودکار)" : ""));

            var body = new AddPositionBody
            {
                environmentName = env,
                positionId = posId,
                position = Vec3Data.From(avatar.position),
                rotation = QuatData.From(avatar.rotation)
            };

            yield return SendAdd(env, posId, body);
        }

        /// <summary>نام Canvas ماژول کشویی (MetaRange_Module زیر آن قرار دارد) — فقط برای پیام راهنما</summary>
        const string CreateEnvCanvasName = "MetaRange_CreateEnvCanvas";

        /// <summary>
        /// نام موقعیت را برای سرور آماده می‌کند: فقط حروف (لاتین/فارسی)، عدد، «_» و «-».
        /// فاصله‌ها به «_» تبدیل و کاراکترهای نامعتبر حذف می‌شوند.
        /// </summary>
        public static string SanitizePositionName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            var sb = new StringBuilder(raw.Length);
            foreach (char c in raw.Trim())
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
                else if (char.IsWhiteSpace(c)) sb.Append('_');
            }

            string s = sb.ToString();
            if (s.Length > 40) s = s.Substring(0, 40);
            return s;
        }

        /// <summary>پیام کوتاه وضعیت زیر دکمهٔ ثبت</summary>
        public void SetRegisterStatus(string msg, Color color)
        {
            if (registerStatusText == null) return;
            registerStatusText.text = msg;
            registerStatusText.color = color;
        }

        /// <summary>فقط یک کارت هم‌زمان در حالت ویرایش باشد (ایستا ⇒ بین نمونه‌ها هم مشترک)</summary>
        public void NotifyEditStarted(PositionCardUI card)
        {
            if (editingCard != null && editingCard != card) editingCard.ExitEditMode();
            editingCard = card;
        }

        public void NotifyEditEnded(PositionCardUI card)
        {
            if (editingCard == card) editingCard = null;
        }

        private IEnumerator SendAdd(string env, string posId, AddPositionBody body)
        {
            string json = JsonUtility.ToJson(body);
            var reply = new MetarangeNet.Reply();

            // POST + Content-Type: application/json (بدنه واقعی، نه query)
            yield return MetarangeNet.PostJson(MetaRangeConfig.ServerUrl, "/api/add-position", json, reply);

            // اگر سرور محیط را ندارد (ری‌استارت/پاک شدن data) → یک‌بار ساخت و تلاش مجدد
            if (reply.code == 404 &&
                reply.body.IndexOf("Environment not found", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Debug.LogWarning("[OwnerPanel] محیط «" + env + "» روی سرور نبود — ساخت مجدد و تلاش دوباره ...");
                EnvironmentCreator.ClearStoredName();

                var ensure = new MetarangeNet.Reply();
                yield return EnvironmentCreator.EnsureEnvironment(MetaRangeConfig.ServerUrl, ensure);

                if (ensure.ok && !string.IsNullOrEmpty(EnvironmentCreator.StoredEnvironmentName))
                {
                    env = EnvironmentCreator.StoredEnvironmentName;
                    body.environmentName = env;
                    json = JsonUtility.ToJson(body);
                    Debug.Log("[OwnerPanel] تلاش مجدد ثبت: env=" + env + "  posId=" + posId);
                    var retry = new MetarangeNet.Reply();
                    yield return MetarangeNet.PostJson(MetaRangeConfig.ServerUrl, "/api/add-position", json, retry);
                    reply = retry;
                }
            }

            if (reply.ok)
            {
                ShowResult(env, posId);
                StartCoroutine(RefreshList());
            }
            else
            {
                Debug.LogError("[OwnerPanel] خطا در ثبت موقعیت — " + reply.Detail());
            }
        }

        private void ShowResult(string env, string posId)
        {
            currentSpawnId = posId;

            // نرمال‌سازی اسلش انتهایی در خودِ تنظیم مرکزی انجام می‌شود
            // ⇒ «game?env=…» و نه «game//?env=…»
            string baseUrl = MetaRangeConfig.TrimTrailingSlash(MetaRangeConfig.PlayBaseUrl);

            currentLink = baseUrl + "?env=" + env + "&spawn=" + posId;

            if (linkText != null) linkText.text = currentLink;
            if (sectionResult != null) sectionResult.SetActive(true);
            UpdateLinkButtonsState(true);
            SetLinkStatus("آماده — کپی یا دانلود کنید", new Color(0.85f, 0.9f, 1f));
            if (qrImage != null) StartCoroutine(LoadQr(currentLink));
        }

        /// <summary>
        /// بارگذاری QR با زنجیرهٔ fallback:
        /// ① سرور خودمان (`/api/qr`) — پیشنهادی: بدون وابستگی و بدون محدودیت سرویس بیرونی
        /// ② و ③ سرویس‌های عمومی (اگر سرور در دسترس نباشد)
        /// در صورت شکست همه، لینک متنی همچنان معتبر است.
        /// </summary>
        private IEnumerator LoadQr(string data)
        {
            // ① QR روی سرور خودمان
            if (useLocalServerQr)
            {
                string localUrl = MetaRangeConfig.ServerUrl + "/api/qr?data=" + UnityWebRequest.EscapeURL(data);
                bool okLocal = false;

                using (UnityWebRequest req = UnityWebRequestTexture.GetTexture(localUrl))
                {
                    req.timeout = 12;
                    TrySetUserAgent(req);
                    yield return req.SendWebRequest();

                    okLocal = req.result == UnityWebRequest.Result.Success;
                    if (okLocal)
                    {
                        if (qrImage != null) qrImage.texture = DownloadHandlerTexture.GetContent(req);
                        Debug.Log("[OwnerPanel] QR بارگذاری شد (سرور محلی: /api/qr)");
                        yield break;
                    }
                    Debug.LogWarning("[OwnerPanel] QR محلی ناموفق — " + ErrorDetail(req));
                }
            }

            // ② ③ سرویس‌های عمومی
            string[] templates = { qrPrimaryTemplate, qrFallbackTemplate };

            for (int i = 0; i < templates.Length; i++)
            {
                if (string.IsNullOrEmpty(templates[i])) continue;

                string url = templates[i].Replace("{DATA}", UnityWebRequest.EscapeURL(data));

                using (UnityWebRequest req = UnityWebRequestTexture.GetTexture(url))
                {
                    req.timeout = 12;
                    TrySetUserAgent(req);

                    yield return req.SendWebRequest();

                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        if (qrImage != null) qrImage.texture = DownloadHandlerTexture.GetContent(req);
                        Debug.Log("[OwnerPanel] QR بارگذاری شد (سرویس بیرونی #" + (i + 1) + ")");
                        yield break;
                    }

                    Debug.LogWarning("[OwnerPanel] سرویس QR #" + (i + 1) + " ناموفق — " + ErrorDetail(req));
                }
            }

            Debug.LogError("[OwnerPanel] بارگذاری QR از همهٔ منابع ناموفق بود. " +
                           "لینک متنی همچنان معتبر است: " + currentLink);
        }

        static void TrySetUserAgent(UnityWebRequest req)
        {
            // برخی سرویس‌های QR درخواست‌های غیرمرورگری را رد می‌کنند
            try { req.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"); }
            catch { }
        }

        static string ErrorDetail(UnityWebRequest req)
        {
            string body = "";
            try
            {
                if (req.downloadHandler != null)
                {
                    string t = req.downloadHandler.text;
                    if (!string.IsNullOrEmpty(t) && t.Length < 400 && t.IndexOf('\0') < 0) body = t;
                }
            }
            catch { }
            if (string.IsNullOrEmpty(body)) body = "(بدنه خالی یا باینری)";

            return "responseCode=" + req.responseCode +
                   "  error=" + (string.IsNullOrEmpty(req.error) ? "(none)" : req.error) +
                   "  body=" + body;
        }

        /// <summary>وقتی لینک خالی است دکمه‌ها غیرفعال می‌مانند</summary>
        private void UpdateLinkButtonsState(bool hasLink)
        {
            if (copyLinkButton != null) copyLinkButton.interactable = hasLink;
            if (downloadLinkButton != null) downloadLinkButton.interactable = hasLink;
        }

        private void SetLinkStatus(string msg, Color color)
        {
            if (linkStatusText == null) return;
            linkStatusText.text = msg;
            linkStatusText.color = color;
        }

        // رنگ‌های وضعیت لینک/QR
        static readonly Color LinkOkColor = new Color(0.4f, 1f, 0.55f);
        static readonly Color LinkWarnColor = new Color(1f, 0.75f, 0.3f);
        static readonly Color LinkErrorColor = new Color(1f, 0.4f, 0.4f);
        static readonly Color LinkPendingColor = new Color(0.8f, 0.9f, 1f);

        /// <summary>کپی لینک کامل در کلیپ‌بورد سیستم (Editor/Standalone: GUI؛ WebGL: کلیپ‌بورد مرورگر)</summary>
        private void OnCopyLink()
        {
            if (string.IsNullOrEmpty(currentLink))
            {
                SetLinkStatus("ابتدا یک موقعیت ثبت کنید", LinkWarnColor);
                return;
            }

#if UNITY_WEBGL && !UNITY_EDITOR
            // در WebGL نتیجهٔ واقعی کپی از JS (نوار مرورگر) برمی‌گردد؛ قبل از آن موفقیت اعلام نمی‌شود.
            try
            {
                int started = MetaRangeRespawnRequestCopy(gameObject.name, currentLink);
                // started == 0 ⇒ کلیک واقعی DOM همین حالا کپی را انجام داده؛ نتیجه از OnWebGLRespawnResult می‌آید.
                if (started != 0)
                    SetLinkStatus("در حال کپی…", LinkPendingColor);
            }
            catch (Exception e)
            {
                SetLinkStatus("کپی لینک ناموفق بود — لینک را دستی کپی کنید", LinkErrorColor);
                Debug.LogError("[OwnerPanel] خطا در کپی WebGL: " + e.Message + "  |  لینک: " + currentLink);
            }
#else
            try
            {
                GUIUtility.systemCopyBuffer = currentLink;
                SetLinkStatus("لینک کپی شد", LinkOkColor);
                Debug.Log("[OwnerPanel] لینک کپی شد: " + currentLink);
            }
            catch (Exception e)
            {
                SetLinkStatus("کپی خودکار ممکن نشد — لینک را دستی انتخاب کنید", LinkWarnColor);
                Debug.LogWarning("[OwnerPanel] کپی کلیپ‌بورد ناموفق: " + e.Message + "  |  لینک: " + currentLink);
            }
#endif
        }

        /// <summary>
        /// ذخیرهٔ لینک در فایل متنی:
        /// Editor: SaveFilePanel، Standalone: persistentDataPath، WebGL: دانلود مستقیم مرورگر (Blob + a[download]).
        /// </summary>
        private void OnDownloadLink()
        {
            if (string.IsNullOrEmpty(currentLink))
            {
                SetLinkStatus("ابتدا یک موقعیت ثبت کنید", LinkWarnColor);
                return;
            }

            string safeEnv = SanitizePositionName(EnvironmentCreator.StoredEnvironmentName);
            if (string.IsNullOrEmpty(safeEnv)) safeEnv = "env";
            string fileName = "spawn_" + safeEnv + "_" + SanitizePositionName(currentSpawnId) + ".txt";

#if UNITY_WEBGL && !UNITY_EDITOR
            // در WebGL نوشتن در persistentDataPath برای کاربر دیده نمی‌شود؛ فایل مستقیم توسط مرورگر دانلود می‌شود.
            try
            {
                MetaRangeRespawnSetLink(currentLink, fileName);
                int started = MetaRangeRespawnRequestDownloadLink(gameObject.name, currentLink, fileName);
                // started == 0 ⇒ کلیک واقعی DOM همین حالا دانلود را انجام داده؛ نتیجه از OnWebGLRespawnResult می‌آید.
                if (started != 0)
                    SetLinkStatus("در حال آماده‌سازی دانلود…", LinkPendingColor);
            }
            catch (Exception e)
            {
                SetLinkStatus("خطا در ذخیره فایل", LinkErrorColor);
                Debug.LogError("[OwnerPanel] خطا در ارسال فایل لینک به مرورگر: " + e.Message);
            }
#else
            string path;
#if UNITY_EDITOR
            path = UnityEditor.EditorUtility.SaveFilePanel("ذخیره لینک ریسپان", "", fileName, "txt");
            if (string.IsNullOrEmpty(path)) { SetLinkStatus("ذخیره لغو شد", new Color(0.85f, 0.9f, 1f)); return; }
#else
            path = System.IO.Path.Combine(Application.persistentDataPath, fileName);
#endif
            try
            {
                System.IO.File.WriteAllText(path, currentLink, new UTF8Encoding(false));
                SetLinkStatus("فایل لینک ذخیره شد", LinkOkColor);
                Debug.Log("[OwnerPanel] فایل لینک ذخیره شد: " + path);
            }
            catch (Exception e)
            {
                SetLinkStatus("خطا در ذخیره فایل", LinkErrorColor);
                Debug.LogError("[OwnerPanel] خطا در ذخیرهٔ لینک: " + e.Message);
            }
#endif
        }

        private void OnDownloadQr()
        {
            if (qrImage == null || !(qrImage.texture is Texture2D))
            {
                // قبلاً فقط لاگ می‌شد و کاربر هیچ بازخوردی نمی‌گرفت
                SetLinkStatus("QR هنوز آماده نیست — چند لحظه بعد دوباره تلاش کنید", LinkWarnColor);
                Debug.LogWarning("[OwnerPanel] QR هنوز دانلود نشده است");
                return;
            }

#if UNITY_WEBGL && !UNITY_EDITOR
            // در WebGL تصویر PNG (از همان تکسچر QR) توسط مرورگر با نام qr_spawn.png دانلود می‌شود.
            try
            {
                SyncWebGLQrTexture(false);
                int started = MetaRangeRespawnRequestDownloadQr(gameObject.name);
                // started == 0 ⇒ کلیک واقعی DOM همین حالا دانلود را انجام داده؛ نتیجه از OnWebGLRespawnResult می‌آید.
                if (started != 0)
                    SetLinkStatus("در حال آماده‌سازی دانلود QR…", LinkPendingColor);
            }
            catch (Exception e)
            {
                SetLinkStatus("خطا در ذخیره QR", LinkErrorColor);
                Debug.LogError("[OwnerPanel] خطا در ارسال QR به مرورگر: " + e.Message);
            }
#else
            byte[] png = ((Texture2D)qrImage.texture).EncodeToPNG();

#if UNITY_EDITOR
            // در ادیتور: انتخاب مسیر ذخیره
            string path = UnityEditor.EditorUtility.SaveFilePanel(
                "ذخیره QR کد ریسپان", "", "qr_spawn", "png");
            if (string.IsNullOrEmpty(path)) return;   // انصراف کاربر
#else
            // در بیلد: پوشهٔ دائمی بازیکن
            string path = System.IO.Path.Combine(Application.persistentDataPath, "qr_spawn.png");
#endif
            try
            {
                System.IO.File.WriteAllBytes(path, png);
                Debug.Log("[OwnerPanel] QR ذخیره شد: " + path);
            }
            catch (Exception e)
            {
                Debug.LogError("[OwnerPanel] خطا در ذخیره QR: " + e.Message);
            }
#endif
        }

        public void UpdatePosition(string env, string posId, Vector3 newPos, Quaternion newRot, bool moveAvatar = false)
        {
            StartCoroutine(SendUpdate(env, posId, newPos, newRot, moveAvatar));
        }

        /// <summary>نسخهٔ قابل await برای کارت ویرایش (پس از پایان، کارت رفرش می‌شود)</summary>
        public IEnumerator UpdatePositionRoutine(string env, string posId, Vector3 newPos, Quaternion newRot, bool moveAvatar)
        {
            yield return SendUpdate(env, posId, newPos, newRot, moveAvatar);
        }

        /// <summary>
        /// تغییر نام یونیک موقعیت (Rename) — کلید JSON و بخش spawn لینک عوض می‌شود،
        /// مختصات دست‌نخورده می‌مانند.
        /// </summary>
        public IEnumerator RenamePosition(string env, string oldId, string newId, Action<bool> onDone)
        {
            bool ok = false;

            if (string.IsNullOrEmpty(newId) || newId == oldId)
            {
                onDone?.Invoke(true);
                yield break;
            }

            var body = new RenamePositionBody
            {
                environmentName = env,
                positionId = oldId,
                newPositionId = newId
            };

            var reply = new MetarangeNet.Reply();
            yield return MetarangeNet.PutJson(MetaRangeConfig.ServerUrl, "/api/rename-position", JsonUtility.ToJson(body), reply);

            if (reply.ok)
            {
                ok = true;
                Debug.Log("[OwnerPanel] نام موقعیت تغییر کرد: " + oldId + " → " + newId);
                SetRegisterStatus("نام تغییر کرد: " + newId, new Color(0.4f, 1f, 0.55f));
            }
            else if (reply.code == 409)
            {
                Debug.LogWarning("[OwnerPanel] نام «" + newId + "» تکراری است");
                SetRegisterStatus("نام تکراری است", new Color(1f, 0.4f, 0.4f));
            }
            else
            {
                Debug.LogError("[OwnerPanel] تغییر نام ناموفق — " + reply.Detail());
                SetRegisterStatus("خطا در تغییر نام", new Color(1f, 0.4f, 0.4f));
            }

            StartCoroutine(RefreshList());
            onDone?.Invoke(ok);
        }

        private IEnumerator SendUpdate(string env, string posId, Vector3 newPos, Quaternion newRot, bool moveAvatar)
        {
            var body = new AddPositionBody
            {
                environmentName = env,
                positionId = posId,
                position = Vec3Data.From(newPos),
                rotation = QuatData.From(newRot)
            };

            string json = JsonUtility.ToJson(body);
            var reply = new MetarangeNet.Reply();

            yield return MetarangeNet.PutJson(MetaRangeConfig.ServerUrl, "/api/update-position", json, reply);

            if (reply.ok)
            {
                // آواتار باید واقعاً به نقطهٔ ویرایش‌شده برود (مقاوم به CharacterController/Rigidbody)
                if (moveAvatar) MoveAvatarTo(newPos, newRot);

                Debug.Log("[OwnerPanel] موقعیت بروزرسانی شد: " + posId +
                          (moveAvatar ? "  → آواتار منتقل شد به " + newPos.ToString("F2") : ""));
                SetRegisterStatus("ویرایش ذخیره شد: " + posId, new Color(0.4f, 1f, 0.55f));
                StartCoroutine(RefreshList());
            }
            else
            {
                Debug.LogError("[OwnerPanel] خطا در بروزرسانی — " + reply.Detail());
                SetRegisterStatus("خطا در ویرایش", new Color(1f, 0.4f, 0.4f));
            }
        }

        /// <summary>
        /// جابه‌جایی مطمئن آواتار:
        /// CharacterController و Rigidbody بعد از SetPositionAndRotation معمولاً
        /// موقعیت را در فریم بعدی برمی‌گردانند، پس موقتاً غیرفعال و سپس دوباره فعال می‌شوند.
        /// </summary>
        public void MoveAvatarTo(Vector3 pos, Quaternion rot)
        {
            if (avatar == null)
            {
                Debug.LogWarning("[OwnerPanel] آواتار برای جابه‌جایی تعریف نشده است");
                return;
            }

            CharacterController cc = avatar.GetComponent<CharacterController>();
            if (cc != null && cc.enabled) cc.enabled = false;

            Rigidbody rb = avatar.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                if (rb.isKinematic) rb.position = pos;
                else rb.MovePosition(pos);
            }

            avatar.SetPositionAndRotation(pos, rot);

            if (cc != null && !cc.enabled) cc.enabled = true;

            Debug.Log("[OwnerPanel] آواتار منتقل شد → " + pos.ToString("F2") +
                      (cc != null ? "  (CharacterPlayer باز فعال شد)" : "") +
                      (rb != null ? "  (Rigidbody اعمال شد)" : ""));
        }

        /// <summary>تبدیل متن فیلد به عدد — مستقل از جداکنندهٔ اعشار سیستم (نقطه/ممیز/کاما)</summary>
        public static float ParseFloat(string text, float fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;

            // جداکننده‌های ممکن: نقطهٔ لاتین، ممیز عربی «٫» (U+066B)، کاما «،» (U+060C) و فاصله
            var sb = new StringBuilder(text.Trim().Length);
            foreach (char c in text.Trim())
            {
                if (char.IsDigit(c) || c == '-' || c == '+' || c == '.') sb.Append(c);
                else if (c == '\u066B' || c == '\u060C' || c == ',' || char.IsWhiteSpace(c) ||
                         c == '\u200C' || c == '\u200F') sb.Append('.');
                // سایر کاراکترها (مثل حروف) نادیده گرفته می‌شوند
            }

            string s = sb.ToString();
            if (s.Length > 0)
            {
                if (float.TryParse(s, System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out float v)) return v;
            }

            if (float.TryParse(text.Trim(), System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.CurrentCulture, out float v2)) return v2;

            Debug.LogWarning("[OwnerPanel] تبدیل عدد ناموفق: \"" + text + "\"");
            return fallback;
        }

        public IEnumerator RefreshList()
        {
            string env = EnvironmentCreator.StoredEnvironmentName;
            if (string.IsNullOrEmpty(env)) yield break;

            var reply = new MetarangeNet.Reply();
            yield return MetarangeNet.Get(MetaRangeConfig.ServerUrl,
                "/api/list-positions?env=" + UnityWebRequest.EscapeURL(env), reply);

            if (!reply.ok)
            {
                Debug.LogError("[OwnerPanel] خطا در دریافت لیست — " + reply.Detail());
                yield break;
            }

            var dict = ParseDict(reply.body);
            ClearCards();
            knownIds.Clear();
            foreach (string key in dict.Keys) knownIds.Add(key);

            if (dict.Count == 0)
            {
                if (emptyListText != null) emptyListText.gameObject.SetActive(true);
                yield break;
            }

            if (emptyListText != null) emptyListText.gameObject.SetActive(false);

            foreach (var kv in dict)
            {
                if (cardPrefab == null || cardContainer == null) continue;

                GameObject card = Instantiate(cardPrefab, cardContainer);
                card.SetActive(true);

                var cardUI = card.GetComponent<PositionCardUI>();
                if (cardUI != null)
                    cardUI.Setup(env, kv.Key, kv.Value, this);

                spawnedCards.Add(card);
            }
        }

        private void ClearCards()
        {
            foreach (var c in spawnedCards)
                if (c != null) Destroy(c);
            spawnedCards.Clear();
            editingCard = null;   // کارت مرجع دیگر وجود ندارد
        }

        /// <summary>
        /// پارسر پاسخ `GET /api/list-positions`.
        /// پاسخ سرور یک شیء ساده است: { "نام۱": {...}, "نام۲": {...} }
        /// نام‌ها دلخواه‌اند (فارسی یا لاتین)؛ بنابراین هر کلیدی پذیرفته می‌شود
        /// — نه فقط کلیدهایی که با "pos_" شروع شوند.
        /// اگر پاسخ به‌صورت {"positions": {...}} هم باشد، محتوای داخلی خوانده می‌شود.
        /// </summary>
        public static Dictionary<string, PositionEntry> ParseDict(string json)
        {
            var result = new Dictionary<string, PositionEntry>();
            if (string.IsNullOrEmpty(json)) return result;

            int root = json.IndexOf('{');
            if (root < 0) return result;

            ScanEntries(json, root, result, 0);
            return result;
        }

        /// <summary>اسکن جفت‌های کلید/مقدار در عمق مشخص (عمق ۰ = همان شیء)</summary>
        private static void ScanEntries(string json, int objStart, Dictionary<string, PositionEntry> result, int depth)
        {
            int i = objStart + 1;

            while (i < json.Length)
            {
                // پرش تا کلید بعدی
                while (i < json.Length && (char.IsWhiteSpace(json[i]) || json[i] == ',')) i++;
                if (i >= json.Length || json[i] == '}') break;
                if (json[i] != '"') break;   // ساختار نامعتبر

                if (!TryReadString(json, ref i, out string key)) break;

                // تا کلید ':'
                while (i < json.Length && json[i] != ':') i++;
                if (i >= json.Length) break;
                i++;
                while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
                if (i >= json.Length) break;

                // مقدار باید شیء باشد
                if (json[i] != '{') break;
                int valueStart = i;
                if (!TrySkipObject(json, ref i)) break;

                string value = json.Substring(valueStart, i - valueStart);

                // پشتیبانی از پاسخ پیچیده: {"positions": {...}}
                if (key == "positions" && depth == 0)
                {
                    ScanEntries(json, valueStart, result, depth + 1);
                    continue;
                }

                try
                {
                    var entry = JsonUtility.FromJson<PositionEntry>(value);
                    if (entry != null && entry.position != null && !result.ContainsKey(key))
                        result[key] = entry;
                }
                catch { }
            }
        }

        /// <summary>خواندن یک رشتهٔ JSON (با هندل کردن escape) و قرار دادن i بعد از رشته</summary>
        private static bool TryReadString(string json, ref int i, out string value)
        {
            value = string.Empty;
            int start = i + 1;
            int j = start;
            var sb = new StringBuilder();

            while (j < json.Length)
            {
                char c = json[j];
                if (c == '\\' && j + 1 < json.Length)
                {
                    sb.Append(json[j + 1]);   // \n \" \\ و …
                    j += 2;
                    continue;
                }
                if (c == '"')
                {
                    value = sb.Length > 0 ? sb.ToString() : json.Substring(start, j - start);
                    i = j + 1;
                    return true;
                }
                sb.Append(c);
                j++;
            }
            return false;
        }

        /// <summary>رد کردن یک شیءٔ JSON (با احتساب رشته‌ها) و قرار دادن i بعد از '}'</summary>
        private static bool TrySkipObject(string json, ref int i)
        {
            int depth = 0;
            bool inString = false;
            int j = i;

            while (j < json.Length)
            {
                char c = json[j];
                if (inString)
                {
                    if (c == '\\') j++;
                    else if (c == '"') inString = false;
                }
                else
                {
                    if (c == '"') inString = true;
                    else if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0) { i = j + 1; return true; }
                    }
                }
                j++;
            }
            return false;
        }

        // =====================================================================
        // پل WebGL (فقط بیلد WebGL): کپی لینک و دانلود لینک/QR در مرورگر
        // =====================================================================
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern void MetaRangeRespawnConfigure(string ownerObjectName);
        [DllImport("__Internal")] private static extern void MetaRangeRespawnDetach(string ownerObjectName);
        [DllImport("__Internal")] private static extern void MetaRangeRespawnSetLink(string link, string fileName);
        [DllImport("__Internal")] private static extern void MetaRangeRespawnSetQr(string qrBase64);
        [DllImport("__Internal")] private static extern void MetaRangeRespawnSetHotRects(int unityWidth, int unityHeight, string rectsCsv);
        [DllImport("__Internal")] private static extern int MetaRangeRespawnRequestCopy(string ownerObjectName, string link);
        [DllImport("__Internal")] private static extern int MetaRangeRespawnRequestDownloadLink(string ownerObjectName, string link, string fileName);
        [DllImport("__Internal")] private static extern int MetaRangeRespawnRequestDownloadQr(string ownerObjectName);

        private bool webglStarted;
        private bool webglConfigured;
        private string webglOwnerName = "";
        private string webglPushedLink;
        private string webglPushedFileName;
        private Texture2D webglPushedQrTexture;
        private string webglPushedRects;
        private int webglPushedScreenW = -1;
        private int webglPushedScreenH = -1;
        private static readonly Vector3[] webglCornerBuffer = new Vector3[4];
        private static readonly StringBuilder webglRectsBuilder = new StringBuilder(96);

        private void InitWebGLBridge()
        {
            try
            {
                webglOwnerName = gameObject.name;
                MetaRangeRespawnConfigure(webglOwnerName);
                webglConfigured = true;
                SyncWebGLState(true);
            }
            catch (Exception e)
            {
                Debug.LogError("[OwnerPanel] خطا در راه‌اندازی پل WebGL: " + e.Message);
            }
        }

        private void DetachWebGLBridge()
        {
            if (!webglConfigured) return;
            webglConfigured = false;
            try { MetaRangeRespawnDetach(string.IsNullOrEmpty(webglOwnerName) ? gameObject.name : webglOwnerName); }
            catch (Exception e) { Debug.LogWarning("[OwnerPanel] خطا در آزادسازی پل WebGL: " + e.Message); }
            webglPushedLink = null;
            webglPushedFileName = null;
            webglPushedQrTexture = null;
            webglPushedRects = null;
            webglPushedScreenW = -1;
            webglPushedScreenH = -1;
        }

        // وقتی ماژول بسته و ContentPanel غیرفعال می‌شود LateUpdate اجرا نمی‌شود؛ پل باید همان لحظه جدا شود تا:
        // ۱) کلیک روی صفحهٔ بازی (پشت پنل بسته) اکشن کپی/دانلود را اجرا نکند،
        // ۲) نتیجهٔ دیررسِ JS (مثلاً کپی در حال انتظار) به آبجکت غیرفعال SendMessage نشود (بدون خطای کنسول).
        private void OnDisable()
        {
            DetachWebGLBridge();
        }

        // با باز شدن دوبارهٔ ماژول، پل (لینک، QR، مستطیل‌های داغ) از نو همگام می‌شود.
        private void OnEnable()
        {
            if (webglStarted) InitWebGLBridge();
        }

        private void LateUpdate()
        {
            SyncWebGLState(false);
        }

        /// <summary>همگام‌سازی لینک، فایل QR و مستطیل‌های داغ دکمه‌ها با JS (فقط وقتی چیزی عوض شده باشد)</summary>
        private void SyncWebGLState(bool force)
        {
            if (!webglConfigured) return;
            try
            {
                string link = currentLink ?? "";
                string fileName = "";
                if (!string.IsNullOrEmpty(link))
                {
                    string safeEnv = SanitizePositionName(EnvironmentCreator.StoredEnvironmentName);
                    if (string.IsNullOrEmpty(safeEnv)) safeEnv = "env";
                    fileName = "spawn_" + safeEnv + "_" + SanitizePositionName(currentSpawnId) + ".txt";
                }
                if (force || link != webglPushedLink || fileName != webglPushedFileName)
                {
                    MetaRangeRespawnSetLink(link, fileName);
                    webglPushedLink = link;
                    webglPushedFileName = fileName;
                }

                SyncWebGLQrTexture(force);

                string rects = BuildWebGLHotRectsCsv();
                int sw = Screen.width;
                int sh = Screen.height;
                if (force || rects != webglPushedRects || sw != webglPushedScreenW || sh != webglPushedScreenH)
                {
                    MetaRangeRespawnSetHotRects(sw, sh, rects);
                    webglPushedRects = rects;
                    webglPushedScreenW = sw;
                    webglPushedScreenH = sh;
                }
            }
            catch (Exception e)
            {
                Debug.LogError("[OwnerPanel] خطا در همگام‌سازی وضعیت WebGL: " + e.Message);
            }
        }

        /// <summary>تکسچر QR را (فقط وقتی عوض شده) به PNG/base64 تبدیل و به JS می‌فرستد</summary>
        private void SyncWebGLQrTexture(bool force)
        {
            Texture2D tex = qrImage != null ? qrImage.texture as Texture2D : null;
            if (!force && ReferenceEquals(tex, webglPushedQrTexture)) return;

            string base64 = "";
            if (tex != null)
            {
                try
                {
                    byte[] png = tex.EncodeToPNG();
                    if (png != null && png.Length > 0) base64 = Convert.ToBase64String(png);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[OwnerPanel] تبدیل QR به PNG برای مرورگر ناموفق بود: " + e.Message);
                    base64 = "";
                }
            }
            MetaRangeRespawnSetQr(base64);
            webglPushedQrTexture = tex;
        }

        private string BuildWebGLHotRectsCsv()
        {
            if (string.IsNullOrEmpty(currentLink)) return "";
            if (sectionResult == null || !sectionResult.activeInHierarchy) return "";

            StringBuilder sb = webglRectsBuilder;
            sb.Length = 0;
            AppendWebGLHotRect(sb, "copy", copyLinkButton);
            AppendWebGLHotRect(sb, "downloadLink", downloadLinkButton);
            AppendWebGLHotRect(sb, "downloadQr", downloadQrButton);
            return sb.ToString();
        }

        private static void AppendWebGLHotRect(StringBuilder sb, string action, Button button)
        {
            if (button == null) return;
            if (!button.gameObject.activeInHierarchy) return;
            if (!button.interactable || !button.IsInteractable()) return;   // شامل CanvasGroup.interactable پنل هنگام بسته‌شدن

            RectTransform rt = button.transform as RectTransform;
            if (rt == null) return;

            Canvas canvas = button.GetComponentInParent<Canvas>();
            Camera cam = null;
            if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                cam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;

            Rect rect = ScreenRectOf(rt, cam);

            // کلیپ با ناحیهٔ دیدنی ScrollRect (بخش‌های بیرون ویوپورت با RectMask2D پنهان‌اند و کلیک نمی‌گیرند)
            ScrollRect scroll = button.GetComponentInParent<ScrollRect>();
            if (scroll != null)
            {
                RectTransform viewport = scroll.viewport != null ? scroll.viewport : scroll.transform as RectTransform;
                if (viewport != null && viewport != rt)
                {
                    Camera viewCam = cam;
                    Canvas viewCanvas = viewport.GetComponentInParent<Canvas>();
                    if (viewCanvas != null)
                    {
                        if (viewCanvas.renderMode == RenderMode.ScreenSpaceOverlay) viewCam = null;
                        else if (viewCam == null) viewCam = viewCanvas.worldCamera != null ? viewCanvas.worldCamera : Camera.main;
                    }
                    Rect view = ScreenRectOf(viewport, viewCam);
                    if (!rect.Overlaps(view)) return;
                    rect = Rect.MinMaxRect(
                        Mathf.Max(rect.xMin, view.xMin), Mathf.Max(rect.yMin, view.yMin),
                        Mathf.Min(rect.xMax, view.xMax), Mathf.Min(rect.yMax, view.yMax));
                }
            }

            // فقط داخل صفحه (بیرون کانواس کلیک به Unity نمی‌رسد)
            float sxMin = Mathf.Max(0f, rect.xMin), sxMax = Mathf.Min(Screen.width, rect.xMax);
            float syMin = Mathf.Max(0f, rect.yMin), syMax = Mathf.Min(Screen.height, rect.yMax);
            if (sxMax - sxMin < 2f || syMax - syMin < 2f) return;

            int x = Mathf.RoundToInt(sxMin);
            int y = Mathf.RoundToInt(syMin);
            int w = Mathf.RoundToInt(sxMax) - x;
            int h = Mathf.RoundToInt(syMax) - y;
            if (w < 2 || h < 2) return;

            if (sb.Length > 0) sb.Append(';');
            sb.Append(action).Append(',').Append(x).Append(',').Append(y).Append(',').Append(w).Append(',').Append(h);
        }

        private static Rect ScreenRectOf(RectTransform rt, Camera cam)
        {
            rt.GetWorldCorners(webglCornerBuffer);
            Vector2 bl = RectTransformUtility.WorldToScreenPoint(cam, webglCornerBuffer[0]);
            Vector2 tr = RectTransformUtility.WorldToScreenPoint(cam, webglCornerBuffer[2]);
            return Rect.MinMaxRect(
                Mathf.Min(bl.x, tr.x), Mathf.Min(bl.y, tr.y),
                Mathf.Max(bl.x, tr.x), Mathf.Max(bl.y, tr.y));
        }

        /// <summary>
        /// نتیجهٔ واقعی اکشن‌های WebGL که از JS (SendMessage) برمی‌گردد؛ payload = "action|result".
        /// فقط اینجا وضعیت نهایی موفقیت/شکست نوشته می‌شود.
        /// </summary>
        public void OnWebGLRespawnResult(string payload)
        {
            if (string.IsNullOrEmpty(payload)) return;
            int bar = payload.IndexOf('|');
            if (bar <= 0 || bar >= payload.Length - 1) return;

            string action = payload.Substring(0, bar);
            string result = payload.Substring(bar + 1);

            switch (action)
            {
                case "copy":
                    if (result == "ok")
                    {
                        SetLinkStatus("لینک کپی شد", LinkOkColor);
                        Debug.Log("[OwnerPanel] لینک کپی شد (کلیپ‌بورد مرورگر)");
                    }
                    else if (result == "manual")
                    {
                        SetLinkStatus("کپی خودکار ممکن نشد — لینک را دستی کپی کنید (Ctrl+C)", LinkWarnColor);
                        Debug.LogWarning("[OwnerPanel] کپی خودکار WebGL ممکن نشد — پنجرهٔ کپی دستی نمایش داده شد");
                    }
                    else if (result == "cancelled")
                    {
                        SetLinkStatus("کپی لغو شد — لینک را دستی کپی کنید (Ctrl+C)", LinkWarnColor);
                        Debug.LogWarning("[OwnerPanel] کپی دستی WebGL لغو شد");
                    }
                    else
                    {
                        SetLinkStatus("کپی لینک ناموفق بود — لینک را دستی کپی کنید", LinkErrorColor);
                        Debug.LogError("[OwnerPanel] کپی WebGL ناموفق بود: " + result);
                    }
                    break;

                case "downloadLink":
                    if (result == "ok")
                    {
                        SetLinkStatus("دانلود فایل لینک شروع شد", LinkOkColor);
                        Debug.Log("[OwnerPanel] دانلود فایل لینک در مرورگر شروع شد");
                    }
                    else
                    {
                        SetLinkStatus("خطا در ذخیره فایل", LinkErrorColor);
                        Debug.LogError("[OwnerPanel] دانلود فایل لینک در مرورگر ناموفق بود: " + result);
                    }
                    break;

                case "downloadQr":
                    if (result == "ok")
                    {
                        SetLinkStatus("دانلود تصویر QR شروع شد", LinkOkColor);
                        Debug.Log("[OwnerPanel] دانلود تصویر QR در مرورگر شروع شد");
                    }
                    else if (result == "noqr")
                    {
                        SetLinkStatus("QR هنوز آماده نیست — چند لحظه بعد دوباره تلاش کنید", LinkWarnColor);
                        Debug.LogWarning("[OwnerPanel] دانلود QR: هنوز تصویری آماده نیست");
                    }
                    else
                    {
                        SetLinkStatus("خطا در ذخیره QR", LinkErrorColor);
                        Debug.LogError("[OwnerPanel] دانلود QR در مرورگر ناموفق بود: " + result);
                    }
                    break;
            }
        }
#endif
    }
}
