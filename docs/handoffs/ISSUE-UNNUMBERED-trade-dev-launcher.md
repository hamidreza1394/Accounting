# تحویل وظیفه — ISSUE-UNNUMBERED-trade-dev-launcher

- **Issue:** UNNUMBERED (کار مستقل مالک؛ شمارهٔ Issue جعل نشده است)
- **Agent/مسئول:** Claude (Claude Code)
- **تاریخ:** 2026-12-09
- **وضعیت:** انجام‌شده روی Linux با شواهد واقعی؛ اجرا روی Windows Not Verified

## هدف و معیارهای پذیرش
- [x] راه‌انداز امن و رسمی Development برای Trade بدون اجرای دستی دستورات (`Start-TradeDevelopment.bat` و `scripts/Start-TradeDevelopment.ps1`).
- [x] بررسی .NET SDK (مطابق `global.json`)، Node.js، npm و SQL Server.
- [x] دیتابیس مستقل Development؛ دیتابیس غیرخالی و بدون علامت `Farano.DevDatabase` رد می‌شود و دست‌نخورده می‌ماند. محدودیت: با `-AdoptExistingDatabase` اپراتور می‌تواند دیتابیسی با پسوند مجاز را به‌عنوان Development علامت بزند و سرور با فعال‌بودن Migrationها روی آن اجرا می‌شود؛ نام و علامت ثابت نمی‌کنند آن دیتابیس داده مشتری ندارد، پس فقط برای دیتابیس Development واقعی استفاده شود (هشدار در پیام‌ها و راهنمای پارامتر آمده است).
- [x] `DevelopmentLicenseBypass__EnableTrade`، `Database__ApplyMigrations` و `Database__ApplyTradeMigrations` فقط برای فرایند سرور و فقط در Development؛ قفل Production و Licensing واقعی دست‌نخورده.
- [x] نصب/Build ClientApp، Build و اجرای Backend، چاپ آدرس و باز کردن مرورگر.
- [x] پیام خطای روشن (انگلیسی و فارسی) و Log قابل بررسی؛ اجرای مجدد امن.
- [x] تشخیص مشکل HTTPS بدون حذف گواهی یا تضعیف تنظیمات امنیتی.
- [ ] اثبات اجرا روی Windows (Windows PowerShell 5.1، `.bat`، Visual Studio 2026، Windows Authentication، `dotnet dev-certs https --trust`) — اجرا نشد؛ Not Verified.

## خلاصه تغییرات
- راه‌انداز با گارد محیط (کد ۱۳)، گارد نام/سرور دیتابیس (۱۴)، علامت‌گذاری دیتابیس توسعه با Extended Property `Farano.DevDatabase` و رد دیتابیس بیگانه (۱۵)؛ بدون `DROP`/`TRUNCATE`/Reset.
- تنظیمات Development فقط با متغیر محیطی فرایند سرور؛ هیچ فایل tracked، رمز یا Connection String نوشته نمی‌شود؛ Log رمز را می‌پوشاند.
- `npm ci` فقط وقتی `node_modules` نیست یا `package-lock.json` تغییر کرده است.
- گواهی HTTPS فقط تشخیص داده می‌شود؛ `--trust` فقط با تأیید کاربر و فقط روی Windows؛ `--clean` هرگز.
- بدون Migration جدید، بدون تغییر C#، بدون تغییر ClientApp و بدون تغییر در Licensing.

## فایل‌های مهم تغییرکرده
- `Start-TradeDevelopment.bat` — اجرای ساده؛ `powershell.exe` ترجیح دارد (SqlClient همیشه موجود است)، ExecutionPolicy Bypass فقط برای همان فرایند.
- `scripts/Start-TradeDevelopment.ps1` — جریان اصلی و کدهای خروج.
- `scripts/lib/TradeDevelopment.ps1` — توابع (فقط ASCII؛ سازگار با PowerShell 5.1 و 7).
- `scripts/lib/TradeDevelopment.messages.txt` — پیام‌های انگلیسی/فارسی (UTF-8، با Encoding صریح خوانده می‌شود).
- `scripts/tests/trade-development.tests.ps1` — تست‌ها.
- `.github/workflows/dotnet.yml` — فقط یک Step در Job `build-and-test` برای اجرای تست‌ها روی SQL Server واقعی CI (فایل CODEOWNERS دارد).
- `docs/DEVELOPMENT.md`، `docs/INDEX.md`، `docs/WORK_LOG.md` و همین handoff.

