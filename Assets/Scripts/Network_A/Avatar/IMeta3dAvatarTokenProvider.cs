using System;

namespace Network_A.Avatar
{
    //* قرارداد ارائه دهنده توکن سیستم سه بعدی متا (the model3d API).
    //* پس از ورود موفق کاربر، توکن اختصاصی این سیستم دریافت می شود و توسط این اینترفیس exposing می شود.
    //* پیاده‌سازی واقعی (تبادل توکن با نقطه پایانی real) بدون تغییر کلاینت API قابل اتصال است.
    public interface IMeta3dAvatarTokenProvider
    {
        //* تلاش برای خواندن توکن فعلی. true در صورت وجود توکن معتبر.
        bool TryGetToken(out string token);
        //* ذخیره توکن (قطعه کد ورود/فراخوانی real این را صدا می زند).
        void SetToken(string token);
        //* پاک کردن توکن (به′′جای 401 یا خروج).
        void ClearToken();
        //* رویداد اعتبارسنجی ناموفق توکن (مثلاً پاسخ 401 از API).
        event System.Action OnTokenInvalidated;
    }
}
