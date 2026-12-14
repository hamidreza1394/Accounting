# تحویل: طرح فعال‌سازی نخست بدون اپراتور در Customer (فقط طراحی)

- Issue: 929. شاخه: `claude/activation-bootstrap-design` (پایه: شاخهٔ #937 با D-141). وضعیت (D-030): `Proposed`/`NeedsApproval`؛ پیاده‌سازی `NotImplemented`. بدون کد، Schema و Migration.

## یافته‌های واقعی (از کد؛ جزئیات و برچسب [V]/[I] در سند)
- با Gate روشن و بدون لایسنس، `/Account/Login` با 503 بسته است و `POST /api/v1/licensing/import` احراز هویت Infrastructure می‌خواهد؛ `/licensing/activation` Route سمت سرور ندارد. Runbook هم می‌گوید برای چرخهٔ اول باید Gate خاموش شود.
- موانع بیشتر: Claim `AccountKind=Infrastructure` فقط برای حساب Master و بدون `NameIdentifier` (import/enroll برای همه 401)؛ هیچ مسیر Customer `OfflineRevocationConsumer.ApplyAsync` را صدا نمی‌زند (import نصب تازه `offline_revocation_unavailable`)؛ نبود TPM → استثنا؛ هویت نصب فقط Windows CNG (Cloud روی Linux `Blocked`)؛ binding لایسنس به رشتهٔ `InstallationId` و کپی‌پذیر؛ `/licensing/status` برای ناشناس `LicenseId` و `CompanyReference` نشان می‌دهد.
- پیشنهاد (گزینهٔ A): Endpoint ناشناس `POST /api/v1/licensing/activation` فقط برای نصب بکر یا Bootstrap ناتمام، Loopback، Antiforgery، Rate limit، سقف ۱ MiB، یک‌بارمصرف؛ Bundle شامل Envelope، Snapshot ابطال و بسته‌های Provisioning. برش Legal+Dedicated قابل اجرا؛ Individual تا PR-5 از D-141 با `activation_individual_scope_not_supported` رد می‌شود.

## تصمیم‌های لازم از مالک (پیش‌فرض‌های پیشنهادی در سند §۷)
OD-A فقط Loopback؛ OD-B ساخت Tenant فقط Dedicated؛ OD-C باز کردن Gate v5 Vendor (اول Staging)؛ OD-D نام کاربری مدیر از بستهٔ امضاشده؛ OD-E حذف جزئیات لایسنس برای ناشناس؛ OD-F پذیرش ریسک کپی‌پذیری فعلاً؛ OD-G رضایت Software provider؛ OD-H Cloud تا Provider هویت غیر Windows `Blocked`؛ OD-I سیاست تازه‌سازی Snapshot ابطال.

## اجرا نشد
هیچ Build/Test (فقط خواندن کد). شماره D-142 فرض‌شده بعد از D-141؛ هنگام ادغام از انتهای `docs/DECISIONS.md` دوباره خوانده شود.
