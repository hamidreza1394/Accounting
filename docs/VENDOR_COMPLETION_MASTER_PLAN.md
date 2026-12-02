# طرح جامع تکمیل Vendor فرانو (VENDOR_COMPLETION_MASTER_PLAN)

- **تاریخ ممیزی:** 2026-12-02
- **مبنای کد:** `main@fbdf9a2ee16833eb43746c01e53a24bf6e3222e2`
- **مأموریت:** تکمیل مرحله‌ای، مستقل، قابل‌آزمون و قابل‌انتشار قابلیت‌های باقی‌ماندهٔ Vendor؛ رعایت کامل `AGENTS.md`، D-107، D-108، D-109 و تصمیمات ثبت‌شدهٔ مالک.
- **منبع حقیقت:** کد در Commit مبنا ← CI ← تصمیم کارفرما ← PRهای ادغام‌شده ← مستندات (D-030). هیچ ادعای Verified بدون اجرای واقعی درج نشده است.

---

## ۱) وضعیت زندهٔ مخزن در زمان ممیزی

| مورد | وضعیت واقعی |
|---|---|
| main HEAD | `fbdf9a2e` (deps bump — خارج از Vendor) |
| آخرین mergeهای کد Vendor | #849 (Design System)، #850 (پنل برند)، #851 (wwwroot+مرورگر)، #852 (فرم راه‌اندازی «۱ از ۳» → `6ee9c886`) |
| CI روی main HEAD | **12/12 Check Run موفق** (dotnet CI شامل build-and-test/client/secret-scan/publish*/e2e، CodeQL×4، Semgrep). Vendor CI به‌دلیل path-filter روی این SHA اجرا نشده؛ آخرین Vendor CIهای سبز روی SHAهای کد Vendor ثبت‌اند |
| PRهای باز | **#853** (فرم راه‌اندازی «۲ از ۳»؛ شاخهٔ `feat/vendor-provisioning-form-redesign`)، #846/#847 (dependabot، خارج از Vendor) |
| پرکارترین شاخهٔ در انتظار | #853 شامل **۸۷ فایل، ~۱۱٬۹۳۶ سطر تغییر**؛ در این شاخه، mergeهای #854 (QA «۳ از ۳») و **#858 (ویزارد راه‌اندازی مشتری + نشست ۳۰ دقیقه‌ای)** نیز ادغام شده‌اند و هنوز به main نرسیده‌اند |

**مرز مهم برای این مأموریت:** محتوای شاخهٔ #853 دقیقاً همان کارهای مراحل ۲، ۳ و بخش بزرگی از ۵ و ۱۲ مأموریت است (Entity `VendorCustomerSetup` + Migration `20261201064250_VendorCustomerSetupWizard`، `VendorCustomerSetupEndpoints`، `VendorCustomerProfileRules`، شماره‌گذاری `CUS/INS/LIC`، `VendorSessionPolicy` (D-126)، پروفایل کامل مشتری D-127، ویزارد ۸ مرحله‌ای `CustomerSetupWizard.tsx`، `CustomerProfile.tsx`، `sessionMonitor`). **هیچ مرحله‌ای از این مأموریت نباید این کارها را دوباره‌سازی کند.** مراحل وابسته پس از Merge #853 روی Base جدید ادامه می‌یابند؛ مراحل مستقل با PR مستقل از main پیش می‌روند.

## ۲) معماری واقعی Vendor در کد

