# تحویل وظیفه — ISSUE-UNNUMBERED-tpm-lockout-root-cause

- **Issue:** UNNUMBERED (ریشه‌یابی و رفع قفل Dictionary-Attack دیسپوزبل TPM در Job e2e؛ اولویت دوم مأموریت Licensing)
- **Agent/مسئول:** مسئول ارشد فنی Licensing (Z)
- **تاریخ:** 2026-12-19
- **Branch:** `arena/licensing-phase-2-tpm-lockout-root-cause` (انشعاب از main @ `363be78`؛ ادغام‌شده با main @ `28c0158f` شامل PR‌های #1007 و #1009)
- **وضعیت:** پیاده‌سازی کامل + تست؛ Merge به دست مالک

## هدف و معیارهای پذیرش

- [x] علت اولین شکست احراز هویت TPM پیدا شود (نه فقط افزودن Log).
- [x] زنجیره‌ای که «یک شکست» را به «قفل کامل TPM» تبدیل می‌کند بازسازی و اثبات شود.
- [x] اجرای مجدد یک عملیات ناموفق نتواند قفل (Lockout) بسازد؛ Retry تکراری و غیرضروری حذف شود.
- [x] تشخیص Provider/Operation/کد پاسخ/وضعیت DA در لاگ ساختاریافته و بدون Secret ثبت شود.
- [x] رفتار Recovery و راهنمای عملیاتی مشخص تعریف شود.
- [x] هیچ کاهش سیاست امنیتی: Lockout Threshold تغییر نکرده، NO_DA اضافه نشده، اعتبارسنجی کلید حذف نشده، کلید جایگزین مخفی ساخته نمی‌شود.
- [x] تست TPM واقعی (شبیه‌ساز TPM 2.0 کامل در build-and-test) برای مسیر سالم و مسیر شکست.

## ریشه‌یابی — زنجیرهٔ کامل حادثه (e2e run 50464103369 و اجرای مشابه)

**مشاهدات CI (PR #1003):** قبل از اجرای `check-servers.sh` شمارندهٔ DA صفر بود؛ پس از اجرا `inLockout=1`، `MAX_AUTH_FAIL=3`، NV index سالم و `WRITTEN` خاموش؛ ۴ اجرای دیگر با همان commit موفق بودند.

**۱) علت اولین شکست — ناهمسان‌سازی مقدار auth بین مراسم provisioning و سرور:**
- Workflow مقدار auth را با `head -c 24 /dev/urandom` می‌سازد (بایت‌های خام تصادفی) و همان فایل را به `tpm2_nvdefine -p file:...` می‌دهد؛ سرور همان فایل را base64 و از env می‌خواند.
- در tpm2-tools، مسیر `file:` برای authorization (`lib/tpm2_auth_util.c`، `get_auth_for_file_param`) فایل را می‌خواند و سپس:
  1. تمام CR/LF انتهایی را حذف (صفر) می‌کند؛
  2. بافر را به `handle_password((char*)buffer, auth)` می‌دهد — یعنی **C-string با strlen**؛ اولین بایت `0x00` مقدار auth را قطع می‌کند.
- با ۲۴ بایت تصادفی، احتمال وجود حداقل یک `0x00` ≈ **۸.۹٪** است؛ در آن اجراها مقدار ذخیره‌شده در TPM با مقداری که سرور می‌فرستد ناهمسان است و نخستین فرمان مجازدار با `TPM_RC_BAD_AUTH` رد می‌شود. این دقیقاً «متناوب با همان commit» بودن حادثه را توضیح می‌دهد (۴ موفق + ۱ ناموفق).

**۲) آبشار قفل — چگونه یک شکست به سه شکست رسید:**
- نخستین Apply وضعیت ابطال: `TryApplyAsync` → prepare موفق (ردیف Pending نوشته می‌شود) → `ExtendAsync` → `NvExtend` با auth ناهمسان → `TPM_RC_BAD_AUTH` (شکست ۱) → خطا گرفته می‌شود و `false` برمی‌گردد؛ اپلایر آن را به `offline_revocation_state_unavailable` نگاشت می‌کند.
- Re-read اپلایر در همان درخواست (`store.GetCurrentAsync`): ردیف Pending موجود است → مسیر recovery در `GetCurrentCoreAsync` دوباره `ExtendAsync` می‌زند → `NvExtend` → شکست ۲.
- سپس `check-servers.sh` صفحهٔ ورود عادی را می‌سنجد → Gate → evaluator → خواندن وضعیت ابطال → مسیر recovery دوباره extend → شکست ۳ → **قفل کامل DA** (MAX_AUTH_FAIL=3).
- پاسخ `503 offline_revocation_state_unavailable` و سپس 503 صفحهٔ ورود — دقیقاً همان دو annotation حادثه؛ در تشخیص پایانی `inLockout=1` و `WRITTEN` خاموش.

