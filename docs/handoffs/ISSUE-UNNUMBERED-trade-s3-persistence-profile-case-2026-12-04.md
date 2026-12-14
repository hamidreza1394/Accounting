# تحویل وظیفه — ISSUE-UNNUMBERED-trade-s3-persistence-profile-case

- **Issue:** `UNNUMBERED` (مأموریت مستقیم مالک، 2026-12-04: «PR اول Persistence برای BusinessProfile و ImportCase»؛ شمارهٔ Issue واقعی وجود ندارد و شمارهٔ جعلی ساخته نشد)
- **Agent/مسئول:** GLM (z.ai agent mode)
- **تاریخ:** 2026-12-04
- **وضعیت:** انجام‌شده (در انتظار CI و بازبینی مالک)

## هدف و معیارهای پذیرش

- [x] Persistence کامل BusinessProfile (S3-1): ذخیرهٔ نسخه‌ها، حفظ تاریخچه، جلوگیری از تغییر نسخه‌های قبلی، اعتبارسنجی مطابق Domain مصوب، ذخیرهٔ Incotermهای مجاز شرکت، ارتباط صحیح Tenant/Company، پشتیبانی از ثبت نسخهٔ پروفایل در پرونده‌ها.
- [x] Persistence کامل ImportCase (S3-2): ایجاد/ذخیره، شمارهٔ سند تجاری یکتا در Company، `TenantId`/`CompanyId` مستقل، `ProfileVersion` + سقف کالای نسخه، Snapshot کالا، Add/Replace/Remove Item، تاریخچهٔ Append-only با دلیل/کاربر/زمان UTC، حفظ شمارهٔ ردیف‌های حذف‌شده، رد کالای Company دیگر، قفل پس از ثبت‌سفارش، پروندهٔ جایگزین طبق D-080 P-1 و D-123 بند ۱۰.
- [x] Migration با EF Core 10 و الگوی موجود؛ Unique Index و CHECK Constraint؛ بدون Cascade Delete؛ بدون FK به Core (D-090)؛ نام‌گذاری مطابق قواعد فعلی مخزن؛ مسیر Down مستند.
- [x] جداسازی Tenant/Company در همهٔ Queryها (بدون Global Query Filter، فیلتر صریح مطابق D-013) و تست‌های Cross-Company/Cross-Tenant.
- [x] تست‌های الزامی مأموریت (بندهای ۱ تا ۱۵ بخش ۹)؛ تست‌های SQL Server واقعی در CI (`FARANOU_REQUIRE_SQLSERVER=1`) — در این محیط اجرا نشدند و Skip به‌عنوان موفقیت شمرده نشد.
- [ ] UI و API — طبق مأموریت در PRهای دوم و سوم (این PR عمداً شامل نیست).

## خلاصه تغییرات

- پنج جدول جدید در schema `trade`: `TradeBusinessProfileVersions`، `TradeBusinessProfileIncoterms`، `ImportCases`، `ImportCaseItems`، `ImportCaseItemChanges` با Migration `20261204055742_AddTradeBusinessProfileAndImportCases`.
- دو Store در الگوی `IPartyStore`: `ITradeBusinessProfileStore` و `IImportCaseStore` با ثبت Scoped در `AddTradePersistence`.
- `ImportCase.TryRehydrate` در Domain (فقط پشتیبانی Persistence): بازسازی با حفظ شمارهٔ ردیف‌های حذف‌شده، تاریخچه، قفل و فیلدهای جایگزینی؛ `ImportCaseItemChangeSeed` به‌عنوان ورودی تعیین‌صحت‌شده؛ fail-closed روی دادهٔ ناسازگار. قواعد دامنهٔ مصوب تغییری نکرده‌اند.
- Guard فقط-درج (`TradeAppendOnlyGuard`) برای تاریخچهٔ کالا و نسخه‌های پروفایل؛ حذف کالا حذف نرم است؛ هیچ مسیر Update/Delete برای جدول‌های Append-only وجود ندارد.
- تست‌ها: ۴ کلاس جدید (`TradeImportCaseRehydrateTests`، `TradeS3PersistenceModelTests`، `TradeS3PersistenceSqlServerTests`، به‌روزرسانی سه کلاس پین‌شده) و گسترش `TradePersistenceRegistrationTests`.

## فایل‌های مهم تغییرکرده

