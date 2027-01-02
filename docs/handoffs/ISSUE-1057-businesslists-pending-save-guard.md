# تحویل وظیفه — Issue #1057: BusinessLists pending-save guard

- **Issue:** [#1057](https://github.com/hamidreza1394/Accounting/issues/1057)
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2027-01-01
- **وضعیت:** اصلاح آزمون regression آمادهٔ اجرای مجدد CI است؛ شکست اجرای نخست از fixture ناسازگار با کاتالوگ فعلی بود.

## هدف و معیارهای پذیرش
- [x] خروج از پنل زیرسیستم‌های لایسنس هنگام POST ذخیره، از طریق دکمهٔ بازگشت سربرگ مسدود شود.
- [x] تست regression ذخیرهٔ معلق و وضعیت دکمهٔ بازگشت اضافه شود.
- [ ] Vendor CI، .NET CI و بازبینی مستقل روی PR موفق شوند.
- [ ] دو یافتهٔ دیگر Issue #1057 (QuickInstall و lookup عمیق BusinessLists) جداگانه بررسی شوند.

## خلاصه تغییرات
- LicenseSubsystems وضعیت ذخیره را از طریق callback به BusinessLists گزارش می‌کند.
- دکمهٔ «بازگشت به فهرست» در طول ذخیره غیرفعال می‌شود؛ پس از اتمام درخواست دوباره فعال خواهد شد.
- تست با POST معلق اثبات می‌کند که خروج از سربرگ تا دریافت پاسخ ممکن نیست.
- اصلاح ریشه‌ای شکست CI در 2027-01-02: fixture لایسنس از کد قدیمی `accounting` استفاده می‌کرد، در حالی که کاتالوگ جاری کد wire را `finance` تعریف می‌کند. مقدار fixture به `finance` تغییر کرد تا آزمون واقعاً به مسیر تأیید و POST برسد؛ منطق محصول برای سازگاری با دادهٔ آزمایشی کهنه تغییر نکرد.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/LicenseSubsystems.tsx` — انتشار وضعیت ذخیره به والد.
- `Vendor/Vendor.Web/src/BusinessLists.tsx` — جلوگیری از خروج در زمان ذخیره.
- `Vendor/Vendor.Web/src/BusinessLists.formPage.test.tsx` — regression test.
- `docs/INDEX.md`, `docs/WORK_LOG.md` — ثبت تحویل.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ از state موجود `busy` در پنل استفاده شد.
- رفتار fail-closed و قرارداد API/امضا تغییر نکرده است.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| Vendor Web Vitest | اجرا نشده | باید در CI اجرا شود |
| Vendor Web typecheck/build | اجرا نشده | باید در CI اجرا شود |
| Vendor CI (اجرای نخست) | ناموفق | fixture آزمون از کد قدیمی `accounting` استفاده می‌کرد؛ مسیر review به‌دلیل unsupported بودن آن متوقف شد. اصلاح fixture به `finance` انجام شد و اجرای مجدد لازم است |
| .NET CI (اجرای نخست) | موفق | run 53106200859 روی head قبلی |
| `git diff --check` | اجرا نشده | تغییر از طریق GitHub API ثبت می‌شود |

## امنیت، داده و سازگاری
- فقط تعامل UI پنل Vendor تغییر کرده است.
- هیچ API، دیتابیس، Migration، Customer runtime یا secret تغییر نکرده است.

## ریسک‌ها و کارهای باقی‌مانده
- تست و typecheck باید در CI تأیید شوند.
- QuickInstall snapshot/readiness و BusinessLists deep-lookup race هنوز در Issue #1057 باقی‌اند.
- این تغییر مانع خروج با header button است؛ ناوبری خارجی/بستن تب مرورگر همچنان به رفتار فرم و مرورگر وابسته است.

## شناسه‌های Git
- Branch: `fix/vendor-1057-subsystem-save-navigation-guard`
- Commit: پس از ثبت تغییرها
- Pull Request: پس از ساخت