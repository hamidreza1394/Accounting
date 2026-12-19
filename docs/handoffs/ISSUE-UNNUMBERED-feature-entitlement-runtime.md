# تحویل وظیفه — ISSUE-UNNUMBERED-feature-entitlement-runtime

- **Issue:** UNNUMBERED (اولویت چهارم مأموریت Licensing: اتصال Feature Entitlement به Runtime واقعی)
- **Agent/مسئول:** مسئول ارشد فنی Licensing (Z)
- **تاریخ:** 2026-12-19
- **Branch:** `arena/licensing-phase-4-feature-entitlement-runtime` (بر پایهٔ main @ `5695348e`)
- **وضعیت:** پیاده‌سازی + اصلاح Review Layer 1؛ CI روی آخرین SHA در انتظار تأیید؛ Merge به دست مالک

## هدف و معیارهای پذیرش

- [x] کنترل مجوز Feature در Backend (UI هیچ‌گاه مرجع امنیتی نیست).
- [x] نقطهٔ واحد معماری: بدون تکرار در Controllerها، بدون کلاس Policy موازی، بدون Middleware جدید.
- [x] Payload فقط از Runtime Evaluator (امضا/binding/ابطال/سوییچ enforcement)، هرگز از ردیف دیتابیس.
- [x] Fail-closed در همهٔ شکست‌ها با کد پایدار و پیام فارسی دقیق در سطح HTTP.
- [x] ماتریس تست مأموریت: مجاز، خریداری‌نشده/تخصیص‌نشده، منقضی (Cloud)، غیرفعال، سقف مقداری، Cloud/Dedicated، فراخوانی مستقیم سرویس (Layer 3)، استقلال Company، Dedicated پس از پایان پشتیبانی.

## یافتهٔ کلیدİ (وضعیت واقعی پیش از این PR)

- سه‌لایهٔ Module Gate (middleware + filter + service guard) با `ModuleEnforcementRegistry` data-driven و تست پوشش، از قبل main بود؛ dimension ماژول v3 از طریق `EvaluateModuleV3` در Runtime زنده است.
- متدهای `EvaluateCompanyModuleV3Async`/`EvaluateCompanyFeatureV3Async` در `CustomerCompanyEntitlementResolver` فقط برای آزمون بودند (هشدار صریح: «production code must never call it» — payload بدون بررسی امضا/ابطال از DB می‌خوانند) و **هیچ نقطه‌ای در Runtime به آن‌ها وصل نبود**؛ کاتالوگ پنج Feature پایدار در `LicenseFeatureCatalog` وجود داشت اما هیچ مصرف‌کننده‌ای در Runtime/کلاینت نداشت.
- ردیف‌های ۷ و ۹ Inventory در `ModuleEnforcementRegistry` (جدیدتر از سند) مسیر مستقل ثبت شده‌اند و ریسکشان توسط لایهٔ تصمیم ماژول پوشش داده می‌شود؛ این PR معنای آن‌ها را تغییر نداد.

## تغییرات

1. `CompanyModuleActivationService.EvaluateFeatureAccessAsync` — تنها نقطهٔ تصمیم Feature؛ جزئیات و کدهای پایدار در بخش ۸ سند Inventory.
2. `ModuleAccessRequest` (+`FeatureCode`/`RequestedFeatureCount`) و گام Feature در `ModuleAccessPolicy.EvaluateAsync` (همان try/catch fail-closed).
3. `CompanyModuleEndpointMetadata` (+`FeatureCode`)، اعتبارسنجی ثبت در `RequireCompanyModule` (ناشناخته/ماژول دیگر → InvalidOperationException)، گام Feature در Endpoint Filter، فقط پس از تأیید مجوزهای RBAC (403 + کد پایدار + عنوان فارسی دقیق)، و پارامترهای Feature در `CompanyModuleServiceGuard.AuthorizeAsync` با رد `feature_module_mismatch`.
4. **اصلاح امنیتی Review:** ارزیابی Feature از Layer 1 خارج شد؛ در Layer 2 و Layer 3 فقط پس از موفقیت مجوز عملیاتی اجرا می‌شود. کاربر فاقد مجوز فقط پاسخ عمومی RBAC می‌گیرد و وضعیت Feature افشا نمی‌شود. خطای evaluator/DB همچنان به 503 با `module_evaluation_failed` تبدیل می‌شود و لغو واقعی Request propagate می‌شود.
4. `docs/ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md` §۸ (وضعیت اجرا و مرز صادقانهٔ پوشش).

## تست‌ها (اجرا در این محیط: Linux، SDK 10.0.100)

- `CompanyFeatureEntitlementRuntimeTests` — ۱۴/۱۴ Pass.
- `CompanyModuleRuntimeGateTests` — تست `EndpointFilter_FeatureEvaluationFailure_Returns503AndStableFailClosedCode` و رگرسیون جدید ترتیب RBAC→Feature اضافه شدند؛ نتیجهٔ آن‌ها فقط پس از CI روی HEAD نهایی گزارش می‌شود. عدد ۱۴/۱۴ مربوط به اجرای پیشین، پیش از این تست است.
- رگرسیون: `CustomerSubjectEntitlementEnforcementTests` + `CustomerV3EntitlementResolverTests` + `CompanyModuleActivationModelTests` + `CustomerScopeRuntimeCoreTests` + `CompanyModuleTradeEntitlementTests` + `CustomerProvisioningSubjectEntitlementSelectionTests` → ۷۲/۷۲ Pass؛ `CompanySeatEnforcementTests` + Gate + `ModuleEnforcementCoverageTests` + swtpm/DA-guard → ۵۶/۵۶ Pass.
- اجرای کامل SQL Server/HTTP و کل Solution در CI همین PR؛ نتیجه فقط از دادهٔ واقعی چک‌ها گزارش می‌شود.

## امنیت

- هیچ مسیر عبور، فلگ تازه، cache یا abstraction موازی اضافه نشد؛ `Licensing.Contracts` تغییر نکرد؛ Trade دست‌نخورده ماند. هیچ پیام خطای حساسی از سرور خارج نمی‌شود (فقط کدهای پایدار).

## ریسک و کار باقی‌مانده

- اتصال endpointهای محصولیِ آینده به Featureها با اعلام `FeatureCode` هنگام ثبت endpoint انجام می‌شود (زمانی که قابلیت‌های محصولی مثل بودجه‌بندی ساخته شوند)؛ این مرحله نیازمند کد محصول است نه معماری enforcement.
- پارامتر `RequestedFeatureCount` در Layer-1 HTTP فعلاً از metadata نمی‌آید (null)؛ مصرف واقعی سقف مقداری با ورود endpointهای متعلق انجام می‌شود.


## اصلاح پس از Review — 2026-12-19

- CodeRabbit و Pullfrog یک نقص یکسان را شناسایی کردند: Feature call در Layer 1 بیرون از fail-closed catch بود. این مورد در CompanyModuleRuntimeGate.cs اصلاح و تست بازتولیدکننده در CompanyModuleRuntimeGateTests.cs اضافه شد.
- در خطای عادی evaluator، HTTP 503 با `module_evaluation_failed` بازمی‌گردد؛ `OperationCanceledException` فقط وقتی Request واقعاً لغو شده باشد دوباره پرتاب می‌شود.
- نتیجهٔ CI مربوط به SHA اولیه شامل شکست `e2e / Check that both server variants start` بود؛ آن نتیجه پیش از اصلاح ثبت شده و برای پذیرش نسخهٔ جدید معتبر نیست. CI روی HEAD جدید باید کامل شود.
