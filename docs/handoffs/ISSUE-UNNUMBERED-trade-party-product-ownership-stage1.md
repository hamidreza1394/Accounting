# تحویل وظیفه — ISSUE-UNNUMBERED-trade-party-product-ownership-stage1

- **Issue:** `UNNUMBERED` (مأموریت P0 مالکیت TenantId/CompanyId در Party و Product)
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-08
- **یادداشت:** سند تاریخی؛ پیاده‌سازی و راهنمای جاری: `ISSUE-UNNUMBERED-trade-party-product-ownership.md` و `docs/DEPLOYMENT.md` (D-140).
- **وضعیت:** مسدود (`Blocked`) در پایان مرحلهٔ ۱
- **مبنا:** `origin/main` = `5e9fea8e`. تنها PR باز هنگام بررسی: #923 (Vendor/Licensing، نامرتبط).

## ۱. Schema فعلی
- Core: Entity `Tenant` وجود دارد؛ `Company.TenantId` **nullable** است (Migrationهای `20261202010000` تا `20261202030000`).
- Trade: `trade.Parties`، `trade.Products`، `trade.PartyRoleAssignments` فقط ستون `TenantId` دارند که مقدارش `Company.Id` است. ستون `CompanyId` ندارند.
- AK `(TenantId, Id)`؛ یکتایی `UX_Parties_Tenant_Code_Active`، `UX_Products_Tenant_Code_Active`، `UX_PartyRoleAssignments_Tenant_Party_Role_Active`؛ FK مرکب `FK_PartyRoleAssignments_Parties_TenantId_PartyId`.
- `PartyBankAccounts` و `ProductIdentifiers` جدول فیزیکی ندارند (`ExcludeFromMigrations`).
- `ProformaRevisionLine.ProductId` به کالا ارجاع می‌دهد (بدون FK در پیکربندی). جدول‌های S3 هر دو شناسه را جدا دارند.

## ۲. وضعیت دادهٔ قدیمی
- **CompanyId: از روی کد اثبات می‌شود.** تنها سازندهٔ `Party`/`Product`، سرویس‌های Application هستند و مقدار را از `TradeAccessContext` می‌گیرند؛ `TradeAuthorizationAdapter` در آن `current.Company.CompanyId` می‌گذارد. درج مستقیم SQL پوشش ندارد و باید در هر دیتابیس بررسی شود.
- **TenantId واقعی: از اینجا اثبات نمی‌شود.** فقط از `Company.TenantId` همان نصب به‌دست می‌آید که nullable است و برای دادهٔ قدیمی فقط با Manifest تأییدشدهٔ D-092 پر می‌شود.
- وجود داده، شرکت بدون Tenant یا ردیف ناسازگار در نصب‌ها **نامعلوم** است؛ به هیچ دیتابیس واقعی دسترسی نبود.

Query فقط‌خواندنی برای هر دیتابیس (در این وظیفه **اجرا نشد**):

```sql
SELECT t.TableName, COUNT(*) AS RowTotal,
       SUM(CASE WHEN c.Id IS NULL THEN 1 ELSE 0 END) AS NoMatchingCompany,
       SUM(CASE WHEN c.Id IS NOT NULL AND c.TenantId IS NULL THEN 1 ELSE 0 END) AS CompanyWithoutTenant
FROM (SELECT 'Parties' AS TableName, TenantId FROM trade.Parties
      UNION ALL SELECT 'Products', TenantId FROM trade.Products
      UNION ALL SELECT 'PartyRoleAssignments', TenantId FROM trade.PartyRoleAssignments) AS t
LEFT JOIN dbo.Companies AS c ON c.Id = t.TenantId
GROUP BY t.TableName;
```
خروجی خالی یعنی هر سه جدول خالی‌اند.

## ۳. فایل‌ها و کلاس‌های درگیر
- `Trade.Domain`: `Common/TradeEntity`، `Parties/*`، `Products/*`
- `Trade.Infrastructure`: `Configurations/{TradeEntity,Party,PartyRoleAssignment,PartyBankAccount,Product,ProductIdentifier}Configuration`، `Parties/PartyStore`، `Products/ProductStore`
- `Trade.Application`: `PartyService`، `ProductService`، `ImportCaseService`، `ProformaService`، `Authorization/*`
- `Server`: `Infrastructure/Trade/TradeAuthorizationAdapter`، `Api/Trade/*`
- تست قفل‌کنندهٔ معنای فعلی: `LegacyTenantIdEntityContractTests`
- در DTO و Endpointهای Party/Product جست‌وجو شد: شناسهٔ Tenant یا Company از Request گرفته نمی‌شود.

## ۴. Migrationهای مرتبط
`20261113072823_InitialTradeMasterData`، `20261204055742_AddTradeBusinessProfileAndImportCases`، سه Migration پیش‌فاکتور (`20261207120000`، `20261208113811`، `20261208135049`) و Core `20261202010000..030000`.