**۳) نتیجه:** ریشهٔ «قفل» دو جزء داشت: (الف) ناهمسان‌سازی auth در مراسم provisioning (متناوب) و (ب) رفتار retry در مسیر recovery که هر خواندن وضعیت را به یک تلاش مجازدار جدید تبدیل می‌کرد (قطعی). هر دو اصلاح شدند.

## تغییرات

- `Server/Infrastructure/Licensing/Tpm2NvExtendRollbackAnchor.cs`:
  - **DA-guard:** پیش از هر فرمان مجازدار (`NvRead`/`NvExtend`)، وضعیت DA با `TPM2_GetCapability` بدون auth خوانده می‌شود (`TPM_PT_PERMANENT.inLockout`، `TPM_PT_LOCKOUT_COUNTER`، `TPM_PT_MAX_AUTH_FAIL`، `TPM_PT_LOCKOUT_INTERVAL`؛ PT_VAR+0/+14/+15/+16) و در صورت ریسک، فرمان **پیش از ارسال** با `TpmDictionaryAttackGuardRefusalException` رد می‌شود. خواندن `NvReadPublic` و مسیر index نانوشته (بدون auth) بدون تغییر باقی مانده است.
  - **Diagnostics بدون Secret:** `Operation`، `ResponseCode` (عدد + نام از `TpmException.RawResponse`)، `Device`، `InstallationId` غیرمحرمانه، `RetryPolicy=no-retry` و وضعیت DA پس از شکست؛ هیچ مقدار auth/کلید/payload ثبت نمی‌شود و متن exception هرگز لاگ نمی‌شود.
  - عدم خواندن وضعیت DA = رد fail-closed (نه ارسال کورکورانه).
