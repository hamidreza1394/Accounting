# تحویل وظیفه — ISSUE-UNNUMBERED-trade-import-case-api-ui-2026-12-05

- **Issue:** UNNUMBERED (مأموریت مالک 2026-12-05؛ «مأموریت اجرایی Trade – مرحله S3-2»)
- **Agent/مسئول:** ZCode (agent mode)
- **تاریخ:** 2026-12-05
- **وضعیت:** انجام‌شده (Backend + UI + تست؛ بدون Migration جدید، بدون اجرای Migration روی هیچ دیتابیس، بدون Merge)

## هدف و معیارهای پذیرش
- [x] API فهرست/جزئیات/ایجاد پرونده و افزودن/اصلاح/حذف کالا روی Storeهای ادغام‌شدهٔ #884 (هیچ Persistence جدیدی نوشته نشد)
- [x] الگوی رسمی شرکت‌محور S3-1: `TradeAccessFilter` → `TradeCompanyAccessContext` → `ImportCaseService`؛ هیچ شناسهٔ Company/Tenant کلاینت معتبر فرض نشد
- [x] مجوزهای موجود `trade.form.import-case.view/create/update` با الزام اضافی view برای writeها؛ کنترل فقط سمت سرور
- [x] سقف کالا و نسخهٔ پروفایل فقط از نسخهٔ فعال پروفایل (`ITradeBusinessProfileStore.FindActiveAsync`)؛ نبود پروفایل → 409 `trade_profile_unavailable`؛ هیچ مقدار پیش‌فرض اختراع نشد (D-123 بند ۱۱، D-124 بند ۲)
- [x] Snapshot کالا از `IProductStore.FindAsync` سرور-رزولوشن؛ کالای ناموجود 400 بدون بازگشت شناسه
- [x] دلیل الزامی برای افزودن/اصلاح/حذف؛ تاریخچهٔ Append-only فقط از متدهای دامنه؛ قفل پس از ثبت‌سفارش → 409 `trade_items_locked`
- [x] `FindForUpdateAsync` + RowVersion برای همهٔ تغییرها؛ تعارض → 409 `trade_concurrency_conflict`؛ شمارهٔ تکراری → 409 `trade_import_case_number_duplicate` (پیش‌بررسی + بازندهٔ Unique Index)
- [x] CreateReplacement با انتخاب پروندهٔ مبدأ از نتایج واقعی + دلیل و مدرک الزامی؛ پروندهٔ مبدأ دست‌نخورده می‌ماند
- [x] UI سه صفحهٔ فارسی RTL با جست‌وجوی سمت‌سرور، صفحه‌بندی، حالت‌های Loading/Empty/Error/Permission و تاریخچه با `AuditTimeline`
- [x] هیچ وضعیت جدیدی برای پرونده تعریف نشد (OD-001..OD-004 باز)؛ هیچ Endpoint بستن/لغو/حذف پرونده وجود ندارد

## خلاصه تغییرات
- **Backend/Application:** `ImportCaseService` با هفت Use Case (List/Get/Create/AddItem/ReplaceItem/RemoveItem/CreateReplacement) + DTOها در `Trade.Application/ImportCases`؛ کنترل Entitlement در مرز سرویس.
- **Backend/API:** `TradeImportCaseEndpoints` شش Route زیر `/trade/import-cases*` با `RequireCompanyScopedTradePermission`؛ ثبت در `TradeEndpoints` و `Server/Program.cs`. کدهای خطای ماشین‌خوان در `detail` ProblemDetails.
- **UI:** `tradeTypes.ts` (DTOها و parserهای قراردادی)، `tradeClient.ts` (شش تابع)، `tradeErrors.ts` (نگاشت 409های تازه)، `TradeAccess.tsx` (سه hint تازه)، `importCaseValidation.ts`، `importCaseFlash.ts`، `importCaseListRefresh.ts`، سه صفحهٔ `ImportCasesPage`/`ImportCaseCreatePage`/`ImportCaseDetailPage`، سه Route و برگ منوی «پرونده‌های واردات».
- **مستندات:** بخش ۲۰ `TRADE_STATUS_MATRIX.md`، ردیف‌های `MENU_FORM_CATALOG.md`، وضعیت enforcement در `PERMISSION_CATALOG.md`، این handoff، `INDEX.md`، `WORK_LOG.md`.

