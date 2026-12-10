# Handoff — kill واقعی پردازه بین Import و Apply (Mission D)

- Issue: UNNUMBERED
- شاخه: `claude/vendor-v3-process-kill-recovery` (روی شاخهٔ #957؛ مستقل از #958)

## خلاصه
تست جدید `FirstActivation_RealProcessKillBetweenImportAndApply_RecoversOnANewProcess_IsIdempotent_AndRejectsAnotherBundle` یک Customer Host واقعی را در پردازهٔ سیستم‌عاملی جدا (پروژهٔ کمکی `tests/Customer.ActivationProcessHost`، Kestrel واقعی، SQL Server 2022 واقعی) اجرا می‌کند. Host A دقیقاً پس از commit شدن Import و قبل از اولین write مرحلهٔ Apply (insert کلید `ProvisioningRequestClaim`) متوقف می‌شود و با SIGKILL (`Process.Kill`, exit code 137) کشته می‌شود؛ سپس پردازه‌های جدید B و C روی همان دیتابیس بالا می‌آیند.

## رفتار تأییدشده (شاهد: خروجی تست)
- پیش از kill: licenses=1, users=0, companies=0, claims=0؛ Audit: `InstallationIdentityEnrolled`=1، `LicenseImported`=1، بدون `InstallationActivationApplied`. درخواست HTTP در جریان بود و پس از kill بدون پاسخ شکست خورد.
- پس از kill: وضعیت DB بدون تغییر نسبت به قبل از kill (همان License Id).
- Host B: phase=`bootstrap_pending`؛ Bundle متفاوت (sequence 2) → 409 `activation_closed` و هیچ نوشتنی (Audit رد = 1).
- همان Bundle → 200 و (1,1,1,1) و `alreadyActivated=false`؛ Audit: `ProvisioningApplied`=1، `InstallationActivationApplied`=1.
- Replay روی همان پردازه و روی پردازهٔ سوم C (پس از kill دوم): 200 با `alreadyActivated=true`، شناسه‌های License/User/Company دقیقاً ثابت، بدون رکورد تکراری، بدون Audit موفقیت تکراری.
- Bundle متفاوت پس از بازیابی: باز هم 409 `activation_closed`؛ Audit نهایی: رد=2، `LicenseImported`=1، `ProvisioningApplied`=1، `InstallationActivationApplied`=1.
- قفل SQL (applock) با مرگ پردازه آزاد شد (Host B بدون انتظار فعال‌سازی را کامل کرد).
- مدل `bootstrap_pending` بدون هیچ تغییری در کد Production کافی بود؛ نقص صحت داده یا Recovery دیده نشد.

## اجرا (SQL Server 2022 واقعی در Docker؛ `-- -method` روی Vendor.Host.Tests)
- `dotnet build tests/Vendor.Host.Tests -c Release`
- `dotnet run --project tests/Vendor.Host.Tests -c Release --no-build -- -method "*RealProcessKill*"` ← سه اجرای پیاپی: هر بار اجرا 1، موفق 1، ناموفق 0، رد‌شده 0، اجرا‌نشده 0.
- `... -- -class "Faranou.Vendor.Host.Tests.VendorV3SubjectEntitlementTests"` ← اجرا 49، موفق 49، ناموفق 0، رد‌شده 0، اجرا‌نشده 0.

## محدودیت‌ها و Stand-inهای اعلام‌شده
- نقطهٔ توقف «اولین write مرحلهٔ Apply» است (هوک EF `SaveChangesInterceptor` در پردازهٔ کمکی تست)؛ هیچ تغییری در کد Production نیست. خواندن‌های اولیهٔ Apply پیش از آن ممکن است انجام شده باشند.
- Stand-in: اثبات هویت/کلید نصب (Windows CNG)، امضاکنندهٔ acknowledgement، و وضعیت ابطال فایل‌محور (که از kill جان سالم به در می‌برد). این‌ها گواه Production برای CNG/TPM نیستند.
- پروژهٔ کمکی فقط تست است و به Solution یا بستهٔ انتشار اضافه نشده؛ توسط `ProjectReference` (بدون ReferenceOutputAssembly) همراه تست build می‌شود.
- kill در لحظهٔ میان‌تراکنشی خود Import (قبل از commit) و kill روی نقاط دیگر (مثلاً بین دو بسته در Bundle چندشرکتی) آزمایش نشده است.
- پاک‌سازی دیتابیس تست از `CustomerDatabase.DisposeAsync` موجود استفاده می‌کند (دیتابیس اختصاصی و یکتای همان تست).

## تکمیل بازبینی (2026-12-10، افزوده)
- بازبینی Diff: (۱) پورت اکنون توسط خود پردازهٔ فرزند با bind روی پورت 0 تخصیص و آدرس واقعی گزارش می‌شود (رفع race «تخصیص سپس bind»). (۲) پردازهٔ فرزند Watchdog دارد: با مرگ پردازهٔ والد یا پس از ۲۰ دقیقه خارج می‌شود تا هیچ پردازه/اتصال SQL یتیم نماند؛ این Watchdog جداگانه با والد مرده آزمایش نشده، فقط عدم خروج نابهنگام آن در اجراهای زنده دیده شد. (۳) ترتیب Dispose: Hostها پیش از دیتابیس تست آزاد می‌شوند و پوشهٔ موقت (شامل کلید دورریختنی) در `finally` پاک می‌شود. پس از اجراها پردازهٔ یتیمی باقی نبود.
- تست جدید HTTP: `FirstActivation_HttpReplayIsIdempotent_AndAnOlderBundleIsRejected_BeforeAndAfterRestartAndCompletion` (سه پردازهٔ جدا): Bundle جدیدتر (sequence 2) فعال می‌شود (200، `alreadyActivated=false`، یک شرکت)؛ Replay همان Bundle 200 و `alreadyActivated=true` با همان `companyReference` و بدون رکورد/Audit تکراری؛ Bundle قدیمی‌تر (sequence 1) → 409 `activation_closed` بدون نوشتن جز Audit رد؛ پس از SIGKILL و پردازهٔ جدید همین نتایج؛ پس از تکمیل نصب، هر دو Bundle → 409 `activation_closed`. Stand-in اعلام‌شده: تکمیل با تنظیم مستقیم `EnrollmentConsumedAtUtc` در SQL (جریان UI ثبت‌نام مدیر پوشش داده نشده).
- قرارداد واقعی که تست ثابت کرد: پس از Apply نصب تا تکمیل ثبت‌نام مدیر در `bootstrap_pending` می‌ماند و فقط Replay دقیقاً همان Bundle پذیرفته می‌شود؛ هر Bundle دیگر (چه قدیمی چه جدید) `activation_closed` است؛ پس از تکمیل، همه رد می‌شوند. کد خطای `license_sequence_replay_or_downgrade` مخصوص سرویس Import است و در مسیر HTTP فعال‌سازی ظاهر نمی‌شود.
- نتیجهٔ اجرا (SQL Server 2022 واقعی): دو تست kill/replay سه بار پیاپی هر بار 2 اجرا / 2 موفق / 0 ناموفق؛ کل کلاس V3: اجرا 50، موفق 50، ناموفق 0، رد‌شده 0، اجرا‌نشده 0.
