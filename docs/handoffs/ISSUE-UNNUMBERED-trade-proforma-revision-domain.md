# تحویل وظیفه — ISSUE-UNNUMBERED-trade-proforma-revision-domain

- **Issue:** `UNNUMBERED` (S3-3؛ مرتبط با #397)
- **Agent/مسئول:** Claude (Lead)
- **تاریخ:** 2026-11-29
- **وضعیت:** انجام‌شده (Domain خالص، بدون EF و Schema)
- **مبنا:** `main@372b4378`

## هدف و معیارهای پذیرش
- [x] Proforma متصل به یک پرونده با فروشندهٔ ثابت؛ فروشندهٔ جدید یعنی Proforma جدید (D-123 بند ۶).
- [x] Revision ۱ هنگام ایجاد؛ هر تغییر شرایط تجاری Revision بعدی با دلیل؛ Revisionهای قبلی دست نمی‌خورند (D-116 بند ۳).
- [x] شرایط برابر Revision نمی‌سازد (`NoCommercialChange`؛ با `ProformaChangeClassifier` موجود).
- [x] یک ارز در هر Revision برای خطوط و برنامهٔ پرداخت (D-123 بند ۷)؛ Incoterm از `CompanyIncotermPolicy` (D-123 بند ۸)؛ تعداد خطوط ≤ سقف پروفایل (D-086 بند ۱)؛ HS Code متفاوت در خطوط (D-116 بند ۱).

## خلاصه تغییرات
- `Modules/Trade/Trade.Domain/Proformas/Proforma.cs`: `Proforma`، `ProformaRevision` (بدون سازندهٔ عمومی) و `ProformaIssue`. Aggregate در لایهٔ Domain است (اصلاح ایراد لایه‌بندی)؛ `PaymentPlan`، `ProformaCommercialTerms` (با `HasSameTermsAs`) و `IIncotermAllowList` هم به Domain منتقل/اضافه شدند و `CompanyIncotermPolicy` در Application آن را پیاده می‌کند. Domain به Application وابسته نیست.
- مالکیت: `Proforma.TryCreate` خودِ `ImportCase` و `ProformaSeller` (PartyId + TenantId + CompanyId) را می‌گیرد و اگر TenantId/CompanyId پرونده یا فروشنده با Proforma برابر نباشد رد می‌کند (`ImportCaseFromAnotherCompany`، `SellerFromAnotherCompany`).
- Revision ذخیره‌شده کپی تغییرناپذیر خطوط را نگه می‌دارد؛ تغییر فهرست فراخواننده اثری ندارد.
- `tests/Template.Tests/TradeProformaTests.cs`: ۴۵ تست.

## تصمیم‌های فنی
- محل `ValidUntil` (A-1) مدل نشد؛ اعتبار، تمدید، تأیید دوم و سقف جاری در کلاس‌های موجود می‌مانند.
- Incoterm خالی پذیرفته می‌شود، چون الزامی بودنش تصمیم نشده است؛ Incoterm موجود حتماً باید در فهرست شرکت باشد. نبود سیاست شرکت fail-closed است.
- ارز باید کد استاندارد کاتالوگ باشد (حروف کوچک پذیرفته نمی‌شود).
- رابطهٔ جمع خطوط با مبلغ نهایی فروشنده بررسی نمی‌شود، چون فرمول تصمیم نشده است.

## بررسی و آزمون
| فرمان | نتیجه واقعی |
|---|---|
| `dotnet build tests/Template.Tests/Template.Tests.csproj --no-restore -c Release` (SDK 10.0.404) | موفق |
| `dotnet test ... --filter-class "*TradeProformaTests*"` | ۴۵ اجرا، ۴۵ موفق، ۰ ناموفق، ۰ Skip |
| `dotnet test ... --filter-class "*Trade*"` | ۷۰۴ اجرا، ۶۷۲ موفق (پس از ادغام main شامل #825)، ۰ ناموفق، ۳۲ Skip (همه SQL Server؛ اجرا نشدند) |

## امنیت، داده و سازگاری
- بدون Schema، Migration، API یا UI؛ به `TradeDbContext` وصل نیست.

## ریسک‌ها و کارهای باقی‌مانده
- A-1، N-1، A-3 و P-5 منتظر تصمیم مالک.
- Persistence و API: Blocked (G0، G4، G5، D-121).

## شناسه‌های Git
- Branch: `feat/trade-proforma-revision-domain` (Base: `main`)
