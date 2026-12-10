# Handoff — سیم‌کشی Offline Revocation Applier در Host (ادامهٔ #945)

- Issue: 929 (فعال‌سازی اولیهٔ Customer / D-142؛ وضعیت `NeedsApproval`)
- شاخه: `claude/wire-offline-revocation-applier`
- تاریخ: 2026-12-10

## مسئله (یافتهٔ ممیزی روی main `73e1bf42`)
با ادغام #945، `ICustomerOfflineRevocationApplier` و Endpoint اپراتور فقط در تست‌ها استفاده می‌شدند:
- `AddCustomerOfflineRevocationApplier()` در `Program.cs` صدا زده نمی‌شد و `MapCustomerOfflineRevocationEndpoints()` در `ApiEndpoints.cs` Map نمی‌شد.
- `IActivationRevocationStep` در Production روی `UnavailableActivationRevocationStep` می‌ماند؛ پس فعال‌سازی اولیه (`CustomerActivationService`) روی Host واقعی همیشه با `offline_revocation_unavailable` (503) رد می‌شد، حتی با TPM و Snapshot معتبر.

## تغییر
- `ApplierActivationRevocationStep` (در `ActivationRevocationStep.cs`): اتصال گام revocation فعال‌سازی به Applier واقعی (امضا، Trust، Sequence ضد-Rollback، Anchor TPM). خطاهای زیرساختی (`anchor/state/audit_unavailable`، `trusted_key_invalid`) به `offline_revocation_unavailable` (503، fail-closed) تبدیل می‌شوند؛ خطاهای راستی‌آزمایی کد خودشان را نگه می‌دارند.
- `Program.cs`: ثبت Applier و جایگزینی گام پیش‌فرض `Unavailable` با گام Applier.
- `ApiEndpoints.cs`: Map شدن `POST /api/v1/licensing/offline-revocation` (فقط `AccountKind=Infrastructure`، Anti-forgery، Rate limit؛ زیر پیشوند `/api/v1/licensing` که پیش‌تر در `ModuleEnforcementRegistry` مستقل از ماژول ثبت است).
- `LicensingActivationEndpoints.cs`: `offline_revocation_sequence_invalid` به 409 نگاشت شد.

## آنچه تغییر نکرد
- پرچم `Licensing:FirstActivation:Enabled` همچنان پیش‌فرض `false` است؛ هیچ Feature Gate امنیتی باز نشد.
- بدون پیکربندی `Licensing:OfflineRevocation:Tpm` همچنان `UnavailableOfflineRevocationRollbackAnchor` فعال است و فعال‌سازی fail-closed می‌ماند (تست `WithoutRealRevocationApplier_ActivationFailsClosedWith503` بدون تغییر موفق است و اکنون Applier واقعی را می‌آزماید).
- هیچ Migration، جدول یا Entity جدیدی ساخته نشد؛ Gate صدور V3 دست‌نخورده است.

## تصمیم/ریسک باز
- طبق قرارداد `IActivationRevocationStep`، Snapshot هم‌توالی یا قدیمی‌تر باید «اعمال‌شده/idempotent» تلقی شود؛ Applier برای توالی قدیمی/برابر با محتوای متفاوت `sequence_invalid` می‌دهد و این گام آن را (محافظه‌کارانه) رد می‌کند (409). اگر مالک بخواهد نصب مجدد با Bundle قدیمی‌تر مجاز باشد، تصمیم جدا لازم است.
- Endpoint اپراتور اکنون در جدول مسیر Production هست و فقط برای Infrastructure مجاز است.

## تست (واقعی، SQL Server 2022 آزمایشی)
- جدید: `ApplierActivationRevocationStepTests` (نگاشت کدها؛ resolve شدن گام Applier در Host واقعی؛ وجود مسیر POST با Authorization و بدون AllowAnonymous).
- `FirstActivation*`: 24 اجرا، 24 موفق (جدا اجرا شده).
- `ApplierActivationRevocationStep` + `ModuleEnforcementCoverage` + `OfflineRevocation`: 42 اجرا، 42 موفق.
- اجرای هم‌زمان هر دو دسته 10 شکست تداخلی (دیتابیس مشترک) داد؛ هر دو دسته جدا موفق شدند.
- اجرا نشد: TPM/TBS واقعی، Windows، E2E مرورگر، کل مجموعهٔ Template.Tests و ClientApp (تغییری در ClientApp نیست).
