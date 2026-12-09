# ماتریس تکمیل نهایی Vendor فرانو — مرحله صفر

- تاریخ ممیزی: **2026-12-09**؛ Issue: [#929](https://github.com/hamidreza1394/Accounting/issues/929).
- مبنای کد و `origin/main` پس از `git fetch origin main`: `d5f78127059758347f1e303583ffd86d4c91df61`.
- شاخه مجاز این نشست: `arena/07f9a300-accounting`؛ working tree پیش از کار پاک بود. هیچ شاخه دیگری تغییر نکرد.
- دامنه این تحویل: **ممیزی و برنامه**؛ نه تکمیل مراحل ۱–۹، نه مجوز فعال‌سازی گیت، Merge، Migration عملیاتی یا انتشار.
- منابع: کد همین SHA، نتیجه GitHub Actions، تصمیم‌های D-107/D-109/D-127/D-131..D-137، PRهای ادغام‌شده و سپس مستندات. متن تاریخی Issue به‌تنهایی وضعیت محصول نیست.

## تعریف وضعیت‌ها

| وضعیت در این سند | معنی و حد ادعا |
|---|---|
| Completed | برش مشخص در کد و تست موجود است؛ معادل آمادگی کل محصول یا Production نیست؛ شاهد اجرای محلی/CI جدا ذکر می‌شود |
| Partially Completed | بخشی از مسیر موجود است ولی دامنه درخواست‌شده هنوز کامل نیست |
| Not Implemented | پیاده‌سازی اجرایی مورد موردنظر در مسیرهای بررسی‌شده یافت نشد؛ داشتن DTO یا تست قرارداد کافی نیست |
| Blocked | پیش‌نیاز، قرارداد مصوب، مجوز یا محیط لازم موجود نیست؛ دورزدن کنترل مجاز نیست |
| Production Not Verified | شواهد اجرای واقعی روی محیط هدف در این ممیزی تأیید نشده؛ الزاماً به معنی نقص کد نیست |

یک قابلیت می‌تواند هم Partially Completed و هم Blocked/Production Not Verified باشد. «تست موجود» پوشش درصدی، اجرای موفق، یا اثبات مصونیت امنیتی نیست.

## ۱. وضعیت Git، PR و CI

در زمان شروع، `gh pr list --state open --limit 100` خروجی `[]` داشت؛ PR بازی برای تصاحب/تکرار وجود نداشت. پیش از هر PR بعدی این بررسی باید تکرار شود. تاریخچه محلی کم‌عمق است؛ جزئیات PRهای تاریخی از GitHub خوانده شد.

| PR | وضعیت واقعی GitHub | نتیجه و اثر بر کار بعدی |
|---|---|---|
| [#889](https://github.com/hamidreza1394/Accounting/pull/889) | MERGED؛ `2b985a36c8469f93aa788ad708de5375ccf2c441` | Scope overlap، Lock/Unlock واقعی، ACK v2، پردازش ACK در Vendor، UI و تست dual-host SQL موجودند؛ بازسازی ممنوع. این تست‌ها به‌تنهایی شاهد دو ماشین Staging نیستند |
| [#923](https://github.com/hamidreza1394/Accounting/pull/923) | MERGED؛ `7ac4cc05040ef17ff78e72245d5acd6760c5b020` | Subject/Company V3، Snapshot درخواست، Revision و UI موجود؛ صدور واقعی V3 عمداً بسته است. عبارت Open در بدنه قدیمی PR دیگر وضعیت آن نیست |
| [#925](https://github.com/hamidreza1394/Accounting/pull/925) | MERGED؛ `570407e00b0159d42f5e0e38c5438470a03fab4b` | رفع افشای Snapshot صف تأیید؛ مشاهده Snapshot نیازمند review + issue و مجوز منبع پایدار است، نه صرف approvals.read؛ licenses.read پیش‌نیاز اضافه نیست |
| [#927](https://github.com/hamidreza1394/Accounting/pull/927) | MERGED؛ SHA مبنا | ثبت نتیجه #925 و Screenshot مرورگر با API شبیه‌سازی‌شده؛ نه شاهد live-backend E2E |

### شواهد CI مبنا (مشاهده‌شده، نه اجرای محلی این نشست)

- روی `d5f7812`: **۱۲ Check Run با conclusion=success**؛ [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/48224339193)، [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/48224339322)، [CodeQL](https://github.com/hamidreza1394/Accounting/actions/runs/48224338828).
- Vendor CI روی SHA مستنداتی `d5f7812` ایجاد نشده است؛ علت در `paths` فایل `.github/workflows/vendor-ci.yml` روشن است. این را «Vendor CI اجرا و موفق شد» گزارش نمی‌کنیم.
- روی آخرین SHA کد مرتبط `570407e`: **۱۷ Check Run موفق**؛ شامل [Vendor CI](https://github.com/hamidreza1394/Accounting/actions/runs/48163771180) با SQL/EF snapshot، Windows CNG/setup و guard انتشار Windows. این شواهد کد قبلی‌اند، نه تأیید نصب هدف.
- `/branches/main/protection` با 403 پاسخ داد؛ اما `/rules/branches/main` قابل خواندن بود: چهار status اجباری **secret-scan، client، build-and-test، publish-scripts**؛ حل threadها، Code Owner و linear history نیز در rules حاضرند. تنظیمات تغییر نکردند؛ دسترسی قدیمی 403 به‌اشتباه «هیچ قانون قابل خواندن نیست» تفسیر نشد.
- CI خود PR مرحله صفر پس از ایجاد در [گزارش تحویل](docs/VENDOR_FINAL_COMPLETION_REPORT.md) ثبت می‌شود. هیچ مرحله بعدی با CI معوق/ناموفق آغاز نمی‌شود.

## ۲. ماتریس قابلیت‌ها و معیار پذیرش

برای کوتاهی: `VH` = `Vendor/Vendor.Host`، `VP` = `Vendor/Vendor.Persistence`، `VW` = `Vendor/Vendor.Web/src`، `VT` = `tests/Vendor.Host.Tests`، `LC` = `Licensing.Contracts`. این‌ها مسیر واقعی‌اند و اختصار فقط در جدول است.

| شناسه / قابلیت | وضعیت | شاهد کد و تست | Dependencies / Acceptance Criteria باقی‌مانده |
|---|---|---|---|
| L01 — مالکیت Subject و Company مستقل از سال مالی | Completed در مدل/پیش‌نویس؛ Production Not Verified | `VP/Domain/VendorLicenseSubject.cs`، `VH/Authorization/VendorV3LicenseDraft.cs`، `LC/LicensePayloadV3Validation.cs`؛ `VT/VendorV3SubjectEntitlementTests.cs`، `VT/VendorLicenseSubjectHttpIntegrationTests.cs` | Subject از Customer معتبر؛ legal دقیقاً یک تخصیص Company؛ individual بدون فرض Company حقوقی؛ هیچ تبدیل CompanyReference به Company محلی بدون binding. راستی‌آزمایی Customer در L02 |
| L01b — استفاده حسابداری شخص حقیقی بدون Company | **Not Implemented در مسیر Runtime هدف / Blocked طراحی** | اصلاحیه دوم D-137 حق استفاده مستقیم را Accepted کرده، ولی `AccountingScope` هنوز Proposed است؛ Draft با صفر Company در Vendor با Runtime مستقل یکسان نیست | OD-34/OD-35 و طرح Scope/گذار Core با ADR و دامنه مستقل؛ ساخت Company صوری، حدس Tenant/Scope یا تغییر Core/Trade در PR Vendor ممنوع |
| L02 — صدور واقعی V3 و سازگاری Runtime Customer | **Partially Completed / Blocked** | `VH/Signing/VendorV3IssuanceGate.cs` در هر دو سرویس issuance/amendment فراخوانی می‌شود؛ `LC/LicensePayload.cs` فقط v1/v2 را در `IsSupportedFormatVersion` می‌پذیرد | Consumer/enforcement V3 و شواهد scope/expiry/replay سمت Customer + تصمیم rollout مالک؛ تا آن زمان `customer_enforcement_not_ready` بدون امضا/صدور پایدار بماند. بازکردن گیت در مرحله صفر ممنوع |
| L03 — صدور قدیمی، Canonicalization، امضا و تراکنش Audit | Completed در برش موجود؛ Production Not Verified | `VH/Signing/VendorLicenseIssuanceService.cs`، `VendorLicenseEnvelopeFactory.cs`، `VendorLicenseEnvelopeInspector.cs`؛ `VT/VendorLicenseIssuanceAtomicityTests.cs`، `VendorLicenseIssuanceServiceTests.cs`، `tests/Licensing.Contracts.Tests` | تست امضای مخدوش، کلید ناشناس، تعارض هم‌زمان، Audit و rollback حفظ شود؛ کلید عملیاتی معتبر #236 لازم است |
| L04 — Dedicated/Cloud و تاریخ مستقل هر ماژول V3 | Completed در قرارداد/اعتبارسنجی؛ Runtime Blocked | `LC/LicensePayloadV3Validation.cs`، `LC/LicenseRevisionRules.cs`، `VH/Signing/VendorLicenseAmendmentV3PayloadBuilder.cs`، `VW/SubjectEntitlementsEditor.tsx` | پایان Support در Dedicated نباید perpetual را متوقف کند؛ در Cloud فقط ماژول منقضی مسدود شود؛ اثبات HTTP/runtime با Consumer واقعی، نه فقط validator |
| L05 — Snapshot، BaseSequence/Hash و Revision | Completed در مسیر درخواست؛ صدور V3 Blocked | `VP/Domain/VendorLicenseAmendmentRequest.cs`، `VH/Authorization/VendorV3AmendmentDraft.cs`، `VendorLicenseAmendmentFingerprint.cs`؛ `VT/VendorLicenseSubjectHttpIntegrationTests.cs` | آزمون stale RowVersion/base hash، race، retry یکسان و fingerprint متفاوت؛ تاریخچه قبلی immutable و هیچ rollback/replay پذیرفته نشود |
| L06 — UI لایسنس، Subject و صف بررسی | Partially Completed | `VW/LicenseForm.tsx`، `SubjectEntitlementsEditor.tsx`، `CompanyEntitlementsEditor.tsx`، `VendorApprovals.tsx`، `BusinessLists.tsx` و تست‌هایشان؛ رفع redaction در #925 | داشبورد/جستجو/فرم موجود را نگه‌دار؛ تکمیل تجربه جزئیات و Timeline یکپارچه فقط پس از inventory مسیرها؛ Screenshot و اجرای واقعی با API/DB احراز هویت‌شده لازم است |
| P01 — ثبت مشتری حقیقی/حقوقی، قرارداد و Wizard | Partially Completed؛ هسته موجود | `VH/Authorization/VendorCustomerSetupEndpoints.cs`، `VendorCustomerSetupRules.cs`، `VendorCustomerProfileRules.cs`؛ `VW/CustomerForm.tsx`، `CustomerSetupWizard.tsx`، `lib/customerSetup.ts`؛ `VT/VendorCustomerSetupHttpIntegrationTests.cs` | Wizard فعلی ۸ مرحله با قرارداد اختیاری و verifiedSteps سمت سرور دارد؛ ۹ مرحله پیشنهادی مأموریت دلیل ساخت Wizard دوم یا اجباری‌کردن قرارداد نیست؛ خریدار/Company، resume، validation و جلوگیری از تکمیل ناقص باید آزمون شوند |
| P02 — بسته Provisioning، امضا، Export/ACK و تکمیل | Completed در مسیرهای پشتیبانی‌شده؛ Production Not Verified | `VH/Signing/VendorProvisioningIssuanceService.cs`، `VH/Authorization/VendorProvisioningEndpoints.cs`؛ `VT/VendorCustomerProvisioningDualHostE2ETests.cs`، `ProvisioningAcknowledgementSqlServerIntegrationTests.cs` | تأیید فقط پس از ACK با امضا/trust/nonce/hash و نصب درست؛ دریافت/ارسال آفلاین موجود را با تحویل خودکار آنلاین یکی نکن؛ retry شبکه واقعی و Staging #235 باقی است |
| P03 — Provisioning v5 شرکت‌محور | **Partially Completed / Blocked** | `VH/Authorization/VendorProvisioningCompanyReferenceGate.cs`؛ interlock برابر false و تنظیم Enabled پیش‌فرض خاموش؛ `Server/Infrastructure/Provisioning` و تست‌های v5 موجودند | #392/#235: binding و Migration در Staging، bootstrap، توزیع trust و تأیید مالک؛ صرف false بودن گیت اثبات نبود کل Consumer نیست؛ صدور با configuration تنها باز نشود |
| P04 — Password و Bootstrap اولیه | Partially Completed / Production Not Verified | مرز `Server/Infrastructure/Provisioning` و مسیرهای Bootstrap/Activation مشتری؛ `docs/VENDOR_OPERATIONAL_READINESS_CHECKLIST.md` | Vendor هرگز رمز/Hash مدیر Customer را نگیرد؛ تکمیل و اثبات Bootstrap مستقل Dedicated/Offline طبق D-110 در #392 با مالک Customer؛ اجرای DB اصلی بدون مجوز ممنوع |
| A01 — Amendment افزایش سقف/پشتیبانی، تحویل و ACK | Completed در برش موجود؛ Production Not Verified | `VH/Authorization/VendorLicenseAmendmentEndpoints.cs`، `VendorLicenseAmendmentAcknowledgementRules.cs`، `VH/Signing/VendorLicenseAmendmentDeliveryService.cs`؛ `VT/VendorLicenseAmendmentAcknowledgementSqlServerTests.cs` | Delivered معادل Applied نیست؛ فقط ACK امضاشده درست Applied کند؛ عدم تغییر payment با تصمیم Amendment حفظ شود |
| A02 — افزایش module/user/company و تمدید Cloud V3 | Partially Completed / Blocked با L02 | `VendorLicenseAmendmentV3PayloadBuilder.cs`، `VendorV3AmendmentDraft.cs`، `VW/VendorSales.tsx`، `VendorApprovals.tsx`؛ تست‌های v3/expiry | expired Cloud فقط به‌عنوان base امضاشده برای تمدید مجاز قابل بررسی است؛ validation زمان Runtime نباید تضعیف شود؛ دلیل و before/after immutable لازم |
| A03 — کاهش زیرسیستم/سقف، تغییر Deployment یا بازتخصیص هویت | **Not Implemented به‌عنوان عملیات مجاز / Blocked نیازمند تصمیم قرارداد** | `LC/LicenseRevisionRules.cs` کاهش entitlement، تغییر Deployment و reassignment را رد می‌کند؛ builder V3 نیز `deployment_model_changed` می‌دهد | خواسته مرحله ۳ با invariant فعلی تعارض دارد؛ سیاست زمان اثر، حقوق perpetual، revocation/supersession و Consumer migration باید صریح تصویب شود. این مسیر را با حذف validation «تکمیل» نکن |
| S01 — MFA/TOTP، Passkey، Recovery و Sessions | Completed در برش موجود؛ Production Not Verified | `VH/Authentication/VendorTotpAuthenticator*`، `VendorPasskeyManagementEndpoints.cs`، `VendorAdminSession*`، `VendorAccountRecoveryEndpoints.cs`؛ `VW/VendorSecurityCenter.tsx`، `VendorSecurityOperations.tsx`؛ `VT/VendorSecurityOperationsSuiteTests.cs`، `VendorMultiAuthenticatorTests.cs` | Permissions، MFA، CSRF، lockout/rate-limit و revocation نشست حفظ؛ گردش واقعی مرورگر/Authenticator/SMTP و عدم افشای Secret بررسی شود؛ Maker-Checker دو نفر متفاوت اضافه نشود (D-109) |
| S02 — Hash Chain، uniqueness، Integrity و Checkpoint | Completed در برش کد/تست | `VP/Auditing/VendorAuditWriter.cs`، `VendorAuditChainVerifier.cs`، `VendorAuditCheckpoint.cs`؛ Migration `20261028110000`؛ `VT/VendorAuditChainIntegrationTests.cs`، `VendorAuditCheckpointIntegrationTests.cs` | تست EventHash/PreviousHash/root، HashVersion ناشناس، شکست checkpoint و startup حفظ؛ verifier در همان failure domain اثبات استقلال Production نیست |
| S03 — مقصد مستقل Audit Production | **Not Implemented / Blocked** | فقط `DevelopmentFileVendorAuditCheckpointStore.cs` adapter محلی دارد؛ `VH/Authorization/VendorAuditCheckpointStartupGuard.cs` دقیقاً یک `IProductionVendorAuditCheckpointStore` الزام می‌کند | #107: provider مصوب + failure domain، credentials و retention مستقل، append-only/immutability، alert و recovery drill؛ Local/Fake Store جایگزین نیست؛ Production بدون آن باید fail-closed بماند |
| K01 — signer مرکزی Windows CNG | Completed در کد؛ **Production Not Verified** | `VH/Signing/WindowsCngCertificateStoreSigningModule.cs`، `WindowsCngSigningProviders.cs` و `WindowsCngSigningCertificateCommand.cs`؛ `VT/WindowsCng*Tests.cs` | #236: Key Ceremony روی Windows هدف، MachineKey غیرقابل‌استخراج، هویت سرویس و ACL، validity/usage، trust، rotation/overlap/recovery و تست نبود کلید؛ D-107 الزام HSM خارجی برای این signer ندارد |
| K02 — Offline Revocation و Snapshot امضاشده | Partially Completed / Production Not Verified | `VH/Signing/VendorOfflineRevocationIssuanceService.cs`، `VendorOfflineRevocationSnapshotFactory.cs`، `OfflineRevocationSigningProvider.cs`؛ `LC/OfflineRevocation*`؛ `VT/VendorOfflineRevocationIssuanceTests.cs` | D-055/D-057 از CNG مرکزی مستقل‌اند؛ provider/trust و anti-rollback Consumer واقعی لازم؛ فایل/ردیف DB به‌تنهایی وضعیت Revoked رمزنگاری‌شده نیست؛ سیاست نصب بدون TPM را حدس نزن |
| O01 — فرمان‌ها، Lock/Unlock، overlap و ACK | **Completed در برش #889**؛ Production Not Verified | `VH/Signing/VendorOperationalCommandIssuanceService.cs`، `VendorOperationalCommandAcknowledgementService.cs`، `VH/Authorization/VendorOperationalCommandRules.cs`، `VW/VendorOperationalCommands.tsx`؛ `VT/VendorCustomerOperationalCommandsDualHostE2ETests.cs` | تست expiry/duplicate/replay/race/Failed→Applied حفظ؛ تغییر سخت‌افزار به‌تنهایی مجوز قفل نیست؛ از ساخت engine یا جدول موازی خودداری شود |
| U01 — Usage Report | **Partially Completed در قرارداد؛ Not Implemented در pipeline اجرایی بررسی‌شده** | `LC/CustomerUsageReport.cs` قرارداد canonical/signature دارد؛ `VendorMetricsEndpoints.cs` شمارنده Control Plane می‌دهد نه مصرف Customer؛ جستجو در Host/Persistence و Server مسیر intake/collector مربوط به این قرارداد نشان نداد | قرارداد موجود بازاستفاده شود؛ collector واقعی Customer، intake با trust نصب، bound payload، replay/idempotency، persistence، گزارش/نمودار بدون داده جعلی و هشدار سقف لازم است؛ scope Customer مستقل هماهنگ شود |
| U02 — MaxConcurrentSessions مستقل از MaxUsers | **Not Implemented در enforcement/UI؛ قرارداد جزئی** | `LC/LicensePayload.cs` فیلد اختیاری دارد و صراحتاً enforcement را NotImplemented می‌داند؛ D-133؛ `MaxUsers` seat cap جداست | سیاست block-new/استثناها و lifecycle نشست مصوب + Consumer و تست هم‌زمانی؛ فیلد ساختاری یا شمارش users اثبات cap نشست نیست |
| D01 — Schema/Startup/Deployment/Health و بسته مستقل | Partially Completed | `VH/Schema/*`، `VH/Development/*`، `Vendor/deploy/windows`، `deploy/Update-FaranoInstallation.ps1`، `.github/workflows/vendor-ci.yml`؛ `VT/VendorSchema*Tests.cs` و تست guard انتشار | #768: اجرای VS2026 و SQL واقعی، health/readiness، identity/DataProtection/ACL، upgrade/rollback، restore و دو میزبان Staging؛ کد package guard موجود است و نباید مجدداً ساخته شود |
| D02 — Backup/Restore و دو میزبان مستقل Windows | **Production Not Verified / Blocked محیط** | Runbookها در `docs/runbooks` و `Vendor/deploy/windows`؛ تست‌های دو Host در CI | دسترسی و مجوز مالک، DB و کلید آزمایشی مستقل، TLS و قطع/وصل واقعی، backup خارج میزبان و restore drill؛ TestServer یا دو DB در CI معادل دو ماشین نیست |
| X01 — UX نهایی تمام صفحات و Browser E2E واقعی | Partially Completed / Production Not Verified | صفحات RTL و design components در VW؛ ۴۰۲ تست فعلی؛ `tests/vendor-ui`؛ شواهد `docs/handoffs/pr923-browser-verification.md` و Screenshotهای #927 | inventory مسیرهای Dashboard/Customer/Company/Contract/License/Provisioning/Amendment/Activation/Security/MFA/Audit/Commands/Usage/Settings/Reports؛ desktop/mobile/keyboard/axe/console/network و permissions با داده آزمایشی واقعی؛ صفحه Usage کامل هنوز موجود نیست |
| Q01 — آمادگی انتشار یکپارچه | **Blocked** | CI سبز مبنا فقط evidence کدهای فعلی است؛ L02، P03، S03، K01، U01/U02 و D02 بازند | تمام مراحل مستقل، CI سبز SHA نهایی، migration/model/SQL و Security Regression، staging واقعی و تأیید مالک؛ اکنون آماده انتشار اعلام نمی‌شود |

## ۳. VendorDb و Migrationها

- Context موجود `Vendor/Vendor.Persistence/VendorDbContext.cs` است و Snapshot اختصاصی `VendorDbContextModelSnapshot.cs` دارد؛ با `Infrastructure/Persistence/DatabaseContext` مشتری یکی نیست.
- بررسی ایستای پوشه Vendor: **۲۳ Migration** (بدون شمردن Designer/Snapshot)، همه دارای Designer، بدون نام تکراری `CreateTable` در بخش Up استخراج‌شده. این بررسی متنی **اثبات نبود تمام تعارض‌های SQL/model نیست**.
- آخرین Migration: `20261208000000_VendorV3SubjectEntitlements`؛ جدول `VendorLicenseSubjects` و ستون‌های شواهد Amendment به مدل موجود اضافه شده‌اند؛ نیازی به جدول Subject/Revision موازی نیست.
- Constraint `CK_VendorLicenseAmendmentRequests_V3Evidence`: برای V3، `BaseSequence IS NOT NULL AND >= 1`، hash، snapshot و reason لازم است؛ index یکتای IdempotencyKey و FK IssuedEnvelope موجودند.
- Migrationهای قبلی `20261204120000_VendorOperationalCommands`، `20261204150000_VendorOperationalCommandAcknowledgement` و `20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement` از قبل موجودند؛ دوباره ایجاد نشوند.
- **یافته باز deployment:** طبق هشدار موجود در [Runbook Vendor، بخش «عیب‌یابی دیتابیس آماده نیست»](Vendor/README.md)، اجرای اسکریپت تولیدشده با `dotnet ef migrations script` هنگام عبور از `20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement` روی SQL Server 2022 با `Invalid column name 'IssuedSequence'` شکست خورده است (شاهد تاریخی sqlcmd، نه بازتولید تازه این نشست). خود Migration پس از AddColumn، backfill SQL این ستون را ارجاع می‌دهد؛ عبور `MigrateAsync`/snapshot یا inventory ایستا، سلامت batching اسکریپت SQL را اثبات نمی‌کند. مسیر دستی مستند `dotnet ef database update --project Vendor/Vendor.Persistence --startup-project Vendor/Vendor.Host --context VendorDbContext` فقط پس از توقف سرویس، بررسی `database-status` برای **همان DB**، بازبینی، backup و **تأیید صریح مالک دیتابیس** مجاز است؛ این ممیزی هیچ‌یک را اجرا نکرده و این مسیر را مجوز اجرا روی Production نمی‌داند. ریشه‌یابی batching و regression اجرای script در مرحله ۷/۹ لازم است؛ Migration تاریخی در PR ممیزی بازنویسی نشد.
- تست‌های موجود: `VendorModelSnapshotTests`، `VendorLicenseSubjectHttpIntegrationTests` (SQL constraint، roundtrip و race)، `VendorSchemaMigrationTargetSqlServerTests` و `VendorLicenseAmendmentMigrationBackfillTests`.
- اجرای تازه `dotnet ef ... has-pending-model-changes`، Up/Down و SQL Server در این نشست **اجرا نشده** (SDK/Docker/SQL محلی موجود نیست). شاهد CI قبلی در بخش ۱ است. وضعیت Schema یک نصب واقعی بدون اتصال مجاز به همان نصب **Not Verified** است. هیچ Migration روی Customer/Production اجرا نشد.

## ۴. اختلاف مستندات با کد و تصمیم‌های لازم

1. Snapshotهای قدیمی `PROJECT_STATUS.md` و ماتریس‌های 2026-12-02 پیش از #889/#923/#925 هستند؛ ادعاهای «فرمان فقط Vendor-side»، «Amendment ACK فقط طرح»، یا «Subject V3 وجود ندارد» برای مبنای حاضر معتبر نیستند. تاریخچه حذف نمی‌شود؛ این سند به‌عنوان delta جدید خوانده شود.
2. comment تاریخی گیت Provisioning v5 می‌گوید Consumer هنوز verifier/mapping ندارد؛ در کد Customer و checklist شواهد پیاده‌سازی وجود دارد. **وضعیت گیت همچنان بسته است**، ولی علت را «کل Consumer نوشته نشده» ساده‌سازی نمی‌کنیم؛ readiness عملیاتی/مجوز جداست.
3. بدنه #236 الزام قدیمی HSM و دو اپراتور متفاوت دارد؛ به‌روزرسانی خود Issue و D-107/D-109 مقدم‌اند. چنین محدودیت‌هایی دوباره اضافه نمی‌شوند.
4. درخواست کاهش ماژول و تغییر Deployment در مرحله ۳ در کد فعلی مجاز نیست. نیاز به تصمیم مشخص درباره اثر حقوقی/زمانی و مسیر migration دارد؛ «الزام مأموریت» جای طراحی قرارداد امن و تأیید تغییر invariant نیست.
5. Wizard موجود قرارداد را اختیاری می‌داند (D-127) و هشت مرحله واقعی دارد؛ فهرست ۹ مرحله پیشنهادی به‌خودی‌خود ناسازگاری یا نیاز به فرم دوم نیست. RHF/Zod در `Vendor.Web/package.json` موجود نیستند؛ الزام سازگاری به معنی افزودن وابستگی یا بازنویسی کور نیست.
6. سیاست رفتار `MaxConcurrentSessions` و جزئیات scope/frequency/retention مصرف باید پیش از اجرای pipeline نهایی شوند؛ MaxUsers جایگزین آن نیست.
7. اصلاحیه دوم D-137 استفاده مستقیم Individual بدون Company را Accepted کرده، اما `AccountingScope`، OD-34/OD-35 و طرح گذار مستقل هنوز کامل نیستند. پذیرش Subject بدون Company در فرم Vendor، تکمیل این نیاز Runtime نیست. تغییر Core/Trade برای حل آن خارج از این PR است.

## ۵. Dependencies و Blockerها

| شناسه | مانع / مسئول رفع | شرط خروج قابل سنجش |
|---|---|---|
| B01 | توپولوژی تحویل: نشست فقط شاخه ثابت فعلی را مجاز می‌داند؛ کاربر PR/شاخه مستقل برای هر مرحله می‌خواهد | پس از تحویل مرحله صفر، نشست با شاخه مجاز مستقل برای مرحله بعد؛ هیچ ساخت/تعویض شاخه یا تجمیع پنهان مراحل در این نشست انجام نشود |
| B02 | L02 — آمادگی V3 Customer و مجوز rollout مالک | PR Consumer/enforcement مستقل + HTTP/SQL منفی و مثبت + شواهد rollout؛ گیت تا آن زمان حفظ شود |
| B03 | #392/#235 — v5 binding/bootstrap/trust/شبکه | اجرای مجاز Staging و ACK معتبر، bootstrap امن و تصمیم صریح فعال‌سازی |
| B04 | #107 — provider مستقل Audit | انتخاب/provision مصوب و شواهد append-only، credentials/retention/failure domain مستقل و بازیابی |
| B05 | #236/#768 — Windows/کلید/هویت/SQL/شبکه هدف | دسترسی عملیاتی مجاز و اجرای runbook؛ Secret در chat/Git/CI تحویل نشود |
| B06 | A03/U02 — تغییر invariant و سیاست تجاری/نشست | تصمیم معماری مصوب و تست قرارداد/Consumer؛ نه حدس یا حذف validation |
| B07 | ابزار محلی | SDK .NET 10، SQL Server آزمایشی و Windows/PowerShell برای آزمون‌های مربوط؛ در این نشست از CI جدا گزارش شود؛ نصب از میزبان‌های خارج allowlist ممکن نیست |

## ۶. Proposed PR Sequence — هر ردیف یک تحویل مستقل

هیچ PR آینده‌ای ایجادشده یا تکمیل‌شده فرض نشده است. ترتیب ۰→۹ طبق مأموریت حفظ می‌شود؛ اگر شرط خروج مرحله‌ای برقرار نشود، شروع مرحله بعد مجاز نیست. در نشست فعلی فقط مرحله صفر قابل تحویل مستقل است (B01).

| مرحله / عنوان پیشنهادی PR | تغییر متمرکز، بدون بازسازی | شرط ورود | Acceptance Criteria و شواهد الزامی خروج |
|---|---|---|---|
| ۰ — ممیزی نهایی و ماتریس تکمیل Vendor | همین سند، گزارش، handoff و اشاره وضعیت | مبنای main/PR/Issue خوانده‌شده | عدم تغییر runtime/schema؛ لینک‌ها و شواهد واقعی؛ چهار check اجباری سبز؛ محدودیت‌ها شفاف |
| ۱ — تکمیل چرخه V3 با قرارداد Customer تأییدشده | فقط gapهای L02/L04/L06؛ حفظ #923/#925 | شاخه مجاز جدید؛ رفع B02 یا تعیین رسمی scope PR بدون ادعای تکمیل کامل | issuance/renewal race، canonical/signature، replay/rollback، Company scope، unauthorized، audit atomicity روی SQL؛ Consumer V3 واقعی؛ UI جزئیات/Timeline و Screenshot؛ gate فقط با مجوز |
| ۲ — تکمیل Provisioning و Wizard موجود | gapهای P01..P04؛ بدون Wizard/Entity تکراری | مرحله ۱ و CI آن سبز؛ B03/B05 متناسب | حقیقی/حقوقی، parent بدون activation خودکار، draft/resume امن، signature/nonce/hash، retry/ACK، bootstrap مستقل و نبود password در Vendor؛ دو Host و browser واقعی |
| ۳ — تکمیل Amendment و نمای تفاوت | gapهای A02/A03؛ reuse snapshot/delivery/ACK | مرحله ۲ سبز؛ B06 رفع | افزودن/کاهش فقط مطابق سیاست مصوب؛ before/after immutable؛ idempotency، no-side-effect rejection، ACK معتبر و Timeline؛ SQL concurrency و UI |
| ۴ — سخت‌سازی Audit و امنیت عملیاتی | gapهای S01..S03؛ نه بازنویسی MFA | مرحله ۳ سبز؛ انتخاب sink مستقل B04 | integrity/hash/version/root/fork، startup/checkpoint fail-closed، alert/recovery؛ MFA/passkey/recovery/session/CSRF/rate-limit و no-secret regression؛ UI سلامت |
| ۵ — تکمیل Signing/Revocation عملیاتی | gapهای K01/K02؛ حفظ تفکیک D-107 و D-055/057 | مرحله ۴ سبز؛ محیط/کلید مجاز B05 | CNG ACL/service identity، invalid/expired/missing key، rotation/overlap/recovery، signed snapshot و Consumer anti-rollback؛ کد و ceremony جداگانه ثبت شوند |
| ۶ — Usage واقعی و تکمیل گزارش عملیات | U01/U02؛ engine فرمان #889 دست‌نخورده مگر regression واقعی | مرحله ۵ سبز؛ scope Customer و سیاست مصرف/نشست مصوب | collector→signed report→verified durable intake، replay/idempotency/trust/limits، نمودار/فیلتر بدون fake؛ MaxConcurrentSessions مستقل؛ expiry/retry فرمان‌ها regression |
| ۷ — استقرار تکرارپذیر و بازیابی Vendor | gapهای D01/D02؛ reuse schema/package guard | مرحله ۶ سبز؛ دسترسی Staging مجاز | Windows dev و Windows Service، migration مستقل VendorDb، schema/config/health/readiness، DataProtection، backup/restore واقعی و دو میزبان TLS؛ هیچ DB اصلی بدون مجوز |
| ۸ — بازبینی UX یکپارچه تمام مسیرها | gapهای X01، design system موجود، فارسی RTL | مرحله ۷ سبز و Backend واقعی قابل اجرا | responsive/keyboard/axe، CRUD/validation/dialog/drawer، console/network/permission، loading/error/empty، بدون دکمه بی‌عمل؛ Screenshot واقعی صفحات اصلی با نوع داده/محیط مشخص |
| ۹ — رفع regressionهای یکپارچه و پذیرش انتشار | **کد/تست اصلاحی واقعی**، نه PR صرفاً مستنداتی | مرحله ۸ سبز؛ قابلیت‌ها و محیط آماده | Build/Test هر دو Solution، SQL/EF snapshot/migration، concurrency/transaction/security، frontend typecheck/build/test/browser، بررسی duplicate/dependency/dead code، CI SHA نهایی، گزارش نهایی و تصمیم مالک |

PRهای وابسته باید base و وابستگی خود را صریح ثبت کنند. Merge فقط با مجوز مالک؛ تغییر required checks، skip کردن تست یا بازکردن گیت برای حرکت به مرحله بعد ممنوع است. نیاز به مراحل Customer مستقل، مجوز تصاحب PR/شاخه دیگران ایجاد نمی‌کند.

## ۷. Baseline آزمون اجراشده در این نشست

محیط Linux، Node `v22.22.3`، Python `3.11.2`؛ .NET SDK، Docker و PowerShell در PATH یافت نشدند.

| فرمان | نتیجه واقعی |
|---|---|
| `cd Vendor/Vendor.Web && npm ci --no-fund --no-audit` | موفق؛ lockfile تغییر نکرد |
| `npm run typecheck` | موفق |
| `npm test` | **۴۰۲/۴۰۲ تست، ۳۶ فایل، موفق**؛ بدون حذف/تضعیف تست |
| `npm exec vite build -- --outDir /tmp/vendor-audit/web-build` | موفق؛ خروجی بیرون Git، فایل‌های production موجود بازنویسی نشدند؛ typecheck جداگانه بالا اجرا شد |
| `npm audit --omit=dev --audit-level=high` | موفق؛ صفر آسیب‌پذیری گزارش‌شده در scope runtime همان لحظه؛ اسکن dev/اثبات نبود تمام آسیب‌ها نیست |
| `python3 scripts/check_static_assets.py` | موفق؛ بدون ارجاع CDN در دامنه اسکریپت |
| `python3 -m unittest discover -s Vendor/deploy/windows/tests -p 'test_*.py' -v` | **۴۸/۴۸ موفق**؛ guard با fixture، نه artifact تازه dotnet publish |
| Build/Test .NET، SQL، EF CLI، PowerShell/CNG، Browser E2E تازه | **اجرا نشده**؛ محیط لازم موجود نیست؛ شواهد CI قبلی در بخش ۱ جای اجرای تازه محسوب نمی‌شود |

هشدارهای موجود baseline حذف/پنهان نشدند: React `act(...)` در تست‌های License/Contract/Installation و jsdom `navigation`/`canvas getContext` چاپ شد، با exit code صفر. این‌ها محدودیت/بدهی کیفیت تست و شبیه‌سازند و در مرحله ۸/۹ باید ریشه‌یابی شوند؛ افزودن canvas یا خاموش‌کردن warning برای سبزکردن خروجی در ممیزی مجاز نیست. هیچ lint script در package فعلی Vendor تعریف نشده؛ «Lint موفق» ادعا نمی‌شود.

## نتیجه مرحله صفر

قابلیت‌های مهم پیش‌تر ساخته شده‌اند؛ شکاف اصلی «نبود کل Vendor» نیست. **صدور V3 قابل مصرف، sink مستقل Audit، عملیات کلید و Staging، pipeline مصرف، و تصمیم‌های تغییر کاهشی/Deployment/نشست** هنوز مانع تکمیل مأموریت‌اند. خروجی این مرحله نقشه قابل بازبینی است، نه گواهی آمادگی انتشار. وضعیت PR/Commit و ادامه مأموریت در [گزارش جاری](docs/VENDOR_FINAL_COMPLETION_REPORT.md) نگهداری می‌شود.

## ۸. ادامه اجرایی پس از ممیزی — تجزیه وابستگی‌ها و وضعیت فعلی نشست

> این بخش بر وضعیت فعلی مخزن/نشست تقدم دارد؛ جداول بالا snapshot تاریخی ممیزی مرحله صفرند، نه گزارش زنده. تاریخ مبنا در snapshot با شاخه جاری اشتباه نشود: شاخه مجاز اکنون `arena/afecdde9-accounting`، مبنا `ba5e2f5f81e829d8bc2959e94d0559429e754bf2` و وضعیت `active` است. PR #930 ادغام شده؛ PR #931 متعلق به عامل دیگر و باز/دست‌نخورده می‌ماند.

قاعده اجرایی اصلاح‌شده: توالی ۱→۹ تنها ترتیب تحویل/بازبینی است و **شرط توقف برای قابلیت مستقل در مرحله دیگر نیست**. هر ردیف چهار چیز را جدا می‌کند: وابستگی اثبات‌شده، کار مستقل، کار وابسته به مرحله ۱/V3، و آنچه اکنون قابل کدنویسی/تست است. ادعای Production/Customer rollout از تست CI نتیجه نمی‌شود.

| مرحله | وابستگی واقعی (فقط همین موارد می‌توانند همان برش را متوقف کنند) | کار مستقل که باید ادامه یابد | موارد واقعاً وابسته به مرحله ۱ / Customer V3 | کار قابل پیاده‌سازی و تست در همین شاخه | پیشرفت واقعی این نشست |
|---|---|---|---|---|---|
| ۱ — Licensing V3 | صدور پایدار نیازمند Parser/Resolver/Enforcement معتبر Customer، توافق rollout و اثبات Company/module/expiry/replay؛ گیت `customer_enforcement_not_ready` باید بسته بماند. | Draft، Snapshot، صف review، کنترل مجوز/PII، تست‌های رد/بدون side-effect و بررسی‌های قدیمی v1/v2 همچنان قابل نگهداری‌اند؛ هیچ‌کدام مجوز صدور V3 نیست. | فقط امضا/صدور/تمدید V3 قابل مصرف و مسیرهای Runtime مصرف‌کننده. | تکمیل تست‌های مستقل برای Draft و amendment snapshot و حفظ redaction؛ کارهای نیازمند dotnet در CI با PR مجزا، بدون دورزدن گیت. | هیچ تغییر issuance/gate یا claim تکمیل V3 انجام نشد؛ بررسی قبلی Gate همچنان معتبر است. |
| ۲ — Provisioning/Wizard | انتقال به نصب واقعی به trust enrollment، bootstrap و اجرای کنترل‌شدهٔ مناسب همان deployment نیاز دارد؛ تست UI یا ACK fixture آن را جایگزین نمی‌کند. | Wizard هشت‌مرحله‌ای موجود، resume، ثبت مشتری حقیقی/حقوقی، قرارداد اختیاری، نگه‌داری draft، امنیت PII و قواعد Dedicated/Cloud مستقل از صدور V3 قابل تکمیل‌اند. | هر گامی که باید License V3 واقعاً صادر/نصب کند یا entitlement V3 را فعال کند. | تست و بهبود Wizard فعلی و مسیر bootstrap جدا؛ هر رفتار کلید/ACK فقط با trust واقعی و fail-closed. | کد Customer Setup تغییر نکرد؛ آزمون Vendor مستقلی افزوده شد تا انقضای Support صرفاً اطلاع‌رسانی باشد و نرم‌افزار/وضعیت activation را تغییر ندهد (اجرا در GitHub CI لازم است). |
| ۳ — Amendment | کاهش حق یا تغییر Deployment به تصمیم سیاست محصول/قرارداد و رفتار سازگار Customer نیاز دارد؛ نباید با حذف validation حل شود. | Snapshot/base hash، RowVersion، idempotency، رد بدون side-effect، UI مقایسهٔ before/after و نمایش Timeline برای تغییرات پشتیبانی‌شده قابل تست است. | ساخت payload/امضای V3 و اعمال revision در Customer Runtime. | گسترش تست‌های concurrency/atomicity موجود و UX مقایسه، بدون بازکردن گیت. | کد Amendment تغییر نکرد. |
| ۴ — Security/Audit | اثبات sink مستقل نیازمند انتخاب و provision مجاز، credential/retention/failure domain و recovery drill واقعی است. | MFA/Permission موجود، منع افشای secret/PII، کنترل دسترسی endpoint، audit event و رد fail-closed قابل ممیزی و تست هستند. | هیچ؛ فقط بخش‌هایی که نیازمند rollout کلید/Consumer اند، به مراحل ۱/۵ وابسته‌اند. | تست‌های negative-access و no-secret در کد موجود؛ credential یا sink در repo/config عمومی اضافه نشود. | بدون تغییر Backend Audit؛ شواهد عملیاتی همچنان Not Verified. |
| ۵ — Signing/Revocation | اجرای Windows CNG، هویت سرویس/ACL، ceremony، rotation/recovery نیازمند Windows و دسترسی عملیاتی مجاز است. | validatorهای کلید، key purpose separation، رد key ناشناخته/منقضی، امضای Snapshot و تست قرارداد مستقل قابل توسعه‌اند. | تأیید Customer در برابر کلیدهای جدید یا پذیرش V3؛ این موارد نباید از سمت Vendor فرض شوند. | تست‌های Contracts در CI و تغییرات Windows فقط در CI/host سازگار؛ عدم افزودن secret. | dotnet/Windows محلی در دسترس نیست؛ هیچ تغییر key/runtime انجام نشد. |
| ۶ — Usage/Commands | pipeline durable نیازمند هویت/کلید گزارش Customer و سیاست پذیرفته‌شدهٔ دوره/retention/session cap است؛ نبود report ≠ صفر مصرف. | قرارداد signed report، canonicalization، حدود اندازه، حفاظت PII، Sequence/Replay policy و MaxUsers در برابر MaxConcurrentSessions مستقل و قابل تست‌اند؛ Operational Commands ادغام‌شده بازسازی نمی‌شوند. | intake/اعتبارسنجی هرکدام که به V3 Customer enrollment/trust وابسته‌اند؛ هر enforcement سهمیه در Accounting Core نیز نیازمند قرارداد Customer مستقل است. | افزایش تست‌های Validator و جداسازی دو سقف بدون ادعای collector/pipeline تا زمانی که trust/schema آماده باشد. | یک assertion قراردادی اضافه شد که در report امضاشده `MaxConcurrentSessions=25` مستقل از `MaxUsers=20` باقی می‌ماند؛ pipeline/مدل ذخیره‌سازی ساخته نشد و وضعیت اجرایی گزارش مصرف هنوز پیاده‌سازی‌نشده است. |
| ۷ — Deployment/Recovery | Migration عملیاتی و Backup/Restore روی DB اصلی نیازمند تأیید مالک و محیط هدف؛ SQL Server و Windows محلی موجود نیستند. | بهبود guardهای package/schema، runbook، CI برای Build/EF/script و تست‌های fixture مستقل قابل انجام است؛ هشدار تاریخی batching باید حفظ شود. | هیچ؛ rollout Customer V3 شرط Deployment کد Vendor نیست. | .NET build/test/EF CI از PR همین شاخه؛ هیچ migration عملیاتی بدون اجازه اجرا نشود. | هیچ dotnet/SQL/Windows محلی اجرا نشد؛ CI جدید این دور اجرا نشده است. |
| ۸ — UX یکپارچه | Screenshot مرورگر زنده نیازمند Backend/DB احراز هویت‌شده و محیط آزمون است؛ fixture شاهد آن نیست. | Sidebar و route UX، keyboard، loading/error/empty، permission filter و revalidation در کلاینت مستقل قابل ساخت و تست‌اند. | فقط صفحات/حالت‌هایی که به صدور یا entitlement زنده V3 نیاز دارند. | نمایش گروه فقط با زیرمنوی واقعی مجاز، ناشناخته‌ها fail-closed، به‌روزرسانی scope و تست UI؛ همچنان authorization واقعی در Server الزامی است. | Sidebar fail-closed حفظ/تکمیل شد؛ Trade capability در tab فعال هر ۶۰ ثانیه یا بازگشت از tab کهنه revalidate می‌شود. مرورگر زنده اجرا نشد. |
| ۹ — Regression/Release | CI باید روی SHA جاری و محیط‌های لازم اجرا شود؛ سبز بودن به‌تنهایی مجوز انتشار نیست. | تست‌های موجود، CSV، typecheck/build، security audit و بررسی diff قابل اجرا هستند. | هیچ برای تست مستقل؛ تست end-to-end V3 واقعی به مرحله ۱ و Customer environment نیاز دارد. | suite کامل Client و build؛ .NET در GitHub CI پس از PR، بدون کم‌کردن assertion. | CSV security test helper از `Blob` به bytes تغییر یافت؛ ۱۲۴ فایل/۱۴۳۶ تست Client سبز، typecheck/build سبز. تست .NET و CI جدید هنوز اجرا نشده‌اند. |

### تغییرات و نتایج اجرایی پس از snapshot مرحله صفر

- تغییرات workspace روی شاخه مجاز شامل Sidebar و آزمون‌های Integration آن، refresh دوره‌ای Trade capability و regression helper CSV است؛ جزئیات کد را `git diff` نشان می‌دهد. هیچ تغییر License/Provisioning/Amendment backend، Migration یا gate در این دور انجام نشده است.
- آزمون هدفمند CSV: `securityAuditClient.test.ts` و `SecurityAuditPage.test.tsx` — **۴۴/۴۴ موفق**.
- آزمون‌های یکپارچه مرتبط با Sidebar/Trade/AppShell و CSV — **۱۲۹/۱۲۹ موفق در ۶ فایل**؛ `npm run typecheck` موفق.
- کل Client suite: **۱۴۳۶/۱۴۳۶ موفق در ۱۲۴ فایل**. warningهای jsdom `scrollTo` و React `act(...)` همچنان گزارش می‌شوند؛ خاموش/پنهان نشدند.
- `npm run build` موفق؛ هشدارهای فعلی: فونت Vazirmatn در build resolve نشد و برای runtime باقی ماند؛ CSS و chunk `KendoGridPilotPage` از ۵۰۰KB بیشترند. خروجی build tracked نبود/تغییرات تولیدی به diff افزوده نشدند.
- `npm run check:offline` موفق؛ ۱۰۴ منبع محلی موجود، ارجاع خارجی در static scan پیدا نشد.
- تست‌های C# تازه در `VendorCustomerSetupRulesTests` و `VendorOperationalMessageTests` اضافه شدند؛ به دلیل نبود .NET SDK هنوز اجرا نشده‌اند و نتیجه‌شان نامعلوم است.
- `git diff --check` موفق. .NET SDK موجود نیست؛ Build/Test .NET، SQL/EF، Windows CNG و Browser E2E تازه اجرا نشدند. CI تازه اجرا نشده و نتیجه CI تاریخی را به SHA فعلی نسبت نمی‌دهیم.
- PR این تغییرات ساخته نشده است. این نشست فقط اجازهٔ کار روی یک branch ثابت را دارد؛ یک head branch نمی‌تواند چند PR مستقل مرحله‌ای به main بسازد، و ساخت/تعویض branch دیگر برای دورزدن این قید مجاز نیست. تغییرات روی همین شاخه حفظ می‌شوند؛ قبل از PR مرحله‌ای باید توپولوژی/مجوز جداگانهٔ شاخه در نشست آینده فراهم شود. PR #931 بررسی یا تغییر داده نشده است.
