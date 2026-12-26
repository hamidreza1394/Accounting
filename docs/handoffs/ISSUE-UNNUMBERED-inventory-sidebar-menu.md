# تحویل: ساختار منوی «انبار و حسابداری انبار» در سایدبار

- Issue: UNNUMBERED
- شاخه: `feat/inventory-sidebar-menu` (پایه: `bcada1e`)

## خلاصه
منوی انبار طبق تصویر ارسالی مالک چیده شد: «اطلاعات پایه» ← «فهرست‌ها» و زیر آن گزینه‌های معرفی/تعریف.
«اطلاعات پایه» و «فهرست‌ها» بسته‌اند و فقط با انتخاب کاربر باز می‌شوند. گزینه‌های بدون صفحه غیرفعال و با برچسب «به‌زودی» هستند.
«تعریف بخش‌ها» و «تنظیمات انبار، کالا و ویژگی» حفظ شدند و «کالا و انبارها» حذف شد.

## فایل‌ها
- `ClientApp/src/components/shell/AppSidebar.tsx`
- `ClientApp/src/components/shell/NestedNavSections.tsx` (ویژگی `sectionFolded` و `subsectionFolded`)
- `ClientApp/src/components/shell/AppSidebarInventory.test.tsx`

## نتایج تست (Node 22.24.0؛ CI از Node 24 استفاده می‌کند)
- اجراشده: `npm run typecheck`، `npm test`، `npm run build`، `npm run check:offline`
- موفق: typecheck، build، check:offline و 1666 تست از 1669
- ناموفق: 3 تست خروجی CSV گزارش امنیت (خطای `object.stream is not a function`)؛ بدون این تغییر هم رخ می‌دهد
- اجرانشده: تست‌های .NET (کد سرور تغییر نکرده) و CI

## کارهای باقی‌مانده
صفحه‌های گزینه‌های «به‌زودی».