```
Vendor.sln
├── Licensing.Contracts      قرارداد نسخه‌دار v1/v2/v4/v5: LicensePayload/Envelope، CompanyEntitlements،
│                            Provisioning Package/ACK، OfflineRevocationList، EntitlementPolicyEngine، Validatorها
├── Vendor/Vendor.Persistence  DbContext مستقل Vendor (EF Core 10/SQL Server)، 17 Migration + Snapshot،
│                            Identity مدیران، Audit hash-chain (HashVersion، unique EventHash/PreviousHash)
├── Vendor/Vendor.Host       ASP.NET Core 10: Program.cs با Map* برای Bootstrap/Authentication/AccountRecovery/
│                            PasswordChange/RoleManagement/Business/LifecycleReadiness/Provisioning/Approval/
│                            Sales/LicenseAmendment/OfflineRevocation؛ Signing/ (Unavailable*, WindowsCng, Pkcs11)،
│                            Health: /health/live، /health/signing، /health/audit-checkpoint
└── tests/Vendor.Host.Tests  85 فایل تست: Unit + HTTP Integration + SQL Server (گیت‌دار) + Dual-Host E2E
Vendor/Vendor.Web            React 19+TS strict+Vite+Tailwind؛ بخش‌های overview/customers/installations/licenses/
                             contracts/sales/approvals/readiness؛ خروجی build در Vendor.Host/wwwroot (tracked)
tests/vendor-ui              تست‌های Node مخصوص UI Vendor (setup-state، subsystem-catalog و ...)
```

نکات امنیتی پایدار (رعایت‌شده در کد موجود): مجوز سمت سرور در همهٔ endpointها، Anti-forgery روی تغییرات، RowVersion/Idempotency، Audit تراکنشی، `VendorProvisioningCompanyReferenceGate` دوکلیدی (`Provisioning:CompanyReferenceIssuance:Enabled` + قفل کدی `CustomerConsumerReady=false`)، پیش‌فرض signerهای `Unavailable*` با Fail-Closed، بدون رمز پیش‌فرض مشترک، بدون Secret در Git.

## ۳) Baseline فنی ثبت‌شده (اجرای واقعی در این محیط، 2026-12-02)

| آزمون | نتیجه واقعی |
|---|---|
| `dotnet restore Vendor.sln` | موفق |
| `dotnet build Vendor.sln -c Release` | **0 Error؛ 2139 Warning** (عمدتاً CA1861/IDE در فایل‌های Migration تولیدی و تست‌ها) |
| `dotnet test Vendor.sln -c Release` بدون env | 761 کل: 617 موفق، 14 شکست، 130 Skip — **شکست‌ها فقط محیطی**: `Vendor persistence is not configured` به‌دلیل نبود `FARANO_VENDOR_ConnectionStrings__VendorDb` که در CI توسط `.github/scripts/run-vendor-ci-database-checks.sh` تنظیم می‌شود |
| همان تست با env هم‌ارز CI (`FARANO_VENDOR_ConnectionStrings__VendorDb` آزمایشی + `ASPNETCORE_ENVIRONMENT=Development` + `FARANO_VENDOR_DataProtection__KeysDirectory`) | **761 کل: 631 موفق، 130 Skip گیت‌دار SQL Server/Windows/PKCS#11، 0 شکست** |
| `npm ci && npm test` در `Vendor/Vendor.Web` | **18 فایل، 152/152 موفق** |
| `dotnet publish Vendor.Host -c Release` | موفق؛ خروجی بدون فایل `.pfx/.key` |

محدودیت محیط: Docker/SQL Server، Windows، SoftHSM/PKCS#11 Token در sandbox در دسترس نیستند؛ 130 Skip گیت‌دار به CI مخزن واگذار می‌شود (CI main سبز است). **هیچ تستی حذف/تضعیف نشد.**

## ۴) قابلیت‌های تکمیل‌شده (در main، با شاهد)

