# توقف فروش گروهی و منوی راست‌کلیک کالا

## تغییرات
- `Server/Api/Inventory/GoodsStockEndpoints.cs`، `GoodsItemEndpoints.cs`، `goods/saleStopDialog.tsx`، `goods/itemMenu.ts`، `GoodsPage.tsx`، `GoodsTreePage.tsx`، `GoodsForm.tsx`.
- بدون تغییر schema و بدون مایگریشن.

## آزمون‌ها
- اجراشده: `InventoryGoodsItemHttpTests` روی SQL Server یک‌بارمصرف ۲۷ اجرا، ۲۷ موفق. Client کامل ۱۸۸۴ اجرا، ۱۸۸۱ موفق، ۳ ناموفق (خروجی CSV ممیزی امنیت، پیش از این تغییر هم ناموفق). typecheck، build، check:offline، check_static_assets موفق.
- اجرانشده: کل مجموعهٔ .NET محلی، e2e محلی، دیدن در مرورگر، پیمایش با صفحه‌کلید، بازبینی مستقل.
