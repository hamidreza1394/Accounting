# تحویل وظیفه — ISSUE-929-customer-first-activation

- **Issue:** #929 (D-142)
- **Agent/مسئول:** backend-developer (Claude)
- **تاریخ:** 2026-12-09
- **وضعیت:** انجام‌شده برای برش Legal+Dedicated پشت پرچم خاموش؛ `NeedsApproval`؛ هیچ Commit/Push انجام نشد.

## هدف و معیارهای پذیرش
- [x] نصب بدون مجوز به صفحهٔ فعال‌سازی هدایت می‌شود و مشتری نیازی به ورود ندارد.
- [x] مسیر فعال‌سازی فقط import+اعتبارسنجی را انجام می‌دهد؛ نه Control Center، نه API مدیریتی، نه نشست/Cookie.
- [x] پس از موفقیت: تعیین رمز مدیر (Endpoint موجود) و سپس `/Account/Login`؛ در اجراهای بعدی مجوز محلی اعتبارسنجی می‌شود.
- [x] مدل تهدید کامل، راه‌حل جدای Dedicated و Cloud، جدول خطا و OD (پیوست طراحی بخش 8..12).
- [x] پیش‌فرض خاموش و fail-closed؛ بدون Bypass توسعه.

## خلاصه تغییرات
- `Licensing:FirstActivation:Enabled` (پیش‌فرض false)؛ خاموش ⇒ 404 و بدون Redirect.
- Gate: `/licensing/activation` همیشه مجاز؛ Redirect ناوبری HTML فقط در `Unlicensed` و پرچم روشن؛ Fallback SPA؛ ترتیب Pipeline و Restricted بی‌تغییر.
- `POST /api/v1/licensing/activation` و `GET /api/v1/licensing/activation/state` (ناشناس): Loopback+Host محلی، Antiforgery، Rate limit per-IP و سراسری، سقف 1 MiB، یک‌بارمصرف/Idempotent، قفل تک‌برنده (Semaphore + `sp_getapplock` Session)، کدهای ثابت، Audit بدون داده حساس.
- پورت `IActivationRevocationStep` (پیش‌فرض fail-closed `offline_revocation_unavailable`).
- Individual ⇒ `activation_individual_scope_not_supported` پیش از هر نوشتن؛ Cloud ⇒ 501 `activation_cloud_blocked`.
- `/licensing/status`: جزئیات مجوز فقط برای Infrastructure.
- F3: import و enroll برای Master بدون `NameIdentifier` (actor=null) — **تغییر امنیتی-حساس؛ نیازمند بازبینی مستقل**.
- ClientApp: `FirstActivationFlow` (فقط ۴ Endpoint ناشناس)، `LicenseActivationPage` انتخاب‌گر (برگشت به صفحهٔ Infrastructure در 404/Completed).

## فایل‌های مهم
- `Server/Infrastructure/Licensing/CustomerActivationService.cs`، `ActivationRevocationStep.cs`، `FirstActivationOptions.cs`
- `Server/Api/LicensingActivationEndpoints.cs`، `Server/Api/ApiEndpoints.cs`، `Server/Program.cs`
- `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs`، `CustomerInstallationIdentityEnrollmentService.cs`
- `Server/Infrastructure/Security/RateLimitingPolicies.cs`، `Licensing.Contracts/CustomerActivationBundle.cs`
- `ClientApp/src/components/FirstActivationFlow.tsx` (+ تست)، `LicenseActivationPage.tsx`
- `tests/Template.Tests/Licensing/FirstActivationHttpTests.cs`
- `docs/CUSTOMER_ACTIVATION_BOOTSTRAP_DESIGN.md` (پیوست)، `docs/DECISIONS.md` (D-142)

## تغییرات مستقل از پرچم (حتی با `Licensing:FirstActivation:Enabled=false` فعال‌اند)
1. `/licensing/activation` در مسیرهای همیشه‌مجاز Gate و Fallback SPA.
2. `/licensing/status`: بلوک `license` فقط برای `AccountKind=Infrastructure`.
3. F3: import/enroll برای Master بدون `NameIdentifier` (`TryResolveInfrastructureActor`).

## اصلاحات پس از بازبینی امنیتی (M-1، L-1، L-2، Info-2)
- M-1: خاموشی خودکار با `ReverseProxy`، `EnabledUntilUtc`، هشدار Startup، پیش‌شرط سخت در پیوست طراحی بخش 13 و D-142.
- L-1/L-2: state غیرمحلی فقط `localClient:false` + سقف سراسری؛ `RequestSizeLimit`، Content-Length، Content-Type (415) پیش از Antiforgery.
- Info-2: توضیح اتصال/applock اصلاح شد (اتصال با `OpenConnectionAsync` از pool خارج نمی‌شود، بلکه checked-out می‌ماند؛ آزادسازی صریح `sp_releaseapplock` در `finally`؛ `sp_reset_connection` فقط پشتیبان).
- آزمون‌های جدید: Forwarded/X-Forwarded-For ⇒ 403؛ واحد `TryResolveInfrastructureActor`؛ User روی import/enroll ⇒ 403؛ نسخه‌های بدون SQL (InMemory) برای پرچم خاموش، proxy و انقضا.

## تصمیم‌های فنی
- Reissue ناشناس پیاده نشد (تصاحب مدیر بدون فایل)؛ بازیابی با Master. OD-B (Tenant) اجرا نشد.
- ثبت applier واقعی ابطال (شاخهٔ دیگر): `builder.Services.AddScoped<Infrastructure.Licensing.IActivationRevocationStep, <RealApplier>>();` (ثبت پیش‌فرض با `TryAddScoped` است؛ ثبت واقعی به هر ترتیب برنده است).

## بررسی و آزمون
نتایج واقعی در گزارش نهایی Agent و خروجی فرمان‌ها؛ هر آزمونی که اجرا نشد صراحتاً «اجرا نشد» است. آزمون Windows/TPM واقعی: اجرا نشد.

## امنیت، داده و سازگاری
- بدون Schema/Migration. سطح ناشناس جدید فقط Loopback و فقط در Phase بکر/Bootstrap و پیش‌فرض خاموش.

## ریسک‌ها و کارهای باقی‌مانده
- OD-A..OD-I تأیید مالک؛ applier ابطال؛ Vendor Bundle (PR-4)؛ Installer؛ Individual؛ Cloud؛ ورود بازیابی Infrastructure در `Invalid` (طراحی 3.3) انجام نشد.

## شناسه‌های Git
- Branch: `claude/customer-first-activation` — Commit: ندارد (طبق قاعده بدون تأیید صریح کاربر) — PR: ندارد
