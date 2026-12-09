# طرح فعال‌سازی بدون اپراتور (Anonymous First Activation) در Customer Host — Runtime Gate روشن

- **نوع سند:** تحلیل و طراحی معماری (فقط‌خواندنی؛ هیچ کد، Schema یا Migration تغییر نکرده است).
- **تاریخ:** 2026-12-09 — **شاخهٔ بررسی‌شده:** `claude/vendor-individual-scope-builder` (HEAD `8ebefb97`)؛ ADR D-141 از `origin/claude/adr-accounting-scope` خوانده شد.
- **وضعیت پیشنهاد:** `Proposed` / `NeedsApproval` (پیاده‌سازی: `NotImplemented`).
- **راهنمای برچسب‌ها:** **[V]** = از کد/سند در همین شاخه راستی‌آزمایی شد (با ارجاع فایل/خط). **[I]** = استنتاج طراحی؛ اجرا یا آزمون نشده.
- هیچ Build/Test در این تحلیل اجرا نشد (درخواست صریح Lead: checkout مشترک است).

---

## 0) خلاصهٔ یافته‌ها پیش از طراحی (تناقض‌ها و موانع واقعی)

مشکل گزارش‌شده درست است، اما **عمیق‌تر از «یک مسیر Allow-list»** است. زنجیرهٔ فعلی با Gate روشن، حتی با حساب اپراتور هم کامل نمی‌شود:

| # | یافته | شاهد | برچسب |
|---|---|---|---|
| F1 | در حالت `Unlicensed`/`Invalid` همهٔ مسیرها به‌جز `/api/v1/licensing`، `/api/v1/provisioning`، `/licensing/operational-commands`، `/DatabaseSetup`، `/error` و logout با JSON `503 license_required`/`license_invalid` رد می‌شوند؛ `/Account/Login` و `/licensing/activation` در فهرست نیستند. | `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs` آرایهٔ `AlwaysAllowedPathPrefixes` و شاخهٔ `default` در `InvokeAsync` | [V] |
| F2 | برای `/licensing/activation` هیچ `MapFallbackToFile` وجود ندارد (فقط `/app/*`، `/enroll`، `/provisioning/import`، `/licensing/operational-commands`). React مسیر را در `Root.tsx` می‌شناسد ولی سرور آن را سرو نمی‌کند. | `Server/Program.cs` حدود خط 563–583؛ `ClientApp/src/Root.tsx` خط 47 | [V] |
| F3 | `AccountKind=Infrastructure` **فقط** برای حساب Master صادر می‌شود و این Principal هیچ `ClaimTypes.NameIdentifier` ندارد. `ImportCustomerLicenseAsync` و `EnrollCustomerInstallationIdentityAsync` بدون `NameIdentifier` پاسخ `401` می‌دهند؛ `CustomerInstallationIdentityEnrollmentService.EnrollAsync` هم `Guid.Empty` را رد می‌کند. نتیجه: **import و enroll امروز برای هیچ حسابی قابل اجرا نیستند** (حتی با Gate خاموش). برخلاف آن، `ProcessLicenseAmendmentAsync` actor را اختیاری گرفته است. | `Server/Pages/Account/Login.cshtml.cs` خط 419–444 (تنها محل صدور claim در `Server/`)؛ `Server/Api/ApiEndpoints.cs` handlerهای import (حدود 906–950) و enroll (حدود 751–797)؛ `CustomerInstallationIdentityEnrollmentService.cs` شرط `actorUserId == Guid.Empty` | [V] — انحراف پیاده‌سازی نسبت به Runbook بخش ۶ |
| F4 | هیچ مسیر Customer (API یا CLI) `OfflineRevocationConsumer.ApplyAsync` را صدا نمی‌زند؛ پس روی نصب تازه Snapshot ابطال وجود ندارد و `RevocationAwareLicenseEnvelopeValidator` همیشه `offline_revocation_unavailable` می‌دهد. | جست‌وجوی `OfflineRevocationConsumer` در `Server/` فقط ثبت DI در `Program.cs` خط 245–263 را نشان داد؛ `Licensing.Contracts/RevocationAwareLicenseEnvelopeValidator.cs` | [V] |
| F5 | بدون پیکربندی `Licensing:OfflineRevocation:Tpm`، `UnavailableOfflineRevocationRollbackAnchor` ثبت می‌شود که در `ReadDigestAsync` استثنا پرتاب می‌کند؛ `CustomerLicenseImportService` فراخوانی Validator را در try/catch ندارد ⇒ احتمالاً `500` به‌جای `503`. Runtime evaluator همین استثنا را می‌گیرد و fail-closed می‌کند. | `Program.cs` خط 228–241؛ `OfflineRevocationTrustProviders.cs` خط 75–78؛ `CustomerLicenseImportService.cs` خط 79؛ `CustomerLicenseRuntimeEvaluator.cs` حدود خط 121–132 | [V] برای کد؛ کد وضعیت 500 [I] |
| F6 | هویت نصب و Proof فقط Windows CNG است (`!OperatingSystem.IsWindows()` ⇒ `Unavailable`). Cloud روی Linux امروز نمی‌تواند هیچ لایسنسی import کند. | `WindowsCngLicenseInstallationIdentityProofVerifier.cs` خط 44؛ `Program.cs` خط 267 | [V] |
| F7 | Payload لایسنس فقط به رشتهٔ `InstallationId` (Guid صادرشده در Vendor) bind است، نه به اثرانگشت کلید نصب. کلید محلی فقط «وجود و ثبات هویت همین میزبان» را ثابت می‌کند. | `Licensing.Contracts/LicensePayload.cs` (بدون فیلد کلید)؛ `LicenseEvaluator.cs` خط 21–23؛ `Vendor/Vendor.Host/Signing/VendorLicensePayloadBuilder.cs` خط 77 | [V] |
| F8 | Payload لایسنس نام شرکت، Tenant یا مدیر اولیه ندارد؛ ساخت Company و مدیر اولیه فقط از بستهٔ امضاشدهٔ Provisioning (`CompanyName`, `InitialAdminUserName`, `CustomerReference`, v5: `CompanyReference`) و با Endpoint اپراتور ممکن است؛ توکن ثبت‌نام مدیر فقط پس از Commit به اپراتور برمی‌گردد. | `Licensing.Contracts/CustomerProvisioningPackage.cs`؛ `CustomerProvisioningApplyService.cs` خط 127–330 و 660 به بعد؛ `ApiEndpoints.cs` خط 95 | [V] |
| F9 | Provisioning شرکت‌محور v2/v5 در Vendor پشت Gate پیش‌فرض خاموش است (`provisioning_company_reference_mapping_required`). | `Vendor/Vendor.Host/Authorization/VendorProvisioningLicenseResolver.cs` خط 186–190 | [V] |
| F10 | Provisioning مجاز به ساخت Tenant نیست (D-089 §1)؛ در Dedicated بدون Tenant، `Company.TenantId = null` و طبق D-140 بازرگانی برای آن Context نمی‌دهد. | `CustomerProvisioningApplyService.cs` خط 199–213؛ D-089؛ D-140 بند ۴ | [V] |
| F11 | `GET /api/v1/licensing/status` ناشناس است و در حالت فعال `LicenseId`، `Sequence`، `CompanyReference`ها و ماژول‌ها را به هر کاربر ناشناس برمی‌گرداند (افشای اطلاعات). | `ApiEndpoints.cs` خط 116–118 و 802–850 | [V] |
| F12 | Rate limit فقط پارتیشن per-IP دارد (`ApiSensitive` = 30/دقیقه) و محدودیت اندازهٔ بدنه در هیچ Endpointی تنظیم نشده (پیش‌فرض Kestrel). `AllowedHosts` پیش‌فرض `*` است. | `Server/Infrastructure/Security/RateLimitingPolicies.cs`؛ جست‌وجوی `RequestSizeLimit`/`MaxRequestBodySize` بی‌نتیجه؛ `Server/appsettings.json` خط 11 | [V]؛ مقدار پیش‌فرض ۳۰MB Kestrel [I] |
| F13 | `Unlicensed` فقط وقتی است که ردیف `Current` در `InstalledLicenses` نباشد یا `InstallationId` پیکربندی نشده باشد؛ هر خطای دیگر (Snapshot منقضی، امضا، ابطال) `Invalid` است. | `LicenseRuntimeStateService.cs` خط 64–68 | [V] |
| F14 | Snapshot ابطال `ExpiresAtUtc` دارد و در هر درخواست بدون Cache بررسی می‌شود؛ پس از انقضا نصب `Invalid` می‌شود. این با «عدم درخواست مجدد فعال‌سازی در هر شروع» (D-058) تعارض عملیاتی دارد: باید Snapshot دوره‌ای تازه شود. | `OfflineRevocationConsumer.CheckAsync`؛ `LicenseRuntimeStateService` توضیح «no cache» | [V] برای کد؛ اثر عملیاتی [I] |

