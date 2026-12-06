# تشخیص هشدار «دیتابیس آماده نیست» پس از ساخت مجدد VendorDb (UNNUMBERED)

## خلاصه
گزارش مالک: پس از حذف و ساخت مجدد `VendorDb` با فرم Development، ورود مدیر پیام `schema_review_required` می‌دهد.

## مسیر ردیابی‌شده
`Vendor.Web/App.tsx` (`classifyApiFailure`) ← پاسخ 503 از `UseVendorSchemaGuard` ← `VendorSchemaService.GetStatusAsync` ← `VendorMigrationInspector.ReadStatusAsync` ← `dbo.__EFMigrationsHistory` با `ConnectionStrings:VendorDb`.
`/api/bootstrap/status` از جدول مدیران خوانده می‌شود. `VendorInstallation` موجودیت تجاری است و در آمادگی نقشی ندارد؛ Challenge و Bootstrap token راه‌اندازی فقط در حافظه‌اند. حالت ذخیره‌شدهٔ بیرون از دیتابیس که این وضعیت را بسازد پیدا نشد؛ تنظیم اتصال (پیکربندی صریح یا Windows Credential Manager) تعیین می‌کند کدام دیتابیس خوانده شود.

## شواهد (SQL Server 2022 دورریختنی)
- ساخت کامل، حذف و ساخت مجدد: `UpToDate`، ۲۱ اعمال‌شده، ۰ در انتظار (با حساب Runtime).
- تاریخچه تا `20261120135809_VendorLicenseAmendmentRequests`: `ReviewRequired`، ۱۵ اعمال‌شده، ۶ در انتظار؛ مسدودکننده `20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement`؛ ورود همان 503 و `requiresBootstrap=true`.
- علت روی دستگاه مالک **تأیید نشده**: دیتابیس مالک در دسترس این Session نبود. استنتاج: دیتابیسی که برنامهٔ او می‌خواند تاریخچهٔ ناقص یا قدیمی دارد.

## Migration مسدودکننده (اجرا نشده روی هیچ دیتابیس واقعی)
حذف موقت ایندکس `IX_VendorLicenseAmendmentRequests_OrderLineId` و قید `CK_VendorLicenseAmendmentRequests_Status`، افزودن ستون‌های دریافت/تأیید تحویل، SQL خام برای پرکردن `IssuedSequence` ردیف‌های قدیمی `Issued`، سپس ساخت دوبارهٔ ایندکس یکتای فیلتردار و قید. دلیل بازبینی: SQL خام که داده را تغییر می‌دهد.

## تغییرات
- `VendorSchemaEndpoints.cs`: راهنمای `database-status` در پیام `schema_review_required`؛ نام Migrationهای در انتظار و مسدودکننده در لاگ شروع. Gate، طبقه‌بندی ریسک و Cache تغییر نکرد.
- تست‌ها: دو تست واحد (ابتدا شکست‌خورده)، دو تست SQL Server (حذف/ساخت مجدد و تاریخچهٔ قدیمی)، یک تست رابط ورود.
- `Vendor/README.md`: عیب‌یابی.

## امنیت
نام Migration فقط در لاگ سرور است، نه پاسخ ناشناس. نام سرور/دیتابیس و Connection String لاگ نمی‌شود. Migration جدید، تغییر Schema و تغییر مجوز وجود ندارد.

## کارهای باقی‌مانده
- مالک خروجی `database-status` را بررسی کند. اجرای Windows (Credential Manager و فرم) در این محیط انجام نشد.
- Cache وضعیت پس از راه‌اندازی در همان فرآیند حداکثر ۱۵ ثانیه کهنه می‌ماند؛ علت این گزارش اثبات نشد و تغییر نکرد.

نتایج آزمون: بند مربوط در `docs/WORK_LOG.md` و PR. Branch: `claude/vendor-readiness-diagnostics`.

## افزوده پس از بازبینی PR #897
- مسیر دستی آزموده‌شده: `dotnet ef database update` روی دیتابیس دورریختنی بدون ردیف داده با تاریخچهٔ ۱۵تایی ← `UpToDate` (۲۱/۲۱). رفتار backfill روی ردیف‌های قدیمی `Issued` در این اجرا سنجیده نشد.
- نقص باز: اسکریپت `dotnet ef migrations script` از همین نقطه با `sqlcmd` خطای 207 (`IssuedSequence`) داد و تراکنش برگشت؛ SQL خام در همان batch افزودن ستون است. Migration منتشرشده بازنویسی نشد؛ تصمیم اصلاح با مالک.
