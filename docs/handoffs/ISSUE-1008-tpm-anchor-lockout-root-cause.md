# تحویل وظیفه — ISSUE-1008-tpm-anchor-lockout-root-cause

- **Issue:** #1008
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-19
- **وضعیت:** اصلاح کد پاسخ، توقف تلاش تکراری، حفظ تشخیص در preflight و اصلاحات Review انجام شد؛ علت اولین شکست TPM هنوز اثبات نشده است. CI روی HEAD نهایی باید تأیید شود. Merge انجام نشده است.

## هدف و معیارهای پذیرش
- [x] کد پاسخ واقعی TPM (`TPM_RC`، نوع دستور، HRESULT برای خطاهای غیر TPM) بدون راز ثبت و لاگ می‌شود.
- [x] پس از شکست احراز هویت (`AuthFail`/`BadAuth`/`Lockout`)، تا ۵ دقیقه (cooldown) هیچ دستور TPM مجازی در همان فرایند فرستاده نمی‌شود. این محدودیت فقط در طول هر مکث اعمال می‌شود؛ سقف تعداد تلاش در کل عمر فرایند نیست و پس از پایان مکث یک تلاش مجاز دوباره ممکن است.
- [x] تست Regression اضافه شد.
- [ ] علت اولین شکست احراز هویت اثبات شود (نیازمند شکست بعدی `e2e` با لاگ جدید).
- [x] هیچ سیاست امنیتی TPM، `MAX_AUTH_FAIL`، DA یا اعتبارسنجی تضعیف نشد.

## شواهد (لاگ واقعی CI، `main@363be78`، run 50474498825)
- پیش از `check-servers.sh`: `inLockout: 0`، `LOCKOUT_COUNTER: 0`، `MAX_AUTH_FAIL: 3`.
- پس از شکست: `inLockout: 1`، `LOCKOUT_COUNTER: 3`؛ خواندن مجاز با `0x921` (DA lockout) رد شد؛ NV index سالم و بدون Extend موفق.
- سرور سه بار `Operation=read` را fail-closed کرد؛ فقط `TpmException` لاگ می‌شد.

## تحلیل
پس از شکستی در Extend مرحلهٔ apply، ردیف pending در `CustomerOfflineRevocationStates` می‌ماند. مسیر خواندن (`GetCurrentCoreAsync`) برای هر درخواست دوباره Extend مجاز را امتحان می‌کند. اگر شکست اول از نوع احراز هویت باشد، هر تکرار شمارندهٔ DA را بالا می‌برد تا پس از ۳ شکست TPM قفل شود. این با اعداد لاگ سازگار است (شمارنده ۳، چهارمین دستور با LOCKOUT رد شد) ولی به‌تنهایی نشان نمی‌دهد چرا اولین احراز هویت شکست خورد.

