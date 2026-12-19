# تحویل وظیفه — ISSUE-UNNUMBERED-development-license-bypass-removal

- **Issue:** `UNNUMBERED` (بخشی از مأموریت تکمیل قفل لایسنس Vendor و Customer — بند ۷.۴ جلوگیری از Development Bypass)
- **Agent/مسئول:** Arena Agent (`arena/24b414cc-accounting`)
- **تاریخ:** 2026-12-18
- **وضعیت:** انجام‌شده (Build/Test محلی .NET اجرا نشده؛ نتیجه از CI همین PR گزارش می‌شود)

## هدف و معیارهای پذیرش
- [x] هیچ Configuration، شرط محیط یا مسیر مخفی نباید Runtime Lock یا Entitlement را در محیط Development دور بزند (بند ۷.۴ مأموریت).
- [x] حذف کامل مکانیزم `DevelopmentLicenseBypass:EnableTrade` (سرویس، اعتبارسنج، ثبت DI، شاخهٔ Gate، فیلد قرارداد، UI، پیکربندی، اسکریپت).
- [x] حفظ پوشش تستی معادل: شواهد اینکه Development همان کنترل تجاری را اعمال می‌کند و کلید قدیمی بی‌اثر است.

## خلاصه تغییرات
- حذف `Server/Infrastructure/Licensing/DevelopmentLicenseBypass.cs` (Options، Runtime guard، Validator، ثبت DI).
- `LicenseRuntimeGateMiddleware`: حذف شاخهٔ معافیت Trade و `TradeModuleApiPathPrefix`/`IsTradeModulePath`.
- `CompanyModuleActivationService`: حذف فیلد/پارامتر ctor، early-return در `EvaluateModuleAccessAsync`، پروجکشن `ApplyDevelopmentTradeBypass` در snapshot ماژول‌ها.
- `TradeEndpoints`: حذف محاسبه و فیلد `DevelopmentBypass` از `TradeCapabilitiesResponse` (`GET /api/v1/trade/capabilities`).
- `Server/Program.cs`: حذف `AddDevelopmentLicenseBypass`.
- `Server/appsettings.Development.json`: حذف بخش `DevelopmentLicenseBypass` (قبلاً `EnableTrade: true`).
- `scripts/Start-TradeDevelopment.ps1`: حذف متغیر محیطی `DevelopmentLicenseBypass__EnableTrade`.
- ClientApp: حذف `developmentBypass` از قرارداد `tradeTypes`، state `TradeAccess`، بنر `TradeDevelopmentBypassBanner` و متن‌های «حالت توسعه» + به‌روزرسانی تست‌ها.
- تست‌ها: حذف `DevelopmentLicenseBypassTests.cs` و `TradeDevelopmentBypassHttpTests.cs` (رفتار حذف‌شده)؛ ایجاد `Integration/TradeDevelopmentNoBypassHttpTests.cs` با دو Factory توسعه‌ای:
  ۱) `DevelopmentUnlicensedFactory`: کلید قدیمی `DevelopmentLicenseBypass:EnableTrade=true` عمداً در Settings هست ولی `/api/v1/trade/capabilities`، `/api/v1/trade/parties`، `/api/v1/session` و `/api/v1/me/permissions` همگی `503 license_required` می‌گیرند.
  ۲) `DevelopmentNoEntitlementFactory`: با Gate فعال، بدون مجوز ماژول → `available=false`، نبودِ فیلد `developmentBypass` در پاسخ (`TryGetProperty` منفی)، `403 trade_module_unavailable`، هیچ ماژولی EffectivelyEnabled نیست و جهش ادمین `403` و بدون ردیف می‌ماند.
  - حذف کلیدهای مردهٔ `DevelopmentLicenseBypass:EnableTrade` از `LicenseRuntimeGateHttpTests`.
