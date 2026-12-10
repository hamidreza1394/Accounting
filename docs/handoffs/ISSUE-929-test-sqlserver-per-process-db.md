# Handoff — جداسازی دیتابیس تست SQL Server به‌ازای هر پردازش

- Issue: 929 (مرحلهٔ ۱۲ مأموریت؛ ناپایداری تست‌ها)
- شاخه: `claude/test-sqlserver-per-process-db`
- تاریخ: 2026-12-10

## ریشهٔ مسئله
Fixture فعال‌سازی (`ResetAsync`) و `EnsureSchemaAsync` دیتابیس مشترک `FaranouTests*` را `DROP`/`Migrate` می‌کنند. داخل یک پردازش، xUnit کالکشن `DisableParallelization` را انحصاری اجرا می‌کند، پس Race داخلی نیست. تداخل فقط وقتی رخ می‌دهد که دو پردازش `dotnet test` هم‌زمان یک نام دیتابیس را شریک شوند. تحلیل قبلی («Race بین Fixtureها») دقیق نبود و با این شواهد اصلاح می‌شود.

## تغییر
فقط زیرساخت تست: `IntegrationDatabase` در `tests/Template.Tests/Integration/FaranouApplicationFactory.cs`. با `FARANOU_TEST_SQLSERVER_ISOLATE=1` نام دیتابیس هر پردازش `<نام>_i<GUID 32 hex>` می‌شود (همهٔ تست‌هایی که از `SqlServerConnectionString` مشتق می‌گیرند یکسان اثر می‌گیرند) و در `ProcessExit` به‌صورت Best-effort حذف می‌شود. GUID (نه ProcessId) یکتایی بین ماشین‌ها و Agentهای متصل به یک SQL Server را تضمین می‌کند؛ طول نام کنترل می‌شود (حداکثر 128 با 34 نویسهٔ پسوند و خطای صریح)؛ DBهای یتیم قدیمی‌تر از 6 ساعت با الگوی دقیق `<نام>_i<32 hex>` پیش از شروع پاک می‌شوند (پس از Crash)؛ حذف فقط برای نام با همین الگو انجام می‌شود، نه هر `FaranouTests*`. نام بدون پیشوند `FaranouTests` دست‌نخورده می‌ماند تا گارد ایمنی همچنان رد کند. پیش‌فرض بدون تغییر است؛ هیچ تستی حذف، Skip یا تضعیف نشد. کد محصولی، Migration و Gate تغییر نکرد.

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
