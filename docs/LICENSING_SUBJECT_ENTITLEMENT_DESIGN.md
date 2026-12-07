# طراحی License Subject و Entitlement بر پایهٔ مدل تجاری Dedicated و Cloud — `Proposed`

> **وضعیت سند:** طراحی فنی PR مرحلهٔ اول. قواعد کسب‌وکار بخش ۱ با دستور صریح مالک (2026-12-07) `Accepted` هستند؛ قرارداد Payload، Schema و Policy این سند `Proposed` است و تا تأیید صریح مالک اجرا نمی‌شود. **هیچ کد Runtime، Migration، Schema یا رفتار دسترسی در این PR تغییر نکرده است.** مرجع تصمیم: [D-137](DECISIONS.md).
>
> **اصلاحیهٔ 2026-12-07 (بازبینی PR #906 و تصمیم مالک دربارهٔ شخص حقیقی):** حق خریداری‌شده روی Subject قرار گرفت (§۳.۲، §۵)، مفهوم `AccountingScope` در حد طراحی افزوده شد (§۳.۱)، قاعدهٔ Amendment نسخهٔ v3 دقیق شد (§۵.۱)، و ترتیب Rollout بازنویسی شد (§۶). فهرست تغییرات در §۱۱ است. همچنان هیچ کد، Schema، Migration یا Gate تغییر نکرده است.
>
> **مبنا:** `main@2676ca6`. هر ادعای «وضعیت فعلی» با فایل و خط کد همان Commit راستی‌آزمایی شده است. چهار سطح شاهد جدا نگه داشته شده‌اند: **تصمیم** (ADR)، **سند**، **قرارداد پیاده‌شده** (کد `Licensing.Contracts`)، **رفتار واقعی Runtime** (کد `Server`). وجود یک فیلد در Payload به معنی اجرای آن نیست.

## ۱) قواعد کسب‌وکار (`Accepted`)

| # | قاعده |
|---|---|
| B1 | چهار مفهوم جدا: `Customer`، `License Subject` (خریدار واقعی)، `Installation` (محل نصب)، `Company` (واحد حسابداری). |
| B2 | شخص حقیقی می‌تواند خریدار باشد؛ برای او `Company` صوری ساخته نمی‌شود. |
| B3 | هر شخصیت حقوقی مستقل، خریدار مستقل است. خرید شرکت مادر برای زیرمجموعه مجوز نمی‌سازد؛ رابطهٔ هلدینگ/سهام/Parent-Child هرگز مجوز را ارث نمی‌دهد. |
| B4 | تعداد شرکت‌های مجاز در یک نصب (`maxCompanies`) از مالکیت تجاری مجوز جداست. |
| B5 | Dedicated: خرید ماژول دائمی است؛ پایان پشتیبانی هیچ ماژولی را قفل نمی‌کند؛ پشتیبانی هر ماژول مستقل و جداگانه تمدیدپذیر است. |
| B6 | Cloud: دوره اشتراک/پشتیبانی هر ماژول مستقل است؛ پایان دورهٔ یک ماژول فقط دسترسی عادی همان ماژول را می‌بندد؛ پایان قرارداد کلی، دسترسی عادی را می‌بندد ولی تمدید، مشاهدهٔ وضعیت، بازیابی و خروجی داده برای نقش‌های مجاز می‌ماند. |
| B7 | سال مالی/دورهٔ مالی هیچ نقشی در کلید یا انقضای entitlement ندارد. |
| B8 | هیچ داده‌ای به‌دلیل پایان مجوز/پشتیبانی/اشتراک حذف نمی‌شود. کنترل دسترسی فقط سمت Backend است. |
| B9 | رفتار Cloud به Dedicated تعمیم داده نمی‌شود (و برعکس). |
| B10 | **(تصمیم قطعی مالک، 2026-12-07)** شخص حقیقی باید بتواند **بدون داشتن Company** نرم‌افزار حسابداری را بخرد، مجوز مستقل بگیرد، مستقیماً از آن استفاده کند و اطلاعات، اسناد و دوره‌های مالی مستقل داشته باشد. این قاعده Company صوری را رد می‌کند. Trade همچنان شرکت‌محور و تابع D-059 است؛ B10 به‌تنهایی مجوز Trade بدون Company نمی‌دهد. |

## ۲) وضعیت واقعی و مغایرت‌ها

### ۲.۱ پاسخ به شش پرسش بررسی

| # | پرسش | پاسخ بر پایهٔ کد | شاهد |
|---|---|---|---|
| ۱ | آیا مدل فعلی فقط `Company` را صاحب entitlement می‌شناسد؟ | **بله در قرارداد.** `LicensePayload` v2 فقط `CompanyEntitlements[]` با کلید `CompanyReference` دارد؛ هیچ فیلدی برای خریدار (Subject) نیست. در Vendor، مالکیت تجاری فقط `VendorLicense.CustomerId` است. | `Licensing.Contracts/LicensePayload.cs`، `CompanyLicenseEntitlement.cs`؛ `Vendor.Persistence/Domain/VendorBusinessEntities.cs:89-132` |
| ۲ | آیا مشتری حقیقی بدون `Company` صوری پشتیبانی می‌شود؟ | **جزئی.** Vendor نوع `Individual`/`Legal` را در `VendorCustomer.CustomerType` نگه می‌دارد (D-127)، اما Payload بدون `Company` هیچ ماژولی را نمی‌تواند اعطا کند (`CompanyEntitlements` خالی = بدون حق). در Customer هم هر دسترسی ماژول از `CompanyModuleActivationService` و `Company` می‌گذرد. هسته (`Core`) داده حسابداری را فقط داخل `Company` نگه می‌دارد. **(اصلاحیه 2026-12-07: B10 این وضعیت را برای مدل هدف نمی‌پذیرد؛ مسیر هدف `AccountingScope` است، §۳.۱.)** | `EntitlementPolicyEngine.ResolveCompany`؛ `CompanyModuleActivationService.cs` |
| ۳ | آیا پشتیبانی فقط سطح Installation است یا دورهٔ مستقل هر ماژول ممکن است؟ | **فقط سطح Installation.** `SupportUntilUtc` و `UpdatesUntilUtc` هر کدام یک مقدار برای کل Payload هستند. `modules[]` فقط رشتهٔ کد است. **در Runtime اصلاً اعمال نمی‌شوند**: تنها مصرف آن‌ها نمایش در `GET /api/v1/licensing/status` است. | `LicensePayload.cs`؛ `Server/Api/ApiEndpoints.cs:821-822` (تنها مصرف‌کننده در `Server`) |
| ۴ | آیا Payload برای پشتیبانی و اشتراک Cloud در سطح ماژول کافی است؟ | **خیر.** هیچ فیلد دورهٔ دسترسی ماژول وجود ندارد؛ تنها `ExpiresAtUtc` در سطح کل لایسنس است. نوع استقرار هم در Payload امضاشده نیست. | `LicensePayload.cs`؛ `LicenseEvaluator.cs` |
| ۵ | آیا Runtime Gate فقط سطح Installation است؟ | **بله.** `LicenseRuntimeGateMiddleware` فقط از `LicenseRuntimeStateSnapshot` (Active/Restricted/Unlicensed/Invalid) و `DeploymentMode` از **پیکربندی** تصمیم می‌گیرد. `CompanyModuleActivationService` نیز بر پایهٔ `LicenseStatus.Restricted` و عضویت کد ماژول تصمیم می‌گیرد، نه بر پایهٔ تاریخ هر ماژول. | `LicenseRuntimeGateMiddleware.cs`؛ `LicenseRuntimeStateService.cs`؛ `CompanyModuleActivationService.cs:203,303` |
| ۶ | آیا تغییرات پیشنهادی با Payloadهای قبلی و نصب‌های موجود سازگارند؟ | **بله اگر فقط افزایشی باشند.** `LicensePayload.IsSupportedFormatVersion` فقط v1 و v2 را می‌پذیرد، پس نسخهٔ جدید باید `FormatVersion=3` باشد و نصب‌های قدیمی آن را fail-closed رد می‌کنند؛ ترتیب Rollout در بخش ۶ تعیین شده است. | `LicensePayload.cs` |

### ۲.۲ فهرست مغایرت‌ها

| شناسه | مغایرت | سطح شاهد | اثر |
|---|---|---|---|
| G1 | مفهوم License Subject در قرارداد Payload وجود ندارد؛ خریدار فقط در Vendor (`CustomerId`) هست، نه در Payload امضاشده. | قرارداد | Customer نمی‌تواند بداند هر `Company` متعلق به کدام خریدار است. |
| G2 | دو شخصیت حقوقی مستقل در یک نصب در Payload قابل تفکیک نیستند؛ «بدون ارث‌بری» امروز فقط به‌صورت ساختاری برقرار است (کلید دقیق `CompanyReference`، بدون فیلد Parent). | قرارداد | رعایت B3 تضمین صریح و آزمون‌پذیر ندارد. |
| G3 | پشتیبانی/Update در سطح Installation و بدون Runtime enforcement است. | قرارداد + Runtime | B5 و B6 قابل بیان نیستند. |
| G4 | دورهٔ دسترسی هر ماژول در Cloud وجود ندارد. | قرارداد | B6 قابل اجرا نیست. |
| G5 | نوع استقرار (`Dedicated`/`Cloud`) فقط از پیکربندی Customer می‌آید (`Licensing:RuntimeGate:DeploymentMode`) و در Payload امضاشده نیست؛ پیکربندی اشتباه می‌تواند Cloud را مانند Dedicated رفتار دهد. | Runtime | ریسک نقض B9. |
| G6 | هیچ سیاستی «Dedicated ⇒ perpetual» و «Cloud ⇒ term» را الزام نمی‌کند؛ `VendorLicense.LicenseKind` پیش‌فرض `perpetual` است. D-127 این مورد را `NeedsApproval` گذاشته. | سند + Vendor | ترکیب‌های ناسازگار قابل صدور است. |
| G7 | `VendorInstallation.DeploymentType` فقط `Dedicated`/`Cloud` را می‌پذیرد (`VendorBusinessDetailRules.IsSupportedDeploymentType`) ولی ستون Nullable است و به صدور Payload وصل نیست. | Vendor | منبع موجود برای انتخاب سیاست هست ولی استفاده نمی‌شود. |
| G8 | **انحراف مستند:** کد و UI قید «فقط شرکت‌محور بودن `TRADE_IMPORT`» را به D-094 نسبت می‌دهند (`LicenseSubsystemCodes.cs`، `CustomerProvisioningPackageValidator.cs`، متن فرم Vendor، handoff `UNNUMBERED-vendor-license-configuration-phase1.md`)، اما D-094 سیاست opt-in اجرای Migration برای Trade است. مبنای واقعی قید D-059 و قرارداد v2 است. | سند ↔ کد | ارجاع گمراه‌کننده؛ در این PR فقط ثبت می‌شود (بخش ۹). |
| G9 | `docs/LICENSING.md` بخش ۴ هنوز `modules[]` را فقط چهار کد v1 توصیف می‌کند و «ماژول لایسنس نصب» را `NotImplemented` می‌نامد، در حالی که قرارداد v2، Vendor و Customer مصرف‌کننده در `main` هستند. | سند ↔ کد | سند قدیمی؛ فقط یادداشت اضافه می‌شود، متن قبلی حذف نمی‌شود. |
| G10 | `FiscalPeriod*` فقط در بستهٔ **Provisioning** برای ساخت دورهٔ اولیهٔ شرکت هست و در Payload لایسنس یا کلید entitlement نیست؛ `ParentCompanyReference` فقط متادیتای ساخت شرکت است و در `EntitlementPolicyEngine.ResolveCompany` استفاده نمی‌شود. | قرارداد | B3 و B7 امروز از نظر ساختاری برقرارند؛ باید با آزمون قفل شوند (بخش ۸). |

### ۲.۳ محدودیت Core برای مشتری حقیقی (گزارش، بدون تغییر)

> **جایگزین‌شده (2026-12-07):** متن این بند در نسخهٔ اول طرح بود و راهکار «Company از نوع واحد حسابداری شخص حقیقی» را پیشنهاد می‌کرد. مالک آن را نپذیرفت (B10: بدون Company، حتی از نوع خاص). مدل هدف اکنون `AccountingScope` مستقل است (§۳.۱). متن زیر فقط برای حفظ تاریخچه می‌ماند و وضعیت آن «رد‌شده» است.

Core هر داده حسابداری را زیر یک `Company` نگه می‌دارد و هیچ «واحد حسابداری فردی» بدون `Company` وجود ندارد. بنابراین لایسنس می‌تواند خریدار حقیقی را **بدون Company** نگه دارد (بخش ۳)، ولی **ثبت داده حسابداری** برای او همچنان یک واحد حسابداری لازم دارد. راهکار پیشنهادی نسخهٔ اول (**`Rejected` در 2026-12-07؛ جایگزین: §۳.۱**): `Company` نوع «واحد حسابداری شخص حقیقی» که فقط وقتی خود شخص آن را ایجاد می‌کند ساخته می‌شود. تا زمان پیاده‌سازی `AccountingScope` حق خریداری‌شدهٔ خریدار حقیقی روی Subject ثبت می‌شود (§۳.۲) ولی ثبت داده حسابداری برای او **هنوز پیاده‌سازی نشده است** (`NotImplemented`).

## ۳) مدل هدف

```
Customer (VendorCustomer: Individual | Legal)                 ← Vendor CRM، موجود
   └── License Subject (SubjectReference، opaque)             ← مالک حقوق تجاری خریداری‌شده
         ├── Purchased module entitlement (کد + دوره + Feature) ← حق خریداری‌شده؛ تنها منبع دوره‌ها (Payload v3: subjects[].moduleEntitlements[])
         └── Allocation (تخصیص/مصرف همان حق)
               ├── Company allocation: 0..n × CompanyReference     ← در v3
               └── AccountingScope allocation (Individual)         ← آینده؛ شکاف GAP-S1 (v3 فعلی ندارد)
Installation (Dedicated | Cloud) ── maxCompanies               ← محل نصب؛ جدا از مالکیت
Tenant ── Company (0..n) و Tenant ── AccountingScope (هر دو نوع Company و Individual؛ Scope نوع Company همان Company است)  ← مدل هدف Core (D-087؛ طراحی، NotImplemented)
```

چهار مفهوم **Tenant، License Subject، Company و AccountingScope** جدا می‌مانند و هیچ‌کدام جایگزین دیگری نیست.

قواعد ثابت:

1. هر `CompanyReference` دقیقاً به یک `SubjectReference` تعلق دارد؛ هر Subject می‌تواند صفر یا چند Company داشته باشد (صفر = خریدار حقیقی یا حقوقی که هنوز واحد حسابداری ایجاد/تخصیص نداده است).
2. entitlement هر Company فقط از ماژول‌های **همان Subject** تغذیه می‌شود. هیچ فیلد `Parent`/`Holding`/`Ownership` در قرارداد لایسنس وجود ندارد و نباید اضافه شود.
3. `maxCompanies` ویژگی Installation است و به Subject وابسته نیست.
4. هیچ کلید یا تاریخ entitlement به سال/دورهٔ مالی وابسته نیست.
5. `SubjectReference` شناسهٔ opaque ساخت Vendor است؛ نام، شناسهٔ ملی، کد ملی یا هیچ داده شخصی در Payload نمی‌آید (همان اصل `CompanyReference`).

### ۳.۱ `AccountingScope` (طراحی معماری؛ `Proposed`، `NotImplemented`)

این بند B10 را در مدل هدف Core بیان می‌کند. **هیچ Entity، جدول، Migration، API یا Runtime در این PR ساخته نمی‌شود.**

| موضوع | قاعدهٔ طراحی |
|---|---|
| تعریف | `AccountingScope` مالک مشخص و یکتای اسناد، حساب‌ها، اشخاص (طرف حساب)، کالاها، شماره‌گذاری، پیوست‌ها، گزارش‌ها، Jobها و `FiscalPeriod` است. هر ردیف داده دقیقاً یک مالک دارد. |
| انواع | `Company`: محدودهٔ حسابداری یک شرکت. `Individual`: محدودهٔ حسابداری شخص حقیقی، **بدون Company**. Company تنها نوع مالک محدودهٔ حسابداری نیست. |
| تعلق | هر `AccountingScope` دقیقاً به یک Tenant تعلق دارد (D-087). Individual Scope نه Tenant است و نه Company؛ Company صوری یا ردیف جایگزین در `Companies` برای آن ساخته نمی‌شود. |
| جداسازی | هیچ query، mutation، export، attachment، report یا job بین دو Scope داده را مخلوط نمی‌کند، مگر با قابلیت صریح و مصوب جدا (مانند گروه شرکتی D-033..D-038). داده شخص حقیقی با داده Company ترکیب یا تجمیع نمی‌شود. عدد تجمیعی/تلفیقی همچنان تولید نمی‌شود (AGENTS بخش 5.3). |
| دسترسی | همان اصل D-013/D-087: دسترسی به هر Scope با عضویت فعال و مجوز نقش سمت سرور تعیین می‌شود. برای Scope نوع `Company` همچنان **فقط** `CompanyAccessService` مرجع است و مسیر موازی ساخته نمی‌شود؛ فقط برای نوع `Individual` سرویسی هم‌اصل آن لازم است (نام و جزئیات در ADR جدا). شناسهٔ Scope از کلاینت یا Claim به‌تنهایی مجوز نیست. |
| تبدیل شخص حقیقی به حقوقی | ایجاد Company یک اقدام صریح کاربر مجاز است (تابع `maxCompanies` و تخصیص مجوز) و یک Scope **جدید و خالی** می‌سازد. Individual Scope، داده‌ها، دوره‌های مالی و تخصیص مجوز قبلی حذف، منتقل، کپی یا ادغام **نمی‌شوند**. هر انتقال بین Scopeها یک عملیات صریح، دارای Audit و دارای ADR جدا است؛ در این طرح وجود ندارد. |
| مجوز | `LicenseSubject` مالک حقوق تجاری می‌ماند. Scope فقط «مصرف‌کنندهٔ» بخشی از حق Subject است (§۳.۲). ایجاد Company یا Scope جدید مجوز را به‌طور خودکار تغییر نمی‌دهد. |
| Trade | `TRADE_IMPORT` همچنان فقط برای Scope از نوع `Company` است (D-059 و قرارداد v2). B10 مجوز Trade برای Individual نمی‌دهد. ماژول حسابداری (`finance`) به‌حکم B10 برای Individual مجاز است، وگرنه B10 بی‌معنا می‌شود. اینکه **کدام ماژول‌های دیگر** برای Individual مجازند و سقف تخصیص Scope چیست OD-34 است و تا تصمیم مالک پیش‌فرض آن‌ها «فقط Company» می‌ماند. |
| وضعیت فعلی کد | Entity `Tenant`/`AccountingScope` وجود ندارد و در بعضی مدل‌ها `TenantId` عملاً `Company.Id` است (انحراف ثبت‌شده، AGENTS 5.3). هیچ Rename، Backfill، ستون یا جدول پیش از ممیزی S3-0 و طرح گذار مصوب انجام نمی‌شود. |

### ۳.۲ مالکیت حق خریداری‌شده و تخصیص

حق خریداری‌شده (ماژول، Feature و دوره) **روی Subject** است. Company allocation فقط «تخصیص/مصرف» همان حق است. ثابت‌ها:

- **I1 (زیرمجموعه بودن):** ماژول‌های هر Company ⊆ ماژول‌های خریداری‌شدهٔ Subject او؛ Featureهای هر Company ⊆ Featureهای خریداری‌شدهٔ همان ماژول در Subject. هر عضو اضافه رد می‌شود (`allocation_exceeds_purchase`).
- **I1b (سقف مقداری، `Proposed`):** مقادیر عددی/شمارشی (`maxUsers`، `MaxCount`، `EnumValue` Featureها) در حق خریداری‌شدهٔ Subject به‌صورت **استخر (pool)** نگه‌داری می‌شوند و مجموع تخصیص‌های همهٔ Companyهای همان Subject نباید از آن بیشتر شود؛ تخصیص تکی هم نباید از استخر بیشتر باشد (`allocation_exceeds_purchase`). بدون این قاعده N شرکت می‌توانند هر کدام کل مقدار خریداری‌شده را بگیرند. مقدار `enum` از مقدار خریداری‌شده تجاوز نمی‌کند. (نیازمند افزودن فیلد مقدار به `moduleEntitlements`/`features` در PR دوم؛ شکل دقیق همراه کاتالوگ Feature تعیین می‌شود.)
- **I2 (یک منبع دوره):** تخصیص دورهٔ مستقل ندارد؛ دورهٔ مؤثر همان دورهٔ ماژول در Subject است و تخصیص نمی‌تواند آن را تمدید کند.
- **I3 (بدون ارث‌بری):** هر Company دقیقاً یک Subject دارد؛ حق Subject A هرگز به Company متعلق به Subject B نمی‌رسد، حتی با رابطهٔ مالکیت یا هلدینگ.
- **I4 (Subject بدون تخصیص معتبر است):** خرید ثبت می‌شود و هیچ دسترسی به‌خودی‌خود ایجاد نمی‌کند. این همان حالت خریدار حقیقی پیش از ساخت واحد حسابداری است و در قرارداد امضاشده جایگاه دارد (`subjects[].moduleEntitlements`).
- **I5 (تغییر تخصیص فقط با امضا):** تغییر تخصیص یا حق فقط با Amendment امضاشده (§۵.۱) معتبر است؛ تغییر فرم/UI هرگز entitlement صادرشده را حذف نمی‌کند.
- **I6 (وضعیت‌های جدا):** «تعریف‌شده در کاتالوگ»، «خریداری‌شده»، «مستحق (allocation)»، «صادرشده در لایسنس» و «فعال‌شده در Installation» پنج وضعیت مستقل‌اند و به یک boolean تبدیل نمی‌شوند. در Payload فقط «خریداری‌شده» (`subjects[].moduleEntitlements`) و «تخصیص/مستحق» (`companyEntitlements[]`) و در نتیجهٔ صدور «صادرشده» ثبت می‌شود. «تعریف‌شده در کاتالوگ» در کد (`LicenseFeatureCatalog`/`LicenseSubsystemCodes`) است و در Payload نمی‌آید؛ «فعال‌شدن در Installation» همچنان مسیر `CompanyModuleActivationService` است.

## ۴) تفاوت Dedicated و Cloud (Policy صریح و آزمون‌پذیر)

یک سیستم و یک Payload؛ تفاوت فقط در **Policy** است که از فیلد امضاشدهٔ `deploymentModel` انتخاب می‌شود (نه از پیکربندی محلی).

| موضوع | Dedicated | Cloud |
|---|---|---|
| نوع لایسنس (`LicenseKind`) | الزاماً `perpetual` | الزاماً `term`؛ `ExpiresAtUtc` = پایان قرارداد کلی |
| حق استفادهٔ ماژول | دائمی؛ بدون `accessUntilUtc` | وابسته به `accessUntilUtc` همان ماژول |
| پایان پشتیبانی یک ماژول | فقط پشتیبانی/Update جدید همان ماژول متوقف می‌شود؛ هیچ دسترسی بسته نمی‌شود | همان لحظه پایان `accessUntilUtc` ماژول است (پشتیبانی و حق استفاده در Cloud یکی‌اند) |
| تأثیر روی ماژول‌های دیگر | هیچ | هیچ؛ ماژول‌های دارای دورهٔ معتبر فعال می‌مانند |
| پایان قرارداد کلی | `NotApplicable` (Perpetual) | دسترسی عادی بسته؛ تمدید، مشاهدهٔ وضعیت قرارداد، بازیابی و خروجی داده برای نقش مجاز باز (D-098) |
| دورهٔ Grace | ندارد (D-059 بند ۷) | ندارد |
| سال/دورهٔ مالی | بی‌اثر | بی‌اثر |
| حذف داده | هرگز | هرگز |
| پس از تمدید معتبر | همان لحظه با Amendment جدید | همان لحظه با Amendment جدید |

نتیجهٔ تصمیم برای هر ماژول از یک تابع خالص و بدون I/O محاسبه می‌شود (طرح PR دوم): ورودی = Payload اعتبارسنجی‌شده + `CompanyReference` + کد ماژول + زمان؛ خروجی = `Allow` یا یک کد رد پایدار (`module_subscription_expired`، `module_not_entitled`، `company_not_entitled`، `subject_mismatch` و ...). این همان الگوی `EntitlementPolicyEngine` است و abstraction جدیدی نمی‌سازد.

## ۵) قرارداد Payload (`FormatVersion = 3`، افزایشی نسبت به v2)

نسخهٔ v3 از نظر **ساختار** ابرمجموعهٔ v2 است: هیچ فیلد v2 حذف نمی‌شود. اما **معنای دو فیلد در v3 عوض می‌شود** و باید صریحاً با Parser/Policy جدا و `FormatVersion=3` خوانده شود، نه با پارسر v2: `companyEntitlements[].modules` از «حق خریداری‌شده» به «تخصیص ⊆ حق Subject» و `supportUntilUtc`/`updatesUntilUtc` سطح بالا از «منبع تاریخ» به «خلاصهٔ اطلاعاتی». (اصلاح 2026-12-07: حق خریداری‌شده از `companyEntitlements[]` به `subjects[]` منتقل شد تا Subject بدون Company هم حق قابل‌امضا داشته باشد.)

```jsonc
{
  "formatVersion": 3,
  // ... همهٔ فیلدهای v2 بدون تغییر (licenseId, installationId, productCode, licenseKind,
  //     issuedAtUtc, notBeforeUtc, expiresAtUtc, graceDays, sequence, limits{maxCompanies},
  //     supportUntilUtc, updatesUntilUtc)
  "deploymentModel": "dedicated | cloud",            // جدید، اجباری، امضاشده
  "subjects": [                                        // جدید، اجباری (می‌تواند خالی باشد)
    {
      "subjectReference": "<opaque>",
      "subjectKind": "individual | legal",
      "moduleEntitlements": [                          // حق خریداری‌شده؛ می‌تواند خالی باشد؛ تنها منبع ماژول/Feature/دوره
        {
          "code": "finance",
          "terms": {
            "supportUntilUtc": "… | null",             // dedicated: property اجباری، null صریح = پشتیبانی ندارد؛ cloud: ممنوع
            "updatesUntilUtc": "… | null",             // dedicated: property اجباری، null صریح؛ cloud: ممنوع
            "accessUntilUtc":  "…"                     // cloud: اجباری؛ dedicated: ممنوع
          },
          "features": [ /* شکل LicenseFeatureEntitlement موجود؛ جزئیات کاتالوگ در PR دوم */ ]
        }
      ]
    }
  ],
  "companyEntitlements": [                             // تخصیص (مصرف) حق Subject به Company
    {
      "companyReference": "<opaque>",
      "subjectReference": "<opaque>",                  // جدید، اجباری؛ باید در subjects[] باشد
      "modules": ["finance"],                          // ⊆ ماژول‌های خریداری‌شدهٔ Subject (I1)؛ بدون دورهٔ جدا (I2)
      "features": [ /* ⊆ Featureهای خریداری‌شدهٔ Subject */ ],
      "maxUsers": 25
    }
  ]
}
```

قواعد اعتبارسنجی ساختاری v3 (fail-closed):

1. `deploymentModel` از `dedicated|cloud` و هماهنگ با `licenseKind` (Dedicated⇒`perpetual`، Cloud⇒`term`؛ OD-30 پیامد B5/B6 است).
2. `subjectReference`های `subjects[]` یکتا و `companyReference`ها یکتا؛ `subjectReference` هر Company باید در `subjects[]` باشد، وگرنه رد.
3. در هر Subject، `code` هر `moduleEntitlements` یکتا و از کدهای شناخته‌شدهٔ `LicenseSubsystemCodes` باشد.
4. **زیرمجموعه بودن و سقف مقداری (I1، I1b):** هر ماژول/Feature در `companyEntitlements[]` باید در حق خریداری‌شدهٔ همان Subject باشد و مجموع مقادیر تخصیص‌یافته از استخر بیشتر نشود؛ وگرنه `allocation_exceeds_purchase`. حق بدون تخصیص مجاز است (I4).
5. **دوره‌ها، Dedicated:** هر ماژول خریداری‌شده باید `terms` صریح با propertyهای `supportUntilUtc` و `updatesUntilUtc` داشته باشد (مقدار `null` صریح مجاز و یعنی «پشتیبانی/Update خریداری نشده یا تمام شده»). نبودن `terms` یا property **رد می‌شود و هرگز به تاریخ سطح Installation برنمی‌گردد** (اصلاح تناقض با B5). `accessUntilUtc` ممنوع.
6. **دوره‌ها، Cloud:** هر ماژول خریداری‌شده باید `accessUntilUtc` داشته باشد و از `ExpiresAtUtc` جلوتر نباشد. در Cloud پشتیبانی و حق استفاده یک دوره‌اند (B6)؛ بنابراین `supportUntilUtc` و `updatesUntilUtc` در `terms` ممنوع‌اند (نه «برابر یا نابرابر»).
7. `supportUntilUtc`/`updatesUntilUtc` سطح بالا در v3 فقط خلاصهٔ اطلاعاتی‌اند: هرگز منبع تصمیم یا fallback نیستند؛ اگر حاضر باشند باید در Dedicated برابر بیشینهٔ تاریخ‌های همان فیلد در تمام ماژول‌های `subjects[]` باشند و در Cloud غایب باشند؛ ناهمخوانی رد می‌شود.
8. تعداد `companyEntitlements[]` ≤ `limits.maxCompanies` (B4 جدا از مالکیت می‌ماند؛ این فقط سقف نصب است).
9. هیچ فیلد `parent*`، `holding*`، `ownership*` یا `fiscal*` در v3 مجاز نیست؛ عضو ناشناخته در canonical JSON رد می‌شود. همین قاعده باعث می‌شود هر عضو تخصیص مستقیم به Scope (مثل `scopeAllocations`) تا نسخهٔ بعدی قرارداد رد شود (GAP-S1).
10. تاریخ‌ها همه UTC با قالب canonical موجود.

**شکاف `GAP-S1` (ثبت‌شده، بدون تغییر شتاب‌زدهٔ Payload):** v3 بالا خرید شخص حقیقی بدون Company را به‌طور کامل امضا می‌کند (حق روی Subject)، ولی **تخصیص مستقیم به `AccountingScope` از نوع Individual را ندارد**. دلیل: Scope هنوز در Core وجود ندارد و ADR/طرح گذار S3-0 آن را تعریف نکرده است. راه آتی: عضو افزایشی (مثلاً `scopeAllocations[]` با `scopeReference`، `subjectReference`، زیرمجموعه ماژول‌ها) در یک `FormatVersion` بعدی، **پس از** تصویب ADR AccountingScope و پیاده‌سازی Core. ناسازگاری با v3 مستقیم نیست زیرا v3 عضو ناشناخته را fail-closed رد می‌کند. تا آن زمان خریدار حقیقی حق خود را امضا و ثبت می‌کند ولی استفادهٔ حسابداری مستقیم او `NotImplemented` است.

### ۵.۱ قاعدهٔ Amendment در v3 (جانشین `LicenseRevisionRules` برای v3؛ `Proposed`)

قاعدهٔ موجود برای دو Payload v2 مجموعهٔ `CompanyReference` را یکسان می‌خواهد (`company_references_changed`) و بنابراین افزودن Company را رد می‌کند. برای v3 قاعدهٔ زیر لازم است (پیاده‌سازی در PR دوم؛ v2 بدون تغییر می‌ماند):

| موضوع | قاعده |
|---|---|
| تغییرناپذیر | `LicenseId`، `InstallationId`، `ProductCode`، `deploymentModel`، `licenseKind`، و برای هر Subject موجود `subjectReference` و `subjectKind`. |
| افزایش `Sequence` | اکیداً بزرگ‌تر؛ هر Amendment امضاشدهٔ Vendor با همان زنجیرهٔ کلید موجود. |
| Subject بدون Company بعداً Company بگیرد؟ | **بله**، با دو گام مستقل و جابه‌جاپذیر: (۱) ایجاد Company محلی توسط کاربر مجاز در Customer (تابع `maxCompanies`، `CompanyAccessService` و اتصال معتبر `CompanyReference` در Provisioning/`CompanySetupRecords`)؛ (۲) Amendment امضاشدهٔ Vendor که ردیف `companyEntitlements[]` جدید با `subjectReference` موجود اضافه می‌کند. هیچ‌کدام به‌تنهایی دسترسی نمی‌دهد؛ مجوز Company نمی‌سازد و Company مجوز نمی‌گیرد مگر هر دو برقرار باشند. |
| مجاز در Amendment عادی (فقط افزایشی) | افزودن Company با Subject موجود؛ افزودن Subject مستقل جدید؛ افزودن ماژول/Feature به حق Subject؛ تمدید دوره‌ها (تاریخ بزرگ‌تر یا برابر؛ Cloud: همچنان ≤ `ExpiresAtUtc` که خود می‌تواند افزایش یابد)؛ افزودن ماژول/Feature به تخصیص موجود در سقف حق Subject. |
| ممنوع در Amendment عادی (هر کاهش) | حذف یا جابه‌جایی هر `CompanyReference` یا تغییر `subjectReference` آن (`company_subject_changed`، `company_references_removed`)؛ حذف ماژول/Feature از حق یا تخصیص؛ **کوتاه‌کردن دوره** از جمله تغییر تاریخ به `null` صریح در Dedicated و جلوآوردن `accessUntilUtc` یا `ExpiresAtUtc` (`term_shortened`)؛ **کاهش هر مقدار** (`maxUsers`، `MaxCount`، `EnumValue`، `limits.maxCompanies`) (`entitlement_reduced`)؛ تغییر نوع یا `deploymentModel`. افزایش مقدار فقط در سقف حق Subject (I1b) و فقط افزایشی مجاز است. |
| کاهش/لغو | فقط از مسیر تجاری امضاشدهٔ لغو/کاهش با علت و تاریخچهٔ Vendor (مسیر Amendment و revocation-aware validator موجود در `main`)؛ تغییر فرم یا برداشتن تیک در UI هرگز حق صادرشده را حذف نمی‌کند. جزئیات کدهای علت v3 در طرح PR صدور. |
| کنترل زیرمجموعه بودن | بعد از هر Amendment، قواعد ۴ تا ۶ بالا از نو اعتبارسنجی می‌شوند؛ تخصیص جدید نمی‌تواند از حق Subject بیشتر باشد (I1). |
| ارتقای v2→v3 | Amendment عادی نیست. فقط «ارتقای قرارداد» صریح با نگاشت Subject که اپراتور Vendor می‌دهد (§۷)؛ مجموعهٔ `CompanyReference` و ماژول‌های هر Company دست‌نخورده می‌ماند و هیچ Subject حدسی ساخته نمی‌شود. |

**تثبیت ارجاع‌ها پس از صدور:** `SubjectReference` از لحظهٔ ورود به اولین Payload امضاشدهٔ صادرشده تغییرناپذیر است. `CompanyReference` از لحظهٔ ورود به Payload صادرشده تغییرناپذیر است و فقط وقتی دسترسی می‌دهد که اتصال معتبر به Company محلی داشته باشد (قاعدهٔ موجود: `CompanyReference` بدون binding معتبر به Company محلی تبدیل نمی‌شود). پیش از صدور، هر دو فقط Draft در Vendor هستند.

### سازگاری نسخه‌ها

| سناریو | رفتار |
|---|---|
| Customer قدیمی (v1/v2) با Envelope v3 | `IsSupportedFormatVersion` رد می‌کند (fail-closed)؛ نصب قبلی دست‌نخورده می‌ماند |
| Customer جدید با Envelope v1/v2 | بدون تغییر؛ `ResolveCompany` همان رفتار v2 |
| لایسنس v2 موجود | معتبر می‌ماند؛ **به Subject حدسی نگاشت نمی‌شود**؛ رفتار قبلی تا ارتقای صریح (§۵.۱) |
| Amendment v3 | طبق §۵.۱ |

## ۶) ترتیب Rollout (جلوگیری از شکستن نصب‌های موجود؛ بازنویسی 2026-12-07)

**قاعدهٔ قطعی:** هیچ صدور v3 در Vendor، حتی در Staging برای کاربر واقعی، پیش از اجرای واقعی و تأییدشدن Enforcement Customer مجاز نیست. در Cloud، صدور پیش از اعمال `accessUntilUtc` در مسیر واقعی عملیات ممنوع است، زیرا ماژول منقضی می‌تواند قابل‌استفاده بماند.

| گام | محتوا | شرط عبور |
|---|---|---|
| ۱ | PR دوم: Parser و Validator Customer برای v3 + تابع خالص Policy؛ پشت فلگ خاموش؛ رفتار v1/v2 بدون تغییر | آزمون قراردادی v3، جهش‌آزمایی، CI سبز؛ آزمون `PayloadFormatVersion3_IsNotSupportedYet...` عمداً به‌روز شود |
| ۲ | PR سوم: Enforcement Runtime Customer برای **Module و Feature** (اتصال Policy به `CompanyModuleActivationService` و گیت Feature) | آزمون Integration شامل `company_not_entitled`، `module_not_entitled`، `allocation_exceeds_purchase`؛ CI |
| ۳ | PR چهارم: کنترل `accessUntilUtc` در **مسیرهای واقعی عملیات** (بر پایهٔ `ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md`، نه فقط فعال‌سازی)، همراه با مسیر تمدید/وضعیت/بازیابی/خروجی داده که باز می‌ماند (D-098) | آزمون برای هر Call site فهرست‌شده؛ تأیید مالک روی این گام (پیش‌تر در طرح «PR چهارم نیازمند تأیید جدا»بود) |
| ۴ | انتشار Customer + فعال‌سازی فلگ و **تأیید readiness در هر Installation هدف**: نسخهٔ نصب‌شده، فلگ روشن، Enforcement فعال | شاهد قابل بازرسی برای هر Installation؛ Installation بدون شاهد هدف صدور نیست. سازوکار شاهد (بازاستفاده از وضعیت/فرمان عملیاتی موجود، بدون جدول موازی) در طرح PR پنجم تعیین می‌شود |
| ۵ | PR پنجم: صدور v3 در Vendor پشت Gate دوکلیدی (فلگ پیکربندی + قفل کدی `CustomerConsumerReady`) و رد صدور برای Installation بدون readiness با کد پایدار `customer_enforcement_not_ready` | در Production قفل کدی بسته می‌ماند تا گام ۷ |
| ۶ | تست End-to-End در Staging با سناریوهای §۸ (شامل Subject بدون Company، Dedicated، Cloud، Amendment افزودن Company) با فلگ فقط-Staging | گزارش اجرا با خروجی واقعی؛ اجرا نشده = اجرا نشده |
| ۷ | تأیید نهایی مالک؛ ثبت در ADR و سپس باز شدن Gate Production | تصمیم صریح مالک |

**قاعدهٔ fail-closed سمت Customer (`Proposed`):** Customer فقط وقتی Envelope v3 را می‌پذیرد که Enforcement Module/Feature و کنترل `accessUntilUtc` در همان نصب **فعال** باشد (نه فقط فلگ مصرف‌کنندهٔ v3). اگر بعداً Enforcement خاموش یا Rollback شود، Envelope v3 نصب‌شده fail-closed می‌شود (وضعیت محدود/رد، نه اجازهٔ بی‌قید)، زیرا شاهد readiness گام ۴ فقط لحظه‌ای است و دائمی نیست.

هیچ گامی Migration روی دیتابیس مشتری اجرا نمی‌کند. **ریل جدا:** تخصیص مستقیم Individual Scope (GAP-S1) از هر دو ریل بالا مستقل است و فقط پس از ADR AccountingScope، ممیزی S3-0 و پیاده‌سازی Core، با `FormatVersion` بعدی وارد می‌شود.

## ۷) طرح Schema و Migration (فقط طرح؛ هیچ‌کدام در این PR ساخته نشد)

اصل: **جدول موازی نساز**. ستون‌ها و جدول موجود در صورت امکان بازاستفاده می‌شوند.

### Vendor (Migration افزایشی، Nullable، بدون Backfill خودکار)

| تغییر | دلیل / بازاستفاده |
|---|---|
| جدول جدید `VendorLicenseSubjects` (`Id`، `CustomerId` FK، `SubjectReference` یکتا، `SubjectKind`، `Descriptor`، `Status`، `CreatedAtUtc`، `RowVersion`) | تنها مفهوم واقعاً جدید. `Customer` یکی است ولی ممکن است چند خریدار حقوقی مستقل داشته باشد. شناسهٔ ملی/کد ملی همچنان فقط در `VendorCustomers` می‌ماند. |
| بازاستفاده از `VendorLicense.CompanyEntitlementsDraftJson` برای Draft v3 (افزودن `subjects[].moduleEntitlements[].terms` و `subjectReference` تخصیص‌ها داخل JSON؛ اصلاح 2026-12-07) | بدون ستون جدید؛ سقف ۶۴ KiB و اعتبارسنجی ساختاری موجود؛ اگر اندازهٔ Draft v3 از سقف بیشتر شود، تصمیم جدا لازم است |
| بازاستفاده از `VendorInstallation.DeploymentType` برای `deploymentModel` | مقدارهای `Dedicated`/`Cloud` همین الان اعتبارسنجی می‌شوند (G7)؛ ستون جدید نیاز نیست |
| بدون ستون جدید برای پایان قرارداد Cloud | همان `VendorLicense.ValidUntilUtc` / `ExpiresAtUtc` Payload |
| تمدید پشتیبانی/دورهٔ هر ماژول | از مسیر موجود Amendment (`VendorLicenseAmendmentRequest`) با تغییر `terms` روی حق Subject (§۵.۱)؛ تاریخچهٔ صدور و تمدید حذف نمی‌شود |
| `AccountingScope` | **هیچ جدول یا ستونی در این طرح نیست.** Schema Core فقط پس از ADR جدا، ممیزی S3-0 و طرح گذار مصوب (AGENTS 5.3) طراحی می‌شود. |

برای داده‌های قدیمی: **هیچ Subject به‌صورت خودکار ساخته نمی‌شود.** فهرست موارد مبهم برای Backfill دستی:

- لایسنس‌هایی که مشتریشان `CustomerType = NULL` است (ساخته‌شده قبل از D-127).
- لایسنس‌هایی با چند `Company` که معلوم نیست همگی یک خریدار دارند یا چند خریدار مستقل.
- لایسنس‌های Cloud با `LicenseKind = perpetual` و Dedicated با `term` (ناسازگار با بخش ۴).
- نصب‌هایی که `DeploymentType = NULL` دارند.

هر مورد باید توسط اپراتور Vendor و با Audit تصمیم بگیرد؛ ابزار Backfill فقط گزارش (dry-run) می‌دهد.

### Customer

هیچ جدول جدیدی لازم نیست: `CompanySetupRecords` نگاشت `Company ↔ CompanyReference` را دارد و `SubjectReference` از Payload امضاشدهٔ جاری resolve می‌شود (مرجع حقیقت همان Envelope است، نه یک جدول محلی قابل دست‌کاری). بنابراین Migration Customer برای این مدل پیش‌بینی نمی‌شود.

## ۸) نگاشت معیارهای پذیرش به رفتار (و پوشش آزمون)

| # | سناریو | رفتار هدف (v3) | پوشش در این PR |
|---|---|---|---|
| ۱ | شخص حقیقی بدون Company، با حق خریداری‌شده | `subjects=[individual با moduleEntitlements]`، `companyEntitlements=[]`؛ مجوز معتبر، حق امضاشده، Company صوری ساخته نمی‌شود، هیچ دسترسی Company ایجاد نمی‌شود | **غیرآزموده (طراحی تا PR دوم).** آزمون فعلی فقط رفتار **v2** را قفل می‌کند (فهرست خالی معتبر است و `company_not_entitled` می‌دهد)؛ مدل کردن Subject با حق خریداری‌شده نیازمند کد v3 است و در این PR نیست |
| ۲ | مادر خرید می‌کند، زیرمجموعه نه | زیرمجموعه Subject جدا دارد یا اصلاً ردیف entitlement ندارد ⇒ `company_not_entitled` | ✅ آزمون `EntitlementPolicyEngine` |
| ۳ | دو شرکت مستقل، ماژول‌های متفاوت | هر Company با Subject خودش و `modules` خودش | ✅ آزمون |
| ۴ | Dedicated، چهار ماژول، فقط یکی تمدید | هر چهار `Allow`؛ پشتیبانی فقط یک ماژول تمدید | ✅ آزمون Perpetual با پشتیبانی منقضی؛ per-module در PR دوم |
| ۵ | همان وضعیت در Cloud | فقط ماژول با `accessUntilUtc` معتبر `Allow` | طراحی (بدون کد v3 در این PR) |
| ۶ | قرارداد کلی Cloud منقضی | `Restricted` ⇒ دسترسی عادی بسته؛ مسیر تمدید/بازیابی باز (D-098) | ✅ آزمون `Restricted` پس از انقضا؛ گیت در PR چهارم |
| ۷ | سال مالی جدید | هیچ اثری | ✅ آزمون قفل «فیلد مالی در Payload نیست» |
| ۸ | تمدید | Amendment با Sequence بزرگ‌تر ⇒ دسترسی طبق entitlement جدید | قاعدهٔ موجود `LicenseRevisionRules`؛ آزمون‌های قبلی |
| ۹ | شرکت دیگر | Company بدون ردیف `company_not_entitled` | ✅ آزمون (فقط انکار دسترسی) |
| ۹b | عدم حذف داده پس از انقضا/پایان پشتیبانی (B8) | هیچ مسیر حذف داده در اثر انقضا | **غیرآزموده در این PR؛** آزمون‌ها فقط انکار دسترسی را می‌سنجند، نه سلامت داده‌های ذخیره‌شده. شاهد باید در PR اجرای Runtime بیاید |
| ۱۰ | افزودن Company به Subject بدون Company | Amendment طبق §۵.۱؛ بدون تغییر تخصیص‌های قبلی؛ تنها با دو گام محلی + امضاشده | طراحی؛ غیرآزموده (قاعدهٔ موجود v2 این حالت را رد می‌کند) |
| ۱۱ | تبدیل شخص حقیقی به حقوقی | Scope جدید و خالی؛ داده و مجوز قبلی دست‌نخورده؛ هیچ انتقال خودکار | طراحی (§۳.۱)؛ `NotImplemented` |
| ۱۲ | تخصیص بیش از خرید | `allocation_exceeds_purchase` | طراحی؛ غیرآزموده |

آزمون‌های این PR فقط **قرارداد فعلی** را قفل می‌کنند (invariantهایی که PR دوم نباید بشکند)؛ چون v3 هنوز در کد نیست، قواعد صرفاً v3 (`subjects[].moduleEntitlements`، `terms`، `subjectReference`) آزمون ندارند و این محدودیت صریحاً گزارش می‌شود.

## ۹) تصحیح ارجاع D-094 (پیشنهاد، نه اجرا)

مبنای قید «Trade فقط شرکت‌محور» D-059 + قرارداد v2 است. D-094 فقط سیاست opt-in اجرای Migration Trade (H2) است و همهٔ ارجاع‌های مستنداتی آن در `docs/` (TRADE_S3_READINESS، PHASE_0، DECISIONS و ...) به همین معنا درست‌اند؛ یک استثنا در سند تاریخی `docs/WORK_LOG.md` (خط ~4589: «دروازهٔ D-094 برای Trade در سطح نصب (`trade_requires_company_scope`)») قید شرکت‌محور را به D-094 نسبت می‌دهد؛ WORK_LOG Append-only است و بازنویسی نمی‌شود و این بند تصحیح آن است. سایر اسناد `docs/` چنین نسبتی نمی‌دهند. ارجاع‌های **نادرست** فقط در کد/UI/آزمون و handoff تاریخی PR #898 هستند (بررسی 2026-12-07 روی `main@2676ca6`):

| فایل | نوع |
|---|---|
| `Vendor/Vendor.Host/Authorization/VendorBusinessEndpoints.cs` (کامنت و پیام `reason` در خطوط ~947 و ~956) | کد/پیام API |
| `Vendor/Vendor.Web/src/lib/subsystemCatalog.ts` (کامنت و `description`) | کد + متن UI |
| `Vendor/Vendor.Web/src/LicenseForm.tsx` (کامنت‌ها و سه پیام فارسی) | کد + متن UI |
| `tests/Licensing.Contracts.Tests/CustomerProvisioningPackageValidatorTests.cs` و `tests/Vendor.Host.Tests/VendorLicenseConfigurationHttpIntegrationTests.cs` | کامنت آزمون |
| `Licensing.Contracts/LicenseSubsystemCodes.cs` (خط ~29)، `Licensing.Contracts/CustomerProvisioningPackageValidator.cs` (خط ~26) | کامنت کد |
| `docs/WORK_LOG.md` (خط ~4589) | ثبت تاریخی Append-only |
| `docs/handoffs/UNNUMBERED-vendor-license-configuration-phase1.md` (خطوط ~12 و ~47: «ذیل D-059/D-060/D-094/D-127») | سند تاریخی؛ بازنویسی نمی‌شود، فقط این بند تصحیح را ثبت می‌کند |

(ارجاع `CustomerSchema.cs:32` و آزمون `DatabaseUpgradeSqlServerTests.cs:184` به D-094 درست است: Migration Trade.) **اصلاح این ارجاع‌ها عمداً در این PR انجام نشد**، چون قید PR تغییر هیچ کد/متن UI اجرایی Vendor یا Customer نیست؛ فایل handoff تاریخی هم بازنویسی نمی‌شود. پیشنهاد: PR کوچک جدا که فقط ارجاع را به «D-059/قرارداد v2» عوض کند (رشتهٔ `reason` API و متن UI جزو رفتار قابل‌مشاهده‌اند و باید در همان PR با آزمون هماهنگ شوند).

## ۱۰) ریسک‌ها و موارد باز

| شناسه | مورد | وضعیت (2026-12-07) |
|---|---|---|
| OD-30 | آیا Dedicated همیشه `perpetual` و Cloud همیشه `term` است؟ | **`Accepted` به‌عنوان invariant پیامد B5/B6** (اصلاح: دیگر سؤال باز نیست). دامنه: صدور و اعتبارسنجی v3؛ لایسنس‌های v1/v2 موجود دست‌نخورده می‌مانند و ترکیب ناسازگار قدیمی با گزارش Backfill دستی (§۷) رسیدگی می‌شود. |
| OD-31 | شکل استفادهٔ شخص حقیقی بدون Company | **`Accepted`** (تصمیم مالک؛ B10). جزئیات معماری `AccountingScope` (§۳.۱) `Proposed` و پیاده‌سازی `NotImplemented` است؛ ADR جدا و ممیزی S3-0 لازم است. |
| OD-32 | آیا پشتیبانی Dedicated باید در Payload ثبت شود یا فقط داده تجاری Vendor بماند؟ | `NeedsApproval`. اگر ثبت شود، §۵ قاعدهٔ ۵ (terms صریح بدون fallback) الزامی است. |
| OD-33 | سیاست انتقال/ادغام Subject (فروش شرکت، تغییر خریدار) | `NeedsApproval` |
| OD-34 | کدام ماژول‌ها برای Scope از نوع Individual مجازند و سقف تخصیص Scope چیست؟ | `NeedsApproval`؛ پیش‌فرض تا تصمیم: `finance` برای Individual مجاز (به‌حکم B10)، سایر ماژول‌ها فقط Company؛ Trade همیشه Company (D-059). |
| GAP-S1 | تخصیص مستقیم به `AccountingScope` در Payload | شکاف ثبت‌شده؛ نه OD؛ در `FormatVersion` بعدی پس از ADR Scope و Core (§۵). |

ریسک اصلی: نصب‌های قدیمی Envelope v3 را رد می‌کنند؛ ترتیب بخش ۶ اجباری است. ریسک دوم: انتخاب `deploymentModel` از Payload به‌جای پیکربندی محلی باعث می‌شود نصبی که پیکربندی‌اش با Payload نمی‌خواند fail-closed شود؛ این رفتار عمدی است (G5) و باید در Runbook اعلام شود. ریسک سوم: انتقال حق به Subject، Draft v3 را بزرگ‌تر می‌کند؛ سقف ۶۴ KiB باید در PR صدور بررسی شود.

## ۱۱) تاریخچهٔ اصلاحیه‌ها (Append-only)

| تاریخ | تغییر | علت |
|---|---|---|
| 2026-12-07 (نسخهٔ اول) | طرح پایه: Payload v3 با `moduleTerms` داخل `companyEntitlements[]`، قاعدهٔ fallback پشتیبانی از سطح Installation، ترتیب Rollout چهارگامی، OD-30 `NeedsApproval`، راهکار «Company نوع شخص حقیقی» | نسخهٔ commit `8f1e9a4` |
| 2026-12-07 (اصلاحیه) | (۱) حق خریداری‌شده از `companyEntitlements[]` به `subjects[].moduleEntitlements[]` منتقل شد و تخصیص فقط زیرمجموعه است؛ (۲) fallback پشتیبانی حذف و `terms` صریح الزامی شد، Cloud فقط `accessUntilUtc` دارد؛ (۳) قاعدهٔ Amendment v3 (§۵.۱)؛ (۴) `AccountingScope` و B10 و OD-31 `Accepted`؛ راهکار Company نوع شخص حقیقی `Rejected`؛ (۵) OD-30 به invariant؛ (۶) Rollout هفت‌گامی با Enforcement Customer پیش از صدور Vendor؛ (۷) ستون پوشش آزمون صادقانه‌تر شد (عدم حذف داده و Subject با حق غیرآزموده) | بازبینی معماری مالک و CodeRabbit روی PR #906؛ تصمیم مالک دربارهٔ شخص حقیقی |

## پیوست الف) متن نسخهٔ اول (Superseded؛ commit `8f1e9a4`؛ برای حفظ تاریخچه)

> این پیوست عیناً از نسخهٔ اول گرفته شده و **منسوخ** است. در تعارض، §۳.۱ تا §۶ و §۱۰ نسخهٔ جاری مقدم‌اند. بخش‌های بدون تغییر (§۱ تا §۲ و §۷) تکرار نمی‌شوند.

### الف‑۱) §۳ مدل هدف (نسخهٔ اول)

## ۳) مدل هدف

```
Customer (VendorCustomer: Individual | Legal)           ← Vendor CRM، موجود
   └── License Subject (SubjectReference، opaque)        ← جدید: خریدار واقعی نرم‌افزار
         ├── Module entitlement (کد + دوره‌های مستقل)   ← در Payload v3
         └── Company allocation: 0..n × CompanyReference ← هر Company دقیقاً یک Subject
Installation (Dedicated | Cloud) ── maxCompanies         ← محل نصب؛ جدا از مالکیت
```

قواعد ثابت:

1. هر `CompanyReference` دقیقاً به یک `SubjectReference` تعلق دارد؛ هر Subject می‌تواند صفر یا چند Company داشته باشد (صفر = خریدار حقیقی که هنوز واحد حسابداری نساخته).
2. entitlement هر Company فقط از ماژول‌های **همان Subject** تغذیه می‌شود. هیچ فیلد `Parent`/`Holding`/`Ownership` در قرارداد لایسنس وجود ندارد و نباید اضافه شود.
3. `maxCompanies` ویژگی Installation است و به Subject وابسته نیست.
4. هیچ کلید یا تاریخ entitlement به سال/دورهٔ مالی وابسته نیست.
5. `SubjectReference` شناسهٔ opaque ساخت Vendor است؛ نام، شناسهٔ ملی، کد ملی یا هیچ داده شخصی در Payload نمی‌آید (همان اصل `CompanyReference`).

### الف‑۲) §۵ تا §۶ (نسخهٔ اول)

## ۵) قرارداد Payload (`FormatVersion = 3`، افزایشی نسبت به v2)

نسخهٔ v3 **ابرمجموعهٔ v2** است. هیچ فیلد v2 حذف یا معنایش عوض نمی‌شود.

```jsonc
{
  "formatVersion": 3,
  // ... همهٔ فیلدهای v2 بدون تغییر (licenseId, installationId, productCode, licenseKind,
  //     issuedAtUtc, notBeforeUtc, expiresAtUtc, graceDays, sequence, limits{maxCompanies},
  //     supportUntilUtc, updatesUntilUtc)
  "deploymentModel": "dedicated | cloud",          // جدید، اجباری، امضاشده
  "subjects": [                                      // جدید، اجباری (می‌تواند خالی باشد)
    { "subjectReference": "<opaque>", "subjectKind": "individual | legal" }
  ],
  "companyEntitlements": [
    {
      "companyReference": "<opaque>",
      "subjectReference": "<opaque>",              // جدید، اجباری؛ باید در subjects[] باشد
      "modules": ["finance", "sales"],             // بدون تغییر؛ همچنان مرجع «چه ماژولی خریداری شده»
      "moduleTerms": [                              // جدید، اختیاری؛ دورهٔ مستقل هر ماژول
        { "code": "finance",
          "supportUntilUtc": "…",                  // Dedicated: اطلاعاتی؛ Cloud: باید برابر accessUntilUtc باشد یا نباشد
          "updatesUntilUtc": "…",
          "accessUntilUtc":  "…" }                 // فقط Cloud؛ در Dedicated ممنوع
      ],
      "maxUsers": 25,
      "features": [ /* بدون تغییر */ ]
    }
  ]
}
```

قواعد اعتبارسنجی ساختاری v3 (fail-closed):

1. `deploymentModel` از `dedicated|cloud` و هماهنگ با `licenseKind` (Dedicated⇒`perpetual`، Cloud⇒`term`).
2. `subjectReference` هر Company باید در `subjects[]` باشد؛ `subjectReference`های تکراری و Companyهای تکراری رد می‌شوند. نبودن Subject برای Company = رد.
3. هر `code` در `moduleTerms` باید در `modules[]` همان Company باشد و تکراری نباشد؛ `moduleTerms` برای ماژول خارج از `modules[]` رد می‌شود.
4. در `dedicated` وجود `accessUntilUtc` رد می‌شود. در `cloud` هر ماژول در `modules[]` باید `accessUntilUtc` داشته باشد و نباید از `ExpiresAtUtc` کل جلوتر باشد.
5. ماژولی که در `moduleTerms` نیامده، تاریخ پشتیبانی را از `supportUntilUtc` سطح Installation به ارث می‌برد (سازگاری با v2).
6. هیچ فیلد `parent*`، `holding*`، `ownership*` یا `fiscal*` در v3 مجاز نیست (عضو ناشناخته در canonical JSON همین الان رد می‌شود).
7. تاریخ‌ها همه UTC با قالب canonical موجود.

### سازگاری نسخه‌ها

| سناریو | رفتار |
|---|---|
| Customer قدیمی (v1/v2) با Envelope v3 | `IsSupportedFormatVersion` رد می‌کند (fail-closed)؛ نصب قبلی دست‌نخورده می‌ماند |
| Customer جدید با Envelope v1/v2 | بدون تغییر؛ `ResolveCompany` همان رفتار v2 |
| لایسنس v2 موجود | معتبر می‌ماند؛ **به Subject حدسی نگاشت نمی‌شود**؛ رفتار قبلی تا Amendment صریح |
| Amendment | `LicenseId`/`InstallationId`/`ProductCode`، `SubjectReference` و `CompanyReference`های قبلی تغییرناپذیرند؛ Sequence افزایشی (قاعدهٔ موجود `LicenseRevisionRules`) |

## ۶) ترتیب Rollout (جلوگیری از شکستن نصب‌های موجود)

1. PR دوم: افزودن v3 به `Licensing.Contracts` (Parser/Validator/Policy خالص) و مصرف در Customer، **پشت فلگ خاموش** و بدون تغییر رفتار v1/v2.
2. انتشار Customer جدید. تا وقتی همهٔ نصب‌های هدف به‌روز نشده‌اند، Vendor نباید v3 صادر کند.
3. PR سوم: صدور v3 در Vendor پشت Gate دوکلیدی (مانند v5 Provisioning: فلگ پیکربندی + قفل کدی `CustomerConsumerReady`).
4. PR چهارم: اتصال Runtime Gate/Module Activation به Policy؛ نیازمند تأیید جدا.
5. هیچ مرحله‌ای Migration روی دیتابیس مشتری اجرا نمی‌کند.

### الف‑۳) §۸ ردیف‌های ۱ و ۹ و بند §۹ و جدول §۱۰ (نسخهٔ اول)

| ۱ | شخص حقیقی بدون Company | `subjects=[individual]`، `companyEntitlements=[]`؛ مجوز معتبر است و Company صوری ساخته نمی‌شود | طراحی؛ آزمون ساختار فعلی (Payload با فهرست خالی معتبر است) |
| ۹ | حذف داده/شرکت دیگر | هیچ مسیر حذف؛ Company دیگر `company_not_entitled` | ✅ آزمون |

## ۹) تصحیح ارجاع D-094 (پیشنهاد، نه اجرا)

مبنای قید «Trade فقط شرکت‌محور» D-059 + قرارداد v2 است. پیشنهاد PR کوچک جدا: اصلاح کامنت‌ها و متن UI از «D-094» به «D-059/D-137». این PR کد را تغییر نمی‌دهد.

## ۱۰) ریسک‌ها و موارد باز

| شناسه | مورد | وضعیت |
|---|---|---|
| OD-30 | آیا Dedicated همیشه `perpetual` و Cloud همیشه `term` است؟ (D-127 این را `NeedsApproval` گذاشته) | `NeedsApproval` |
| OD-31 | شکل «واحد حسابداری شخص حقیقی» در Core بدون Company صوری | `NeedsApproval` (ADR جدا) |
| OD-32 | آیا پشتیبانی Dedicated باید در Payload ثبت شود یا فقط داده تجاری Vendor بماند (D-097 بند ۴: جایگزین Envelope نمی‌شود) | `NeedsApproval` |
| OD-33 | سیاست انتقال/ادغام Subject (فروش شرکت، تغییر خریدار) و اثر آن بر `SubjectReference` تغییرناپذیر | `NeedsApproval` |

ریسک اصلی: نصب‌های قدیمی Envelope v3 را رد می‌کنند؛ ترتیب بخش ۶ اجباری است. ریسک دوم: انتخاب `deploymentModel` از Payload به‌جای پیکربندی محلی باعث می‌شود نصبی که پیکربندی‌اش با Payload نمی‌خواند fail-closed شود؛ این رفتار عمدی است (G5) و باید در Runbook اعلام شود.
