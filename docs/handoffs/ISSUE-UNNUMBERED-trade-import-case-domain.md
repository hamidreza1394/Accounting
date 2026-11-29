# تحویل وظیفه — ISSUE-UNNUMBERED-trade-import-case-domain

- **Issue:** `UNNUMBERED` (S3-2؛ مرتبط با #397)
- **Agent/مسئول:** Claude (Lead)
- **تاریخ:** 2026-11-29
- **وضعیت:** انجام‌شده (Domain خالص، بدون EF و Schema)
- **مبنا:** `main@372b4378`

## هدف و معیارهای پذیرش
- [x] پرونده با `TenantId` و `CompanyId` مستقل، شمارهٔ `TradeDocumentNumber`، نسخهٔ پروفایل و سقف کالای همان نسخه (D-086 بند ۱، D-123 بند ۱۱).
- [x] افزودن، تعویض و حذف کالا با دلیل الزامی و رویداد append-only شامل کالای قبلی و جدید، کاربر و زمان (D-086 بند ۴).
- [x] قفل کالا پس از دریافت شمارهٔ ثبت‌سفارش؛ هر تغییر بعدی `ItemsLocked` (D-086 بند ۴).
- [x] پروندهٔ جایگزین با ارجاع به پروندهٔ قبلی، دلیل و ارجاع مدرک؛ پروندهٔ قبلی دست نمی‌خورد (D-080 P-1، D-123 بند ۱۰).
- [x] کالای شرکت دیگر، کالای تکراری و عبور از سقف رد می‌شود.

## خلاصه تغییرات
- `Modules/Trade/Trade.Domain/ImportCases/ImportCase.cs`: Aggregate و `ImportCaseItem`.
- `Modules/Trade/Trade.Domain/ImportCases/ImportCaseProduct.cs`: Snapshot کد، نام و HS Code کالا با `CompanyId` مالک. ویرایش بعدی کالا پرونده یا تاریخچه را تغییر نمی‌دهد.
- `Modules/Trade/Trade.Domain/ImportCases/ImportCaseItemChange.cs`: رویداد تغییر کالا؛ سازندهٔ عمومی ندارد.
- `tests/Template.Tests/TradeImportCaseTests.cs`: ۵۵ تست مثبت، منفی و مرزی.

## تصمیم‌های فنی (تفسیر محافظه‌کارانهٔ Lead؛ تصمیم کسب‌وکاری تازه نیست)
- یک کالا دو بار در یک پرونده نمی‌آید (`ProductAlreadyOnCase`).
- شمارهٔ ردیف پس از حذف دوباره استفاده نمی‌شود، تا ارجاع تاریخچه یکتا بماند.
- قفل با اولین ثبت‌سفارش ثبت می‌شود؛ فراخوانی برای ثبت‌سفارش بعدی قفل اول را نگه می‌دارد و خطا نمی‌دهد.
- پرونده بدون کالا ساخته می‌شود؛ حداقل تعداد کالا تصمیم نشده است.
- وضعیت پرونده و قواعد بستن (OD-001..OD-004) و قالب مدرک پروندهٔ جایگزین مدل نشده‌اند.
- Entity به EF وصل نیست؛ جدول و Migration تا G0، G4، G5 و D-121 ساخته نمی‌شود.

## بررسی و آزمون
| فرمان | نتیجه واقعی |
|---|---|
| `dotnet build tests/Template.Tests/Template.Tests.csproj --no-restore -c Release` (SDK 10.0.404) | موفق، ۰ خطا |
| `dotnet test ... --filter-class "*TradeImportCaseTests*"` | ۵۵ اجرا، ۵۵ موفق، ۰ ناموفق، ۰ Skip |
| `dotnet test ... --filter-class "*Trade*"` | ۶۵۹ اجرا، ۶۲۷ موفق (پس از ادغام main شامل #825)، ۰ ناموفق، ۳۲ Skip (همه SQL Server؛ اجرا نشدند) |
| `dotnet test ... --filter-class "*LegacyTenantIdEntityContract*"` | ۳ اجرا، ۳ موفق (مدل EF تغییری نکرد) |

## امنیت، داده و سازگاری
- بدون Schema، Migration، API یا UI. `CompanyId` کالا با `CompanyId` پرونده مقایسه می‌شود؛ هر دو باید از Context سمت سرور بیایند.

## ریسک‌ها و کارهای باقی‌مانده
- Persistence، API و UI پرونده: Blocked (G0، G4، G5، D-121).
- اتصال `ImportCaseProduct` به `Product` موجود در لایهٔ Application هنگام Persistence؛ امروز `Product.TenantId` همان Company است (D-120 اجرا نشده).

## شناسه‌های Git
- Branch: `feat/trade-import-case-domain` (Base: `main`)
