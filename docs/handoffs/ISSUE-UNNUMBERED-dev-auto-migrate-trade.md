# تحویل وظیفه — ISSUE-UNNUMBERED-dev-auto-migrate-trade

- **Issue:** UNNUMBERED
- **Agent/مسئول:** Claude Code
- **تاریخ:** 2026-12-07
- **وضعیت:** انجام‌شده در شاخهٔ محلی؛ Push/PR منتظر تأیید

## هدف
در Development، با اجرای برنامه در Visual Studio، schema Trade هم خودکار ساخته/ارتقا شود (خطای `Invalid object name 'trade.Parties'`).

## تغییرات
- `Server/Infrastructure/Hosting/DevelopmentStartupUpgrade.cs` (جدید): تصمیم فعال‌بودن و ساخت آرگومان‌ها؛ فقط Development.
- `Server/Program.cs`: استفاده از آن؛ `--include-trade` فقط با `Database:ApplyTradeMigrations=true`.
- `appsettings.json` (`false`) و `appsettings.Development.json` (`true`).
- `docs/DECISIONS.md` (D-138)، `DATABASE.md`، `DEVELOPMENT.md`، `WORK_LOG.md`.
- `tests/Template.Tests/DevelopmentStartupUpgradeTests.cs`: ۶ حالت.

## بررسی و آزمون
| فرمان | نتیجه |
|---|---|
| `dotnet build Template.sln -c Release` | موفق، ۰ خطا |
| `DevelopmentStartupUpgradeTests` | ۶ اجرا، ۶ موفق |
| اجرای واقعی `--upgrade --include-trade` روی SQL Server | اجرا نشد |
| `dotnet test` کامل Solution | اجرا نشد |

## امنیت و داده
فقط Development؛ ارتقا بدون Backup (مثل D-136). محافظت‌های فرمان بدون تغییر. Migration/Schema جدیدی اضافه نشد.

## ریسک‌ها
- ساخت فایل Migration برای تغییر مدل همچنان دستی است؛ فقط اعمال خودکار است.
- ۵۰۰ مبهم هنگام نبود جدول Trade در غیر Development باقی است (PR جدا).
