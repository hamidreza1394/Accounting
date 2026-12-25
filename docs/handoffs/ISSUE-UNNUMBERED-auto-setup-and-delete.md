# تحویل وظیفه — ISSUE-UNNUMBERED-auto-setup-and-delete

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-25
- **وضعیت:** ناقص (مورد Trust در بخش ریسک‌ها)

## هدف و معیارهای پذیرش
- [x] نصب سریع بدون تنظیم دستی Vendor از مرحلهٔ «تعریف خودکار شرکت» عبور کند.
- [x] فعال‌سازی نخست بدون ورود اپراتور نصب باز باشد.
- [x] مشتریِ دارای قفل صادرشده قابل حذف باشد.

## خلاصه تغییرات
- تصمیم‌ها و مرزهای امنیتی در D-169 ثبت شده‌اند.
- نصب سریع نام کاربری غیرلاتین مدیر را پیش از ساخت هر رکورد رد می‌کند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| Vendor.Host.Tests: Provisioning، Revocation، V3SubjectEntitlement | موفق | 312 پاس، 0 شکست، 4 ردشده |
| Vendor.Host.Tests: CustomerDelete، CustomerMutation، Gate | موفق (پس از اصلاح شمارش Audit) | 68 از 68 |
| Template.Tests: FirstActivation | موفق | 64 از 64 |
| `npx vitest run` در Vendor.Web | موفق | 721 از 721 |
| `npm run build` در Vendor.Web | موفق | |
| `python3 scripts/check_static_assets.py` | موفق | |
| کل `dotnet test`، آزمون ClientApp، رفتار Windows و E2E | اجرا نشده | |

## امنیت، داده و سازگاری
- فعال‌سازی ناشناس به‌صورت پیش‌فرض روشن است (فقط Loopback). حذف مشتری برگشت‌پذیر نیست. بدون Migration.

## ریسک‌ها و کارهای باقی‌مانده
- Vendor فایل `vendor-trust.json` تولید نمی‌کند؛ برنامهٔ مشتریِ اجراشده از کد ممکن است امضای فایل فعال‌سازی را نپذیرد.
- پنجرهٔ ۱۴روزهٔ نصاب ویندوز برقرار است.
- Assetهای `wwwroot` با PR #1052 تداخل دارند و پس از مرج هرکدام باید دوباره ساخته شوند.

## شناسه‌های Git
- Branch: `claude/vendor-auto-setup-and-delete`
