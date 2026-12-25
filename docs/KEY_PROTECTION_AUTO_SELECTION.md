# انتخاب خودکار روش حفاظت امنیتی کلیدها — TPM 2.0 و جایگزین‌ها

> **وضعیت:** پیاده‌سازی‌شده در PR انتخاب خودکار Key Protection. دامنه: Customer Host. این سند جایگزین سندهای `docs/LICENSING.md` و Runbookهای TPM نیست؛ فقط لایهٔ جدید را مستند می‌کند.

## ۱) هدف

نرم‌افزار Customer نباید برای نصب و اجرا الزام به داشتن TPM داشته باشد. در زمان نصب (فرمان یک‌بارِ کِریمونی کلید) و در هر راه‌اندازی سرویس، روش حفاظت کلید محلی به‌صورت خودکار تشخیص و انتخاب می‌شود:

1. **TPM 2.0** — فقط اگر واقعاً قابل استفاده باشد (نه صرفاً «دستگاه موجود است»).
2. **Windows DPAPI همراه Windows CNG** — وقتی TPM موجود نیست یا قابل استفاده نیست.
3. **ACL و حساب اختصاصی Windows Service** — آخرین پلهٔ نردبان برای داده‌ها و کلیدهای محلی.

Runtime Gate، اعتبارسنجی امضای لایسنس، Trust Storeها و رفتار fail-closed با این تغییر **دست‌نخورده** می‌مانند.

## ۲) معماری

```
Server/Infrastructure/Licensing/KeyProtection/
├── KeyProtectionContracts.cs            # enum/recordها، Options، IKeyProtectionProvider، Reason Codeها
├── KeyProtectionProviderSelector.cs     # انتخابگر مرکزی (خالص، قطعی، قابل‌آزمون)
├── KeyProtectionProviders.cs            # سه Provider رسمی + Prober ویندوز + کاتالوگ ProbeAllAsync
├── Tpm2CapabilityProbe.cs               # Probe واقعی TPM (TBS + چرخهٔ کامل کلید CNG) + طبقه‌بندی خطا
├── LocalKeyProtector.cs                 # DPAPI (CurrentUser + entropy وابسته به Installation) و فایل اتمیک
├── DpapiProtectedRollbackAnchor.cs      # جایگزین خودکار Anchor بازپس‌گیری بدون TPM
├── AutoSelectingInstallationKeyMetadataProvider.cs  # انتخاب Provider کلید Installation Identity
└── KeyProtectionServiceCollectionExtensions.cs      # ثبت DI + سرویس گزارش Diagnostics
```

- یک Abstraction واحد: `IKeyProtectionProvider` با سه پیاده‌سازی رسمی `TpmKeyProtectionProvider`، `DpapiKeyProtectionProvider` و `WindowsCngKeyProtectionProvider`.
- کلیدهای عملیاتی همچنان توسط Provisioner موجود (`WindowsCngLicenseInstallationKeyProvisioner`) ساخته/خوانده می‌شوند؛ چیز موازی‌ای بازنویسی نشده است.
- انتخاب مرکزی، قابل‌آزمون و قابل‌گزارش است: `KeyProtectionProviderSelector.Select(...)` با ورودی گزارش‌های Probe، خروجی `KeyProtectionSelection` (روش، Provider، ReasonCode، چهار گزارش).

## ۳) تشخیص واقعی TPM

`WindowsTpm2CapabilityProbe` در دو مرحله اعتبارسنجی می‌کند:

1. **حضور/غیبت مرجع:** کلید سرویس درایور TPM در Registry (`HKLM\SYSTEM\CurrentControlSet\Services\TPM`). نبود آن یعنی `Absent` — پس هیچ‌گاه خطای دسترسی «نبود TPM» گزارش نمی‌شود.
2. **قابلیت واقعی:** خواندن Manufacturer/Firmware از طریق TBS (Microsoft.TSS) و سپس **چرخهٔ کامل کلید**: ساخت کلید ECDSA P-256 غیرقابل‌خروجی در «Microsoft Platform Crypto Provider»، امضای nonce تازه، تأیید امضا با کلید عمومی و حذف کلید Probe. فقط در این صورت `Operational` گزارش می‌شود.

