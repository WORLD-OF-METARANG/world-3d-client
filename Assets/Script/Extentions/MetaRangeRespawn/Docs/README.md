# متارنج — MetaRangeRespawn (مستندات v3.9.13)

سیستم ثبت و اشتراک‌گذاری موقعیت ریسپان (Spawn) آواتار: ماژول کشویی یونیتی + API متارنج روی سرور اصلی (Express).

مالک موقعیت‌های دلخواه را با نام یونیک ثبت می‌کند و لینک/QR را برای بازیکن می‌فرستد؛ بازیکن با باز کردن لینک دقیقاً در همان نقطه اسپان می‌شود.

| | |
|---|---|
| **نسخهٔ پکیج یونیتی** | **v3.9.13** |
| نسخهٔ سرور (`/api/health`) | `3.1` (شمارهٔ مستقل سرور) |
| فضای‌نام کد | `MetaRange.Avatar` |
| مسیر Tool | `Tools ▸ متارنج ▸ راه‌اندازی سیستم ریسپان آواتار` |
| Base تولید (WebGL / صحنه) | `https://dev-world-3d.metarang.com/metarange-api` |
| Base لوکال (Editor / بیلد غیر WebGL) | `http://127.0.0.1:4000` |

> شمارهٔ نسخهٔ سرور (`3.1`) عمداً از نسخهٔ پکیج یونیتی جداست؛ سرور فقط API است و تغییرات UI روی آن اثری ندارد.
>
> در WebGL و صحنهٔ گیم‌پلی همیشه از Base تولید استفاده می‌شود؛ هرگز پورت داخلی `8080` را در کلاینت نگذارید. Nginx مسیر `/metarange-api/` را به `127.0.0.1:8080` پروکسی می‌کند و پیشوند را حذف می‌کند. جزئیات: [`metaverse-server/docs/metarange-spawn-integration.md`](../../../../../metaverse-server/docs/metarange-spawn-integration.md).

---

## شروع سریع (۳ دقیقه)

```bash
# ۱) سرور — API متارنج داخل همان پردازش اصلی بک‌اند سرو می‌شود (WS_PORT=8080 پشت Nginx)
cd metaverse-server
npm install
npm start
```

سلامت سرور (از بیرون):

```powershell
Invoke-RestMethod https://dev-world-3d.metarang.com/metarange-api/api/health
# {"ok":true,"service":"metarange-respawn","version":"3.1","environments":5}
```

> سرور قدیمی `metaverse-spawn-server` بازنشسته است؛ داده‌ها در `metaverse-server/data/metarange-spawn/environments/` قرار دارند.

```text
۲) یونیتی: Player را در Hierarchy انتخاب کنید
   Tools ▸ متارنج ▸ راه‌اندازی سیستم ریسپان آواتار

۳) Play کنید:
   روی دکمهٔ «MetaRange Respawn  v» (گوشهٔ بالا-راست) بزنید تا ماژول کشویی باز شود
   → در بخش «ساخت فایل محیط»: نام محیط را بنویسید → «ساخت فایل محیط»
   → در بخش «۱) پنل مالک»: تیک «مالک هستم» → نام موقعیت → «ثبت موقعیت»
   سپس در سکشن «لینک و QR»: «کپی لینک» یا «دانلود لینک» یا «دانلود QR»
   (برای بستن ماژول دوباره روی همان دکمه — حالا با علامت ^ — بزنید)
```

اگر بدون ساخت محیط «ثبت موقعیت» را بزنید، فقط پیام راهنما نمایش داده می‌شود و **هیچ درخواستی به سرور ارسال نمی‌گردد**.

---

## ماژول کشویی واحد UI

همهٔ UI متارنج در یک **ماژول کشویی واحد** در سمت راست صفحه قرار دارد (`MetaRange_CreateEnvCanvas ▸ MetaRange_Module`؛ Canvas مستقل با `sortingOrder=100` و رفرنس 1920×1080).

