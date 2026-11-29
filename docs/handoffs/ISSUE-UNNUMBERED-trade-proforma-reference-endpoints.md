# تحویل وظیفه — ISSUE-UNNUMBERED-trade-proforma-reference-endpoints

- **Issue:** `UNNUMBERED` (مرتبط با #397؛ `TRADE_STATUS_MATRIX.md` بخش ۶ بند ۴)
- **Agent/مسئول:** Claude (Lead)
- **تاریخ:** 2026-11-29
- **وضعیت:** انجام‌شده
- **مبنا:** `main@e20e02e1`

## هدف و معیارهای پذیرش
کاتالوگ ارز، Incoterm و روش پرداخت در `TradeReferenceData` وجود داشت ولی Endpoint نداشت (ماتریس بخش ۲.۲). فرم آیندهٔ Proforma و طراحی API آن به این سه کاتالوگ نیاز دارد (D-123 بندهای ۷، ۸، ۹).
- [x] سه Endpoint فقط‌خواندنی پشت Gate واقعی Trade با مجوز `trade.form.proforma.view`.
- [x] بدون مجوز: 401 برای ناشناس، 403 `trade_forbidden` بدون `proforma.view` حتی با مجوزهای دیگر Trade.
- [x] محتوا دقیقاً همان کاتالوگ: ۱۱ قاعدهٔ ICC 2020 با `seaOnly` درست، پنج روش پرداخت، همهٔ ارزها با `minorUnits`.
- [x] Query String نمی‌تواند کاتالوگ را فیلتر یا scope کند.

## خلاصه تغییرات
- `Server/Api/Trade/TradeReferenceEndpoints.cs`: سه Route جدید. ارزها به ترتیب کد (Ordinal، مثل کشورها و واحدها). Incoterm و روش پرداخت به ترتیب کاتالوگ، چون ترتیب ICC (همهٔ روش‌های حمل، سپس فقط دریایی) معنا دارد و درون‌کد و قطعی است.
- `tests/Template.Tests/Integration/TradeProformaReferenceHttpTests.cs`: ۷ تست (Metadata، 401، 403، محتوا، Query جعلی).
- `docs/TRADE_MODULE.md`: قرارداد API.

## تصمیم‌های فنی
- مجوز `trade.form.proforma.view` انتخاب شد، چون مصرف‌کنندهٔ این سه کاتالوگ فقط فرم Proforma است (D-123). اگر مالک مجوز دیگری بخواهد، فقط همین سه خط تغییر می‌کند.
- `AllowedIncoterms` شرکت اعمال نشده است، چون پروفایل فعالیت (S3-1) محل ذخیره ندارد. پس از Persistence، فیلتر شرکت سمت سرور اضافه می‌شود.
- هیچ کلاینت React اضافه نشد. فرم Proforma هنوز مجاز نیست و ساختن Hook بدون مصرف‌کننده کد مرده است.

## بررسی و آزمون
| فرمان | نتیجه واقعی |
|---|---|
| `dotnet build Template.sln --no-restore -c Release` (SDK 10.0.404) | موفق، ۰ خطا |
| `dotnet test ... --filter-class "*TradeProformaReferenceHttpTests*"` | ۷ اجرا، ۷ موفق، ۰ ناموفق، ۰ Skip (InMemory؛ جدول Trade خوانده نمی‌شود) |
| `dotnet test ... --filter-class "*Trade*"` | ۵۷۷ اجرا: ۵۴۵ موفق، ۰ ناموفق، ۳۲ Skip (همه SQL Server؛ اجرا نشدند) |
| تست‌های عمومی Gate (`TradeEndpointGateTests`) | جزو اجرای بالا؛ Routeهای جدید خودکار پوشش داده می‌شوند |
| ClientApp و E2E | اجرا نشد؛ تغییر کلاینت ندارد |

## امنیت، داده و سازگاری
- فقط GET، بدون Anti-forgery لازم، بدون داده شرکت، بدون Schema یا Migration. پاسخ `no-store` دارد (همان Gate).

## ریسک‌ها و کارهای باقی‌مانده
- فیلتر `AllowedIncoterms` شرکت پس از Persistence پروفایل.
- مصرف در فرم Proforma پس از بسته شدن گیت‌ها.

## شناسه‌های Git
- Branch: `feat/trade-proforma-reference-endpoints` (Base: `main`)