**نتیجهٔ مهم:** هر طرحی که فقط Allow-list را باز کند، روی نصب واقعی باز هم شکست می‌خورد (F3، F4، F5). طرح زیر این پیش‌نیازها را صریحاً به «زمان نصب» (Installer؛ نه مشتری) و «زمان فعال‌سازی» تقسیم می‌کند.

---

## 1) مدل تهدید: Import ناشناس فقط در حالت بدون لایسنس

### 1.1 دارایی‌ها و مرز اعتماد
- دارایی: (الف) حق تعیین اولین مدیر نصب (بالاترین امتیاز)، (ب) وضعیت لایسنس پایدار، (ج) جدول Audit، (د) دسترس‌پذیری میزبان.
- **فایل لایسنس عملاً اعتبارنامهٔ Bootstrap می‌شود**: هر کس فایل معتبر این Installation را داشته باشد و زودتر به میزبان برسد، مدیر اولیه را تعیین می‌کند. پس کنترل «حضور محلی» لازم است. [I]
- محدودهٔ زمانی سطح حمله: فقط «نصب بکر» (Phase `Unlicensed`) و «Bootstrap ناتمام» (Phase `BootstrapPending`)؛ پس از تعیین اولین رمز مدیر بسته می‌شود.

### 1.2 جدول تهدیدها

