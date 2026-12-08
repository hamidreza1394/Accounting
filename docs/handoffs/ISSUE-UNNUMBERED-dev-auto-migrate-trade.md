# تحویل وظیفه — ISSUE-UNNUMBERED-dev-auto-migrate-trade

- **Issue:** UNNUMBERED
- **Agent/مسئول:** Claude Code؛ اصلاحات بازبینی PR توسط مالک مخزن
- **تاریخ:** 2026-12-08
- **وضعیت:** پیاده‌سازی در PR؛ منتظر تأیید نهایی CI و Merge

## هدف و معیارهای پذیرش
- [x] در اجرای عادی برنامه فقط در Development و با فعال‌بودن `Database:ApplyMigrations=true`، مسیر ارتقای موجود اجرا شود.
- [x] فعال‌سازی اولیهٔ schema Trade فقط با `Database:ApplyTradeMigrations=true` و در کنار کلید اصلی Migration انجام شود.
- [x] Production و Staging با این تنظیمات هیچ Migration خودکاری اجرا نکنند.
- [x] پس از فعال‌شدن Trade، هر اجرای `--upgrade`، Migrationهای معوق Trade را نیز همراه Core اعمال کند.
- [x] تست‌های واحد مرز محیط و ترکیب کلیدها را پوشش دهند.

## خلاصه تغییرات
- استخراج تصمیم راه‌اندازی و ساخت آرگومان‌های ارتقا در `DevelopmentStartupUpgrade`.
- استفاده از همان `CustomerDatabaseCommand.RunAsync` و حفظ قفل و پیش‌شرط‌های موجود.
- افزودن تنظیمات پیش‌فرض و Development و ثبت تصمیم D-138.
- اصلاح بازبینی: ساخت `--include-trade` منوط به هر دو کلید؛ شفاف‌سازی تفاوت فعال‌سازی اولیه با ارتقای Trade فعال‌شده.

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Hosting/DevelopmentStartupUpgrade.cs` — سیاست فعال‌سازی اولیه و ساخت آرگومان‌ها.
- `Server/Program.cs` — فراخوانی مسیر ارتقای موجود فقط در Development.
- `Server/appsettings.json` و `Server/appsettings.Development.json` — مقدارهای پیش‌فرض و توسعه.
- `tests/Template.Tests/DevelopmentStartupUpgradeTests.cs` — آزمون ترکیب کلیدها و محیط.
- `docs/DECISIONS.md`، `docs/DATABASE.md`، `docs/DEVELOPMENT.md`، `docs/WORK_LOG.md` — تصمیم و راهنمای عملیاتی.
- این فایل — معیارهای پذیرش و شناسه‌های تحویل.

## تصمیم‌های فنی
- Migration تازه‌ای تولید نمی‌شود؛ فایل‌های Migration همچنان با EF Core و به‌صورت دستی ساخته و بازبینی می‌شوند.
- `ApplyTradeMigrations` فقط فعال‌سازی اولیه را کنترل می‌کند؛ فرمان `--upgrade` به‌صورت ذاتی Trade فعال‌شده را نیز ارتقا می‌دهد.
- Production/Staging از مسیر خودکار Development استفاده نمی‌کنند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet build tests/Template.Tests -c Release` | موفق | طبق گزارش اجرای PR؛ ۰ خطا |
| `DevelopmentStartupUpgradeTests` | موفق | ۶ حالت؛ ۶ موفق |
| `.NET CI` | موفق | GitHub Actions برای commit اولیهٔ PR |
| `Semgrep (free static analysis)` | موفق | GitHub Actions برای commit اولیهٔ PR |
| اجرای کامل `Template.Tests` و `Template.sln` | اجرا نشده | طبق گزارش PR |
| اجرای واقعی `--upgrade --include-trade` روی SQL Server | اجرا نشده | نیازمند اعتبارسنجی محلی/محیط SQL Server |

## امنیت، داده و سازگاری
- مسیر خودکار فقط در Development و با کلید صریح Migration فعال است.
- قفل دیتابیس، تشخیص دیتابیس بیگانه/جلوتر و توقف روی جدول‌های Trade بدون History در فرمان موجود حفظ می‌شود.
- اجرای خودکار با `--backup-confirmed` است؛ فقط برای دیتابیس Development مناسب است و نباید روی دیتابیس دارای دادهٔ مشتری فعال شود.
- هیچ رمز، Connection String یا دادهٔ مشتری به تغییرات افزوده نشده است.

## ریسک‌ها و کارهای باقی‌مانده
- اجرای واقعی روی SQL Server و تست کامل Solution در این PR انجام نشده است.
- ساخت Migration برای تغییر مدل همچنان خارج از محدودهٔ این PR است.

## شناسه‌های Git
- **Branch:** `arena/dev-auto-migrate-trade`
- **Commit پایهٔ پیاده‌سازی:** `670b97bba754b1e0952208fe2cff5f4957ee2984` (اصلاحات بازبینی روی همین شاخه ثبت می‌شوند).
- **Pull Request:** [#921](https://github.com/hamidreza1394/Accounting/pull/921)