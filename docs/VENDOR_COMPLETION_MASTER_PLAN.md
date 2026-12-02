# طرح جامع تکمیل Vendor فرانو (Vendor Completion Master Plan)

- **تاریخ ممیزی:** 2026-12-02
- **مبنای کد:** `main@fbdf9a2ee16833eb43746c01e53a24bf6e3222e2`
- **مرجع مأموریت:** تکمیل قابلیت‌های باقی‌ماندهٔ Vendor به‌صورت مرحله‌ای، مستقل، قابل‌آزمون و قابل‌انتشار؛ با تبعیت کامل از [`AGENTS.md`](../AGENTS.md)، D-107، D-108، D-109 و تصمیمات ثبت‌شدهٔ مالک در [`DECISIONS.md`](DECISIONS.md).
- **محدودهٔ تغییر این مأموریت:** فقط Vendor control-plane (`Vendor/**`، `Vendor.sln`، `tests/Vendor.Host.Tests/**`، `tests/vendor-ui/**`، `Licensing.Contracts/**`) و مستندات آن. هیچ تغییر `Server/**`، Migration دیتابیس مشتری یا consumer سمت مشتری در PRهای این مأموریت مخلوط نمی‌شود.

---

## ۱) وضعیت زندهٔ مخزن در زمان ممیزی