| تهدید | کنترل موجود (شاهد) | کنترل جدید لازم |
|---|---|---|
| **T-A1 Replay** فایل قبلاً واردشده یا قدیمی | Import یکسان ⇒ `AlreadyInstalled` بدون اثر جانبی؛ Sequence کوچک‌تر/برابر ⇒ `license_sequence_replay_or_downgrade` (`CustomerLicenseImportService.cs` خط 167–191) [V]. Provisioning: `RequestId`/`Nonce` یکتا و پخش مجدد ACK ذخیره‌شده بدون صدور توکن جدید (`CustomerProvisioningApplyService.cs` خط 145–197) [V]. | Endpoint ناشناس فقط در Phase `Unlicensed`/`BootstrapPending`؛ در Phase `Completed` ⇒ `409 activation_closed` حتی برای فایل معتبر. |
| **T-A2 Downgrade** | Sequence یکنوا روی همهٔ ردیف‌های همان Installation (همان خطوط) [V]. | ناشناس هرگز Amendment/Replace انجام ندهد: اگر هر ردیف `InstalledLicenses` برای Installation وجود دارد و Phase ≠ `BootstrapPending` با همان `LicenseId`/`Sequence` ⇒ رد. Amendment فقط `POST /licensing/amendments/process` (Infrastructure). |
| **T-A3 لایسنس Installation دیگر** | `LicenseEvaluator` برابری `payload.InstallationId` با `Provisioning:InstallationId` (Ordinal) [V]؛ Provisioning هم `InstallationId`/`CustomerReference` را با تنظیمات می‌سنجد (`CustomerProvisioningPackageVerifier.cs` خط 27–61) [V]. | اتصال متقاطع داخل Bundle: `provisioning.payload.LicenseId == license.LicenseId` و `InstallationId` یکسان؛ در غیر این صورت `activation_binding_mismatch`. **ریسک باقی‌مانده (F7):** کپی همان فایل + همان پیکربندی روی میزبان دوم کار می‌کند؛ رفع واقعی فقط با Binding به اثرانگشت کلید (چرخهٔ request/response D-060) — تصمیم مالک OD-F. |
| **T-A4 حدس/Brute force** | امضای ECDSA P-256 روی بایت‌های Payload و `kid` مورد اعتماد (`LicenseEnvelopeValidator.cs` خط 31–54؛ امضا پیش از Parse payload) [V] ⇒ جعل عملاً ناممکن. | لازم نیست کنترل رمزنگاری جدید؛ تمرکز روی DoS (ردیف بعد). |
| **T-A5 DoS / سیل Audit** | Rate limit per-IP 30/دقیقه [V]؛ هر رد یک ردیف `SecurityAuditEvents` می‌نویسد (`RejectAsync`) [V] ⇒ تقویت نوشتن. | (۱) سیاست جدید `license-activation`: per-IP 5/دقیقه **و** پارتیشن سراسری 20/دقیقه؛ (۲) `RequestSizeLimit` = 1 MiB روی Endpoint؛ (۳) محدودیت Loopback (T-A7) سطح حملهٔ راه‌دور را حذف می‌کند؛ (۴) Audit ردهای ناشناس با `IpAddress` و Phase؛ Log بدون محتوای فایل. |
| **T-A6 CSRF** | Antiforgery در handlerهای import (`IsRequestValidAsync`) [V]؛ هدر سفارشی + JSON ⇒ Preflight. | حفظ Antiforgery روی Endpoint ناشناس (با `/api/v1/provisioning/enrollment/antiforgery` موجود که ناشناس و Allow-list است) [V]. |
| **T-A7 مهاجم شبکهٔ محلی که زودتر فعال می‌کند (Pre-emption)** | هیچ [V]. | **Loopback-only به‌طور پیش‌فرض** برای Endpointهای ناشناس: `Connection.RemoteIpAddress` پس از `UseForwardedHeaders` باید Loopback باشد، هیچ هدر `X-Forwarded-*` پردازش‌نشده باقی نمانده باشد، و `Host` یکی از `localhost`/`127.0.0.1`/`[::1]` باشد (ضد DNS Rebinding). از راه دور ⇒ `403 activation_local_only` و صفحه راهنمای «روی خود سرور باز کنید». حالت راه‌دور فقط با Bootstrap Token (گزینهٔ B، PR جدا، OD-A). |
| **T-A8 فایل مخرب (اندازه/Parse)** | سقف 300,000 کاراکتر Envelope و Parse امن `System.Text.Json` با `JsonException` (`CustomerLicenseImportService.cs` خط 26 و 63–77)؛ `LicenseInputLimits` (Payload 32,768، شمار شرکت 128) [V]. | سقف Bundle 1 MiB قبل از Bind؛ حداکثر `provisioningPackages.Count ≤ 128`؛ `MaxDepth` پیش‌فرض؛ رد فیلد ناشناخته در Bundle (`JsonUnmappedMemberHandling.Disallow`) [I]. |
| **T-A9 Race دو Import هم‌زمان** | `sp_getapplock` تراکنشی برای import و enrollment و provisioning؛ Serializable [V]. دو `LicenseId` متفاوت ⇒ دومی `license_id_change_requires_reactivation` [V]. | قفل بیرونی `faranou:licensing:activation:{installationId}` (Session-owner) دور کل جریان و **ارزیابی Phase داخل همان قفل** (حذف TOCTOU)؛ ترتیب ثابت قفل‌ها: activation ← revocation store ← import ← provisioning ⇒ بدون Deadlock [I]. فقط اولین درخواست توکن ثبت‌نام می‌گیرد (Replay provisioning توکن برنمی‌گرداند [V]). |
| **T-A10 فعال‌سازی وقتی لایسنس Current هست** | Import موجود Replace می‌کند (`LicenseReplaced`) [V] — برای ناشناس نامطلوب. | Predicate صریح Phase (بخش 3.2)؛ ناشناس هرگز Replace نمی‌کند. |
| **T-A11 وضعیت ابطال** | `license_revoked` و `offline_revocation_unavailable` fail-closed [V]؛ ضد Rollback با TPM NV Extend (D-057) [V]. | Snapshot داخل Bundle قبل از import اعمال شود (اولین مسیر Ingest؛ F4). شرط اضافی: `snapshot.IssuedAtUtc ≥ license.IssuedAtUtc − 5 دقیقه` تا Bundle با Snapshot قدیمی‌تر از لایسنس ترکیب نشود. ریسک مستند: نصب آفلاین از ابطال بعدی بی‌خبر است (D-054)؛ پنجره با `ExpiresAtUtc` Snapshot محدود است. |
| **T-A12 وابستگی Enrollment هویت/TPM** | Ceremony کلید هرگز در Startup اجرا نمی‌شود و کلید جایگزین خودکار نمی‌سازد (`Program.cs` خط 35–41) [V]؛ Software provider رضایت صریح می‌خواهد (`software_provider_explicit_consent_required`) [V]؛ تغییر OS ⇒ `ReactivationRequired` [V]. | Ceremony و TPM NV Index در **Installer** (نه مشتری). در زمان فعال‌سازی، اگر هویت `Current` نیست، Enrollment خودکار با actor سیستمی (`Guid?` = null، برچسب Audit `system:activation`)؛ برای Software provider چک‌باکس رضایت صریح در صفحه (OD-G). `ReactivationRequired` هرگز مسیر ناشناس نیست (D-099). |
| **T-A13 قفل‌شدن نصب در حالت «لایسنس دارد، مدیر ندارد»** | — | Phase `BootstrapPending` (بخش 3.2) سطح ناشناسِ محدود را تا مصرف اولین توکن باز نگه می‌دارد و Reissue توکن محلی را مجاز می‌کند؛ همهٔ گام‌ها Idempotent‌اند. |
| **T-A14 افشای اطلاعات لایسنس به ناشناس** | — (F11) | Endpoint جدید وضعیت فعال‌سازی بدون جزئیات لایسنس؛ بلوک `license` در `/licensing/status` فقط برای Infrastructure (OD-E). |

---

## 2) گزینه‌های طراحی

### گزینهٔ D — عدم تغییر معماری فعلی (Gate خاموش هنگام فعال‌سازی، طبق Runbook)
- (+) بدون کد. (−) با الزام محصول (Gate fail-closed، بدون اپراتور) تعارض دارد؛ و حتی با Gate خاموش هم import/enroll به‌دلیل F3 و F4 کامل نمی‌شود [V]. **رد.**

### گزینهٔ A — Endpoint ناشناس محدود به Phase بکر/Bootstrap + Loopback + Bundle امضاشده‌اجزا + Rate limit + یک‌بارمصرف
- مشتری روی خود سرور یک فایل `.farano-activation.json` (Bundle) را بارگذاری می‌کند؛ سرور به‌ترتیب: Snapshot ابطال ← Enrollment هویت (در صورت نیاز) ← import لایسنس ← Provisioning هر شرکت ← تحویل توکن یک‌بارمصرف ثبت‌نام مدیر به همان مرورگر ← تعیین رمز ← بستن مسیر.
- (+) تجربهٔ کاملاً «فقط فایل»؛ بازاستفادهٔ کامل از سرویس‌های موجود (import، enrollment، provisioning، enrollment completion)؛ بدون Schema؛ Loopback حملهٔ شبکه را حذف می‌کند.
- (−) میزبان Headless/Cloud نیاز به مسیر جایگزین دارد؛ Vendor باید Bundle بسازد؛ وابسته به باز شدن Gate v5 و تصمیم Tenant.

