# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-license-product-configuration-2026-12-06

- **Issue:** UNNUMBERED (مأموریت مالک 2026-12-06؛ «فاز ۱: بازطراحی حرفه‌ای فرم محصول و لایسنس»، D-127 فاز ۲)
- **Agent/مسئول:** GLM (agent mode)
- **تاریخ:** 2026-12-06
- **وضعیت:** انجام‌شده (Backend + UI + Migration افزایشی + تست؛ بدون Merge، منتظر بازبینی مالک)

## هدف و معیارهای پذیرش (بر اساس مأموریت)
- [x] شماره لایسنس فقط توسط Backend تولید و یکتا می‌شود؛ UI ورودی دستی ندارد و الگوی موجود `LIC-####` حفظ شده است (تولید موجود با آرбитраж ایندکس یکتا + Retry محدود؛ بدون Collision در ثبت هم‌زمان).
- [x] کد محصول از کاتالوگ معتبر استخراج می‌شود (`VendorProductCatalog` سمت سرور + `GET /api/vendor/licenses/product-catalog`)؛ کد ساختگی با `400 product_code_unknown` رد می‌شود و Backend هر ارسال را دوباره اعتبارسنجی می‌کند.
- [x] حداکثر شرکت مقدار اولیه را از پلن محصول می‌گیرد؛ تغییر فقط با مجوز `vendor.licenses.limits.manage` + دلیل الزامی + رویدادهای Audit ریز‌دانه؛ Backend سقف پلن را اعمال می‌کند و صفر/منفی هرگز پذیرفته نمی‌شود. این سقف مفهوم Tenant/Company هسته را لمس نمی‌کند.
- [x] حداکثر کاربران (`MaxUsers`) به همان رکورد لایسنس متصل است (بدون جدول تکراری)؛ همین قواعد مجوز/دلیل/Audit روی آن برقرار است؛ اعمال سمت مشتری همان مسیر Seat موجود (D-132) است.
- [x] دقیقاً شش زیرسیستم در فرم: حسابداری (`accounting`)، انبار، فروش، خزانه‌داری، حقوق و دستمزد (`payroll`) و بازرگانی خارجی (در مدل شرکت‌محور v2 مطابق گیت‌های فعلی)؛ هیچ پیش‌فرضی انتخاب نمی‌شود؛ `finance` فقط alias قدیمی قابل راستی‌آزمایی است و برای خرید جدید ارائه نمی‌شود؛ Backfill متادیتا در Migration انجام شده و پاکت‌های امضاشده دست‌نخورده‌اند.
- [x] فیلدهای اطلاعات لایسنس حفظ و تکمیل شد: شماره/محصول/نوع/سقف شرکت/سقف کاربران/زیرسیستم‌ها/مدل مجوزدهی (v1/v2)/تاریخ‌ها/ارفاق/قرارداد/نصب + «توضیحات داخلی» جدید؛ دائمی و مدت‌دار با قواعد موجود.
- [x] UI فارسی RTL، Responsive با Design System موجود؛ فیلدهای خودکار فقط-خواندنی با دلیل خودکار بودن؛ Loading/Error/Success و دسترس‌پذیری همان الگوهای قبلی فرم.

## فایل‌های مهم تغییرکرده
- `Licensing.Contracts/LicenseSubsystemCodes.cs` — واژگان جدید + `Canonicalize`؛ alias قدیمی حفظ شد.
- `Vendor/Vendor.Host/Authorization/VendorProductCatalog.cs` — جدید؛ کاتالوگ و سیاست پلن.
- `Vendor/Vendor.Host/Authorization/VendorBusinessEndpoints.cs` — Endpoint کاتالوگ، اعتبارسنجی محصول/پلن، کنترل مجوز+دلیل تغییر سقف‌ها، `MaxUsers`/`InternalNotes` در DTOها، رویدادهای Audit ریز‌دانه.
- `Vendor/Vendor.Host/Authorization/VendorPermissionCatalog.cs` — مجوز `vendor.licenses.limits.manage`.
- `Vendor/Vendor.Persistence/Domain/VendorBusinessEntities.cs`، `VendorDbContext.cs` — ستون‌های `MaxUsers`/`InternalNotes` و قید CHECK.
- `Vendor/Vendor.Persistence/Migrations/20261206055248_VendorLicensePlanLimitsAndAccountingSubsystem.cs` (+Designer/Snapshot) — Migration افزایشی با Backfill `finance→accounting` فقط روی `SubsystemsJson`.
- `Vendor/Vendor.Web/src/LicenseForm.tsx`، `lib/subsystemCatalog.ts`، `CompanyEntitlementsEditor.tsx`، `components/provisioning/SubsystemPicker.tsx`، `CustomerSetupWizard.tsx`، `BusinessLists.tsx` — فرم بازطراحی‌شده و سیم‌کشی مجوز.
- تست‌ها: `tests/Vendor.Host.Tests/VendorProductCatalogTests.cs` (جدید)، `tests/Vendor.Host.Tests/VendorLicensePlanLimitsHttpIntegrationTests.cs` (جدید؛ ۳ سناریوی SQL Server)، به‌روزرسانی تست‌های Vitest فرم/کاتالوگ/Wizard/Provisioning و گارد درفت Node.

