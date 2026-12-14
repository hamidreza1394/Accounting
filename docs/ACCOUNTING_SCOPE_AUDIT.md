# ممیزی S3-0: وابستگی مالکیت و مجوز به `CompanyId` (2026-12-09)

> وضعیت: `Proposed`؛ پشتیبان D-141. فقط خواندن و تحلیل؛ Build/Test اجرا نشده است. ارجاع خط‌ها از بازبینی معمار روی شاخهٔ #933 است و پیش از پیاده‌سازی باید دوباره راستی‌آزمایی شود.

## یافته‌های کلیدی
1. گزینهٔ «Company با پرچم Individual» را مالک `Rejected` کرده است (D-137 اصلاحیهٔ دوم بند ۱)؛ پیشنهاد نمی‌شود.
2. در Core هیچ Entity سند/دفتر/حساب (Voucher/Journal/ChartOfAccount) وجود ندارد. «اشخاص» و «کالاها» فقط در Trade هستند که طبق D-059 فقط شرکت‌محور است. برای Individual امروز فقط `FiscalPeriod`، کاربران/عضویت، نقش/مجوز و فعال‌سازی ماژول قابل مالکیت است؛ دادهٔ حسابداری غیر Trade باید از ابتدا روی مالک Scope ساخته شود (قابلیت جدید، نه مهاجرت).

## جدول‌های وابسته
- Core: ۱۹ جدول (به‌جز `Companies`) ستون CompanyId دارند؛ ۱۴ جدول `TenantId` (nullable). Trade: ۱۵ جدول `TenantId` و `CompanyId` غیر nullable.
- فاز ۱ (به AccountingScopes منتقل می‌شوند): `UserCompanyMemberships`، `FiscalPeriods`، `CompanyRoles` (و `CompanyRolePermissions`)، `CompanyModuleActivations`، `Users.DefaultCompanyId`.
- فقط شرکت می‌مانند: `CompanySetupRecords`، `ProvisioningRequestClaims`، `CompanyMembershipRequests`، `CorporateGroup*`، `OwnershipRelationships`، `ConsolidationRunCompanies`، HR (۵ جدول، تا تصمیم OD-34)، کل Trade.

## مسیرهای مجوز و Runtime
- `CompanyAccessService` نقطهٔ واحد تصمیم است (`QueryActiveMemberships` با `membership.Company.IsActive/TenantId` و fallback Tenant تهی)؛ ۳۲ فایل Server از آن استفاده می‌کنند.
- `OwnershipScope.FromVerifiedCompany` fallback `TenantId ?? CompanyId` (D-092) دارد؛ Individual هرگز نباید به آن برسد.
- WorkContext/کوکی (`UserId, SessionId, CompanyId, FiscalPeriodId`)، `DatabaseScope(TenantId, CompanyId?, FiscalPeriodId?)`.
- `CompanySeatEnforcementService`: شمارش بر `membership.CompanyId`، مرجع سقف `CompanySetupRecords.CompanyReference` در برابر `CompanyEntitlements[].MaxUsers`؛ قفل `faranou.seat.{id}`.
- `CompanyModuleActivationService` حق ماژول را از `CompanySetupRecords` می‌خواند؛ `CustomerProvisioningApplyService` تنها مسیر ساخت Company/FiscalPeriod/Role/User/Membership/SetupRecord/Activation است و Tenant ثبت‌شده با `CustomerReference` می‌خواهد.
- v3: پارسر سخت‌گیر؛ Payload بدون `companyEntitlements` ⇒ `individual_scope_not_supported`؛ Gate صدور Vendor بسته؛ فلگ Customer خاموش. `MaxConcurrentSessions` فقط parse می‌شود (D-133).
- هشدار: `TradeAuthorizationAdapter` فقط وجود `Company.TenantId` را می‌سنجد؛ با `CompanyAccess` برای Individual ممکن است Trade باز شود ⇒ Guard صریح نوع Scope لازم است.
- فقط Provisioning `FiscalPeriod` می‌سازد؛ Individual بدون مسیر ساخت دوره در `NoEligiblePeriod` می‌ماند.
- کلاینت: ۶۰ فایل غیرتستی `ClientApp/src` به `companyId` ارجاع می‌دهند؛ Server: ۴۱ فایل.

## برنامهٔ PR (وابستگی‌ها)
PR-0 ADR (همین PR) → PR-1 قرارداد `scopeEntitlements` (بدون Migration) → PR-2 Vendor Builder → PR-3 Migration M1+M2 (نیازمند تأیید) → PR-4 `CompanyAccessService` scope-aware + Guardهای Trade/OwnershipScope + صندلی/Gate → PR-5 Reconciler Provisioning خودکار → PR-6 دورهٔ مالی سلف‌سرویس و کلاینت → PR-7 `MaxConcurrentSessions` → PR-8 E2E Staging.

## بررسی‌نشده
Build/Test؛ FK ‌داشتن `SecurityAuditEvents.CompanyId`؛ نیاز به Migration در Vendor؛ عدم صدور هر Envelope v3 در Staging.