نام کلید Probe از Installation Identity مشتق می‌شود (`Faranou.KeyProtection.Probe.<sha256>`); **هیچ کلید ثابت مشترک بین مشتریان وجود ندارد** و کلید Probe پس از استفاده حذف می‌شود.

وضعیت‌های تفکیک‌شده (`TpmAvailabilityState`): `Operational`، `Absent`، `Disabled`، `NotReady`، `AccessDenied`، `Unsupported`، `OperationalFailure`. نگاشت خطا (`Tpm2FailureClassification.ClassifyFailure`):

| خطا | وضعیت |
|---|---|
| نبود سرویس درایور TPM در Registry، یا گزارش `TbsTpmNotFound` از TBS | `Absent` |
| `ERROR_ACCESS_DENIED` / `0x80070005` / `UnauthorizedAccessException` | `AccessDenied` (هرگز `Absent` نیست) |
| `TBS_E_SERVICE_NOT_RUNNING` (0x80284001) | `Disabled` |
| `NTE_BAD_KEYSET` و خانواده (0x80090016/0x80090019/0x8009001F) | `Unsupported` (بدون Key Storage معتبر TPM 2.0) |
| `PlatformNotSupportedException` | `Unsupported` |
| `TBS_E_INTERNAL_ERROR` و هر خطای نگاشت‌نشده (از جمله «device not ready») | `OperationalFailure` |

خود Probe هرگز Exception نمی‌اندازد: خواندن TBS و Probe کامل در `try/catch` قرار دارند و هر نقص پیاده‌سازی به‌صورت `OperationalFailure` قابل‌گزارش ظاهر می‌شود، نه خطای Startup.

**محافظ vTPM:** Manufacturer‌های شناخته‌شدهٔ مجازی (`IBM`/libtpms/swtpm و…) با `IsVirtual=true` گزارش می‌شوند و مگر با فلگ فقط-تستی `Licensing:KeyProtection:AllowVirtualTpm=true` هرگز به‌عنوان روش Production انتخاب نمی‌شوند. vTPM در CI صرفاً ابزار تست است.

## ۴) نردبان انتخاب و Reason Codeها

| پله | شرط | روش | ReasonCode |
|---|---|---|---|
| ۱ | Probe TPM عملیاتی و (غیرواقعی یا AllowVirtualTpm) | `Tpm2Cng` | `key_protection_tpm_operational` |
| ۲ | DPAPI و CNG قابل استفاده | `DpapiCng` | همان ReasonCode رد TPM (`key_protection_tpm_absent/disabled/not_ready/access_denied/unsupported/operational_failure/virtual_rejected`) |
| ۳ | حساب سرویس اختصاصی و دایرکتوری Key Storage سالم | `AclServiceAccount` | `key_protection_acl_service_account_selected` |
| — | هیچ پله‌ای پاس نشد | fail-closed | `key_protection_acl_invalid` / `key_protection_cng_unavailable` / `key_protection_dpapi_unavailable` |

انتخاب قطعی است: ورودی یکسان → خروجی یکسان (تست «Restart سرویس» این را تثبیت می‌کند).

پله‌های ۲ و ۳ کلید **نرم‌افزاری** می‌سازند؛ نردبان فقط روش را انتخاب و ReasonCode را گزارش می‌کند. از D-168 تصمیم خودکار نردبان خودِ مدرک ثبت‌شدهٔ انتخاب نرم‌افزاری است و نصب عادی بدون TPM نیازی به تیک رضایت یا فرمان جداگانه ندارد؛ فقط پیکربندی دستی (غیرخودکار) Provider نرم‌افزاری همچنان به رضایت صریح نیاز دارد (بند ۵).