### گزینهٔ B — Bootstrap Token چاپ‌شده در زمان نصب (الگوی موجود `/DatabaseSetup`)
- همان Endpoint گزینهٔ A، ولی به‌جای Loopback، توکن یک‌بارمصرف از فایل ACL‌شدهٔ پوشهٔ Settings (مانند `TryEnsureSetupToken` در `DatabaseConnectionSettingsStore.cs` خط 84–97 [V]) لازم است.
- (+) از راه دور و برای Cloud کار می‌کند؛ الگو در مخزن موجود است. (−) مشتری باید توکن را از سرور بخواند (نقض جزئی «فقط فایل»)؛ یک راز دیگر برای مدیریت.

### گزینهٔ C — File-drop/CLI در Startup (`Server.exe --license-activate <bundle>` یا پوشهٔ inbox)
- (+) بدون سطح HTTP ناشناس؛ مناسب اتوماسیون Cloud. (−) نیاز به دسترسی کنسول/مدیر سیستم؛ تعیین رمز مدیر اولیه همچنان باید تحت وب انجام شود (D-059 §12)، پس سطح وب Bootstrap را حذف نمی‌کند؛ UX ضعیف برای مشتری.

### پیشنهاد نهایی
**گزینهٔ A** به‌عنوان مسیر پیش‌فرض Dedicated روی Windows (Legal اکنون، Individual پس از D-141 PR-5). **گزینهٔ B** فقط وقتی پیاده شود که نیاز واقعی Headless یا Cloud تأیید شود (OD-A/OD-H)، با همان سرویس و همان قرارداد (فقط شرط «حضور محلی» عوض می‌شود). **گزینهٔ C** فعلاً `Deferred` (YAGNI). هر سه از یک مسیر واحد import/provisioning موجود عبور می‌کنند؛ مسیر موازی ساخته نمی‌شود.

---

## 3) تغییرات دقیق (گزینهٔ A)

### 3.1 پیش‌نیازهای زمان نصب (Installer/اپراتور استقرار — هرگز مشتری) [I مگر ذکر شود]
| کد | گام | دلیل |
|---|---|---|
| I1 | تنظیم اتصال DB (Installer پارامترهای `-DatabaseServer/-DatabaseName` در `docs/DEPLOYMENT.md` [V]) و `--migrate` | بدون DB، Pipeline فقط `/DatabaseSetup` دارد (`Program.cs` خط 500–520) [V]. |
| I2 | نوشتن `Provisioning:InstallationId` (Guid نصب در Vendor)، `Provisioning:CustomerReference`، `Provisioning:CustomerBoundaryId` (Guid تصادفی محلی) در پیکربندی سرویس | Verifier و Evaluator همین مقادیر را لازم دارند [V] (F7، `CustomerProvisioningPackageVerifier.cs` خط 27–29). گزینهٔ «برداشتن InstallationId از اولین Payload» بررسی و رد شد: امنیت بیشتری نمی‌دهد (F7) و منبع `InstallationId` را در ده‌ها سرویس عوض می‌کند. |
| I3 | Trust Store عمومی (SPKI لایسنس، کلید Revocation، Trust Provisioning/ACK) در بستهٔ محصول | کلید عمومی‌اند، راز نیستند. |
| I4 | Ceremony کلید نصب `--license-installation-key` (TPM پیش‌فرض؛ Software فقط با `--confirm-software-provider-risk`) | `WindowsCngLicenseInstallationKeyCommand.cs` خط 15–16 [V]؛ D-058. |
| I5 | TPM NV Index (`tools/TpmNvIndexProvisioner`) و `Licensing:OfflineRevocation:Tpm` | D-057؛ بدون آن هر import fail-closed است (F5). OD-27 باز. |
| I6 | کلید ACK مشتری (`WindowsCngCustomerAcknowledgementKeyCommand`) و `...:Enabled=true` | Provisioning بدون Signer با `provisioning_acknowledgement_signer_unavailable` (503) رد می‌شود (`ApiEndpoints.cs` خط 236؛ `CustomerProvisioningApplyService.cs` خط 904) [V]. |
| I7 | ساخت اعتبارنامهٔ Master (`MasterCredentialCommand`) برای بازیابی | `Program.cs` خط 19–23 [V]. |
| I8 | باز کردن مرورگر روی `http://localhost:<port>/licensing/activation` در پایان نصب | UX. |

### 3.2 Phase فعال‌سازی (مشتق از دادهٔ موجود؛ بدون Schema) [I]
محاسبه فقط سمت سرور، داخل قفل فعال‌سازی:
- **`Unlicensed` (بکر):** Gate state = `Unlicensed` **و** هیچ ردیفی (با هر State) در `InstalledLicenses` برای این `InstallationId` نیست **و** `Users` و `Companies` خالی‌اند. (نصب‌های قدیمی دارای کاربر هرگز مسیر ناشناس نمی‌گیرند.)
- **`BootstrapPending`:** لایسنس `Current` وجود دارد، هیچ `ProvisioningRequestClaim` با `EnrollmentConsumedAtUtc != null` نیست، و هیچ `User` جز `AdminUserId` همان Claimها وجود ندارد.
- **`Completed`:** سایر حالات ⇒ سطح ناشناس بسته (`409 activation_closed`).
- **`RecoveryRequired`:** Gate state `Invalid` یا `ReactivationRequired` ⇒ فقط Infrastructure (بخش 3.4).

