# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-automatic-signing-infrastructure

- **Issue:** UNNUMBERED
- **Agent/مسئول:** Claude Code (Lead)
- **تاریخ:** 2026-12-11
- **وضعیت:** انجام‌شده روی Linux؛ مسیر Windows (MSI/UAC/Credential Manager) راستی‌آزمایی نشده

## هدف و معیارهای پذیرش
- [x] اثبات علت `license_issuance_unavailable` با کد و تست
- [x] Token و سه کلید مستقل به‌صورت خودکار و Idempotent (SoftHSM2 واقعی)
- [x] امضای واقعی PKCS#11 و راستی‌آزمایی سمت Customer با کلید عمومی؛ تشخیص دستکاری
- [x] شکست امضا Approval را تغییر نمی‌دهد و پس از آماده‌شدن امضا همان Approval موفق می‌شود (SQL Server)
- [x] SoftHSM در Production رد می‌شود؛ PIN/کلید خصوصی در Git/Log/پاسخ API نیست
- [x] پیام فارسی اختصاصی UI و پنل `signing_infrastructure`
- [ ] نصب MSI، UAC و Windows Credential Manager روی Windows واقعی — اجرا نشد

## خلاصه تغییرات
- زیرساخت `Vendor/Vendor.Host/Signing/Development/` (Bootstrap، Supervisor، SecretStore، Installer، Status، CLI) و `Pkcs11SigningEnvironmentPolicy` (محافظ Production).
- بازیابی ماژول PKCS#11 (`IPkcs11SigningModuleRecovery`) و گسترش readiness endpoint؛ UI: پیام‌های `VendorApprovals.tsx` و پنل `VendorSecurityOperations.tsx`.
- بدون Migration/Schema؛ منطق Approval و تک‌اپراتوری دست‌نخورده.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Signing/Development/*`، `Signing/Pkcs11SigningEnvironmentPolicy.cs`، `Signing/Pkcs11SigningProvider.cs`، `Program.cs`، `Authorization/VendorSystemReadinessEndpoints.cs`، `Properties/launchSettings.json`
- `Vendor/Vendor.Web/src/VendorApprovals.tsx` (+ تست)، `VendorSecurityOperations.tsx`، `Vendor.Host/wwwroot/assets` (خروجی Build)
- `tests/Vendor.Host.Tests/DevelopmentSigningInfrastructureTests.cs`، `DevelopmentSigningIssuanceSqlServerTests.cs`

## تصمیم‌های فنی
- D-144 در `docs/DECISIONS.md`.

## بررسی و آزمون (نتایج واقعی، Linux)
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `DevelopmentSigningInfrastructureTests` (20) + `Pkcs11SigningModuleSoftHsmTests` + `Pkcs11SigningProviderTests` با SoftHSM2 واقعی | 34 اجرا، 34 موفق، 0 ناموفق | `FARANO_REQUIRE_PKCS11=1` |
| `DevelopmentSigningIssuanceSqlServerTests` + `VendorLicenseIssuanceAtomicityTests` (SQL Server 2022 واقعی) | 5 اجرا، 5 موفق | |
| کل `Vendor.Host.Tests` روی SQL Server | 1270 اجرا؛ در اجرای اول 2 ناموفق به‌علت نام Catalog دیتابیس در اجراکنندهٔ محلی (`VENDORDB_CATALOG`)؛ همان کلاس با تنظیم درست: 6/6 موفق | |
| Vitest کل Vendor.Web، `typecheck`، `build` | موفق (Vitest کامل و تست جدید Approvals: 10/10) | تست کامپوننت پنل `signing_infrastructure` ننوشته شد (فقط typecheck) |
| نصب MSI / UAC / Credential Manager / Windows | **اجرا نشد** | نیازمند Windows |
| CI | پس از ایجاد PR بررسی می‌شود | |

## امنیت، داده و سازگاری
- کلید خصوصی `sensitive` و `non-extractable` (تست خواندن CKA_VALUE)؛ PIN فقط در Credential Manager/فایل 0600؛ SoftHSM در Production رد می‌شود. بدون Bypass و بدون گشودن Gateها.

## ریسک‌ها و کارهای باقی‌مانده
- راستی‌آزمایی دستی روی Windows (MSI، UAC، `SOFTHSM2_CONF` درون‌فرایندی با CRT استاتیک — در صورت ناسازگاری کد `env_not_applied` می‌دهد).
- پیکربندی HSM/KMS واقعی Production (جدا از این کار).

## شناسه‌های Git
- Branch: `feat/vendor-automatic-signing-infrastructure`
- Commit / Pull Request: پس از ایجاد ثبت می‌شود


## افزودهٔ بازبینی PR #965 (2026-12-12)
- رفع ۸ مورد Major (PIN ردشده، ادغام Trust با KeyId، `CreateDirectory` در Windows، `token_lost`، ترتیب commit چرخش، Trust بازیابی، لغو فرایند، مهلت دانلود MSI) و حذف کامل فرایند فرعی `softhsm2-util` (ساخت Token با `C_InitToken`/`C_InitPIN`).
- همهٔ موارد با تست regression در `DevelopmentSigningInfrastructureTests` پوشش داده شد. مسیر Windows همچنان **Not Verified**؛ تست مستقیم Windows اجرا نشد.

## بازبینی ۳ (2026-12-12) — رفع ایرادات PR #965
- **تغییرات:** `DevelopmentSigningBootstrap`، `DevelopmentSigningOptions`، `DevelopmentSigningSecretStore`، `DevelopmentSigningStatus`، `SoftHsmInstallation`، `Vendor.Host/Program.cs`، تست‌ها، `Vendor/README.md`، `docs/DECISIONS.md` (D-144)، `docs/WORK_LOG.md`.
- **تست اجراشده:** `DevelopmentSigningInfrastructureTests` با SoftHSM2 واقعی: ۴۳ کل، ۴۲ موفق، ۰ ناموفق، ۱ رد‌شده (تست ACL ویندوز).
- **اجرا نشد:** تست ACL ویندوز، مسیر MSI/UAC و Credential Manager (فقط Windows).
- **ریسک باقی‌مانده:** حافظهٔ PIN ردشده process-local است؛ اصلاح PIN ذخیره‌شده Restart می‌خواهد.
