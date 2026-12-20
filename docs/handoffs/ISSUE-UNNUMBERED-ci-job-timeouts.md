# تحویل وظیفه — ISSUE-UNNUMBERED-ci-job-timeouts

- **Issue:** UNNUMBERED
- **Agent/مسئول:** Claude (Lead)
- **تاریخ:** 2026-12-20
- **وضعیت:** انجام‌شده (منتظر CI و بازبینی مالک)

## هدف و معیارهای پذیرش
- [x] هر Job بدون `timeout-minutes` سقف زمان بر پایهٔ زمان واقعی بگیرد.
- [x] ساخت تکراری در گام تست Vendor حذف شود.
- [x] هیچ چک، تست یا گارد حذف یا تضعیف نشود.

## خلاصه تغییرات
- `timeout-minutes` برای ۸ Job در `dotnet.yml`، Job `semgrep` در `semgrep.yml` و Job `build-test-package` در `vendor-ci.yml`.
- `dotnet test Vendor.sln --no-build` در `run-vendor-ci-database-checks.sh`.

## زمان‌های واقعی (main@e15e723، run 50592213638 برای dotnet.yml؛ Vendor CI run 50528292308)
| Job | زمان واقعی | سقف جدید |
|---|---|---|
| secret-scan / changes | 13 ثانیه / 6 ثانیه | 10 دقیقه |
| client | 111 ثانیه | 20 دقیقه |
| build-and-test | 703 ثانیه | 45 دقیقه |
| publish-scripts | 45 ثانیه | 20 دقیقه |
| publish-windows | 612 ثانیه | 40 دقیقه |
| publish | 209 ثانیه | 25 دقیقه |
| e2e | 557 ثانیه | 40 دقیقه |
| Vendor build-test-package | 740 ثانیه | 45 دقیقه |
| semgrep | 57 تا 74 ثانیه (8 اجرای اخیر) | 30 دقیقه (اسکن و آپلود SARIF با حاشیهٔ زیاد) |

## نکات اندازه‌گیری برای تصمیم‌های بعدی
- در `build-and-test`: Restore فقط 7 ثانیه، Build 72 ثانیه، **Test 477 ثانیه** (مسیر بحرانی). به همین دلیل کش NuGet صرفه ندارد و پیشنهاد قبلی آن کنار گذاشته شد.
- در Vendor CI: «Test Vendor solution» 518 ثانیه، Build 67 ثانیه.
- مسیر واقعی بهبود سرعت: تقسیم اجرای تست‌های SQL Server بین چند Job؛ این کار نیاز به تأیید استقلال تست‌ها دارد و در این PR انجام نشد.

## تصمیم‌های فنی
- Job سخت‌افزاری `tpm-device-adapter` (self-hosted) بدون زمان اندازه‌گیری‌شده سقف نگرفت.
- تصمیم معماری جدیدی گرفته نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| بارگذاری YAML سه Workflow و خواندن `timeout-minutes` | موفق | مقادیر طبق جدول |
| `bash .github/scripts/verify-vendor-ci-secret-hygiene.sh` | موفق | |
| `bash -n` و `shellcheck -S style` روی helper | موفق | |
| `git diff --check` | موفق | |
| اجرای Vendor CI با `--no-build` | اجرا نشد | محیط SQL Server/SoftHSM ندارد؛ CI همین PR تأییدکننده است |

## امنیت، داده و سازگاری
- فقط CI؛ کد محصول و Schema دست نخورد. سقف زمان فقط Jobهای معلق را قطع می‌کند.

## ریسک‌ها و کارهای باقی‌مانده
- اگر Runner به‌طور غیرعادی کند شود، سقف‌ها با حاشیهٔ حدود ۳ تا ۴ برابر ممکن است Job سالم را قطع کنند؛ در آن صورت سقف باید بالا برود.
- تقسیم تست‌ها بین Jobهای موازی (بزرگ‌ترین بهبود سرعت) هنوز انجام نشده.

## شناسه‌های Git
- Branch: ci/job-timeouts-and-vendor-no-build