- مستندات: `DEVELOPMENT.md`، `LICENSING.md`، `TRADE_MODULE.md`، `ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md`، `PHASE_0_BASELINE` (بند «MUST be OFF» → Done)، `runbooks/FIRST-STAGING-LICENSE-CYCLE.md`، `CUSTOMER_ACTIVATION_BOOTSTRAP_DESIGN.md`.

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Licensing/DevelopmentLicenseBypass.cs` — حذف (قابلیت حذف‌شده).
- `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs` — حذف شاخهٔ معافیت Trade.
- `Server/Infrastructure/Access/CompanyModuleActivationService.cs` — حذف کامل مسیر Bypass.
- `Server/Api/Trade/TradeEndpoints.cs` — قرارداد capabilities بدون `DevelopmentBypass`.
- `tests/Template.Tests/Integration/TradeDevelopmentNoBypassHttpTests.cs` — شواهد جدید.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ جهت «حذف Bypass پس از تکمیل Licensing» از قبل در `docs/PHASE_0_BASELINE.md` («MUST be OFF at end of mission»)، `docs/TRADE_MODULE.md` و `docs/LICENSING.md` («پس از تکمیل Licensing این حالت حذف می‌شود») ثبت بود و بند ۷.۴ مأموریت حاضر آن را الزام کرده است.
- کلید قدیمی `DevelopmentLicenseBypass:EnableTrade` در تنظیمات تستِ فایل جدید **عمداً** نگه داشته می‌شود تا بی‌اثر بودن آن (بی‌طرفی پیکربندی قدیمی) اثبات شود؛ هیچ خواننده‌ای برای آن باقی نمانده است.
- پوشش‌های جایگزین موجود: مسیر مجوزدار Trade با `TradeLicensedRuntimeHttpTests` (فعال‌سازی، ایزوله‌سازی، ابطال فوری) و `TradeAccessHttpTests` (کاربر بدون مجوز → `trade_forbidden`) از قبل پوشش سناریوهای ۶/۷/۸ فایل حذف‌شده را دارند؛ تست‌های حذف‌شده تکراری نبودند و معادل‌هایشان حفظ شده‌اند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet build` / `dotnet test` (محلی) | **اجرا نشده (Blocked)** | بدون SDK در محیط؛ `scripts/dev/install-dotnet.sh` به‌دلیل نبود دسترسی HTTPS به `builds.dotnet.microsoft.com` شکست خورد. نتیجه فقط از CI. |
| `cd ClientApp && npm ci` | موفق | |
| `npm run typecheck` | موفق | خروجی خالی |
| `npm test` (کل ClientApp) | **۱۵۵۹ Pass / ۳ Fail** | هر ۳ شکست (`securityAuditClient.test.ts`، `SecurityAuditPage.test.tsx` — `URL.createObjectURL`/`Response.stream` در jsdom) روی baseline `HEAD@4cdfcda` هم تکرار شد → **pre-existing، بدون رگرسیون**؛ فایل‌های تغییریافتهٔ Trade/Sidebar همگی Pass. |
| `npx vitest run src/features/trade src/components/shell/AppSidebar.test.tsx` | **۳۴۷/۳۴۷ موفق** (۲۵ فایل) | |
| `npm run build` | موفق | |
| `npm run check:offline` | موفق | 107 منبع محلی، بدون منبع خارجی |
| `python3 scripts/check_static_assets.py` | PASS | |
| `git diff --check` | پاک | |
| CI PR #996 (head `d3ca8d3`) | **همه سبز** | `build-and-test` (۳۳۱۷ تست، ۲۳ skip با دلیل)، `e2e`، `publish`، `publish-windows`، `client`، `secret-scan`، `key-protection-windows`، `CodeQL`، `Semgrep`، `Analyze(*)`. |
| شکست موقت CI (شفاف) | اجرای اول `build-and-test` فقط `IsolatedDatabaseOwnershipTests.Sweep_…` را شکست داد | race بین Dispose کلاینت و `sys.dm_exec_sessions` سرور؛ نامرتبط با این تغییر؛ **rerun همان job روی همان commit: PASS**؛ در PR گزارش شد. |
| بازبینی خودکار | Capy: «no issues» (چند بار)؛ CodeRabbit: **۶ دور، ۱۵ یافته (همه مستنداتی)، هر ۱۵ اصلاح و پاسخ‌دار** | دور۱ (`d3ca8d3`): ادعای نادرست مسیر نصب مجوز؛ دور۲ (`97482d6`): پیش‌نیازهای واقعی import (InstallationId/Trust/enrollment/تفکیک envelopeJson-bundleJson/غیرفعال‌بودن FirstActivation)؛ دور۳ (`bec8b2a`): ساخت کلید پیش از enrollment + درخواست enrollment احرازشده؛ دور۴ (`bf18162`): تنظیم InstallationId قبل از فرمان کلید، رفتار انتخاب خودکار Software KSP و تعارض با خط تصمیم LICENSING.md، مکانیک antiforgery (دو کوکی/headerName)؛ دور۵ (`1592ded`): پیش‌نیاز Windows/CNG، مسیر صریح نرم‌افزاری با AutoSelectProvider=false در هر دو سمت، هم‌ترازی میزبان vTPM؛ دور۶ (`652c24a`): شکل مستقیم کلید Trust (رفع kid_unknown)، گام اسنپ‌شات ابطال آفلاین پیش از import (رفع offline_revocation_unavailable)، جایگزین‌بودن دو فرمان ساخت کلید، الزام Restart سرویس پیش از enrollment؛ دور۷ (بدون یافته، pass). |
| ادغام main پس از Merge شدن #995 | `git merge origin/main` با یک تعارض (`docs/WORK_LOG.md` — فقط append دو طرفه) | هر دو ورودی حفظ شد؛ `Server/Program.cs` و بقیهٔ فایل‌ها auto-merge شدند؛ پس از ادغام: typecheck و۳۴۷/۳۴۷ تست Trade/Sidebar محلی و کل CI سبز. تا پیش از ادغام، `pull_request`های CI به‌دلیل CONFLICTINGشدن PR اصلاً ساخته نمی‌شدند (با ادغام حل شد). |
| e2e موقتاً شکست‌خورده (شفاف) | یک اجرای e2e روی `8fdf02c` با خرابی TPM anchor (`offline_revocation_unavailable`) شکست | نامرتبط با این تغییر (docs-only)؛ اجرای مجددِ همان job لغو شد ولی e2e روی head بعدی (`97482d6`) **PASS** شد → flaky زیرساخت TPM. |

