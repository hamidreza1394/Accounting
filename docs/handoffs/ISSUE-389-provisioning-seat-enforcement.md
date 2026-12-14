# تحویل وظیفه — ISSUE-389-provisioning-seat-enforcement

- **Issue:** #389 (والد) و #392؛ شکاف باقی‌ماندهٔ #391 که در D-132 §8 به‌عنوان «محدودیت شناخته‌شده» ثبت شده بود
- **Agent/مسئول:** Arena Agent (Agent Mode)
- **تاریخ:** 2026-12-03
- **وضعیت:** انجام‌شده (Implemented)؛ تنها شاهد معتبر، وضعیت CI همان PR است

## هدف و معیارهای پذیرش

- [x] عضویت مدیر اولیهٔ شرکت که با بستهٔ Provisioning معتبر ساخته می‌شود، دقیقاً یک Seat از entitlement امضاشدهٔ شرکت مصرف کند (D-132 §8).
- [x] تصمیم ظرفیت فقط از سرویس مرکزی `CompanySeatEnforcementService` گرفته شود (company-scoped، fail-closed، block-new) و هیچ ورودی کلاینتی منبع مجوز نباشد.
- [x] رد شدن به‌دلیل Seat فقط رسید امضاشدهٔ `Rejected` را ذخیره کند و هیچ شرکت/کاربر/عضویت/نگاشت/Claim نسازد؛ تکرار همان بسته همان رسید را برگرداند و رخداد Audit تکراری ثبت نشود.
- [x] در حالت فعال‌بودن enforcement و در دسترس نبودن سرویس، درخواست fail-closed رد شود (`provisioning_seat_enforcement_unavailable`، کد 503).
- [x] رفتار قبلی در حالت پیش‌فرض (enforcement خاموش) بدون تغییر بماند.
- [x] اثبات اتمیک‌بودن آخرین Seat روی SQL Server واقعی (تراکنش `SERIALIZABLE` + `sp_getapplock` تراکنشی) از مسیر CI.
- [ ] **تصمیم مالک:** افزودن کدهای رد `seat_*` به allow-list بستهٔ رسید Provisioning سمت Vendor (`Vendor/Vendor.Host/Authorization/ProvisioningAcknowledgementStateRules.cs`) پیش از فعال‌سازی `Licensing:SeatEnforcement:Enabled` روی نصبی که با Vendor رسید ردوبدل می‌کند (PR مستقل Vendor).
- [ ] **تصمیم مالک:** به‌روزرسانی بند ۸ D-132 (محدودیت شناخته‌شدهٔ مسیر Provisioning) پس از Merge این PR؛ متن ADR در این PR دست‌نخورده است.

## خلاصه تغییرات

- `CompanySeatEnforcementService`: افزودن `ReserveForProvisioningAsync(companyId, companyReference, installationId)` برای شرکتی که نگاشت امضاشدهٔ `CompanySetupRecord` آن در همان تراکنشی ساخته می‌شود که Seat را رزرو می‌کند. مقادیر از بستهٔ Vendor ازپیش‌اعتبارسنجی‌شده می‌آیند، نه از ورودی کلاینت؛ نگاشت موجود در دیتابیس هرگز نمی‌تواند مرجع بدون entitlement را مجاز کند. منطق تصمیم (`Decide`) بین مسیر قبلی و مسیر جدید مشترک است و ترتیب بررسی‌ها، کدهای رد و سیاست block-new تغییر نکرده است.
- `CustomerProvisioningApplyService.ApplyAsync`: رزرو اولین Seat درون تراکنش `SERIALIZABLE` موجود (قفل هر شرکت تراکنشی است و با قفل Provisioning چرخهٔ Deadlock نمی‌سازد). رد Seat ⇒ فقط رسید امضاشدهٔ Rejected ذخیره می‌شود. نبود سرویس در حالت فعال ⇒ fail-closed. قفل در دسترس نبودن (`seat_lock_unavailable`) یا خطای Deadlock/Lock Timeout ⇒ نتیجهٔ قابل‌تکرار `provisioning_apply_busy` بدون ذخیرهٔ رد.
- بستهٔ Legacy بدون `CompanyReference` در حالت فعال‌بودن enforcement نگاشت امضاشده ندارد و مانند هر شرکت بدون نگاشت، fail-closed با `seat_company_not_provisioned` رد می‌شود؛ در حالت پیش‌فرض خاموش، رفتار قبلی برقرار است.
- `ApiEndpoints`: کد `provisioning_seat_enforcement_unavailable` به 503 نگاشت شد.

## فایل‌های مهم تغییرکرده

