# تحویل وظیفه — UNNUMBERED: تثبیت S3-3 و بخش مجاز S3-4

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude Code (هماهنگ‌کننده و Subagentهای مخزن)
- **تاریخ:** 2026-12-08
- **وضعیت:** بخش مجاز انجام‌شده؛ Persistence/API/UI ثبت‌سفارش `Blocked`

## هدف و معیارهای پذیرش
- [x] بررسی S3-3 و رفع نقص‌های اثبات‌پذیر
- [x] ثبت‌سفارش فقط بر پایهٔ Revision تغییرناپذیر (Domain)
- [x] تست جداسازی دو شرکت و دو Tenant و ردیف ریشهٔ ناسازگار
- [x] بدون جدول، Migration، Endpoint، UI یا مجوز ثبت‌سفارش
- [x] OD-010 مقایسه شد و `Open` ماند

## خلاصه تغییرات
- `OrderRegistration` اکنون Revision پیش‌نویس را رد می‌کند.
- ویرایش و نسخهٔ جدید Proforma پس از 409 راه بازیابی دارند؛ پرونده و فروشنده فقط‌خواندنی‌اند؛ دلیل تغییر اعتبار خالی می‌شود؛ مقایسه با یک نسخه غیرفعال است؛ سرریز موبایل مقایسه اصلاح شد.
- تست‌های SQL Server جداسازی Proforma و ردیف ناسازگار، و HTTP شرکت بدون Tenant.
- به‌روزرسانی وضعیت S3، گیت‌ها، OD-010 و یادداشت D-139.

## تصمیم‌های فنی
- ADR تازه ثبت نشد؛ فقط یادداشت تاریخ‌دار D-139 بر پایهٔ قاعدهٔ مأموریت مالک.
- Timeout قفل پرونده از قبل 409 `trade_proforma_cap_unavailable` است؛ تغییری لازم نبود.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی |
|---|---|
| `dotnet build Template.sln -c Release` | موفق، 0 خطا |
| `dotnet test Template.sln -c Release` با SQL Server 2022 | 2867 اجرا، 2857 موفق، 0 ناموفق، 10 رد شده (پیش از اصلاح‌های بازبینی) |
| `TradeProformaServiceSqlServerTests` پس از اصلاح بازبینی | 80 موفق از 80 |
| `npm run typecheck`، `build`، `check:offline` | موفق |
| `npm test` (Node 22 محلی) | 1435 اجرا، 1432 موفق، 3 ناموفق |
| `check_static_assets.py` | موفق |
| Chromium واقعی، دسکتاپ و 390px، محیط Development | پنج سناریوی Proforma تأیید شد (پیش از اصلاح‌های بازبینی) |

سه شکست `npm test` در خروجی CSV ممیزی امنیتی است (`object.stream is not a function`)، روی کد پایه هم رخ می‌دهد و CI با Node 24 اجرا می‌شود.

## امنیت، داده و سازگاری
- بدون Migration، تغییر Schema، API یا مجوز.
- کنترل لایسنس و فعال‌سازی ماژول در مرورگر آزموده نشد (اجرا در Development).

## ریسک‌ها و کارهای باقی‌مانده
- تصمیم مالک: OD-010؛ مجوز و نقش `order-registration`/تأییدکننده؛ تأیید دوم تمدید اعتبار Draft؛ پذیرش فروشندهٔ غیرفعال (D-083).
- گردش‌کار تأیید دوم `NotImplemented`.
- پیام خطای برنامهٔ پرداخت روی `stages` علت دقیق را نمی‌گوید (Low).
- `ProformaValidityChanges.Sequence` در دیتابیس `DEFAULT 0` دارد که در مدل نیست؛ اصلاح Migration می‌خواهد.
- `HasPermissionForAllCompanyPeriodsAsync` شرکت بدون Tenant را رد نمی‌کند (فراخواننده ندارد).
- ایندکس یکتای کد `Party`/`Product` بدون `TenantId` است.
- «حفظ ویرایش‌های من» همهٔ فیلدهای فرم را نگه می‌دارد، از جمله فیلدی که کاربر دیگر تغییر داده (مثل الگوی `PartyEditor`).
- مشاهدهٔ مرورگر: GUID خام در صفحهٔ جزئیات و بریده‌شدن متن بعضی انتخابگرها.

## شناسه‌های Git
- Branch: `claude/trade-s3-3-hardening-s3-4-domain`
- مبنا: `main@6bb2593a`
- Pull Request: همین PR
