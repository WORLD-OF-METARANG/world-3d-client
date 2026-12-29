using UnityEngine;

namespace MetaRange.Avatar
{
    /// <summary>
    /// تنها آبجکتی که در Inspector ویرایش می‌شود.
    /// مقادیرش در <c>Awake</c> به <see cref="MetaRangeConfig"/> منتقل می‌شود
    /// و چون روی ریشهٔ دائمی قرار می‌گیرد، بین صحنه‌ها گم نمی‌شود.
    /// <para>
    /// این کلاس باید در فایل هم‌نام (<c>MetaRangeConfigSource.cs</c>) باشد؛ وگرنه Unity
    /// نمی‌تواند برایش MonoScript بسازد و کامپوننت در صحنه به‌صورت Missing Script لود می‌شود.
    /// </para>
    /// </summary>
    [AddComponentMenu("MetaRange/Config (تنظیم مرکزی سرور)")]
    public class MetaRangeConfigSource : MonoBehaviour
    {
        [Header("تنظیم مرکزی متارنج — فقط همین‌جا ویرایش شود")]
        [Tooltip("آدرس سرور Node متارنج. همهٔ اسکریپت‌ها از همین می‌خوانند. " +
                 "پروڈکشن WebGL: https://dev-world-3d.metarang.com/metarange-api (بدون اسلش انتهایی)")]
        [SerializeField] private string serverUrl = MetaRangeConfig.DefaultServerUrl;

        [Tooltip("پایهٔ لینک ورود به بازی (env/spawn به آن اضافه می‌شود).")]
        [SerializeField] private string playBaseUrl = MetaRangeConfig.DefaultPlayBaseUrl;

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            Push();

            Debug.Log("[متارنج] تنظیم مرکزی اعمال شد | " + MetaRangeConfig.Describe() +
                      "  (برگرفته از: " + name + ")");
        }

        private void OnValidate()
        {
            if (Application.isPlaying) Push();
        }

        void Push()
        {
            MetaRangeConfig.Apply(serverUrl, playBaseUrl);
        }

        /// <summary>آدرس سرورِ همین آبجکت (فقط برای نمایش در ادیتور)</summary>
        public string ServerUrl => serverUrl;

        /// <summary>پایهٔ لینکِ همین آبجکت (فقط برای نمایش در ادیتور)</summary>
        public string PlayBaseUrl => playBaseUrl;
    }
}
