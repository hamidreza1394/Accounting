# Trade — بررسی یکپارچگی پرونده، پروفرم و ثبت‌سفارش (Domain خالص)

- **پایه:** شاخهٔ `feat/trade-order-registration-replacement` (#834). Merge فقط با مجوز مالک و پس از زنجیرهٔ #828 → #829 → #830 → #831 → #834.
- **افزوده:** `Trade.Domain/ImportCases/ImportCaseIntegrity.cs` (+ `TradeDomainTestData` و ۲۰ تست).
- **رفتار:** `Verify(importCase, proformas, registrations)` همهٔ تخلف‌ها را به‌ترتیب ثابت برمی‌گرداند؛ لیست خالی یعنی سازگار. ورودی null یا عنصر null ← فقط `InputsMissing`. هیچ حالتی تغییر نمی‌کند.
- **عمداً بررسی نمی‌شود:** تعداد در برابر سقف (D-124: کاهش سقف پروفایل نباید پرونده را خراب جلوه دهد)، سقف Proforma جاری (A-1)، وضعیت پرونده (OD-001..004).
- **وابسته به Persistence نیست.** هنگام ساخت مخزن (پس از G0/G4/G5/D-121) باید پس از بارگذاری سه مجموعه صدا زده شود.
- **آزمون:** Trade ۸۱۹ اجرا / ۷۸۷ موفق / ۰ ناموفق / ۳۲ Skip (SQL Server).
