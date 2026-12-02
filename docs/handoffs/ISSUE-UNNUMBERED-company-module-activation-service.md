# تحویل وظیفه — ISSUE-UNNUMBERED-company-module-activation-service

- **Issue:** `UNNUMBERED` (گام ۳ نقشهٔ راه معماری و امنیت پس از PR #871 و PR #872)
- **Agent/مسئول:** Arena Agent Mode
- **تاریخ:** 2026-12-02
- **وضعیت:** انجام‌شده (در انتظار تأیید نهایی CI روی PR گام ۳)

## هدف و معیارهای پذیرش
- [x] پیاده‌سازی سرویس دامنه/کاربردی `CompanyModuleActivationService` بدون هیچ کش درون‌حافظه‌ای، با ارزیابی بلادرنگ `ICustomerLicenseRuntimeEvaluator`، بررسی تطابق `InstallationId` روی `CompanySetupRecords` و محاسبهٔ سقف مجاز از طریق `CustomerCompanyEntitlementResolver` و `EntitlementPolicyEngine` (هم برای لایسنس v2 مبتنی بر `CompanyEntitlements` و هم لایسنس v1 مبتنی بر `Limits.Subsystems`).
- [x] پیاده‌سازی Endpointهای مدیریتی `GET /api/v1/admin/companies/{companyId:guid}/modules` و `PUT /api/v1/admin/companies/{companyId:guid}/modules/{subsystemCode}` با ترتیب حفاظتی صریح: `TrustedTenantResolver` -> `CompanyAccessService` / `IsInstallationAdministratorAsync` -> مجوز نقش (`roles.view` / `roles.update`) -> اعتبارسنجی CSRF -> کنترل سقف لایسنس -> هم‌زمانی خوش‌بینانهٔ `RowVersion` (`409 Conflict`).
- [x] تکمیل زنجیرهٔ `CustomerProvisioningApplyService` و `CustomerCompanyEntitlementResolver.AreSubsystemsEntitled` برای رد بسته‌های Provisioning نسخهٔ ۵ که زیرسیستم‌های خارج از سقف مجاز آن شرکت را درخواست می‌کنند (`provisioning_not_entitled_for_company`) و ثبت اتمیک ردیف‌های `CompanyModuleActivation` با `Source = "Provisioning"` درون تراکنش `Serializable`.
- [x] ثبت اتمیک رخدادهای ممیزی امنیتی `CompanyModuleActivated`، `CompanyModuleDeactivated` و `CompanyModuleActivationDenied` (همراه `InstallationAdminDataViewed` طبق D-088 برای خواندن توسط مدیر نصب) و افزودن برچسب‌های فارسی به `SecurityAuditAdministrationEndpoints.EventTypeLabels` و `InstallationAdminAudit.ReportEventTypes`.
- [x] پوشش تست واحد و یکپارچگی زندهٔ SQL Server بدون دست زدن به `DenyAllTradeModuleEntitlement` یا مرز خالص `Licensing.Contracts`.

## خلاصه تغییرات
- ایجاد `CompanyModuleActivationService` در `Server/Infrastructure/Access/CompanyModuleActivationService.cs` که برای هر ۵ زیرسیستم قابل‌فعال‌سازی در شرکت (`finance`, `sales`, `inventory`, `treasury`, `TRADE_IMPORT`) وضعیت سه‌گانهٔ `IsLicenseEntitled`، `IsActivatedInCompany` و `IsEffectivelyEnabled = IsLicenseEntitled && IsActivatedInCompany` را محاسبه می‌کند، در نبود لایسنس معتبر یا در وضعیت `Restricted` تمام تغییرات را مسدود می‌سازد، فعال‌سازی خارج از سقف لایسنس را با ثبت رخداد `CompanyModuleActivationDenied` رد می‌کند، و در لایسنس معتبر امکان غیرفعال‌سازی صریح پس از کاهش سقف لایسنس (Downward Amendment) را با حفظ هم‌زمانی خوش‌بینانهٔ `RowVersion` فراهم می‌آورد.
- ایجاد `CompanyModuleAdministrationEndpoints` و ثبت مسیرها در `ApiEndpoints.cs` و سرویس در `Program.cs` با سیاست `AccountKind == "User"`، محدودیت نرخ `ApiSensitivePolicy` و هدر `Cache-Control: no-store`.
- ارتقای `CustomerCompanyEntitlementResolver` و `CustomerProvisioningApplyService` برای اعتبارسنجی زیرسیستم‌های درخواستی بستهٔ v5 در برابر `CompanyEntitlements.Modules` همان شرکت و درج اتمیک ردیف‌های اولیهٔ `CompanyModuleActivation` هنگام راه‌اندازی شرکت.
- افزودن مجموعه تست واحد `CompanyModuleAdministrationEndpointTests` و تست زندهٔ SQL Server در `CompanyModuleActivationServiceSqlServerTests`.

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Access/CompanyModuleActivationService.cs` — سرویس ارزیابی سقف لایسنس، هم‌زمانی `RowVersion` و ثبت اتمیک `SecurityAuditEvent`.
- `Server/Api/CompanyModuleAdministrationEndpoints.cs` — Endpointهای `GET` و `PUT` مدیریت ماژول‌های شرکت با جداسازی مستأجر/شرکت، RBAC و CSRF.
- `Server/Infrastructure/Provisioning/CustomerCompanyEntitlementResolver.cs` — افزودن `AreSubsystemsEntitled` برای بررسی دقیق زیرسیستم‌های مجاز هر شرکت در لایسنس v2.
- `Server/Infrastructure/Provisioning/CustomerProvisioningApplyService.cs` — رد زیرسیستم‌های غیرمجاز در Provisioning نسخهٔ ۵ و درج اتمیک ردیف‌های `CompanyModuleActivation` (`Source = "Provisioning"`).
- `Server/Api/ApiEndpoints.cs` و `Server/Program.cs` — نگاشت مسیرها و ثبت DI؛ بدون تغییر در `DenyAllTradeModuleEntitlement`.
- `Server/Api/SecurityAuditAdministrationEndpoints.cs` و `Server/Infrastructure/Security/InstallationAdminAudit.cs` — برچسب‌های فارسی رخدادهای ممیزی جدید و ثبت آن‌ها در گزارش فعالیت مدیر نصب.
- `tests/Template.Tests/CompanyModuleAdministrationEndpointTests.cs` — تست‌های احراز هویت، ایزولاسیون مستأجر/شرکت، CSRF، ماتریس سقف لایسنس v1/v2/Restricted/Unlicensed، کاهش سقف لایسنس و اعتبارسنجی ورودی/`RowVersion`.
- `tests/Template.Tests/Integration/CompanyModuleActivationServiceSqlServerTests.cs` — تست زندهٔ SQL Server برای درج اتمیک در Provisioning، رد زیرسیستم غیرمجاز v5 و تعارض هم‌زمانی واقعی `RowVersion` (`409 Conflict`).

## تصمیم‌های فنی
- هیچ ADR جدیدی ایجاد نشد و هیچ مهاجرت دیتابیسی در این PR اضافه نگردید (بر پایهٔ جدول و مهاجرت ارائه‌شده در PR #872).
- برای حفظ هم‌خوانی ماشین وضعیت لایسنس (D-059 / D-060 / D-098): در وضعیت بدون لایسنس معتبر (`!IsUsable`) وضعیت مؤثر `IsEffectivelyEnabled` به‌صورت خودکار و fail-closed برابر `false` است و هرگونه نوشتن مسدود و ممیزی می‌شود؛ در وضعیت محدود (`Restricted` — حالت فقط‌خواندنی پس از پایان دوره در نصب اختصاصی طبق D-059 §7 / D-098) دید خواندنی ماژول‌های فعال و مجاز حفظ می‌شود (`IsEffectivelyEnabled` مجوز نوشتن نمی‌دهد) و هرگونه تغییر پیکربندی ماژول جداگانه با `403 license_restricted` مسدود و ممیزی می‌گردد؛ و در لایسنس معتبر (`Valid` / `ExpiringSoon`) غیرفعال‌سازی زیرسیستمی که در اصلاحیهٔ کاهشی از لایسنس حذف شده مجاز است تا مدیر بتواند وضعیت پیکربندی شرکت را هم‌تراز کند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| تجزیهٔ نحوی C# با `tree-sitter-c-sharp` روی همهٔ فایل‌های جدید و ویرایش‌شده | موفق | `0` — بدون خطای نحوی (`ERROR` / `MISSING`) |
| `/tmp/mig-venv/bin/python scripts/verify_migration_model.py --repo-root .` | موفق | `0` — بدون تغییر ناخواسته در مدل EF یا مهاجرت‌ها |
| `python3 scripts/check_static_assets.py` | موفق | `0` — بدون دارایی خارجی یا نقض آفلاین |
| `git diff --check` | موفق | `0` — بدون خطای فاصله‌گذاری یا کاراکتر اضافه |
| `dotnet build` / `dotnet test` (محلی) | اجرا نشده در Sandbox | ابزار `dotnet` در این محیط نصب نیست؛ کامپایل، تست‌های واحد، تست‌های زندهٔ SQL Server و E2E در GitHub Actions CI روی PR بررسی و تأیید می‌شوند. |

## امنیت، داده و سازگاری
- `DenyAllTradeModuleEntitlement` در `Server/Program.cs` دست‌نخورده باقی ماند تا تا پیش از تکمیل گیت‌های سه‌لایه در PR ۴ هیچ مسیری از بازرگانی باز نشود.
- هیچ کلید خصوصی، رمز ثابت یا دادهٔ حساس در کد، تست‌ها یا `DetailsJson` رخدادهای ممیزی ذخیره نشده است.

## ریسک‌ها و کارهای باقی‌مانده
- اعمال سه‌لایه در زمان اجرا (Middleware/Endpoint/Service + تصویر `/api/v1/me/permissions` + جایگزینی کنترل‌شدهٔ `DenyAllTradeModuleEntitlement`) در PR ۴ انجام می‌شود.
- اتصال رابط کاربری React در PR ۵، مجموعه تست ایزولاسیون ۱۰ سناریویی در PR ۶ و راهنمای عملیاتی `docs/TENANT_BACKFILL_RUNBOOK.md` در PR ۷ پیگیری خواهند شد.

## شناسه‌های Git
- Branch: `arena/04c25e93-accounting`
- Pull Request: `#873`
