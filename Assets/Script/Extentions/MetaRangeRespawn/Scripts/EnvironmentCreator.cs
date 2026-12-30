using System;
using System.Collections;
using System.Text;
using TMPro;
using RTLTMPro;   
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace MetaRange.Avatar
{
    public class EnvironmentCreator : MonoBehaviour
    {
        [Header("UI")]
        [SerializeField] private TMP_InputField nameInput;
        [SerializeField] private Button createButton;
        [SerializeField] private RTLTextMeshPro resultText;

        // آدرس سرور از تنظیم مرکزی می‌آید: MetaRangeConfigSource در صحنه (Tools ▸ متارنج ▸ راه‌اندازی)

        const string CreateEnvPath = "/api/create-env";
        static bool warnedLocalEnvDisabled;
        static bool warnedCreateEnvUnreachable;

#if !UNITY_EDITOR && !METARANGE_LOCAL_ENV_API
        const string LocalEnvDevArg = "-metarange-local-env";
        static bool? localEnvAllowedInPlayerCached;
#endif

        /// <summary>
        /// create-env یک سرویس اختیاری/توسعه‌ای است. در بیلد پلیر، درخواست به هاست‌های لوکال
        /// (مثل http://127.0.0.1:4000) فقط با فعال‌کردن صریح این فلگ، آرگومان خط فرمان
        /// <c>-metarange-local-env</c>، یا سمبل کامپایل <c>METARANGE_LOCAL_ENV_API</c> انجام می‌شود.
        /// </summary>
        public static bool AllowLocalEnvApiInPlayer { get; set; }

        public static string StoredEnvironmentName { get; private set; } = string.Empty;

        /// <summary>پاک کردن نام ذخیره‌شده (وقتی سرور محیط را ندارد)</summary>
        public static void ClearStoredName()
        {
            StoredEnvironmentName = string.Empty;
        }

        /// <summary>
        /// قفل کردن Context مشترک روی یک env مشخص.
        /// بریج لابی بعد از کلیک روی دکمهٔ محیط این را صدا می‌زند تا OwnerPanel،
        /// لیست کارت‌ها، ثبت موقعیت و لینک خروجی همگی روی همان env کار کنند.
        /// نام ورودی با قاعدهٔ سرور یکسان‌سازی می‌شود.
        /// </summary>
        public static string LockStoredName(string envName)
        {
            string name = NormalizeEnvironmentName(envName);
            if (string.IsNullOrEmpty(name)) return StoredEnvironmentName;

            StoredEnvironmentName = name;
            return name;
        }

        static bool IsLocalServer(string server)
        {
            if (string.IsNullOrWhiteSpace(server)) return true;

            string value = server.Trim();
            Uri uri;
            if (Uri.TryCreate(value, UriKind.Absolute, out uri))
                return uri.IsLoopback;

            return value.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   value.IndexOf("127.0.0.1", StringComparison.Ordinal) >= 0 ||
                   value.IndexOf("[::1]", StringComparison.Ordinal) >= 0;
        }

        static bool LocalEnvApiAllowed()
        {
#if UNITY_EDITOR || METARANGE_LOCAL_ENV_API
            return true;
#else
            if (AllowLocalEnvApiInPlayer) return true;
            if (localEnvAllowedInPlayerCached.HasValue) return localEnvAllowedInPlayerCached.Value;

            bool enabledByArg = false;
            try
            {
                string[] args = System.Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], LocalEnvDevArg, StringComparison.OrdinalIgnoreCase))
                    {
                        enabledByArg = true;
                        break;
                    }
                }
            }
            catch { }

            localEnvAllowedInPlayerCached = enabledByArg;
            return enabledByArg;
