# Handoff — جداسازی دیتابیس تست SQL Server به‌ازای هر پردازش

- Issue: 929 (مرحلهٔ ۱۲ مأموریت؛ ناپایداری تست‌ها)
- شاخه: `claude/test-sqlserver-per-process-db`
- تاریخ: 2026-12-10

## ریشهٔ مسئله
Fixture فعال‌سازی (`ResetAsync`) و `EnsureSchemaAsync` دیتابیس مشترک `FaranouTests*` را `DROP`/`Migrate` می‌کنند. داخل یک پردازش، xUnit کالکشن `DisableParallelization` را انحصاری اجرا می‌کند، پس Race داخلی نیست. تداخل فقط وقتی رخ می‌دهد که دو پردازش `dotnet test` هم‌زمان یک نام دیتابیس را شریک شوند. تحلیل قبلی («Race بین Fixtureها») دقیق نبود و با این شواهد اصلاح می‌شود.

## تغییر
فقط زیرساخت تست: `IntegrationDatabase` در `tests/Template.Tests/Integration/FaranouApplicationFactory.cs`. با `FARANOU_TEST_SQLSERVER_ISOLATE=1` نام دیتابیس هر پردازش `<نام>_i<GUID 32 hex>` می‌شود (همهٔ تست‌هایی که از `SqlServerConnectionString` مشتق می‌گیرند یکسان اثر می‌گیرند) و در `ProcessExit` به‌صورت Best-effort حذف می‌شود. GUID (نه ProcessId) یکتایی بین ماشین‌ها و Agentهای متصل به یک SQL Server را تضمین می‌کند؛ طول نام کنترل می‌شود (حداکثر 128 با 34 نویسهٔ پسوند و خطای صریح)؛ DBهای یتیم (پس از Crash) با الگوی دقیق `<نام>_i<32 hex>`، بدون Session و با قفل مالکیت قابل‌گرفتن پیش از شروع پاک می‌شوند (جزئیات در بخش «اصلاح مالکیت»)؛ حذف فقط برای نام با همین الگو انجام می‌شود، نه هر `FaranouTests*`. نام بدون پیشوند `FaranouTests` دست‌نخورده می‌ماند تا گارد ایمنی همچنان رد کند. پیش‌فرض بدون تغییر است؛ هیچ تستی حذف، Skip یا تضعیف نشد. کد محصولی، Migration و Gate تغییر نکرد.

## تست (واقعی، SQL Server 2022 آزمایشی)
| سناریو | اجرا | موفق | ناموفق |
|---|---|---|---|
| `FirstActivation` ‖ `HttpSecurityTests` هم‌زمان، بدون Isolation | FA 24، HS 48 | FA 24، HS 0 | HS 48 |
| همان دو هم‌زمان، با Isolation | FA 24، HS 48 | FA 24، HS 48 | 0 |
| `HttpSecurityTests` تنها، بدون Isolation | 48 | 48 | 0 |
| `FirstActivation` ‖ `CustomerOfflineRevocation` هم‌زمان (هر دو حالت) | 24 و 25 | همه | 0 |
پس از اجرا، دیتابیس‌های `_p<pid>` حذف شده بودند (فقط `FaranouTests` پایه باقی ماند).

اجرا نشد: کل `Template.Tests`، Vendor.Host.Tests، ClientApp، TPM/Windows واقعی.

## محدودیت
CI تک‌پردازشی است و تغییری نمی‌کند؛ مقدار این PR برای اجرای هم‌زمان محلی/Agentها است. فعال‌سازی پیش‌فرض نیاز به تأیید جدا دارد (چون باید در CI هم سنجیده شود).

## اصلاح پس از بازبینی (2026-12-10)
اثبات مجدد: `FirstActivation` ‖ `HttpSecurityTests` هم‌زمان با Isolation: 24/24 و 48/48. DBهای هر پردازش پاک شدند. دو DB تقلبی (`FaranouTests_other` و یک نام با الگوی درست ولی تازه) دست‌نخورده ماندند. پاک‌سازی DB یتیم قدیمی‌تر از 6 ساعت با تست خودکار سنجیده نشد (ساخت DB با create_date قدیمی ممکن نیست)؛ فقط عدم حذف موارد تازه و بیگانه اثبات شد.

