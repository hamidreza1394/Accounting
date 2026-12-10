# Handoff: پشتیبانی Resolver صدور Provisioning از مجوز V3 (Vendor)

- Issue: UNNUMBERED
- شاخه: `claude/vendor-v3-provisioning-resolver` (پایه: `claude/vendor-v3-first-activation-e2e`، #955)

## مسئله
`VendorProvisioningLicenseResolver` فقط Payload v1/v2 را می‌شناخت. برای مجوز V3 (format 3) اعتبارسنجی Envelope با کد `provisioning_license_signature_or_payload_invalid` رد می‌شد، پس گردش رسمی Vendor نمی‌توانست بسته Provisioning برای مجوز V3 را حتی پیش‌نیاز کند. این شکاف با تست بازتولیدکننده تأیید شد (پیش از اصلاح شکست می‌خورد).

## تغییر
- `VendorProvisioningLicenseResolver`: اعتبارسنجی Envelope با `SubjectEntitlementEnforcementPolicy(true, <مدل استقرار ردیف Installation>)` (فقط برای راستی‌آزمایی؛ مدل استقرار از DB می‌آید نه درخواست؛ مدل ناشناخته ⇒ سیاست Disabled ⇒ V3 رد می‌شود). مسیر شرکت‌محور اکنون برای v2 و v3 باز است ولی همچنان فقط پشت `VendorProvisioningCompanyReferenceGate`.
- `VendorProvisioningCompanyReferenceRules.Select`: برای v3 شرکت باید با `EvaluateCompanyV3` از یک Subject موجود تخصیص یافته باشد و ماژول‌ها با `EvaluateModuleV3(now)`؛ درخواست فقط می‌تواند زیرمجموعه را باریک کند. مسیر v2 بدون تغییر رفتار (همان `ResolveCompany`/`EvaluateModule`).
- باز نشد: `VendorV3IssuanceGate`، `VendorProvisioningCompanyReferenceGate.CustomerConsumerReady` (هنوز `false`)؛ هیچ Migration/جدول/Permission جدید.

## تست (SQL Server واقعی)
| تست | نتیجه |
|---|---|
| `ProvisioningResolver_V3License_ResolvesTheSignedCompanyAndModules_AndNeverMoreThanSigned` | اجرا شد، پاس (گشودن Gate فقط با سازنده در تست) |
| `ProvisioningResolver_V3License_StaysRefused_WhileTheCompanyReferenceGateIsClosed` | اجرا شد، پاس (Gate بسته ⇒ `provisioning_company_reference_mapping_required`؛ پیکربندی هم نمی‌تواند باز کند) |
- `OfficialBundle_*` (۳ تست) پس از تغییر seed (هم‌ترازی `GraceDays` ردیف با Payload؛ پیش‌فرض DB مقدار 0 را 30 می‌کرد): پاس.

## اجرا نشد / اثبات‌نشده
- رگرسیون کامل `Vendor.Host.Tests` به‌صورت محلی تمیز نشد: تست‌های چرخهٔ DB (`VendorMultiAuthenticatorTests`، `VendorPersistence*`) در این محیط شکست خوردند/ Skip شدند؛ علت محیطی تشخیص‌داده‌نشده؛ نتیجه معتبر CI همین PR است.
- هنوز صدور V3 از Approval Workflow و Endpoint Bundle با Permission اپراتور انجام نشده؛ صدور پشت `VendorV3IssuanceGate` بسته است (تصمیم مالک).