| بخش | آبجکت | کار |
|-----|-------|-----|
| دکمهٔ هدر (همیشه‌نمایان) | `MetaRange_Module ▸ HeaderButton` (`Label`: «MetaRange Respawn  v/^») | باز/بسته کردن ماژول با انیمیشن محو/لغزش (۰٫۱۸ ثانیه) — پیش‌فرض بسته |
| محتوای کشویی | `MetaRange_Module ▸ ContentPanel ▸ PanelContent` (اسکرول‌شونده؛ در صحنهٔ ذخیره‌شده `inactive`) | شامل عنوان `HeaderTitle` («ریسپان متارنگ») و چهار سکشن زیر |
| ساخت محیط (`Section_CreateEnvironment`) | داخل `PanelContent` | `EnvNameInput` + `CreateEnvButton` («ساخت فایل محیط») + `CreateEnvResult` |
| مالک (`Section_Owner`) | داخل `PanelContent` | تیک «مالک هستم» + موقعیت زنده + نام یونیک + «ثبت موقعیت» + وضعیت |
| لینک و QR (`Section_Result`) | داخل `PanelContent` (پیش‌فرض مخفی) | `LinkText` · `QrRawImage` · دکمه‌های کپی/دانلود · `LinkStatusText` |
| لیست موقعیت‌ها (`Section_PositionList`) | داخل `PanelContent` | `EmptyListText` · `PositionsScroll` (کارت‌ها) |

ترتیب `PanelContent`: `HeaderTitle` → `Section_CreateEnvironment` → `Section_Owner` → `Section_Result` → `Section_PositionList`.

کنترلر `MetaRangeModuleToggle` روی `MetaRange_Module` کلیک دکمهٔ هدر را در زمان اجرا (Awake/OnEnable) وصل می‌کند تا در Editor و WebGL یکسان کار کند؛ `OwnerPanel` و `EnvironmentCreator` و بریج‌ها بدون تغییر منطق داخل همین ماژول استفاده می‌شوند. جای‌گذاری در 1920×1080: `x[1384,1904]`، `y[222,704]` (بین خوشهٔ بالای ویس/Consent و کنترل‌های پایین‌راست/DayNight HUD).

**تنظیم ارتفاع بازشو:** فیلد سریالایزشدهٔ `contentHeight` روی `MetaRange_Module` (پیش‌فرض `510`، حداقل `120`) ارتفاع `ContentPanel` را تعیین می‌کند. چیدمان `ContentPanel` از نوع top-stretch است (`anchorMin=(0,1)`، `anchorMax=(1,1)`، `pivot=(0.5,1)`، `anchoredPosition=(0,-66)`، `sizeDelta=(0,contentHeight)`)؛ لبهٔ بالا زیر `HeaderButton` (۵۸px + ۸px فاصله) ثابت می‌ماند و عرض آن برابر عرض ماژول است. تغییر مقدار در Inspector در Editor و Play Mode بلافاصله اعمال می‌شود و مهاجرت مجدد، مقدار سفارشی معتبر را حفظ می‌کند. در 1920×1080 با مقدار پیش‌فرض، `ContentPanel` باز `y[128,638]` است (۶٫۷px فاصله تا بالای دکمه‌های ویس پایین-راست در `y≈121.3`).

### ساختار بخش‌های داخل ماژول

| سکشن | محتوا |
|------|-------|
| `Section_CreateEnvironment` — «ساخت فایل محیط» | `EnvNameInput` · `CreateEnvButton` («ساخت فایل محیط») · `CreateEnvResult` (همان `EnvironmentCreator`) |
| `Section_Owner` — «۱) پنل مالک» | `OwnerToggle` («مالک هستم») · `LivePositionText` · `PositionNameInput` · `RegisterPositionButton` («ثبت موقعیت») · `RegisterStatusText` |
| `Section_Result` — «لینک و QR» *(پیش‌فرض مخفی)* | `LinkText` · `QrRow/QrRawImage` · `LinkButtons` · `LinkStatusText` |
| `Section_PositionList` — «۲) موقعیت‌های ذخیره‌شده» | `EmptyListText` · `PositionsScroll` (کارت‌ها داخل آن ساخته می‌شوند) |

