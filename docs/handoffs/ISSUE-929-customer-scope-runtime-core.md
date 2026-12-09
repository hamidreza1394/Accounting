# تحویل وظیفه — ISSUE-929-customer-scope-runtime-core

- **Issue:** #929 (D-141 P1، بخش بدون Schema)
- **Agent/مسئول:** backend-developer (Claude)
- **تاریخ:** 2026-12-09
- **وضعیت:** انجام‌شده (هستهٔ Runtime بدون ذخیره‌سازی؛ ذخیره‌سازی در PR بعدی)

## هدف و معیارهای پذیرش
- [x] Resolver مصرف‌کنندهٔ `scopeEntitlements` فقط از `ValidatedPayload` امضاشده (درس #929)، نه ردیف DB.
- [x] تصمیم ماژول/ویژگی با `EvaluateScopeModuleV3/FeatureV3` + فلگ `SubjectEntitlementEnforcement` + Deployment Mode صریح.
- [x] قطعات Domain خالص: `AccountingScopeKind`، `AccountingScopeBinding`، `ScopeBindingGuard`، `ScopeSeatPolicy` + `IScopeMembershipCounter`، `TradeScopeGuard`.
- [x] Veto نوع Scope برای Trade در `TradeAuthorizationAdapter` (از طریق `OwnershipScope.AllowsTrade`).
- [x] Guard موقت `individual_scope_not_supported` بدون تغییر.
- [x] طراحی پورت ذخیره‌سازی بدون پیاده‌سازی. بدون Migration، Schema یا تغییر داده.

## خلاصه تغییرات
- `CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, scopeReference, subjectReference, installationId)` نتیجهٔ `ValidatedScopeLicense` برمی‌گرداند (سازندهٔ internal؛ جعل‌ناپذیر). رد می‌کند: Subject نامطابق (confused deputy)، Installation نامطابق، Scope ناموجود/تکراری، نوع نامعتبر، `MaxUsers<1`، evaluation ناموفق، payload غیر v3.
- `EvaluateModule/EvaluateFeature`: فلگ خاموش ⇒ `payload_structure_invalid`؛ مود میزبان ≠ مود امضاشده ⇒ `deployment_model_mismatch`. Dedicated: تاریخ پشتیبانی/به‌روزرسانی هرگز مسدود نمی‌کند؛ Cloud: فقط ماژولِ `accessUntilUtc` گذشته؛ `TRADE_IMPORT` همیشه رد.
- `ScopeSeatPolicy`: سقف `MaxUsers` هر Scope از تخصیص امضاشده؛ شمارش از پورت `IScopeMembershipCounter` (فقط Interface).
- `ScopeBindingGuard` (کد پایدار `scope_binding_conflict`): انتقال به Subject دیگر، تغییر نوع، Tenant متفاوت، استفادهٔ مجدد مرجع در نوع دیگر (بدون حساسیت به حروف).
- `TradeScopeGuard`: Veto؛ نوع غیر Company (و مقدار تعریف‌نشده) حتی با `genericAllowed=true` رد می‌شود. `OwnershipScope.Kind/AllowsTrade` و اعمال آن در هر دو `ResolveCurrent*ContextAsync` پیش از هر بررسی مجوز.
- پورت‌ها: `IAccountingScopeStore` (Domain) و `IAccountingScopeProvisioner` + پیاده‌سازی بدون ذخیره‌سازی `AccountingScopeProvisioner` (فقط قواعد Idempotency/Conflict روی پورت؛ در DI ثبت نشده).

## فایل‌های مهم تغییرکرده
- جدید: `Domain/AccountingScopes/{AccountingScopeKind,AccountingScopeBinding,ScopeBindingGuard,ScopeSeatPolicy,TradeScopeGuard,AccountingScopeStorePorts}.cs`
- جدید: `Server/Infrastructure/Licensing/CustomerScopeEntitlementResolver.cs`، `Server/Infrastructure/Licensing/AccountingScopeProvisioner.cs`
- تغییر کوچک: `Server/Infrastructure/Tenancy/OwnershipScope.cs` (Kind/AllowsTrade)، `Server/Infrastructure/Trade/TradeAuthorizationAdapter.cs` (Veto در ۲ نقطه)
- جدید: `tests/Template.Tests/CustomerScopeRuntimeCoreTests.cs`
- بدون تماس: Vendor.Host، ClientApp، Program.cs، LicenseRuntimeGateMiddleware، CompanyModuleActivationService، Access/*. هم‌پوشانی ناگزیر: ندارد (`OwnershipScope.cs` در Tenancy است، نه Access).

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ طبق D-141 (Proposed). Deployment Mode از Payload امضاشده می‌آید و میزبان صراحتاً باید با آن برابر باشد.
- `Kind` در `OwnershipScope` فعلاً همیشه Company است (کارخانهٔ Guid-پذیر عمداً اضافه نشد، D-013).

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet restore Template.sln` | موفق | |
| `dotnet build Server/Server.csproj -c Release` | موفق، ۰ خطا (۱۶۳۶ هشدار موجود قبلی) | build کامل Template.sln اجرا نشد |
| `dotnet test Template.Tests --filter CustomerScopeRuntimeCoreTests` | ۲۸ اجرا، ۲۸ موفق، ۰ ناموفق | |
| `dotnet test Template.Tests` با فیلتر TradeAuthorizationAdapter/OwnershipScope/CustomerSubjectEntitlement/TradeEndpointGate/CoreTenantArchitecture/TradeMultiCompanyTenantIsolation/CompanySeat | ۱۰۹ اجرا، ۱۰۹ موفق | رگرسیون Trade/Legal/v1/v2 |
| `dotnet test tests/Licensing.Contracts.Tests` | ۴۴۲ اجرا، ۴۴۲ موفق | |
| کل `Template.Tests`، Vendor.Host.Tests، تست SQL Server، E2E، `check_static_assets.py`، ClientApp | اجرا نشد | ماشین مشترک؛ فقط تست فیلترشده |

## امنیت، داده و سازگاری
- بدون Migration/Schema/داده. v1/v2 و مسیر Legal بی‌تغییر. Trade برای Company بی‌تغییر.
- محدودیت: `HasPermissionForAllCompanyPeriodsAsync` بر اساس `CompanyId` خام کار می‌کند و Veto نوع را ندارد (ورودی Guid است)؛ PR ماندگاری باید آن را scope-aware کند.

## ریسک‌ها و کارهای باقی‌مانده (PR ماندگاری)
1. M1 `AddAccountingScopes` و M2 `RepointScopeOwnedForeignKeys` (نیازمند تأیید صریح مالک، Backup/Restore، D-121/D-136).
2. پیاده‌سازی `IAccountingScopeStore` با Unique Index روی `ScopeReference`، CHECKها (Individual ⇒ TenantId NOT NULL)، قواعد Idempotency مستند در همان Interface، و ثبت DI.
3. پیاده‌سازی `IScopeMembershipCounter` روی عضویت‌های Scope-owned.
4. `CompanyAccessService` و `WorkContext` scope-aware (تا `OwnershipScope.Kind` بتواند Individual شود؛ بدون fallback D-092 برای Individual).
5. Reconciler نصب/Amendment که فقط از `ValidatedScopeLicense` تغذیه شود؛ برداشتن Guard `individual_scope_not_supported` در `LicenseEnvelopeValidator` همراه با Runtime.
6. Gate ماژول، Seat Enforcement و Provisioning Scope-aware؛ آزمون روی SQL Server واقعی؛ تصمیم OD-34/OD-35.

## بازبینی
- فقط خودبازبینی Lead/Developer انجام شد؛ `code-reviewer`/`security-reviewer` فراخوانی نشد (پیشنهاد: بازبینی امنیتی پیش از PR چون مرز Tenant/Trade حساس است).

## شناسه‌های Git
- Branch: `claude/customer-scope-runtime-core`
- Commit: ندارد (طبق دستور اولیه، Commit نشد)
- Pull Request: ندارد

## بازبینی امنیتی مستقل (security-reviewer) — نتیجه
هیچ یافتهٔ Critical/High/Medium؛ guard `individual_scope_not_supported` دست‌نخورده. یافته‌های Low/Info و وضعیت:
- L1: ادعای «جعل‌ناپذیری» در توضیح کلاس دقیق شد (مرز اعتماد = ورودی فقط از `ICustomerLicenseRuntimeEvaluator`؛ `Usable` عمومی است). **اصلاح‌شده**؛ در بازبینی reconciler باید کنترل شود.
- L2: `HasPermissionForAllCompanyPeriodsAsync` هنوز veto نوع Scope ندارد (امروز بدون فراخوان تولیدی و Kind ثابت Company). **پیش‌نیاز PR ماندگاری.**
- L3: تست veto آداپتر ساختاری است (Implemented، Verified نشده)؛ در PR ماندگاری تست Integration با WorkContext فردی لازم است.
- L4: پارامتر Tenant در provisioner از نوع `Guid` خام است؛ منبع Tenant یک Individual Scope باید پیش از PR ماندگاری در ADR مشخص و نوع به `TenantScope` تغییر کند؛ fallback `TenantId ?? CompanyId` برای Scope ممنوع. **پیش‌نیاز.**
- I1: collation/یکتایی `ScopeReference` را در Migration صریح و ترجیحاً غیرحساس به حروف انتخاب کن. **پیش‌نیاز.**
- I2: `ScopeSeatPolicy.DecideAsync` شمارش‌سپس‌تصمیم است (TOCTOU)؛ در PR ماندگاری باید در تراکنش/قید دیتابیس باشد. **پیش‌نیاز.**