## فایل‌های مهم تغییرکرده
- `Modules/Trade/Trade.Application/ImportCases/ImportCaseService.cs`، `ImportCaseDtos.cs` — جدید
- `Server/Api/Trade/TradeImportCaseEndpoints.cs` — جدید؛ `TradeEndpoints.cs`، `Server/Program.cs` — ثبت
- `ClientApp/src/features/trade/api/tradeTypes.ts`، `tradeClient.ts`، `importCaseClient.test.ts` — جدید/به‌روز
- `ClientApp/src/features/trade/lib/importCaseValidation.ts`، `importCaseFlash.ts`، `importCaseListRefresh.ts` — جدید؛ `tradeErrors.ts`، `tradeFixtures.ts` — به‌روز
- `ClientApp/src/features/trade/pages/ImportCasesPage.tsx`، `ImportCaseCreatePage.tsx`، `ImportCaseDetailPage.tsx` (+سه فایل تست) — جدید
- `ClientApp/src/features/trade/tradeRoutes.tsx`، `access/TradeAccess.tsx`، `components/shell/AppSidebar.tsx` — به‌روز
- `tests/Template.Tests/TradeImportCaseServiceTests.cs`، `tests/Template.Tests/Integration/TradeImportCaseHttpTests.cs` — جدید
- `docs/TRADE_STATUS_MATRIX.md`، `docs/MENU_FORM_CATALOG.md`، `docs/PERMISSION_CATALOG.md`، `docs/INDEX.md`، `docs/WORK_LOG.md`

## تصمیم‌های فنی
- **شرکت‌محور (N-5a):** پرونده متعلق به هیچ دورهٔ مالی نیست (D-086 بند ۷)؛ همهٔ Routeها با مسیر CompanyScoped گیت می‌شوند و زوج مالکیت فقط از `TradeCompanyAccessContext` حل‌شدهٔ Adapter می‌آید.
- **سقف و نسخه:** در Create، `ProfileVersion` و `MaxItemsPerCase` از نسخهٔ فعال پروفایل خوانده و در خود پرونده ثبت می‌شوند؛ تغییرهای بعدی پروفایل روی پرونده‌های موجود اثر ندارد (D-086 بند ۱، D-123 بند ۱۱). در AddItem، سقفِ ثبت‌شدهٔ خودِ پرونده توسط دامنه اعمال می‌شود.
- **Snapshot کالا و محدودیت مستند‌شده:** Master Data کالا هنوز Tenant-scoped است و مهاجرت D-119/D-120 در برش مستقل خودش است؛ در نتیجه `CompanyId` داخل Snapshot، شرکتِ سرور-رزولوشن‌شدهٔ خودِ پرونده است — هیچ مسیری برای قرار دادن کالای «شرکت دیگر» روی پرونده وجود ندارد و ایزولاسیون در سطح پرونده با فیلتر صریح زوج مالکیت و تست منفی دو-Company اثبات شده است. پس از مهاجرت D-120، مرجع کالا شرکت‌محور می‌شود و این Remarks در سرویس مستند است.
- **حذف کالا با DELETE + بدنهٔ JSON:** قرارداد `DELETE /items/{line}` با بدنهٔ `{"reason": …}` طبق مأموریت؛ فیلتر عمومی Trade (Content-Type/CSRF/سقف بدنه) روی DELETE هم اعمال می‌شود و تست 400 بدون توکن CSRF روی DELETE نوشته شد.
- **قفل کالا:** هیچ Route قفل/آزادسازی وجود ندارد؛ قفل فقط از مسیر Store توسط فراخوان سمت سرور (S3-4 آینده) اعمال می‌شود؛ تست HTTP قفل را با همین مسیر واقعی برقرار و 409 هر سه عملیات را می‌سنجد.
- **Idempotency:** دوبار ثبت پرونده با شمارهٔ یکسان 409 می‌دهد (پیش‌بررسی + بازندهٔ Index یکتا)؛ دوبار کلیک روی تأیید ثبت در UI با `busy` دیالوگ مسدود است.