## ۵) حفاظت در حالت بدون TPM

- کلید Installation Identity در «Microsoft Software Key Storage Provider» با `ExportPolicy=None`، `MachineKey` ساخته/خوانده می‌شود (همان قرارداد کلید موجود).
- حالت Anchor و جدران داده با DPAPI (`ProtectedData.CurrentUser`) و entropy وابسته به Installation Identity حفاظت می‌شوند؛ یعنی Blob فقط در همان حساب سرویس و همان Installation باز می‌شود.
- **انتخاب خودکار خودِ رضایتِ ثبت‌شده است (اصلاح D-166 با D-168):** وقتی TPM قابل استفاده نیست، نردبان بدون هیچ تیک یا پرچمی Software KSP را انتخاب می‌کند و کلید می‌سازد؛ ReasonCode (مثل `key_protection_tpm_absent`)، گزارش Probeها در Log تشخیصی، خروجی کِریمونی و ردیف Audit Enrollment (با KeyId، سطح Assurance و KeyVersion) مدرک این تصمیم هستند. محل ثبت زمان پذیرش ریسک نرم‌افزاری، ستون `SoftwareProviderRiskAcceptedAtUtc` روی **ردیف `InstallationIdentity`** است (نه رویداد Audit؛ Audit فقط شناسهٔ کلید/Assurance/نسخه را دارد) و گزارش کامل Probeها در Log تشخیصی سرور می‌ماند. هیچ چیز بی‌صدا و بدون ردپا انجام نمی‌شود: هر انتخاب در Log و Audit ثبت می‌شود و نصب موجود هرگز Provider عوض نمی‌کند. پرچم `--confirm-software-provider-risk` فقط برای مسیر قدیمی «Provider پیکربندی‌شدهٔ دستی» (`Enabled=false` یا `AutoSelectProvider=false` به‌همراه Provider=Software) باقی است؛ در آن مسیر بدون پرچم با کد `software_provider_explicit_consent_required` متوقف می‌شود.
- کلید خصوصی Vendor هرگز در Customer قرار نمی‌گیرد و اعتبارسنجی امضای لایسنس در هر دو مسیر (TPM و جایگزین) **اجباری و بدون تغییر** است (`RevocationAwareLicenseEnvelopeValidator`).

## ۶) مهاجرت و Recovery

- **ردیف Enrollment مرجع است:** `AutoSelectingInstallationKeyMetadataProvider` و `WindowsCngLicenseInstallationIdentityProofVerifier` (`DeriveEffectiveOptions`) Provider را از ردیف `Current` می‌خوانند؛ هیچ سوییچ خاموشی بین TPM و Software رخ نمی‌دهد.
- **کلید قبلی حذف نمی‌شود:** خرابی/تعویض TPM فقط خطای `key_protection_enrolled_key_unavailable` می‌دهد؛ ردیف‌های `InstallationIdentity` و `InstalledLicense` دست‌نخورده می‌مانند (تست قراردادی «بدون بازنشانی مخرب»).
- **Recovery فقط با کِریمونی صریح:** کِریمونی `--license-installation-key` با KeyVersion بالاتر (قاعدهٔ موجود version-increasing) و اعتبارسنجی Proof و OS Marker انجام می‌شود؛ هیچ مسیر خودکاری کلید را جایگزین نمی‌کند.
- **Anchor بازپس‌گیری بدون TPM:** `DpapiProtectedRollbackAnchor` همان ریاضیات زنجیرهٔ NV-Extend را (SHA-256(current‖extension)) بازتولید و با DPAPI نگه می‌دارد؛ مقایسهٔ Rollback همچنان در `TpmAnchoredOfflineRevocationStateStore` انجام می‌شود. فایل مفقود + ردیف اولیه = حالت نصب تازه؛ فایل دستکاری‌شده/مفقود با ردیف فعال = **fail-closed بدون پاک‌سازی خودکار**. ثبت وابسته به پیکربندی صریح TPM NV قبلی است؛ در نبود آن، این Anchor خودکار انتخاب می‌شود (`AllowAutomaticRevocationAnchorFallback`).