### 3.3 تغییرات Pipeline (`Server/Program.cs`، ترتیب بی‌تغییر)
ترتیب فعلی حفظ می‌شود [V]: `SafeRequestException` ← `ForwardedHeaders` ← `SecurityHeaders` ← HSTS/HTTPS ← `UseStaticFiles` ← **DatabaseSetup redirect** ← **CustomerSchemaGate** ← **LicenseRuntimeGate** ← Routing ← Authentication ← CompanyOperationalLock ← RateLimiter ← Authorization ← CompanyModuleGate.
- فعال‌سازی پس از DatabaseSetup و SchemaGate می‌ماند (به DB سازگار نیاز دارد)؛ در `setupRequired`، `MapFaranouApi` اصلاً Map نمی‌شود [V] ⇒ فعال‌سازی ممکن نیست؛ این درست است.
- `AlwaysAllowedPathPrefixes` += `"/licensing/activation"` (فقط صفحه SPA؛ `/api/v1/licensing` از قبل هست).
- `app.MapFallbackToFile("/licensing/activation", "app/index.html", no-cache)` کنار Fallbackهای موجود.
- در شاخهٔ `default` Gate: برای **ناوبری HTML** (GET/HEAD، خارج از `/api`، `Accept` شامل `text/html`) به‌جای JSON، `302 Location: /licensing/activation`؛ API همان JSON و کدهای فعلی (`license_required`، `license_invalid`، `license_cloud_expired`) را حفظ می‌کند (قرارداد API بی‌تغییر).
- **Restricted + Dedicated بدون تغییر** (خواندن + POST ورود مجاز، نوشتن 403) [V].
- **ورود بازیابی Infrastructure:** مانند `IsOperationalRecoveryLoginRequest` موجود، `GET/POST /Account/Login?ReturnUrl=/licensing/activation` در حالت‌های `Unlicensed`/`Invalid`/`Restricted+Cloud` از Gate عبور کند و `Login.cshtml.cs` در این حالت‌ها هر ورود غیر Infrastructure را رد کند (کد `license_recovery_infrastructure_only`). امروز در `Invalid` هیچ راه ورودی وجود ندارد (F1، F13) [V].
- هیچ Bypass توسعه افزوده نمی‌شود؛ `DevelopmentLicenseBypass` فعلی فقط Trade را پوشش می‌دهد و دست نمی‌خورد [V].

### 3.4 قرارداد API

| مسیر | احراز | توضیح |
|---|---|---|
| `GET /api/v1/licensing/activation/state` | ناشناس، `license-activation` | `200 { phase: "unlicensed"\|"bootstrap_pending"\|"completed"\|"recovery_required", gateState, deploymentMode, localClient: bool, installationConfigured: bool, softwareKeyConsentRequired: bool }` — **بدون** جزئیات لایسنس. |
| `POST /api/v1/licensing/activation` | ناشناس + Antiforgery + Loopback + `license-activation` + `RequestSizeLimit(1 MiB)` | بدنه: `{ "bundleJson": "<متن دقیق فایل>", "confirmSoftwareProviderRisk": false }` |
| `POST /api/v1/licensing/activation/enrollment/reissue` | ناشناس + Antiforgery + Loopback، فقط `bootstrap_pending` | بدنه `{ "companyReference" }` ⇒ توکن جدید (توکن قبلی باطل؛ `ReissueEnrollmentTokenAsync` موجود). |
| `POST /api/v1/provisioning/enrollment/complete` | موجود، ناشناس [V] | تعیین رمز مدیر اولیه؛ پس از اولین مصرف ⇒ Phase `completed`. |
| `POST /api/v1/licensing/import` و `/installation-identity/enroll` | Infrastructure (موجود) | **اصلاح F3:** actor اختیاری (`Guid?`) مانند Amendment؛ Audit با `actor = infrastructure-master`. |
| `GET /api/v1/licensing/status` | موجود | بلوک `license` فقط برای `AccountKind=Infrastructure` یا کاربر احرازشده (OD-E)؛ ناشناس فقط `state/deploymentMode/errorCode`. |

**Bundle (`Licensing.Contracts`، نسخه‌دار، بدون امضای بیرونی؛ هر جزء مستقلاً امضاشده):**
```json
{ "formatVersion": 1,
  "licenseEnvelopeJson": "<LicenseEnvelope دقیق>",
  "revocationSnapshot": { "...OfflineRevocationListEnvelope..." },
  "provisioningPackages": [ { "...CustomerProvisioningPackage v5..." } ] }
```

**پاسخ موفق `200`:**
```json
{ "phase": "bootstrap_pending", "alreadyActivated": false, "licenseStatus": "Valid",
  "companies": [ { "companyReference": "...", "companyName": "...", "initialAdminUserName": "...", "enrollmentToken": "<43 chars>" } ] }
```
توکن فقط در بدنهٔ `no-store` برمی‌گردد، در حافظهٔ صفحه نگه داشته می‌شود؛ نه URL، نه `localStorage` (D-012)، نه Log.

**کدهای خطا (ProblemDetails با `detail = code`، هم‌سبک handlerهای موجود):**
- `400`: `activation_bundle_invalid`، `activation_binding_mismatch`، `activation_snapshot_older_than_license`، `activation_individual_scope_not_supported`، و کدهای موجود Validator/import (`signature_invalid`، `kid_unknown`، `evaluation_invalid`، `license_revoked`، `license_status_policy_unapproved`، کد ردّ v3 خاموش، `software_provider_explicit_consent_required`، کدهای `provisioning_*` غیرزیرساختی).
- `403`: `activation_local_only`.
- `409`: `activation_closed`، `activation_busy`، `license_import_busy`، `license_id_change_requires_reactivation`، `installation_identity_changed_reactivation_required`، `provisioning_nonce_replayed`، `provisioning_request_id_conflict`.
- `429`: Rate limit.
- `503`: `installation_not_configured`، `installation_identity_key_unavailable`، `offline_revocation_unavailable` (شامل نبود TPM — اصلاح F5 با گرفتن استثنا)، `provisioning_acknowledgement_signer_unavailable`، `license_audit_unavailable`.

**ترتیب داخل `POST /activation` (داخل قفل بیرونی):** اعتبارسنجی اندازه/ساختار Bundle ← Phase ∈ {unlicensed, bootstrap_pending} ← پیکربندی نصب ← اعمال Snapshot (`OfflineRevocationConsumer.ApplyAsync`؛ Snapshot برابر/قدیمی‌تر = بدون اثر) ← Enrollment هویت در صورت نبود `Current` ← `CustomerLicenseImportService.ImportAsync(actor: null)` ← برای هر Package: `CustomerProvisioningApplyService.ApplyAsync` ← پاسخ. هر گام Idempotent است؛ شکست میانی نصب را در Phase قابل‌تکرار رها می‌کند، نه در حالت قفل‌شده (T-A13).

**جای منطق:** یک کلاس هماهنگ‌کنندهٔ `CustomerActivationService` در `Server/Infrastructure/Licensing/` (محاسبهٔ Phase + ترتیب گام‌ها؛ مصرف‌کننده‌ها: Endpoint، Gate برای redirect، Login برای بازیابی). نیاز اثبات‌شده: منطق Phase باید در سه نقطه یکسان باشد و نباید در handler API انباشته شود. Interface جدید لازم نیست. — `NeedsApproval` طبق قاعدهٔ «سرویس جدید فقط با تأیید».

