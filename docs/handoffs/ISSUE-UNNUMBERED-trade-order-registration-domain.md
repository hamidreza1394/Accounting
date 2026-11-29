# Trade: Domain خالص OrderRegistration

- Base: شاخهٔ `feat/trade-proforma-revision-domain` (#829)؛ وابسته به #828 و #829 تا زمان Merge آن‌ها.
- Issue: بدون شماره.

## هدف و دامنه
Domain خالص ثبت‌سفارش بدون Schema، Migration، API یا UI (N-4 گزینه ۱).

## خلاصه تغییرات
- `Trade.Domain/OrderRegistrations/OrderRegistration.cs`: `OrderRegistration`، `OrderRegistrationAmendment`، `IOrderRegistrationLedger`، `OrderRegistrationIssue`، `OrderRegistrationStatus`.
- انتقال فقط‌namespace از Application به `Trade.Domain/Proformas`: `TradeSecondApproval`، `ProformaValidity`، `TradeBusinessCalendar`، `ProformaOrderRegistrationEligibility`، `ProformaValidityExtendedEvent` (تا Domain به Application وابسته نشود).
- `ImportCase.LockItemsForOrderRegistration` و `ProformaOrderRegistrationEligibility` موجود استفاده شدند؛ منطق تکراری ساخته نشد.
- `tests/Template.Tests/TradeOrderRegistrationTests.cs`: ۴۹ تست.

## قواعد پیاده‌شده
- یک‌به‌یک با Proforma و شمارهٔ هرگز مصرف‌مجدد (فعال یا ابطال‌شده) از طریق Ledger؛ نبود Ledger fail-closed.
- TenantId/CompanyId ثبت‌سفارش، ImportCase و Proforma برابر؛ Proforma باید متعلق به همان پرونده باشد.
- Proforma منقضی: تأیید دوم برای همان درخواست‌دهنده + دلیل؛ مبنا و تأییدکننده ذخیره می‌شود. مرز نیمه‌شب تهران تست شده.
- قفل کالا فقط پس از موفقیت همهٔ کنترل‌ها؛ پروندهٔ قفل‌شده توسط ثبت‌سفارش دیگر رد می‌شود.
- اصلاحیه: شماره ثابت، تاریخچهٔ append-only؛ ابطال: نهایی، با دلیل.

## تصمیم‌های فنی
- `proformaValidUntil` ورودی است، چون محل `ValidUntil` (A-1) تصمیم نشده و Proforma آن را ندارد.
- فیلدهای قابل‌اصلاح تصمیم نشده؛ اصلاحیه فقط خلاصه و دلیل متنی ثبت می‌کند.
- ابطال، Proforma را آزاد نمی‌کند و قفل کالا را باز نمی‌کند (تصمیم‌نشده؛ محافظه‌کارانه).
- سقف ثبت‌سفارش‌های جاری هر پرونده اکنون در `TryCreate` اعمال می‌شود (`ImportCaseCurrentOrderRegistrationCap`؛ PR جداگانهٔ سقف)؛ ثبت دوم در سقف ۱ با `CurrentRegistrationCapReached` رد می‌شود.
- آستانه‌های OD-010 مدل نشد و حدس زده نشد.

## بررسی و آزمون
| فرمان | نتیجه واقعی |
|---|---|
| `dotnet build Template.sln --no-restore -c Release` (SDK 10.0.404) | موفق |
| `--filter-class "*TradeOrderRegistrationTests*"` | ۴۹ اجرا، ۴۹ موفق، ۰ ناموفق، ۰ Skip |
| `--filter-class "*Trade*"` | ۷۴۶ اجرا، ۷۱۴ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server؛ اجرا نشدند) |
| `--filter-class "*LegacyTenantIdEntityContract*"` | ۳ اجرا، ۳ موفق |

## ریسک‌ها و باقی‌مانده
- یکتایی و یک‌به‌یک در پایگاه‌داده، تراکنش هم‌زمان ثبت‌سفارش + قفل پرونده: Blocked (Persistence، G0/G4/G5/D-121).
- OD-010، A-1، N-1 و تصمیم اثر ابطال: منتظر مالک.
