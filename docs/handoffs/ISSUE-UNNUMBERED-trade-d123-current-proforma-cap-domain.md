# تحویل وظیفه — ISSUE-UNNUMBERED-trade-d123-current-proforma-cap-domain

- **Issue:** `UNNUMBERED` (ادامهٔ D-123 بند ۱۲؛ مرتبط با #397)
- **Agent/مسئول:** Claude (Lead)
- **تاریخ:** 2026-11-29
- **وضعیت:** انجام‌شده (فقط Domain خالص، بدون Schema)
- **مبنا:** `main@e20e02e1`

## هدف و معیارهای پذیرش
کنترل سقف Proformaهای جاری پرونده (`MaxCurrentProformasPerCase`، D-086 بند ۱ و ۳.۱) و قاعدهٔ تمدید Proforma منقضی (D-123 بندهای ۵ و ۱۲) در `TRADE_STATUS_MATRIX.md` بخش ۸ `NotImplemented` ثبت شده بود. این PR تصمیم خالص آن را می‌سازد.
- [x] با سقف ۱، تمدید A منقضی وقتی B جاری است رد می‌شود؛ پس از خروج B از شمارش پذیرفته می‌شود؛ با سقف ۲ و یک جاری دیگر پذیرفته می‌شود (معیار ۷ D-123).
- [x] تأیید دوم و دلیل معتبر سقف را دور نمی‌زند؛ نبود سقف یا شمارش قابل اتکا ⇒ رد (fail-closed) (معیار ۸).
- [x] تصمیم فقط به تاریخ‌ها، سقف و شمارش وابسته است، پس Revision که `ValidUntil` منقضی را به آینده می‌برد همان پاسخ را می‌گیرد (بند ۱۲، «راه دورزدن ندارد»).
- [ ] معیار ۹ (هم‌زمانی روی SQL Server): **NotRun**؛ به Persistence نیاز دارد که با G0/G4/G5 و D-121 مسدود است.

## خلاصه تغییرات
- `ImportCaseCurrentProformaCap.TryAdmitOneMore(cap, count)`: آیا یک Proforma جاری دیگر در پرونده جا دارد. همین برای ساخت Proforma جدید جاری هم به کار می‌رود (D-086 بند ۳.۱).
- `ImportCaseCurrentProformaCap.TryAllowValidityChange(previous, new, utcNow, cap, count)`: فقط تغییری که Proforma منقضی را دوباره جاری کند جای خالی می‌خواهد. تمدید Proforma جاری یا تغییری که آن را منقضی نگه دارد شمارش را بزرگ نمی‌کند.
- نتیجه‌ها با enum ماشین‌خوان (`CapUnavailable`، `CountUnavailable`، `CapReached`) برمی‌گردند و ورودی کاربر را بازتاب نمی‌دهند.

## فایل‌های مهم تغییرکرده
- `Modules/Trade/Trade.Application/Proformas/ImportCaseCurrentProformaCap.cs` — تصمیم خالص.
- `tests/Template.Tests/TradeImportCaseCurrentProformaCapTests.cs` — ۲۷ تست.
- `docs/TRADE_STATUS_MATRIX.md` — بخش ۹ (یادداشت تاریخ‌دار؛ متن قبلی حفظ شد).
- `docs/WORK_LOG.md` — ورودی انتهایی.

## تصمیم‌های فنی
- تصمیم کسب‌وکاری تازه‌ای گرفته نشد. دو تفسیر فنی Lead، هر دو محافظه‌کارانه:
  1. سقف منفی یا نامعلوم = `CapUnavailable` (رد). سقف صفر رد طبیعی دارد (`CapReached`). معنای کسب‌وکاری «سقف صفر» تصمیم نشده است.
  2. کنترل fail-closed فقط وقتی اجرا می‌شود که تغییر شمارش جاری را بزرگ کند. تمدید Proforma جاری نیازی به خواندن سقف ندارد، چون بند ۱۲ فقط بازگشت Proforma منقضی را محدود می‌کند.
- کوتاه‌کردن تاریخ (A-2) اینجا مجاز یا ممنوع نمی‌شود؛ این کلاس فقط اثر بر سقف را می‌سنجد.
- سازوکار تراکنش و قفل (معیار ۹) در طراحی Persistence S3-3 تعیین می‌شود.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build tests/Template.Tests/Template.Tests.csproj --no-restore -c Release` (SDK 10.0.404) | موفق | ۰ خطا |
| `dotnet test --project tests/Template.Tests --no-build -c Release --filter-class "*TradeImportCaseCurrentProformaCapTests*"` | موفق | ۲۷ اجرا، ۲۷ موفق، ۰ ناموفق، ۰ Skip (پس از بازبینی) |
| `dotnet test ... --filter-class "*Trade*"` | موفق | ۵۹۷ اجرا: ۵۶۵ موفق، ۰ ناموفق، ۳۲ Skip (همه SQL Server؛ در این محیط SQL Server نبود و **اجرا نشدند**) |
| کل `Template.sln`، ClientApp، E2E | اجرا نشد | تغییر فقط در Trade.Application و تست آن است؛ CI اجرا می‌کند |

TDD: تست و پیاده‌سازی در یک گام نوشته شدند؛ ادعای قرمز-سپس-سبز نمی‌شود.

## امنیت، داده و سازگاری
- بدون Schema، Migration، API، UI یا تغییر مجوز. Domain به Persistence وصل نشد (N-4 گزینهٔ ۱).
- fail-closed: نامعلوم بودن سقف یا شمارش هرگز به معنای «مجاز» نیست.

## ریسک‌ها و کارهای باقی‌مانده
- معیار ۹ D-123 (هم‌زمانی) تا Persistence باز است: `NotRun`.
- A-1، A-2، نقش تأییدکنندهٔ دوم و فهرست رویدادهای سررسید همچنان `NeedsApproval` هستند.

## بازبینی مستقل Lead (2026-11-29، پس از ایجاد PR)
- نام `CountUnchanged` برای کوتاه‌کردن تاریخ به گذشته نادرست بود، چون آنجا شمارش کم می‌شود. به `CountDoesNotGrow` تغییر کرد. رفتار تغییری نکرد.
- سه تست Regression اضافه شد: مرز نیمه‌شب تهران در برابر روز UTC (20:29:59 و 20:30:00 UTC)، و کوتاه‌کردن Proforma جاری به گذشته که هرگز جای خالی نمی‌خواهد (مجاز بودن خودِ کوتاه‌کردن A-2 است و اینجا تصمیم نمی‌شود).
- با #817 (D-123 بند ۱۲) و #819 (`ProformaValidity`، `TradeSecondApproval`) تناقضی دیده نشد.

## شناسه‌های Git
- Branch: `feat/trade-d123-current-proforma-cap` (Base: `main`)
- Commit / PR: در توضیح PR
