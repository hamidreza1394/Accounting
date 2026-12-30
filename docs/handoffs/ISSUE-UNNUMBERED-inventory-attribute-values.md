# تحویل وظیفه — ISSUE-UNNUMBERED-inventory-attribute-values

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-30
- **وضعیت:** انجام‌شده (فقط بخش سرور)

## هدف و معیارهای پذیرش
- [x] تعریف، ویرایش، وضعیت، حذف و سوابق مقدارهای ویژگی ساده و درختی طبق تنظیمات کدینگ
- [x] حفظ مقدارها هنگام ذخیرهٔ تنظیمات و ساخت دورهٔ تازه
- [ ] فهرست، فرم، نمای درختی، چاپ و Excel (PR بعدی)

## خلاصه تغییرات
- Migration `AddInventoryAttributeValueDetails` (فقط ستون تازه) و مجوزهای `inventory.attributes.*`
- API زیر `/api/v1/inventory/attributes`

## تصمیم‌های فنی
- D-181.

## امنیت، داده و سازگاری
- شرکت، Tenant و دوره فقط از context سرور؛ Migration روی دیتابیس واقعی اجرا نشده.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق | |
| کنترل‌های Migration، ۳۹ تست ابزار و ۳۹ mutation | موفق | |
| `dotnet test Template.sln -c Release` (SQL Server) | ۳۹۳۰ اجرا، ۳۹۰۰ موفق، ۰ ناموفق، ۳۰ اجرا نشده | |
| تست‌های کلاینت | اجرا نشده | کلاینت تغییر نکرده |

## ریسک‌ها و کارهای باقی‌مانده
- مجوزها تا ساخت صفحه‌ها در منو دیده نمی‌شوند.
- بازبینی مستقل انجام نشده است.

## شناسه‌های Git
- Branch: `feature/inventory-attributes` (روی `feature/inventory-tax-ids`، PR #1085)
