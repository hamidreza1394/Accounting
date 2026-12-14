# تحویل وظیفه — ISSUE-UNNUMBERED-trade-party-http-security-tests

- **Issue:** `UNNUMBERED` (یافتهٔ S-4 در `TRADE_STATUS_MATRIX.md`)
- **Agent/مسئول:** Claude (Lead)؛ بازبینی مستقل: `code-reviewer`
- **تاریخ:** 2026-11-29
- **وضعیت:** انجام‌شده (فقط تست؛ بدون تغییر کد تولیدی)

## هدف و معیارهای پذیرش
- [x] برای Party همان پوشش امنیتی HTTP که #820 برای Product افزود: Company فقط از Context معتبر سمت سرور، در هر درخواست دوباره بررسی می‌شود، و هیچ شناسهٔ ارسالی کلاینت (Query، Header، Body) درخواست را به Company دیگر نمی‌برد.
- [x] تست منفی برای Company دیگر و دسترسی غیرمجاز.
- [x] پاسخ خطا فقط شامل فیلدهای مجاز problem document و کد ماشینی ثابت.
- [x] بدون تغییر رفتار، Schema، Migration یا API.

## خلاصه تغییرات
فایل جدید `tests/Template.Tests/Integration/TradePartyHttpSecurityTests.cs` با ۹ تست:
- **بدون نیاز به دادهٔ Trade (InMemory و SQL Server):** لغو عضویت پس از انتخاب ⇒ 409 روی همهٔ مسیرها؛ Cookie دستکاری‌شدهٔ Context ⇒ 409؛ مجوز از Company انتخاب‌شده (نه عضویت دیگر)؛ انتخاب Company بدون عضویت ⇒ 404 و ماندن روی Company خود؛ Allow-list فیلدهای پاسخ خطا؛ شناسهٔ غیر GUID ⇒ بدون مسیر.
- **SQL Server:** یک کاربر در دو Company فقط دادهٔ Company انتخاب‌شده را می‌بیند و تغییر می‌دهد؛ `tenantId`/`companyId` جعلی در Query، Header و Body نادیده گرفته می‌شود؛ حذف مجوز از نقش در میانهٔ نشست در درخواست بعدی اعمال می‌شود.

## فایل‌های مهم تغییرکرده
- `tests/Template.Tests/Integration/TradePartyHttpSecurityTests.cs` — جدید
- `docs/TRADE_STATUS_MATRIX.md` — یادداشت تاریخ‌دار روی S-4
- `docs/WORK_LOG.md` — ورودی انتهایی

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد. فایل جدا از `TradePartyHttpTests` است تا ساختار با Product (#820) یکسان بماند. Helperهای موجود (`TradeHttp.SeedCompanyForUserAsync` از #820) دوباره استفاده شدند و Helper تکراری ساخته نشد.
- رویکرد TDD: این‌ها تست مشخصه‌سازی رفتار موجودند. چون رفتار تولیدی تغییر نمی‌کند، مرحلهٔ «قرمز» ندارند. هر تست رد، کنترل مثبت (`/capabilities` یا درخواست موفق قبل یا بعد) دارد تا رد از تغییر تحت آزمون باشد، نه از گیتی که همیشه رد می‌کند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق | ۰ خطا |
| `TradePartyHttpSecurityTests` روی SQL Server 2022 واقعی | موفق | ۹ اجرا، ۹ موفق، ۰ ناموفق، ۰ Skip |
| همان کلاس بدون SQL Server (InMemory) | موفق | ۹ اجرا: ۶ موفق، ۳ Skip (فقط تست‌های SQL) |
| `dotnet test Template.sln --no-build -c Release` با `FARANOU_REQUIRE_SQLSERVER=1` (Container تازه) | موفق | ۱۸۵۱: ۱۸۴۱ موفق، ۰ ناموفق، ۱۰ Skip (همه Windows CNG/TPM یا مجوز root؛ هیچ‌کدام SQL نیست) |
| `python3 scripts/check_static_assets.py` | موفق | |
| ClientApp و E2E | اجرا نشد | ClientApp تغییر نکرده است. E2E در CI |

**یادداشت محیطی:** اولین اجرای کامل روی یک Container که قبلاً استفاده شده بود ۱۲ شکست نامرتبط داد (`Cannot open database "FaranouTests"... Login failed`). همان کلاس‌ها بدون فایل جدید هم شکست خوردند و روی Container تازه همه سبز شدند. بنابراین علت، وضعیت باقی‌ماندهٔ Container محلی بود، نه این تغییر.

**بازبینی مستقل (`code-reviewer`):** یافتهٔ مهم نداشت. یک یافتهٔ جزئی اعمال شد: PUT روی ردیف Company دیگر با `RowVersion` واقعی همان ردیف فرستاده می‌شود، تا 404 فقط از محدودهٔ Company بیاید و نه از کنترل هم‌زمانی. یافتهٔ دیگر (Dispose نشدن پاسخ‌ها در Helper) هم‌سبک فایل Product است و تغییر داده نشد. پس از این اصلاح، `TradePartyHttpSecurityTests` و `TradePartyHttpTests` با هم سه بار اجرا شدند. یک اجرا ۲۶ شکست ۰ میلی‌ثانیه‌ای در Fixture کلاس قدیمی `TradePartyHttpTests` داشت. دو اجرای بعدی ۳۵ از ۳۵ موفق بودند. این ناپایداری محیطی ثبت شد و علتش در این PR بررسی نشد.

## امنیت، داده و سازگاری
- بدون تغییر کد تولیدی، احراز هویت، مجوز، Schema یا Migration. ستون Legacy `TenantId` (به‌معنای Company) فقط خوانده می‌شود و Tenant واقعی فرض نشده است (D-087، D-120).

## ریسک‌ها و کارهای باقی‌مانده
- تست دو-Tenant واقعی تا پیاده‌سازی Tenant در Core (G0، G4، G5، G6) مسدود است.
- E2E مرورگری Party و Product: NotImplemented.

## شناسه‌های Git
- Branch: `test/trade-party-http-security` (از `main@df94ed3`)
- Commit / PR: در گزارش نهایی
