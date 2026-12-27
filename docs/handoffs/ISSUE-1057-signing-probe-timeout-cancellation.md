# تحویل وظیفه — ISSUE-1057-signing-probe-timeout-cancellation

- **Issue:** https://github.com/hamidreza1394/Accounting/issues/1057
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-27
- **وضعیت:** ناقص — تغییر پیاده‌سازی و regression test ثبت شده؛ CI هنوز تأیید نشده است.

## هدف و معیارهای پذیرش
- [x] در timeout پروب، cancellation token محدود به زمان به signer منتقل شود.
- [x] تست regression اثبات کند timeout عملیات صف‌شدهٔ signer را از طریق token لغو می‌کند.
- [ ] اجرای موفق تست Vendor Host در GitHub Actions و بازبینی مستقل.
- [ ] بررسی دو یافتهٔ دیگر #1057 دربارهٔ QuickInstall و BusinessLists.

## خلاصه تغییرات
- تست signer از callback دارای CancellationToken استفاده می‌کند و انتظار دارد timeout توکن را لغو کند.
- VendorSigningReadinessProbe اکنون CancellationTokenSource لینک‌شده با token فراخواننده می‌سازد، پس از مدت محدود آن را لغو می‌کند و همان token را به هر دو مسیر ISigningReadinessProbe و delegate عمومی می‌دهد.
- لغو از سوی فراخواننده همچنان propagate می‌شود؛ timeout داخلی به TemporaryFailure طبقه‌بندی می‌شود.
- این تغییر فقط readiness probe را محدود می‌کند؛ قرارداد امضای لایسنس/Provisioning یا سیاست fail-closed تغییر نکرده است.

## فایل‌های مهم تغییرکرده
- Vendor/Vendor.Host/Signing/VendorSigningReadinessProbe.cs — انتقال cancellation و اعمال timeout به عملیات signer.
- tests/Vendor.Host.Tests/VendorSigningReadinessProbeTests.cs — تست regression برای مشاهده لغو توسط signer.
- docs/handoffs/ISSUE-1057-signing-probe-timeout-cancellation.md — این گزارش.
- docs/WORK_LOG.md و docs/INDEX.md — ثبت تاریخچه و فهرست مستندات.

## تصمیم‌های فنی
- از CancellationTokenSource.CreateLinkedTokenSource استفاده شد تا لغو فراخواننده حفظ شود و timeout هم به عملیات provider منتقل شود.
- providerای که token را نادیده بگیرد ممکن است عملیات داخلی خود را ادامه دهد؛ قرارداد provider باید cancellation را رعایت کند. لغو انتظار caller به‌تنهایی تضمین توقف یک API غیرقابل‌لغو نیست.
- هیچ KMS/HSM یا credential جدیدی انتخاب یا جعل نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| تست TimeoutCancelsTheQueuedSigningOperation | ثبت شد؛ اجرا نشده | CI برای HEAD فعلی هنوز تأیید نشده است. |
| dotnet build | اجرا نشده | محیط اجرای محلی در این گردش موجود نیست. |
| dotnet test | اجرا نشده | باید در Vendor CI اجرا شود. |
| git diff --check | اجرا نشده | تغییرات از GitHub Contents API ثبت شده‌اند؛ diff محلی در دسترس نیست. |

## امنیت، داده و سازگاری
- هیچ کلید خصوصی، secret، credential یا payload امضاشده‌ای اضافه نشده است.
- تغییر محدود به پروژه Vendor است؛ Server/**، Customer consumer و Customer DB schema/migrations دست‌نخورده‌اند.
- مسیر امضا همچنان fail-closed است.

## ریسک‌ها و کارهای باقی‌مانده
- تأیید تست timeout و تست‌های موجود در CI.
- تأیید timeout/cancellation واقعی providerهای concrete؛ token فقط وقتی عملیات provider آن را رعایت کند کار صف‌شده را متوقف می‌کند.
- triage جداگانهٔ QuickInstall و دو یافتهٔ BusinessLists در #1057.

## شناسه‌های Git
- Branch: fix/vendor-signing-probe-timeout-cancellation
- Test-first commit: f28ceee2c3d0e98432503e50d0406723d962d076
- Implementation commit: bf58da237f194010439eabaf77030ddd387a3553
- Pull Request: https://github.com/hamidreza1394/Accounting/pull/1064