- نکتهٔ semantics: `TPM_PT_LOCKOUT_RECOVERY` (PT_VAR+17) عمداً خوانده نمی‌شود؛ این property فقط pacing تلاش برای `lockoutAuth` در حین قفل است، نه pacing بازیابی فرمان‌های مجازدار، و نباید با `TPM_PT_LOCKOUT_INTERVAL` (افت شمارنده) اشتباه گرفته شود.
- سیاست رد گارد: `InLockout || MaxAuthFail == 0 || LockoutCounter > 0` — سه بند غیرتکراری. بند پیشنهادی قبلی `MaxAuthFail > 0 && LockoutCounter >= MaxAuthFail` عمداً حذف شد چون کاملاً توسط دو بند دیگر پوشش داده می‌شود (پیاده‌سازی مرجع TPM 2.0: `inLockout ⇔ lockoutCounter >= maxAuthFail`)؛ `MaxAuthFail == 0` اطلاعات نامعتبر/ناشناخته است و fail-closed رد می‌شود (هدف گارد: توقف موج retry بدون سوزاندن شمارنده؛ ردِ هر شمارندهٔ غیرصفر خسارت را به دقیقاً یک احراز در هر پنجرهٔ افت محدود می‌کند).
- `Server/Program.cs`: نیازی به تغییر ثبت DI نیست — سازندهٔ عمومی سه‌پارامتری (IOptions + ILogger<T> + IOptions<CustomerProvisioningSettings>) توسط DI میزبان به‌طور کامل resolve می‌شود (ILogger<T> و هر دو IOptions ثبت‌شده‌اند) و طولانی‌ترین سازندهٔ قابل‌تأمین انتخاب می‌شود.
- سازندهٔ داخلی پس از ادغام با main با امضای `(options, deviceFactory, logger, timeProvider, provisioningSettings)` یکپارچه شد: `TimeProvider` (cooldown #1009) و `provisioningSettings` (InstallationId غیرمحرمانه، این PR) هر دو حفظ شده‌اند و هیچ تست قدیمی نمی‌شکند.
- `.github/workflows/dotnet.yml`:
  - تولید auth در هر دو job (`e2e` و `tpm-device-adapter`) به ۳۲ بایت الفبایی-عددی (~۱۹۰ بیت) تغییر کرد که از هر دو مسیر tpm2-tools (C-string + حذف CR/LF) و base64 سرور بدون تغییر عبور می‌کند.
  - گام جدید فقط-خواندنی «Verify the NV index authorization round-trip» در e2e: خواندن index تازه با auth پیکربندی‌شده باید `TPM_RC_NV_UNINITIALIZED` (0x14A) بدهد؛ هر `BAD_AUTH` یعنی ناهمسان‌سازی auth و کار قبل از بالا آمدن سرورها با علت مشخص شکست می‌خورد.
  - در `tpm-device-adapter` همان preflight بعد از nvdefine اضافه شد و `platformcreate` به `-a` اضافه شد (tpm2_nvdefine فقط چیزی را که `-a` نام می‌برد ست می‌کند؛ adapter این بیت را الزامی می‌داند و بدون آن index را رد می‌کند — مطابق مراسم مصوب).
  - `build-and-test` اکنون `swtpm` را نصب می‌کند تا کل کلاس تست سوکت TPM 2.0 (تست‌های موجود + تست‌های DA-guard جدید) در هر PR واقعاً اجرا شود، نه skip.
- `tests/Template.Tests/Infrastructure/Tpm2NvExtendRollbackAnchorSwtpmTests.cs`: سه تست واقعی جدید روی شبیه‌ساز TPM 2.0 کامل:
  - `AuthMismatch_FirstAuthorizedAttemptFails_ThenDaGuardRefusesBeforeBurningMoreFailures`: نخستین تلاش با کد پاسخ واقعی TPM شکست می‌خورد؛ تلاش‌های بعدی پیش از ارسال رد می‌شوند؛ شمارندهٔ DA دقیقاً ۱ می‌ماند و قفل هرگز فعال نمی‌شود.
  - `AuthMismatch_NeverLogsTheAuthorizationValue`: هیچ لاگی base64 یا hex مقدار auth را ندارد.
  - `DaGuardRefusal_LogsOperationAndDictionaryAttackState`: لاگ رد، Operation و LockoutCounter را نام می‌برد.
- `tests/Template.Tests/Licensing/TpmDictionaryAttackGuardTests.cs`: تست‌های خالص سیاست DA، استخراج کد پاسخ و قالب آن، و استثنای رد بدون Secret.

## ادغام با main (#1007 و #1009) — ترکیب دو لایهٔ محافظت

این شاخه پس از انشعاب، دو PR مرتبط را در main از دست داد و اکنون با هر دو ادغام شده است؛ هر دو لایه حفظ و ترکیب شده‌اند:

- **لایهٔ ۱ (از #1009):** پس از هر شکست احراز (`TPM_RC_AUTH_FAIL`/`BAD_AUTH`/`LOCKOUT`)، anchor تا ۵ دقیقه (cooldown مونوتونیک با `TimeProvider`) هیچ فرمان TPM نمی‌زند و همهٔ فراخوان‌ها با FailureDetail=`paused_after_tpm_authorization_failure` fail-closed می‌شوند؛ gate تک‌خانهٔ `SemaphoreSlim` هم ترتیب و لغوپذیری را تضمین می‌کند.
- **لایهٔ ۲ (این PR):** گارد مبتنی بر وضعیت واقعی TPM؛ مستقل از ری‌استارت فرایند و ماندگار تا افت شمارنده با روند خود TPM، پیش از هر ارسال مجازدار وضعیت را می‌سنجد و در ریسک رد می‌کند (FailureDetail=`refused_by_dictionary_attack_guard`).
- ترکیب: حداکثر **یک** شکست احراز در هر پنجرهٔ بازیابی می‌سوزد؛ رد گارد هیچ احرازی نمی‌فرستد و cooldown ثبت نمی‌کند، و cooldown هم شمارنده را بالا نمی‌برد. سناریوی کامل «شکست ۱ → pause → رد گارد → رد گارد» با تست swtpm واقعی پین شده است.

## رفتار Recovery جدید (عملیاتی)

- وضعیت DA پرریسک (شمارندهٔ برن‌شده یا قفل) → همهٔ فرمان‌های مجازدار تا افت شمارنده با روند خود TPM (`TPM_PT_LOCKOUT_INTERVAL` ثانیه به‌ازای هر واحد؛ اگر این مقدار صفر باشد، طبق semantics استاندارد TPM مقدار `failedTries` بلافاصله پاک می‌شود؛ بنابراین صفر به معنی غیرفعال‌شدن بازیابی خودکار یا نیاز اجباری به `TPM2_DictionaryAttackLockReset` نیست. این مقدار را برای دور زدن یا تسریع بازیابی تغییر ندهید؛ تنظیمات DA باید مطابق سیاست امنیتی و مراسم provisioning مصوب باقی بماند.) fail-closed می‌مانند؛ پیام کاربر همان `offline_revocation_unavailable` پایدار می‌ماند و علت در لاگ ساختاریافته ثبت می‌شود.
- هیچ مسیر جایگزین/کلید جدید/دور زدن اعتبارسنجی اضافه نشده است؛ اگر کلید نصب به TPM مقید باشد و TPM در دسترس نباشد، نصب fail-closed می‌ماند (تصمیم D-057/مالک).
- راهنمای عملیاتی: در لاگ سرور جستجوی `TPM dictionary-attack` و `ResponseCode`؛ در CI گام‌های `TPM dictionary-attack state` و `Verify the NV index authorization round-trip` علت را مستقیم نام می‌برند.

## تست‌ها و اجرا

- تست‌های خالص جدید (سیاست DA و diagnostics) و کل کلاس سوکت TPM شامل تست‌های DA-guard اکنون در `build-and-test` CI (ubuntu + swtpm شبیه‌ساز کامل TPM 2.0) اجرا می‌شوند.
- در این محیط توسعه (Linux بدون Windows/TPM سخت‌افزاری) تست‌های Windows CNG و TPM NV سخت‌افزاری اجرا نشدند؛ همان‌ها در `vendor-ci.yml` و `tpm-device-adapter` باقی‌اند و حذف/ضعیف نشده‌اند.
- CI واقعی این PR پس از push گزارش می‌شود (نتیجه فقط از دادهٔ واقعی چک‌ها).

## امنیت

- هیچ سیاست امنیتی کاهش نیافته: lockout threshold تغییری نکرد، NO_DA اضافه نشد، کلید جایگزین ساخته نمی‌شود، Retry کورکورانه حذف شد (به‌جای آن رد آگاهانه پیش از ارسال).
- مقدار auth در workflow همچنان `::add-mask` است و در هیچ لاگ چاپ نمی‌شود.

## ریسک و کار باقی‌مانده

- رفتار «رد پیش از ارسال» وابسته به خواندن TPM_PT با GetCapability است؛ روی هر TPM 2.0 منطبق این خواص الزامی‌اند. اگر TPMPa غیرمعمول مانع خواندن شود، رفتار fail-closed است (بدون شکست امنیتی).
- گام preflight متنیِ tpm2-tools را grep می‌کند (0x14A یا واژهٔ uninitialized)؛ اگر نسخهٔ آیندهٔ ابزار متن را تغییر دهد، گام با متن کامل خطا شکست صریح می‌دهد و متن قابل تنظیم است (شکست fail-closed است، نه عبور).
- علت واقعی هر شکست اولین‌مرتبهٔ بعدی اکنون از لاگ `ResponseCode` نام برده می‌شود؛ اگر پس از اصلاح provisioning باز هم BAD_AUTH دیده شد، آن شواهد برای پیگیری بعدی ثبت می‌شود.

## به‌روزرسانی PR #1015 (2026-12-20) — gate فرایند-گسترده و لغوپذیر

- پس از ادغام main (ادغام #1014، شامل ترکیب دو لایهٔ containment از #1007/#1009/#1011)، gate فرمان TPM از `SemaphoreSlim` نمونه‌ای به `ProcessTpmCommandGate` فرایند-گسترده تغییر کرد: DI نمونه‌ای per-request می‌سازد و gate نمونه‌ای اجازه می‌داد دو درخواست هر دو شمارندهٔ صفر را ببینند و بعد authorizationهایشان با هم رقابت کند. acquisition با `await WaitAsync(cancellationToken)` لغوپذیر است و پس از دستیابی دوباره `ThrowIfCancellationRequested` اجرا می‌شود؛ درخواست لغوشده هرگز وارد اجرای TPM نمی‌شود (اصلاح Finding باز بازبینی PR #1015).
- تست‌های رگرسیون swtpm: `ConcurrentAuthFailures_AcrossAdapterInstances_CannotEscalateDictionaryAttackCounter` (شش anchor مستقل هم‌زمان: دقیقاً یک شکست واقعی، پنج رد پیش از ارسال) و `CancelledWhileWaitingForTheProcessGate_NeverEntersTpmExecution` (لغو در حال انتظار روی gate؛ extend لغوشده هرگز به TPM نمی‌رسد؛ شمارندهٔ DA صفر می‌ماند).
- این gate بین چند فرایند/ماشین توزیع نمی‌شود؛ کنترل TPM همچنان fail-closed است و هیچ سیاست امنیتی کاهش نیافته است.