### 3.5 رویدادهای Audit (جدول موجود `SecurityAuditEvents` با `IpAddress` [V])
`InstallationActivationStarted`، `InstallationActivationCompleted` (پس از اولین مصرف توکن)، `InstallationActivationRejected { errorCode, phase, channel: "anonymous-local" }`، `OfflineRevocationSnapshotApplied/Rejected { sequence, digest }`، رویدادهای موجود `InstallationIdentityEnrolled`، `LicenseImported`/`LicenseImportRejected` (با `channel`)، `ProvisioningEnrollmentTokenReissued`. هرگز: محتوای فایل، توکن، رمز.

### 3.6 تغییرات ClientApp (`frontend-developer`)
- `LicenseActivationPage.tsx`: حالت ناشناس با `GET /licensing/activation/state`؛ انتخاب فایل محلی (`FileReader`، بدون CDN/کتابخانهٔ جدید) + Paste؛ ارسال به `/licensing/activation`؛ گام دوم برای هر شرکت: فرم رمز مدیر (نام کاربری فقط‌خواندنی، توکن در state حافظه) ← `/provisioning/enrollment/complete`؛ گام سوم: هدایت به `/Account/Login`. پیام‌های خطا برای کدهای جدید؛ پیام فعلی «فقط حساب Infrastructure» (خط 69–70 [V]) فقط برای حالت `recovery_required` بماند، همراه لینک `/Account/Login?ReturnUrl=/licensing/activation`.
- در `localClient=false`: صفحهٔ راهنما «فعال‌سازی را روی خود سرور انجام دهید».
- حالت Infrastructure (Amendment/import) حفظ می‌شود. `Root.tsx` بی‌تغییر (مسیر موجود است [V]). رعایت `docs/UI_COMPONENTS.md`.

---

## 4) مدیر اولیه و Provisioning خودکار پس از فعال‌سازی

### 4.1 Legal + Dedicated (قابل پیاده‌سازی اکنون، با سه پیش‌شرط مالک)
- اولین کاربر = مدیر اولیهٔ هر Company از بستهٔ امضاشدهٔ Provisioning (v5، `CompanyReference` از Payload) — مسیر موجود `ApplyAsync` + توکن ثبت‌نام + `CompleteEnrollmentAsync` [V]. رمز فقط روی میزبان تعیین و Hash می‌شود (D-059 §12) [V: سیاست رمز در `CompleteEnrollmentAsync`].
- Provisioning «خودکار» یعنی بسته‌ها داخل Bundle می‌آیند و در همان درخواست اعمال می‌شوند؛ ساخت Company بر اساس `MaxCompanies` و Entitlement امضاشده است [V: خط 316–330].
- **Tenant:** Dedicated یک Tenant دارد. چون D-089 ساخت خودکار Tenant را منع می‌کند [V]، دو راه: (الف) اصلاحیهٔ D-089 فقط برای Dedicated: فعال‌سازی بکر یک Tenant از `CustomerReference` امضاشده می‌سازد (Idempotent)، (ب) بدون Tenant ⇒ Company با `TenantId = null` و بازرگانی بسته (D-140). پیشنهاد: (الف)، OD-B.
- پیش‌شرط‌ها: OD-B (Tenant)، OD-C (باز شدن Gate v5 در Vendor)، PR صدور Bundle در Vendor.
- **Cloud (Legal):** همین منطق؛ ولی امروز مسدود است: هویت/Proof فقط Windows (F6)، Anchor ابطال فقط TPM (OD-27)، D-093 `Proposed`، و Loopback در Cloud معنا ندارد ⇒ گزینهٔ B لازم است. وضعیت: `Blocked` تا OD-H.

### 4.2 Individual (باید منتظر بماند)
- AccountingScope در کد نیست (جست‌وجوی `AccountingScope` در `Server/` بی‌نتیجه) [V]؛ D-141 `Proposed` و PR-3 (Migration M1/M2)، PR-4 (`CompanyAccessService` scope-aware) و PR-5 (Reconciler خودکار) انجام نشده‌اند [V: `docs/ACCOUNTING_SCOPE_AUDIT.md` روی شاخهٔ ADR].
- تا آن زمان: Bundle با `scopeEntitlements` و بدون `companyEntitlements` **پیش از هر نوشتن** با `400 activation_individual_scope_not_supported` رد شود؛ لایسنس ذخیره نشود (وگرنه نصب در حالت «لایسنس دارد، کاربر ندارد» و مسیر ناشناس بسته گیر می‌کند). v3 در هر حال پشت `Licensing:SubjectEntitlementEnforcement:Enabled` (پیش‌فرض خاموش) است [V: `CustomerLicenseImportService.cs` خط 87–90].
- پس از D-141 PR-5: همان `POST /activation` پس از import، Reconciler را برای ساخت/بازیابی Individual Scope صدا می‌زند و Bootstrap اولین کاربر Individual را (روش در D-141 «موارد باز» `NeedsApproval`) می‌سازد. قرارداد Bundle تغییر نمی‌کند.

---

## 5) برنامهٔ آزمون و تقسیم PR

### 5.1 آزمون‌ها (همه اجرا نشده؛ برنامه)
- **واحد:** محاسبهٔ Phase (هر چهار حالت + نصب قدیمی دارای User)؛ تشخیص Loopback (IPv4/IPv6، هدر Forwarded باقی‌مانده، Host غیرمجاز)؛ Parse و سقف Bundle؛ Binding متقاطع؛ شرط تاریخ Snapshot؛ redirect HTML در برابر JSON API؛ ورود بازیابی فقط Infrastructure.
- **HTTP Integration روی SQL Server واقعی** (`scripts/dev/test-sqlserver.sh up`؛ WebApplicationFactory؛ کلید امضای آزمایشی؛ Proof verifier و TPM Anchor جعلی درون‌حافظه‌ای): مسیر موفق کامل (Bundle ← تعیین رمز ← `/Account/Login` 200 ← Restart منطقی بدون درخواست مجدد فعال‌سازی)؛ دو درخواست هم‌زمان (فقط یکی توکن)؛ Replay پس از `completed` ⇒ 409.
- **منفی به‌ازای هر تهدید:** T-A1 Replay، T-A2 Sequence پایین‌تر، T-A3 InstallationId دیگر و Package با LicenseId دیگر، T-A5 Rate limit و Body > 1 MiB ⇒ 413، T-A6 بدون Antiforgery ⇒ 400، T-A7 IP غیر Loopback/Host جعلی ⇒ 403، T-A8 JSON عمیق/فیلد ناشناخته، T-A10 فعال‌سازی ناشناس با Current موجود ⇒ 409، T-A11 لایسنس ابطال‌شده و Snapshot قدیمی‌تر، T-A12 Software provider بدون رضایت و بدون TPM ⇒ 503 (نه 500)، T-A14 ناشناس جزئیات لایسنس نبیند، Individual ⇒ 400 بدون ردیف `InstalledLicenses`.
- **Regression:** `tests/Template.Tests/Licensing/LicenseRuntimeGateTests.cs`، `CustomerLicenseImportServiceTests`، `CustomerInstallationIdentityEnrollmentServiceTests`، `Integration/CustomerProvisioning*SqlServerTests`، `TradeLicensedRuntimeHttpTests`؛ ClientApp: `LicenseActivationPage.test.tsx`، `npm run check:offline`.
- **سخت‌افزاری (CI ندارد ⇒ باید «اجرا نشد» گزارش شود تا اجرای واقعی):** CNG/TPM واقعی روی Windows Server هدف، Restart/Reboot، تغییر OS.

