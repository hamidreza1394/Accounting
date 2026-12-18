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

## امنیت، داده و سازگاری
- بدون Migration، بدون تغییر Schema، بدون تغییر دیتابیس.
- تغییر قرارداد پاسخ: حذف فیلد `developmentBypass` از `GET /api/v1/trade/capabilities`؛ مصرف‌کنندهٔ هم‌زمان (بنر ClientApp) در همین PR حذف شده است.
- امنیت: یک مسیر دور زدن Runtime Lock در Development حذف شد؛ هیچ کنترل امنیتی، Antiforgery یا Authorization غیرفعال نشد.

## ریسک‌ها و کارهای باقی‌مانده
- تأثیر عملی بر توسعه‌دهندهٔ محلی: پیش‌تر Trade در Development بدون مجوز کار می‌کرد؛ اکنون به پایگاه‌دادهٔ تست با مجوز نصب‌شده نیاز است (همان مسیر `TradeLicensedRuntimeHttpTests` و راه‌انداز `Start-TradeDevelopment.ps1` با DB دارای مجوز). این تغییر خواستهٔ صریح مأموریت است.
- باقی‌ماندهٔ مأموریت (خارج از Scope این PR): جریان Offline ثبت نصب (PR #995، در حال کار)، UI دوطرفهٔ Exchange (وابسته به #995)، مسیر شخص حقیقی بدون Company (D-141 PR-5، نیازمند Migration/ADR).

## شناسه‌های Git
- Branch: `arena/24b414cc-accounting`
- Commit: `d3f777a` (fix(licensing): remove Development license bypass (mission 7.4))
- Pull Request: #996 → `main`
