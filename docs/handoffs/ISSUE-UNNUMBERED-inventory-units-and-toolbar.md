# تحویل وظیفه — ISSUE-UNNUMBERED-inventory-units-and-toolbar

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-25
- **وضعیت:** انجام‌شده (محلی؛ Push و PR منتظر اجازهٔ مالک)

## هدف و معیارهای پذیرش
- [x] نوار ابزار رنگی با ترتیب یکسان در فهرست‌ها و فرم‌های مرکز نگهداری، انبار و واحد سنجش
- [x] افزودن، حذف و جستجوی ردیف داخل جدول فرم و جلوگیری از بستن تب با ردیف ناقص
- [x] فهرست، فرم، چاپ و Excel واحد سنجش با جدول، Migration، API و مجوزها

## خلاصه تغییرات
- `Toolbar.tsx` و `toolbar.svg`، `EditGrid.tsx`، پوشهٔ `features/inventory/unit`
- `Domain/Inventory/UnitOfMeasure.cs`، `UnitEndpoints.cs`، Migration `AddUnitsOfMeasure`
- `useFormGuard`: ورودی `blockedMessage`

## تصمیم‌های فنی
- D-167

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet test Template.sln -c Release` (SQL Server موقت) | ۳۷۰۵ آزمون: ۳۶۷۵ موفق، ۰ ناموفق، ۳۰ ردشده | |
| `npm run typecheck` | موفق | |
| `npm test` | ۱۶۷۹ آزمون: ۱۶۷۶ موفق، ۳ ناموفق | ۳ خروجی CSV ممیزی امنیت؛ روی `bcada1e` هم ناموفق |
| `npm run build`، `npm run check:offline` | موفق | |
| `python3 scripts/check_static_assets.py` | موفق | |
| نگهبان‌های Migration و `has-pending-model-changes` | موفق | |
| نمایش در Chromium با پاسخ ساختگی API | بررسی شد | فهرست و فرم؛ با سرور واقعی اجرا نشد |

## امنیت، داده و سازگاری
- مجوزهای تازه `inventory.units.*`؛ داده محدود به Tenant، شرکت و دورهٔ مالی.

## ریسک‌ها و کارهای باقی‌مانده
- فرم‌های غیرانبار (بازرگانی، منابع انسانی و دیگر) هنوز به نوار ابزار مشترک منتقل نشده‌اند.
- جدول جایگاه ستون کد ذخیره‌شونده ندارد (فقط شمارهٔ ردیف)؛ جدول انبارِ مرکز ستون وضعیت ندارد.
- آزمون E2E مرورگر برای این صفحه‌ها اجرا نشد.

## شناسه‌های Git
- Branch: `feat/inventory-units-and-toolbar`
- Commit: `69fe996`، `e66948e`، `1f4d871`، `e953876` و Commit مستندات
- Pull Request: هنوز ساخته نشده