## ۵. ریسک از دست رفتن یا خرابی داده
- نگاشت اشتباه `TenantId` باعث دیده‌شدن دادهٔ مشتری توسط مشتری دیگر می‌شود.
- `Down` پس از ثبت دادهٔ جدید، اطلاعات مالکیت را حذف می‌کند؛ بازگشت امن فقط Restore است و تا آزمایش نشود ادعا نمی‌شود.
- در Development با `Database:ApplyTradeMigrations`، Migration هنگام اجرای برنامه اعمال می‌شود؛ دیتابیس توسعهٔ مالک هم در دامنهٔ اثر است.
- ارتقا با `--upgrade` برای Trade فعال‌شده می‌تواند Migration Trade را اجرا کند.

## ۶. طرح Migration و Backfill (پس از رفع انسداد)
1. پیش‌کنترل داخل همان تراکنش: شمارش ردیف‌ها؛ `THROW` اگر ردیفی شرکت منطبق یا Tenant ندارد، یا Tenant فرزند با والد نمی‌خواند.
2. Rename فیزیکی `TenantId` → `CompanyId` (D-120).
3. افزودن `TenantId`، پرکردن فقط از `Company.TenantId`، سپس `NOT NULL`.
4. AK/FK مرکب `(TenantId, CompanyId, Id)` و یکتایی کد در محدودهٔ Company.
5. پس‌کنترل: برابری شمار و مالکیت با مقدار ثبت‌شدهٔ پیش از تغییر؛ در غیر این صورت `THROW`.
6. تغییر اتمیک Entity، Context، Storeها و سرویس‌ها در همان PR (O-3 گزینهٔ A).

## ۷. تست‌های لازم (SQL Server واقعی)
دو Company در یک Tenant؛ دو Tenant؛ تغییر دورهٔ مالی؛ دست‌کاری Request؛ Create از Scope سرور؛ رد Update/Delete شرکت دیگر؛ Migration روی دیتابیس دارای داده (حفظ شمار و مالکیت)؛ توقف با ردیف بدون نگاشت؛ Regression پرونده و پیش‌فاکتور.

## ۸. تصمیم: شروع پیاده‌سازی مجاز نیست
دلایل:
1. سازوکار رساندن نگاشت به Trade (O-1) باز است (D-121 «باز می‌ماند»)، و D-090 وابستگی Trade به جدول‌های Core را رد کرده است.
2. D-121: ابتدا نگاشت دادهٔ موجود تهیه و اعتبارسنجی شود؛ شاهدی برای هیچ نصب وجود ندارد.
3. پیش‌نیازهای ثبت‌شدهٔ T1 (یادداشت D-090) از جمله G0، G5 و D-095 باز ثبت شده‌اند.

### تصمیم‌های لازم از مالک
| # | تصمیم | پیشنهاد |
|---|---|---|
| ۱ | اجرای Query بالا روی هر دیتابیس دارای Trade، یا اعلام اینکه نصبی با دادهٔ Trade وجود ندارد | پیش از بقیه |
| ۲ | O-1: (الف) SQL یک‌بارهٔ محافظت‌شده داخل Migration Trade با خواندن `dbo.Companies` (استثنای مستند D-090)؛ (ب) فرمان اپراتور در Host و Migration دو مرحله‌ای؛ (ج) فقط جدول خالی مجاز و در غیر این صورت توقف | (ج) اگر داده‌ای نیست؛ وگرنه (الف) |
| ۳ | D-095: نام قیدهای قدیمی بماند یا تغییر کند | برای جدول‌های Trade تغییر نام با Drop/Create در همان Migration، چون AK/Index بازسازی می‌شوند |
| ۴ | G0/G5: تأیید شروع T1 برای کد و دیتابیس آزمایشی؛ اجرای دیتابیس مشتری جدا و با Backup آزموده‌شده | تأیید با همین حدود |
| ۵ | O-2: یکتایی IBAN، شماره حساب، GTIN و IRC در سطح Company | Company (پیش‌فرض D-119) |

## انحراف‌های دیده‌شدهٔ مستندات و کد
- D-121 و `TRADE_STATUS_MATRIX.md` و بخش ۵.۳ `AGENTS.md` می‌گویند `Tenant` در Core وجود ندارد؛ در کد وجود دارد.
- D-091 `NotImplemented` ثبت شده، ولی Migration `20261202020000_RenameCoreLegacyTenantColumns` در مخزن هست (اعمال آن روی نصب‌ها بررسی نشد).

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| خواندن کد، Migrationها و تصمیم‌ها | انجام شد | فقط‌خواندنی |
| `dotnet build` / `dotnet test` | اجرا نشده | کدی تغییر نکرده |
| تست و Query روی SQL Server | اجرا نشده | |

## امنیت، داده و سازگاری
بدون تغییر کد، Schema، Migration یا داده.

## ریسک‌ها و کارهای باقی‌مانده
مراحل ۲ تا ۴ مأموریت انجام نشده‌اند. S3-4 و S3-5 شروع نمی‌شوند.

## شناسه‌های Git
- Branch: `claude/trade-party-product-ownership-stage1`
