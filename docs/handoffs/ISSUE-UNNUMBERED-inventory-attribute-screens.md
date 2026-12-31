# تحویل وظیفه — ISSUE-UNNUMBERED-inventory-attribute-screens

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-30
- **وضعیت:** ناقص (موارد باقی‌مانده پایین آمده است)

## هدف و معیارهای پذیرش
- [x] فهرست، فرم، نمای تمام درختی، چاپ، Excel و منوی «تعریف ویژگی کالا»
- [ ] تطابق کامل با پیش‌نمایش (انحراف‌ها در D-181)

## خلاصه تغییرات
- کلاینت: پوشهٔ `ClientApp/src/features/inventory/attribute/`، مسیرها، منو و مجوزها.
- سرور: `export`، `import-template`، `import`، چیدمان ستون، قالب چاپ و صفحه‌های فهرست دسترسی.
- فهرست مشترک دو گزینهٔ `defaultView` و `noStatusReason` گرفت.

## تصمیم‌های فنی
- D-181. Migration و وابستگی تازه‌ای ندارد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق | ۰ خطا |
| `dotnet test` پروژهٔ `Template.Tests` با SQL Server آزمایشی | ۳۴۳۹ اجرا، ۳۴۰۹ موفق، ۰ ناموفق، ۳۰ ردشده | |
| `Licensing.Contracts.Tests` | ۴۹۳ موفق | |
| `Vendor.Host.Tests` | ۱۷۵۴ کل، ۱۳۸۷ موفق، ۲۲ ناموفق، ۳۴۵ ردشده | این تغییر کد Vendor را دست نمی‌زند؛ دست‌کم ۴ خطا به متغیر محیطی نیاز دارد؛ علت بقیه بررسی نشد؛ مرجع CI است |
| `npm run typecheck` | موفق | |
| `npx vitest run` | ۱۷۸۰ اجرا، ۱۷۷۷ موفق، ۳ ناموفق | همان ۳ تست CSV در SecurityAudit که محلی و پیش از این تغییر هم ناموفق‌اند |
| `npm run build` و `npm run check:offline` | موفق | |
| `python3 scripts/check_static_assets.py` | موفق | |
| مشاهده در مرورگر، چاپگر واقعی، بازبینی مستقل | اجرا نشده | |

## امنیت، داده و سازگاری
- همهٔ مسیرهای تازه با مجوز `inventory.attributes.*`، ماژول انبار و context تأییدشدهٔ سرور؛ نوشتن‌ها با Anti-forgery و نسخهٔ ردیف.

## ریسک‌ها و کارهای باقی‌مانده
- موارد انحراف D-181؛ ممنوعیت حذف مقدار به‌کاررفته در کالا پس از ساخت فرم کالا.

## شناسه‌های Git
- Branch: `feature/inventory-attributes-ui` (روی `feature/inventory-attributes`)