> برای صحنه‌های قدیمی (با `MetaRangeRootPanel` و `MetaRange_LeftCreatePanel`) منوی `Tools ▸ متارنگ ▸ تبدیل پنل‌های ریسپان به ماژول کشویی (صحنهٔ فعال)` یا فراخوانی `MigrateVoiceSceneToModuleBatch` در Batchmode همین ساختار را به‌صورت idempotent می‌سازد.

## دکمه‌های خروجی لینک (v3.9.0)

| دکمه | آبجکت | رفتار |
|------|-------|-------|
| **کپی لینک** | `CopyLinkButton` | لینک کامل در کلیپ‌بورد سیستم + پیام سبز «لینک کپی شد» |
| **دانلود لینک** | `DownloadLinkButton` | فایل متنی `spawn_{env}_{positionId}.txt` با لینک در **یک خط** (UTF-8 بدون BOM) |
| **دانلود QR** | `DownloadQrButton` | تصویر PNG کد QR |

تا وقتی لینکی ساخته نشده باشد، دو دکمهٔ اول **غیرفعال** هستند و پیام «ابتدا یک موقعیت ثبت کنید» نشان داده می‌شود.

---

## فهرست مستندات

| فایل | موضوع |
|------|-------|
| [01 — معماری و نمای کلی](01_معماری_و_نمای_کلی.md) | معماری Unity + Node، جریان ثبت/ویرایش/اسپان، نقش هر اسکریپت |
| [02 — نصب و راه‌اندازی](02_نصب_و_راه‌اندازی.md) | پیش‌نیازها، نصب سرور، اجرای Tool، فونت فارسی |
| [03 — راهنمای مالک](03_راهنمای_مالک.md) | جریان گام‌به‌گام: ساخت محیط ← ثبت ← لینک/QR/کپی/دانلود ← ویرایش زنده |
| [04 — لینک بازیکن و اسپان](04_لینک_بازیکن_و_اسپان.md) | فرمت URL، `SpawnFromURL`، مثال فارسی در `spawn` |
| [05 — یکپارچه‌سازی با برنامهٔ اصلی](05_یکپارچه‌سازی_با_برنامه_اصلی.md) | قرارداد Player، Hook‌ها، چک‌لیست تحویل |
| [06 — مرجع API سرور](06_مرجع_API_سرور.md) | همهٔ endpointها با body و کد وضعیت |
| [07 — مرجع کد یونیتی](07_مرجع_کد_یونیتی.md) | فیلدها و متدهای کلیدی هر اسکریپت |
| [08 — عیب‌یابی](08_عیب‌یابی.md) | جدول مشکل ← علت ← راه‌حل |
| [09 — یکپارچه‌سازی با برنج gRPC](09_یکپارچه‌سازی_با_برنچ_gRPC.md) | ادغام با Network_A / Dedicated (بریج اسپان) |
| [10 — جریان لابی تا لینک](10_جریان_لابی_تا_لینک.md) | دکمهٔ لابی ⇒ create-env ⇒ Context ⇒ اسپان ⇒ لینک |
| [CHANGELOG](CHANGELOG.md) | تاریخچهٔ نسخه‌ها |

---

## پیش‌نیازها

| مورد | نسخه |
|------|------|
| Unity | 6 |
| پکیج `com.nosuchstudio.rtltmpro` | هر نسخهٔ سازگار (فقط استفاده می‌شود، تغییر نمی‌کند) |
| فونت TMP فارسی | Vazir / Lalezar (یا هر فونت دارای گلیف فارسی) |
| Node.js | 18+ برای بک‌اند اصلی (`metaverse-server`) |
| وابستگی npm سرور | `express`، `qrcode` (CORS در تولید توسط Nginx) |