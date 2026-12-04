# تحویل وظیفه — ISSUE-UNNUMBERED-trade-business-profile-api-ui-2026-12-04

- **Issue:** UNNUMBERED (مأموریت مالک 2026-12-04؛ «مرحله اول — تکمیل S3-1: BusinessProfile»)
- **Agent/مسئول:** ZCode (agent mode) به‌عنوان Lead اجرای چندمرحله‌ای
- **تاریخ:** 2026-12-04
- **وضعیت:** انجام‌شده (Backend + UI + تست؛ بدون اجرای Migration روی هیچ دیتابیس)

## هدف و معیارهای پذیرش
- [x] API دریافت پروفایل جاری، ایجاد/انتشار نسخهٔ جدید، تاریخچه و جزئیات نسخهٔ مشخص
- [x] کنترل مالکیت Tenant/Company از Context سمت سرور و مجوزهای سمت سرور
- [x] Concurrency: انتشار هم‌زمان همان نسخه با Unique Index و پاسخ 409 `trade_profile_version_duplicate`
- [x] Immutable بودن نسخه‌های منتشرشده (بدون هیچ Endpoint ویرایش/حذف؛ Store فقط-درج)
- [x] Audit: سازنده و زمان انتشار هر نسخه در جدول (از #884) و در API
- [x] UI حرفه‌ای فارسی RTL با تاریخچه، نمایش تغییرها پیش از انتشار و تأیید صریح
- [x] تست اعتبارسنجی، ایزولاسیون Company، مجوزها و UI (Loading/Error/Empty/Success)

## خلاصه تغییرات
- **Backend:** `TradeBusinessProfileService` (Application) با چهار Use Case؛ Endpointهای `/trade/profile*` در `Server/Api/Trade/TradeBusinessProfileEndpoints.cs` با گیت شرکت‌محور N-5a.
- **گیت شرکت‌محور:** `TradeAccessFilter` مسیرهای `CompanyScoped` را با `AuthorizeCompanyScopedAsync` مجوز می‌کند (با گزینهٔ مجوزهای اضافی خواندن در `TradeAccessGate`)؛ `TradeCompanyAccessContext` فقط از طریق کلید آیتم خصوصی به Handler می‌رسد. tripwire معماری به‌صورت آگاهانه به «فقط TradeAccessFilter مصرف‌کننده است» تغییر کرد.
- **مجوزها:** فرم `business-profile` (view + create فقط) به کاتالوگ و Migration داده‌ای ایدمپوتنت `20261204120000_SeedTradeBusinessProfilePermissions` (با Designer و Down امن) اضافه شد؛ هیچ نقشی پیش‌فرض مجوز نگرفت.
- **UI:** صفحهٔ «تنظیمات بازرگانی» (`/trade/settings/profile`) با نسخهٔ جاری، تاریخچهٔ نسخه‌ها، فرم انتشار با نمایش Diff پیش از تأیید، حالت‌های کامل؛ Route، منو (visibility با `business-profile.view`)، client API و types، گارد ماشینی منو و `MENU_FORM_CATALOG.md`/`PERMISSION_CATALOG.md` هم‌زمان به‌روز شدند.

## فایل‌های مهم تغییرکرده
- `Modules/Trade/Trade.Application/Profiles/TradeBusinessProfileService.cs` — جدید
- `Modules/Trade/Trade.Application/Authorization/TradeAccessGate.cs` — افزودن گزینهٔ مجوزهای اضافی به مسیر شرکت‌محور
- `Modules/Trade/Trade.Application/Authorization/TradePermissionCatalog.cs` — فرم `business-profile`
- `Server/Api/Trade/TradeOperationMetadata.cs`، `TradeAccessFilter.cs`، `TradeBusinessProfileEndpoints.cs` (جدید)، `TradeEndpoints.cs`، `Server/Program.cs`
- `Infrastructure/Persistence/Migrations/20261204120000_SeedTradeBusinessProfilePermissions.cs` + Designer — جدید
- `ClientApp/src/features/trade/**` — types/client/`useIncoterms`/`BusinessProfilePage`/routes/`TradeAccess`/tests
- `ClientApp/src/components/shell/AppSidebar.tsx`، `menuRouteConsistency.test.tsx`
- `tests/Template.Tests/**` — `TradeBusinessProfileServiceTests`، `Integration/TradeBusinessProfileHttpTests`، `TradeCompanyAccessGateTests`، `TradePermissionCatalogTests`، `Architecture/TradePartyEndpointArchitectureTests`
- `docs/MENU_FORM_CATALOG.md`، `docs/PERMISSION_CATALOG.md`، `docs/TRADE_STATUS_MATRIX.md` (بخش ۱۹)، `docs/INDEX.md`، `docs/WORK_LOG.md`

## تصمیم‌های فنی
- Endpointهای پروفایل شرکت‌محورند (بدون دورهٔ مالی؛ D-086 بند ۷) و زوج Tenant/Company فقط از `TradeCompanyAccessContext` حل‌شده توسط Adapter می‌آید؛ این اولین مصرف‌کنندهٔ مسیر شرکت‌محور N-5a است و tripwire مخزن با همین قصد به‌روز شد (خواندن Period از Context لازم N-5b را باز نگه می‌دارد).
- مجوز انتشار = `trade.form.business-profile.create` با الزام اضافی view (هم‌الگوی Party/Product: پاسخ انتشار خودش داده است). نسخه‌های تغییرناپذیرند، پس update/delete/export تعریف نشد.
- شمارهٔ نسخه هرگز ورودی کلاینت نیست؛ سرویس از نسخهٔ فعال مشتق می‌کند (فعال+۱ و نخستین انتشار=۱) و تکرار هم‌زمان با پاسخ 409 ماشین‌خوان اعلام می‌شود.
- هیچ مقدار پیش‌فرض سقف در کد نیست (D-123 بند ۱۱، D-124 بند ۲)؛ سقف ۰ رد می‌شود.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق | ۰ خطا |
| `dotnet test ... --filter-class TradeBusinessProfileServiceTests` | موفق | ۱۵/۱۵ |
| `dotnet test ... --filter-class TradeCompanyAccessGateTests` + Architecture + PermissionCatalog | موفق | ۹/۹، ۹/۹، ۳/۳ |
| `dotnet test ... --filter-class TradeBusinessProfileHttpTests` | ۴ پاس، ۴ Skip | تست‌های SQL Server فقط در CI با `FARANOU_REQUIRE_SQLSERVER=1` |
| Regression کامل `dotnet test Template.sln --no-build -c Release` | موفق | ۲۲۰۱ کل، ۲۰۱۸ موفق، ۰ ناموفق، ۱۸۳ Skip (بدون SQL Server محلی؛ شاهد CI در PR) |
| `npm run typecheck` | موفق | بدون خطا |
| `npm test` (ClientApp کامل) | موفق | ۱۳۰۲/۱۳۰۲ (۱۱۴ فایل) |
| `npm run build` + `npm run check:offline` | موفق | بدون منبع خارجی |
| `python3 scripts/generate_migrations.py --check` | موفق | Snapshot هماهنگ |

## امنیت، داده و سازگاری
- مالکیت Tenant/Company در همهٔ Queryها صریح است؛ تست HTTP دو-Company و تست واحد جفت‌Context رد مسیر دیگر شرکت را اثبات می‌کنند.
- Anti-forgery و Content-Type با همان فیلتر عمومی Trade اعمال می‌شود؛ تست ۴۰۰ بدون توکن و ۴۱۵ بدنهٔ غیرJSON افزوده شد.
- Migration فقط داده‌ای است (دو INSERT ایدمپوتنت با `IF NOT EXISTS`)؛ هیچ جدول یا ستونی تغییر نکرد و روی هیچ دیتابیس واقعی اجرا نشد.

## ریسک‌ها و کارهای باقی‌مانده
- تست‌های SQL Server این PR در محیط محلی اجرا نشدند (Skip)؛ شاهد معتبر فقط CI است.
- OD-4 (قرارداد write در حالت `Restricted`) همچنان باز است؛ رفتار انتشار در آن حالت هنوز قرارداد مشخص ندارد.
- کاربر فاقد `business-profile.view` منو را نمی‌بیند؛ اما هنوز صفحه‌ای برای «کاربری که پرونده می‌سازد ولی پروفایل نیست» پیام خاصی ندارد (پس از S3-2 تکمیل می‌شود).

## شناسه‌های Git
- Branch: `feat/trade-business-profile-api-ui`
- Commit: (پس از Push در PR ثبت می‌شود)
- Pull Request: (پس از ایجاد ثبت می‌شود)
