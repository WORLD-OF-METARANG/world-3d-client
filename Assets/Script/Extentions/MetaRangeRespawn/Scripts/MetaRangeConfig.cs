using UnityEngine;

namespace MetaRange.Avatar
{
    /// <summary>
    /// تنظیم مرکزی متارنج.
    /// <para>
    /// آدرس سرور Node و آدرس لینک ورود به بازی، هر دو از همین‌جا خوانده می‌شوند؛
    /// دیگر لازم نیست در Inspector چند اسکریپت جدا عوض شوند.
    /// تنها جایی که در صحنه ویرایش می‌شود، آبجکت <see cref="MetaRangeConfigSource"/> است.
    /// </para>
    /// </summary>
    public static class MetaRangeConfig
    {
        /// <summary>آدرس سرور لوکال (Editor و بیلد غیر WebGL) — هم‌خوان با PORT پیش‌فرض metaverse-spawn-server.</summary>
        public const string LocalServerUrl = "http://127.0.0.1:4000";

        /// <summary>آدرس تولید WebGL — پشت Nginx روی /metarange-api/ که به سرور اصلی (WS_PORT=8080) پروکسی می‌شود.
        /// بدون اسلش انتهایی؛ کلاینت خودش /api/... را اضافه می‌کند.</summary>
        public const string ProductionServerUrl = "https://dev-world-3d.metarang.com/metarange-api";

        /// <summary>پیش‌فرض ساخت (آخرین fallback اگر هیچ Config صحنه‌ای نبود).
        /// Editor/لوکال → http://127.0.0.1:4000.
        /// بیلد WebGL (پلیر واقعی) → https://dev-world-3d.metarang.com/metarange-api تا Mixed Content رخ ندهد.
        /// در صحنهٔ گیم‌پلی مقدار ConfigSource صحنه اولویت دارد.</summary>
#if UNITY_WEBGL && !UNITY_EDITOR
        public const string DefaultServerUrl = ProductionServerUrl;
#else
        public const string DefaultServerUrl = LocalServerUrl;
#endif

        /// <summary>پایهٔ لینک ورود به بازی</summary>
        public const string DefaultPlayBaseUrl = "https://dev-world-3d.metarang.com/game";

        static string serverUrl = DefaultServerUrl;
        static string playBaseUrl = DefaultPlayBaseUrl;
        static bool configuredFromScene;
        static bool warnedMissing;

        /// <summary>آدرس سرور متارنج — همهٔ اسکریپت‌ها از همین می‌خوانند</summary>
        public static string ServerUrl
        {
            get
            {
                WarnIfUnconfigured();
                return serverUrl;
            }
        }

        /// <summary>پایهٔ لینک — همهٔ اسکریپت‌ها از همین می‌خوانند</summary>
        public static string PlayBaseUrl
        {
            get
            {
                WarnIfUnconfigured();
                return playBaseUrl;
            }
        }

        /// <summary>آیا مقدارها واقعاً از آبجکت Config صحنه آمده‌اند؟</summary>
        public static bool ConfiguredFromScene => configuredFromScene;

        /// <summary>مقداردهی — فقط <see cref="MetaRangeConfigSource"/> این را صدا می‌زند</summary>
        public static void Apply(string newServerUrl, string newPlayBaseUrl)
        {
            string s = TrimTrailingSlash(newServerUrl);
            if (!string.IsNullOrEmpty(s)) serverUrl = s;

            string p = TrimTrailingSlash(newPlayBaseUrl);
            if (!string.IsNullOrEmpty(p)) playBaseUrl = p;

            configuredFromScene = true;
        }

        /// <summary>پایهٔ لینک با اسلش انتهایی حذف‌شده (برای ساخت «?env=…»)</summary>
        public static string TrimTrailingSlash(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            string v = url.Trim();
            while (v.EndsWith("/")) v = v.Substring(0, v.Length - 1);
            return v;
        }

        /// <summary>
        /// اگر هیچ Config صحنه‌ای پیدا نشود، فقط یک‌بار به‌صورت هشدار راهنما اطلاع می‌دهیم.
        /// در بیلد پلیر غیرتوسعه‌ای ساکت است تا نبود ConfigSource خطای سخت ایجاد نکند.
        /// </summary>
        static void WarnIfUnconfigured()
        {
            if (configuredFromScene || warnedMissing) return;
            warnedMissing = true;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Debug.LogWarning(
                "[متارنج] MetaRangeConfigSource نیست؛ از پیش‌فرض ساخته‌شده استفاده می‌شود. " +
                "یک‌بار «Tools ▸ متارنج ▸ راه‌اندازی سیستم ریسپان آواتار» اجرا کنید یا دستی Config بسازید.\n" +
                "  serverUrl    = " + serverUrl + "\n" +
                "  playBaseUrl  = " + playBaseUrl + "\n" +
                "  منبع=پیش‌فرض ساخت");
#endif
        }

        /// <summary>خلاصهٔ وضعیت برای لاگ/منوی تشخیصی</summary>
        public static string Describe()
        {
            return "serverUrl=" + serverUrl +
                   "  |  playBaseUrl=" + playBaseUrl +
                   "  |  منبع=" + (configuredFromScene ? "Config صحنه" : "پیش‌فرض ساخت");
        }
    }
}
