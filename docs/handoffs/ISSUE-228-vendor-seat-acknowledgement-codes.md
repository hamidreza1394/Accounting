# تحویل وظیفه — ISSUE-228-vendor-seat-acknowledgement-codes

- **Issue:** https://github.com/hamidreza1394/Accounting/issues/228
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-03
- **وضعیت:** پیاده‌سازی ثبت شد؛ CI روی HEAD نهایی در انتظار است (`Not Verified`).

## هدف و معیارهای پذیرش
- [x] Vendor چهار کد پایدار رد Seat را فقط در ACK امضاشدهٔ `Rejected` بپذیرد.
- [x] کدهای موقت/عملیاتی که نباید Failure نهایی شوند رد شوند.
- [x] تست واحد مثبت و منفی افزوده شود.
- [x] مستندات Security، Project Status، Work Log و Index به‌روز شوند.
- [ ] تست Vendor و CI روی HEAD نهایی موفق شود.
- [ ] پس از Merge، CI روی main تأیید شود.

## خلاصه تغییرات
چهار کد `seat_license_not_active`، `seat_company_not_provisioned`، `seat_entitlement_missing` و `seat_capacity_exceeded` به allow-list محدود Vendor اضافه شدند. `seat_lock_unavailable` به‌عنوان وضعیت retryable و `provisioning_seat_enforcement_unavailable` به‌عنوان خطای پیکربندی/503 عمداً رد می‌شوند؛ این دو نباید در ACK به Failure نهایی تبدیل شوند.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Authorization/ProvisioningAcknowledgementStateRules.cs` — allow-list چهار کد ثابت جدید.
- `tests/Vendor.Host.Tests/ProvisioningAcknowledgementStateRulesTests.cs` — چهار مورد مثبت و دو مورد منفی.
- `docs/SECURITY.md`، `docs/PROJECT_STATUS.md`، `docs/WORK_LOG.md`، `docs/INDEX.md` — مرز امنیتی و وضعیت.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ allow-list محلی Vendor با کدهای ثابت D-132 هم‌تراز شد.
- امضای معتبر به‌تنهایی اجازهٔ ذخیرهٔ ErrorCode دلخواه را نمی‌دهد.
- این تغییر Gate صدور v5 یا `CustomerConsumerReady` را فعال نمی‌کند.
- هیچ تغییری در `Server/**`، Customer DB، Migration، signer یا trust store انجام نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| تست محلی .NET | اجرا نشده | محیط این اجرا checkout/SDK محلی در اختیار نداشت. |
| `ProvisioningAcknowledgementStateRulesTests` | در انتظار CI | چهار کد جدید مجاز و دو کد غیرنهایی نامجاز. |
| Vendor CI / .NET CI / Semgrep | در انتظار CI | باید روی SHA نهایی PR بررسی شود. |
| `git diff --check` | اجرا نشده | تغییرات از GitHub Contents API ثبت شدند؛ ادعای اجرای محلی نمی‌شود. |

## امنیت، داده و سازگاری
- فقط کدهای ثابت و غیرحساس در FailureCode ذخیره می‌شوند؛ متن آزاد، PII و diagnostics همچنان رد می‌شوند.
- `seat_lock_unavailable` باید retry شود و `provisioning_seat_enforcement_unavailable` خطای 503 است؛ هیچ‌کدام ACK نهایی نیستند.
- هیچ secret، کلید خصوصی، رمز یا connection string افزوده نشده است.

## ریسک‌ها و کارهای باقی‌مانده
- این PR به‌تنهایی اثبات نمی‌کند که Customer مسیر ACK امضاشده را برای Seat Enforcement تولید/ارسال می‌کند؛ آن مسیر باید پس از Merge مستقل #880 و تست end-to-end هماهنگ شود.
- #880 تغییر Customer/Server مستقلی است و در این PR Vendor ادغام یا دستکاری نشده است.
- Gate v5 همچنان fail-closed و خاموش می‌ماند.

## شناسه‌های Git
- **Branch:** `fix/vendor-seat-acknowledgement-codes`
- **Base:** `main@88906551ef98df271a36c3b0ab3305181c4a3bdc`
- **Pull Request:** پس از ثبت شاخه ایجاد می‌شود.
