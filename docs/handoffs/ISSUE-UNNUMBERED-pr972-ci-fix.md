# تحویل وظیفه — ISSUE-UNNUMBERED-pr972-ci-fix

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-14
- **وضعیت:** اصلاح انجام شد؛ تأیید CI لازم است.

## خلاصه تغییرات
- تست `BootstrapAdminConnectionResolutionPrecedenceIsDocumentedInProgram` شکست می‌خورد، چون Phase 5 راهنمای عملی «Connection تنظیم نشده» را حذف کرده بود.
- همان خط راهنما (بدون راز) در `Vendor/Vendor.Host/Program.cs` کنار خروجی کاتالوگ برگشت. تست تغییر نکرد.
- `WORK_LOG` عمداً تغییر نکرد تا با #979 conflict نسازد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی |
|---|---|
| `VendorLocalStartupConfigurationTests` محلی | موفق |
| کل `Vendor.Host.Tests` محلی | ۱۷ ناموفق محیطی؛ `main` دست‌نخورده هم ۱۷ ناموفق دارد |
| SQL Server، Windows، E2E | اجرا نشده (محلی) |

## شناسه‌های Git
- Branch: `arena/phase5-installer-error-handling`
- Pull Request: #972
