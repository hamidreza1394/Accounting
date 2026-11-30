# صفحه راه‌اندازی دیتابیس Vendor — اصلاح علت ریشه‌ای، تحویل خودکار نشست، بازطراحی UX و تست‌ها

**تاریخ:** 2026-11-30
**شاخه:** `arena/ed63fa6b-accounting` (پایه: `main@b25d41bb`)
**دامنه:** فقط صفحهٔ راه‌اندازی Vendor (`Vendor/Vendor.Host/Development/`). هیچ ماژول دیگر، هیچ Migration، هیچ Entity و هیچ Endpoint تازه‌ای برای «سیستم Setup موازی» ساخته نشد.

## ۱) علت ریشه‌ای خطای «دیتابیس در دسترس نیست»

`TestConnectionAsync` در `VendorDevelopmentDatabaseSetup.cs` با `InitialCatalog = request.Database` مستقیم به دیتابیس مقصد وصل می‌شد و بعد `DB_NAME()` را با نام دیتابیس مقایسه می‌کرد. روی ماشین تازه که دیتابیس `VendorDb` هنوز ساخته نشده است، SQL Server خطای **4060** (`Cannot open database requested by the login`) برمی‌گرداند؛ کد این حالت را به پیام عمومی «دیتابیس در دسترس نیست؛ نام دیتابیس و دسترسی کاربر را بررسی کنید.» تبدیل می‌کرد. نتیجه: کاربر سرور/رمز درست داشت، اما صفحه پیام گمراه‌کننده نشان می‌داد. مسیر Provisioning از ابتدا به‌درستی به `master` وصل می‌شد و نبودِ دیتابیس را حالت عادی می‌دانست؛ یعنی دو مسیر، دو معنای متفاوت از «اتصال» داشتند.

**اصلاح:** آزمون اتصال اکنون در دو فاز انجام می‌شود:
1. اتصال به کاتالوگ سرور (`master`) برای اثبات دسترسی به سرور و صحت احراز هویت.
2. پرس‌وجوی `SELECT DB_ID(@name)` با پارامتر (بدون الحاق رشته) برای گزارش وجود دیتابیس؛ اگر دیتابیس موجود بود، باز شدن آن هم بررسی می‌شود تا دیتابیس Offline/بدون‌دسترسی از «ساخته‌نشده» تفکیک شود.

نبودن دیتابیس دیگر خطا نیست: پاسخ `success=true` با `databaseExists=false` و پیام «دیتابیس هنوز وجود ندارد و با راه‌اندازی کامل ساخته می‌شود» برمی‌گردد. `save` هم اگر دیتابیس موجود نباشد ذخیره نمی‌کند (`DatabaseMissing`).

**محدودیت محیطی:** در این سندباکس SQL Server واقعی و .NET SDK موجود نیست (`dotnet` نصب نیست و `scripts/dev/install-dotnet.sh --check` با TLS EOF شکست می‌خورد). بنابراین این اصلاح با تست‌های واحد + تست‌های SQL گیت‌شده (`FARANO_VENDOR_TEST_SQLSERVER`) اثبات شده است، نه با اجرای واقعی روی SQL Server. ادعای تست موفق واقعی وجود ندارد.

## ۲) تحویل خودکار Setup Challenge (حذف Copy/Paste)

- خود پردازش Host مرورگر را با `https://localhost:5001/development/database-setup#setup=<challenge>` باز می‌کند.
- Challenge فقط در **Fragment** است: به سرور ارسال نمی‌شود، در لاگ/Proxy نمی‌نشیند، و صفحه آن را با `history.replaceState` بلافاصله از نوار آدرس پاک می‌کند.
- اعتبارسنجی سمت سرور تغییر نکرده: همان هدر `X-Faranou-Setup-Challenge` با کنسول مقایسه می‌شود (constant-time روی hash). مقدار Challenge از هیچ Endpoint خوانده نمی‌شود.
- `/status` فقط بولین `challengeActive` (و `setupOnly`) برمی‌گرداند؛ `IsActive()` هرگز مقدار را افشا نمی‌کند.
- بخش «ورود دستی» فقط برای عیب‌یابی (اجرای بدون Desktop) باقی مانده و پیش‌فرض بسته است.
- `launchSettings.json`: `launchBrowser` حذف شد تا VS مرورگر را با URL ریشه (بدون نشست) باز نکند و Host خودش مرورگر درست را باز کند.

## ۳) UX/UI

- پوسته: `min(1120px, calc(100% - 40px))` به‌جای 920px؛ کارت‌های بخش‌بندی‌شده، سایهٔ ظریف، RTL کامل.
- Server و Database در یک ردیف (`grid-template-columns:1fr 1fr`)؛ در ≤900px یک‌ستونی.
- پنل «وضعیت راه‌اندازی» با شش گام (ارتباط، دسترسی، دیتابیس، ساختار/Migration، Runtime، ذخیره) که فقط از پاسخ واقعی Backend پر می‌شود.
- احراز هویت پویا: انتخاب Windows فیلدهای SQL را مخفی و مقادیر حساس را پاک می‌کند؛ Password با دکمهٔ نمایش/پنهان.
- Trust Server Certificate با هشدار امنیتیinline و پیش‌فرض خاموش.
- دکمه‌ها با شمارهٔ مرحله، حالت «در حال اجرا» (متن دکمه عوض می‌شود تا عرض نپرد)، قفل تک‌کلیک (state machine) و ترتیب ۱→۴.
- حذف تنظیمات: تأییدیهٔ inline که صریحاً می‌گوید فقط Credential حذف می‌شود و دیتابیس SQL باقی می‌ماند (به‌جای `window.confirm`).
- راهنما در `<details>` جمع‌شده تا فضای صفحه گرفته نشود.
- دسترس‌پذیری: label واقعی، `aria-live` برای نتیجه، focus-visible، `aria-pressed` روی دکمهٔ نمایش رمز، `prefers-reduced-motion`.

