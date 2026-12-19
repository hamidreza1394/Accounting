# تحویل وظیفه — ISSUE-1008-tpm-anchor-lockout-root-cause

- **Issue:** #1008
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-19
- **وضعیت:** اصلاح کد پاسخ، توقف تلاش تکراری، حفظ تشخیص در preflight و اصلاحات Review انجام شد؛ علت اولین شکست TPM هنوز اثبات نشده است. CI روی HEAD نهایی باید تأیید شود. Merge انجام نشده است.

## هدف و معیارهای پذیرش
- [x] کد پاسخ واقعی TPM (`TPM_RC`، نوع دستور، HRESULT برای خطاهای غیر TPM) بدون راز ثبت و لاگ می‌شود.
- [x] پس از شکست احراز هویت، دستورهای مجاز تکراری فرستاده نمی‌شوند و Lockout DA ساخته نمی‌شود.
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
- مکث در حافظهٔ هر فرایند است (Singleton)؛ فرایند تازه یک تلاش دارد، پس در یک اجرای `check-servers.sh` شمارنده حداکثر به تعداد فرایندها می‌رسد (کمتر از `MAX_AUTH_FAIL=3`).
- تصمیم معماری جدیدی گرفته نشد.

## تست‌ها
- Build `tests/Template.Tests` (Release): 0 خطا.
- Harness محلی جدا (همان سورس واقعی `Tpm2NvExtendRollbackAnchor`) با دستگاه جعلی: ۱۳ بررسی همه PASS (BadAuth/AuthFail/Lockout: ثبت کد، عدم تماس دوم با TPM، تماس مجدد پس از مکث؛ شروع مکث از لحظهٔ شکست؛ Caller لغوشده به دستگاه نمی‌رسد؛ خطای غیر احراز هویت مکث نمی‌سازد؛ متن `FailureDetail` راز ندارد).
- تست‌های xunit جدید روی این ماشین اجرا نشدند (`Template.Tests` بدون SQL Server در محیط محلی گیر می‌کند)؛ نتیجهٔ آن‌ها از CI گزارش می‌شود.

## اجرا نشد
- `swtpm`/`/dev/tpmrm0` محلی؛ تست‌های `Tpm2NvExtendRollbackAnchorSwtpmTests` (Skip وقتی `swtpm` نیست).

## کار باقی‌مانده
- شکست بعدی `e2e` را بخوانید: `FailureDetail=tpm_rc=…` علت اولین شکست را نشان می‌دهد. سپس اصلاح ریشه‌ای در PR جدا.
