# تحویل: ادغام #1104 تا #1111 و #1113 تا #1123 روی main

- شاخه: `feature/inventory-goods-extras-main`؛ مبنا: سر `feature/inventory-goods-gaps` (#1123) ادغام‌شده با `main`.
- محتوا: کار کالا از دریافت Excel تا ناتمام‌ها (گزارش‌ها، ارتباط‌ها، ارز، حساب تفصیلی، توقف فروش، گفتگو، چیدمان تب‌ها و …).
- تعارض‌ها: `GoodsForm` (نوع تب‌ها)، `GoodsTreePage` (خطوط درخت همراه با `aria-level` از یک)، `files.tsx` (حفظ تصویر کوچک و خطای خواندن)، `patterns.tsx`، `storage.css`، `Goods.test.tsx`.
- تطبیق با main: مسیر `features/print`، `periodId` در گزارش‌های چاپ، کلید چیدمان `goods-relations` و `goods-currencies`، تست‌های شناسهٔ مالیاتی با `LinkCombo`.
- بررسی‌نشده محلی: تست‌های SQL Server و مرور دستی در مرورگر.