### 5.2 تقسیم PR و مالکیت فایل
| PR | محتوا | مالک | فایل‌ها | بازبینی |
|---|---|---|---|---|
| PR-0 | ADR D-142 + Threat model + اصلاح Runbook | `documentation-engineer` | `docs/DECISIONS.md`، `docs/LICENSING_THREAT_MODEL.md`، `docs/runbooks/FIRST-STAGING-LICENSE-CYCLE.md`، `docs/LICENSING_OPEN_DECISIONS.md` | `architect` + `security-reviewer` |
| PR-1 | رفع F3/F5/F11 + redirect HTML + Fallback + ورود بازیابی (بدون مسیر ناشناس) | `backend-developer` | `LicenseRuntimeGateMiddleware.cs`، `Program.cs` (فقط بلوک Fallback)، `ApiEndpoints.cs` (handlerهای import/enroll/status)، `CustomerInstallationIdentityEnrollmentService.cs`، `CustomerLicenseImportService.cs`، `Pages/Account/Login.cshtml.cs` + تست‌ها | `security-reviewer` + `code-reviewer` |
| PR-2 | Bundle + `CustomerActivationService` + Endpointهای ناشناس + Rate limit + Ingest Snapshot + Audit | `backend-developer` | `Licensing.Contracts/CustomerActivationBundle.cs`، `Server/Infrastructure/Licensing/CustomerActivationService.cs`، `Server/Api/LicensingActivationEndpoints.cs` (فایل جدا برای جلوگیری از تداخل با `ApiEndpoints.cs`)، `RateLimitingPolicies.cs` + تست SQL Server | `security-reviewer` + `architect` (opus) |
| PR-3 | کلاینت | `frontend-developer` | `ClientApp/src/components/LicenseActivationPage.tsx` و تست آن | `code-reviewer` |
| PR-4 | صدور Bundle در Vendor (ترکیب Envelope + آخرین Snapshot + Packageها) | `backend-developer` | `Vendor/Vendor.Host/...` | `security-reviewer`؛ منوط به OD-C |
| PR-5 | Installer (I1–I8) و Runbook استقرار | `devops-release-engineer` | `deploy/`، `scripts/`، `docs/DEPLOYMENT.md` | `security-reviewer` |
| PR-6 | Individual | `backend-developer` | پس از D-141 PR-5 | `architect` + `security-reviewer` |
| PR-7 (اختیاری) | گزینهٔ B (Bootstrap token راه‌دور/Cloud) | `backend-developer` | منوط به OD-A/OD-H | `security-reviewer` |
`qa-engineer` پس از هر PR Build/Test یکپارچه و در پایان E2E Staging روی Windows + TPM.

**اثر Migration/Schema:** PR-1 تا PR-5 هیچ Schema یا Migration ندارند (فقط جداول موجود: `InstalledLicenses`، `InstallationIdentities`، `ProvisioningRequestClaims`، `Users`، `Companies`، `Tenants`، `SecurityAuditEvents`، جدول Snapshot ابطال) [I، بر پایهٔ موجودیت‌های دیده‌شده]. OD-B ردیف داده در `Tenants` می‌سازد (تغییر معنایی D-089، نه Schema). Individual به M1/M2 در D-141 وابسته است.

---

## 6) پیش‌نویس ADR

> شمارهٔ بعدی آزاد: آخرین ADR قابل مشاهده در تمام شاخه‌های Remote، **D-141** روی `origin/claude/adr-accounting-scope` است (`main` و سایر شاخه‌ها تا D-140) [V]. شمارهٔ PR آن شاخه با `gh` قابل تأیید نشد؛ فرض شده همان #937 است. اگر شاخهٔ دیگری پیش از ادغام D-142 را بگیرد، شماره باید هنگام ثبت از انتهای `docs/DECISIONS.md` دوباره خوانده شود.

## D-142 — فعال‌سازی نخست بدون اپراتور در Customer Host با Runtime Gate روشن (2026-12-09)
- **وضعیت تصمیم:** `Proposed` / `NeedsApproval`. **وضعیت پیاده‌سازی:** `NotImplemented`.
- **تاریخ:** 2026-12-09
- **زمینه و مسئله:** طبق D-060 §1–6 نصب بدون لایسنس باید به Activation Wizard برود و پس از فعال‌سازی به ورود عادی. در کد فعلی با `Licensing:RuntimeGate:Enabled=true`: صفحهٔ ورود 503 است، `/licensing/activation` Route سمت سرور ندارد، `POST /api/v1/licensing/import` و `/installation-identity/enroll` حساب Infrastructure با `NameIdentifier` می‌خواهند که حساب Master ندارد، هیچ مسیر Customer برای اعمال Snapshot ابطال وجود ندارد و ساخت Company/مدیر اولیه فقط با Endpoint اپراتور ممکن است. Runbook ناچار Gate را خاموش می‌کند. الزام محصول: مشتری فقط یک فایل وارد کند؛ بدون حساب اپراتور و بدون واردکردن تنظیمات Company/Tenant/Scope/DB؛ Gate fail-closed؛ بدون Bypass توسعه؛ بدون CDN.
- **تصمیم پیشنهادی:**
  1. فایل فعال‌سازی یک Bundle نسخه‌دار است: Envelope لایسنس + Snapshot امضاشدهٔ ابطال + بسته‌های امضاشدهٔ Provisioning؛ هر جزء مستقلاً با Trust موجود راستی‌آزمایی و به یکدیگر (`LicenseId`، `InstallationId`) و به پیکربندی نصب bind می‌شود.
  2. Endpoint ناشناس `POST /api/v1/licensing/activation` فقط در Phase «بکر» (بدون هیچ لایسنس، کاربر یا شرکت) یا «Bootstrap ناتمام» پذیرفته می‌شود؛ با Antiforgery، Rate limit اختصاصی (per-IP و سراسری)، سقف 1 MiB و **فقط از Loopback** با Host محلی. پس از تعیین نخستین رمز مدیر برای همیشه بسته است؛ Amendment و Replace هرگز ناشناس نیست.
  3. ترتیب ثابت: Snapshot ← Enrollment هویت (actor سیستمی؛ Software provider فقط با رضایت صریح) ← import موجود ← Provisioning موجود ← توکن یک‌بارمصرف مدیر فقط در پاسخ `no-store` به همان مرورگر ← `provisioning/enrollment/complete` موجود.
  4. Gate: `/licensing/activation` همیشه مجاز با Fallback SPA؛ ناوبری HTML در حالت‌های غیرفعال به آن Redirect می‌شود؛ API همان کدهای فعلی را حفظ می‌کند؛ Restricted+Dedicated بی‌تغییر؛ ورود بازیابی فقط Infrastructure با `ReturnUrl=/licensing/activation`.
  5. Endpointهای import/enroll برای Master با actor اختیاری کار می‌کنند؛ جزئیات لایسنس در `/licensing/status` برای ناشناس حذف می‌شود.
  6. پیش‌نیازهای Ceremony کلید، TPM، کلید ACK، `InstallationId`/`CustomerReference` و Trust در Installer انجام می‌شوند، نه توسط مشتری.
  7. Individual تا تکمیل D-141 PR-5 پیش از هر نوشتن با `activation_individual_scope_not_supported` رد می‌شود. Cloud تا تعیین Provider هویت/Anchor غیر Windows و D-093 `Blocked` است؛ مسیر راه‌دور فقط با Bootstrap token محلی (الگوی `/DatabaseSetup`) در تصمیم جدا.
