# برش، بزرگ‌نمایی و روشنایی تصویر کالا و نسخهٔ بندانگشتی

## تغییرات
- `goods/pictureEdit.ts`، `goods/PictureEditor.tsx`، `goods/files.tsx`، `storage.css`.
- `EmployeePhotoCompressor.Compress` پارامتر `maxSide` گرفت؛ `GoodsFileEndpoints` پارامتر `thumb`.

## آزمون‌ها
- اجراشده: سرور `InventoryGoods` ۳۰ موفق از ۳۰؛ Client ۱۸۱۹ اجرا، ۱۸۱۶ موفق، ۳ ناموفق (آزمون‌های خروجی CSV که پیش از این تغییر هم ناموفق بودند)؛ typecheck، build، check:offline و check_static_assets موفق؛ ترسیم روی canvas در Chromium (چرخش، آینه، برش، روشنایی) موفق.
- اجرانشده: کل آزمون‌های .NET در محیط محلی، e2e، دیدن صفحهٔ ویرایشگر داخل برنامه، پیمایش با صفحه‌کلید، بازبینی مستقل.