| مورد | وضعیت |
|---|---|
| main HEAD | `fbdf9a2e` (deps npm bump — خارج از Vendor) |
| آخرین merge کد Vendor | `6ee9c886` — بازطراحی فرم راه‌اندازی مشتری «۱ از ۳» (#852)؛ قبل از آن #851 و #850 و #849 |
| CI روی main HEAD | ۱۲/۱۲ Check Run موفق: .NET CI (7 Job)، CodeQL (4)، Semgrep (1)؛ Vendor CI به‌دلیل path filter روی این SHA اجرا نشده (آخرین Vendor CI سبز روی SHAهای کد Vendor) |
| PRهای باز مرتبط | #853 (بازطراحی فرم Provisioning «۲ از ۳»)، #846 و #847 (dependabot EF Tools و Hosting.WindowsServices به 11.0.0 — خارج از Vendor) |
| شاخه‌های باز کاری | `feat/vendor-provisioning-form-redesign` (#853) |

**قاعدهٔ مهم:** PR #853 در جریان است و مراحل جدید مأموریت نباید روی همان فایل‌ها موازی کار کنند؛ برای مراحل وابسته، از merge شدن #853 به‌عنوان Base جدید استفاده خواهد شد.

## ۲) معماری Vendor در کد (وضعیت واقعی)

```
Vendor.sln
├── Licensing.Contracts            قرارداد نسخه‌دار payload/سپول/ACK بین Vendor و Customer (v1/v2/v4/v5)
├── Vendor/Vendor.Persistence      DbContext مستقل Vendor؛ EF Core + SQL Server؛ Migrations و Snapshot
├── Vendor/Vendor.Host             ASP.NET Core 10؛ Authentication/Authorization/Signing/Bootstrap/Development
└── tests/Vendor.Host.Tests        Unit + Integration + HTTP + SQL Server + Dual-Host E2E
Vendor/Vendor.Web                  React 19 + TypeScript strict + Vite + Tailwind؛ SPA جدا برای کنترل‌پلین
tests/vendor-ui                    تست‌های state/catalog و ابزار UI
```

اجزای کلیدی در `Vendor.Host`:
- `Signing/`: دو Provider رسمی — `UnavailableLicenseSigningProvider` (پیش‌فرض، fail-closed) و `WindowsCngSigningProviders`/`Pkcs11SigningProvider` (opt-in پیکربندی)؛ Trust Storeهای `LicenseSigningTrustStore`، `ProvisioningPackageSigningTrustStore`، `ProvisioningAcknowledgementTrustStore`؛ سرویس‌های صدور License، Provisioning، Amendment و Offline-Revocation Snapshot.
- `Authorization/`: `VendorBusinessEndpoints`، `VendorApprovalEndpoints`، `VendorProvisioningEndpoints`، `VendorSalesEndpoints`، `VendorLicenseAmendmentEndpoints`، `VendorOfflineRevocationEndpoints`، `VendorLifecycleReadinessEndpoints`، قواعد خالص (`*Rules.cs`) و **Gate دوکلیدی** `VendorProvisioningCompanyReferenceGate` (`Provisioning:CompanyReferenceIssuance:Enabled` + قفل کدی `CustomerConsumerReady=false`).
- `Authentication/`: Identity + MFA/TOTP + Passkey + Recovery؛ `Development/`: فرم setup دیتابیس فقط-Development (محدود به loopback/Windows، Issue #797/#800).
- `Bootstrap/`: bootstrap گرافیکی/command امن اولین مدیر؛ هیچ رمز پیش‌فرض مشترک وجود ندارد.

UI فعلی (`Vendor.Web/src`): `App.tsx` با بخش‌های overview / customers / installations / licenses / contracts / sales / approvals / readiness؛ فرم‌های `CustomerForm`، `InstallationForm`، `ContractForm`، `LicenseForm`، `ProvisioningForm`، `CompanyEntitlementsEditor`، صفحهٔ `VendorLifecycleReadiness` و `VendorSales`؛ جریان auth با `VendorOnboardingWizard` و بازیابی حساب.

## ۳) قابلیت‌های تکمیل‌شده و تأییدشده (در main، با شاهد)

| قابلیت | Issue | وضعیت | شاهد |
|---|---|---|---|
| مدیریت metadata مشتری/نصب/قرارداد/لایسنس با مجوز سمت سرور، RowVersion و Audit | #228 | تکمیل | `VendorBusinessEndpoints`، تست‌های HTTP |
| Provisioning intent نسخه‌دار v4 با request/nonce/payload-hash و status | #228/#235 | تکمیل | `VendorProvisioningRequests` + resolver |
| Maker-Checker عملیات حساس؛ تک‌اپراتوری طبق D-109 (self-approval مجاز، guard قدیمی حذف) | #214 | تکمیل | PR #724، #753 |
| صدور فقط پس از signer موفق؛ fail-closed در نبود کلید | #214/#236 | تکمیل | `UnavailableLicenseSigningProvider` پیش‌فرض |
| Provider Windows CNG/Certificate Store با MachineKey غیرقابل‌استخراج + Runbook (D-107) | #236 | تکمیل (کد) | PR #720، #736 |
| Provider PKCS#11 + SoftHSM برای Dev/Staging با `AcceptSoftwareKeyRisk` صریح (D-056) | #236 | تکمیل | PR #359 |
| Hash-chain ممیزی با `HashVersion`، unique index روی `EventHash` و `PreviousHash`، preflight fail-closed | #107 | تکمیل | PR #212، تست‌های SQL Server در CI |
| Checkpoint canonical/versioned + `IVendorAuditCheckpointStore` + verify-before-checkpoint + startup guard Production + Development file adapter | #107 | تکمیل | PR #211 و پیگیری‌ها |
| سفارش/ردیف/پرداخت چندگانه/مطالبات + UI فارسی RTL | #393 | تکمیل | PR #722، #738 |
| Amendment نصب‌محور با sequence افزایشی روی همان LicenseId | #393 | تکمیل | PR #739 |
| تحویل/ACK امضاشدهٔ Amendment (قرارداد S-B، گزینهٔ A مالک) | #393 | تکمیل | PR #811/#812؛ Issue بسته شد |
| Offline revocation snapshot امضاشده با sequence و Export مجاز | #214 | تکمیل (سمت Vendor) | PR #375، #781 |
| Consumer مشتری: verifier امضا، claim اتمیک nonce، Enrollment یک‌بارمصرف، Signed ACK، Apply اتمیک، `CompanySetupRecords` mapping | #235/#392 | تکمیل (کد مشتری در main) | PR #329، #684، #686 |
| Readiness diagnostics فقط‌خواندنی «وضعیت چرخهٔ مشتری» | #228 | تکمیل | PR #741 |
| Windows Service lifetime برای Host (کد) + فرم setup DB فقط-Development | #768 | تکمیل (کد) | PR #787، #800 |
| UI Vendor: فرم‌های تجاری، Provisioning، Approvals، Sales، Readiness + Design System محلی بدون CDN | — | تکمیل مرحله‌ای | PR #849–#852 |

**تأییدیهٔ اجرای محلی این ممیزی (2026-12-02):**
- `dotnet build Vendor.sln -c Release`: موفق، 0 خطا.
- `dotnet test Vendor.sln -c Release` با محیط هم‌ارز CI: **761 کل → 631 موفق، 130 Skip (گیت SQL Server)، 0 شکست.**
- `Vendor/Vendor.Web` → `npm ci && npm test`: **18 فایل، 152 تست موفق.**
- `dotnet publish Vendor.Host`: موفق؛ خروجی بدون هیچ فایل `.pfx/.key` (اسکن انجام شد).
- بدون متغیرهای `FARANO_VENDOR_*` در محیط بدون SQL Server، 15 تست HTTP که به پیکربندی Persistence نیاز دارند 500 می‌گیرند؛ این رفتار مورد انتظار و هم‌ارز CI نیست و در CI با container آزمایشی پوشش داده می‌شود (بخش ۷).

## ۴) کارهای در جریان (فقط PR باز)

| PR | موضوع | وضعیت |
|---|---|---|
| #853 | بازطراحی حرفه‌ای فرم راه‌اندازی مشتری: چهار بخش، Select دسترس‌پذیر، مرور پیش از ثبت («۲ از ۳») | باز؛ باید پس از بازبینی مالک Merge شود؛ مراحل بعدی مأموریت از این برای Base وابسته استفاده می‌کنند |
| #846/#847 | dependabot (بخش EF Tools و Hosting.WindowsServices به 11.0.0) | خارج از محدودهٔ Vendor؛ تصمیم مالک |

## ۵) کارهای باقی‌مانده به تفکیک Issue (شامل دسته‌بندی: در کد / در main / فقط PR باز / فقط مستند / نیاز به تست عملیاتی / نیاز به تصمیم مالک)

### #228 — Provisioning و زیرسیستم‌های خریداری‌شده (باز)
- در main: intent v4، approval D-109، signing، export، ACK intake، readiness diagnostics.
- باقی‌مانده: **end-to-end عملیاتی Provisioning v5 با CompanyReference** — به Gate و تصمیم مالک وابسته است (زیر).
- نیاز به تصمیم مالک: بازکردن Gate دوکلیدی `Provisioning:CompanyReferenceIssuance:Enabled` + `CustomerConsumerReady`. این فقط با تأیید صریح مالک باز می‌شود؛ مأموریت فعلی Gate را **باز نمی‌کند**.

### #235 — Consumer مشتری و ACK (باز)
- در main: پایهٔ consumer، trust store، claim/replay، Enrollment، signed ACK، Apply اتمیک.
- باقی‌مانده: trust distribution/rotation عملیاتی، readiness پایدار، retry/error semantics کامل، آزمون Staging دو میزبان واقعی، offline transfer واقعی، backup/restore drill. **این‌ها عملیاتی‌اند و در PR محدود به Vendor قابل انجام نیستند؛ در مأموریت به‌صورت Operational Pending مستند می‌شوند و Runbook لازم آماده می‌شود.**

### #236 — Signer Production (باز)
- در main: Windows CNG/Certificate Store provider، MachineKey، Runbook، PKCS#11/SoftHSM، fail-closed.
- باقی‌مانده: **Key Ceremony واقعی روی Windows Server هدف، ACL هویت سرویس، ثبت Trust Store، rotation/overlap، recovery و آزمون fail-closed عملیاتی** — نیازمند اجرای مالک روی میزبان واقعی؛ مأموریت فقط Runbook را به‌روز و سناریوهای منفی کد را کامل نگه می‌دارد. هیچ Production private key درخواست/ثبت نمی‌شود.

### #214 — چرخهٔ صدور/ابطال لایسنس (باز)
- در main: همهٔ کنترل‌های D-046، صدور تراکنشی، maker-checker (D-109)، offline snapshot.
- باقی‌مانده: **end-to-end ابطال آفلاین روی مصرف‌کنندهٔ واقعی + آزمون عملیاتی + migration در محیط کنترل‌شدهٔ Vendor + threat model نهایی و handoff**؛ بخش کد Vendor کامل است و باقی‌مانده‌ها عملیاتی/مستنداتی‌اند.

### #107 — Audit checkpoint مستقل (باز)
- در main: chain، verifier، checkpoint سرویس، Development adapter، startup guard.
- باقی‌مانده: **Production sink مستقل با credential/retention** (نیازمند انتخاب provider توسط مالک)، alerting و recovery runbook عملیاتی، تفکیک مجوزهای SQL runtime/migration. مأموریت: سند Runbook و قرارداد adapter را کامل می‌کند؛ هیچ sink جعلی معرفی نمی‌شود و نبود sink در Production همان fail-closed موجود را می‌گیرد.

### #391 (بسته شده با #539) و #401 (باز)
- قرارداد Entitlement V2 و resolver در main است؛ **enforcement واقعی سمت مشتری (#401)** کار جداگانهٔ Customer است و در مأموریت Vendor فقط از مجرای قرارداد پشتیبانی می‌شود.

### #392 — ساخت Company مجاز و bootstrap مدیر آفلاین (باز)
- کد مشتری (mapping/Apply) در main؛ **اجرای Migration مشتری `AddCompanySetupRecords` روی DB واقعی/Staging و Bootstrap مستقل TenantOwner** نیازمند تأیید مالک و عملیات کنترل‌شده است. مأموریت هیچ Migration مشتری را اجرا یا تغییر نمی‌دهد.

### #394 — Sync دوحالته Online/Offline (باز)
- مالکیت transport با Customer Deployment & Sync (D-060) است؛ مأموریت فقط در Vendor سمت قرارداد/export/import امضاشده را حفظ و تست می‌کند و هیچ پروتکل موازی نمی‌سازد.

### #396 — First-run gate و Activation Wizard مشتری (باز)
- کار Customer است؛ خارج از PRهای Vendor این مأموریت.

## ۶) ریسک‌ها

1. **تداخل با #853:** مراحل UI بعدی نباید روی `ProvisioningForm` و فایل‌های در دست تغییر آن PR موازی کار کنند.
2. **Gate v5 خاموش است؛** فعال‌سازی بدون consumer آمادهٔ مشتری و تأیید مالک ممنوع است (D-059/#392).
3. **نبود Docker/Windows/SoftHSM در محیط محلی مأموریت:** تست‌های SQL Server/E2E، Windows CNG و PKCS#11 فقط در CI اجرا می‌شوند؛ ادعای «موفق» فقط بر مبنای CI یا اجرای واقعی ثبت می‌شود، نه حدس.
4. **نام تغییر‌پذیر مشتری (#228):** `CustomerNumber` هویت Provisioning را می‌بندد؛ سیاست قفل‌شدن آن پس از صدور باید با تصمیم مالک در سند Provisioning مستند شود (بدون تغییر شماتیک در این مأموریت).
5. **Retention/Audit sink:** نبود sink مستقل در Production باید fail-closed بماند؛ هیچ فایل/DB محلی به‌عنوان sink مستقل Production معرفی نمی‌شود.

## ۷) محدودیت‌های محیط این مأموریت (شفاف‌سازی صادقانه)

- Docker در sandbox در دسترس نیست؛ تست‌های SQL Server محلی اجرا نشدند (130 Skip گیت‌دار). CI مخزن همان‌ها را با container آزمایشی اجرا می‌کند و شواهد CI مرجع است.
- Windows/SoftHSM/PKCS#11 فقط در CI (Windows runner) قابل اجراست.
- هیچ Secret واقعی، Connection String عملیاتی یا کلید خصوصی ساخته/دریافت/ثبت نمی‌شود؛ همهٔ مقادیر حساس از Configuration/Secret Store خوانده می‌شوند و در Logs قرمز می‌مانند.

## ۸) برنامهٔ اجرای مراحل مأموریت (۰ تا ۱۴) و معیار پذیرش هر مرحله

هر مرحله: شاخهٔ مستقل → تغییر محدود → تست/Build/Publish → مستندات + handoff + WORK_LOG → PR مستقل → ادامهٔ مرحلهٔ بعد بدون انتظار تأیید. **هیچ PR merge نمی‌شود؛ تصمیم merge با مالک است.** برای مراحل وابسته، پس از merge مرحلهٔ قبلی، شاخهٔ بعدی روی Base جدید هماهنگ می‌شود.

| مرحله | موضوع | معیار پذیرش حداقلی |
|---|---|---|
| ۰ | ممیزی + این سند (همین PR) | شواهد واقعی Build/Test/Publish؛ فهرست دقیق Issueها/PRها؛ برچسب‌گذاری Operational Pending بدون ادعای کاذب |
| ۱ | Baseline و تثبیت زیرساخت Vendor | build/test/publish سبز؛ گزارش هشدارهای مهم؛ بررسی جداسازی DB مشتری و Fail-Closed startup؛ هیچ تستی Skip/Disable نمی‌شود |
| ۲ | تکمیل Provisioning lifecycle (#228) | Idempotency، RowVersion، مجوز سمت سرور، Audit، تاریخچهٔ request، ACK stateها؛ بدون ادعای Confirmed تا ACK معتبر؛ UI حالت‌ها را صادقانه نشان دهد |
| ۳ | ویزارد حرفه‌ای راه‌اندازی مشتری | ادامهٔ «۳ از ۳» پس از #853؛ اعتبارسنجی لحظه‌ای، Draft، RTL، حالت‌های Loading/Error/Success؛ بدون مرحلهٔ ساختگی |
| ۴ | داشبورد داده‌واقعی | فقط از دادهٔ Vendor DB؛ بدون عدد ساختگی؛ فهرست‌ها با Search/Filter/Sort/Pagination سمت سرور؛ Empty State حرفه‌ای |
| ۵ | تکمیل فرم‌های مدیریتی | بررسی یک‌به‌یک فرم‌ها؛ Validation سمت سرور محور؛ تست واحد/Integration هر فرم؛ RTL و پیام فارسی |
| ۶ | Entitlement شرکت‌محور (#391/#401 مجرا) | کنترل در Service/Backend، نه UI؛ concurrency-safe؛ Audit پذیرش/رد؛ بدون تبدیل مجوز Company به Installation-wide |
| ۷ | Signer و Trust (#236) | سناریوهای منفی کامل تست‌شده؛ Fail-Closed؛ Runbook به‌روز؛ بدون کلید واقعی در Git/CI |
| ۸ | Consumer/ACK closed loop (#235) | تست ماتریس امضا/Replay/ACK دستکاری‌شده/Retry؛ مرز Customer migration رعایت (PR جدا) |
| ۹ | Lifecycle لایسنس، Revocation، Amendment (#214/#393/#394) | مسیرهای صدور/تمدید/تغییر/تعلیق/ابطال با signature و sequence و anti-rollback؛ هیچ قرارداد موازی |
| ۱۰ | Audit/Security/Operational readiness (#107) | Hash Chain + checkpoint tests؛ Runbook بازیابی؛ Rate Limiting/Antiforgery/Secret redaction بررسی‌شده؛ Not Ready صادقانه در نبود provider واقعی |
| ۱۱ | Deployment/Windows Server readiness | Runbook نصب/به‌روزرسانی/بازیابی؛ Publish مستقل؛ Windows Service؛ ACL/HTTPS/DNS؛ بدون اجرای واقعی استقرار |
| ۱۲ | بازبینی جامع UI/UX | Screenshot صفحات کلیدی؛ یکپارچگی Design System؛ RTL و Responsive؛ بدون افزودن وابستگی سنگین |
| ۱۳ | Regression کامل | Backend + Frontend + Security + Operational چهار ستون؛ رفع شکست‌های جدید؛ Failureهای قدیمی با منشأ مستند |
| ۱۴ | بررسی نهایی PRها و گزارش تحویل | فهرست همهٔ PRها + CI + وابستگی‌ها؛ گزارش نهایی قابل‌راستی‌آزمایی؛ تفکیک «کد تکمیل» از «Production Readiness» |

## ۹) اصول ثابت مأموریت (تکرار برای هر PR)

- Vendor و Customer از دیتابیس و هویت جدا هستند؛ ارتباط فقط با API امن/پاکت امضاشده؛ آدرس Customer API از Configuration.
- Tenant/Company/Installation سه مفهوم مستقل؛ CompanyReference فقط opaque؛ هیچ مجوز Company-scoped به Installation-wide ارتقا نمی‌یابد.
- هیچ رمز پیش‌فرض مشترک؛ bootstrap یک‌بارمصرف/اتمیک/قابل Audit؛ پس از Enrollment موفق، الزام تغییر رمز وجود ندارد (تصمیم پذیرفته‌شدهٔ #358).
- MFA، مجوز سمت سرور، Audit، RowVersion، Idempotency در همهٔ مسیرهای Vendor حفظ می‌شوند؛ طبق D-109 همان اپراتور مجاز می‌تواند درخواست را ایجاد و تصمیم‌گیری کند.
- Fail-Closed signer؛ بدون کلید در Git/CI/Config/DB؛ Audit هر startup با AcceptSoftwareKeyRisk صریح.
- ابطال آفلاین فقط با Snapshot امضاشده و Sequence ضد Rollback؛ قطع اینترنت لایسنس Dedicated معتبر را باطل نمی‌کند.
- دادهٔ مالی مشتری بدون دلیل به Vendor ارسال نمی‌شود؛ Retention/Archive کنترل‌شده؛ هیچ Secret در Log.
- «تکمیل کدنویسی ≠ Production Readiness»؛ موارد نیازمند مالک (Key Ceremony، دو میزبان، Audit Sink واقعی، Recovery Drill، اجرای Migration مشتری) همیشه Operational Pending گزارش می‌شوند.