## تصمیم‌های فنی
- **کاتالوگ بدون جدول تازه:** چون Vendor امروز Entity «کاتالوگ محصول» ندارد و ساخت جدول/CRUD جدید از دامنهٔ این برش خارج است، کاتالوگ به‌صورت منبع ثابت سمت سرور (هم‌سبک `LicenseSubsystemCodes`) پیاده شد؛ افزودن جدول در آینده فقط تغییر پیاده‌سازیِ همین Endpoint است و قرارداد UI عوض نمی‌شود. اگر هیچ محصولی در کاتالوگ نباشد، فرم پیام دقیق «کاتالوگ خالی» می‌دهد و هیچ کد ساختگی ساخته نمی‌شود.
- **بازگشت به‌روزشدهٔ PUT:** حذف کامل‌جایگزینی برای دو فیلد محافظت‌شده (`maxCompanies`/`maxUsers`): مقدار ارسال‌نشده = حفظ مقدار ذخیره‌شده؛ چون «پاک‌کردن سقف» هم یک تغییر محافظت‌شده است و نباید بدون مجوز/دلیل ممکن باشد. بقیهٔ فیلدها همان قرارداد قبلی را دارند.
- **Trade نصب‌محور نشد:** مطابق گیت‌های فعلی و payload v1، `TRADE_IMPORT` فقط در مدل شرکت‌محور (v2) مجوزدهی می‌شود؛ فرم این را شفاف نمایش می‌دهد (D-094 و گیت‌های موجود تغییر نکردند).
- **Audit:** زنجیرهٔ Audit موجود Metadata را عمداً null نگه می‌دارد (کنترل مستند)؛ بنابراین «مقدار قبلی/جدید» در همین PR با رویدادهای ریز‌دانهٔ ActionCode ثبت می‌شود و پیاده‌سازی متادیتا نیازمند تصمیم Schema مالک است (در «موارد نیازمند تصمیم» ثبت شد).

## آزمون (نتیجهٔ واقعی)
| آزمون | نتیجه | توضیح |
|---|---|---|
| `dotnet test Vendor.Host.Tests` (بدون SQL Server، همین Sandbox) | ۹۱۱ موفق، ۰ ناموفقِ تازه، ۱۸۱ Skip | Baseline `main` خالص در همین Sandbox دقیقاً همان ۱۷ شکست محیطی HTTP را دارد؛ Branch صفر رگرسیون و ۶ تست واحد تازهٔ پاس دارد. |
| ۳ تست HTTP/SQL Server تازه (ایجاد با کاتالوگ، سقف‌ها با مجوز/دلیل/Audit، Backfill) | محلی Skip؛ اجرا فقط در CI با `FARANO_REQUIRE_VENDOR_SQLSERVER=1` | نتیجهٔ معتبر فقط شاهد CI است؛ Skip موفقیت شمرده نمی‌شود. |
| `npm run typecheck`، Vitest Vendor.Web، `npm run build`، `check_static_assets.py`، گارد درفت Node | همه سبز؛ ۳۳۱/۳۳۱ Vitest | شامل به‌روزرسانی تست‌های فرم/کاتالوگ/Wizard/Provisioning. |
| `git diff --check` | تمیز | — |

## موارد نیازمند تصمیم کاربر
- **متادیتا در Audit:** ثبت «مقدار قبلی/جدید/دلیل» داخل خود زنجیرهٔ Audit نیازمند تصمیم Schema (HashVersion/Allow-list) است؛ در این PR فقط ActionCode ریز‌دانه ثبت شد و دلیل در همان زمان از اپراتور گرفته و در پاسخ API منعکس می‌شود.
- **رول‌اوت مجوز جدید:** نصب‌های موجود باید `vendor.licenses.limits.manage` را از طریق مدیریت نقش‌ها به نقش‌های مربوط اعطا کنند؛ Bootstrap فقط نصب تازه را پوشش می‌دهد (همان الگوی مجوزهای قبلی).
- **کاتالوگ به‌عنوان جدول:** اگر مدیریت محصول به‌صورت داده‌محور مطلوب است، برش مستقل (Entity/CRUD/مجوز) لازم است و این PR عمداً وارد آن نشد.

## شناسه‌های Git
- Branch: `feat/vendor-license-product-configuration` (از `main@4a7c60ad`).
- Migration جدید: `20261206055248_VendorLicensePlanLimitsAndAccountingSubsystem` (فقط Vendor DB؛ روی هیچ دیتابیس واقعی اجرا نشده).
