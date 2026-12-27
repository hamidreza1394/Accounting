# تحویل وظیفه — ISSUE-1057-signing-probe-timeout-cancellation

- **Issue:** https://github.com/hamidreza1394/Accounting/issues/1057
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-27
- **وضعیت:** پیاده‌سازی و تست regression ثبت شده، اصلاح نوسان تست زیرساخت اعمال شده؛ تأیید نهایی = نتیجهٔ GitHub Actions روی همین commit.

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

## دور دوم — ریشه‌یابی شکست `.NET CI` (run 52073733030) و اصلاح تست زیرساخت

شکست در job `build-and-test-core` یک تست نامرتبط با این PR بود و job تجمیعی `build-and-test` فقط به‌خاطر همان نیمه قرمز شد.

| مورد | ارزیابی | شاهد |
|---|---|---|
| نقص واقعی در پاک‌سازی/چرخهٔ عمر lease؟ | خیر | sweeper اگر قفل مالکیت گرفته‌نشده باشد دیتابیس را نگه می‌دارد؛ این دقیقاً رفتار امن مورد نظر است و در Sweep نخست هم `dead` را حذف و `live` را نگه داشت. |
| مشکل دسترس‌پذیری/SQL Server 4060؟ | خیر | پیام `Cannot open database "FaranouTests"` از `PendingDatabaseMigrationCheckService` (سطح Warning) در نخستین راه‌اندازی میزبان **پیش از** ساخت دیتابیس توسط `EnsureSchemaAsync` می‌آید؛ دیتابیس ناموجود همان 4060 را برمی‌گرداند. |
| مشکل Connection Pool؟ | خیر | همهٔ اتصال‌های این تست `Pooling=false` هستند؛ `DropDatabase` هم روی اتصال غیرPool اجرا می‌شود. |
| Race موازی‌سازی/جداسازی تست؟ | **بله (ریشه)** | `sp_getapplock` با `LockOwner='Session'` است و SQL Server قفل را هنگام نابودی session آزاد می‌کند، نه هنگام `Dispose()` کلاینت؛ assertion خط ۵۷ یک Sweep تک‌شات بلافاصله بعد از `Dispose()` می‌خواست. |
| مشکل آماده‌بودن گذرای SQL Server؟ | خیر | خطای گذرا هیچ نقشی در مسیر این تست ندارد (دیتابیس و اتصال‌های آن پایدار و از پیش ساخته‌شده‌اند). شاهدهای قابل‌بررسی: اجرای سبز `main@472c2da` در run `52051523420` با همین کد تست، و گزارش اجرای سه‌بارهٔ همین کلاس در `docs/handoffs/ISSUE-929-test-sqlserver-per-process-db.md` («سه بار پیاپی: اجرا ۴، موفق ۳، Skip ۱») — آن اعداد متعلق به آن سند است، نه به این سند. |

- تغییر: `SweepUntilGone` با انتظار کران‌دار (۳۰ ثانیه) پیش از همان `Assert.False`؛ Sweep دوم/سوم تا قابل‌مشاهده‌شدن انتشار قفل/session تکرار می‌شود. همان الگویی که تست همسایهٔ «پردازهٔ زنده/کشته‌شده» از پیش استفاده می‌کرد.
- بدون تغییر: `IntegrationDatabase.TrySweepOrphans` و `AcquireLease` (هیچ retry/تأخیر در کد پاک‌سازی، هیچ تضعیف بررسی مالکیت)، هیچ تست حذف/Skip/تضعیف نشد.
- افزودهٔ تست Vendor: `CallerCancellationIsPropagatedInsteadOfATemporaryFailure` — لغو فراخواننده باید `OperationCanceledException` بدهد و نه `TemporaryFailure`؛ این تفکیک، هستهٔ درستی تغییر این PR است.
- مسیر واقعی انتقال cancellation در providerهای concrete (بررسی کد، نه ادعا): `ProbeSignAsync` در `WindowsCng*SigningProvider` و `Pkcs11*SigningProvider` همان token را به `module.SignAsync` می‌دهند؛ ماژول‌ها `ThrowIfCancellationRequested`، `WaitAsync(token)` و `Task.Run(action, token)` دارند و `OperationCanceledException` را (به‌جای تبدیل به `Unavailable`) دوباره پرتاب می‌کنند. پس در timeout، کار **صف‌شده** لغو می‌شود؛ فراخوانی PKCS#11 که از پیش در حال اجرا باشد در میانهٔ فراخوانی کتابخانه قطع نمی‌شود و نتیجه‌اش دور ریخته می‌شود — این محدودیت صادقانه باقی می‌ماند.
- اجرا: SDK دات‌نت/SQL Server در این محیط نیست؛ شاهد اجرا فقط GitHub Actions روی همین commit است.