## بررسی و آزمون (نتیجهٔ واقعی، SDK 10.0.404 در محیط اجرای Agent)
| فرمان/آزمون | نتیجهٔ واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln --no-restore -c Release` | موفق | ۰ خطا (هشدارها همان سطح پایهٔ مخزن) |
| `dotnet test --filter TradeImportCaseServiceTests` | **۲۷/۲۷** | سرویس با Storeهای جعلی؛ شامل دو تست تازهٔ پس از بازبینی (کلید Company در resolved کالا با تنانت اختصاصی، و رد فهرست بیش از سقف پیش از lookup) |
| `dotnet test --filter TradeImportCaseHttpTests + PermissionCatalog + PersistenceRegistration + ImportCase Domain` | ۹۲ پاس، ۱۰ Skip | Skipها = سناریوهای SQL Server (فقط با `FARANOU_TEST_SQLSERVER` اجرا می‌شوند) |
| Regression کامل `dotnet test Template.sln --no-build -c Release` | **۲۲۴۷ کل، ۲۰۴۹ موفق، ۰ ناموفق، ۱۹۸ Skip** | بدون SQL Server محلی؛ شاهد سناریوهای SQL Server فقط CI این PR |
| `python3 scripts/generate_migrations.py --check` | موفق | Snapshot به‌روز؛ این PR هیچ Migration و هیچ تغییر Model ندارد |
| `git diff --check` | تمیز | — |
| `npm run typecheck` (ClientApp) | موفق | بدون خطا |
| `npm test` (ClientApp کامل) | **۱۳۳۷/۱۳۳۷** (۱۱۹ فایل) | شامل ۲۰ تست تازهٔ صفحه‌ها + تست‌های client/types/errors/routes |
| `npm run build` + `npm run check:offline` | موفق | بدون منبع خارجی |

## بازبینی پس از ارسال (CodeRabbit) و اصلاحات commit دوم
- **شمارش تاریخچه در تست گردش Add/Replace/Remove (سبب اولین run قرمز CI روی SQL Server):** Domain برای هر تغییر کالا دقیقاً یک رکورد ثبت می‌کند و ایجاد پروندهٔ خالی رکوردی ندارد؛ انتظارهای ۲/۳/۴ تست به ۱/۲/۳ اصلاح شد (رفتار سرویس صحیح بود؛ تست هم‌خانوادهٔ «ایجاد با ۲ کالا → ۲ رکورد» در همان CI سبز بود). با تست واحد هم‌خوان است (ایجاد با ۱ کالا → یک `Added`).
- **باگ واقعی یافت‌شده و اصلاح‌شده — کلید resolved کالا:** نویسندهٔ Product از مسیر period-bound می‌نویسد که `TenantId` آن در واقع `CompanyId` است؛ سرویس پرونده اما با `TenantId` واقعی تنانت می‌خواند و روی تنانت اختصاصیِ پس از backfill، کالاهای خودِ شرکت پیدا نمی‌شد. هر دو lookup اکنون با `context.CompanyId` انجام می‌شود (تست واحد با تنانت ≠ شرکت اثبات می‌کند). در Seed تست SQL Server هم کالا با کلید Company بافته می‌شود، بنابراین سناریوهای CI با این اصلاح سازگارند.
- **سه صفحه برای کاربر بدون مجوزهای جانبی:** فرم ایجاد بدون `business-profile.view` هم باز می‌شود (نمایش سقف پنهان؛ سقف سرور اعمال می‌کند)، دیالوگ افزودن/اصلاح برای کاربر بدون `product.view` پیام صریح می‌دهد (حذف ردیف بدون این مجوز کار می‌کند) و فرم ایجاد با `useFormGuard`/`useFormExit` چرخهٔ خود را به Workspace اعلام می‌کند.
- **اصلاحات جزئی UI:** پیام خطای فیلد پس از بستن دیالوگ تأیید باقی می‌ماند، خطای دلیل نامعتبر با تلاش بعدیِ معتبر پاک می‌شود، 409 قفل/هم‌زمانی یک refresh پس‌زمینهٔ پرونده را می‌سازد تا بنر قفل واقعی شود، پیام flash ایجاد در صفحهٔ جزئیات نمایش و مصرف می‌شود، ستون «جایگزین» فهرست برچسب صریح «جایگزین پرونده‌ای دیگر» می‌گیرد (نه badge غیرفعال) و لینک شکستهٔ handoff در `INDEX.md` ترمیم شد. رد بیش از سقف `ProductIds` پیش از هر lookup کالا رد می‌شود.
- **صوری‌نبودن یافتهٔ «کلید کالا» توسط تست‌های CI قبلی:** در دیتابیس تست، تنانت و شرکت یکسان‌اند (fallback D-092)؛ باگ فقط در نصب با تنانت اختصاصی نمایان می‌شد و همین، تست واحد اختصاصی جدید را لازم کرد.

## امنیت، داده و سازگاری
- ایزولاسیون: تست HTTP دو-Company (شرکت دوم همان کاربر هیچ ردیفی نمی‌بیند، 404 در جزئیات و تغییر ردیف، ایجاد مستقل با پروفایل و کالای خودش) و تست واحد جفت‌Context دیگر.
- 401/403/400(CSRF)/415 با همان فیلتر عمومی Trade؛ تست‌های گیت روی هر شش Route.
- هیچ کد مجوز جدید، هیچ Migration، هیچ نقش پیش‌فرض و هیچ CDN/وابستگی تازه اضافه نشد؛ Mock فقط در تست‌های UI، نه در مسیر Production.

## ریسک‌ها و کارهای باقی‌مانده
- سناریوهای SQL Server این PR (۸ تست) محلی اجرا نشدند (Skip)؛ شاهد معتبر فقط CI است و Skip موفقیت شمرده نمی‌شود.
- OD-001..OD-004 (وضعیت پرونده و بستن چرخه‌ها) و OD-4 (قرارداد write در `Restricted`) باز می‌مانند؛ هیچ OD/Gate بسته نشد.
- snapshot کالا وابسته به Tenant-scope فعلی Product است؛ پس از برش D-119/D-120 باید مرجع شرکت‌محور شود (مستند در Remarks سرویس).
- اجرای مرورگر (Console/Network/اسکرین‌شات در چهار عرض) در این محیط انجام نشد؛ طبق مأموریت صریحاً «انجام‌نشده» ثبت می‌شود و تست انجام‌نشده موفق اعلام نشده است.
- S3-3 (Proforma) طبق مأموریت آغاز نشده؛ منتظر دستور مالک است.

## شناسه‌های Git
- Branch: `feat/trade-import-case-api-ui` (از `main@2ec1eba`)؛ PR #895 (بدون Merge؛ منتظر تأیید مالک).
- Commit اولیه: `206699d` (S3-2 کامل)؛ Merge با `main@0ca9ebd` (#891) با حل تعارض `WORK_LOG`: `dd69ffc`؛ اصلاح شمارش تاریخچه پس از CI: `a380090`؛ commit اصلاحات بازبینی: همین commit.
- نکتهٔ محیطی: در دیتابیس تست محلی SQL Server نبود؛ سناریوهای ۸گانهٔ SQL Server فقط در CI اجرا می‌شوند (`FARANOU_REQUIRE_SQLSERVER=1`) و Skip موفقیت شمرده نمی‌شود.
