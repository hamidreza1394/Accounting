# تحویل وظیفه — ISSUE-UNNUMBERED-test-skip-gate

- **Issue:** UNNUMBERED
- **Agent/مسئول:** Claude (Lead)
- **تاریخ:** 2026-12-20
- **وضعیت:** انجام‌شده (منتظر CI و بازبینی مالک)

## هدف و معیارهای پذیرش
- [x] نام پرچم REQUIRE در تست‌ها با نام ست‌شده در CI یکی شود.
- [x] هر Skip جدید در Job تست Template.sln CI را شکست بدهد (سقف از اجرای واقعی).
- [x] Gate تست رفتاری داشته باشد و روی خروجی واقعی `dotnet test` راستی‌آزمایی شود.
- [x] هیچ چک امنیتی، تست یا Analyzer حذف یا تضعیف نشود.

## خلاصه تغییرات
- `FARANOU_REQUIRE_VENDOR_SQLSERVER` → `FARANO_REQUIRE_VENDOR_SQLSERVER` در هفت فایل تست Vendor و یک سند.
- اسکریپت `.github/scripts/check-test-skips.sh` و تست `scripts/tests/check-test-skips.test.sh`.
- گام «Gate on skipped tests» با سقف ۱۶ در `dotnet.yml` و سقف ۲۷ برای Vendor CI (`FARANO_VENDOR_MAX_SKIPPED_TESTS`)؛ هر دو از اجرای واقعی CI همین PR.
- بند «سیاست Skip» در `qa-engineer` و `code-reviewer`؛ بخش جدید در `docs/TESTING.md`.

## فایل‌های مهم تغییرکرده
- `.github/scripts/check-test-skips.sh` — Gate
- `.github/workflows/dotnet.yml` — اتصال Gate و تست و Lint آن
- `.github/scripts/run-vendor-ci-database-checks.sh` — گزارش Skip برای Vendor
- `tests/Vendor.Host.Tests/*` (۷ فایل) — اصلاح نام پرچم

## تصمیم‌های فنی
- سقف ۱۶ (Template.sln) و ۲۷ (Vendor) از Jobهای واقعی CI خوانده شد، نه حدس؛ هر دو اجباری‌اند. Gate فقط مجموع را می‌سنجد (جایگزینی یک Skip با Skip دیگر دیده نمی‌شود) و فقط برای Jobهای Linux است؛ Jobهای Windows و e2e گیت ندارند.
- تست مستقیم برای `VendorSqlServerRequirement` نوشته نشد، چون تغییر متغیر محیطی در تست‌های موازی می‌تواند تست‌های دیگر را ناپایدار کند؛ منطق یک `||` ساده است.
- تصمیم معماری جدیدی گرفته نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `bash scripts/tests/check-test-skips.test.sh` | موفق | کد خروج ۰؛ دو جهش (`>=` و حذف جمع) تست را شکست دادند |
| `dotnet test tests/Licensing.Contracts.Tests` + Gate روی لاگ آن | موفق | ۴۶۶ تست، ۰ Skip؛ Gate با سقف ۰ موفق و بدون سقف گزارش‌دهنده |
| `dotnet build tests/Vendor.Host.Tests` | موفق | ۰ خطا (هشدارهای قبلی بدون تغییر) |
| `shellcheck -S style` روی اسکریپت‌های جدید و helper Vendor | موفق | |
| `bash .github/scripts/verify-vendor-ci-secret-hygiene.sh` | موفق | |
| `git diff --check` | موفق | |
| `dotnet test Template.sln` کامل با SQL Server | اجرا نشد | Docker/SQL Server در این محیط نیست؛ عدد ۱۶ از CI واقعی گرفته شد |
| `dotnet test Vendor.sln` | اجرا نشد | نیاز به SQL Server و SoftHSM؛ CI نتیجه را تأیید می‌کند |
| CI روی commit قبلی این PR (6811a20) | موفق | `build-and-test`: Gate با ۱۶ موفق؛ `build-test-package`: ۲۷ Skip گزارش شد |

## امنیت، داده و سازگاری
- هیچ تغییری در کد محصول، Schema، Migration یا احراز هویت نیست. فقط CI، اسکریپت و تست‌ها. Gate سخت‌گیرتر می‌کند، نه شل‌تر.

## ریسک‌ها و کارهای باقی‌مانده
- اگر شمار Skip روی Linux CI بین اجراها متغیر باشد (مثلاً swtpm نصب نشود)، Gate قرمز می‌شود؛ این رفتار عمدی است.
- سقف Vendor (۲۷) از اجرای CI همین PR اندازه‌گیری شد؛ تفکیک تک‌تک Skipها انجام نشده است.
- گارد REQUIRE برای حدود ۲۷ فایل Skip‌دار بدون ارجاع مستقیم هنوز بررسی نشده است.

## شناسه‌های Git
- Branch: ci/test-skip-guard-and-require-flags
- Commit: (در PR)
- Pull Request: (در PR)