#endif
        }

        static bool LogsDevDiagnostics
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || METARANGE_LOCAL_ENV_API
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// در بیلد پلیر (بدون Editor/فلگ توسعه) هرگز به API محیط لوکال درخواست نمی‌زنیم.
        /// true یعنی درخواست ارسال نشد و reply به‌صورت soft-fail پر شده است.
        /// </summary>
        static bool SkipLocalEndpointIfDisabled(string server, string path, MetarangeNet.Reply reply)
        {
            if (!IsLocalServer(server) || LocalEnvApiAllowed()) return false;

            if (reply != null)
            {
                reply.ok = false;
                reply.code = 0;
                reply.url = MetaRangeConfig.TrimTrailingSlash(server ?? "") + path;
                reply.error = "local env API disabled in player build (create-env is optional)";
                reply.body = "";
            }

            if (!warnedLocalEnvDisabled)
            {
                warnedLocalEnvDisabled = true;
                if (LogsDevDiagnostics)
                {
                    Debug.LogWarning("[EnvironmentCreator] create-env اختیاری است؛ API محیط لوکال در بیلد پلیر " +
                                     "غیرفعال است و نادیده گرفته شد (" + (server ?? "(empty)") + ").");
                }
            }

            return true;
        }

        /// <summary>
        /// شکست create-env: اگر سرور در دسترس نبود (responseCode=0 / Cannot connect) فقط یک‌بار
        /// هشدار (در بیلد پلیر ساکت) و ادامهٔ بازی؛ خطاهای واقعی HTTP همچنان LogError می‌شوند.
        /// </summary>
        static void HandleCreateEnvFailure(MetarangeNet.Reply reply, string envName)
        {
            reply.ok = false;

            if (reply.code == 0)
            {
                if (!warnedCreateEnvUnreachable)
                {
                    warnedCreateEnvUnreachable = true;
                    if (LogsDevDiagnostics)
                    {
                        Debug.LogWarning("[EnvironmentCreator] create-env در دسترس نیست (اختیاری) — " +
                                         "ادامه بدون ساخت محیط روی سرور | env=" + envName + " | " + reply.Detail());
                    }
                }
                return;
            }

            Debug.LogError("[EnvironmentCreator] create-env ناموفق — " + reply.Detail());
        }

        /// <summary>
        /// تضمین آماده بودن محیط — از OwnerPanel قابل فراخوانی (بدون UI).
        /// اختیاری/توسعه‌ای: POST /api/create-env می‌زند (idempotent):
        ///   201 → ساخته شد  |  409 → از قبل بود (هر دو موفق)
        /// نام (اگر از قبل ذخیره شده یا خودکار ساخته شود) در StoredEnvironmentName می‌ماند.
        /// اگر سرور لوکال در بیلد پلیر غیرفعال یا در دسترس نباشد، soft-fail با reply.ok=false
        /// و بدون LogError؛ جریان لابی/ساخت/ویس متوقف نمی‌شود.
        /// </summary>
        public static IEnumerator EnsureEnvironment(string server, MetarangeNet.Reply reply)
        {
            // نام موجود را نگه می‌داریم؛ اگر نبود یک نام خودکار می‌سازیم
            string name = !string.IsNullOrEmpty(StoredEnvironmentName)
                ? StoredEnvironmentName
                : ("env_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));

            if (SkipLocalEndpointIfDisabled(server, CreateEnvPath, reply))
                yield break;

            string json = JsonUtility.ToJson(new CreateEnvBody(name));
            yield return MetarangeNet.PostJson(server, CreateEnvPath, json, reply);

            if (reply.code == 201 || reply.code == 409)
            {
                StoredEnvironmentName = name;
                reply.ok = true;
                Debug.Log("[EnvironmentCreator] محیط آماده: " + name + "  (code=" + reply.code + ")");
            }
            else
            {
                HandleCreateEnvFailure(reply, name);
            }
        }

        /// <summary>
        /// تضمین آماده بودن محیط با یک نام مشخص (مثلاً کد ساختمانِ دکمهٔ لابی).
        /// 201 → ساخته شد | 409 → از قبل بود | هر دو موفق‌اند و idempotent هستند.
        /// نام روی StoredEnvironmentName قفل می‌شود تا OwnerPanel و لینک‌سازی همان را ببینند.
        /// نام با safeName سرور هم‌خوان است: حروف/رقم/ـ/_ و محدودهٔ فارسی (U+0600-U+06FF)،
        /// بدون فاصله و بدون نیم‌فاصله. اگر سرور نام را رد کند (400) شکست خورده و قفل نمی‌شود.
        /// اختیاری/توسعه‌ای: در بیلد پلیر بدون فلگ توسعه به سرور لوکال درخواست نمی‌زند و
        /// در صورت عدم دسترسی soft-fail می‌کند.
        /// </summary>
        public static IEnumerator EnsureEnvironment(string server, string envName, MetarangeNet.Reply reply)
        {
            string name = NormalizeEnvironmentName(envName);

            if (string.IsNullOrEmpty(name))
            {
                reply.ok = false;
                reply.error = "Environment name is empty.";
                Debug.LogError("[EnvironmentCreator] نام محیط خالی است — create-env صدا زده نشد.");
                yield break;
            }

            if (SkipLocalEndpointIfDisabled(server, CreateEnvPath, reply))
                yield break;

            string json = JsonUtility.ToJson(new CreateEnvBody(name));
            yield return MetarangeNet.PostJson(server, CreateEnvPath, json, reply);

            if (reply.code == 201 || reply.code == 409)
            {
                StoredEnvironmentName = name;
                reply.ok = true;
                Debug.Log(
                    "[EnvironmentCreator] محیط «" + name + "» آماده است" +
                    (reply.code == 409 ? " (از قبل وجود داشت)" : " (ساخته شد)"));
            }
            else
            {
                HandleCreateEnvFailure(reply, name);
            }
        }

        /// <summary>نام محیط را برای سرور Node امن می‌کند (trim + حذف کاراکترهای غیرمجاز).</summary>
        public static string NormalizeEnvironmentName(string envName)
        {
            if (string.IsNullOrWhiteSpace(envName)) return string.Empty;

            var builder = new StringBuilder(envName.Trim().Length);
            foreach (char c in envName.Trim())
            {
                bool latin = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                bool persian = c >= '\u0600' && c <= '\u06FF';
                bool mark = c == '-' || c == '_';

                if (latin || persian || mark) builder.Append(c);
            }

            if (builder.Length == 0) return string.Empty;
            if (builder.Length > 64) builder.Length = 64;
            return builder.ToString();
        }

        private void Awake()
        {
            if (createButton != null)
                createButton.onClick.AddListener(OnCreateClicked);
        }

        private void OnDestroy()
        {
            if (createButton != null)
                createButton.onClick.RemoveListener(OnCreateClicked);
        }

        private void OnCreateClicked()
        {
            string name = nameInput != null && !string.IsNullOrWhiteSpace(nameInput.text)
                ? nameInput.text.Trim()
                : "env_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");

            StartCoroutine(CreateRoutine(name));
        }

        private IEnumerator CreateRoutine(string envName)
        {
            if (createButton != null) createButton.interactable = false;

            string json = JsonUtility.ToJson(new CreateEnvBody(envName));
            string server = MetaRangeConfig.ServerUrl;
            var reply = new MetarangeNet.Reply();

            if (SkipLocalEndpointIfDisabled(server, CreateEnvPath, reply))
            {
                if (createButton != null) createButton.interactable = true;
                SetResult("ساخت محیط روی این بیلد غیرفعال است (سرویس لوکال اختیاری)", Color.yellow);
                yield break;
            }

            // POST با بدنه JSON واقعی + هدر application/json
            // (در صورت شکست localhost، توسط MetarangeNet یک بار با 127.0.0.1 تلاش می‌شود)
            yield return MetarangeNet.PostJson(server, CreateEnvPath, json, reply);

            if (createButton != null) createButton.interactable = true;

            if (reply.ok)
            {
                StoredEnvironmentName = envName;
                SetResult("محیط «" + envName + "» ساخته شد", Color.green);
            }
            else if (reply.code == 409)
            {
                StoredEnvironmentName = envName;
                SetResult("محیط از قبل وجود دارد", Color.yellow);
            }
            else
            {
                string msg = reply.body;
                try
                {
                    var eb = JsonUtility.FromJson<ErrorBody>(reply.body);
                    if (eb != null && !string.IsNullOrEmpty(eb.error))
                        msg = eb.error;
                }
                catch { }
                if (reply.code == 0) msg = "سرور محیط در دسترس نیست (اختیاری)";
                SetResult("خطا: " + msg, Color.red);
                HandleCreateEnvFailure(reply, envName);
            }
        }

        private void SetResult(string msg, Color color)
        {
            if (resultText != null)
            {
                resultText.text = msg;
                resultText.color = color;
            }
            Debug.Log("[EnvironmentCreator] " + msg);
        }
    }
}