| قابلیت | Issue | شاهد |
|---|---|---|
| قرارداد نسخه‌دار Provisioning v4 + validator امضا + ACK امضاشده | #228/#235 | `Licensing.Contracts`، PR #229..#232، #293/#294 |
| Vendor provisioning intent + persistence idempotent + export ممیزی‌پذیر + intake ACK | #228 | `VendorProvisioningEndpoints.cs`، handoffهای ISSUE-228-* |
| Maker-Checker عملیات حساس؛ تک‌اپراتوری V1 طبق D-109 | #214 | PR #217..#224، #724، #753؛ self-approval پذیرفته |
| صدور لایسنس فقط پس از signer موفق، پاکت `VendorSignedLicenseEnvelopes` با Sequence یکتا | #214 | `VendorLicenseIssuanceService.cs`، Migration `20261028150000` |
| Offline revocation snapshot امضاشده + sequence تراکنشی (sp_getapplock) + rollback کامل | #214 | PR #375؛ handoff ISSUE-214-vendor-revocation-issuance |
| Providerهای Windows CNG (SoftwareProtected طبق D-107) و PKCS#11/SoftHSM (D-056) با Fail-Closed | #236 | PR #720، #736، #359؛ Runbookهای `docs/runbooks/ISSUE-236-*` |
| Audit hash-chain با HashVersion و unique indexها + preflight fail-closed | #107 | PR #212؛ Migration `20261028110000` |
| Audit checkpoint canonical + `IVendorAuditCheckpointStore` + Production startup guard + Development file store + health/دوره‌ای | #107 | PR #211؛ `VendorAuditCheckpoint*.cs`؛ runbook recovery |
| سفارش/ردیف/پرداخت چندگانه/مطالبات + UI فارسی RTL | #393 | PR #722، #738 |
| Amendment نصب‌محور با sequence بعدی روی همان LicenseId | #393 | PR #739 |
| تحویل/ACK امضاشدهٔ Amendment (قرارداد S-B گزینهٔ A؛ bind پنج‌گانه؛ Applied/Rejected terminal) | #393 | PR #811/#812؛ Issue بسته شد |
| Consumer مشتری: verifier امضا پیش از parse، claim اتمیک nonce، idempotent retry، Enrollment یک‌بارمصرف (MustChangePassword=false پس از Enrollment)، Signed ACK، Apply اتمیک، mapping `CompanySetupRecords` | #235/#392 | PR #329، #684، #686؛ dual-host E2E test |
| Readiness diagnostics فقط‌خواندنی برای یک مشتری | #228 | PR #741 (`VendorLifecycleReadinessEndpoints.cs`) |
| Windows Service lifetime + فرم setup DB فقط-Development (loopback/Windows-only، Credential Manager) | #768 | PR #787، #800، #810 |
| UI Vendor: Design System محلی (بدون CDN)، فرم‌های تجاری، ProvisioningForm با تقویم شمسی | — | PR #849..#852 |

## ۵) کارهای باقی‌مانده به تفکیک Issue

قالب دسته‌بندی: **[کد]** کد قابل‌تولید در این مأموریت؛ **[تصمیم]** نیازمند تصمیم مالک؛ **[عملیات]** نیازمند اجرای عملیاتی مالک/محیط واقعی؛ **[موازی]** در PR باز دیگری در جریان است — ممنوع به دوباره‌کاری.

