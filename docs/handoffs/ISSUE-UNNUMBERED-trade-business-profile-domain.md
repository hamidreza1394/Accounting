# Trade: Domain خالص نسخهٔ پروفایل فعالیت (S3-1)

- Base: `main`. مستقل از #828 تا #831؛ بدون Schema، Migration، API یا UI (N-4 گزینه ۱).
- مبنا: D-086 بند ۱، D-123 بند ۱۱.

## خلاصه تغییرات
- `Modules/Trade/Trade.Domain/Profiles/TradeBusinessProfile.cs`: نسخهٔ تغییرناپذیر پروفایل یک Company: `ProfileVersion`، `MaxItemsPerCase`، `MaxItemsPerProforma`، `MaxCurrentProformasPerCase`، `AllowProformaSellerChange`، `MaxCurrentOrderRegistrationsPerCase`؛ `TryCreate` و `TryCreateNextVersion` (قبلی + ۱، همان Tenant/Company، نسخهٔ قبلی دست‌نخورده، بدون wrap شدن).
- `tests/Template.Tests/TradeBusinessProfileTests.cs`: ۱۳ تست.

## تصمیم‌های فنی
- مقدار پیش‌فرض فعالیت فعلی در کد نیست؛ مقدار نامعلوم باید در سیاست‌های خواننده fail-closed شود.
- دو سقف کالا ≥ ۱ و مستقل از هم؛ دو سقف «جاری» ≥ ۰ (۰ یعنی هیچ؛ مجاز بودن تنظیم آن تصمیم‌نشده است).
- به `ImportCase` و سیاست‌ها وصل نشد؛ اتصال با Persistence و ثبت نسخه در پرونده انجام می‌شود.

## بررسی و آزمون
| فرمان | نتیجه واقعی |
|---|---|
| `dotnet build Template.sln --no-restore -c Release` (SDK 10.0.404) | موفق |
| `--filter-class "*TradeBusinessProfileTests*"` | ۱۳ اجرا، ۱۳ موفق، ۰ ناموفق، ۰ Skip |
| `--filter-class "*Trade*"` | ۶۱۷ اجرا، ۵۸۵ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server؛ اجرا نشدند) |
| `--filter-class "*LegacyTenantIdEntityContract*"` | ۳ اجرا، ۳ موفق |

## تصمیم‌های لازم از مالک
1. cardinalityهای پایهٔ حمل، بارنامه، اظهارنامه و قبض انبار (مقدار فعالیت فعلی جز «چند بارنامه برای یک پرونده» مشخص نیست).
2. سازوکار نسخه‌گذاری و فرم تغییر پروفایل؛ آیا سقف ۰ برای دو سقف «جاری» مجاز است.

## ریسک‌ها
- Persistence و ثبت نسخه در ImportCase: Blocked (G0، G4، G5، D-121).
