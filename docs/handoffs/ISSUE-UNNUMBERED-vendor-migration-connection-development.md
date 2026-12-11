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
~~تصمیم معماری جدیدی گرفته نشد؛ اتصال DDL در Credential Manager ذخیره نمی‌شود.~~ **منسوخ (Superseded) با D-143:** سیاست فعلی این است که اتصال Migration فقط پس از اعتبارسنجی موفق هویت و فقط در مسیر مجاز ذخیره‌سازی، در Windows Credential Manager و با هدف مستقل خود نگهداری شود؛ اگر `VendorDb` از Environment/Configuration صریح آمده باشد، ذخیره‌سازی خودکار Credential Manager مجاز نیست. گذرواژهٔ Runtime ذخیره‌شده مطابق رفتار قبلی فقط برای تعمیر نصب موجود دوباره استفاده می‌شود؛ اعتبارنامهٔ مدیریتی Setup ذخیره نمی‌شود. Migration و Schema تغییر نکرد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build` (`Vendor.Host`, `Vendor.Host.Tests`, Release) | موفق، 0 Error | |
| کلاس `VendorSchemaUpdateTests` (SQL Server 2022 در Docker) | اجرا 117، موفق 117، ناموفق 0، Skip 0 | کلاس `VendorTotpSchemaUpgradeSignInTests` در این شاخه یافت نشد و اجرا نشد |
| بازتولید E2E (DB یک Migration عقب، Runtime کم‌اختیار) بدون `VendorMigrationDb` | `ddl_permission_denied` بازتولید شد | |
| همان سناریو با `VendorMigrationDb` روی همان DB | Migration `20261208000000_VendorV3SubjectEntitlements` اعمال شد؛ رویداد `vendor.schema.migrated` با `MetadataJson` معتبر ثبت شد؛ بدون `ArgumentException` | |
| `python3 scripts/check_static_assets.py`، تست‌های ClientApp، کل `Template.sln` | اجرا نشد | خارج از دامنهٔ این تغییر؛ CI PR تعیین‌کننده است |

## تنظیم Visual Studio
`dotnet user-secrets set "ConnectionStrings:VendorMigrationDb" "<اتصال DDL>" --project Vendor/Vendor.Host` یا متغیر محیطی `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` خارج از Git.

## ریسک و کار باقی‌مانده
- ریسک پایین؛ فقط شکل رکورد Audit تغییر کرد.
- ~~در صورت نیاز: پیشنهاد جداگانهٔ ذخیرهٔ اختیاری اتصال DDL در Credential Manager (نیازمند تأیید مالک و ADR).~~ **منسوخ:** با D-143 (افزودهٔ 2026-12-11 همین سند) پیاده‌سازی و ثبت شد.


---
## افزودهٔ 2026-12-11 — خودکارسازی کامل اتصال Migration (D-143)

### علت نیاز به تنظیم دستی قبلی
فرم Development فقط اتصال Runtime را ذخیره می‌کرد و هیچ جزء کد اتصال Migration را نمی‌ساخت، ذخیره نمی‌کرد یا به `ConnectionStrings:VendorMigrationDb` تزریق نمی‌کرد؛ برای هر Migration جدید باید دستی User Secrets تنظیم می‌شد.

### معماری نهایی
- `VendorDevelopmentMigrationIdentity` (کلاس جدید): ساخت/اثبات/چرخش هویت Migration، آزمون واقعی DDL (تراکنش Rollback‌شونده)، Rollback Loginِ ساخته‌شده در همین اجرا.
- `VendorDevelopmentDatabaseProvisioning`: مرحلهٔ `runtimeIdentity` اکنون Runtime و Migration را تأمین می‌کند (هفت مرحلهٔ UI بدون تغییر)، در صورت شکست Loginهای ساخته‌شده را Rollback می‌کند و اتصال Migration را (فقط وقتی ذخیره مجاز است) در Credential Manager می‌نویسد. گذرواژهٔ Runtime ذخیره‌شده برای ترمیم نصب موجود دوباره استفاده می‌شود.
- `VendorDevelopmentDatabaseSetup`: `Read/WriteSavedMigrationConnection`، حذف هم‌زمان هر دو اتصال، و `RequiresMigrationAccessRepairAsync` برای نصب‌های موجود.
- `Program.cs`: تزریق اتصال ذخیره‌شدهٔ Migration به `ConnectionStrings:VendorMigrationDb` (مگر پیکربندی صریح)، و باز کردن صفحهٔ Setup یک‌بار برای نصب موجودی که Migration معلق دارد و اتصال Migration ندارد.
- فرم: بخش اختیاری «حساب Migration» (`migrationUsername`/`migrationPassword`).
- `VendorSchemaService.BuildAuditMetadata`: شناسهٔ بلندتر از ۶۴ نویسه در `reason` (پاسخ به CodeRabbit روی #960).

### رفتار سه روش اتصال
1. **SQL Authentication/`sa`:** حساب فقط برای راه‌اندازی؛ Login اختصاصی Migration ساخته و ذخیره می‌شود؛ `sa` ذخیره نمی‌شود.
2. **Windows Authentication:** همان منطق Login اختصاصی؛ اگر هویت ویندوزی مجوز ساخت Login نداشته باشد، پس از اثبات DDL همان هویت ویندوزی (بدون رمز) ذخیره می‌شود. **روی Linux قابل اجرا نبود: اجرا نشد.**
3. **حساب اختصاصی:** گذرواژه با اتصال واقعی اثبات می‌شود، رمز تغییر نمی‌کند، `sysadmin` رد می‌شود، مجوز فقط روی دیتابیس Vendor داده می‌شود.

### تست‌های واقعی (SQL Server 2022 در Docker)
| تست | اجرا | موفق | ناموفق | اجرا نشد |
|---|---|---|---|---|
| تست‌های واقعاً متصل به SQL Server: `VendorDevelopmentDatabaseProvisioningSqlServerTests` و `VendorSchemaMigrationTargetSqlServerTests` | اجرا شد؛ تعداد مستقل در گزارش قبلی تفکیک نشده | — | — | — |
| تست‌های Host/DbContext و تست‌های با Fake Target: `VendorDevelopmentDatabaseProvisioningTests` و `VendorSchemaUpdateTests` | جدا از SQL Server integration tests اجرا شده‌اند؛ اتصال واقعی SQL Server را اثبات نمی‌کنند | — | — | — |
| کل `Vendor.Host.Tests` (نخستین اجرا) | 1214 | 1170 | 25 | 19 Skip |
| ۲۵ شکست فوق پس از اصلاح متغیرهای محیطی آزمون محلی (`localhost`، `VendorDb`، کاتالوگ‌های مورد انتظار) | 39 دوباره اجرا | همه موفق | 0 | |
| `node --test` (setup-layout و setup-state) | 64 | 64 | 0 | |
| `check_static_assets.py` | موفق | | | |

### اجرا نشد (صادقانه)
- Windows Authentication واقعی، Windows Credential Manager، Visual Studio و راه‌اندازی از UI روی Windows (این محیط Linux است؛ منطق SQL آن‌ها با تست‌ها پوشش داده شد).
- `Template.sln` کامل و ClientApp: اجرا نشد (خارج از دامنه؛ CI ملاک است).

### آزمون ارتقای نسخه و اجرای مجدد (اجرا شده)
- `ExistingInstallWithPendingMigrationsIsDetectedForRepairAndClearedByTheMigrationIdentity`: نصب موجود با Migration معلق شناسایی شد؛ پس از اعمال Migration با هویت Migration، وضعیت تعمیر برطرف شد. این تست یک بار مسیر ارتقا را اعمال می‌کند.
- `SchemaServiceAppliesPendingMigrationThroughTheProvisionedMigrationIdentityWhileRuntimeStaysReadWriteOnly`: مسیر Host/DbContext ثابت می‌کند Migration معلق با هویت Migration اعمال می‌شود و Runtime کم‌اختیار باقی می‌ماند؛ این تست نیز یک بار اعمال را انجام می‌دهد.
- اجرای مجدد و idempotency به‌طور جداگانه در `FullPipelineProvisionsDatabaseMigrationsAndRuntimeIdentity` بررسی می‌شود؛ پس از اجرای موفق اول، اجرای دوم دیتابیس و Login موجود را حفظ می‌کند و Migration را دوباره اعمال نمی‌کند.
- این‌ها شواهد مسیر Host/DbContext و Pipeline هستند، نه آزمون Restart واقعی پردازهٔ Host.
