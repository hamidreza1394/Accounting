# Handoff — طراحی عملیات بندری و لجستیک Trade

- **Issue:** #855
- **Branch:** `docs/trade-port-operations-logistics`
- **Base:** `main@8e3368713bde164c3bbf906cb6aed8def1ede8e5`
- **Status:** فقط مستندات طراحی؛ بدون تغییر کد/Schema/Migration/API/UI
- **Design:** [PORT_OPERATIONS_LOGISTICS_DESIGN.md](../PORT_OPERATIONS_LOGISTICS_DESIGN.md)

## هدف
ممیزی read-only معماری Trade و تبدیل تصمیم‌های مالک و اسناد تعرفه ارسالی به طرح مرحله‌بندی‌شده برای زیرسیستم عملیات بندری و لجستیک.

## فایل‌های بررسی‌شده

### دستورالعمل و معماری
- `AGENTS.md`
- `docs/INDEX.md`
- `docs/PROJECT_STATUS.md`
- `docs/ROADMAP.md`
- `docs/ARCHITECTURE.md`
- `docs/DECISIONS.md`
- `docs/TRADE_MODULE.md`
- `docs/TRADE_STATUS_MATRIX.md`
- `docs/TRADE_S3_READINESS.md`
- `docs/TRADE_OPEN_DECISIONS.md`
- `docs/TRADE_TENANT_COMPANY_AUDIT.md`
- `docs/FISCAL_PERIOD_DATA_MODEL.md`
- `docs/SECURITY.md`
- `docs/DATABASE.md`
- `docs/TESTING.md`

### Source
- `Modules/Trade/Trade.Domain/Common/TradeEntity.cs`
- `Modules/Trade/Trade.Domain/ImportCases/ImportCase.cs`
- `Modules/Trade/Trade.Domain/Proformas/Proforma.cs`
- `Modules/Trade/Trade.Domain/OrderRegistrations/OrderRegistration.cs`
- `Modules/Trade/Trade.Infrastructure/Persistence/TradeDbContext.cs`
- `Server/Infrastructure/Trade/TradeAuthorizationAdapter.cs`
- `Server/Api/Trade/TradeEndpoints.cs`

### فایل‌های آرشیو
- `تعرفه انبار داری _۱.pdf`
- `تعرفه انبارداری _۲.pdf`
- `نامه ۲۰۰درصد جرایم.pdf`
- `تعرفه باربری.pdf`
- `تعرفه باربری (1).pdf` (نسخه تکراری)
- `تعرفه خنکاری.pdf`
- `تجهیزات.pdf`
- `تعرفه های جدید.pdf` (۱۶ صفحه)

## یافته‌های اصلی
1. Trade یک Modular Monolith با Domain/Application/Infrastructure مستقل است؛ زیرسیستم جدید باید در همین Bounded Context بماند.
2. TradeDbContext و Migration Host وجود دارند؛ اما قابلیت عملیاتی هزینه بندری و مدل‌های پایدار پرونده/Shipment/Cost وجود ندارند.
3. ImportCase/Proforma/OrderRegistration فعلاً Domain خالص‌اند و FiscalPeriod ندارند.
4. Party/Product در Persistence از قرارداد legacy استفاده می‌کنند: TradeEntity.TenantId در عمل Company.Id است؛ تفکیک واقعی Tenant/Company طبق D-120 و ترتیب Core سپس Trade طبق D-121 هنوز اجرا نشده است.
5. Trade entitlement در وضعیت ثبت‌شده fail-closed است؛ Production gate باید قبل از دسترسی عملیاتی حل شود.
6. تعرفه انبارداری دو سند با ۸۰٪ و نامه بعدی با عبارت ۲۰۰٪ دارد؛ تفسیر ۲۰۰٪ باز است.
7. تعرفه تجهیزات مورخ ۱۴۰۵/۰۱/۱۸ فقط برای محدوده منطقه ویژه اقتصادی بندر نوشهر است.
8. تعرفه باربری و خنکاری چند قاعده شرطی دارند؛ Ruleها نباید در یک ضریب عمومی ادغام شوند.

## تغییرات واقعی این handoff
- فقط سند طراحی و ارجاع‌های مستنداتی این Issue در شاخه کاری اضافه می‌شوند.
- هیچ کد محصول، Entity پایدار، EF mapping، Migration، Schema، API، UI یا دیتابیس تغییر نکرده است.
- هیچ تعرفه‌ای به‌صورت نرخ تأییدشده و قابل اجرا در بانک داده وارد نشده است.

## تست و اعتبارسنجی
- Source/docs: خواندن از GitHub default branch و تطبیق با مسیرها و SHAهای برگشتی.
- اسناد تعرفه: بررسی بصری صفحات اصلی PDF اسکن‌شده؛ pdftotext برای صفحات اسکن‌شده متن قابل استفاده تولید نکرد.
- Build/Test/SQL Server: اجرا نشد؛ این کار مستنداتی است و کد محصول تغییر نکرده است.

## ریسک‌ها و موارد باز
- تفسیر ۲۰۰٪، تاریخ/دامنه تعرفه‌های ۱۶ صفحه‌ای و چند Rule خنکاری باید با سند/مرجع رسمی تأیید شوند.
- گیت‌های S3-0 و Tenant/Company، entitlement و مدل Shipment مانع شروع Persistence عملیاتی‌اند.
- این handoff به‌تنهایی مجوز S2 یا Migration نیست.

## گام بعدی
بازبینی مالک محصول روی مدل مفهومی و ابهام‌های بخش ۱۶ سند طراحی؛ سپس ایجاد Issueهای P0/P1 مستقل پس از تصمیم‌گیری.


## تصمیم تکمیلی مالک — ضریب تعدیل دستی تعرفه

مالک محصول قابلیت ضریب تعدیل دستی را تأیید کرد. شرح کامل در §16.2 سند اصلی ثبت شده است. خلاصه قرارداد: سه سطح (تعرفه/نسخه، خدمت+گروه کالا، ردیف عملیات)، پیش‌فرض ۱٫۰۰، انتخاب یک ضریب مؤثر با اولویت سطح خاص‌تر و بدون ضرب ضمنی سطوح، دامنه Company و تاریخ اعتبار، علت/مستند، Maker/Checker، Audit و Snapshot محاسبات. ضریب دستی نرخ رسمی را بازنویسی نمی‌کند و ابهام مقرراتی ۲۰۰٪ را حل نمی‌کند. این تصمیم فقط مستنداتی است و Gateهای P0 را باز نمی‌کند.


## تکمیل بازبینی طراحی

- قرارداد API در سند اصلی §12.1 اضافه شد؛ عملیات محاسبه، تعرفه/ضریب، صورتحساب، تطبیق، تصمیم مغایرت، تخصیص و نمای هزینه پرونده دارای ورودی/خروجی و مرز مجوز هستند.
- ردیف‌های سند اصلی در `docs/INDEX.md` داخل جدول Markdown معتبر قرار گرفتند.
- این اصلاحات مستنداتی‌اند و P0 یا مجوز پیاده‌سازی را تغییر نمی‌دهند.