- `Server/Infrastructure/Licensing/CompanySeatEnforcementService.cs` — رزرو Seat برای شرکت در حال ساخت و اشتراک منطق تصمیم.
- `Server/Infrastructure/Provisioning/CustomerProvisioningApplyService.cs` — اعمال Seat روی عضویت مدیر اولیه (تزریق اختیاری سرویس و گزینه‌ها).
- `Server/Api/ApiEndpoints.cs` — نگاشت کد خطای جدید به 503.
- `tests/Template.Tests/CompanySeatEnforcementTests.cs` — ۹ آزمون جدید برای رزرو Provisioning (۱۱ حالت اجرا).
- `tests/Template.Tests/CustomerProvisioningSeatEnforcementTests.cs` — ۹ آزمون Provisioning + Seat روی provider آزمونی InMemory (صرفاً سرعت؛ اثبات SQL Server نیست).
- `tests/Template.Tests/Integration/CustomerProvisioningSeatSqlServerTests.cs` — ۴ آزمون زندهٔ SQL Server.
- `docs/ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md` — ثبت پوشش مسیر Provisioning.
- `docs/WORK_LOG.md` — ثبت خلاصهٔ کار.

## تصمیم‌های فنی

- تصمیم Seat پیش از ساخت هر ردیف گرفته می‌شود تا رد شدن هیچ نوشتنی جز رسید امضاشدهٔ Rejected نداشته باشد؛ رزرو به تراکنش بیرونی می‌پیوندد و تراکنش دومی ساخته نمی‌شود.
- کد رد دقیق `seat_*` در رسید امضاشده حفظ شد (به‌جای نگاشت به کدهای موجود) تا علت واقعی پنهان نشود؛ پیامد آن، نیاز به تصمیم مالک برای allow-list سمت Vendor است که در بالا ثبت شد.
- هیچ تغییر Schema، Migration، Designer یا Snapshot انجام نشده است؛ هیچ کلید، Gate یا تنظیم Production تغییر نکرده است.

## بررسی و آزمون

| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet restore/build/test Template.sln` (محلی) | اجرا نشده | `.NET SDK`، NuGet، EF tooling و SQL Server در این محیط در دسترس نیستند |
| بررسی نحوی C# با `tree-sitter` | موفق | بدون گره خطا در فایل‌های تغییرکرده (فقط نحو، نه معنا) |
| `git diff --check` | موفق | بدون خطای whitespace |
| `.NET CI` روی PR #880 (کامیت کد `985d1fc`) | موفق | run `47055290261`: همهٔ jobها (secret-scan، client، build-and-test، publish-scripts، e2e، publish-windows، publish) موفق؛ خلاصهٔ آزمون: total 2334، failed 0، succeeded 2326، skipped 8. نسبت به `main@8890655` (total 2310، succeeded 2302، skipped 8) دقیقاً ۲۴ حالت آزمون جدید اجرا و موفق شده‌اند و تعداد Skip تغییر نکرده است؛ یعنی ۴ آزمون SQL Server این PR روی SQL Server 2022 واقعی اجرا شده‌اند. پس از این کامیت فقط مستندات اضافه می‌شود و CI دوباره روی کامیت نهایی اجرا می‌شود. |
| `Semgrep` و `CodeQL` روی PR #880 (کامیت کد `985d1fc`) | موفق | Semgrep scan run `47055290280`؛ CodeQL `Analyze (csharp)` run `47055284074`؛ بدون یافته |
| بازبینی CodeRabbit و Greptile | انجام‌شده | یافته‌های معتبر رفع شد (اثبات contention واقعی قفل در آزمون SQL Server؛ عدم ثبت Audit تکراری در replay) |

## امنیت، داده و سازگاری

- هیچ داده‌ای حذف یا غیرفعال نمی‌شود؛ سیاست block-new حفظ شده است.
- منبع مجوز فقط payload اعتبارسنجی‌شدهٔ لایسنس جاری و مرجع/نصب امضاشدهٔ بستهٔ Vendor است.
- رسیدهای رد شده حاوی هیچ دادهٔ حساس، کلید یا متن آزاد نیستند؛ فقط کد پایدار و شناسه‌ها.
- اثر بین‌سیستمی: کدهای `seat_*` در رسید Provisioning فعلاً در allow-list سمت Vendor نیستند (تصمیم مالک، بالا).

## ریسک‌ها و کارهای باقی‌مانده

- فعال‌سازی enforcement روی نصبی که با Vendor رسید ردوبدل می‌کند، تا پیش از گسترش allow-list Vendor می‌تواند باعث شود Vendor رسید رد با کد `seat_*` را نپذیرد.
- بسته‌های Legacy (بدون `CompanyReference`) در حالت فعال‌بودن enforcement رد می‌شوند؛ این نتیجهٔ طبیعی سیاست fail-closed مصوب D-132 §5 است، ولی تصمیم استقرار است.
- مسیرهای دیگر مأموریت (PR-A پایداری فرمان، PR-B مصرف‌کنندهٔ فرمان، PR-C رسید فرمان، PR-E API/UI) به‌دلیل نبود SDK/EF tooling برای تولید Migration رسمی و نیز نبود تعریف مصوب اثر زمان اجرای Installation Lock مسدودند؛ جزئیات در گزارش نهایی مأموریت.

## شناسه‌های Git

- Branch: `arena/ae5133a2-accounting` (مبنا `main@88906551ef98df271a36c3b0ab3305181c4a3bdc`)
- Commit: کد `985d1fc` (به‌همراه `3a1d3a1` و `4786350` پیش از آن)؛ کامیت مستندات پس از آن در همان شاخه
- Pull Request: #880
