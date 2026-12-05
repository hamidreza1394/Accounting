# تحویل وظیفه — UNNUMBERED-database-auto-upgrade

- **Issue:** `UNNUMBERED` (دستور مستقیم مالک)
- **Agent/مسئول:** Claude Code
- **تاریخ:** 2026-12-05
- **وضعیت:** ناقص (مسیر ارتقا پیاده شده؛ آمادگی Production ادعا نمی‌شود)

## هدف و معیارهای پذیرش
- [x] Development: اعمال خودکار Migrationهای معوق هنگام شروع
- [x] Production: فرمان رسمی ارتقا پیش از فعال‌شدن نسخه و بسته‌بودن برنامه روی Schema ناسازگار
- [x] Migrationها داخل بستهٔ Publish؛ کنترل Model بدون Migration برای Core، Trade و Vendor
- [x] ارتقای واقعی از نسخهٔ قدیمی به بستهٔ جدید روی SQL Server دورریختنی
- [ ] اجرای Updater روی Windows Service/سرور واقعی

## Gap Analysis (خلاصه)
Runner (`DatabaseMigrationHost`) و محافظ Schema فروشنده (D-129) موجود بودند و استفادهٔ مجدد شدند. کمبودها: ارتقای کنترل‌شده با تصمیم Backup، دروازهٔ درخواست در Customer، فرمان غیرتعاملی Vendor، Updater داخل بسته، کنترل Model در Trade.

## خلاصه تغییرات
- Customer: `--upgrade`، `--schema-status`، `--expect-server/--expect-database`، `CustomerSchemaGate`، `/health/schema`، `MigrationConnectionString`.
- Vendor: `database-status`، `upgrade-database` روی `VendorSchemaService`.
- `deploy/Update-FaranoInstallation.ps1` در ریشهٔ هر دو بسته؛ گام‌های CI.
- هیچ Migration جدید، حذف‌شده یا بازنویسی‌شده‌ای وجود ندارد.

## تصمیم‌های فنی
D-136. مستندات: `DEPLOYMENT.md` بخش ۸.۱، `DATABASE.md`، `database-migrations.md`، Runbook فروشنده بخش ۲.۴.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق | |
| `dotnet test Template.sln` | موفق: ۲۴۴۷ موفق، ۱۰ ردشده، ۰ ناموفق (۲۴۵۷) | SQL Server 2022 در Docker؛ پیش از دو اصلاح جزئی آخر و Merge بازبینی #891 |
| `DatabaseUpgradeSqlServerTests`، `PendingModelChangesTests`، `DatabaseMigrationHostSqlServerTests` | ۲۸/۲۸ | روی کد نهایی |
| `Vendor.Host.Tests` کامل (`FaranouVendorAuthTests`) | ۱۰۷۷ موفق، ۱ ناموفق، ۱۹ ردشده (۱۰۹۷) | ناموفق: `VendorPersistenceTests` که کاتالوگ دیگری می‌خواهد |
| `VendorPersistenceTests` (`FaranouVendorTests`) | ۵/۵ | |
| بستهٔ Customer قدیمی (`cba8218e`) ← بستهٔ جدید | موفق | ۷ Migration معوق؛ پیش از ارتقا ۵۰۳ و بدون DDL؛ بدون Backup کد ۶؛ با Backup کد ۰ و ۲۰۰؛ دادهٔ شرکت و دورهٔ مالی حفظ شد؛ Development خودکار ۲۱←۲۸ |
| Schema قدیمی Vendor (سورس `d75c0283^` با `dotnet ef`) ← بستهٔ جدید | موفق | ۴ Migration؛ جدول `VendorTotpAuthenticators`؛ ردیف نشانه حفظ شد |
| نصب اول Vendor با بستهٔ جدید | موفق | بدون `--initialize-empty` کد ۵ |
| محافظ محتوای Publish (G2) و تست‌های آن | موفق | |
| `check_static_assets.py`، `generate_migrations.py --check`، `verify_migration_model.py` | موفق | |
| `scripts/tests/update-installation.tests.ps1` و گام Updater در CI | اجرا نشده محلی | PowerShell محلی در دسترس نبود؛ فقط نتیجهٔ CI معتبر است |
| `scripts/publish.sh` کامل محلی | ناموفق (محیط) | ۳ تست خروجی CSV در `ClientApp` (بدون تغییر در این شاخه) با Node 22؛ CI از Node 24 استفاده می‌کند |

نکتهٔ TDD: تست‌های اولیه پیش از پیاده‌سازی نوشته شدند ولی شکست اولیه فقط خطای Compile بود. تست‌های اصلاح یافته‌های بازبینی پیش از اصلاح شکست واقعی داشتند.

## بازبینی مستقل
`pr-review-toolkit:code-reviewer` (opus، فقط‌خواندنی؛ امنیت، داده و معماری). دور اول: ۴ مهم و ۵ جزئی. بازبینی دوباره: مورد مهم یا مسدودکننده‌ای باقی نماند؛ مصرف تجمعی ۱۶۳٬۹۹۱ توکن. پیاده‌سازی توسط Lead انجام شد، نه Agent پیاده‌ساز.

## امنیت، داده و سازگاری
هیچ Drop/Reset یا `EnsureCreated`؛ رشتهٔ اتصال و رمز چاپ نمی‌شود (فقط نام سرور و دیتابیس). Runtime به `db_owner` ارتقا نمی‌یابد.

## ریسک‌ها و کارهای باقی‌مانده
- نصاب MSI و ثبت اولیهٔ سرویس Customer وجود ندارد.
- Updater روی Windows Service و IIS واقعی اجرا نشده؛ `app_offline.htm` ندارد؛ مسیرهای توقف سرویس و برگشت جابه‌جایی پوشه تست خودکار ندارند.
- بررسی سلامت پس از شروع در Updater و Restore/`RESTORE VERIFYONLY` خودکار وجود ندارد.
- Migration فروشندهٔ نیازمند بازبینی (کد ۱۱) اسکریپت همراه بسته ندارد.
- Backup فروشنده بیرون قفل Migration است. مجوزهای حداقلی حساب ارتقا فقط برای Customer تست شده است.
- Development بدون Backup ارتقا می‌دهد (دستور مالک).
- نصب‌هایی که اتصال را از فرم راه‌اندازی دارند باید آن را برای حساب اجراکنندهٔ Updater فراهم کنند.
- فعال‌سازی اول Trade صریح می‌ماند؛ Backfill دادهٔ Tenant جداست.

## شناسه‌های Git
- Branch: `feat/database-auto-upgrade` (وابسته به #891)
