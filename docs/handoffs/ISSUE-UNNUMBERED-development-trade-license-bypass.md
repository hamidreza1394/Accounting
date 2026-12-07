# تحویل وظیفه — ISSUE-UNNUMBERED-development-trade-license-bypass

- **Issue:** `UNNUMBERED` (وظیفهٔ مستقیم کارفرما؛ شماره Issue جعلی ساخته نشد)
- **Agent/مسئول:** Z.ai (GLM) — مأموریت خودکار
- **تاریخ:** ۲۰۲۶-۱۲-۰۷
- **وضعیت:** انجام‌شده (تست‌ها به‌صورت واقعی و محلی اجرا شد؛ Merge طبق دستور صریح کارفرما پس از سبزشدن بررسی‌ها انجام می‌شود)

## هدف و معیارهای پذیرش
- [x] در Development بتوان بازرگانی خارجی را بدون قفل تجاری توسعه/آزمایش کرد (`DevelopmentLicenseBypass:EnableTrade` + میزبان Development؛ پیش‌فرض در `appsettings.Development.json` روشن)
- [x] هیچ راه دورزدن قفل در Production ایجاد نشود (fail-fast در startup + وضعیت resolve‌شدهٔ محیط‌محور + بدون ورودی زمان اجرا)
- [x] کنترل‌های امنیتی و مجوز کاربر هرگز bypass نشوند (تست‌شده در سطح واحد و HTTP)
- [x] منطق اصلی Licensing حذف/بازنویسی نشود (فقط نقاط عبور محدود اضافه شد)
- [x] بدون License جعلی، فایل لایسنس ساختگی یا دادهٔ خرید صوری

## خلاصه تغییرات
- سرویس جدید `Infrastructure.Licensing.DevelopmentLicenseBypass` + `DevelopmentLicenseBypassOptions` (`DevelopmentLicenseBypass:EnableTrade`): وضعیت مؤثر فقط وقتی فعال است که میزبان واقعاً `Development` باشد و فلگ روشن باشد؛ میزبان غیر-Development با فلگ روشن با `InvalidOperationException` در startup متوقف می‌شود (resolve اجباری singleton در `Program.cs`).
- عبور محدودِ فقط-تجاری در سه نقطهٔ موجود: `CompanyModuleActivationService.EvaluateModuleAccessAsync` (بعد از resolve کامل Company/Tenant)، projection `BuildModuleStateItem` (فقط `IsEffectivelyEnabled`؛ `IsLicenseEntitled` واقعی می‌ماند) و `LicenseRuntimeGateMiddleware` (فقط `/api/v1/trade/**`). هیچ زیرسیستم دیگری پوشش نمی‌یابد؛ `SetModuleActivationAsync` (مدیریت فعال‌سازی) بدون لایسنس همچنان رد می‌شود.
- `/api/v1/me/permissions` فیلد `isDevelopmentLicenseBypassActive` را برمی‌گرداند؛ پوستهٔ React وقتی سرور این حالت را اعلام کند بنر ثابت «حالت توسعه — کنترل تجاری مجوز غیرفعال است…» نمایش می‌دهد.
- تنظیم `DevelopmentLicenseBypass:EnableTrade=true` فقط در `appsettings.Development.json` (الگوی «Development convenience only» مثل `Database:ApplyMigrations`).
- مستندات: بخش جدید در `docs/LICENSING.md`، یادداشت §۸ در `docs/ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md`، ردیف جدید در `docs/WORK_LOG.md`.

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Licensing/DevelopmentLicenseBypass.cs` — جدید؛ هستهٔ bypass و تضمین fail-closed
- `Server/Infrastructure/Access/CompanyModuleActivationService.cs` — عبور محدود در runtime decision و snapshot + تزریق اختیاری bypass
- `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs` — عبور فقط مسیر Trade API زیر گیت نصب، وقتی bypass فعال باشد
- `Server/Api/MePermissionsEndpoints.cs` — فیلد hint برای بنر UI
- `Server/Program.cs` — ثبت DI + resolve اجباری fail-fast در startup
- `Server/appsettings.Development.json` — تنظیم Development-only
- `ClientApp/src/api/types.ts`، `ClientApp/src/lib/useCompanyPermissions.ts`، `ClientApp/src/components/AppShell.tsx`، `ClientApp/src/components/AppShell.test.tsx`، `ClientApp/src/styles/index.css`، `ClientApp/src/App.tsx` — hint، بنر و تست
- `tests/Template.Tests/DevelopmentLicenseBypassTests.cs` — جدید؛ ۲۲ تست واحد
- `tests/Template.Tests/Integration/TradeDevelopmentBypassHttpTests.cs` — جدید؛ ۵ تست HTTP
- `tests/Template.Tests/MePermissionsEndpointTests.cs` — ۱ تست جدید فیلد hint

## تصمیم‌های فنی
- نقطهٔ واحد عبور، سرویس مرکزی موجود `CompanyModuleActivationService` است تا هر سه لایهٔ موجود (Middleware/Filter/Gate/ServiceGuard و adapterهای Trade) به‌طور خودکار پوشش داده شوند و هیچ لایهٔ موازی یا سرویس تکراری ساخته نشود.
- «fail-closed در Production» به قوی‌ترین شکل پیاده شد: میزبان غیر-Development با فلگ روشن اصلاً بالا نمی‌آید (به‌جای بی‌صدا نادیده‌گرفتن فلگ)؛ لایهٔ دوم (نمونهٔ inert) برای دفاع در عمق حفظ شده است.
- پیش‌فرض فلگ در همه‌جا `false` است؛ مقدار `true` فقط در فایل تنظیمات Development. هیچ تغییر Production، Migration یا قرارداد `Licensing.Contracts` انجام نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet build Server/Server.csproj -c Release` | موفق | 0 Error |
| `dotnet build tests/Template.Tests -c Release` | موفق | 0 Error |
| `dotnet test Template.Tests -c Release` | ۲۲۹۶ تست: ۲۰۸۰ موفق، ۰ شکست، ۲۱۶ skip | skip = تست‌های SQL Server (در این محیط DB ندارد) |
| `dotnet test Licensing.Contracts.Tests -c Release` | ۲۳۲/۲۳۲ موفق | 0 شکست |
| `dotnet test Vendor.Host.Tests -c Release` | ۹۰۸ موفق، ۱۷ شکست | شکست‌ها روی `main` تمیز هم عیناً تکرار می‌شوند (پیش‌موجود/محیطی؛ نمونه: `LivenessEndpointTests` 500 در میزبان Linux)؛ ارتباطی با این PR ندارد |
| ClientApp: `npm ci` / `typecheck` / `vitest run` / `build` / `check:offline` | همه موفق | ۱۱۹ فایل / ۱۳۳۹ تست موفق (۲ تست جدید AppShell) |
| `python3 scripts/check_static_assets.py` | PASS | بدون CDN خارجی |
| `git diff --check` | تمیز | بدون whitespace error |

