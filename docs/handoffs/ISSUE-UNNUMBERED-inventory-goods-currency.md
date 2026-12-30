# اطلاعات ارزی کالا

## تغییرها
- `InventoryGoodsStock.Currency` و بررسی پیوند ارز در `GoodsStockEndpoints`.
- زبانهٔ «اطلاعات ارزی» (`ClientApp/src/features/inventory/goods/currency.tsx`).

## نتیجهٔ آزمون‌ها
- `InventoryGoods` با SQL Server آزمایشی: ۲۴ اجرا، ۲۴ موفق.
- `npm test`: ۱۸۰۲ اجرا، ۱۷۹۹ موفق، ۳ ناموفقِ از پیش موجود (خروجی CSV گزارش امنیتی).
- `typecheck`، `build`، `check:offline` موفق.
- اجرا نشده: کل آزمون .NET، e2e، نمایش در مرورگر، صفحه‌کلید، بازبینی مستقل.

## باقی‌مانده
- چاپ و خروجی ارزها، فهرست «کالاهای دارای این ارز» و ظاهر کارت‌های رنگی پیش‌نمایش.
