# تحویل وظیفه — ISSUE-1089-ai-assistant-architecture

- **Issue:** [#1089](https://github.com/hamidreza1394/Accounting/issues/1089)
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-30
- **وضعیت:** محتوای فنی در PR #1081 با سند مادر و Roadmap تجمیع شده است.

## هدف و معیارهای پذیرش
- [x] ثبت معماری دستیار سراسری و زمینه‌مند به‌عنوان یک موتور مشترک.
- [x] ثبت Provider agnostic و مسیر Self-hosted آینده بدون قفل‌شدن به Provider.
- [x] تفکیک RAG، Tool Calling و مسیر قطعی دامنه.
- [x] ثبت امنیت Tenant/Company/FiscalPeriod، Form Patch، Preview/Confirm/Commit و Golden Tests.
- [x] تفکیک تصمیم Proposed از پیاده‌سازی.

## خلاصه تغییرات
- سند معماری جامع دستیار هوشمند اضافه شد.
- D-200 تا D-206 به‌صورت Proposed و D-207 (موتور داخلی در Modular Monolith) به‌صورت Accepted / NotImplemented ثبت شدند.
- فهرست مستندات و Work Log به‌روزرسانی شد.
- هیچ کد محصول یا Schema تغییر نکرد.

## فایل‌های مهم تغییرکرده
- `docs/AI_ASSISTANT_CORE_DESIGN.md` — سند معماری.
- `docs/DECISIONS.md` — تصمیم‌های پیشنهادی D-200..D-206 و تصمیم پذیرفته‌شدهٔ D-207.
- `docs/INDEX.md` — فهرست سند.
- `docs/WORK_LOG.md` — ثبت تحویل.

## تصمیم‌های فنی
- یک موتور مشترک برای دستیار سراسری و زمینه‌مند.
- تخصص در Domain Intelligence، نه Fine-Tuning اجباری.
- Toolها فقط از Application/Domain Services؛ بدون دسترسی مستقیم مدل به دیتابیس.
- مسیر AI و مسیر قطعی فرانو مستقل می‌مانند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| بازبینی فایل‌ها و محتوای مستندات در GitHub | انجام شد | فقط مستندات |
| Build / Test | اجرا نشده | تغییر اجرایی وجود ندارد |
| CI | در انتظار PR | هنوز نتیجه‌ای ادعا نمی‌شود |

## امنیت، داده و سازگاری
- هیچ داده یا کد اجرایی تغییر نکرد.
- Scope و مجوزها در طراحی فقط سمت سرور معتبرند.
- مستندات، پیاده‌سازی فعلی را ادعا نمی‌کنند.

## ریسک‌ها و کارهای باقی‌مانده
- ممیزی واقعی مخزن برای شناسایی سرویس‌ها و ساختارهای قابل استفاده باید پیش از PR پیاده‌سازی انجام شود.
- D-200..D-206 تا تأیید مالک Proposed باقی می‌مانند.

## شناسه‌های Git
- Branch: `docs/issue-1089-ai-assistant-architecture`
- Commit: `20e817b7f3671a6ed9b9164e56f26336145ad80d` (historical snapshot; پیش از تکمیل D-207)
- Pull Request: [#1081](https://github.com/hamidreza1394/Accounting/pull/1081) (نسخهٔ تجمیع‌شده)
