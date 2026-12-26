# گزارش تحویل — UNNUMBERED: دکمه‌های فقط‌آیکون انبارداری

## هدف
حذف توضیح زیر آیکون‌ها در منوهای مرکز نگهداری و انبار و نمایش نام و کلید میانبر با بردن موس (خواست مالک؛ طرح تأیید شد).

## فایل‌ها
`ClientApp/src/features/inventory/storage/{Toolbar.tsx,EditGrid.tsx,storage.css}`، `test/Warehouses.test.tsx`، `docs/{DECISIONS,UI_COMPONENTS,WORK_LOG}.md`.

## تصمیم
D-172.

## آزمون
- `npm test`: ۱۷۱۵ اجرا؛ پیش از اصلاح آزمون `title`، ۴ ناموفق. پس از اصلاح، مجموعهٔ `src/features/inventory` برابر ۱۲۸ از ۱۲۸ موفق. سه خطای خروجی CSV ممیزی امنیت روی `main` هم وجود دارد.
- `npm run typecheck`، `npm run build`، `npm run check:offline`، `check_static_assets.py`: موفق.
- ظاهر در Chromium با صفحهٔ آزمایشی موقت (بدون سرور) بررسی شد.
- اجرا نشد: دستگاه لمسی واقعی؛ آزمون‌های .NET و E2E به‌صورت محلی (در CI اجرا می‌شوند).

## ریسک و باقی‌مانده
حباب دکمهٔ لبهٔ نوار با متن بلند ممکن است در پنجرهٔ باریک از لبه بیرون بزند. دکمهٔ جستجوی جدول داخل فرم میانبر ندارد (در طرح اشتباهاً `Alt+/` آمده بود).