## تصمیم‌های فنی
تصمیم معماری جدیدی گرفته نشد (ADR جدید لازم نبود). تصمیم‌های اجرایی: مرز «دیتابیس توسعه» با پسوند نام + علامت Extended Property + محلی‌بودن سرور؛ ارسال تنظیمات با متغیر محیطی (که بر User Secrets و appsettings اولویت دارد) به‌جای نوشتن فایل؛ فایل پیام‌ها جدا از کد تا فایل‌های `.ps1` برای Windows PowerShell 5.1 ASCII بمانند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `pwsh scripts/tests/trade-development.tests.ps1` (بدون SQL Server) | موفق: ۵۸ موفق، ۰ ناموفق | تست‌های SQL Server «اجرا نشد» گزارش شد (۱) |
| همان تست با SQL Server 2022 واقعی (`scripts/dev/test-sqlserver.sh`) | موفق: ۷۱ موفق، ۰ ناموفق، ۰ اجرانشده | اجرای اول، اجرای مجدد با حفظ داده، دیتابیس Decoy، دیتابیس بیگانه، دیتابیس خالی |
| اجرای کامل واقعی ابزار روی Linux (SQL Server در Docker) | موفق | `npm ci`، `npm run build`، `dotnet build` (0 Error)، ۲۸ Migration هسته + ۶ Migration Trade روی `Farano_TradeDev`؛ سرور بالا آمد: `/account/login` ← ۲۰۰، `/api/v1/trade/capabilities` بدون ورود ← ۴۰۱، `/app/` ← ۲۰۰ |
| اجرای مجدد کامل روی همان دیتابیس | موفق | «database already exists… data is kept»، `npm ci` رد شد، «nothing was applied»، ۳ ردیف Sentinel سالم ماند |
| `dotnet restore/build Template.sln -c Release` | موفق (کد خروج ۰) | |
| `dotnet test Template.sln --no-build -c Release` (با SQL Server واقعی) | موفق: total 2884، succeeded 2874، failed 0، skipped 10 | ۱۰ Skip: فقط Windows CNG و `chmod` در root |
| `python3 scripts/check_static_assets.py` | موفق | |
| `python3 scripts/tests/check_workflow_script_modes.py` | موفق | |
| `git diff --check` | موفق | |
| CI گیت‌هاب برای PR | بعد از ایجاد PR ثبت می‌شود | |
| `ClientApp`: `npm test`، `npm run check:offline` | اجرا نشد | ClientApp تغییر نکرده؛ `npm run build` (شامل typecheck) در اجرای ابزار موفق بود |
| اجرا روی Windows (PowerShell 5.1، `.bat`، VS 2026، Windows Auth، `dev-certs --trust`) | اجرا نشد | محیط Windows در دسترس نبود؛ Not Verified |

## امنیت، داده و سازگاری
- خارج از Development اجرا نمی‌شود؛ علاوه بر آن اعتبارسنجی fail-closed برنامه (`DevelopmentLicenseBypassOptionsValidator`) دست‌نخورده است.
- فقط دیتابیس‌های `_Dev`/`_TradeDev`/`_Development`؛ دیتابیس بیگانه دست‌نخورده می‌ماند؛ تست با دیتابیس Decoy اثبات کرد داده تغییر نمی‌کند.
- رمز/Connection String در کنسول و Log پوشانده می‌شود (تست با مقدار آزمایشی). `-ConnectionString` در خط فرمان دیده می‌شود؛ متغیر `FARANO_DEV_CONNECTIONSTRING` توصیه شده است.
- هیچ فایل Migration جدیدی اضافه نشد. اجرای اول، Migrationهای موجود (28 Core و 6 Trade) را روی دیتابیس Development انتخاب‌شده اعمال می‌کند و اجرای مجدد چیزی اعمال نمی‌کند.

## ریسک‌ها و کارهای باقی‌مانده
- اجرا روی Windows تأیید نشده (به‌ویژه PowerShell 5.1، چاپ فارسی در کنسول قدیمی، `dotnet dev-certs https --trust`، LocalDB). پیش از ادعای آمادگی کامل برای توسعه‌دهندگان Windows باید یک بار روی Windows اجرا شود.
- ابزار کاربر، Company یا Tenant نمی‌سازد؛ ورود نیازمند حساب مدیر توسعهٔ خود توسعه‌دهنده با User Secrets است و دسترسی Trade به Company دارای Tenant وابسته است (D-140). این‌ها خارج از دامنهٔ ابزار است.
- بازبینی مستقل Subagent اجرا نشد؛ فقط بازبینی Diff توسط خود نویسنده انجام شد.
- Step جدید در `dotnet.yml` تا اجرای CI تأیید نشده است.

## شناسه‌های Git
- Branch: `claude/trade-dev-bootstrap-launcher`
- Base: `d5f78127059758347f1e303583ffd86d4c91df61` (main در شروع کار)
- Commit / Pull Request: در گزارش نهایی و توضیح PR ثبت می‌شود.