## ۷) Runtime Gate

- Gate الزامی می‌ماند؛ تغییر نیک کرده است.
- نبود TPM به‌تنهایی دیگر باعث رد لایسنس معتبر نمی‌شود: مسیر اعتبارسنجی بازپس‌گیری با Anchor خودکار DPAPI همچنان «Available» می‌ماند و فقط خطاهای واقعی fail-closed می‌شوند.
- پیام‌های مستقل: `key_protection_tpm_*`، `key_protection_dpapi_unavailable`، `key_protection_cng_unavailable`، `key_protection_acl_invalid`، `key_protection_enrolled_key_unavailable`، `key_protection_identity_row_unavailable` و کدهای قبلی لایسنس.

## ۸) Diagnostics

`KeyProtectionDiagnosticsHostedService` در هر راه‌اندازی (غیرمسدودکننده) گزارش بدون Secret ثبت می‌کند: روش انتخاب‌شده، وضعیت/Manufacturer/نسخهٔ Firmware TPM، علت جایگزینی، وضعیت DPAPI و CNG، وضعیت حساب سرویس و نتیجهٔ اعتبارسنجی کلید و لایسنس. هیچ کلید، رمز یا Secret وارد Log نمی‌شود (فقط نوع استثنا و HResult).

## ۹) پیکربندی

```json
"Licensing": {
  "KeyProtection": {
    "Enabled": true,
    "AutoSelectProvider": true,
    "AllowVirtualTpm": false,
    "AllowAutomaticRevocationAnchorFallback": true
  }
}
```

مقدار `Enabled=false` رفتار قبلی (Provider صریح + Anchor نامتاح fail-closed) را کامل بازمی‌گرداند.

## ۱۰) تست‌ها و CI

- `tests/Template.Tests/Licensing/KeyProtection/` — ۶۱ تست برای سناریوهای الزامی (TPM سالم/غیرفعال/غیرقابل‌دسترسی/فاقد قابلیت/غایب، DPAPI/CNG/ACL ناموفق، حساب سرویس، Restart، Upgrade، تعویض TPM، مهاجرت دوطرفه، لایسنس/کلید دستکاری‌شده یا مفقود، vTPM).
- تست‌های واقعی Windows (DPAPI/CNG/TBS واقعی) در کلاس `KeyProtectionWindowsRuntimeTests`؛ روی Linux صریحاً Skip می‌شوند و در Job اختصاصی `.github/workflows/customer-key-protection-windows.yml` روی `windows-latest` واقعاً اجرا و الزامی هستند (هیچ تست امنیتی برای سبز شدن CI Skip نشده است).

## ۱۱) محدودیت‌های امنیتی باقی‌مانده

- حالت `DpapiCng`/`AclServiceAccount` هم‌تراز سخت‌افزار TPM نیست؛ Assurance به‌صورت `SoftwareProtected` ثبت و Audit می‌شود.
- محافظت DPAPICurrentUser به حساب سرویس اختصاصی وابسته است؛ تغییر حساب سرویس یا بازیابی Profile آن نیازمند کِریمونی Recovery صریح است.
- Anchor DPAPI همان تضمین «خارج از دامنهٔ Backup دیتابیس» را که TPM NV می‌دهد ندارد؛ مقاومت Rollback به یکپارچگی فایل + مقایسهٔ ردیف دیتابیس تکیه دارد و هر ناسازگاری fail-closed می‌شود.
- تست نهایی روی سخت‌افزار واقعی بدون TPM (نصب + راه‌اندازی + لایسنس معتبر) باید طبق معیار پذیرش روی میزبان Windows واقعی اجرا شود.