- `Modules/Trade/Trade.Domain/ImportCases/ImportCase.cs` — افزودن `TryRehydrate` و issueهای `HistoryIncoherent` (بدون تغییر قواعد موجود).
- `Modules/Trade/Trade.Domain/ImportCases/ImportCaseItemChange.cs` — رکورد `ImportCaseItemChangeSeed` (Persistence seed؛ نوع تغییر همچنان فقط از Aggregate ساخته می‌شود).
- `Modules/Trade/Trade.Application/Profiles/ITradeBusinessProfileStore.cs` — پرت Persistence پروفایل (خروجی‌ها و Snapshot).
- `Modules/Trade/Trade.Application/ImportCases/IImportCaseStore.cs` — پرت Persistence پرونده (فیلتر، خلاصهٔ فهرست، Update State، outcomeها).
- `Modules/Trade/Trade.Infrastructure/Persistence/Entities/TradeBusinessProfileVersionRow.cs` و `Entities/ImportCaseRows.cs` — Entityهای ردیفی EF (فقط در داخل ماژول قابل نوشتن: `internal set`).
- `Modules/Trade/Trade.Infrastructure/Persistence/Configurations/TradeBusinessProfileVersionConfiguration.cs` و `Configurations/ImportCaseConfiguration.cs` — نگاشت، AK/FK مرکب، Unique Index، CHECK.
- `Modules/Trade/Trade.Infrastructure/Persistence/TradeDbContext.cs` — پنج DbSet جدید.
- `Modules/Trade/Trade.Infrastructure/Persistence/TradeAppendOnlyGuard.cs` — Guard فقط-درج.
- `Modules/Trade/Trade.Infrastructure/Profiles/TradeBusinessProfileStore.cs` و `Infrastructure/ImportCases/ImportCaseStore.cs` — دو Store.
- `Modules/Trade/Trade.Infrastructure/Persistence/TradePersistenceServiceCollectionExtensions.cs` — ثبت دو Store.
- `Modules/Trade/Trade.Infrastructure/Persistence/Migrations/20261204055742_AddTradeBusinessProfileAndImportCases.cs` (+ Designer و Snapshot) — Migration جدید.
- تست‌ها: `tests/Template.Tests/TradeImportCaseRehydrateTests.cs`، `TradeS3PersistenceModelTests.cs`، `Integration/TradeS3PersistenceSqlServerTests.cs` (جدید)؛ `LegacyTenantIdEntityContractTests.cs`، `Integration/TradeMasterDataMigrationSqlServerTests.cs`، `TradePersistenceRegistrationTests.cs` (به‌روزرسانی پین‌ها).
- مستندات: `docs/TRADE_STATUS_MATRIX.md` (بخش ۱۷ و ردیف‌های ۲.۴/۱۵)، `docs/WORK_LOG.md`، همین handoff.

## تصمیم‌های فنی

- **جدول‌های جدید، بدون Rename و بدون دست‌زدن legacy:** مانع D-095 (نام قیود جدول‌های legacy) به این PR ربطی ندارد؛ تعارض 1913 پیش نمی‌آید. Rename legacy در مسیر D-120/D-122 خودش می‌ماند.
- **منبع Tenant/Company در زمان نوشتن:** فقط `TradeCompanyAccessContext` (resolved از `WorkContextService.Ownership` سمت سرور)؛ Storeها زوج (TenantId, CompanyId) را پارامتر صریح می‌گیرند و ناهم‌خوانی زوج Aggregate با پارامتر را fail-closed رد می‌کنند. برای جدول‌های جدید Backfill لازم نیست؛ پرسش Q-1 (X-2) مربوط به Migration دادهٔ legacy است و باز می‌ماند.
- **Entityهای ردیفی جدا از Domain:** Domain خالص بدون EF (N-4 گزینهٔ ۱) حفظ شد؛ نگاشت در Storeها. `ImportCaseProduct` به‌صورت ستون‌های Snapshot تخت ذخیره می‌شود.
- **حذف فیزیکی ممنوع:** پرونده هرگز حذف نمی‌شود (عبال/وضعیت پرونده = OD-001..OD-004، باز)؛ ردیف کالای حذف‌شده فقط علامت `IsDeleted` می‌گیرد و شماره‌اش هرگز دوباره داده نمی‌شود (بازیابی شمارندهٔ داخلی از بیشینهٔ شمارهٔ تاریخی در `TryRehydrate`).
- **Idempotency قفل کالا:** اولین ثبت‌سفارش نگه‌دارندهٔ قفل است؛ فراخوانی بعدی با ثبت‌سفارش دیگر موفق و بدون تغییر است (رفتار موجود Domain).
- **تصمیم تجاری جدید ثبت نشد:** هیچ OD/ADR ای تغییر وضعیت نداد؛ هیچ سیاست Proposed وارد نشد. مجوز این برش، مأموریت صریح مالک 2026-12-04 است و در PR توضیح داده شده است.

