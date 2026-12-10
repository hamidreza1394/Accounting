# Handoff — تست End-to-End واقعی V3 (Vendor صادر می‌کند، Customer اعتبارسنجی می‌کند)

- Issue: 929 (مأموریت Vendor — V3 End-to-End)
- شاخه: `claude/vendor-v3-end-to-end-tests`
- تاریخ: 2026-12-10
- وضعیت: `Implemented` (تست‌ها)؛ Gate صدور V3 همچنان بسته (D-137).

## هدف
اثبات اینکه پاکتی که مسیر واقعی Vendor می‌سازد، توسط اعتبارسنج واقعی Customer پذیرفته یا رد می‌شود؛ بدون باز کردن `VendorV3IssuanceGate`.

## تغییر
- `tests/Vendor.Host.Tests/VendorV3SubjectEntitlementTests.EndToEnd.cs` (partial، ۸ تست) و تبدیل کلاس موجود به `partial`.
- زنجیره: `VendorV3LicenseDraft.TryNormalize` → `VendorLicensePayloadBuilder.TryBuild` → `VendorLicenseEnvelopeFactory.CreateAsync` (کلید ECDSA موقت هر تست) → `LicenseEnvelopeValidator` + `SubjectEntitlementEnforcementPolicy` + `EntitlementPolicyEngine.EvaluateModuleV3` + `LicenseRevisionRules`.

## سناریوها
- Dedicated: پذیرش، ماژول مجاز/غیرمجاز، شرکت بیگانه رد؛ بعد از پایان پشتیبانی همچنان `Valid`.
- رد در حالت enforcement خاموش یا Mode اشتباه (`DeploymentModelMismatch`).
- دست‌کاری: `signature_invalid`، `kid_unknown`، `evaluation_invalid`.
- قرارداد نامعتبر ولی امضاشده: FormatVersion=99، ماژول خریداری‌نشده، JSON غیرکانونی.
- Vendor ماژول خریداری‌نشده را Normalize نمی‌کند.
- Cloud: انقضای مستقل هر ماژول، پایان قرارداد `Restricted`، رد قبل از شروع اعتبار.
- Replay/Downgrade/تغییر هویت با `LicenseRevisionRules` و کنترل مثبت (Sequence+1).
- `VendorV3IssuanceGate` همچنان `customer_enforcement_not_ready`.

## اثبات‌نشده (صریح)
- Import روی Customer Host با دیتابیس و Restart (در PR جدا انجام می‌شود).
- بازآزمایی v1/v2 از همین مسیر، و Scope فردی (`IndividualScopeNotSupported`، OD-31/D-141).
- Windows CNG و TPM سخت‌افزاری.

## تست
طرف Customer در این PR فقط در حافظه است. تست‌های جدید در CI (`build-and-test`) اجرا می‌شوند؛ اجرای کامل `Vendor.Host.Tests` در محیط محلی بدون پیکربندی دیتابیس Vendor شکست‌های نامرتبط دارد و مرجع، CI است.

## ریسک
تست‌محور؛ بدون تغییر کد تولیدی.

## یادداشت اصلاح
در نسخهٔ اول این PR، `docs/WORK_LOG.md` و این handoff به‌اشتباه خالی Commit شده بودند؛ در Commit بعدی بازیابی شدند (WORK_LOG از `main` به‌علاوهٔ ورودی جدید).