## اصلاح مالکیت (2026-12-10، پس از نگرانی CodeRabbit دربارهٔ حذف DB پردازش زنده)
- مشکل: «قدیمی بودن» یا «نداشتن Session» ثابت نمی‌کند مالک مرده است (پردازش زندهٔ بی‌کار یا متوقف).
- راه‌حل اصولی: هر پردازش، پیش از ساخت DB، یک قفل `sp_getapplock` (`LockOwner=Session`، منبع `faranou-test-db:<نام DB>`) روی اتصال غیرPool به `master` می‌گیرد و تا پایان عمر پردازش نگه می‌دارد؛ SQL Server با پایان Session (حتی Crash/kill) قفل را آزاد می‌کند. Sweep فقط وقتی DB را حذف می‌کند که نام دقیق `<نام>_i<32 hex>` باشد، Session نداشته باشد و **قفل قابل‌گرفتن باشد**؛ حذف بدون `ROLLBACK IMMEDIATE`. سن فقط شرط کمکی است.
- تست جدید `IsolatedDatabaseOwnershipTests` (SQL Server واقعی): مالک زنده با قفل، بدون Session و «قدیمی» حذف نمی‌شود؛ DB دارای Session حذف نمی‌شود؛ نام غیر-hex و DB بیگانه حذف نمی‌شود؛ DB بی‌مالک حذف می‌شود؛ پس از پایان Session مالک، حذف انجام می‌شود؛ گرفتن دوبارهٔ قفل رد می‌شود. 2/2 موفق.
- بررسی حساسیت (Mutation): با غیرفعال‌کردن موقت بررسی قفل، تست «مالک زنده» شکست خورد؛ سپس کد بازگردانده شد.
- اجرای هم‌زمان `FirstActivation` ‖ `HttpSecurityTests` با Isolation: 24/24 و 48/48؛ پس از اجرا هیچ DB با پیشوند `FaranouTests` باقی نماند.
- اجرا نشد: کل `Template.Tests`، Windows، CI چندپردازشی (CI تک‌پردازشی است).

## بررسی مجدد نگرانی «پردازش زندهٔ متوقف» با پردازهٔ واقعی (2026-12-10، افزوده)
- نتیجهٔ بررسی: نگرانی CodeRabbit معتبر بود و در Head فعلی با قفل Session رفع شده است (نظر CodeRabbit به commit قدیمی‌تر `1e8c89b` اشاره داشت). منطق مالکیت بدون تغییر ماند.
- شکاف باقی‌مانده در تست‌ها: «مالک زنده» فقط با یک اتصال قفل داخل همان پردازش شبیه‌سازی می‌شد. تست جدید `Sweep_NeverDropsTheDatabaseOfARealLiveProcess_EvenWhenItIsSuspended_AndSweepsItOnceTheProcessIsKilled` یک پردازهٔ واقعی جدا (`dotnet Template.Tests.dll`، تست `OwnershipHolderChildProcess` که بدون متغیرهای محیطی Skip می‌شود) را می‌سازد؛ فرزند قفل را می‌گیرد، DB را می‌سازد و هیچ Session در DB خودش ندارد (اثبات با `sys.dm_exec_sessions` = 0). پردازه با `SIGSTOP` متوقف می‌شود و سه Sweep متوالی (با سن «کافی») DB را حذف نمی‌کنند؛ سپس `SIGKILL` و Sweep بعدی DB را پاک می‌کند.
- بررسی حساسیت: با غیرفعال‌کردن موقت بررسی قفل در Sweep، همین تست با پیام «a suspended LIVE process must keep its database» شکست خورد؛ کد بازگردانده شد.
- نتایج (SQL Server 2022 واقعی): کلاس `IsolatedDatabaseOwnershipTests` سه بار پیاپی: اجرا 4، موفق 3، Skip 1 (تست فرزند بدون متغیر محیطی، مورد انتظار)، ناموفق 0. دو پردازهٔ هم‌زمان `TradeLicensedRuntimeHttpTests` با `FARANOU_TEST_SQLSERVER_ISOLATE=1`: هر دو 1/1 موفق؛ پس از اجرا هیچ DB با پیشوند `FaranouTests` باقی نماند.
- محدودیت: اگر اتصال قفل (اتصال غیرPool به master) به‌دلیل قطع شبکه/تعلیق ماشین از سمت سرور بسته شود در حالی که پردازش زنده است، قفل آزاد می‌شود و DB آن قابل Sweep است. این سناریو (سرور راه‌دور ناپایدار) آزمایش نشده؛ برای SQL Server محلی/Docker موضوعیت کمی دارد. تست فقط روی Linux (SIGSTOP/SIGKILL) اجرا می‌شود. اجرا نشد: کل `Template.Tests`، Windows.
