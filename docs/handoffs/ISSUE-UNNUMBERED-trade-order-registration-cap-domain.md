# Trade: Domain خالص سقف ثبت‌سفارش‌های جاری پرونده

- Base: شاخهٔ `feat/trade-order-registration-domain` (#830) که خود بر #829 است؛ بدون Schema، Migration، API یا UI.
- مبنا: D-086 بند ۴.۱ (سقف قابل‌تنظیم در پروفایل؛ فعالیت فعلی ۱)، D-123 بند ۱۱، D-080 بند ۷ («جاری» = غیر `Cancelled`)، `TRADE_S3_ARCHITECTURE.md` بخش ۱ و ۶.

## خلاصه تغییرات
- `Trade.Domain/Common/CurrentCountCap.cs`: قاعدهٔ مشترک پذیرش یک مورد دیگر (سقف/تعداد نامعلوم یا منفی fail-closed؛ سقف ۰ هیچ). `ImportCaseCurrentProformaCap.TryAdmitOneMore` به همین قاعده وصل شد؛ API و رفتار آن تغییر نکرد (۲۷ تست قبلی سبز).
- `Trade.Domain/OrderRegistrations/ImportCaseCurrentOrderRegistrationCap.cs`: `TryAdmitOneMore(importCase, cap, registrationsOfCase)` و `IsCurrent`.
- `OrderRegistration.TryCreate` دو ورودی `maxCurrentOrderRegistrationsPerCase` و `registrationsOfCase` گرفت و کنترل موقت «پروندهٔ قفل‌شده» (`ImportCaseLockedByAnotherRegistration`) را با سقف جایگزین کرد؛ قفل کالا اولین قفل را نگه می‌دارد.
- تست‌ها: `TradeImportCaseCurrentOrderRegistrationCapTests` (۳۲) و تطبیق `TradeOrderRegistrationTests` (۵۰).

## تصمیم‌های فنی
- مقدار پیش‌فرض ۱ در کد نیست؛ نبود سقف fail-closed است (همان الگوی Proforma).
- ثبت‌سفارش شرکت/پروندهٔ دیگر در فهرست رد می‌شود (نه نادیده گرفته، نه شمرده) تا خطای کوئری فروشگاه نتواند سقف را دور بزند یا از شرکت دیگر بشمارد.
- شمارهٔ ابطال‌شده با `IOrderRegistrationLedger` رزرو می‌ماند؛ ابطال جایگاه سقف را آزاد می‌کند ولی شماره را نه (تست شده).

## بررسی و آزمون
| فرمان | نتیجه واقعی |
|---|---|
| `dotnet build Template.sln --no-restore -c Release` (SDK 10.0.404) | موفق |
| `--filter-class "*TradeImportCaseCurrentOrderRegistrationCapTests*"` | ۳۲ اجرا، ۳۲ موفق، ۰ ناموفق، ۰ Skip |
| `--filter-class "*TradeOrderRegistrationTests*"` | ۵۰ اجرا، ۵۰ موفق |
| `--filter-class "*TradeImportCaseCurrentProformaCapTests*"` | ۲۷ اجرا، ۲۷ موفق |
| `--filter-class "*Trade*"` | ۷۸۶ اجرا، ۷۵۴ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server؛ اجرا نشدند) |
| `--filter-class "*LegacyTenantIdEntityContract*"` | ۳ اجرا، ۳ موفق |

## تصمیم‌های لازم از مالک (فقط همین بخش‌ها متوقف است)
1. **شمارش وضعیت‌های غیر از Registered/Cancelled** (منقضی، بسته، اصلاح‌شده): الف) فقط `Cancelled` جاری نیست (همان D-080)؛ ب) منقضی هم جاری نیست (مثل Proforma منقضی در D-123)؛ ج) بسته‌شده هم جاری نیست. در D-086 بند ۴.۵ فقط آمده «انقضا و ابطال دو وضعیت متفاوت‌اند».
2. **سقف > ۱ و ثبت مجدد پس از ابطال:** الف) همیشه پروندهٔ جدید (P-1، فعلی)؛ ب) اگر سقف > ۱ و جایگاه آزاد است، ثبت‌سفارش جدید در همان پرونده مجاز باشد.
3. OD-010 و اثر ابطال بر آزادشدن Proforma/بازشدن قفل: همچنان منتظر مالک.

## ریسک‌ها
- خواندن سقف از نسخهٔ پروفایل پرونده، بارگذاری ثبت‌سفارش‌های پرونده و هم‌زمانی روی SQL Server: Blocked (Persistence؛ G0، G4، G5، D-121) و NotRun.
