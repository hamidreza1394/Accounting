# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-automatic-signing

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude Code
- **تاریخ:** 2026-12-22
- **وضعیت:** ناقص (منتظر Vendor CI روی Windows)

## هدف و معیارهای پذیرش
- [ ] صدور لایسنس روی Windows بدون سخت‌افزار و بدون تنظیم دستی امضا (آزمون واقعی Windows اجرا نشده)
- [x] خطای نبود امضا در فرانت واضح نمایش داده شود

## خلاصه تغییرات
- امضای خودکار اختیاری با کلید نرم‌افزاری Windows CNG (D-156).
- پیام فارسی دقیق برای کدهای 503 امضا به‌جای پیام قطعی دیتابیس.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Signing/WindowsCngAutomaticSigning.cs`
- `Vendor/Vendor.Host/Program.cs` و `Properties/launchSettings.json`
- `Vendor/Vendor.Web/src/lib/vendorApi.ts`

## تصمیم‌های فنی
- D-156.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build tests/Vendor.Host.Tests -c Release` | موفق | ۰ خطا، Linux |
| `dotnet test` با فیلتر امضا و راه‌اندازی | موفق | ۱۳۸ مورد: ۸۸ موفق، ۰ ناموفق، ۵۰ اجرا نشده (Skip) |
| `npx vitest run src/lib/vendorApi.signing.test.ts` | موفق | ۳ از ۳ |
| `npm run typecheck` (Vendor.Web) | موفق | |
| ساخت واقعی کلید روی Windows | اجرا نشده | محیط Linux است |
| کل `Vendor.Host.Tests` | ناموفق (محیط) | ۱۶۸۶ مورد: ۱۵۸۱ موفق، ۴۰ ناموفق، ۶۵ Skip؛ نمونهٔ ۲۸تایی از همان خطاها روی `main` دست‌نخورده هم تکرار شد |
| بازبینی مستقل (opus، فقط‌خواندنی) | انجام شد | کلید باطل‌شده و جایگزینی بی‌صدای کلید گم‌شده اصلاح شد؛ بازبینی دوباره اجرا نشده |

## امنیت، داده و سازگاری
- کلید خصوصی صادر یا ثبت نمی‌شود. Migration ندارد. پیش‌فرض Production خاموش است.

## ریسک‌ها و کارهای باقی‌مانده
- کلید نرم‌افزاری سطح اطمینان `SoftwareProtected` دارد؛ از کلید و سرور پشتیبان و دسترسی محدود لازم است.
- حذف تأیید دستی، اتصال خودکار لایسنس به نصب، حذف/ویرایش مشتری و فایل فعال‌سازی در PRهای بعدی.

## شناسه‌های Git
- Branch: `claude/vendor-automatic-signing`
