# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-completion-master-plan

- **Issue:** UNNUMBERED — ممیزی و برنامهٔ تکمیل Vendor
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-02
- **وضعیت:** تکمیل مستنداتی؛ CI پس از اصلاح در انتظار

## هدف و معیارهای پذیرش
- [x] هم‌راستاسازی برنامه با دامنه واقعی D-055 و D-107 برای امضای offline-revocation.
- [x] اصلاح معیار Stage 1 تا Skipهای مورد انتظار پلتفرمی با Skip غیرمنتظره اشتباه نشوند.
- [x] ثبت handoff و Work Log.
- [ ] تأیید Check Runهای commit اصلاحی.

## خلاصه تغییرات
- بخش #214 اکنون الزام HSM واقعی/PKCS#11 برای امضای Production snapshot ابطال آفلاین را از مسیر CNG نرم‌افزاری D-107 جدا می‌کند.
- کلید offline-revocation باید purpose، KeyId، private-key object و trust set مستقل داشته باشد؛ Key Ceremony دو custodian، sign-only ACL، rotation، recovery و آزمون واقعی لازم‌اند.
- Stage 1 به‌جای «هیچ تستی Skip نشده» می‌گوید صفر شکست غیرمنتظره؛ SQL Server/SoftHSM در Vendor CI، CNG/Setup HTTP در Windows و checkpoint lock در Ubuntu/Windows باید در jobهای مربوط پوشش داده شوند. CI برای envهای الزامی با FARANO_REQUIRE_* باید fail-closed باشد.

## فایل‌های مهم تغییرکرده
- `docs/VENDOR_COMPLETION_MASTER_PLAN.md` — اصلاح D-055/D-107 و Stage 1.
- `docs/INDEX.md` — فهرست handoff.
- `docs/WORK_LOG.md` — ثبت بازبینی.
- `docs/handoffs/ISSUE-UNNUMBERED-vendor-completion-master-plan.md` — این تحویل.

## تصمیم‌های فنی
- ADR جدیدی ایجاد نشد و هیچ تصمیم مالک تغییر نکرد.
- D-107 فقط LicenseEnvelope و Provisioning/Amendment مرکزی Vendor را به CNG SoftwareProtected مجاز می‌کند؛ الزام HSM مستقل D-055 برای offline-revocation باقی است.
- هیچ HSM provider، مدل سخت‌افزار، credential یا key واقعی انتخاب/فعال نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| Build/Test | اجرا نشده | فقط مستندات تغییر کردند. |
| CI روی PR #865 | در انتظار اجرای مجدد | باید Check Runهای HEAD اصلاحی بررسی شوند. |
| `git diff --check` | اجرا نشده | تغییر از طریق Git tree API ساخته می‌شود؛ CI و diff نهایی پس از commit بررسی می‌شود. |

## امنیت، داده و سازگاری
- هیچ private key، PIN، credential، secret، Customer DB یا Migration تغییر نکرد.
- هیچ Gate امضا یا Provisioning باز نشده است.
- هیچ Customer consumer یا `Server/**` تغییر نکرد.

## ریسک‌ها و کارهای باقی‌مانده
- HSM واقعی و اجرای Ceremony برای offline-revocation نیازمند انتخاب/تأمین و دسترسی عملیاتی مالک است.
- آزمون end-to-end Customer revocation مصرف‌کننده در #235/#364 مستقل باقی می‌ماند.
- CI جدید باید پس از commit تکمیل شود.

## شناسه‌های Git
- **Branch:** `docs/vendor-completion-master-plan`
- **Commit:** پس از ثبت commit درج می‌شود.
- **Pull Request:** [#865](https://github.com/hamidreza1394/Accounting/pull/865)