## بررسی و آزمون

| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet restore Template.sln` | موفق | SDK 10.0.404 از `scripts/dev/install-dotnet.sh` |
| `dotnet build Template.sln --no-restore --configuration Release` | موفق (۰ خطا؛ فقط warningهای از پیش موجود CA1859) | — |
| `dotnet test Template.sln --no-build --configuration Release` (محلی) | نتیجه در بخش «نتایج تست» WORK_LOG و توضیحات PR | در این محیط Docker/SQL Server نیست |
| تست‌های SQL Server این PR | در محلی **Skip** شدند (بدون SQL Server)؛ در CI با `FARANOU_REQUIRE_SQLSERVER=1` روی SQL Server 2022 اجرا می‌شوند | Skip به‌عنوان موفقیت شمرده نشد؛ شاهد معتبر فقط CI |
| `python3 scripts/check_static_assets.py` | اجرا نشد | PR فایل وب/استاتیک تغییر نمی‌دهد؛ CI اجرا می‌کند |
| `git diff --check` | موفق (بدون whitespace error) | — |
| `python3 scripts/generate_migrations.py --check` و `verify_migration_model.py` | شامل Trade نیستند (فقط Core DatabaseContext) | CI اجرا می‌کند؛ رفتار Trade با تست‌های SQL Server خودش سنجیده می‌شود |

## امنیت، داده و سازگاری

- همهٔ Queryها/Writeها با زوج (TenantId, CompanyId) صریح و resolved سمت سرور محدود شده‌اند؛ بدون Global Query Filter (D-013) مطابق الگوی Party/Product.
- شناسه‌های جعلی: در این لایه زوج ناهم‌خوان → رد fail-closed (استثنا، بدون افشای داده)؛ در لایه API (PR دوم) قرارداد 404 طبق الگوی Party اعمال می‌شود. مجوز کاربر و Entitlement شرکت در لایهٔ سرویس/Endpoint (PR دوم) سنجیده می‌شوند؛ این PR هیچ Endpoint ندارد.
- پیام‌های Log فقط شناسه و outcome؛ هیچ مقدار ورودی یا دادهٔ حساس لاگ نمی‌شود.
- Migration فقط ساخت جدول جدید است؛ هیچ جدول یا دادهٔ موجودی تغییر نمی‌کند؛ `Down` فقط این پنج جدول را حذف می‌کند (مسیر Rollback مستند در تست Migration Up/Down/Up). اجرای Migration روی دیتابیس مشتری ممنوع (G5 باز).
- هر Migration جدید قابل بازگشت است و روی دیتابیس آزمایشی نام‌گذاری‌شدهٔ `FaranouTests_*` تست می‌شود.

## ریسک‌ها و کارهای باقی‌مانده

- اجرای واقعی تست‌های SQL Server فقط با CI اثبات می‌شود؛ در این محیط Docker/SQL Server وجود نداشت (مطابق سابقهٔ PRهای #879/#883).
- Header پرونده در Domain متد تغییر ندارد؛ `UpdateCaseHeader` با PR دوم (API) همراه Domain می‌آید.
- `ItemsLockedByOrderRegistrationId` فعلاً فقط شناسه است (FK ندارد)؛ پس از Persistence ثبت‌سفارش (S3-4) قید کامل می‌شود.
- قرارداد write در حالت لایسنس `Restricted` (OD-4) و مجوز `import-case.*`/مدیریت پروفایل در لایهٔ API بسته می‌شود.
- باز می‌مانند: G0 (تأیید کل طرح S3-0h)، OD-001..OD-004 (وضعیت پرونده)، A-1/A-2/A-3، P-5، OD-010، OD-019، D-095 و مهاجرت legacy.

## شناسه‌های Git

- Branch: `feat/trade-s3-persistence-profile-case` (از `main@19bd07ab`)
- Commit: به‌روزرسانی پس از Push در توضیحات PR ثبت می‌شود.
- Pull Request: به‌روزرسانی پس از ایجاد PR.