## ۴) خطاها و شناسهٔ پیگیری

| کد | معنا | پیام کاربر |
|---|---|---|
| `AuthenticationFailed` | 18456 | احراز هویت ناموفق؛ اطلاعات ورود را بررسی کنید. |
| `AccountDisabledOrExpired` | 18470/18487/18488 | حساب غیرفعال/منقضی. |
| `WindowsAuthRejected` | 18452 | هویت ویندوز پذیرفته نشد. |
| `DatabaseNotAccessible` | 4060/916 | دیتابیس قابل باز شدن نیست. |
| `InsufficientPermission` | 262/229/15247 | مجوز لازم نیست. |
| `DatabaseFileError` / `DiskFull` | 5170/5133/5120/1802 · 1105/9002 | خطای فایل/فضای دیسک. |
| `Timeout` | -2 / TimeoutException | پایان مهلت انتظار. |
| `ServerUnreachable` / `InstanceNotFound` | 53/2/10060/11001 · 26/40 | سرور/نمونه در دسترس نیست. |
| `TlsCertificate` | certificate/ssl/AuthenticationException | اعتبارسنجی TLS ناموفق. |
| `InvalidTarget` / `InvalidInput` / `DatabaseMissing` / `AdminIdentityNotAllowed` | گاردها | ورودی/وضعیت نامعتبر. |

`/test` و `/save` در خطاهای SQL یک `trackingId` هشت‌نویسه‌ای تصادفی برمی‌گردانند؛ `/inspect` و `/provision` هم در خطا `trackingId` می‌دهند (بدون `errorCode`). رد هدف ناامن پیش از هر تماس با SQL رخ می‌دهد و فقط `errorCode` دارد. همان `trackingId` در `LogWarning` سرور با کد طبقه‌بندی و «تشخیص ایمن» (شماره/وضعیت خطای SQL یا نوع Exception) ثبت می‌شود؛ نه رمز، نه Connection String و نه نام کاربری. متن Exception هرگز در پاسخ API کپی نمی‌شود.

## ۵) امنیت Runtime

`/save` علاوه بر آزمون اتصال، هویت را بررسی می‌کند: اگر `IS_SRVROLEMEMBER('sysadmin')=1` یا (وقتی دیتابیس موجود است) `IS_ROLEMEMBER('db_owner')=1` باشد، ذخیره با `AdminIdentityNotAllowed` رد می‌شود. یعنی حساب Provisioning/sa به‌عنوان اتصال دائمی Runtime ذخیره نمی‌شود. (این محافظت fail-closed است: خطای بررسی ⇒ رد.)

## ۶) تست‌ها

- Frontend: `tests/vendor-ui/setup-state.test.mjs` — از 16 به **25** تست رسید (parse فرگمنت، رد مقادیر مخدوش، وضعیت‌های شش‌گانه، reset وضعیت با ویرایش فرم، کپی‌ناپذیری snapshot). اجرا: `node --test` → 25/25 موفق.
- Backend (بدون نیاز به SQL): `VendorDevelopmentSetupErrorClassificationTests.cs` — جدول کامل کدهای خطا، عدم افشای متن Exception، اعتبارسنجی نام دیتابیس، و `VendorDevelopmentSetupConnectionStringTests` — اثبات اینکه Connection String آزمون همیشه `InitialCatalog=master` است، Windows بدون Credential، `PersistSecurityInfo=false`، TrustServerCertificate فقط با درخواست صریح، و عدم تزریق کلیدواژه در Connection String.
- Challenge: `IsActive()` بدون افشای مقدار + انقضا.
- SQL integration (گیت‌شده با `FARANO_VENDOR_TEST_SQLSERVER`): `VendorDevelopmentSetupConnectionSqlServerTests.cs` — بازتولید 4060 روی دیتابیس ناموجود و اثبات موفقیت probe سطح سرور، 18456 برای رمز غلط، و شاخهٔ «دیتابیس موجود».
- **اجرا نشده:** `dotnet build/test` (SDK موجود نیست) و تست واقعی SQL Server. CI باید این‌ها را اجرا کند.

## ۷) ریسک‌ها و کارهای باقی‌مانده

- باز شدن خودکار مرورگر روی سرور بدون Desktop شکست می‌خورد؛ در آن حالت مسیر دستی کنسول باقی است (عمداً).
- Fragment در History مرورگر (قبل از `replaceState`) ممکن است لحظه‌ای دیده شود؛ روی همان ماشین محلی است و سرور هرگز آن را نمی‌بیند.
- دکمهٔ «ذخیره اتصال Runtime» پس از Provisioning هم به همان هویت فرم ذخیره می‌کند؛ محافظت `AdminIdentityNotAllowed` جلوی ذخیرهٔ هویت مدیریتی را می‌گیرد، اما تجربهٔ کاربری ایده‌آل این است که بعد از Provisioning، اتصال Runtime ساخته‌شده به‌صورت خودکار از سمت سرور ذخیره شود (پیشنهاد بعدی، نیازمند تصمیم معماری).
- تست‌های Screenshot/مرورگر واقعی اجرا نشده‌اند؛ ظاهر با CSS بازنویسی‌شده و بدون CDN است.
