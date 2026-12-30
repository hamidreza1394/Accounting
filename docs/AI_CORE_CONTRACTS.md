# قراردادهای هسته مستقل دستیار هوشمند — Issue #1084

**وضعیت:** پیاده‌سازی اولیه در شاخه مستقل؛ تا موفقیت CI و بازبینی، Verified محسوب نمی‌شود.

## مرز پروژه

Ai.Core/Ai.Core.csproj کتابخانه‌ای مستقل با هدف net10.0 است. در این برش هیچ ProjectReference یا PackageReference ندارد و به Server، Domain، EF Core، Vendor یا SDK ارائه‌دهنده مدل وابسته نیست. Host هنوز آن را مصرف نمی‌کند؛ اتصال DI و Adapter میزبان در گام بعد، پس از تثبیت قراردادها انجام می‌شود.

## قراردادها

| حوزه | قرارداد | مسئولیت و مرز اعتماد |
|---|---|---|
| Provider | IAiProvider, AiProviderRequest/Response, AiProviderDescriptor, AiProviderException | پیام و capability مستقل از شرکت/مدل؛ خطاهای Provider با AiFailure تایپ‌شده و قابل بررسی منتقل می‌شوند؛ CancellationToken جداگانه رعایت می‌شود. |
| Registry | AiProviderRegistry | فقط Providerهای ثبت‌شده در composition مورد اعتماد؛ ID تکراری رد و capabilityهای لازم بررسی می‌شوند. |
| Host | IHostContextConnector, HostExecutionContext | هویت و scope از Host سمت سرور؛ ValidateHostExecutionContext شناسه‌های الزامی، سازگاری Company/Period و PermissionCodes را بررسی می‌کند. مدل/کلاینت نمی‌تواند این مقادیر را تعیین کند. |
| Form | FormContext, FormFieldContext | metadata و مقادیر پالایش‌شده مجاز؛ Field ID تکراری، نسخه نامعتبر و مقدار خارج از AllowedValues رد می‌شوند. |
| Tools | IAiToolCatalog, IAiToolExecutor, AiToolDefinition | ابزارهای ثبت‌شده با JSON Schema؛ اجرای واقعی نیازمند بررسی مجدد scope و permission در Host است. ابزار Commit باید صریحاً تأیید کاربر بخواهد. |
| External API | IRegisteredApiAdapter, RegisteredApiOperation | فقط ConnectionId/OperationId ثبت‌شده و Schemaها؛ URL/Host/Port دلخواه در قرارداد وجود ندارد. |

## اصول امنیتی اجرایی

- HostExecutionContext باید در Host از هویت احراز‌شده و سرویس‌های مجوز سمت سرور ساخته شود؛ هرگز از پارامترهای مدل ساخته نشود. پیش از مصرف، ValidateHostExecutionContext شناسه Tenant/User، وابستگی FiscalPeriod به Company و خالی نبودن PermissionCodes را کنترل می‌کند.
- FormContext داده ورودی غیرقابل اعتماد از Browser را مستقیم عبور نمی‌دهد؛ Host باید فیلدهای مجاز، مقدار جاری و قواعد قابل نمایش را پالایش کند و داده حساس را حذف کند.
- IAiToolExecutor یک مرز قراردادی است، نه مجوز اجرای آزاد. Host باید ToolId را در کاتالوگ مورد اعتماد resolve و schema، مجوز، Tenant/Company/Period، وضعیت دوره و تأیید لازم را هنگام اجرا دوباره بررسی کند.
- Adapter API نباید مقصد شبکه را از Prompt یا JSON مدل بگیرد. ConnectionId و OperationId باید در Registry مدیریتی resolve شوند و سیاست مقصد/TLS/DNS/Schema در Host اعمال شود.
- پاسخ Provider و API خارجی داده غیرقابل اعتماد است؛ پیش از استفاده یا نمایش باید از نظر اندازه، قالب و محتوای مجاز اعتبارسنجی شود.
- Timeout و CancellationToken باید در پیاده‌سازی‌های I/O واقعی رعایت شوند؛ این پروژه در حال حاضر هیچ I/O شبکه‌ای انجام نمی‌دهد.

## تست‌ها

tests/Ai.Core.Tests Fake Provider، Fake Host و Fake API Adapter را برای آزمون قطعی بدون اینترنت، API Key یا دیتابیس نگه می‌دارد. تست‌ها انتخاب Provider و capability، ID تکراری، cancellation، انتقال AiFailure تایپ‌شده، اعتبارسنجی scope میزبان، snapshot فرم، جلوگیری از Commit بدون تأیید، اعتبارسنجی Schema و نبود فیلد مقصد دلخواه را پوشش می‌دهند.

فرمان‌های مرجع:
```bash
dotnet restore Template.sln
dotnet build Template.sln --no-restore --configuration Release
dotnet test Template.sln --no-build --configuration Release
git diff --check
```

این فرمان‌ها در محیط فعلی اجرا نشده‌اند؛ فقط نتیجه واقعی CI می‌تواند وضعیت Build/Test را تأیید کند.

## خارج از این برش

Provider واقعی، API Key، HTTP Client، URL دلخواه، اتصال به Server/DI، endpoint مکالمه، persistence/history، UI سراسری یا داخل فرم، RAG، صوت، OCR، ابزار مالی، داشبورد و Migration.
