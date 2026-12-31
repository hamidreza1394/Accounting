# تحویل وظیفه — ISSUE-1083-universal-ai-implementation-roadmap

- **Issue:** [#1083](https://github.com/hamidreza1394/Accounting/issues/1083)
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-30
- **وضعیت:** مستندات Roadmap آماده بازبینی؛ همه تصمیم‌های فنی اجرایی همچنان Proposed هستند.

## هدف و معیارهای پذیرش
- [x] تعریف مرز Universal AI Core و Host Connector.
- [x] تعریف مفهومی قرارداد Provider، Tool و پاسخ ساخت‌یافته.
- [x] تعیین فازها، وابستگی‌ها، PRهای کوچک و معیار عبور.
- [x] ثبت محدودیت‌های API رایگان و عدم انتخاب Provider نهایی.
- [x] تعیین گیت‌های امنیت، حریم داده، tenant isolation و تست.
- [x] تفکیک Roadmap از مجوز پیاده‌سازی و فعال‌سازی Provider.
- [ ] بازبینی مالک و CI مربوط به PR — در انتظار.

## خلاصه تغییرات
- سند `docs/AI_ASSISTANT_IMPLEMENTATION_ROADMAP.md` افزوده شد.
- سند مادر معماری از نظر شماره‌گذاری عنوان بخش وضعیت اصلاح شد؛ پاراگراف وضعیت نهاییِ قرارگرفته در میانه سند نیز طبق نکته CodeAnt حذف شد و وضعیت نهایی در بخش 33 متمرکز است.
- INDEX، WORK_LOG و handoff به‌روزرسانی شدند.
- PR معماری #1081 به Issue #1083 ارجاع داده شد.

## فایل‌های تغییرکرده
- `docs/AI_ASSISTANT_IMPLEMENTATION_ROADMAP.md`
- `docs/AI_ASSISTANT_ARCHITECTURE.md`
- `docs/INDEX.md`
- `docs/WORK_LOG.md`
- `docs/handoffs/ISSUE-1083-universal-ai-implementation-roadmap.md`

## تصمیم‌های فنی
- تصمیم Accepted جدید ثبت نشد.
- اجرای فاز اول فنی باید با قراردادهای Provider-neutral و Fake Provider/Host شروع شود.
- هیچ Provider، API Key، package، endpoint اجرایی، Schema یا Migration در این Issue اضافه نمی‌شود.
- مدل‌های GLM، Qwen و DeepSeek فقط نامزد benchmark هستند؛ free tier و شرایط داده باید در زمان انتخاب مجدداً بررسی شوند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه | توضیح |
|---|---|---|
| بررسی AGENTS.md و اسناد پایه | انجام شد | ترتیب منابع حقیقت و محدودیت‌های مخزن بررسی شد. |
| بررسی PR #1081 و وضعیت شاخه | انجام شد | PR باز است؛ Mergeability در زمان بررسی true بود. |
| Build / Test | اجرا نشده | تغییرات مستنداتی هستند؛ CI PR باید بررسی شود. |
| git diff --check | اجرا نشده | تغییرات از GitHub Contents API ثبت می‌شوند؛ بررسی محلی در این محیط انجام نشده است. |

## امنیت، داده و سازگاری
- هیچ کد اجرایی، API، Schema، Migration، package، Secret یا تنظیم عملیاتی تغییر نکرد.
- هیچ داده واقعی مشتری به Provider ارسال نشد.
- دسترسی AI به SQL/OS/filesystem و اجرای آزاد شبکه‌ای ممنوع باقی می‌ماند.

## ریسک‌ها و کارهای باقی‌مانده
- انتخاب Provider نیازمند ارزیابی تازهٔ قیمت، سهمیه، منطقه، retention و شرایط تجاری است.
- محل دقیق پروژه و interfaceها در فاز 1 با ممیزی کد و جهت وابستگی تعیین می‌شود.
- persistence مکالمات و سیاست retention قبل از هر Schema جدید با امکانات موجود تطبیق داده شود.
- پس از تصویب Roadmap، فاز 1 فنی به Issue/PR کوچک مستقل تبدیل شود.

## شناسه‌های Git
- **Branch:** `docs/universal-ai-agent-architecture`
- **PR:** [#1081](https://github.com/hamidreza1394/Accounting/pull/1081)




## تکمیل بازبینی PR #1081 — 2026-12-30
- چهار یافته بازبینی مستندات بررسی شد.
- سیاست مقصد شبکه در سند مادر و Roadmap تفکیک شد: مقصدهای عمومی همچنان allowlist و deny-by-default هستند؛ Private Inference فقط از مسیر ثبت جداگانه و تأیید صریح مدیر، با محدودیت host/port/IP، DNS validation و pinning، منع redirect، TLS معتبر و عدم اختیار مدل برای انتخاب مقصد مجاز است.
- فاز 7 به تحلیل مکالمه‌ای متنی محدود شد تا وابستگی صوتی پیش از STT/TTS ایجاد نشود؛ پرسش صوتی به فاز 8 منتقل شد.
- برای فازهای 7، 8 و 9 وابستگی/شرط ورود و معیارهای خروج قابل آزمون، از جمله تست‌های امنیتی و جداسازی، افزوده شد.
- INDEX برای Roadmap تکمیل شد. هیچ کد اجرایی، Provider، endpoint، package، Secret، Schema یا Migration اضافه نشد.
- اعتبارسنجی محلی git diff --check اجرا نشده است؛ CI جدید و بازبینی مجدد باید روی Commit نهایی بررسی شوند. هیچ Merge انجام نشده است.

## تکمیل دامنه — موتور اتصال عمومی API (2026-12-30)
- به درخواست مالک محصول، سند مادر معماری بخش 32.6 و Roadmap بخش 3.5 با الزام Universal API Integration Engine تکمیل شدند.
- دامنه شامل AI Providerها، STT/TTS/OCR و پردازش سند، بانک/پرداخت، پیامک/ایمیل، ERP/CRM، سرویس‌های دولتی و APIهای اختصاصی مشتری است.
- قراردادها باید Connection Registry، Adapterهای نسخه‌دار، Authentication Handler، Request/Response Mapping، Capability Registry، تست اتصال، diagnostics، usage/cost و fallback سیاست‌محور را پوشش دهند.
- API ناشناخته بدون Adapter/قرارداد و تست معتبر خودکار پشتیبانی‌شده نیست. مقصد شبکه آزاد نیست؛ allowlist، ضد SSRF، TLS، Secret Store، rate limit، timeout و سیاست انتقال داده الزامی‌اند.
- این ثبت، تصمیم نیازمندی محصول است؛ انتخاب تکنولوژی، ساخت Adapter واقعی، UI مدیریت اتصال و فعال‌سازی Provider هنوز نیازمند طراحی/PR مستقل است.


## تثبیت تجربه دوگانه دستیار — 2026-12-30
- تصمیم مالک درباره دستیار سراسری و دستیار زمینه‌ای داخل فرم صریحاً در بخش 5.1 سند مادر ثبت شد.
- هر دو تجربه از Core، Orchestration، Context Engine، Tool Catalog، Security Gateway و قرارداد مکالمه مشترک استفاده می‌کنند؛ صفحه اختصاصی فقط فضای تکمیلی تاریخچه و نتایج است.
- Roadmap فاز 6 اکنون نقطه ورود داخل فرم، diff تغییرات، جلوگیری از نشت Form Context، و تست‌های مجوز/تأیید/Idempotency را به‌عنوان معیار پذیرش دارد.
- این تغییر مستنداتی است و قابلیت اجرایی ایجاد نمی‌کند.
