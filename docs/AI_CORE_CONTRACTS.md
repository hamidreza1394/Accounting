# قراردادهای هسته مستقل دستیار هوشمند — Issue #1084

**وضعیت:** پیاده‌سازی اولیه در شاخه مستقل؛ تا موفقیت CI و بازبینی، Verified محسوب نمی‌شود.

## مرز پروژه

Ai.Core/Ai.Core.csproj کتابخانه‌ای مستقل با هدف net10.0 است. در این برش هیچ ProjectReference یا PackageReference ندارد و به Server، Domain، EF Core، Vendor یا SDK ارائه‌دهنده مدل وابسته نیست. Host هنوز آن را مصرف نمی‌کند؛ اتصال DI و Adapter میزبان در گام بعد، پس از تثبیت قراردادها انجام می‌شود.

## قراردادها

| حوزه | قرارداد | مسئولیت و مرز اعتماد |
|---|---|---|
| Provider | IAiProvider, AiProviderRequest/Response, AiProviderDescriptor, AiProviderException | پیام و capability مستقل از شرکت/مدل؛ خطاهای Provider با AiFailure تایپ‌شده و قابل بررسی منتقل می‌شوند؛ CancellationToken جداگانه رعایت می‌شود. |
| Registry | AiProviderRegistry | فقط Providerهای ثبت‌شده در composition مورد اعتماد؛ ID تکراری رد می‌شود و capabilityها هنگام ثبت به snapshot تغییرناپذیر تبدیل می‌شوند تا تغییر مجموعه اصلی بعداً دسترسی جدیدی ایجاد نکند. |
| Host | IHostContextConnector, HostExecutionContext | هویت و scope از Host سمت سرور؛ ValidateHostExecutionContext شناسه‌های الزامی، سازگاری Company/Period و PermissionCodes را بررسی می‌کند. مدل/کلاینت نمی‌تواند این مقادیر را تعیین کند. |
| Form | FormContext, FormFieldContext | metadata و مقادیر پالایش‌شده مجاز؛ Field ID تکراری، نسخه نامعتبر، مقادیر خالی در AllowedValues/ValidationRules و مقدار خارج از AllowedValues رد می‌شوند. |
| Tools | IAiToolCatalog, IAiToolExecutor, AiToolDefinition | ابزارهای ثبت‌شده با JSON Schema؛ اجرای واقعی نیازمند بررسی مجدد scope و permission در Host است. ابزار Commit باید صریحاً تأیید کاربر بخواهد. |
| External API | IRegisteredApiAdapter, RegisteredApiOperation | فقط ConnectionId/OperationId ثبت‌شده و Schemaها؛ URL/Host/Port دلخواه در قرارداد وجود ندارد. |

## استقلال از محل استقرار مدل

قرارداد `IAiProvider` عمداً نوع استقرار یا پروتکل شبکه را در Core ثابت نمی‌کند. پیاده‌سازی‌های آینده می‌توانند به این منابع متصل شوند:

- سرویس‌های SaaS از طریق API ارائه‌دهنده؛
- سرور inference اختصاصی فرانو، معمولاً از طریق endpoint سازگار با OpenAI یا پروتکل اختصاصی؛
- runtime محلی که در همان فرایند یا روی همان سرور اجرا می‌شود.

برای استفاده از مدل اختصاصی، خرید یا مصرف API تجاری شرکت ثالث الزامی نیست. بااین‌حال اگر مدل روی سرور جدا اجرا شود، ارتباط نرم‌افزار با آن همچنان به یک transport/protocol (معمولاً HTTP داخلی) نیاز دارد؛ این ارتباط، API تجاری شخص ثالث نیست. نشانی مقصد، احراز هویت و تنظیمات اتصال فقط در Host و Secret/Configuration امن مدیریت می‌شوند و هرگز از Prompt یا خروجی مدل دریافت نمی‌شوند. تعویض بین Provider ابری و Self-Hosted نباید قراردادهای Core یا منطق حسابداری را تغییر دهد.

## اصول امنیتی اجرایی

- HostExecutionContext باید در Host از هویت احراز‌شده و سرویس‌های مجوز سمت سرور ساخته شود؛ هرگز از پارامترهای مدل ساخته نشود. پیش از مصرف، ValidateHostExecutionContext شناسه Tenant/User، وابستگی FiscalPeriod به Company و خالی نبودن PermissionCodes را کنترل می‌کند.
- FormContext داده ورودی غیرقابل اعتماد از Browser را مستقیم عبور نمی‌دهد؛ Host باید فیلدهای مجاز، مقدار جاری و قواعد قابل نمایش را پالایش کند و داده حساس را حذف کند.
- IAiToolExecutor یک مرز قراردادی است، نه مجوز اجرای آزاد. Host باید ToolId را در کاتالوگ مورد اعتماد resolve و schema، مجوز، Tenant/Company/Period، وضعیت دوره و تأیید لازم را هنگام اجرا دوباره بررسی کند.
- Adapter API نباید مقصد شبکه را از Prompt یا JSON مدل بگیرد. ConnectionId و OperationId باید در Registry مدیریتی resolve شوند و سیاست مقصد/TLS/DNS/Schema در Host اعمال شود.
- پاسخ Provider و API خارجی داده غیرقابل اعتماد است؛ پیش از استفاده یا نمایش باید از نظر اندازه، قالب و محتوای مجاز اعتبارسنجی شود.
- Timeout و CancellationToken باید در پیاده‌سازی‌های I/O واقعی رعایت شوند؛ این پروژه در حال حاضر هیچ I/O شبکه‌ای انجام نمی‌دهد.

## تست‌ها

tests/Ai.Core.Tests Fake Provider، Fake Host و Fake API Adapter را برای آزمون قطعی بدون اینترنت، API Key یا دیتابیس نگه می‌دارد. تست‌ها انتخاب Provider و capability، snapshot تغییرناپذیر capability، ID تکراری، cancellation، انتقال AiFailure تایپ‌شده، اعتبارسنجی scope میزبان و ورودی‌های لیست فرم، جلوگیری از Commit بدون تأیید، اعتبارسنجی Schema و نبود فیلد مقصد دلخواه را پوشش می‌دهند.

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
