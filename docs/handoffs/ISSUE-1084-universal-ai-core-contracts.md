# تحویل وظیفه — ISSUE-1084-universal-ai-core-contracts

- **Issue:** https://github.com/hamidreza1394/Accounting/issues/1084
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-30
- **وضعیت:** اصلاح نظرهای CodeRabbit و CodeAnt انجام شد؛ منتظر CI تازه و بازبینی مجدد

## هدف و معیارهای پذیرش
- [x] محل مستقل Core با شواهد معماری مخزن انتخاب شد؛ بدون وابستگی به Host/Domain/EF/Provider.
- [x] قراردادهای Provider، Host Context، Form Context، Tool Catalog/Executor و Registered API تعریف شد.
- [x] قرارداد API فاقد URL/Host/Port دلخواه است.
- [x] Provider Registry و بررسی capabilityها اضافه شد.
- [x] Fake Provider، Fake Host و Fake API Adapter و تست‌های مرزی اضافه شدند.
- [ ] Build و تست کامل با CI سبز و بازبینی شوند.
- [x] Migration، endpoint، Provider واقعی، API Key و package جدید اضافه نشد.
- [x] مستندات و WORK_LOG به‌روز شدند.

## خلاصه تغییرات
- پروژه مستقل Ai.Core و تست مستقل Ai.Core.Tests به Solution اضافه شدند.
- Provider-neutral request/response، capability registry و error metadata تعریف شد.
- Host context از scope سمت سرور، مستقل از ورودی مدل، قراردادگذاری شد.
- Form Context به snapshot پالایش‌شده فرم و field metadata محدود شد.
- Tool contracts شامل capability و الزام تأیید صریح برای Commit هستند.
- External API فقط با شناسه اتصال/عملیات ثبت‌شده تعریف شد؛ مقصد شبکه در قرارداد وجود ندارد.
- قرارداد Provider از محل استقرار مستقل است؛ SaaS، سرور inference اختصاصی (OpenAI-compatible یا پروتکل اختصاصی) و runtime محلی بدون تغییر Core قابل پشتیبانی‌اند. مقصد و secret فقط در Host پیکربندی می‌شوند.
- اعتبارسنجی Form Context، HostExecutionContext، Tool Definition و JSON Schemaهای operation اضافه شد.
- خطاهای Provider با AiProviderException و AiFailure تایپ‌شده به caller منتقل می‌شوند؛ cancellation همچنان OperationCanceledException است.
- Registry از snapshot تغییرناپذیر capabilityها استفاده می‌کند و اعتبارسنجی فرم عناصر نامعتبر در لیست‌ها را رد می‌کند.
- CI test shard اکنون پروژه Ai.Core.Tests را اجرا و TRX آن را در identity baseline ثبت می‌کند.

## فایل‌های مهم تغییرکرده
- Ai.Core/** — هسته و قراردادهای مستقل
- tests/Ai.Core.Tests/** — Fakeها و تست‌های واحد
- Template.sln — ثبت دو پروژه
- docs/AI_CORE_CONTRACTS.md, docs/ARCHITECTURE.md, docs/INDEX.md, docs/WORK_LOG.md — مستندات و handoff

## تصمیم‌های فنی
- Core پروژه‌ای مستقل است؛ فعلاً Server آن را reference نمی‌کند تا اتصال Host/DI در برش بعد و پس از تثبیت قراردادها انجام شود.
- هیچ SDK یا NuGet جدیدی اضافه نشد؛ از قابلیت‌های BCL استفاده شده است.
- Host موظف است هنگام اجرای واقعی Tool و API scope/permission/destination را دوباره بررسی کند؛ interface به‌تنهایی مجوز محسوب نمی‌شود.

## بررسی و آزمون

- Build اولیه روی commit `8183813` شکست خورد: ابهام نام `HostExecutionContext` بین نوع فرانو و `System.Threading`. با alias صریح در قرارداد Tool، Validator و تست‌ها اصلاح شد.
- Semgrep روی commit قبلی موفق بود؛ .NET CI آن commit پیش از پایان لغو شد.
- پس از اصلاح assertion دقیق null PermissionCodes، HEAD فعلی `5a23b67` است؛ هنوز CI تازه‌ای برای این HEAD ثبت نشده، بنابراین Build/Test نهایی تأیید نشده و این PR آماده Merge نیست.
- همه inline review threadها resolve شده‌اند؛ بازبینی مجدد CodeAnt برای HEAD فعلی درخواست شده است.


| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| ممیزی ساختار و پروژه‌ها از GitHub | انجام شد | Application اسکلت است؛ Server composition root؛ Licensing.Contracts نمونه پروژه مستقل |
| dotnet restore Template.sln | اجرا نشده | CI باید اجرا کند |
| dotnet build Template.sln --no-restore -c Release | اجرا نشده | CI باید اجرا کند |
| dotnet test Template.sln --no-build -c Release | اجرا نشده | CI باید اجرا کند |
| git diff --check | اجرا نشده | دسترسی این نشست به working tree محلی وجود ندارد |

## امنیت، داده و سازگاری
- هیچ داده‌ای به Provider بیرونی ارسال نمی‌شود.
- هیچ اتصال HTTP یا endpoint آزاد ایجاد نشده است.
- Tenant/Company/Period/Permission فقط از Host معتبر باید resolve شوند.
- Form Context باید پیش از ارائه به مدل پالایش شود.
- Tool و API operation در Host نیازمند authorization و schema validation مجدد هستند.
- هیچ Migration، جدول یا داده‌ای تغییر نکرد.

## ریسک‌ها و کارهای باقی‌مانده
- تست‌ها و Build هنوز توسط CI تأیید نشده‌اند.
- اتصال واقعی Host، DI، Provider registry از Configuration و adapterهای اجرایی در برش‌های بعد انجام می‌شود.
- پیاده‌سازی JSON Schema validator در Host و سیاست DNS/TLS/allowlist در Adapter واقعی خارج از این Issue است.

## شناسه‌های Git
- **Branch:** feature/1084-universal-ai-core-contracts
- **Commit head:** با هر اصلاح CI در PR قابل پیگیری است.
- **Pull Request:** https://github.com/hamidreza1394/Accounting/pull/1088 (Ready for review؛ هنوز merge نشده)
