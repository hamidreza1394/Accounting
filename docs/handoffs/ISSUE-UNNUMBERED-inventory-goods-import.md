# دریافت کالا از Excel (مرحلهٔ ۱۰)

## هدف
ورود گروهی کالا از Excel در تب جدا، با فایل نمونه و بررسی پیش از ثبت (D-192).

## تغییرها
- `Server/Api/Inventory/GoodsImportEndpoints.cs`: `GET /api/v1/inventory/goods/import-template` و `POST /api/v1/inventory/goods/import` با `preview` و `skip`.
- `ClientApp/src/features/inventory/goods/GoodsImportPage.tsx` و مسیر `/inventory/goods/import`.
- دکمهٔ ورود در نوار ابزار فهرست کالا (`importPage` در `RecordList`).
- Migration ندارد.

## نتیجهٔ آزمون‌ها
- آزمون‌های `InventoryGoods` با SQL Server آزمایشی: ۲۳ اجرا، ۲۳ موفق.
- `typecheck`، `build`، `check:offline`، `check_static_assets` و `generate_migrations.py --check` موفق.
- `npm test`: ۱۸۰۰ اجرا، ۱۷۹۷ موفق، ۳ ناموفق (خروجی CSV گزارش امنیتی؛ پیش از این تغییر هم روی شاخهٔ پایه ناموفق بود).
- مرورگر: نمایش صفحه در عرض ۳۶۰ و ۱۲۸۰ با API ساختگی، پیش از آخرین جابه‌جایی ستون نتیجه.
- اجرا نشده: کل مجموعهٔ آزمون .NET، e2e، پیمایش با صفحه‌کلید، بازبینی مستقل.

## باقی‌مانده
- ورود Excel شناسه مالیاتی هنوز صفحهٔ جدا ندارد.
- ستون‌های بیشتر پیش‌نمایش (مشخصهٔ فنی مفصل) و سقف ۲۰۰۰ ردیف پیاده نشده است.
