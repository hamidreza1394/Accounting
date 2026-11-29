# Trade: Domain خالص ثبت مجدد پس از ابطال ثبت‌سفارش

- Base: شاخهٔ `feat/trade-order-registration-cap` (#831) روی #830 و #829؛ بدون Schema، Migration، API یا UI.
- مبنا (Accepted): D-080 بند ۷ و P-1 (پس از ابطال، پروندهٔ جدید با `ReplacesImportCaseId` و ثبت‌سفارش مستقل با شمارهٔ تازه)، D-086 بند ۴.۴.

## خلاصه تغییرات
- `OrderRegistration.TryCreateReplacement(replaced, …)` و `ReplacesOrderRegistrationId`؛ `TryCreate` همان قبلی است و هر دو یک هستهٔ مشترک دارند (بدون منطق تکراری).
- قواعد افزوده: ثبت‌سفارش مبنا موجود، هم‌Tenant/Company و `Cancelled` باشد؛ `ImportCase` جدید باید `ReplacesImportCaseId == replaced.ImportCaseId` داشته باشد (ثبت در همان پرونده ثبت مجدد نیست)؛ شمارهٔ جدید با شمارهٔ ابطال‌شده فرق کند (حتی بدون Ledger). رکورد و پروندهٔ قبلی دست نمی‌خورند.
- `tests/Template.Tests/TradeOrderRegistrationReplacementTests.cs`: ۱۰ تست.

## بررسی و آزمون
| فرمان | نتیجه واقعی |
|---|---|
| `dotnet build Template.sln --no-restore -c Release` (SDK 10.0.404) | موفق |
| `--filter-class "*TradeOrderRegistrationReplacementTests*"` | ۱۰ اجرا، ۱۰ موفق، ۰ ناموفق، ۰ Skip |
| `--filter-class "*Trade*"` | ۷۹۶ اجرا، ۷۶۴ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server؛ اجرا نشدند) |

## مدل‌نشده
ثبت مجدد در همان پرونده با سقف > ۱ (تصمیم ۲ در بستهٔ #833)، OD-010، اثر ابطال بر Proforma/قفل (رفتار فعلی: Proforma بسته و قفل می‌ماند).