## خلاصه تغییرات
- `Tpm2NvExtendRollbackAnchor`: `FailureDetail` امن (`tpm_rc=0x… code=… command=…`)؛ پس از `AuthFail`/`BadAuth`/`Lockout` تا ۵ دقیقه (با زمان‌سنج یکنواخت `GetTimestamp`، از لحظهٔ مشاهدهٔ شکست) هیچ دستور TPM فرستاده نمی‌شود (fail-closed با `paused_after_tpm_authorization_failure`)؛ دسترسی تک‌صف با `SemaphoreSlim` که انتظارش لغوپذیر است و Caller لغوشده هرگز به دستگاه نمی‌رسد.
- `OfflineRevocationRollbackAnchorUnavailableException`: ویژگی فقط‌خواندنی `FailureDetail` (از `Exception.Data`).
- `TpmAnchoredOfflineRevocationStateStore`: سه لاگ هشدار اکنون `FailureDetail` را هم دارند.
- `CustomerOfflineRevocationApplier`: preflight مستقیم TPM نیز `FailureDetail` امن را ثبت می‌کند تا اولین خطای احراز هویت گم نشود.
- `tests/e2e/check-servers.sh`: حذف یک خط تکراری `LinuxDevicePath` در `tpmEnv`.
- `docs/TESTING.md`، این Handoff و `docs/WORK_LOG.md`.

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Licensing/Tpm2NvExtendRollbackAnchor.cs`
- `Licensing.Contracts/OfflineRevocationConsumer.cs`
- `Infrastructure/Persistence/TpmAnchoredOfflineRevocationStateStore.cs`
- `tests/Template.Tests/Infrastructure/Tpm2NvExtendRollbackAnchorTests.cs`
- `tests/e2e/check-servers.sh`

## تصمیم‌های فنی
- مکث ۵ دقیقه‌ای فقط روی کدهای `AuthFail`/`BadAuth`/`Lockout`؛ خطاهای دیگر (مثلاً خطای I/O) مکث نمی‌سازند. حالت fail-closed تغییر نمی‌کند؛ تنها تعداد دستورهای مجاز کم می‌شود.
- مکث در حافظهٔ هر فرایند است (Singleton) و بین فرایندها منتقل نمی‌شود. مرز واقعی طراحی «حداکثر یک تلاش مجاز در هر پنجرهٔ مکث ۵ دقیقه‌ای برای هر فرایند» است؛ `ExecuteTpm` پس از پایان مکث آن را پاک می‌کند و همان فرایند دوباره یک تلاش مجاز می‌فرستد (تست Regression همین تلاش مجدد را می‌سنجد). پس سقف تعداد تلاش در کل عمر فرایند وجود ندارد و Lockout DA در همهٔ حالت‌ها تضمین نمی‌شود؛ فقط تلاش‌های پشت‌سرهم در طول هر مکث متوقف می‌شوند.
- در ساختار فعلی `check-servers.sh` حداکثر دو فرایند سرور با تنظیمات TPM بالا می‌آید (نوع database و فرایند تازه) و هر دو کوتاه‌عمرند (انتظار آغاز تا ۴۰ ثانیه)؛ پس در این اسکریپت عملاً بیش از یک تلاش مجاز به ازای هر فرایند رخ نمی‌دهد. این مشاهده‌ای دربارهٔ ساختار اسکریپت است نه تضمین کد؛ اسکریپت عمر فرایند را محدود نمی‌کند.
- تصمیم معماری جدیدی گرفته نشد.

## تست‌ها
- Build `tests/Template.Tests` (Release): 0 خطا.
- Harness محلی جدا (همان سورس واقعی `Tpm2NvExtendRollbackAnchor`) با دستگاه جعلی: ۱۳ بررسی همه PASS (BadAuth/AuthFail/Lockout: ثبت کد، عدم تماس دوم با TPM، تماس مجدد پس از مکث؛ شروع مکث از لحظهٔ شکست؛ Caller لغوشده به دستگاه نمی‌رسد؛ خطای غیر احراز هویت مکث نمی‌سازد؛ متن `FailureDetail` راز ندارد).
- تست‌های xunit جدید روی این ماشین اجرا نشدند (`Template.Tests` بدون SQL Server در محیط محلی گیر می‌کند)؛ نتیجهٔ آن‌ها از CI گزارش می‌شود.

## اجرا نشد
- `swtpm`/`/dev/tpmrm0` محلی؛ تست‌های `Tpm2NvExtendRollbackAnchorSwtpmTests` (Skip وقتی `swtpm` نیست).

## کار باقی‌مانده
- شکست بعدی `e2e` را بخوانید: `FailureDetail=tpm_rc=…` علت اولین شکست را نشان می‌دهد. سپس اصلاح ریشه‌ای در PR جدا.

## به‌روزرسانی 2026-12-19 — همگام‌سازی با main (PR #1007) و ادغام دو لایهٔ containment

- **وضعیت merge:** `main@d9c7fabc` (PR #1007 «contain TPM anchor failures end-to-end») در شاخهٔ این PR ادغام شد؛ تعارض‌های چهار فایل بدون حذف هیچ رفتار از دو طرف حل شد.
- **تقسیم کار دو لایه:** لایهٔ #1007 در سطح Store/Consumer/Applier می‌ماند (قرارداد `GetCurrentForApplyAsync` با انتشار خطای Anchor، read مالکیت‌شدهٔ Consumer بدون probe جداگانه، جداسازی reconciliation از خطای Anchor، پاکسازی tracking و audit recovery). لایهٔ این PR در سطح Adapter می‌ماند (ثبت `FailureDetail` امن، مکث ۵ دقیقه‌ای پس از `AuthFail`/`BadAuth`/`Lockout` با زمان‌سنج یکنواخت، دروازهٔ تک‌صف لغوپذیر). دو لایه هم‌پوشان نیستند و هر دو حفظ شدند.
- **حل تعارض Anchor:** سازندهٔ داخلی به `(options, deviceFactory, logger, timeProvider)` ترکیب شد؛ `ExecuteTpm(operation, operationName, cancellationToken)` هشدارهای کد پاسخ TPM و خطای transport از #1007 و مکث/`FailureDetail`/لغوپذیری از این PR را همزمان دارد. تست‌های این PR آرگومان ساعت را با نام می‌دهند.
- **Store و Applier:** ساختار #1007 عیناً حفظ شد؛ شش هشدار خطای Anchor در Store و هشدار «apply failed closed» در Applier اکنون `FailureDetail` را هم ثبت می‌کنند (فقط مقدار صریحاً secret-free؛ متن Exception، Auth و Digest هرگز لاگ نمی‌شوند). تغییر applier قبلی این PR (لاگ preflight probe) منسوخ شد چون #1007 آن probe را عمداً حذف کرده است.
- **اعتبارسنجی ثابت‌ها:** `RcAuthFail=0x8E`، `RcBadAuth=0xA2`، `RcLockout=0x921` و رفتار ماسک فرمت-یک با کتابخانهٔ واقعی `Microsoft.TSS 2.1.1` (اجرای مستقیم) تطبیق داده شد؛ `RawResponse` با بیت selector هم به کد پایه درست میرسد.
- **تست محلی روی HEAD ادغام‌شده:** Build `Template.sln` (Release) 0 خطا؛ `Tpm2NvExtendRollbackAnchorTests` ۱۲/۱۲ PASS؛ `Licensing.Contracts.Tests` 466/466 PASS؛ `Template.Tests` بدون فیلتر SqlServer 2514 PASS/0 FAIL/97 Skip (Skipها فقط Windows CNG/سخت‌افزار)؛ contractهای e2e با `npm run test:contract` ۲۷/۲۷ PASS (از جمله mode اجرایی `check-servers.sh`).
- **اجرا نشد محلی:** تست‌های SQL Server، `swtpm` و مرورگر e2e؛ نتیجهٔ آن‌ها از CI روی SHA جدید گزارش می‌شود.

## به‌روزرسانی 2026-12-19 — تکمیل سناریوهای تست الزامی (هم‌زمانی، لغو هنگام انتظار، Restart)
- **ConcurrentCallers_…_DoNotRepeatTheAuthorization:** هشت فراخوانی هم‌زمان روی یک Anchor با شکست `BadAuth`؛ در هر interleaving فقط یک دستگاه (یک جریان دستور TPM) وجود دارد؛ یکی `tpm_rc=0x000001A2` گزارش می‌کند و هفت مورد دیگر مکث (`paused_after_tpm_authorization_failure`) را می‌بینند.
- **CallerCancelledWhileWaitingForTheGate_…:** لغو فراخوانی در حین انتظار روی دروازهٔ اشغال، آن را پیش از رسیدن به دستگاه متوقف می‌کند؛ پس از آزادسازی، فراخوانی در-flight کد پاسخ را گزارش می‌کند و فراخوانی بعدی مکث را می‌بیند — دروازه تک‌صف باقی می‌ماند.
- **AfterARestart_AFreshAnchorIsAllowedOneAttemptAgain:** مکث عمداً persist نمی‌شود؛ یک Anchor تازه (شبیه فرایند پس از Restart) دقیقاً یک تلاش مجاز دوباره می‌گیرد — مرز طراحی مستند‌شده در همین Handoff با تست pin شد.
- **نتیجهٔ واقعی محلی:** `Tpm2NvExtendRollbackAnchorTests` ۱۵/۱۵ PASS؛ `Template.Tests` بدون فیلتر SqlServer: ۲۶۱۴ کل، ۲۵۱۷ PASS، ۰ FAIL، ۹۷ Skip (فقط Windows CNG/سخت‌افزار). نتیجهٔ CI روی SHA جدید در گزارش بعدی ثبت می‌شود.
