# تحویل وظیفه — ISSUE-UNNUMBERED-license-v3-customer-enforcement-inventory

- **Issue:** UNNUMBERED (مرحلهٔ ۳ ترتیب Rollout در D-137)
- **Agent/مسئول:** Claude (Lead)
- **تاریخ:** 2026-12-07
- **وضعیت:** پیاده‌سازی‌شده برای محدودهٔ این PR (موجودی/قفل معماری Endpointها و اصلاح ورود/خروج در حالت Restricted Dedicated). v3 در Runtime فعال نیست. `Verified` فقط پس از CI سبز.

## هدف و محدوده
- تست معماری: هر Endpoint سطح `/api/v1` که شناسهٔ Company در مسیر دارد یا پشت Gate زیرسیستم است (Trade) یا در یکی از دسته‌های صریح ثبت شده است؛ Endpoint جدید دارای `{companyId` بدون Gate و بدون دسته‌بندی، تست را می‌شکند. محدودیت: مسیرهایی که Company را از Context سمت سرور می‌گیرند (بدون `{companyId`) شناسایی نمی‌شوند و تست فقط حضور Marker را می‌سنجد، نه اجرای Gate؛ قفل موجودی است، نه اثبات Enforcement.
- دسته‌ها: مدیریت Company (RBAC/عضویت/کاتالوگ ماژول، `overview`، `users`) که عمداً Gate نمی‌شود تا مدیر بتواند دسترسی را اصلاح کند؛ و HR/ساختار سازمانی (`/org/**`) که **در انتظار تصمیم مالک** است (نگاشت به زیرسیستم تعیین نشده) و فعلاً بدون Gate باقی می‌ماند (ثبت‌شده، نه تصمیم‌گرفته‌شده).
- `LicenseRuntimeGateMiddleware`: `POST /api/v1/session/logout` در همهٔ حالت‌ها مجاز؛ `POST /account/login` فقط در Restricted + Dedicated مجاز (D-026: ورود حفظ می‌شود). Cloud Restricted و Unlicensed/Invalid بدون تغییر رد می‌شوند. بدون حذف داده.
- خارج از محدوده: Wiring `RequireCompanyModule`/Guard (مصرف‌کنندهٔ تولیدی ندارد؛ منتظر قرارداد/آمادگی)، منبع DeploymentMode از قرارداد امضاشده، Export/Recovery در Cloud (D-098)، تعریف «Enforcement active»، OD-33/34/35، GAP-S1، D-133. همه fail-closed/در انتظار مالک.

## فایل‌ها
- `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs`
- `tests/Template.Tests/Architecture/CompanyScopedEndpointGateInventoryTests.cs` (۴ تست)
- `tests/Template.Tests/Licensing/LicenseRuntimeGateTests.cs` (۲ تست افزوده)

## آزمون (نتایج واقعی)
| فرمان | نتیجه |
|---|---|
| `dotnet test tests/Template.Tests` روی SQL Server آزمایشی (اجرای کامل، پیش از اصلاحات جزئی بازبینی) | اجرا 2308، موفق 2298، ناموفق 0، **اجرانشده 10** (محیطی: Windows CNG و مجوز root) |
| `LicenseRuntimeGateTests` پس از اصلاحات بازبینی | 11 از 11 موفق |
| `CompanyScopedEndpointGateInventoryTests` | 4 از 4 موفق |
| `check_static_assets.py` / `git diff --check` | موفق / تمیز |
| `Licensing.Contracts.Tests`, `Vendor.Host.Tests` | اجرا نشد (بدون تغییر در آن‌ها) |

## بازبینی
`security-reviewer`: بدون Critical/High. Medium: محدودیت تست موجودی (در مستند و کامنت ثبت شد). Low: تقویت تست‌ها انجام شد (مسیرهای `/account/login/x`، متدهای PUT/DELETE، 503 برای Unlicensed، Invalid). پذیرفته‌نشده: تطبیق دقیق مسیر خروج (مسیر زیرمجموعه وجود ندارد؛ یادداشت). Export/Backup در Restricted Dedicated همچنان در انتظار تصمیم مالک.
