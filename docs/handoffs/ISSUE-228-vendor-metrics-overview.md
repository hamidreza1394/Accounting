# تحویل وظیفه — ISSUE-228-vendor-metrics-overview

- **Issue:** [#228](https://github.com/hamidreza1394/Accounting/issues/228)
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-02
- **وضعیت:** Implemented؛ CI روی commit اصلاحی در انتظار

## هدف و معیارهای پذیرش
- [x] ارائهٔ endpoint فقط‌خواندنی برای شمارنده‌های عملیاتی Vendor از Vendor DB واقعی، بدون دادهٔ نمونه یا PII.
- [x] الزام مجوز `vendor.customers.read` و رد caller ناشناس.
- [x] عدم ذخیره پاسخ overview در browser/proxy cache.
- [x] تجمیع statusهای License، Provisioning، Amendment، Customer و Installation در queryهای گروه‌بندی‌شدهٔ SQL؛ بدون بارگذاری entityهای کامل.
- [x] تست HTTP ناشناس و تست SQL Server با دادهٔ seed واقعی و بررسی تمام شمارنده‌ها.
- [x] مستندسازی endpoint و آزمون‌ها در handoff، WORK_LOG، INDEX و TESTING.
- [ ] تأیید نهایی Check Runهای commit اصلاحی پس از پایان CI.

## خلاصه تغییرات
- `GET /api/vendor/metrics/overview` از داده‌های ذخیره‌شدهٔ Vendor DB شمارنده‌های مشتری، نصب، لایسنس، Provisioning، Amendment، پرداخت، Approval و زمان آخرین رخداد Audit را محاسبه می‌کند.
- مجوز endpoint با `VendorPermissionCatalog.CustomersRead` یکسان با مرز diagnostics موجود است؛ MFA/فعال‌بودن حساب از policy handler موجود اعمال می‌شود.
- `Cache-Control: no-store` در ابتدای handler تنظیم می‌شود تا قبل از هر query، پاسخ‌های موفق و خطاهای داخل handler cache نشوند.
- شمارنده‌های status-driven با یک query گروه‌بندی‌شده برای هر جدول محاسبه می‌شوند؛ bucket انقضای License نیز داخل SQL تعیین می‌شود. هیچ index یا Migration جدیدی اضافه نشد؛ برای شمارنده‌های کلی، یک grouped scan به‌جای چند scan تکراری انجام می‌شود و افزودن index بدون query-plan/load evidence توجیه ندارد.
- رمز test operator در زمان اجرا به‌صورت تصادفی ساخته می‌شود؛ هیچ credential ثابت/قابل استفاده مجدد در تست ثبت نشده است.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Authorization/VendorMetricsEndpoints.cs` — no-store و grouped aggregates.
- `tests/Vendor.Host.Tests/VendorMetricsEndpointTests.cs` — regression برای Cache-Control و password تصادفی test fixture.
- `docs/TESTING.md` — قرارداد اجرای HTTP/SQL tests و گیت SQL Server.
- `docs/INDEX.md` — فهرست handoff.
- `docs/WORK_LOG.md` — ثبت این مرحله.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ از `vendor.customers.read` و Vendor DB مستقل موجود استفاده شد.
- هیچ entitlement شرکت‌محوری به Installation تبدیل نشد و Gate صدور v5 دست‌نخورده/بسته باقی ماند.
- هیچ Customer consumer، `Server/**`، Customer schema/migration یا signer provider تغییر نکرد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet build Vendor.sln -c Release` | اجرا نشده | در این اجرا ابزار محلی build اجرا نشد؛ منتظر CI روی commit اصلاحی هستیم. |
| `dotnet test Vendor.sln -c Release` | اجرا نشده | تست SQL Server به‌صورت gated در Vendor CI اجرا می‌شود. |
| `MetricsOverview_ComputesAggregateCountersFromRealRows_OnSqlServer` | در انتظار CI | تست از دیتابیس موقت، Migrationهای Vendor و ردیف‌های واقعی استفاده می‌کند. |
| تست anonymous و `Cache-Control: no-store` | در انتظار CI | no-store در مسیر موفق assertion می‌شود. |
| `git diff --check` | اجرا نشده | تغییر از طریق GitHub tree/commit API ساخته می‌شود؛ پس از CI و بازبینی diff گزارش می‌شود. |

## امنیت، داده و سازگاری
- پاسخ فقط aggregate count و timestamp دارد؛ هیچ شناسه مشتری، payload، hash یا secret برگردانده نمی‌شود.
- `Cache-Control: no-store` از ذخیرهٔ پاسخ جلوگیری می‌کند.
- تمام queryها فقط به VendorDbContext متصل‌اند؛ هیچ SQL/اتصال Customer استفاده نمی‌شود.
- هیچ private key، password ثابت، connection string یا secret در کد/مستندات اضافه نشده است.

## ریسک‌ها و کارهای باقی‌مانده
- UI wiring عمداً به PR فرم/ویزارد #853 وابسته است و در این PR انجام نشده است.
- CI باید ترجمه GroupBy/ExpiryBucket توسط EF Core SQL Server و assertion no-store را روی commit نهایی تأیید کند.
- CompanyReference، purchased company entitlements و Gate صدور v5 همچنان طبق #392/#235 fail-closed باقی‌اند.
- این endpoint به‌تنهایی Production readiness یا provisioning end-to-end را ثابت نمی‌کند.

## شناسه‌های Git
- **Branch:** `feat/vendor-metrics-overview`
- **Commit:** پس از ثبت commit درج می‌شود.
- **Pull Request:** [#867](https://github.com/hamidreza1394/Accounting/pull/867)