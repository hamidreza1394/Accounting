# تحویل وظیفه — ISSUE-929-generic-module-enforcement

- **Issue:** 929
- **Agent/مسئول:** backend-developer (Claude)
- **تاریخ:** 2026-12-09
- **وضعیت:** انجام‌شده (Commit انجام نشده؛ بازبینی code-reviewer اعمال شد)

## هدف و معیارهای پذیرش
- [x] Registry واحد داده‌محور: کد ماژول ← پیشوند مسیر، فهرست مسیرهای مستقل از ماژول (با دلیل)، عملیات مستقیم غیر-HTTP و سرویس‌های پس‌زمینه
- [x] تست نگهبان روی `EndpointDataSource` واقعی: Endpoint نه‌پوشش‌داده‌شده و نه در فهرست مجاز = شکست
- [x] تصمیم واحد `ModuleAccessPolicy` با نقطهٔ اتصال `IModuleScopeResolver` (بدون پیاده‌سازی Scope Runtime)
- [x] Fail-closed در خطای ارزیابی و در Endpoint زیر پیشوند ماژول بدون Gate
- [x] تست HTTP روی SQL Server

## خلاصه تغییرات
- `ModuleEnforcementRegistry`: پنج ماژول (`TRADE_IMPORT`→`/api/v1/trade`، و رزرو `/api/v1/{finance,sales,inventory,treasury}`)، ۲۳ ورودی مستقل با دلیل، ۵ سرویس مستقیم Trade (Layer 3 با `ITradeModuleEntitlement`)، ۲ سرویس پس‌زمینهٔ مستقل.
- `ModuleAccessPolicy.EvaluateAsync`: Scope veto اختیاری ← `CompanyModuleActivationService.EvaluateModuleAccessAsync` (License v1/v2/v3، فعال‌سازی، Dedicated/Cloud، Tenant از Context سرور)؛ هر استثنا → رد با `module_evaluation_failed` و Log.
- `CompanyModuleGateMiddleware`: مسیر زیر پیشوند ماژول بدون Gate همان ماژول → 403 `module_policy_missing`.
- Layer 1/2 و `CompanyModuleServiceGuard` از `ModuleAccessPolicy` استفاده می‌کنند (پارامترهای اختیاری جدید؛ امضای قبلی سازگار).

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Access/ModuleEnforcementPolicy.cs` — جدید
- `Server/Infrastructure/Access/CompanyModuleRuntimeGate.cs` — اتصال به Policy و بررسی Registry
- `tests/Template.Tests/Architecture/ModuleEnforcementCoverageTests.cs` — تست نگهبان
- `tests/Template.Tests/Integration/ModuleEnforcementHttpTests.cs` — تست HTTP با Probeهای فقط‌تست
- `Server/Program.cs` — بدون تغییر

## تصمیم‌های فنی
- تصمیم معماری جدیدی ثبت نشد. پیشنهاد: ADR کوتاه برای «Registry پوشش ماژول» (شمارهٔ بعدی از انتهای `docs/DECISIONS.md`).
- `IModuleScopeResolver` فقط می‌تواند رد کند، نه دسترسی بدهد.
- پیشوند ماژول‌های finance/sales/inventory/treasury رزرو قراردادی است؛ امروز Endpoint ندارند.
- HR کد ماژول سروری ندارد؛ در فهرست مستقل با علت «تصمیم مالک باز» ثبت شده (شکاف شناخته‌شده).

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Server.csproj / Template.Tests.csproj -c Release` | موفق | 0 Error |
| فیلتر `ModuleEnforcement` (EF InMemory) | 13 اجرا، 13 موفق، 0 ناموفق | |
| فیلتر Gate/Trade/Architecture موجود (EF InMemory) | 122 اجرا، 121 موفق، 0 ناموفق، 1 Skip | |
| فیلتر ModuleEnforcement روی SQL Server (پس از اصلاحات بازبینی) | اجرا 25، موفق 25، ناموفق 0 | |
| فیلتر Trade/Module/Architecture/MePermissions/CustomerSubjectEntitlement روی SQL Server | اجرا 373 (شامل 25 جدید)، موفق 373، ناموفق 0، Skip 0 | |
| `dotnet test Template.sln` کامل، `check_static_assets.py` | اجرا نشد | ماشین مشترک؛ فقط فیلترشده |

## اصلاحات بازبینی
- `CompanyModuleTradeEntitlement` اکنون از `ModuleAccessPolicy` عبور می‌کند (Scope veto مشترک)؛ کدهای 403 Trade حفظ شد.
- خطای ارزیابی در هر سه لایه 503 با `module_evaluation_failed` است (Trade با `ModuleEvaluationFailedException` و `TradeAccessFilter`).
- `ModuleIndependentRoute.Status` (`Independent` | `KnownGapPendingOwnerDecision`)؛ HR (`org`) Gap است و تست سقف دارد.
- Middleware علاوه بر Path، الگوی مسیر را هم می‌سنجد و فقط برای `RouteEndpoint` عمل می‌کند (Endpoint مصنوعی 405 دست‌نخورده).
- Theoryهای واریانت مسیر (حروف، `/` پایانی، `%69`، `//`).

## امنیت، داده و سازگاری
- بدون Migration/Schema. Trade بدون تغییر رفتار. خطای ارزیابی اکنون 503 است (قبلاً 500 از Middleware استثنا).

## ریسک‌ها و کارهای باقی‌مانده
- Endpointهای HR بدون Gate ماژول؛ Storeهای Trade فقط از طریق سرویس‌ها امن‌اند.
- اجرای کامل `Template.sln` و `check_static_assets.py` انجام نشد.

## شناسه‌های Git
- Branch: claude/generic-module-enforcement
- Commit: ندارد (ثبت‌نشده)
- Pull Request: ندارد
