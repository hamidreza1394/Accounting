# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-migration-connection-development

- **Issue:** UNNUMBERED
- **Agent/مسئول:** Claude Code (Sonnet 5.5)
- **تاریخ:** 2026-12-11
- **وضعیت:** انجام‌شده (PR مستقل؛ ادغام با Maintainer)

## هدف و معیارهای پذیرش
- [x] تعیین علت خطای «حساب اتصال برنامه مجوز تغییر ساختار پایگاه داده ندارد» هنگام ورود به مرکز کنترل Vendor
- [x] بدون افزایش اختیار Runtime، بدون رمز در فایل، بدون حذف/Reset دیتابیس، بدون بازنویسی Migration
- [x] تست واقعی اتصال و Migration روی SQL Server

## علت ریشه‌ای
1. **پیکربندی:** فرم Development و Visual Studio فقط `ConnectionStrings:VendorDb` (Runtime کم‌اختیار) را فراهم می‌کنند. `ConnectionStrings:VendorMigrationDb` هرگز تعریف نمی‌شود، پس هنگام رسیدن Migration جدید، `Auto` با حساب Runtime تلاش به DDL می‌کند و `ddl_permission_denied` می‌دهد؛ محافظ Schema ورود را مسدود می‌کند. کد مسیر اتصال جداگانه درست بود و با تعریف آن کلید روی همان دیتابیس Migration اعمال شد.
2. **باگ واقعی کد:** `VendorSchemaService.TryAuditAsync` نام Migration را به‌عنوان `SubjectId` می‌داد؛ `VendorAuditWriter` فقط GUID می‌پذیرد و `ArgumentException` می‌داد، پس هر به‌روزرسانی Schema بدون رویداد Audit می‌ماند. تست قبلی با Fake Writer اعتبارسنجی نمی‌کرد.

## فایل‌های تغییرکرده
- `Vendor/Vendor.Host/Schema/VendorSchemaService.cs` — `SubjectId` تهی؛ نام Migration در `MetadataJson` (`field=schema`, `to=<migration>`).
- `tests/Vendor.Host.Tests/VendorSchemaUpdateTests.cs` — تأیید `SubjectId` تهی و پذیرش متادیتا توسط `VendorAuditMetadata.TryNormalize` (قاعدهٔ Writer واقعی).
- `Vendor/README.md` — بخش عیب‌یابی `ddl_permission_denied` و تنظیم امن Visual Studio.
- `docs/handoffs/ISSUE-UNNUMBERED-vendor-migration-connection-development.md`، `docs/WORK_LOG.md`.

## تصمیم‌های فنی
تصمیم معماری جدیدی گرفته نشد؛ اتصال DDL در Credential Manager ذخیره **نمی‌شود** (جلوگیری از افزایش اختیار دائمی). Migration و Schema تغییر نکرد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build` (`Vendor.Host`, `Vendor.Host.Tests`, Release) | موفق، 0 Error | |
| کلاس `VendorSchemaUpdateTests` (SQL Server 2022 در Docker) | اجرا 104، موفق 104، ناموفق 0، Skip 0 | کلاس `VendorTotpSchemaUpgradeSignInTests` در این شاخه یافت نشد و اجرا نشد |
| بازتولید E2E (DB یک Migration عقب، Runtime کم‌اختیار) بدون `VendorMigrationDb` | `ddl_permission_denied` بازتولید شد | |
| همان سناریو با `VendorMigrationDb` روی همان DB | Migration `20261208000000_VendorV3SubjectEntitlements` اعمال شد؛ رویداد `vendor.schema.migrated` با `MetadataJson` معتبر ثبت شد؛ بدون `ArgumentException` | |
| `python3 scripts/check_static_assets.py`، تست‌های ClientApp، کل `Template.sln` | اجرا نشد | خارج از دامنهٔ این تغییر؛ CI PR تعیین‌کننده است |

## تنظیم Visual Studio
`dotnet user-secrets set "ConnectionStrings:VendorMigrationDb" "<اتصال DDL>" --project Vendor/Vendor.Host` یا متغیر محیطی `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` خارج از Git.

## ریسک و کار باقی‌مانده
- ریسک پایین؛ فقط شکل رکورد Audit تغییر کرد.
- در صورت نیاز: پیشنهاد جداگانهٔ ذخیرهٔ اختیاری اتصال DDL در Credential Manager (نیازمند تأیید مالک و ADR).
