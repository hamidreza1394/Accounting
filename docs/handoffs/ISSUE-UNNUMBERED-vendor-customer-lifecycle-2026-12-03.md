# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-customer-lifecycle-2026-12-03

- **Issue:** `UNNUMBERED` (مأموریت تکمیل Vendor و اتصال واقعی به Customer؛ Issues مرتبط #228، #384، #389، #391، #394، #396، #401)
- **Agent/مسئول:** Arena Agent
- **تاریخ:** 2026-12-03
- **وضعیت:** ناقص — دو اسلایس تحویل‌شده و در CI بررسی‌شده؛ چند اسلایس باقی‌مانده و یک قلم `NotImplemented` (سقف نشست هم‌زمان)

## هدف و معیارهای پذیرش
- [x] قرارداد نسخه‌دار و امضاشدهٔ مشترک برای فرمان عملیاتی قفل/بازگشایی، رسید فرمان و گزارش مصرف (Online/Offline، Cloud/Dedicated)
- [x] وضعیت‌های مستقل تحویل پیام (صدور ≠ تحویل ≠ Import ≠ Apply ≠ ACK)
- [x] اعمال واقعی و سمت‌سرور `MaxUsers` در Customer با block-new و fail-closed
- [x] ثبت مدل فنی `MaxConcurrentSessions` بدون تبدیل به `MaxUsers`
- [ ] صدور فرمان در Vendor، مصرف اتمیک در Customer، تولید/دریافت ACK، تولید/دریافت Usage Report
- [ ] UI داشبورد Vendor برای چرخهٔ عمر پیام و گزارش مصرف
- [ ] اعمال واقعی `MaxConcurrentSessions`
- [ ] رویداد تغییر اثرانگشت سخت‌افزار با فعال‌سازی مجدد تأییدشدهٔ مالک

## خلاصه تغییرات
- **اسلایس A — قراردادها:** سه پیام نسخه‌دار، canonical JSON و اعتبارسنج‌های امضا در `Licensing.Contracts`؛ وضعیت‌های تحویل و نگاشت وضعیت نصب؛ ۲۲ تست واحد.
- **اسلایس E — Seat:** سرویس مرکزی `CompanySeatEnforcementService` با شمارش اتمیک (SQL Server: تراکنش `SERIALIZABLE` + `sp_getapplock` تراکنشی)، block-new، fail-closed و کدهای خطای پایدار؛ اتصال به ایجاد کاربر شرکتی و تأیید درخواست عضویت؛ فعال‌سازی opt-in؛ ۱۵ تست واحد/endpoint.
- **مستندات:** D-131، D-132، D-133؛ به‌روزرسانی ماتریس قابلیت‌ها، Inventory اعمال entitlement، `LICENSING*`، `PROJECT_STATUS`، `SECURITY`، `TESTING`، `INDEX`، `WORK_LOG`.
- **رفع خطاهای CI:** خطای overload در helper تست canonical (CS1503) و فراخوانی extension بدون namespace در دو endpoint (CS1061).
- **رفع یافته‌های بازبینی (`021ac68`):** محدودکردن طول امضا به ۸۸ کاراکتر پیش از decode، بررسی Curve علاوه بر اندازهٔ کلید، لنگر `\z` در الگوها، مقایسهٔ اختلاف زمانی بدون سرریز، پذیرش شناسهٔ لایسنس غیر GUID، رد گذار از وضعیت‌های تعریف‌نشده، فهرست مجاز کدهای رد در ACK، رد IP/MAC در فیلدهای محیط، مدیریت Deadlock/Lock Timeout با پاسخ ۴۰۹، و معتبرکردن fixture تست Seat با `StructuralValidation`.

## فایل‌های مهم تغییرکرده
- `Licensing.Contracts/SignedMessageValidation.cs` — پاکت امضاشدهٔ مشترک و اعتبارسنجی بایت‌های دقیق
- `Licensing.Contracts/VendorOperationalCommand.cs` — فرمان قفل/بازگشایی + اعتبارسنج
- `Licensing.Contracts/VendorCommandAcknowledgement.cs` — رسید فرمان + اعتبارسنج
- `Licensing.Contracts/CustomerUsageReport.cs` — گزارش مصرف/محیط + اعتبارسنج
- `Licensing.Contracts/VendorMessageDeliveryState.cs` — وضعیت‌های تحویل و گذارهای مجاز
- `Server/Infrastructure/Licensing/CompanySeatEnforcementService.cs` — سرویس مرکزی ظرفیت کاربر
- `Server/Api/CompanyUserProvisioningEndpoints.cs` — رزرو Seat پیش از ایجاد کاربر/عضویت
- `Server/Api/CompanyMembershipRequestEndpoints.cs` — رزرو Seat در تأیید درخواست عضویت (درون تراکنش موجود)
- `Server/Program.cs` — ثبت تنظیمات و سرویس Seat
- `tests/Licensing.Contracts.Tests/VendorOperationalMessageTests.cs` — ۲۲ تست قرارداد
- `tests/Template.Tests/CompanySeatEnforcementTests.cs` — ۱۵ تست Seat
- `docs/DECISIONS.md` — D-131..D-133

## تصمیم‌های فنی
- منبع سقف Seat فقط payload اعتبارسنجی‌شدهٔ لایسنس جاری + نگاشت امضاشدهٔ `CompanySetupRecord` است؛ ورودی کلاینت هیچ نقشی ندارد.
- کاهش سقف هیچ عضویت موجودی را غیرفعال نمی‌کند (D-059 §5)؛ حساب‌های سیستمی شمرده نمی‌شوند.
- Providerهای غیر SQL Server فقط آزمونی‌اند و تضمین Production محسوب نمی‌شوند.
- `MaxConcurrentSessions` در payload v2 اضافه نشد (مشتری قدیمی عضو ناشناخته را رد می‌کند)؛ فیلد افزایشی در v3 در سطح Installation در D-133 ثبت شد و پیاده‌سازی نشده است.
- Online و Offline فقط کانال انتقال‌اند؛ اعتبارسنجی، اعمال، ترتیب و Audit مشترک است.

## بررسی و آزمون

| فرمان/آزمون | نتیجهٔ واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet build` / `dotnet test` محلی | اجرا نشده | SDK .NET در محیط موجود نیست و میزبان‌های نصب/ NuGet در دسترس نیستند |
| بررسی نحوی C# با `tree-sitter` | موفق | ۰ گرهٔ ERROR در همهٔ فایل‌های C# تغییریافته |
| `git diff --check` | موفق | بدون خطای whitespace |
| GitHub Actions — `.NET CI` (`build-and-test`) روی `482420f` | ناموفق | خطای کامپایل CS1503 در helper تست قرارداد |
| GitHub Actions — `.NET CI` روی `80b4055` | ناموفق | خطای کامپایل CS1061 در دو endpoint (extension بدون namespace) |
| GitHub Actions — `.NET CI` روی `21820a6` | موفق | همهٔ jobها (secret-scan، client، build-and-test، publish-scripts، e2e، publish، publish-windows) |
| GitHub Actions — `.NET CI` روی `021ac68` و `2f5a9d5` | موفق | بدون خطا و بدون هشدار تحلیل‌گر در فایل‌های تغییریافته |
| GitHub Actions — `Vendor CI` روی `021ac68` و `2f5a9d5` | موفق | هر چهار job |
| GitHub Actions — `Semgrep` و CodeQL روی `2f5a9d5` | موفق | — |
| بازبینی CodeRabbit و Greptile | انجام شد | همهٔ یافته‌های معتبر در `021ac68` رفع شد و همهٔ Threadهای باز پاسخ داده و Resolve شدند |

## امنیت، داده و سازگاری
- هیچ Schema، Migration، کلید یا دادهٔ مشتری تغییر نکرد.
- `CustomerConsumerReady = false`، گیت Runtime، الزام HSM برای ابطال آفلاین و کلیدهای عملیاتی دست‌نخورده‌اند.
- Seat enforcement پیش‌فرض خاموش است؛ فعال‌سازی نیازمند لایسنس معتبر دارای entitlement شرکتی و نگاشت `CompanySetupRecord` است.
- فرمان قفل/بازگشایی نه لایسنس فعال‌سازی است و نه اسنپ‌شات ابطال آفلاین؛ هیچ‌کدام جایگزین دیگری نمی‌شوند.

## ریسک‌ها و کارهای باقی‌مانده
- تا پیاده‌سازی صدور/مصرف، قراردادهای پیام فقط کتابخانه‌اند و اثر عملیاتی ندارند.
- فعال‌سازی Seat برای شرکت‌های فاقد نگاشت امضاشده درخواست‌های جدید عضویت را رد می‌کند (fail-closed)؛ پیش از فعال‌سازی باید موجودیت نگاشت‌ها بررسی شود.
- Cloud چندنمونه‌ای و رفتار Offline برای `MaxConcurrentSessions` تصمیم مالک می‌خواهد (D-133).
- تست هم‌زمانی واقعی روی SQL Server برای مسیر `sp_getapplock` در این محیط اجرا نشد.

## شناسه‌های Git
- Branch: `arena/3f1e369b-accounting`
- Commit: `482420f` (قراردادها)، `e95f5d0` (Seat)، `80b4055` (رفع CS1503)، `764e467` (رفع CS1061)، `21820a6` (مستندات)، `021ac68` (رفع یافته‌های بازبینی)، `2f5a9d5` (ادغام `main` پس از PR #878)
- Pull Request: #877 — https://github.com/hamidreza1394/Accounting/pull/877