- **گزینه‌های بررسی‌شده و دلایل رد:** (الف) عدم تغییر/خاموش‌کردن Gate هنگام فعال‌سازی: نقض fail-closed و حتی با Gate خاموش ناقص؛ (ب) Bootstrap token به‌عنوان پیش‌فرض: نقض «فقط فایل»، برای Headless/Cloud نگه داشته شد؛ (ج) CLI/File-drop: نیاز به کنسول و همچنان نیاز به وب برای رمز مدیر، `Deferred`؛ (د) برداشتن `InstallationId` از اولین Payload: امنیت بیشتری نمی‌دهد و منبع شناسه را در سرویس‌های متعدد تغییر می‌دهد؛ (هـ) Endpoint ناشناس بدون محدودیت Loopback: امکان تصاحب مدیر اولیه توسط مهاجم شبکهٔ محلی دارای نسخهٔ فایل.
- **پیامدها:** (+) فعال‌سازی یک‌مرحله‌ای با Gate روشن؛ بازاستفادهٔ کامل import/provisioning موجود؛ بدون Schema. (−) فایل لایسنس عملاً اعتبارنامهٔ Bootstrap است؛ لایسنس همچنان فقط به `InstallationId` bind است و روی میزبان دوم با همان پیکربندی قابل کپی است؛ Snapshot ابطال باید دوره‌ای تازه شود وگرنه نصب `Invalid` می‌شود؛ وابسته به Vendor برای صدور Bundle.
- **آثار امنیتی و داده‌ای:** سطح جدید ناشناس محدود به Loopback و Phase بکر/Bootstrap؛ Audit همهٔ تلاش‌ها بدون محتوای فایل/توکن/رمز؛ Schema و Migration ندارد. ساخت Tenant در فعال‌سازی Dedicated فقط با اصلاحیهٔ جدای D-089.
- **نحوه مهاجرت:** PRهای مرحله‌ای (رفع موانع ← Endpoint ← کلاینت ← Vendor ← Installer)؛ نصب‌های موجود دارای کاربر هرگز وارد مسیر ناشناس نمی‌شوند. Gate تا تأیید جداگانهٔ مالک پیش‌فرض OFF می‌ماند.
- **معیار پذیرش و روش تأیید:** روی SQL Server واقعی: نصب بکر ← بارگذاری Bundle از Loopback ← تعیین رمز ← ورود موفق ← Restart بدون درخواست مجدد؛ رد Replay/Downgrade/Installation دیگر/ابطال‌شده/راه‌دور/بدون Antiforgery/بزرگ‌تر از سقف/پس از Completed؛ دو درخواست هم‌زمان فقط یک توکن؛ Individual بدون اثر جانبی رد؛ آزمون Windows + TPM واقعی در Staging.
- **مراجع:** D-012، D-013، D-025، D-028، D-054، D-057، D-058، D-059، D-060، D-087، D-089، D-093، D-098، D-099، D-110، D-137، D-140، D-141؛ OD-27.

---

## 7) تصمیم‌های باز برای مالک (با پیش‌فرض پیشنهادی)
| کد | پرسش | پیش‌فرض پیشنهادی |
|---|---|---|
| OD-A | فعال‌سازی ناشناس فقط از Loopback؟ | **بله**؛ راه‌دور فقط با Bootstrap token در PR جدا هنگام نیاز واقعی. |
| OD-B | ساخت یک Tenant در فعال‌سازی بکر Dedicated از `CustomerReference` امضاشده (اصلاح D-089)؟ | **بله، فقط Dedicated**؛ بدون آن بازرگانی برای شرکت فعال نمی‌شود. |
| OD-C | باز کردن Gate v5 Provisioning شرکت‌محور در Vendor؟ | **بله، ابتدا Staging**. |
| OD-D | نام کاربری مدیر اولیه: امضاشده در Package (فعلی) یا انتخاب مشتری (D-110 §2)؟ | این برش: **امضاشده** + ثبت انحراف از D-110 §2؛ انتخاب مشتری بعداً. |
| OD-E | حذف جزئیات لایسنس از `/licensing/status` برای ناشناس؟ | **بله**. |
| OD-F | Binding فقط `InstallationId` (قابل کپی) یا اثرانگشت کلید با چرخهٔ request/response؟ | فعلاً **پذیرش ریسک** و ثبت در Threat model؛ Binding کلید در نسخهٔ بعد. |
| OD-G | رضایت Software provider در صفحهٔ فعال‌سازی یا فقط در Installer؟ | **چک‌باکس صریح و Audit‌شده در صفحه**. |
| OD-H | Cloud: Provider هویت و Anchor ابطال غیر Windows و D-093؟ | تا تصمیم، Cloud **`Blocked`**؛ پس از آن گزینهٔ B. |
| OD-I | سیاست تازه‌سازی Snapshot ابطال (F14)؟ | Snapshot در هر Amendment/Bundle؛ مدت اعتبار به‌اندازهٔ کافی طولانی برای Dedicated آفلاین (عدد با مالک). |
