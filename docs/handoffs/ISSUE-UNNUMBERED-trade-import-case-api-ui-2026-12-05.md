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
| `dotnet test --filter TradeImportCaseServiceTests` | **۲۵/۲۵** | سرویس با Storeهای جعلی |
| `dotnet test --filter TradeImportCaseHttpTests + PermissionCatalog + PersistenceRegistration + ImportCase Domain` | ۹۲ پاس، ۱۰ Skip | Skipها = سناریوهای SQL Server (فقط با `FARANOU_TEST_SQLSERVER` اجرا می‌شوند) |
| Regression کامل `dotnet test Template.sln --no-build -c Release` | **۲۴۷۶ کل، ۲۲۷۸ موفق، ۰ ناموفق، ۱۹۸ Skip** | بدون SQL Server محلی؛ شاهد سناریوهای SQL Server فقط CI این PR |
| `python3 scripts/generate_migrations.py --check` | موفق | Snapshot به‌روز؛ این PR هیچ Migration و هیچ تغییر Model ندارد |
| `git diff --check` | تمیز | — |
| `npm run typecheck` (ClientApp) | موفق | بدون خطا |
| `npm test` (ClientApp کامل) | **۱۳۳۳/۱۳۳۳** (۱۱۹ فایل) | شامل ۱۶ تست تازهٔ صفحه‌ها + تست‌های client/types/errors/routes |
| `npm run build` + `npm run check:offline` | موفق | بدون منبع خارجی |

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
- Branch: `feat/trade-import-case-api-ui` (از `main@2ec1eba`)
- Commit/PR: پس از Push و ایجاد PR در `WORK_LOG.md` و گزارش نهایی ثبت می‌شود.
