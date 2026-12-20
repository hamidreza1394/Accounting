# راهبرد آزمون

## رویکرد
- **TDD**: برای منطق جدید و پرریسک، ابتدا تست شکست‌خورده، سپس پیاده‌سازی و بازآرایی. لازم نیست هر تغییر نمایشی با TDD کامل انجام شود.
- **BDD**: معیارهای پذیرش با زبان قابل فهم کسب‌وکار نوشته شوند؛ در صورت نیاز به سناریوهای Given/When/Then از ابزار مناسب استفاده شود.
- Unit Test برای قوانین Domain/Application بدون دیتابیس یا شبکه.
- Integration Test برای EF Core، SQL Server، احراز هویت، Middleware و مسیرهای HTTP.
- تست‌های end-to-end فقط برای جریان‌های مهم و با محیط قابل تکرار.

## ساختار
`tests/Template.Tests` اکنون مجموعه‌ای از فایل‌های تست دارد (ورود، جداسازی شرکت، API، CSP، Master، Migration/مدل، DI دیتابیس، تست‌های Integration HTTP در `Integration/`)؛ ادعای قدیمی «فقط یک تست پایه» منسوخ است (2026-10-21). `BaselineTests.cs` فقط نمونه اتصال باقی مانده است. ۲۰۴ تست .NET در اجرای CI `39585708662` موفق گزارش شد؛ **وجود فایل تست به‌معنی اجرای موفق نیست** و این بازبینی مستنداتی تست اجرا نکرده است.

## فرمان‌ها
```bash
dotnet restore Template.sln
dotnet build Template.sln --no-restore --configuration Release
dotnet test Template.sln --no-build --configuration Release
```

## قاعده گزارش
نتیجه واقعی هر دستور، کد خروج، تست‌های اجراشده/نشده و علت شکست ثبت شود. اجرای موفق Build جایگزین تست عملکردی و بازبینی امنیتی نیست.


## تست‌های راه‌اندازی پایگاه داده (Issue #22؛ بازطراحی 2026-10-23)
وضعیت: `Implemented` در شاخه `feature/database-setup-redesign` (ادغام‌نشده). جزئیات رفتار: [`DATABASE_SETUP.md`](DATABASE_SETUP.md).