## امنیت، داده و سازگاری
- بدون Migration، بدون تغییر Schema، بدون تغییر دیتابیس.
- تغییر قرارداد پاسخ: حذف فیلد `developmentBypass` از `GET /api/v1/trade/capabilities`؛ مصرف‌کنندهٔ هم‌زمان (بنر ClientApp) در همین PR حذف شده است.
- امنیت: یک مسیر دور زدن Runtime Lock در Development حذف شد؛ هیچ کنترل امنیتی، Antiforgery یا Authorization غیرفعال نشد.

## ریسک‌ها و کارهای باقی‌مانده
- تأثیر عملی بر توسعه‌دهندهٔ محلی: پیش‌تر Trade در Development بدون مجوز کار می‌کرد؛ اکنون به پایگاه‌داده‌ای نیاز است که مجوز معتبر با Entitlement مربوط به Trade روی آن نصب شده باشد (نصب از مسیر `/licensing/activation` با حساب Infrastructure؛ `Start-TradeDevelopment.ps1` مجوز نصب نمی‌کند و `TradeLicensedRuntimeHttpTests` از evaluator جایگزین fixture استفاده می‌کند). این تغییر خواستهٔ صریح مأموریت است.
- باقی‌ماندهٔ مأموریت (خارج از Scope این PR): جریان Offline ثبت نصب (PR #995، در حال کار)، UI دوطرفهٔ Exchange (وابسته به #995)، مسیر شخص حقیقی بدون Company (D-141 PR-5، نیازمند Migration/ADR).

## شناسه‌های Git
- Branch: `arena/24b414cc-accounting`
- Commit: `d3f777a` (fix(licensing): remove Development license bypass (mission 7.4)) + `688293c` (شناسه‌ها) + `d3ca8d3`/`97482d6`/`bec8b2a`/`bf18162`/`1592ded`/`652c24a` (۶ دور اصلاح یافته‌های CodeRabbit) + `8fdf02c`/`4ef7288` (ثبت نتایج) + `89f3b9e` (ادغام main پس از Merge #995)
- Pull Request: #996 → `main`
- CI: روی headهای `d3ca8d3`، `8fdf02c`، `97482d6`، `89f3b9e` (ادغام main)، `bf18162`، `1592ded` و `652c24a` همه چک‌ها سبز (جز skips طراحی‌شده). وضعیت نهایی PR: MERGEABLE با mainِ شامل #995؛ Capy بدون یافته؛ CodeRabbit دور۷ بدون یافته.


## بازبینی پس از Merge — 2026-12-19

- **main پس از Merge:** `76bc18ca1441b3c2a46c607752f715613d106dd1` (PR #996).
- **CI پس از Merge:** Semgrep run `50459677420` موفق؛ Customer Key Protection Windows Checks run `50459677373` موفق؛ .NET CI run `50459677563` ناموفق؛ Vendor CI به‌دلیل path filter اجرا نشده است.
- **شکست .NET CI:** Job `e2e` در مرحلهٔ `Check that both server variants start`. assertion مربوط به applier واقعی TPM-backed، پاسخ 503 با `offline_revocation_state_unavailable` گرفت. لاگ Customer runtime، `OfflineRevocationRollbackAnchorUnavailableException` با inner `TpmException` در عملیات read را ثبت کرده است. خطا به معنی fail-closed بودن مسیر است؛ علت دقیق TPM (provisioning/ACL/anchor state یا تعامل fixture) هنوز تفکیک نشده است.
- **SQL Server log:** Loginهای State 38 برای دیتابیس‌های `FaranouE2E` و `FaranouUpdater` در حین شروع دیتابیس ثبت شده‌اند؛ چون log شروع دیتابیس را بعد از چند تلاش نشان می‌دهد، این رخدادها نشانهٔ readiness race هستند اما به‌تنهایی علت assertion نهایی نیستند.
- **مرز تغییر:** هیچ اصلاح Customer runtime، `Server/**`، E2E fixture یا Migration مشتری در این PR مستنداتی انجام نشده است. برای رفع این شکست باید Issue/PR مستقل Customer/TPM ایجاد شود؛ bypass یا fallback نرم‌افزاری نباید بازگردد.
- **وضعیت PRهای باز:** فقط PR #992 باز است؛ ۹۲ Commit و ۱۱۰ فایل تغییر دارد و شامل `Server/**`، deployment scripts و .NET workflow نیز می‌شود. `mergeable=false` است و تا تفکیک تغییرات خارج از دامنه، نباید به‌عنوان PR محدود به Vendor تلقی شود.
- **نتیجه محلی:** Build/Test و `git diff --check` در این بازبینی اجرا نشده‌اند.