پوشش سناریوهای الزامی: (۱) Development+bypass فعال → Trade بدون مجوز usable (واحد + HTTP)؛ (۲) Development بدون bypass → کنترل عادی برقرار؛ (۳) Production/غیر-Development + فلگ روشن → refuse-to-start (تست واقعی startup) + نمونهٔ inert در واحد؛ (۴) Production + مجوز معتبر و Company فعال → مجاز (واحد)؛ (۵) Production + مجوز منقضی/نامعتبر → مطابق سیاست D-059 مسدود (واحد)؛ (۶) کاربر بدون Permission → حتی در Development 403/`trade_forbidden` (واحد + HTTP)؛ (۷) کاربر/شرکت متعلق به Tenant دیگر → `company_not_found` (واحد؛ isolation عضویت)؛ (۸) سایر زیرسیستم‌ها → بدون لایسنس همچنان `license_missing` (واحد + HTTP گیت نصب).

## امنیت، داده و سازگاری
- احراز هویت، عضویت/مالکیت شرکت و Tenant، RBAC، Anti-forgery، محدودیت نرخ، CSP و اعتبارسنجی‌ها دست‌نخورده‌اند.
- بدون تغییر Schema/Migration/قرارداد payload؛ بدون داده یا مجوز ساختگی.
- `IsLicenseEntitled` در snapshot همچنان مقدار واقعی را نشان می‌دهد؛ فقط `IsEffectivelyEnabled` رفتار runtime را منعکس می‌کند (برای منوها).

## ریسک‌ها و کارهای باقی‌مانده
- این bypass موقتی است؛ پس از تکمیل Licensing باید فلگ در Development خاموش و حذف شود (این تصمیم و یادآوری در `docs/LICENSING.md` ثبت شده است).
- تست‌های SQL Server و E2E با میزبان واقعی در این محیط اجرا نشدند (skip/عدم دسترسی)؛ CI مخزن مرجع نهایی است.
- در Development با bypass فعال، `/api/v1/me/permissions` بنر را نشان می‌دهد ولی ماژول‌های غیر Trade همچنان بدون لایسنس unusable هستند — طبق طراحی.

## شناسه‌های Git
- Branch: `feature/dev-trade-license-bypass`
- Commit: (پیام‌های commit در PR)
- Pull Request: (این PR؛ طبق دستور صریح کارفرما پس از سبزشدن بررسی‌ها merge می‌شود)