| فایل (`tests/Template.Tests/`) | محور | نیاز به SQL Server |
|---|---|---|
| `DatabaseSetupValidationTests` | پیش‌فرض‌ها (دیتابیس `Farano`، سرور خالی)، اعتبارسنجی همه فیلدها با هم، فهرست مجاز نام دیتابیس و نام سیستمی (NFKC)، طول‌ها، نبود نشت رمز در `ToString` | خیر |
| `DatabaseSetupServiceTests` | جدول طبقه‌بندی خطا، زنجیره گواهی/Authentication، پیام و راه‌حل هر کد، قواعد `ClassifyDatabaseState`، نبود `[Required]` ضمنی، میزبان اشتباه بدون ذخیره و بدون نشت راز، یک راه‌اندازی در لحظه، `SettingsCommand` | خیر |
| `DatabaseSetupPageTests` | رفتار `PageModel` (کد راه‌اندازی، خطای همه فیلدها، Windows بدون اعتبارنامه، فایل ناخوانا، Blocked بدون فرم، دروازه یک‌بارمصرف)؛ آزمون جهش Lead: با خاموش‌کردن اصلاح `ModelState`، ۴ تست شکست می‌خورد | خیر |
| `DatabaseSettingsStoreTests` | ماتریس رفتار Store، فایل قدیمی بایت‌به‌بایت دست‌نخورده، پشتیبان‌گیری و سقف ۱۰، شکست نوشتن اتمی، قفل، مجوز Unix، نبود نشت | خیر |
| `DatabaseSettingsLocationTests` | ترتیب مسیر، مسیر نسبی/داخل پوشه برنامه، مسیر واقعی (لینک)، `LocalApplicationData` خالی، ثابت‌های برند | خیر |
| `DatabaseSetupSqlServerTests` | ساخت دیتابیس+Migration+ذخیره رمزشده، دیتابیس منطبق/بیگانه/جدیدتر، نیمه‌Migration، رمز اشتباه، میزبان اشتباه | **بله** |
| `DatabaseSetupPageSqlServerTests` | جریان صفحه روی SQL Server واقعی | **بله** |
| `RenameMigrationSqlServerTests` (+ `RenameValidationMigrations.cs`) | رفتار واقعی `RenameColumn`/`RenameIndex` روی SQL Server: حفظ FK/AK/Index، Down دقیق، R1، پاک‌سازی دیتابیس `FaranouTests_Rename_*`؛ ساختار نمونهٔ مستقل، نه Migration اپلیکیشن | **بله** |
| `DatabaseSetupTestSupport.cs` | ابزار مشترک (پوشه موقت، ساخت تنظیمات قدیمی) | — |
| `Integration/CompanySetupRecordsSqlServerTests` | Migration `AddCompanySetupRecords` (#392): Collation دودویی ستون مرجع، یکتایی مرجع و یک‌به‌یک بودن با Company، `Restrict` روی حذف شرکت، بازگشت‌پذیری Up/Down | **بله** |
| `Integration/CustomerCompanyBoundProvisioningSqlServerTests` | بستهٔ شرکت‌محور v5 (#392): خوش‌مسیر + Replay قطعی، عدم-مجوز و Replay ACK رد، مرجع تکرار، ظرفیت با شمارش کل شرکت‌ها (Legacy شامل) و block-new، نبود سقف عددی، عدم اعتماد به نسخهٔ Superseded، Rollback اتمیک، Race هم‌زمانی روی SQL واقعی | **بله** |

- **قاعده Skip:** تست‌های SQL Server بدون `FARANOU_TEST_SQLSERVER` Skip می‌شوند؛ با `FARANOU_REQUIRE_SQLSERVER=1` نبود آن شکست است. دیتابیس‌های آزمون `FaranoTests_Setup_*` ساخته و حذف می‌شوند. دو تست مبتنی بر `chmod` (AccessDenied و LegacyUnreadable) روی Windows یا با root Skip می‌شوند؛ تست مجوز Unix روی Windows Skip می‌شود.
- **نتیجه اجرای Lead (2026-10-23، SDK 10.0.402):** `dotnet build Template.sln -c Release` ۰ خطا؛ `dotnet test Template.sln --no-build -c Release` با SQL Server 2022 واقعی: ۴۸۹ تست، ۴۸۷ موفق، ۰ ناموفق، ۲ Skip (دو تست `chmod` با root). بدون SQL Server طبق گزارش Agent پیاده‌ساز: ۴۶۹ موفق، ۲۰ Skip (Lead دوباره اجرا نکرد). E2E (`publish.sh`، `--migrate`، seed، Playwright): ۱۸ موفق، ۰ ناموفق. ClientApp: typecheck، `npm test` ۴۸ از ۴۸، build، `check:offline`. `scripts/check_static_assets.py` PASS. `git diff --check` تمیز. بررسی دستی Chromium (دسکتاپ ۱۲۸۰ و موبایل ۳۷۵): بدون خطای Console/CSP، بدون درخواست خارجی، بدون اسکرول افقی.
- **E2E صفحه راه‌اندازی:** `tests/e2e/specs/faranou.spec.mjs` به نشانه‌گذاری جدید به‌روزرسانی شد و موفق بود (AUD-2026-10-23-01 حل‌شد).
- **اجرا نشد:** Windows (DPAPI، Service، IIS، UNC، `HardenWindowsAcl` — فقط کامپایل شده)؛ Login SQL با رمز منقضی/غیرفعال (18470/18487/18488 فقط با جدول خالص)؛ CI؛ دو POST هم‌زمان روی HTTP (دروازه سرویس تست واحد دارد)؛ POST بوت‌استرپ Master روی HTTP؛ شکست تزریق‌شده وسط Migration (نیمه‌Migration با اعمال دستی اولین Migration شبیه‌سازی شده).

## تست‌های جریان ورود (Issue #30)
- `LoginAuthenticationTests` جریان PageModel را با `DatabaseContext` روی provider حافظه‌ای (`Microsoft.EntityFrameworkCore.InMemory`، فقط آزمون) و یک `IAuthenticationService` ثبت‌کننده اجرا می‌کند: فیلد خالی، نام کاربری ناموجود، رمز اشتباه، حساب غیرفعال، قفل موقت، ورود موفق، Remember Me، ثبت `LoginLog`/`LastLoginDateTime`، ارتقای هش قدیمی، حساب زیرساختی، `ReturnUrl` محلی و خارجی، و خطای زیرساخت.
- صدور کوکی با ثبت فراخوانی `SignInAsync` (scheme و `IsPersistent`) بررسی می‌شود؛ این آزمون جای آزمون HTTP واقعی روی مرورگر را نمی‌گیرد.
- `PasswordHashServiceTests` قالب جدید، salt یکتا، رد رمز اشتباه، پذیرش و درخواست ارتقای هش قدیمی و رد مقدار نامعتبر را پوشش می‌دهد.
- `LoginConfigurationTests` به‌صورت ایستا بررسی می‌کند که مقصد موقت `[Authorize]` دارد و فرم/ماژول حسابداری ندارد، صفحه ورود Anti-forgery و toggle رمز را حفظ کرده، و تنظیمات Cookie/ترتیب Middleware تغییر نکرده است.
- اجرای Migration روی SQL Server واقعی همچنان آزمون‌نشده است.


## تست‌های جداسازی شرکت و API (2026-10-20)
- (نام کلاس‌ها در `tests/Template.Tests/CompanyAccessTests.cs`) `CompanyAccessServiceTests`: در مدل فعلی legacy دسترسی فقط با عضویت فعال در Company فعال با نقش فعال؛ عدم دسترسی به Company دیگر، Company ناموجود و `Guid.Empty`؛ حساب غیرفعال؛ اثر فوری لغو عضویت؛ نادیده‌گرفتن Claim روی هویت احراز‌نشده. این تست‌ها رفتار کد قدیمی را پوشش می‌دهند، نه جداسازی D-087.
- `ApiEndpointTests`: فهرست شرکت‌ها فقط برای کاربر جاری، حساب زیرساختی بدون شرکت، 401 برای نشست قدیمی بدون شناسه، نمای کلی فقط با داده همان Company، 404 یکسان برای Company غیرمجاز و Company ناموجود، بی‌اثر بودن Claim جعلی `TenantId`، مسیرهای API. تست‌های cross-tenant و Tenant/Company consistency برای مدل هدف D-087 باید در S3-0 و PRهای اجرایی اضافه شوند.
- `ApiCookieAuthenticationEventsTests`: پاسخ 401/403 برای `/api` و حفظ Redirect صفحه ورود برای صفحات مرورگر.
- `SessionHardeningTests` و `SuccessfulSignIn_IssuesTheUserIdentifier_AndNoCompanyClaims`: خروج فقط با POST، Claim شناسه کاربر و نبود Claim شرکت.
- این تست‌ها Endpointها را مستقیم با EF Core InMemory اجرا می‌کنند؛ تست HTTP کامل با `WebApplicationFactory` و SQL Server واقعی بعداً اضافه شد (بخش «تست‌های Integration HTTP» پایین).

## تست‌های کلاینت React (`ClientApp`)
```bash
cd ClientApp && npm ci && npm run typecheck && npm test && npm run build && npm run check:offline
```
- `src/api/client.test.ts`: ارسال Cookie هم‌مبدأ، 401 → `UnauthenticatedError`، 404 بدون جزئیات، عدم نمایش متن خطای 5xx (نه عنوان، نه کد، نه detail)، رد پاسخ ناسازگار با قرارداد، Escape شناسه شرکت، ارسال توکن Anti-forgery در خروج، `ReturnUrl` فقط محلی.
- `src/api/errorContract.test.ts` (فاز ۳، ۱۱ assertion): ۵xx → فقط کد پایدار snake_case (بدون متن خام هرگز)، ۴xx → کد پایدار + correlation-id (۳۲ hex) + `isRetryable` + عنوان فارسی fallback، رد correlation-id نامعتبر (مشتری‌کنترل/۳۲-حرفه‌ـی غیرهگزن)، `isNetworkFailure` (TypeError / non-Error) و `connectionErrorMessage`.
- `src/components/ProvisioningEnrollmentPage.test.tsx`: فعال‌سازی حساب مدیر با توکن یک‌بارمصرف و درخواست با no-store؛ الحاق گذرواژه/تکرار گذرواژه، عدم نمایش متن بدنهٔ خطای سرور (۵xx) (فاز ۲)، عدم نمایش کد خام ۴xx (فاز ۳)، نمایش شناسهٔ پیگیری سرور-تولید (۴xx) (فاز ۳).
- `src/components/FirstActivationFlow.test.tsx` (فاز ۳): نمایش شناسهٔ پیگیری سرور-تولید در خطای ۴xx و عدم نمایش متن خام ۵xx (۸ تست).
- `src/components/LicenseActivationPage.test.tsx` (فاز ۳): نمایش شناسهٔ پیگیری سرور-تولید در خطای ۴xx و حفظ اولویت 401/403 → 503 → مپ کد → 409 (۱۶ تست).
- `src/App.test.tsx`: نمایش داده واقعی و تاریخ شمسی، حالت خالی (بدون شرکت/بدون دوره)، نمایش خطا به‌جای فهرست خالی و تلاش دوباره، انتقال به صفحه ورود، نادیده‌گرفتن شرکت آدرس که سرور برنگردانده، تغییر شرکت.
- `src/lib/date.test.ts`: تبدیل تاریخ میلادی ذخیره‌شده به شمسی بدون جابه‌جایی منطقه زمانی.
- `npm run check:offline` خروجی Build را برای منبع خارجی و وجود همه فایل‌های محلی (فونت، تصویر) بررسی می‌کند.


## تست‌های Integration HTTP (2026-10-20)
- `tests/Template.Tests/Integration` با `WebApplicationFactory<Program>` کل Pipeline واقعی را اجرا می‌کند: هدرها، Exception Handler، Cookie Authentication و اعتبارسنجی مجدد، Rate Limiting، Authorization، Anti-forgery، Routing، Razor Pages و API.
- **دیتابیس:** با متغیر `FARANOU_TEST_SQLSERVER` تست‌ها روی **SQL Server واقعی** اجرا می‌شوند؛ Schema با Migrationهای EF Core ساخته می‌شود و نام دیتابیس باید با `FaranouTests` شروع شود (حذف و دوباره ساخته می‌شود). CI یک Container از `mcr.microsoft.com/mssql/server:2022-latest` بالا می‌آورد و با `FARANOU_REQUIRE_SQLSERVER=1` اگر Provider واقعاً SQL Server نباشد یا Migration معلق باشد شکست می‌خورد. بدون متغیر، Provider حافظه‌ای استفاده می‌شود که **معادل SQL Server نیست** (بدون Constraint و ترجمه SQL).
- **اجرای هم‌زمان چند پردازش `dotnet test`:** Fixtureهای HTTP دیتابیس `FaranouTests*` را حذف و دوباره می‌سازند. داخل یک پردازش، xUnit کالکشن‌های `DisableParallelization` را انحصاری اجرا می‌کند و تداخلی نیست؛ اما دو پردازش جدا روی یک نام دیتابیس همدیگر را از بین می‌برند (مشاهدهٔ واقعی: ۴۸ از ۴۸ `HttpSecurityTests` هم‌زمان با `FirstActivation` شکست خورد). برای اجرای هم‌زمان، `FARANOU_TEST_SQLSERVER_ISOLATE=1` را تنظیم کنید: هر پردازش دیتابیس `<نام>_i<GUID>` می‌گیرد و هنگام خروج آن را حذف می‌کند؛ DB یتیم پس از Crash فقط وقتی پاک می‌شود که نام دقیقاً `<نام>_i<32 hex>` باشد، Session نداشته باشد و قفل مالکیت (`sp_getapplock` با `LockOwner=Session` روی `master`، نگه‌داشته‌شده تا پایان عمر پردازش مالک) قابل‌گرفتن باشد؛ سن یا نبود Session به‌تنهایی مدرک مالکیت نیست. پیش‌فرض بدون تغییر است (CI یک پردازش است).
- سناریوها: 401 بدون HTML برای API ناشناس؛ حفظ Redirect صفحات؛ ورود موفق با Cookie از نوع HttpOnly/Secure/SameSite=Lax و هویت درست؛ Remember Me؛ `ReturnUrl` محلی/خارجی؛ رمز اشتباه؛ رد فرم ورود بدون توکن؛ رد خروج API بدون توکن یا با توکن جعلی؛ خروج API و Razor فقط با POST و توکن معتبر؛ پایان نشست پس از غیرفعال‌سازی یا تغییر رمز؛ فقط شرکت‌های دارای عضویت/شرکت/نقش فعال؛ قطع دسترسی در درخواست بعد از لغو عضویت؛ 404 یکسان برای شرکت دیگران و ناموجود؛ شناسه غیر GUID؛ نبود داده شرکت دیگر در پاسخ؛ پاسخ خطای عمومی بدون اسرار؛ هدرها و CSP؛ 429 برای API و ارسال فرم ورود؛ حساب زیرساختی.
- اجرای محلی با SQL Server (فقط دیتابیس آزمایشی):
  ```powershell
  $env:FARANOU_TEST_SQLSERVER = "Server=localhost;Database=FaranouTests;Trusted_Connection=True;TrustServerCertificate=True"
  dotnet test Template.sln --configuration Release
  ```

## بررسی منابع آفلاین کلاینت
`ClientApp/scripts/offline-check.mjs` (تست‌ها: `offline-check.test.mjs`) روی خروجی واقعی Build و نیز روی خروجی Publish اجرا می‌شود. HTML (`src`/`href`/`srcset`)، CSS (`url()`/`@import`، نسبت به خود فایل CSS)، JS (`import()` با رشته ثابت، `new URL(..., import.meta.url)`، فهرست Preload ویت، و رشته‌های ثابت با پسوند منبع) بررسی می‌شوند؛ Query string و Fragment برای یافتن فایل حذف می‌شوند. **محدودیت:** آدرس‌هایی که در زمان اجرا ساخته می‌شوند (الحاق رشته، داده API، محتوای کاربر) با اسکن ایستا قابل کشف نیستند؛ قبولی این بررسی شاهد است، نه تضمین کامل استقلال از اینترنت.

## Publish و Smoke Test
`scripts/publish.sh` و سپس `scripts/smoke-published-app.sh` در Job `publish` اجرا می‌شوند: `/app/` و مسیر داخلی کلاینت (همان index.html با CSP سخت‌گیرانه و `Cache-Control: no-cache`)، همه Bundleهای ارجاع‌شده، فونت و تصویر محلی، 401 برای API ناشناس و رندر فرم ورود. Smoke test به دیتابیس متصل نمی‌شود.


## تست‌های آمادگی Production (2026-10-20)
| حوزه | تست | محیط اجرا |
|---|---|---|
| محافظ پوشه خروجی Bash | `scripts/tests/publish-output.test.sh` (۲۲ حالت، هر حالت ردشده بقای فایل نگهبان را بررسی می‌کند) | CI Linux، و محلی |
| محافظ پوشه خروجی PowerShell | `scripts/tests/publish-output.tests.ps1` | CI: PowerShell 7 روی Linux و **Windows واقعی** |
| انتشار کامل با `publish.ps1` | Job `publish-windows` | CI Windows |
| Proxy، HSTS، HTTPS، Rate Limiting، AllowedHosts | `Integration/DeploymentConfigurationTests` | CI، SQL Server |
| مهاجرت Master | `MasterCredentialTests` | CI |
| نبود inline، گزارش CSP، حروف دقیق URLهای CSS | `ContentSecurityPolicyTests` | CI |
| **E2E مرورگر** | `tests/e2e` (Playwright/Chromium ← سرور منتشرشده در Production ← SQL Server 2022 واقعی)، ۱۲ سناریو (بعدها گسترش‌یافته؛ در بازطراحی انتخاب‌گر 2026-10-23 به ۲۴ تست رسید: همنام‌ها، سال بایگانی، تغییر سریع سال، ورود بدون دوبار ارسال، منابع محلی) | CI Job `e2e` |

**دامنهٔ اجرای Jobهای `e2e` و `publish-windows` (2026-12-19):** این دو Job هم‌زمان با `build-and-test` شروع می‌شوند (پیش‌نیازشان فقط `secret-scan` و `changes` است) و هر دو باید موفق شوند؛ چکی حذف نشده است. Job `changes` فقط در Pull Request بررسی می‌کند که **همهٔ** مسیرهای تغییرکرده در فهرست سبک باشند: `Vendor/**`، `Vendor.sln`، `VENDOR_FINAL_COMPLETION_MATRIX.md`، `tests/Vendor.*`، `tests/vendor-ui/**`، `docs/**`، `README.md`، `AGENTS.md`، `CLAUDE.md`، پوشه‌های Agent/Skill و فایل‌های metadata مخزن، و فقط `.github/scripts/**` و Workflowهای `vendor-ci.yml`، `semgrep.yml`، `pullfrog.yml`. اگر چنین باشد `e2e` و `publish-windows` **Skipped** می‌شوند (یعنی اجرا نشدند، نه موفق). هر مسیر دیگر (از جمله `Licensing.Contracts`، `Directory.*.props`، `global.json`، `deploy/**` و خود `dotnet.yml`)، هر ابهام (رویداد غیر PR، نبود merge commit، diff خالی) و هر push روی `main` کل مجموعه را اجرا می‌کند. مبنا: `Template.sln` هیچ پروژهٔ Vendor ندارد و G2 مانع ورود Vendor به خروجی publish مشتری است؛ تست‌های Vendor در `vendor-ci.yml` اجرا می‌شوند. اگر روزی کد مشتری به پروژه‌ای زیر `Vendor/` وابسته شود، این فهرست باید بازنگری شود. اگر خود Job `changes` شکست بخورد، دو Job سنگین **اجرا می‌شوند** (fail-open؛ فقط `customer=false` صریح آن‌ها را skip می‌کند) و همچنان به موفقیت `secret-scan` وابسته‌اند. `secret-scan`، `client`، `build-and-test`، `publish-scripts` و `publish` همیشه اجرا می‌شوند.

**تشخیص TPM در Job `e2e` (2026-12-19):** `e2e` گاهی در مرحلهٔ «Check that both server variants start» با `offline_revocation_state_unavailable` شکست می‌خورد. در لحظهٔ یک شکست واقعی TPM دیسپوزبل در حالت `inLockout` بود (قفل Dictionary-Attack؛ `MAX_AUTH_FAIL` برابر ۳). برای بررسی دفعهٔ بعد، پیش از `check-servers.sh` وضعیت DA چاپ می‌شود و فقط هنگام شکست مرحلهٔ `TPM diagnostics after a failed E2E` (فقط‌خواندنی؛ بدون چاپ Auth) لاگ `swtpm`، پیام‌های TPM کرنل، ناحیهٔ عمومی NV index، وضعیت DA و کد پاسخ یک خواندن مجاز را نشان می‌دهد. علت ریشه‌ای هنوز اثبات نشده است.

**شکست احراز هویت TPM و Lockout (2026-12-19، Issue #1008):** شواهد واقعی `main` نشان داد پیش از `check-servers.sh` شمارندهٔ DA صفر بود و پس از آن سه شکست احراز هویت پشت‌سرهم TPM را قفل کرد. پس از اولین شکست Extend، ردیف pending در دیتابیس می‌ماند و هر خواندن بعدی (Login، وضعیت لایسنس، فرایند تازه) دوباره Extend مجاز می‌فرستاد. `Tpm2NvExtendRollbackAnchor` اکنون (۱) کد پاسخ واقعی TPM را بدون هیچ راز در `FailureDetail` ثبت می‌کند (`tpm_rc=0x… code=… command=…`) و `TpmAnchoredOfflineRevocationStateStore` آن را لاگ می‌کند؛ (۲) پس از `AuthFail`/`BadAuth`/`Lockout` تا ۵ دقیقه هیچ دستور TPM نمی‌فرستد و در این مدت fail-closed گزارش می‌دهد (`paused_after_tpm_authorization_failure`)؛ (۳) دسترسی به TPM را تک‌صف می‌کند. سیاست DA، `MAX_AUTH_FAIL`، ویژگی‌های NV index و اعتبارسنجی‌ها تغییر نکرد. **علت اولین شکست هنوز اثبات نشده است**؛ شکست بعدی `e2e` اکنون `tpm_rc` واقعی را در لاگ سرور نشان می‌دهد.

**سناریوهای E2E:** صفحه ورود با فونت محلی و بدون نقض CSP؛ رد رمز اشتباه و حساب غیرفعال؛ Cookie از نوع HttpOnly و نمایش فقط شرکت‌های خود در خانه Razor؛ Remember Me؛ داشبورد React با داده واقعی، تغییر شرکت و نادیده‌گرفتن شناسه شرکت بیگانه؛ 404 یکسان برای شرکت دیگران و شرکت ناموجود؛ رد خروج API بدون توکن و خروج با دکمه داشبورد؛ خروج Razor (GET خارج نمی‌کند)؛ بازگشت از نشست منقضی با `ReturnUrl`؛ پایان نشست باز پس از غیرفعال‌سازی؛ صفحات مدیریت Master؛ صفحه راه‌اندازی اولیه. همه زیر CSP اجباری. Seed با حساب‌ها و رمزهای تصادفی هر اجرا انجام می‌شود (`tests/e2e/seed.mjs`).

تست‌های Mock یا InMemory معادل E2E یا SQL Server معرفی نمی‌شوند. E2E فقط در CI اجرا شد؛ راهنمای اجرای محلی در `tests/e2e/README.md` است.


## وضعیت و شکاف‌ها (2026-10-21)
- **شاهد CI:** اجرای `39585708662` — ۲۰۴ تست .NET روی SQL Server 2022، ۱۲ E2E، اسکن NuGet بدون مورد. این سند اجرای جدید ادعا نمی‌کند.
- **ناهمخوانی دستور (حل‌شد، 2026-10-23):** علت تفاوت SDK بود، نه Runner: در SDK `10.0.113` (باند 10.0.1xx) فرمان `dotnet test Template.sln` خطای «should be via '--solution'» می‌داد؛ در SDK `10.0.402` که `global.json` (`rollForward: latestFeature`) می‌پذیرد و CI می‌گیرد، هر دو شکل `dotnet test Template.sln --no-build ...` و `dotnet test --solution Template.sln --no-build ...` اجرا شدند (شاهد در بخش «نتیجهٔ واقعی» پایین). فرمان رسمی همان `AGENTS.md` است؛ `scripts/dev/install-dotnet.sh` همان SDK CI را نصب می‌کند.
- **تست‌های لایسنس:** هیچ تستی وجود ندارد چون قابلیتی پیاده‌سازی نشده (`NotImplemented`). تست‌های پذیرش آینده در ADRهای D-022..D-028 و `docs/LICENSING_THREAT_MODEL.md` فهرست شده‌اند؛ هر کدام فقط پس از اجرای واقعی `Verified` می‌شود.
- تست صریح «نقش Admin قدیمی به داده شرکت غیرعضو دسترسی ندارد» برای افزودن پیشنهاد می‌شود (D-029).
- تست ایستا «بسته Publish مشتری فاقد کلید خصوصی/کد فروشنده است» برای آینده (D-021).

## تست‌های انتخاب شرکت و دوره مالی (D-031) — 2026-10-21
- **.NET** (`tests/Template.Tests/WorkContextTests.cs`، `Integration/WorkContextHttpTests.cs`): قواعد `EntryMode` (بدون شرکت، بدون دوره باز، ورود مستقیم، انتخاب لازم)، سیاست دوره (Open=ReadWrite، Closed=ReadOnly، Archived غیرقابل‌ورود؛ D-032)، انتخاب معتبر/شرکت غیرمجاز/دوره شرکت دیگر/دوره ناموجود/دوره بایگانی‌شده، ورود به دوره بسته به‌صورت فقط‌خواندنی، رویدادهای ممیزی Selected/Changed/Denied، اعتبارسنجی مجدد پس از تغییر وضعیت دوره، Cookie (دست‌کاری، انقضا، کاربر یا ورود دیگر)، لغو عضویت، Anti-forgery، 401 بدون `SessionId`، حساب زیرساختی. نتیجه محلی: ۲۵۳ از ۲۵۳ موفق، و ۴۸ از ۴۸ تست کلاینت (Provider حافظه‌ای؛ نه SQL Server).
- **کلاینت** (`App.test.tsx`، `WorkContextSelector.test.tsx`): ورود مستقیم، چند شرکت، چند دوره، مسدودی‌ها، لیست قدیمی (404/409)، خطای سرور بدون جزئیات، جلوگیری از ارسال دوباره، نشست منقضی، تغییر زمینه، آستانه جست‌وجو. نتیجه محلی: ۴۶ از ۴۶ موفق (شامل `lib/search.test.ts` و آزمون‌های چیدمان طرح جدید).
- **E2E** (`tests/e2e/specs/faranou.spec.mjs`، `seed.mjs` با کاربران `dave` و `erin`): اجرا فقط در CI با SQL Server؛ در این محیط اجرا نشد.
- **بررسی بصری:** با Chromium و API شبیه‌سازی‌شده (دسکتاپ ۱۲۸۰ و موبایل ۳۹۰، RTL، بدون اسکرول افقی، بدون خطای اسکریپت) برای صفحه انتخاب و هر دو صفحه مسدود؛ داشبورد و نوار زمینه با داده واقعی بصری بررسی نشد.


## آزمون بار و هم‌زمانی ابری (Issue #49، 2026-10-22)

- در ممیزی مخزن، سناریوی load/stress/soak قابل اجرا و گزارش معتبر برای 100 کاربر یافت نشد؛ بنابراین ظرفیت فعلی `NotVerified` است. تست‌های Unit/Integration/E2E یا CI سبز، جای آزمون بار را نمی‌گیرند.
- مرجع برنامه و خروجی الزامی: `docs/CLOUD_CONCURRENCY_READINESS.md`. پرامپ اجرایی: `docs/prompts/CLOUD_CONCURRENCY_IMPLEMENTATION_PROMPT.md`.
- هدف اولیه پیشنهادی: ramp-up تدریجی تا 100 VU، آزمون رشد تا 150/200 VU و soak حداقل 30 دقیقه؛ p95 حداکثر 2 ثانیه برای endpointهای معمول منتخب و خطای غیرمنتظره کمتر از 1% به‌عنوان هدف اولیه، نه SLA تضمین‌شده.
- آزمون فقط در staging/محیط ایزوله با داده مصنوعی و اجازه صریح اجرا شود. ثبت commit SHA، مشخصات برنامه/میزبان/SQL، مدل بار، p50/p95/p99، throughput، خطاها، CPU/RAM، GC/ThreadPool، SQL waits، pool saturation و deadlock الزامی است.
- برای ماژول حسابداری که هنوز پیاده‌سازی نشده، آزمون نوشتن مالی واقعی ادعا نشود. وقتی ثبت سند/گزارش اضافه شد، تراکنش اتمیک، idempotency، شماره‌گذاری، رقابت نوشتن و invariantهای مالی باید در آزمون‌های جدا پوشش داده شوند.

## تست‌های گروه شرکتی (D-033/D-034) — 2026-10-22
- **قواعد دامنه (Unit):** هم‌پوشانی بازه عضویت/مالکیت، درصدها، جمع ≤ ۱۰۰، کنترل یگانه، چرخه کنترلی و مجاز بودن مالکیت متقابل اقلیت.
- **سرویس (Provider حافظه‌ای و SQL Server):** ایجاد گروه، افزودن/پایان عضویت، ثبت مالکیت، تعیین محدوده اجرا؛ تست‌های منفی دسترسی: بدون مجوز، مجوز فقط در مالک، شرکت غیرعضو، شناسه دست‌کاری‌شده گروه/شرکت/دوره/پروفایل، کاربر/عضویت/شرکت/نقش غیرفعال.
- **Migration (SQL Server):** اعمال روی دیتابیس آزمایشی دارای داده قبلی، قیدهای CHECK و FK ترکیبی دوره مالی، idempotent بودن درج کاتالوگ.
- نتایج واقعی اجرا در handoff همین کار ثبت می‌شود؛ گزارش تجمیعی عددی تست ندارد چون پیاده‌سازی نشده است.

### نتیجه واقعی (2026-10-22، .NET SDK 10.0.402، کانتینر SQL Server 2022)
- `dotnet test --solution Template.sln --no-build --configuration Release` با `FARANOU_TEST_SQLSERVER` و `FARANOU_REQUIRE_SQLSERVER=1` → `total: 305, failed: 0, succeeded: 305, skipped: 0` (پایه پیش از تغییر: ۲۵۳ از ۲۵۳).
- همان فرمان بدون SQL Server → ۳۰۱ موفق، ۴ Skip (چهار تست `CorporateGroupSqlServerTests` عمداً فقط با SQL Server اجرا می‌شوند؛ در CI با `FARANOU_REQUIRE_SQLSERVER=1` نبود SQL Server شکست است، نه Skip).
- تست هم‌زمانی (دو درخواست موازی با یک کد گروه، ۵ بار در هر اجرا) سه بار پشت‌سرهم سبز؛ همین تست خطای واقعی (Deadlock پیچیده در `InvalidOperationException`) را پیش از اصلاح آشکار کرد.
- کلاینت React تغییری نکرد و تست‌های آن در این کار اجرا نشدند.

## نتیجهٔ واقعی محیط Cloud با اسکریپت‌های `scripts/dev` (2026-10-23)
محیط: Claude Code Cloud، Ubuntu 24.04، SDK `10.0.402` (نصب‌شده با `scripts/dev/install-dotnet.sh`؛ SHA-512 با فراداده رسمی تطبیق داده شد، که کنترل یکپارچگی است نه امضا)، Node 22.22.0، SQL Server 2022 در Docker (`scripts/dev/test-sqlserver.sh up`، `127.0.0.1:14333`). کد مبنا: `main` در commit `19d608e`.

| فرمان | نتیجه |
|---|---|
| `dotnet restore Template.sln` / `dotnet build Template.sln --no-restore -c Release` | کد خروج ۰؛ ۰ خطا، ۹۲۱ هشدار (روی SDK 10.0.113: ۹۲۷؛ تفاوت از Analyzer نسخهٔ SDK) |
| `dotnet test Template.sln --no-build -c Release` با `FARANOU_TEST_SQLSERVER` و `FARANOU_REQUIRE_SQLSERVER=1` | `total: 306, failed: 0, succeeded: 306, skipped: 0` (۲۶ ثانیه) |
| همان فرمان با `--solution` و بدون SQL Server | ۳۰۶ تست، ۳۰۲ موفق، ۴ Skip (`CorporateGroupSqlServerTests`)، ۰ ناموفق |
| E2E: `scripts/publish.sh` ← `Server.dll --migrate` ← `npm run seed` ← `./check-servers.sh` ← `npx playwright test` (Chromium واقعی، سرور منتشرشده، SQL Server واقعی) | `18 passed` (۴۴ ثانیه)؛ `check-servers.sh` هر دو حالت OK |

اجرا نشد: `npm test`/`npm run build` کلاینت React (مرحلهٔ `client` CI)، Windows (`publish-windows`)، ویندوز/PowerShell، Firefox/Safari.

## تست‌های نام کاربری ورود (PR #67)
- `RememberedUsernameTests` (Integration، SQL Server واقعی): ویژگی‌های کوکی، نبود رمز، بازیابی/عدم بازیابی، مقدار مشکوک و کدگذاری خروجی، حذف با ورود ناموفق.
- `tests/e2e/specs/faranou.spec.mjs`: به‌خاطرسپاری، خاموش‌کردن، ورود ناموفق، صفات Password Manager و یادداشت.

## تست‌های مرز مشتری، شرکت پیش‌فرض و برچسب‌های رابطه (D-038..D-040) — 2026-10-23
فهرست زیر نام تست‌های افزوده/اصلاح‌شده در کد است؛ **نتیجه اجرا در این سند ثبت نمی‌شود** (نتیجه واقعی را Lead در PR/handoff می‌آورد). CI اجرا نشده (سقف صورتحساب GitHub). Firefox، Safari، axe و HTTPS پشت Proxy اجرا نشدند.

- **`Integration/WorkContextHttpTests.cs` (افزوده‌ها):** `AGroupMemberWithoutOwnership_IsShownAsGroupMember_NeverAsIndependentOrParent`؛ `AGroupSpanningTwoBoundaries_OrAnUnprovisionedOne_IsNeverClassified`؛ `ACompanyWithAProvisionedBoundaryAndNoRelationship_IsIndependent_AndWithoutBoundaryIsUnknown`؛ `ProvisioningIsRepeatable_AndRefusesToSplitAnExistingRelationshipAcrossBoundaries`؛ `ConcurrentProvisioningOfTheSameCompanyWithDifferentBoundaries_LetsExactlyOneWin`؛ `TheDiagnostics_AreOperatorOnly_ReadOnly_AndExposeNoCompanyNames`؛ `JointControl_IsLabelledPerSide_AndSignificantInfluenceAsInvestorAndAssociate`؛ `ProvisioningManyCompanies_WritesABoundedAudit_AndRejectionsAreAuditedToo`.
- **`CorporateGroupServiceTests.LegacyRelationshipsOfAnotherBoundary_NeverChangeTheOutcomeOfAValidWrite`:** ردیف‌های قدیمی مرز دیگر/Provision‌نشده بر چرخه/درصد/کنترل یگانه یک نوشتن معتبر اثر ندارند.
- **Vitest:** دو تست جدید در `WorkContextSelector.test.tsx`: `shows the server-provided relationship labels in each row, several labels together, and never invents one` و `marks the saved default company without entering automatically`.
- **اصلاح تست‌های شکسته از قبل روی `main` (حذف نشدند):** `CorporateGroupSqlServerTests` (تست Migration: شرکت با SQL درج می‌شود چون مدل ستونی داشت که در Schema قدیمی نبود)؛ شش تست Vitest و یک تست E2E که هنوز قاعده منسوخ «چیزی پیش‌انتخاب نمی‌شود» (D-031) را می‌سنجیدند، به قاعده پذیرفته‌شده (D-040) به‌روز شدند.

- `ConcurrentProvisioningOfTheSameCompanyWithDifferentBoundaries_LetsExactlyOneWin` فقط روی SQL Server اجرا می‌شود (Serializable و Deadlock روی Provider حافظه‌ای معنا ندارند؛ بدون `FARANOU_TEST_SQLSERVER` رد می‌شود). تراکنش Serializable تخصیص مرز فقط روی Provider رابطه‌ای باز می‌شود.


## آزمون‌های قرارداد لایسنس (Issue #80 / D-045)
- آزمون مستقل: `dotnet test tests/Licensing.Contracts.Tests/Licensing.Contracts.Tests.csproj --configuration Release`.
- CI باید همین مجموعه را روی Linux در `build-and-test` و روی Windows در Job `publish-windows` اجرا کند؛ موفقیت فقط روی یک سیستم‌عامل برای تأیید سازگاری کافی نیست.
- بردار ثابت RFC 6979 برای ECDSA P-256/SHA-256 و امضای IEEE P1363 با طول دقیق 64 بایت؛ آزمون تغییر حتی یک فاصله در Payload برای اثبات امضا روی بایت‌های دقیق JSON.
- آزمون‌های ساختاری برای کد زیرسیستم ناشناخته و کد تکراری. کلیدهای ثابت آزمون فقط کلید عمومی و دادهٔ تست شناخته‌شده‌اند؛ کلید خصوصی صدور محصول هرگز در مخزن قرار نمی‌گیرد.


## گارد جداسازی سامانه فروشنده (D-041، Issue #95)
- تست `tests/Template.Tests/Architecture/VendorIsolationTests.cs` گراف `ProjectReference` پروژهٔ `Server` را مستقیم و ترنزیتیو می‌پیماید، هر ارجاع به `Vendor/**` و هر `PackageReference` با نام Vendor-محور را رد می‌کند.
- تست جداگانه بررسی می‌کند که `Licensing.Contracts` هیچ `ProjectReference` و هیچ `Compile`/`Content Link` به فایل خارج از پوشهٔ خودش نداشته باشد.
- تست منفی از یک گراف XML مصنوعی و موقت استفاده می‌کند که وابستگی ترنزیتیو به `Vendor` دارد؛ تست باید آن را تشخیص دهد. این fixture کد اجرایی Vendor را build یا اجرا نمی‌کند.
- در `Licensing.Contracts` نیز هر `ProjectReference`، هر وابستگی ASP.NET Core/EF Core/Vendor و هر `Compile`/`Content Link` بیرون از پوشه رد می‌شود. این گارد بخشی از `Template.sln` است و با فرمان‌های معمول `dotnet test Template.sln --configuration Release` اجرا می‌شود. نتیجهٔ واقعی CI روی PR باید قبل از اعلام `Verified` بررسی شود.
- این تست جایگزین G2/G3 نیست؛ G2 خروجی Publish را بررسی می‌کند و G3 اسکن اسرار در CI است. G4/G5 و allow-list کامل Publish هنوز جداگانه باید تعیین/پیاده‌سازی شوند.

## Vendor provisioning rejection acknowledgement allow-list (Issue #698)

- `ProvisioningAcknowledgementStateRules` accepts exactly six fixed rejection codes: the two existing parent/admin conflicts and the four company-bound outcomes emitted by the Customer v5 apply flow (`provisioning_license_not_installed`, `provisioning_not_entitled_for_company`, `provisioning_company_reference_conflict`, `provisioning_company_capacity_exceeded`).
- A verified signature does not make an arbitrary `ErrorCode` trusted. Unknown codes, free-form diagnostics and PII-like values are rejected before persistence; the request remains `PendingDelivery` and can be retried.
- The Vendor persists only the fixed allow-listed code as `FailureCode` when the verified `Rejected` acknowledgement is accepted. Exact signed retries are idempotent; a different acknowledgement for the same finalized request remains a conflict.
- SQL Server coverage belongs to `ProvisioningAcknowledgementSqlServerIntegrationTests` and must run with `FARANO_VENDOR_TEST_SQLSERVER` plus `FARANO_REQUIRE_VENDOR_SQLSERVER=1` in CI. This change does not modify `Server/**`, customer schema, migrations, canonical contracts, signing keys or the v5 issuance gate.

## ممیزی Vendor و checkpoint مستقل (Issue #105 / #107)
- `VendorAuditChainVerifierTests` آزمون‌های واحد برای رد metadata آزاد و شناسهٔ قابل‌شناسایی دارد.
- `VendorAuditChainIntegrationTests` در SQL Server واقعی یک دیتابیس موقت `FaranouVendorTests_<guid>` می‌سازد؛ ۱۶ نویسنده با DbContext مستقل هم‌زمان رخداد ثبت می‌کنند، زنجیره بررسی می‌شود و دستکاری محتوا باید با `event-content-mismatch` رد شود.
- در شاخهٔ `feat/issue-107-audit-checkpoint-contract`، `VendorAuditCheckpointTests` قرارداد canonical/versioned، نرمال‌سازی UTC، رد hash نامعتبر و تشخیص دستکاری را پوشش می‌دهد؛ `VendorAuditCheckpointIntegrationTests` روی SQL Server واقعی پیشروی checkpoint، جلوگیری از نوشتن تکراری و رد زنجیرهٔ دستکاری‌شده را بررسی می‌کند.
- CI باید `FARANO_VENDOR_TEST_SQLSERVER` و `FARANO_REQUIRE_VENDOR_SQLSERVER=1` را فراهم کند تا تست SQL Server بدون زیرساخت به Skip تبدیل نشود.
- **وضعیت این شاخه:** کد و تست‌ها ثبت شده‌اند، اما CI روی HEAD نهایی این PR هنوز اجرا/تأیید نشده است. هیچ store واقعی مستقل انتخاب یا ثبت نشده؛ fake store فقط برای تست قرارداد است و Production readiness اثبات نمی‌کند.


## Windows CNG customer acknowledgement signer (Issue #236)

- `tests/Template.Tests/Integration/WindowsCngCustomerProvisioningAcknowledgementSigningTests.cs` verifies key creation with export disabled, ECDSA P-256/64-byte P1363 signing, verification against the returned public SPKI, exact-payload binding, missing-key fail-closed behavior, explicit KSP selection and no TPM-to-Software-KSP fallback.
- The tests run in the Windows `publish-windows` job using xUnit v3's Microsoft Testing Platform filter: `dotnet test tests/Template.Tests/Template.Tests.csproj --configuration Release --filter-class Template.Tests.Integration.WindowsCngCustomerProvisioningAcknowledgementSigningTests`. Do not use VSTest's `--filter FullyQualifiedName~...` syntax with this MTP-enabled xUnit v3 project; it can select zero tests and fail the job.
- The Windows CI fixture uses `Microsoft Software Key Storage Provider` because hosted runners do not guarantee a TPM. This proves Windows CNG API behavior only; it does not prove a real TPM or any particular Windows Server TPM firmware/provider combination. A hardware acceptance test remains mandatory before Production enablement.
- Linux runs skip the Windows-only test class; no Linux ACK provider is included in this stage.

## Customer ACK trust rotation and revocation (Issue #236)

- `CustomerProvisioningAcknowledgementTrustStoreTests` covers configured public-key resolution, explicit revocation while retaining the public key for audit, overlap rotation where the new version remains trusted while the previous version is revoked, and fail-closed handling of malformed revocation flags.
- Revocation is deployment configuration under `Provisioning:RevokedAcknowledgementKeys:<keyId>=true`; a revoked KeyId cannot verify a newly produced ACK, so the customer apply transaction remains fail-closed (503) and persists no acknowledgement.
- The tests are pure configuration/cryptography tests and require no SQL Server or external provider.


## ماتریس آزمون دسترسی چندشرکتی — D-065

| حوزه | آزمون مثبت | آزمون منفی |
|---|---|---|
| عضویت | Pending به Approved توسط مقصد | Pending/Rejected/Suspended/Revoked/Expired هیچ داده عملیاتی ندهد |
| تأیید | destination approver تصمیم را audit کند | self-approval و approval توسط مدیر گروه بدون مجوز مقصد رد شود |
| سال/دوره | grant سالی و دوره‌ای در Company درست | دوره شرکت دیگر، دوره خارج grant و دوره جدید بدون policy رد شود |
| directory | کاربران شرکت‌های همان گروه با DTO محدود | شرکت بیرون گروه و فیلدهای حساس/role/login/session افشا نشوند |
| domain | Company و Group host به context درست resolve شوند | host spoof، unverified، inactive، duplicate و ambiguous fail-closed |
| authorization | permission و entitlement در context معتبر | تغییر route/body/query/claim/cache موجب ارتقای دسترسی نشود |
| concurrency | approval/revoke اتمیک | race condition grant یا approval موجب دسترسی ناخواسته نشود |
| extraction | contract tests بدون Entity داخلی | reference مستقیم به DbContext/Entity ماژول دیگر رد شود |

تست Integration باید روی SQL Server provider واقعی اجرا شود؛ تست Host/cookie/anti-forgery، migration تازه و ارتقایافته، stale-session و cross-tenant نیز لازم است. تست نوشته‌شده بدون اجرای CI/SQL Server Verified نیست.

## Migration Host — PR-1
`DatabaseMigrationHostSqlServerTests` (۸ تست، SQL Server واقعی با `FARANOU_TEST_SQLSERVER`؛ بدون آن Skip): دیتابیس خالی Core-only (Trade اجرا نمی‌شود)؛ Core سپس Trade با History جدا و اجرای مجدد بدون تکرار؛ جدول Trade بدون History ⇒ توقف بدون تغییر؛ اجرای هم‌زمان ⇒ رد با کد ۳ و آزاد‌بودن قفل بعد از پایان؛ آزادسازی قفل پس از شکست؛ شکست Core ⇒ Trade شروع نمی‌شود و پیام بدون Password/Host/User؛ شکست Trade ⇒ غیرموفق و اجرای مجدد ادامه می‌دهد؛ Redact. شکست‌های Core/Trade با Runner شکست‌خورنده شبیه‌سازی شده‌اند (از بیرون قابل تولید نیستند). گارد‌ها با ۴ جهش (قفل همیشه موفق، حذف گارد legacy، اجرای Trade بدون درخواست، اجرای Trade پس از شکست Core) آزموده شدند و هر کدام تست مربوط را شکستند.

## Baseline محلی Vendor با محیط هم‌ارز CI (2026-12-02)
چند تست HTTP انتگراسیون Vendor گزینه‌های `VendorDbContext` را در زمان درخواست resolve می‌کنند؛ بدون `FARANO_VENDOR_ConnectionStrings__VendorDb` آن درخواست‌ها با «Vendor persistence is not configured» شکست می‌خورند و در یک اجرای محلی بدون آماده‌سازی، ۱۴ تست به‌جای 401/404 خطای 500 می‌گیرند. این شکاف محیطی است نه خطای کد؛ Vendor CI همان متغیرها را از طریق `.github/scripts/run-vendor-ci-database-checks.sh` تنظیم می‌کند.

برای اجرای محلی قابل‌اعتماد از اسکریپت زیر استفاده کنید (Development + Connection String placeholder با Integrated Security و بدون Password + مسیر کلید DataProtection در temp؛ همان قرارداد CI بدون SQL Server):

```bash
scripts/dev/vendor-tests.sh            # restore + build + test (Release؛ test از build موجود استفاده می‌کند)
scripts/dev/vendor-tests.sh --no-build # فقط test؛ بدون restore/build، با خروجی Release موجود
```

در حالت پیش‌فرض، اسکریپت restore و build را یک‌بار اجرا می‌کند و سپس `dotnet test --no-build` را روی همان خروجی اجرا می‌کند. گزینهٔ `--no-build` هم restore و هم build را رد می‌کند و فقط وقتی معتبر است که خروجی Release و assets restore از قبل موجود باشند؛ مسیر DataProtection موقت در پایان اسکریپت پاک می‌شود. تست‌های SQL Server/E2E همچنان بدون `FARANO_VENDOR_TEST_SQLSERVER`/`FARANOU_TEST_SQLSERVER` گیت‌دار Skip می‌شوند؛ برای اجرای کامل ابتدا `scripts/dev/test-sqlserver.sh up` را اجرا و متغیرهای چاپ‌شده را export کنید. پرچم‌های `FARANO_REQUIRE_*` بدون تغییر عبور داده می‌شوند تا قرارداد CI (شکست سخت در CI، اجازهٔ Skip محلی) حفظ شود.

Baseline ثبت‌شده روی `main@fbdf9a2e`: 761 تست → 631 موفق، 130 Skip گیت‌دار، 0 شکست؛ تست‌های `Vendor/Vendor.Web` با npm: 152/152؛ `dotnet publish Vendor.Host` بدون هیچ فایل کلید خصوصی. یک flake واقعی هم در `ProvisioningSigningProviderContractTests.SignerTimeoutCancelsProviderAndFailsClosed` ریشه‌یابی و اصلاح شد (timeout هم‌زمان 30ms روی ابرازی همگام callback لغو provider؛ assertionها حفظ و فقط پنجرهٔ مشاهدهٔ callback محدود اضافه شد).


### Vendor local test helper failure cleanup (Issue #768)

- `scripts/tests/vendor-tests-script.test.sh` must cover both successful invocations and a failing fake `dotnet test` invocation.
- The failure scenario returns a known nonzero exit code, verifies that `vendor-tests.sh` propagates it, and confirms the temporary Data Protection directory is removed by the `EXIT` trap.
- This is a shell-script regression test; it does not execute .NET tests or SQL Server.


## Vendor operational metrics overview (Issue #228)

- `VendorMetricsEndpointTests.AnonymousCallerCannotReadVendorMetricsOverview` verifies that the overview endpoint rejects anonymous callers.
- `VendorMetricsEndpointTests.MetricsOverview_ComputesAggregateCountersFromRealRows_OnSqlServer` applies the Vendor migrations to a disposable SQL Server database, seeds real Vendor rows, signs in an enabled MFA operator with `vendor.customers.read`, and checks every returned aggregate plus `Cache-Control: no-store`.
- The SQL integration test requires `FARANO_VENDOR_TEST_SQLSERVER`; CI sets `FARANO_REQUIRE_VENDOR_SQLSERVER=1` so missing SQL Server infrastructure fails instead of silently skipping. Local runs may skip only when the SQL Server variable is absent and the require flag is not set.
- Status-driven counts are grouped in SQL and only grouped buckets are materialized; the endpoint does not load full customer/license/provisioning/amendment entities into application memory. No schema/index migration is introduced by this endpoint.


## ۲۰۲۶-۱۲-۰۳ — تست‌های قرارداد پیام‌های عملیاتی و Seat (PR #877)

- `tests/Licensing.Contracts.Tests/VendorOperationalMessageTests.cs`: پذیرش فرمان/رسید/گزارش معتبر و رد امضای نادرست، کلید نامطمئن، دستکاری، انقضا، صدور آینده، غیرcanonical، عضو ناشناخته، Sequence نامعتبر، اتصال ناقص لایسنس، ACK با اتصال نادرست یا بدون `ErrorCode`، گزارش با مصرف منفی/اثرانگشت نامعتبر/وضعیت ناشناخته، و گذارهای وضعیت تحویل.
- `tests/Template.Tests/CompanySeatEnforcementTests.cs`: مرزهای سقف، عدم شمارش حساب سیستمی و عضویت غیرفعال، حفظ عضویت‌های موجود پس از کاهش سقف، مسیرهای fail-closed، توافق Evaluate/Reserve، رفتار دو endpoint و رد `503` در نبود سرویس.
- در محیط این مأموریت هیچ‌کدام از این تست‌ها محلی اجرا نشدند (نبود .NET SDK/SQL Server)؛ نتیجهٔ معتبر فقط از CI همان PR است.


## تست‌های خطای Vendor (فاز ۶ — ۱۴۰۵)

فایل جدید: `tests/Vendor.Host.Tests/VendorErrorHandlingTests.cs`

| محور | تست‌ها |
|---|---|
| کاتالوگ پایدار | هر کد منطبق با status/retryable/یا category؛ کد ناشناخته رد می‌شود؛ `bad_request` وضعیت فریم‌ورک را حفظ می‌کند |
| نگاشت exception | فقط نوع استثنا (`UnauthorizedAccessException` → Windows PermissionDenied؛ `CryptographicException` → CryptoSigningFailed؛ `HttpRequestException` → TLS/Auth/Network؛ `SocketException` TimedOut → NetworkTimeout)؛ `PlatformNotSupportedException` → `internal_error`؛ متن استثنا هرگز نگاشت نمی‌شود؛ TimeoutException bare → internal error؛ زنجیرهٔ inner exception |
| نگاشت SQL | `SqlErrorClassifier` روی شماره+کلاس: auth، network، instance، timeout، connectionClosed، accessDenied، permissionDenied، file، disk، deadlock، unique-violation، Linux network (0/class≥20) |
| correlation id | ۳۲ hex، caller-controlled junk رد می‌شود، UUID invalid/empty درItems رد می‌شود، valid pre-existing حفظ می‌شود |
| قرارداد پاسخ | `buildBody` فقط فیلدهای پایدار؛ `WriteProblemAsync` هدرهای TLS/Retry-After/Pragma/Cache-Control؛ messageOverride فقط پیام را جایگزین می‌کند؛ plain-text body با شناسه |
| لاگ/پاسخ | لاگ فقط correlation id + Method + exception type؛ متن استثنا هرگز لاگ نمی‌شود |
| سیاست Runtime | راهنمای `database_permission_denied` هرگز ارتقای runtime به db_owner/db_ddladmin/CREATE DATABASE را پیشنهاد نمی‌دهد |

Frontend `Vendor/Vendor.Web/src/lib/vendorApi.test.ts` — `errorCodeOf`، `userMessageOf` (بدون کد به عنوان message)، `correlationIdOf` (اعتبارسنجی)، `getJson`/`sendJson` روی ۴xx و ۵xx (map ۴xx در صفحه + curated ۵xx + correlation-id از پاسخ). تست‌های موجود ۴xx Endpoint-مربوط تغییری نکردند — پاسخ Endpoint-local `{ error: "code" }` همچنان ثابت است؛ فقط تست‌های contract جدید (schema guard، forced-password) با `errorCode`/`userMessage` از `error`/`message` تغییر یافته‌اند.

**وضعیت اجرا در این بازبینی:** Frontend — `npm test` موفق: 424 تست (412 موجود + 12 تست جدید). .NET — بدون dotnet در محیط فعلی؛ تست‌های واحد جدید (`VendorErrorHandlingTests.cs`) و ارجاعات به schema guard/forced-password بروزرسانی شده‌اند اما اجرا نشدند؛ CI (`vendor-ci.yml`) نتیجه را تأیید می‌کند. تست‌های SQL Server مبتنی بر env var Skip می‌شوند.

## سیاست Skip و Gate تعداد Skip (2026-12-20)

- **اصل:** تست Skip‌شده «موفق» نیست. تست‌های SQL Server، SoftHSM/PKCS#11 و swtpm در CI با پرچم‌های `FARANOU_REQUIRE_SQLSERVER`، `FARANO_REQUIRE_VENDOR_SQLSERVER` و `FARANO_REQUIRE_PKCS11` به شکست تبدیل می‌شوند. نام پرچم در تست باید دقیقاً همان نامی باشد که Workflow ست می‌کند (هفت فایل تست Vendor نام اشتباه `FARANOU_REQUIRE_VENDOR_SQLSERVER` را می‌خواندند و اصلاح شد).
- **Gate:** `.github/scripts/check-test-skips.sh <log> [سقف]` خلاصهٔ `Test run summary` را از خروجی `dotnet test` می‌خواند و اگر تعداد Skip از سقف بیشتر باشد شکست می‌دهد؛ نبود خلاصه هم شکست است. بدون سقف فقط گزارش می‌دهد. تست رفتاری آن: `scripts/tests/check-test-skips.test.sh` (در Job `publish-scripts`).
- **سقف عددی Template.sln = 16** و **Vendor = 27** حفظ شده است. این سقف‌ها guard ثانویه‌اند؛ هیچ‌کدام جای مقایسهٔ هویت را نمی‌گیرند.
- **Baseline هویتی** در `scripts/test-skip-baseline.json` از Artifactهای واقعی TRX اجرای PR #1024 روی SHA `7fc9111d4fbcf6f40c1c52ed438fc17e1694a451` ساخته شده است: Template شامل ۱۶ هویت Skip از دو گزارش `Template.Tests` و `Licensing.Contracts.Tests`؛ Vendor شامل ۲۷ هویت از `Vendor.Host.Tests`. دلیل هر مورد عیناً از خروجی Skip در TRX ثبت شده است.
- در Template، ۱۵ مورد از ۱۶ Skip وابسته به Windows DPAPI/CNG/Windows identity هستند؛ مورد دیگر `OwnershipHolderChildProcess` فقط فرزند تست والد اجرای فرایند زنده است. در Vendor، موارد ثبت‌شده مربوط به Windows CNG، Windows ACL و ماتریس HTTP راه‌اندازی Development وابسته به Windows هستند.
- **قانون allowlist:** حذف Skip قدیمی مجاز است؛ اضافه‌شدن هر هویت جدید ممنوع است، حتی اگر تعداد کل Skip ثابت بماند یا کمتر شود. هویت از ترکیب نام Assembly و Fully Qualified Test Name ساخته می‌شود.
- **Fail-closed TRX parser:** `scripts/check_test_skip_identities.py` نبودن/اضافه‌شدن گزارش، XML خراب یا ناقص، TestRun ناتمام، شمارندهٔ ناسازگار، تعریف/شناسهٔ نامعتبر یا مفقود، هویت Skip تکراری و Skip جدید را رد می‌کند. چند گزارش Template به‌صورت یک مجموعه ادغام می‌شوند.
- تست‌های رفتاری parser در `scripts/tests/test_check_test_skip_identities.py` هستند و حالت‌های baseline ثابت، حذف مورد قدیمی، جایگزینی با مجموع ثابت، Skip اضافه، شناسهٔ تکراری/نامعتبر، گزارش خراب/ناقص/مفقود/اضافی و ادغام چند گزارش را پوشش می‌دهند.
- Gate عددی و هویتی هر دو در CI اجرا می‌شوند؛ Gate Template پس از بررسی‌های اصلی .NET و Gate Vendor داخل runner پایگاه‌داده اجرا می‌شود. سقف‌ها با پایهٔ ده خوانده می‌شوند (`08` هشت است نه خطای octal).
- **پرچم قدیمی:** فقط هفت کلاس تست Vendor که از `VendorSqlServerRequirement` استفاده می‌کنند هر دو نام `FARANO_REQUIRE_VENDOR_SQLSERVER` (درست) و `FARANOU_REQUIRE_VENDOR_SQLSERVER` (قدیمی و اشتباه) را می‌پذیرند: `VendorProvisioningLicenseResolverSqlServerTests`، `VendorLicenseCompanyDraftSqlServerTests`، `VendorLicenseIssuanceAtomicityTests`، `VendorOfflineRevocationIssuanceTests`، `VendorPersistenceIntegrationTests`، `VendorLicenseAmendmentSqlServerTests` و `VendorInstallationRegistrationSqlServerTests`. بقیهٔ تست‌های SQL Server (مثل `VendorMetricsEndpointTests`) فقط نام درست را می‌خوانند؛ برای آن‌ها پرچم قدیمی کافی نیست.
- **TRX و XML (اصلاح Semgrep، 2026-12-20):** `scripts/check_test_skip_identities.py` گزارش TRX را با `defusedxml` (نسخهٔ پین‌شدهٔ `0.7.1`) می‌خواند تا DTD، Entity و XML bomb باز نشود؛ این وابستگی در سه جای اجرای اسکریپت (`build-and-test`، `publish-scripts`، `vendor-ci.yml`) نصب می‌شود. تست جدید گزارش دارای `<!ENTITY` را رد‌شده (نه باز‌شده) تأیید می‌کند.

## اجرای موازی تست‌های .NET در CI (2026-12-20)
- **چرا:** در اجرای واقعی `main@8da6a70` مرحلهٔ Test به‌تنهایی ۵۳۸ ثانیه از حدود ۷۶۰ ثانیهٔ Job `build-and-test` بود و روی ۲ هسته اجرا می‌شود.
- **چگونه:** `Template.Tests` به دو نیمه تقسیم شد؛ هر کلاس تست با `CRC32(نام کلاس) mod 2` به یک نیمه می‌رسد (کلاس‌ها کامل می‌مانند، پس Fixtureها تغییری نمی‌کنند). `.github/scripts/run-test-shard.sh` این کار را می‌کند؛ نیمهٔ ۱ (Job `build-and-test-core`) پروژهٔ `Licensing.Contracts.Tests` و همهٔ بررسی‌های دیگر Job قبلی را هم اجرا می‌کند و نیمهٔ ۲ (Job `test-shard-2`) فقط کلاس‌های خودش را. هر نیمه SQL Server، swtpm و پرچم‌های `REQUIRE` خودش را دارد.
- **چک الزامی:** Job `build-and-test` همان نام را نگه داشت و اکنون تجمیع‌کننده است؛ فقط وقتی سبز است که هر دو نیمه `success` باشند (نیمهٔ skipped/cancelled/failed = شکست). بنابراین قواعد شاخه تغییر نمی‌کنند.
- **سقف Skip:** مجموع Skip هر دو نیمه با `check-skipped-sum.sh` سنجیده می‌شود (سقف همچنان ۱۶). مقدار خالی یا نامعتبر از یک نیمه = شکست.
- **حفاظ‌های عدم‌حذف تست:** فهرست کلاس‌ها خالی باشد، یا تعداد کلاس‌های تخصیص‌یافته با کل برابر نباشد، یا `Template.sln` پروژهٔ تستی داشته باشد که اسکریپت نمی‌شناسد، Job شکست می‌خورد.
- **شاهد محلی (InMemory):** نیمه‌ها با هم ۱۳۶۹+۱۶۲۵ = ۲۹۹۴ تست و ۴۰۴ Skip دادند که دقیقاً با اجرای کامل یکسان است (SQL Server محلی اجرا نشد).
- **محدودیت:** توازن زمانی با هش تصادفی است و نه اندازه‌گیری‌شده؛ پس از چند اجرای واقعی CI اگر نیمه‌ها نامتوازن بودند، تعداد نیمه‌ها یا روش تخصیص باید بازنگری شود. هزینهٔ دقیقه‌های CI تقریباً یک Build و Restore بیشتر است.
- **ترکیب با اجرای موازی (2026-12-20):** هر نیمه گزارش TRX خودش را (`TRX_RESULTS_DIR` در `run-test-shard.sh`) به‌صورت Artifact (`template-trx-core`، `template-trx-shard2`؛ بارگذاری حتی پس از شکست، نگهداری ۱۴ روز) بارگذاری می‌کند؛ گزارش نیمهٔ ۲ با پسوند `-shard2` نام‌گذاری می‌شود تا با گزارش هم‌نام نیمهٔ ۱ یکی نشود. Job تجمیع‌کنندهٔ `build-and-test` هر دو را می‌گیرد و Gate هویتی (suite `template`، سه گزارش در baseline) را اجرا می‌کند؛ Gate عددی (سقف ۱۶ روی مجموع) هم‌چنان همان‌جاست.