### #228 — Provisioning و زیرسیستم‌های خریداری‌شده (open)
- **[موازی]** ویزارد/فرم راه‌اندازی: شاخهٔ #853 (پروفایل D-127، ویزارد ۸ مرحله‌ای، ACK history UI).
- **[تصمیم]** بازکردن Gate صدور v5 با CompanyReference؛ شرط کد: `CustomerConsumerReady=false` تا Customer consumer معتبر v5 و mapping (#392) تأیید شود.
- **[عملیات]** آزمون عملیاتی نصب روی دو میزبان/OS هدف؛ وضعیت‌های real evidence برای Provisioning.
- **[کد]** پس از Merge #853: پرکردن شکاف‌های UX باقی‌مانده اگر در بازبینی مشخص شود (بدون تغییر قرارداد).

### #235 — Consumer مشتری و ACK (open)
- **[کد]** تکمیل retry/error semantics و durable readiness/audit روی مسیرهای مصرف‌کننده در صورت یافتن شکاف واقعی در بازبینی کد (PR جداگانهٔ Customer با Migration review).
- **[عملیات]** توزیع/rotation Trust Key عملیاتی، آزمون دو میزبان واقعی، offline transfer واقعی، backup/restore drill.

### #236 — Signer Production (open)
- **[کد]** تمام سناریوهای منفی کد پوشش داده شده‌اند؛ فقط بهبودهای جزئی در صورت یافتهٔ بازبینی.
- **[عملیات]** Key Ceremony واقعی روی Windows Server، ACL هویت سرویس، ثبت Trust Store، rotation/overlap، recovery drill، آزمون fail-closed عملیاتی. **هیچ private key درخواست/ثبت نمی‌شود.**

### #214 — چرخهٔ صدور/ابطال (open)
- **[کد]** گردش Vendor-side صدور/ابطال و provider boundary در main موجود است؛ فعال‌بودن مسیر امضا به provider و کلید معتبر وابسته است و در نبود آن fail-closed می‌ماند.
- **[عملیات — الزام مستقل D-055]** امضای Production برای offline-revocation snapshot به HSM واقعی از مسیر PKCS#11 نیاز دارد؛ این purpose باید کلید ECDSA P-256، KeyId و private-key object مستقل از License/Provisioning داشته باشد و public key آن در trust set مستقل revocation consumer ثبت شود. Key Ceremony دو custodian، ویژگی non-extractable، Runtime sign-only ACL، rotation/overlap، recovery و آزمون sign/verify باید روی HSM/میزبان واقعی انجام شود.
- **مرزبندی D-107:** Windows CNG/Certificate Store با MachineKey و SoftwareProtected فقط برای LicenseEnvelope و Provisioning/Amendment مرکزی Vendor پذیرفته شده است؛ این تصمیم الزام HSM مربوط به offline-revocation را حذف نمی‌کند. هیچ HSM، مدل، credential، adapter یا provider واقعی بدون انتخاب و دسترسی معتبر فرض/فعال نمی‌شود.
- **[عملیات Customer-side]** اجرای end-to-end snapshot با مصرف‌کنندهٔ واقعی، trust update و enforcement طبق #235/#364؛ این کار در PR جداگانه Customer انجام می‌شود و در PR محدود به Vendor تغییر Server/** یا Customer Migration وارد نمی‌شود.

### #107 — Audit checkpoint مستقل (open)
- **[کد]** زنجیره، checkpoint، guard و health کامل‌اند. باقی‌مانده: **[تصمیم]** انتخاب provider/مقصد sink مستقل با credential جدا و retention/immutability؛ **[عملیات]** alerting و recovery drill؛ تفکیک مجوزهای SQL runtime/migration. هیچ fallback فایل/DB محلی به‌عنوان sink Production پذیرفته نیست.

### #391 (بسته با #539) و #401 (open)
- قرارداد Entitlement V2 و policy engine و پل payload معتبر در main هستند؛ **enforcement runtime سمت مشتری** کار مستقل Customer است (خارج از PRهای Vendor این مأموریت).

### #392 — Company مجاز و bootstrap مدیر آفلاین (open)
- mapping/Apply مشتری در main است؛ **[تصمیم+عملیات]** Bootstrap مستقل TenantOwner (D-110) هنوز NotImplemented و اجرای Migration مشتری `AddCompanySetupRecords` روی Staging/DB واقعی نیازمند تأیید مالک است. **این مأموریت هیچ Migration مشتری را اجرا یا تغییر نمی‌دهد.**

### #394 — Sync دوحالته Online/Offline (open)
- قرارداد پاکت/ACK و export امضاشده در main است. **[تصمیم]** تکمیل transport آنلاین احرازشده مالکیت Customer Deployment & Sync (D-060) است؛ Vendor فقط قرارداد را حفظ می‌کند؛ **هیچ پروتکل موازی ساخته نمی‌شود.**

### #396 — First-run gate و Activation Wizard مشتری (open)
- کار Customer است؛ شاخه‌های `agent/396-*` موجودند. خارج از PRهای Vendor این مأموریت.

### #768 — Deployment و Windows Server (open)
- **[کد]** کد lifecycle/setup کامل؛ **[عملیات]** نصب واقعی سرویس، ACL، Secret Store، مجوز SQL، Trust، آزمون Staging/دو میزبان؛ Runbookهای موجود (`docs/DEPLOYMENT.md`، `VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md`) باید پس از هر عملیات به‌روز شوند.

## ۶) ریسک‌های شناسایی‌شده

1. **تداخل با شاخهٔ #853:** بزرگ‌ترین ریسک. هر تغییر موازی روی `VendorBusinessEndpoints.cs`، `Program.cs`، `VendorDbContext`، فرم‌های Vendor.Web یا `docs/PROJECT_STATUS.md`/`WORK_LOG.md` باید پس از Merge آن PR یا با هماهنگی Rebase انجام شود.
2. **Gate v5 خاموش:** فعال‌سازی بدون consumer آمادهٔ مشتری و تأیید مالک ممنوع (قفل کدی مستقل از پیکربندی).
3. **عدم تقارن Test env محلی/CI:** بدون env هم‌ارز CI، 14 تست HTTP به‌سبب نبود Connection String شکست می‌خورند؛ این رفتار باید مستند بماند تا «شکست قدیمی» با خطای جدید اشتباه نشود (فاز ۱ این را مستند و اسکریپت می‌کند).
4. **Warnings انبوه Build (2139):** عمدتاً ناشی از Migrationهای تولیدی؛ پاکسازی سراسری خارج از محدودهٔ این مأموریت است و نباید در PRهای عملکردی انجام شود.
5. **وابستگی wwwroot tracked:** هر تغییر `Vendor.Web` باید با `npm run build` و Commit خروجی در همان PR همراه باشد (قاعدهٔ WORK_LOG #851).

## ۷) نقشهٔ اجرای مراحل مأموریت (۰ تا ۱۴) و معیار پذیرش

هر مرحله: Branch مستقل ← تغییر محدود ← Build/Test/Publish ← مستندات+handoff+WORK_LOG ← PR مستقل با گزارش شواهد ← **بدون Merge توسط Agent**. وابستگی‌ها: مراحل پس از merge مرحلهٔ قبل با Base جدید هماهنگ می‌شوند.

| # | عنوان | محدوده واقعی تعیین‌شده از ممیزی | معیار پذیرش حداقلی |
|---|---|---|---|
| 0 | ممیزی و Master Plan | همین PR: این سند + ثبت در INDEX/WORK_LOG | شواهد واقعی Build/Test/Publish؛ وضعیت هر Issue؛ مرز #853؛ بدون ادعای کاذب |
| 1 | تثبیت زیرساخت و Baseline | مستندسازی env هم‌ارز CI برای اجرای محلی تست‌ها (`docs/TESTING.md`) + اسکریپت dev اختیاری؛ بررسی DataProtection path، Health، Publish؛ ثبت Baseline در PR | Build/Test/Publish سبز؛ صفر شکست غیرمنتظره؛ Skipهای مورد انتظار مستند و در CI متناظر پوشش داده شوند: SQL Server و SoftHSM در `build-test-package` با `FARANO_REQUIRE_VENDOR_SQLSERVER=1` و `FARANO_REQUIRE_PKCS11=1`، ماتریس CNG/Setup HTTP در Windows، و checkpoint file-lock روی Ubuntu/Windows؛ نبود زیرساخت الزامی در CI باید شکست سخت باشد. |
| 2 | Provisioning lifecycle (#228) | پس از Merge #853؛ تکمیل هر شکاف واقعی UX/قواعد؛ بدون بازکردن Gate v5 | Idempotency/RowVersion/Audit حفظ؛ وضعیت‌ها صادقانه؛ تست مرتبط سبز |
| 3 | ویزارد حرفه‌ای راه‌اندازی | در شاخهٔ #853 انجام شده (ویزارد ۸ مرحله‌ای)؛ این مأموریت فقط بازبینی تطبیق با معیارهای مأموریت را ثبت می‌کند | فهرست چک معیارهای مأموریت در برابر کد #853؛ موارد باقی را به Issue ارجاع |
| 4 | داشبورد داده‌واقعی | Endpoint متریک فقط‌خواندنی Vendor (فایل جدید + یک خط ثبت در Program.cs بر پایهٔ main) + صفحه داشبورد پس از Merge #853 | داده فقط از Vendor DB؛ بدون عدد ساختگی؛ Pagination/Empty State؛ تست HTTP 401/200 |
| 5 | تکمیل فرم‌ها | بازبینی فرم‌های موجود در main (خارج از #853) و رفع شکاف‌های Validation/RTL واقعی | هر فرم: مدل/API/Permission/Server-side validation بررسی؛ تست افزوده |
| 6 | Entitlement شرکت‌محور (#391/#401) | فقط مجرای Vendor: حفظ قرارداد و CompanyEntitlementsEditor؛ enforcement سمت مشتری خارج از محدوده | بدون تبدیل Company→Installation-wide؛ تست‌های موجود سبز |
| 7 | Signer و Trust (#236) | بازبینی سناریوهای منفی و health/readiness wiring؛ Runbook به‌روز | ماتریس منفی سبز؛ Fail-Closed حفظ؛ بدون کلید واقعی |
| 8 | Consumer/ACK (#235) | بازبینی کد مصرف‌کننده در main؛ رفع شکاف مستندشده فقط با PR مستقل Customer + Migration review | ماتریس تست امضا/Replay/ACK؛ مرز Server/** رعایت |
| 9 | Lifecycle/Revocation/Amendment (#214/#393/#394) | حفظ قرارداد واحد؛ بدون پروتکل موازی؛ بازبینی مسیر offline و anti-rollback | تست‌های sequence/replay سبز؛ تغییر وضعیت بدون امضا رد می‌شود |
| 10 | Audit/Security readiness (#107) | سند انتخاب sink و اسکلت adapter contract؛ به‌روزرسانی runbook؛ بدون sink جعلی | Not Ready صادقانه در نبود provider؛ تست‌های زنجیره سبز |
| 11 | Deployment/Windows (#768) | به‌روزرسانی Runbook نصب/بازیابی؛ Publish matrix؛ بدون اجرای واقعی | Runbook دقیق و قابل‌تکرار؛ Publish سبز |
| 12 | بازبینی جامع UI/UX | پس از Merge #853: یکپارچه‌سازی باقیمانده، Screenshot صفحات کلیدی | RTL/Responsive/حالت‌ها بررسی؛ بدون وابستگی جدید سنگین |
| 13 | Regression کامل | اجرای Backend+Frontend+Security+Operational در حد محیط | شکست‌های جدید رفع؛ قدیمی‌ها با منشأ مستند |
| 14 | بررسی نهایی PRها | فهرست PRها+CI+وابستگی‌ها؛ گزارش تحویل نهایی | همهٔ PRها CI سبز؛ گزارش شامل Operational Pending صادقانه |

## ۸) اصول ثابت (تکرار برای هر PR)

- Vendor و Customer: دیتابیس/هویت جدا؛ ارتباط فقط API امن/پاکت امضاشده؛ Endpoint مشتری از Configuration.
- Tenant/Company/Installation مستقل؛ CompanyReference فقط opaque؛ هیچ Company-scoped به Installation-wide ارتقا نمی‌یابد.
- بدون رمز پیش‌فرض مشترک؛ Bootstrap یک‌بارمصرف/اتمیک/قابل Audit؛ بدون الزام تغییر رمز پس از Enrollment موفق.
- طبق D-109 همان اپراتور مجاز می‌تواند درخواست را ایجاد و تصمیم‌گیری کند؛ MFA/Permission/Audit/RowVersion/Idempotency حفظ می‌شوند.
- Fail-Closed signer؛ بدون کلید در Git/CI/Config/DB/Log؛ Audit هر startup با AcceptSoftwareKeyRisk صریح.
- ابطال آفلاین فقط با Snapshot امضاشده و Sequence ضد Rollback؛ قطع اینترنت لایسنس Dedicated معتبر را باطل نمی‌کند.
- دادهٔ مالی مشتری بدون دلیل به Vendor نمی‌رود؛ بدون Secret در Log؛ Retention کنترل‌شده.
- **تکمیل کدنویسی ≠ Production Readiness؛** موارد Key Ceremony، دو میزبان، Audit Sink واقعی، Recovery Drill و اجرای Migration مشتری همیشه «Operational Pending» گزارش می‌شوند.
