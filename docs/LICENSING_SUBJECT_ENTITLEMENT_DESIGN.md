# طراحی License Subject و Entitlement بر پایهٔ مدل تجاری Dedicated و Cloud — `Proposed`

> **وضعیت سند:** طراحی فنی PR مرحلهٔ اول. قواعد کسب‌وکار بخش ۱ با دستور صریح مالک (2026-12-07) `Accepted` هستند؛ قرارداد Payload، Schema و Policy این سند `Proposed` است و تا تأیید صریح مالک اجرا نمی‌شود. **هیچ کد Runtime، Migration، Schema یا رفتار دسترسی در این PR تغییر نکرده است.** مرجع تصمیم: [D-137](DECISIONS.md).
>
> **یکپارچه‌سازی 2026-12-07 (PR #906 + شاخهٔ follow-up):** حق خریداری‌شده روی Subject با واژگان `modules/features/moduleTerms` (مصوب اصلاحیهٔ D-137) و قواعد تناظر اعتبارسنجی؛ `AccountingScope` و B10 افزوده؛ قاعدهٔ Amendment v3؛ ترتیب Rollout هشت‌گامی؛ OD-31 `Accepted`، OD-34/OD-35 باز. فهرست تغییرات §۱۱، متن پیشین §۱۲ (پیوست الف). همچنان هیچ کد، Schema، Migration، API یا Gate تغییر نکرده است.
>
> **مبنا:** `main@2676ca6`. هر ادعای «وضعیت فعلی» با فایل و خط کد همان Commit راستی‌آزمایی شده است. چهار سطح شاهد جدا نگه داشته شده‌اند: **تصمیم** (ADR)، **سند**، **قرارداد پیاده‌شده** (کد `Licensing.Contracts`)، **رفتار واقعی Runtime** (کد `Server`). وجود یک فیلد در Payload به معنی اجرای آن نیست.
>
> **اصلاحیهٔ مالک 2026-12-08 (D-137، Append-only):** هر Subject حقوقی در v3 باید دقیقاً یک Company داشته باشد؛ Subject حقوقی بدون Company یا با چند Company رد می‌شود (`legal_subject_requires_exactly_one_company`). Subject حقیقی می‌تواند صفر یا چند Company داشته باشد، اما هر Company فقط به یک Subject متصل است. این قاعده در متن جاری §۳ و §۵ اعمال شده و در تاریخچهٔ پیوست الف حذف یا بازنویسی نشده است.

> **بازبینی تثبیت 2026-12-08 (PR #923، Append-only):** ارتقای `v1 → v3` بدون مسیر تبدیل صریح با `payload_format_upgrade_not_supported` رد می‌شود؛ `v2 → v3` فقط با حفظ کامل CompanyReferenceها و entitlementها و بدون کاهش MaxCompanies/پایان قرارداد مجاز است و `v3 → v2` ممنوع باقی می‌ماند. Subject حقیقی با `modules=[]` و صفر Company یک Draft و شکل ساختاری Payload معتبر است، نه اعطای دسترسی Runtime؛ UI اکنون همان قرارداد را اجرا می‌کند. صدور واقعی v3 و Amendment v3 همچنان با Gate ثابت `customer_enforcement_not_ready` بسته‌اند. اجرای SQL Server، مرورگر واقعی و شواهد Staging/HSM در این بازبینی به‌طور مستقل تأیید نشده‌اند و به‌تنهایی از سبزبودن CI نتیجه‌گیری نمی‌شود.
>
> **شواهد مرورگر 2026-12-08 (Append-only):** اجرای واقعی Chromium روی UI فروشنده با پاسخ‌های API fixtureشده انجام شد؛ رندر Cloud v3، Editorهای Subject/Company، تاریخ شمسی، پیش‌نمایش Amendment، مسیر Reject برای Snapshot نامعتبر و جلوگیری از ارسال دوباره ثبت شد. این شواهد `docs/handoffs/pr923-browser-verification.md` و تصاویر پیوست است و E2E زنده با SQL/API، Staging، HSM یا Production Key محسوب نمی‌شود.

> **پیاده‌سازی Vendor 2026-12-08 (PR #923، Append-only):** ذخیره‌سازی Subject، Draft/API، ساخت و بازبینی Envelope v3 و Amendment افزایشی `v3Entitlements` با BaseSequence، hash، دلیل، Idempotency و ارتباط Envelope صادرشده اضافه شده‌اند. این تغییر Runtime مشتری را فعال نمی‌کند: Gate صدور Vendor با `customer_enforcement_not_ready` بسته است و Production/HSM/Staging بدون شاهد مستقل `Operational Pending` می‌مانند. متن‌های تاریخی «هیچ کد/Schema تغییر نکرده» وضعیت PRهای طراحی پیشین را توصیف می‌کنند، نه این follow-up.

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
| B10 | **(تصمیم قطعی مالک، 2026-12-07)** شخص حقیقی باید بتواند **بدون داشتن Company** نرم‌افزار حسابداری را بخرد، مجوز مستقل بگیرد، مستقیماً از آن استفاده کند و اطلاعات، اسناد و دوره‌های مالی مستقل داشته باشد. Company صوری ساخته نمی‌شود. Trade همچنان شرکت‌محور و تابع D-059 است؛ B10 به‌تنهایی مجوز Trade بدون Company نمی‌دهد. |

## ۲) وضعیت واقعی و مغایرت‌ها

### ۲.۱ پاسخ به شش پرسش بررسی

| # | پرسش | پاسخ بر پایهٔ کد | شاهد |
|---|---|---|---|
| ۱ | آیا مدل فعلی فقط `Company` را صاحب entitlement می‌شناسد؟ | **بله در قرارداد.** `LicensePayload` v2 فقط `CompanyEntitlements[]` با کلید `CompanyReference` دارد؛ هیچ فیلدی برای خریدار (Subject) نیست. در Vendor، مالکیت تجاری فقط `VendorLicense.CustomerId` است. | `Licensing.Contracts/LicensePayload.cs`، `CompanyLicenseEntitlement.cs`؛ `Vendor.Persistence/Domain/VendorBusinessEntities.cs:89-132` |
| ۲ | آیا مشتری حقیقی بدون `Company` صوری پشتیبانی می‌شود؟ | **جزئی.** Vendor نوع `Individual`/`Legal` را در `VendorCustomer.CustomerType` نگه می‌دارد (D-127)، اما Payload بدون `Company` هیچ ماژولی را نمی‌تواند اعطا کند (`CompanyEntitlements` خالی = بدون حق). در Customer هم هر دسترسی ماژول از `CompanyModuleActivationService` و `Company` می‌گذرد. هسته (`Core`) داده حسابداری را فقط داخل `Company` نگه می‌دارد. | `EntitlementPolicyEngine.ResolveCompany`؛ `CompanyModuleActivationService.cs` |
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
| G8 | **انحراف مستند:** کد و UI قید «فقط شرکت‌محور بودن `TRADE_IMPORT`» را به D-094 نسبت می‌دهند (`LicenseSubsystemCodes.cs`، `CustomerProvisioningPackageValidator.cs`، متن فرم Vendor، handoff PR #898)، اما D-094 سیاست opt-in اجرای Migration برای Trade است. مبنای واقعی قید D-059 و قرارداد v2 است. | سند ↔ کد | ارجاع گمراه‌کننده؛ در این PR فقط ثبت می‌شود (بخش ۹). |
| G9 | `docs/LICENSING.md` بخش ۴ هنوز `modules[]` را فقط چهار کد v1 توصیف می‌کند و «ماژول لایسنس نصب» را `NotImplemented` می‌نامد، در حالی که قرارداد v2، Vendor و Customer مصرف‌کننده در `main` هستند. | سند ↔ کد | سند قدیمی؛ فقط یادداشت اضافه می‌شود، متن قبلی حذف نمی‌شود. |
| G10 | `FiscalPeriod*` فقط در بستهٔ **Provisioning** برای ساخت دورهٔ اولیهٔ شرکت هست و در Payload لایسنس یا کلید entitlement نیست؛ `ParentCompanyReference` فقط متادیتای ساخت شرکت است و در `EntitlementPolicyEngine.ResolveCompany` استفاده نمی‌شود. | قرارداد | B3 و B7 امروز از نظر ساختاری برقرارند؛ باید با آزمون قفل شوند (بخش ۸). |

### ۲.۳ محدودیت Core برای مشتری حقیقی (گزارش، بدون تغییر)

> **جایگزین‌شده (2026-12-07):** راهکار «Company از نوع واحد حسابداری شخص حقیقی» در متن زیر با تصمیم مالک (B10) `Rejected` شد. مدل هدف `AccountingScope` مستقل است (§۳.۱). متن برای حفظ تاریخچه می‌ماند.

Core هر داده حسابداری را زیر یک `Company` نگه می‌دارد و هیچ «واحد حسابداری فردی» بدون `Company` وجود ندارد. بنابراین لایسنس می‌تواند خریدار حقیقی را **بدون Company** نگه دارد (بخش ۳)، ولی **ثبت داده حسابداری** برای او همچنان یک واحد حسابداری لازم دارد. راهکار پیشنهادی (نیازمند ADR و تأیید جدا، در این PR انجام نمی‌شود): `Company` نوع «واحد حسابداری شخص حقیقی» که فقط وقتی خود شخص آن را ایجاد می‌کند ساخته می‌شود، نه به‌صورت خودکار و صوری. تا آن زمان حق استفادهٔ خریدار حقیقی در لایسنس ثبت می‌شود و تخصیص به Company با Amendment انجام می‌شود.

## ۳) مدل هدف

```
Customer (VendorCustomer: Individual | Legal)                 ← Vendor CRM، موجود
   └── License Subject (SubjectReference، opaque؛ خریدار واقعی)
         ├── Purchased entitlement: modules + features + moduleTerms   ← حق خریداری‌شده؛ تنها منبع دوره‌ها
         └── Allocation (تخصیص/مصرف همان حق)
               ├── Company allocation: 0..n × CompanyReference     ← در v3
               └── AccountingScope[Individual] allocation          ← آینده؛ شکاف GAP-S1
Installation (Dedicated | Cloud) ── maxCompanies               ← محل نصب؛ جدا از مالکیت
Tenant ── AccountingScope (نوع Company: همان Company؛ نوع Individual: بدون Company)  ← مدل هدف Core (D-087؛ طراحی، NotImplemented)
```

**اصل:** حق خریداری‌شده به License Subject تعلق دارد، نه به Company. Tenant، License Subject، Company و AccountingScope چهار مفهوم جدا هستند و هیچ‌کدام جایگزین دیگری نیست. تخصیص استفاده از حق، رابطه‌ای جدا و صریح است؛ خرید شخص حقیقی پیش از ایجاد هر واحد حسابداری قابل ثبت و امضاست.

قواعد ثابت:

1. Subject حقیقی می‌تواند صفر یا چند Company داشته باشد؛ صفر Company یعنی خریدار هنوز Company معرفی نکرده و خرید او معتبر و محفوظ است. **Subject حقوقی باید دقیقاً یک Company داشته باشد** و بدون Company قابل صدور نیست (اصلاحیهٔ 2026-12-08).
2. هر `CompanyReference` دقیقاً به یک `SubjectReference` تعلق دارد؛ Company نمی‌تواند هم‌زمان از Subjectهای مختلف entitlement بگیرد.
3. ماژول/Feature خریداری‌شده در سطح Subject ثبت می‌شود؛ تخصیص فقط زیرمجموعهٔ همان حق است، حق جدید نمی‌سازد و از Subject یا Company دیگر ارث نمی‌برد (رابطهٔ Parent/Holding/Ownership هرگز مجوز نمی‌دهد).
4. Subject حقیقی می‌تواند پیش از وجود Company ماژول بخرد و تخصیص بعدی فقط با Amendment امضاشده (§۵.۱) و بدون نصب مجدد انجام شود. Subject حقوقی پیش از صدور باید Company صریح خود را داشته باشد؛ Company صوری یا خودکار ساخته نمی‌شود.
5. استفادهٔ عملیاتی از یک ماژول نیازمند تخصیص به یک `AccountingScope` است: برای Scope نوع Company، تخصیص به همان Company؛ برای Scope نوع Individual، تخصیص مستقیم به Scope که در قرارداد v3 هنوز بیان نمی‌شود (`GAP-S1`، §۵). خرید بدون تخصیص، خودبه‌خود مجوز اجرای عملیات حسابداری نیست. **اصلاح (2026-12-07):** عبارت قبلی «تا تخصیص به Company واقعی هیچ عملیات حسابداری مجاز نیست» در مورد شخص حقیقی با B10 نمی‌خواند و جایگزین شد: ناممکن‌بودن فعلی استفادهٔ شخص حقیقی ناشی از `NotImplemented` بودن Scope است، نه یک قاعدهٔ تجاری.
6. `maxCompanies` ویژگی Installation است و با تعداد Subjectها یا مالکیت تجاری یکی نیست.
7. هیچ کلید یا تاریخ entitlement به سال/دورهٔ مالی وابسته نیست.
8. `SubjectReference` شناسهٔ opaque ساخت Vendor است؛ نام، شناسهٔ ملی، کد ملی یا هیچ داده شخصی در Payload نمی‌آید.
9. پنج وضعیت «تعریف‌شده در کاتالوگ»، «خریداری‌شده»، «مستحق (تخصیص)»، «صادرشده در لایسنس» و «فعال‌شده در Installation» مستقل‌اند و به یک boolean تبدیل نمی‌شوند. در Payload فقط خریداری‌شده (`subjects[]`) و تخصیص (`companyEntitlements[]`) و در نتیجهٔ صدور «صادرشده» ثبت می‌شود؛ «تعریف‌شده» در کد کاتالوگ است و «فعال‌شده» مسیر `CompanyModuleActivationService`. تغییر فرم/UI هرگز entitlement صادرشده را حذف نمی‌کند.

### ۳.۱ `AccountingScope` (طراحی معماری؛ `Proposed`، `NotImplemented`)

این بند B10 را در مدل هدف Core بیان می‌کند. **هیچ Entity، جدول، Migration، API یا Runtime در این PR ساخته نمی‌شود.**

| موضوع | قاعدهٔ طراحی |
|---|---|
| تعریف | `AccountingScope` مالک مشخص و یکتای اسناد، حساب‌ها، اشخاص (طرف حساب)، کالاها، شماره‌گذاری، پیوست‌ها، گزارش‌ها، Jobها و `FiscalPeriod` است. هر ردیف داده دقیقاً یک مالک دارد. |
| انواع | `Company`: محدودهٔ حسابداری یک شرکت. `Individual`: محدودهٔ حسابداری شخص حقیقی، **بدون Company**. Company تنها نوع مالک محدودهٔ حسابداری نیست. |
| تعلق | هر `AccountingScope` دقیقاً به یک Tenant تعلق دارد (D-087). Individual Scope نه Tenant است و نه Company؛ Company صوری یا ردیف جایگزین در `Companies` برای آن ساخته نمی‌شود. |
| جداسازی | هیچ query، mutation، export، attachment، report یا job بین دو Scope داده را مخلوط نمی‌کند، مگر با قابلیت صریح و مصوب جدا (مانند گروه شرکتی D-033..D-038). داده شخص حقیقی با داده Company ترکیب یا تجمیع نمی‌شود. عدد تجمیعی/تلفیقی همچنان تولید نمی‌شود (AGENTS بخش 5.3). |
| دسترسی | همان اصل D-013/D-087: دسترسی به هر Scope با عضویت فعال و مجوز نقش سمت سرور تعیین می‌شود. برای Scope نوع `Company` همچنان **فقط** `CompanyAccessService` مرجع است و مسیر موازی ساخته نمی‌شود؛ فقط برای نوع `Individual` سرویسی هم‌اصل آن لازم است (نام و جزئیات در ADR جدا). شناسهٔ Scope از کلاینت یا Claim به‌تنهایی مجوز نیست. |
| تبدیل شخص حقیقی به حقوقی | ایجاد Company یک اقدام صریح و مجاز است (در مدل فعلی از مسیر Amendment سپس بستهٔ Provisioning شرکت‌محور، §۵.۱؛ تابع `maxCompanies`) و یک Scope **جدید و خالی** می‌سازد. Individual Scope، داده‌ها، دوره‌های مالی و تخصیص مجوز قبلی حذف، منتقل، کپی یا ادغام **نمی‌شوند**. هر انتقال بین Scopeها یک عملیات صریح، دارای Audit و دارای ADR جدا است؛ در این طرح وجود ندارد. **قید B3:** Subject از نوع `individual` فقط به Companyهای همان شخص تخصیص می‌یابد؛ تخصیص حق یک شخص حقیقی به یک شخصیت حقوقی مستقل (حتی با مالکیت مشترک) انتقال حق است و B3 را نقض می‌کند؛ هیچ مسیر انتقال خودکار یا ارثی وجود ندارد و هر انتقال باید از OD-33 (`NeedsApproval`) و ADR جدا عبور کند. تعریف «Companyهای همان شخص» هنوز نیازمند تصمیم مالک است و در OD-33 ثبت می‌شود. |
| مجوز | `LicenseSubject` مالک حقوق تجاری می‌ماند. Scope فقط «مصرف‌کنندهٔ» بخشی از حق Subject است (§۳.۲). ایجاد Company یا Scope جدید مجوز را به‌طور خودکار تغییر نمی‌دهد. |
| Trade | `TRADE_IMPORT` همچنان فقط برای Scope از نوع `Company` است (D-059 و قرارداد v2). B10 مجوز Trade برای Individual نمی‌دهد. اینکه کدام ماژول‌ها برای Individual مجازند و سقف تخصیص Scope چیست تصمیم باز OD-34 است؛ هیچ فرضی («فقط حسابداری» یا غیر آن) اتخاذ نشده است. Trade همیشه فقط Company است. |
| وضعیت فعلی کد | Entity `Tenant`/`AccountingScope` وجود ندارد و در بعضی مدل‌ها `TenantId` عملاً `Company.Id` است (انحراف ثبت‌شده، AGENTS 5.3). هیچ Rename، Backfill، ستون یا جدول پیش از ممیزی S3-0 و طرح گذار مصوب انجام نمی‌شود. |

## ۴) تفاوت Dedicated و Cloud (Policy صریح و آزمون‌پذیر)

یک سیستم و یک Payload؛ رفتار از deploymentModel امضاشده انتخاب می‌شود، نه از پیکربندی محلی. منبع حق خریداری‌شده در هر دو مدل Subject است؛ Company فقط تخصیص آن را دریافت می‌کند.

| موضوع | Dedicated | Cloud |
|---|---|---|
| نوع لایسنس | الزاماً perpetual | الزاماً term؛ ExpiresAtUtc پایان قرارداد کلی |
| حق استفاده ماژول | دائمی؛ پایان پشتیبانی ماژول آن را قفل نمی‌کند | وابسته به accessUntilUtc همان ماژول |
| پشتیبانی/Update هر ماژول | supportUntilUtc و updatesUntilUtc مستقل و قابل تمدید؛ فقط خدمات/Update جدید متوقف می‌شود | دورهٔ اشتراک هر ماژول مستقل است؛ پایان آن دسترسی عادی همان ماژول را می‌بندد |
| تأثیر بر ماژول‌های دیگر | هیچ | هیچ؛ ماژول‌های دارای اشتراک معتبر باقی می‌مانند |
| پایان قرارداد کلی | برای perpetual موضوعیت ندارد | دسترسی عادی همهٔ ماژول‌ها بسته؛ تمدید، مشاهده وضعیت، بازیابی و خروجی داده برای نقش مجاز باز (D-098) |
| دورهٔ Grace | ندارد (D-059 §7) | ندارد |

**تأیید مالک (2026-12-07):** در Cloud شرط `now >= accessUntilUtc` یعنی دسترسی همان ماژول منقضی است (دقیقاً در لحظهٔ `accessUntilUtc` بسته می‌شود). در v3 مقدار `graceDays` باید صفر باشد (`grace_days_not_allowed`). Parser/Validator و Policy v3 و تست‌ها همین دو قاعده را اعمال می‌کنند.

| سال مالی / حذف داده | بی‌اثر / هرگز | بی‌اثر / هرگز |

در Dedicated، supportUntilUtc و updatesUntilUtc مستقل هر ماژول اطلاعات تجاری امضاشده‌اند و در تصمیم دسترسی به نرم‌افزار دخالت ندارند. در Cloud، accessUntilUtc مرجع انقضای دسترسی ماژول است؛ چون اشتراک Cloud شامل دسترسی و پشتیبانی همان ماژول است، supportUntilUtc در صورت ارسال باید با accessUntilUtc برابر باشد. هیچ تاریخ سطح Installation جایگزین تاریخ هر ماژول نمی‌شود.

تصمیم خالص برای عملیات ماژول (و Feature با کد `feature_not_allocated_to_company` در صورت تخصیص‌نیافتن ماژول مالک آن به همان Company) باید زنجیرهٔ زیر را بررسی کند: Payload امضاشده و معتبر → Subject معتبر → Company تخصیص‌یافته به همان Subject → ماژول در entitlement Subject → همان ماژول در تخصیص Company → Policy دوره‌ای Dedicated/Cloud. ورودی شامل SubjectReference، CompanyReference، کد ماژول و زمان است؛ ردهای پایدار شامل subject_not_entitled، company_not_allocated_to_subject، module_not_allocated_to_company و module_subscription_expired هستند. این Policy در PR پیاده‌سازی بعدی و با تست مستقل تعریف می‌شود؛ این PR هیچ Runtime را تغییر نمی‌دهد.

## ۵) قرارداد Payload (FormatVersion = 3، افزایشی نسبت به v2)

نسخهٔ v3 از نظر **ساختار** ابرمجموعهٔ v2 است (هیچ فیلد v2 حذف نمی‌شود) ولی **معنای دو چیز در v3 عوض می‌شود** و فقط با Parser/Policy نسخهٔ ۳ خوانده می‌شود، نه با v2: `companyEntitlements[].modules/features` از «حق خریداری‌شده» به «تخصیص ⊆ حق Subject»، و `supportUntilUtc`/`updatesUntilUtc` سطح Installation از «منبع تاریخ» به «میراث نمایشی بدون fallback». `subjects[].modules/features/moduleTerms` مرجع حق خریداری‌شده و `companyEntitlements[]` صرفاً تخصیص است.

```jsonc
{
  "formatVersion": 3,
  "deploymentModel": "dedicated | cloud",
  "subjects": [
    {
      "subjectReference": "<opaque>",
      "subjectKind": "individual | legal",
      "modules": ["finance", "sales"],
      "moduleTerms": [
        {
          "code": "finance",
          "supportUntilUtc": "… | null",   // Dedicated: property اجباری، null صریح مجاز و بی‌اثر روی دسترسی
          "updatesUntilUtc": "… | null",
          // accessUntilUtc: در Dedicated اصلاً نباید وجود داشته باشد (نه حتی null)؛ در Cloud اجباری
        },
        {
          "code": "sales",
          "supportUntilUtc": "… | null",
          "updatesUntilUtc": "… | null"
          // همان قاعدهٔ accessUntilUtc؛ دقیقاً یک moduleTerms برای هر ماژول خریداری‌شده
        }
      ],
      "features": [ /* Featureهای خریداری‌شدهٔ همین Subject */ ]
    }
  ],
  "companyEntitlements": [
    {
      "companyReference": "<opaque>",
      "subjectReference": "<opaque>",
      "modules": ["finance"],
      "maxUsers": 25,
      "features": [ /* زیرمجموعه‌ای از Featureهای Subject */ ]
    }
  ]
}
```

قواعد اعتبارسنجی ساختاری v3 (fail-closed):

1. deploymentModel اجباری و فقط dedicated|cloud است؛ Dedicated فقط perpetual و Cloud فقط term می‌پذیرد. این قاعده برای v1/v2 بازتفسیر نمی‌شود.
2. subjectReferenceها یکتا هستند. هر Company باید دقیقاً یک Subject موجود در subjects[] داشته باشد؛ CompanyReference تکراری یا ارجاع به Subject ناموجود رد می‌شود.
3. Subject حقیقی می‌تواند modules=[] و صفر Company داشته باشد؛ این وضعیت برای ثبت خریدار حقیقی قبل از ایجاد واحد حسابداری معتبر است. این شکل در Draft و اعتبارسنجی ساختاری Payload مجاز است، اما هیچ دسترسی Runtime ایجاد نمی‌کند و مسیر صدور واقعی v3 نیز تا آماده‌شدن Customer بسته است. خالی بودن تخصیص Company به معنی از دست رفتن خرید Subject نیست. Subject حقوقی باید دقیقاً یک Company داشته باشد؛ صفر یا بیشتر از یک با `legal_subject_requires_exactly_one_company` رد می‌شود.
4. هر ماژول در companyEntitlements[].modules باید در subjects[].modules همان Subject باشد. تخصیص ماژول خریداری‌نشده رد می‌شود. Company نمی‌تواند ماژول را از Subject دیگر دریافت کند.
5. هر Feature تخصیص‌یافته به Company باید در Featureهای همان Subject باشد و نوع/ماژول مالک آن با کاتالوگ ثابت تطبیق کند. تخصیص Feature مستقل از UI و صرفاً با Payload امضاشده معتبر می‌شود. **همچنین هر Feature در `companyEntitlements[].features` باید متعلق به ماژولی باشد که در `modules` همان ردیف Company تخصیص یافته است**؛ Feature ماژول B بدون تخصیص ماژول B به همان Company با کد پایدار `feature_not_allocated_to_company` رد می‌شود و Validator و مسیر Enforcement باید همان منطق بررسی `module_not_allocated_to_company` را به‌کار ببرند.
6. **تناظر یک‌به‌یک:** برای هر ماژول خریداری‌شده در Subject دقیقاً یک `moduleTerms` وجود دارد؛ کد تکراری، `moduleTerms` برای ماژول خارج از `modules[]`، و ماژول بدون `moduleTerms` رد می‌شود. هر Feature باید به ماژول خریداری‌شدهٔ همان Subject تعلق داشته باشد. (شکل جایگزین تو‌در‌تو `moduleEntitlements[]` این حالت‌ها را در ساختار ناممکن می‌کرد؛ انتخاب شکل نهایی پیاده‌سازی در PR قرارداد با حفظ همین معنا است.)
7. در Dedicated، property `accessUntilUtc` وجود ندارد؛ `supportUntilUtc` و `updatesUntilUtc` هر کدام property اجباری‌اند (مقدار `null` صریح یعنی دورهٔ خدمات ثبت/خریداری نشده) و نبودن `moduleTerms` یا property رد می‌شود و به تاریخ Installation برنمی‌گردد. انقضای آن‌ها دسترسی ماژول را نمی‌بندد.
8. در Cloud، هر ماژول باید accessUntilUtc داشته باشد و از ExpiresAtUtc قرارداد کلی جلوتر نباشد. `supportUntilUtc`/`updatesUntilUtc` در `moduleTerms` Cloud اختیاری‌اند و در صورت وجود باید دقیقاً با `accessUntilUtc` همان ماژول برابر باشند (برابری `supportUntilUtc` با `accessUntilUtc` در اصلاحیهٔ D-137 آمده است؛ برابری `updatesUntilUtc` قاعدهٔ `Proposed` همین طرح است)؛ Vendor آن‌ها را صادر نمی‌کند (شکل canonical = فقط `accessUntilUtc`)؛ ناهمخوانی رد می‌شود. انقضای یک ماژول بر ماژول‌های دیگر اثر ندارد.
9. فیلدهای سطح Installation یعنی supportUntilUtc و updatesUntilUtc در v3 مرجع حق هیچ ماژولی نیستند و fallback ایجاد نمی‌کنند؛ فقط برای سازگاری ساختاری/نمایش legacy حفظ می‌شوند.
10. هیچ فیلد parent*، holding*، ownership* یا fiscal* در v3 مجاز نیست؛ تاریخ‌ها UTC و canonical هستند. عضو ناشناخته در canonical JSON رد می‌شود؛ همین قاعده باعث می‌شود هر عضو تخصیص مستقیم به Scope (مثل `scopeAllocations`) تا نسخهٔ بعدی قرارداد رد شود.
11. تعداد `companyEntitlements[]` ≤ `limits.maxCompanies` (قاعدهٔ موجود v2 در `StructuralValidation` بدون تغییر).

**سقف مقداری (`maxUsers`، `MaxCount`، `EnumValue`) — تصمیم باز OD-35:** در v2 هر Company سقف خود را دارد. اینکه مقدار خریداری‌شده روی Subject یک استخر مشترک باشد (مجموع تخصیص‌ها ≤ استخر) یا per-Company بماند مفهوم تجاری است و حدس زده نشد. تا تصمیم مالک، رفتار v2 (سقف per-Company) می‌ماند و این خطر ثبت می‌شود: بدون قاعدهٔ استخر، N شرکت می‌توانند هر کدام همان سقف را بگیرند.

**هماهنگی با D-133 (`maxConcurrentSessions`):** D-133 هم `FormatVersion=3` را برای فیلد افزایشی `maxConcurrentSessions` (سطح Installation) در نظر گرفته و سیاست سقف نشست هنوز `NeedsApproval` است. **شکل ساختاری پیاده‌شده (PR #907):** عضو اختیاری سطح Installation `maxConcurrentSessions`، عدد صحیح ۱ تا ۱٬۰۰۰٬۰۰۰، در شکل canonical بلافاصله پس از `sequence` و پیش از `limits`؛ نبودنش معتبر است و مقدار نامعتبر با `max_concurrent_sessions_invalid` رد می‌شود. پذیرش ساختاری فقط برای رد نشدن Envelope است؛ هیچ Enforcement یا سیاست سقف نشست اعمال یا تعیین نمی‌شود. v3 یک قرارداد واحد است، نه دو نسخهٔ هم‌نام: Parser v3 باید هر دو دسته عضو شناخته‌شده را به‌صورت اختیاری بپذیرد (`maxConcurrentSessions` و عضوهای Subject/تخصیص این سند) تا Envelope یکی توسط Customerی که فقط دیگری را می‌شناسد fail-closed رد نشود. اولین PR که v3 را پیاده می‌کند باید شکل ساختاری هر دو را بپوشاند؛ Enforcement هرکدام مستقل است و سیاست سقف نشست تأییدشده فرض نمی‌شود.

**شکاف `GAP-S1` (بدون تغییر شتاب‌زدهٔ Payload):** v3 بالا خرید شخص حقیقی بدون Company را کامل امضا می‌کند ولی **تخصیص مستقیم به `AccountingScope` نوع Individual را ندارد**؛ Scope هنوز در Core نیست و ADR/طرح گذار S3-0 آن را تعریف نکرده. راه آتی: عضو افزایشی (مثلاً `scopeAllocations[]`) در `FormatVersion` بعدی، پس از ADR Scope و پیاده‌سازی Core. تا آن زمان استفادهٔ حسابداری مستقیم شخص حقیقی `NotImplemented` است.

### ۵.۱ قاعدهٔ Amendment در v3 (جانشین `LicenseRevisionRules` برای v3؛ `Proposed`)

قاعدهٔ موجود برای دو Payload v2 مجموعهٔ `CompanyReference` را یکسان می‌خواهد (`company_references_changed`) و بنابراین افزودن Company را رد می‌کند. برای v3 قاعدهٔ زیر لازم است (پیاده‌سازی در PR دوم؛ v2 بدون تغییر می‌ماند):

| موضوع | قاعده |
|---|---|
| تغییرناپذیر | `LicenseId`، `InstallationId`، `ProductCode`، `deploymentModel`، `licenseKind`، و برای هر Subject موجود `subjectReference` و `subjectKind`. |
| افزایش `Sequence` | اکیداً بزرگ‌تر؛ هر Amendment امضاشدهٔ Vendor با همان زنجیرهٔ کلید موجود. |
| Subject بدون Company بعداً Company بگیرد؟ | **بله، با ترتیب «Amendment اول»:** مسیر Provisioning شرکت‌محور موجود پیش از ساخت Company و `CompanySetupRecord` بررسی می‌کند که لایسنس نصب‌شده همان `CompanyReference` را از قبل دارد و فقط پس از آن `maxCompanies` را می‌سنجد (`CustomerProvisioningApplyService.cs` حدود خطوط 311 تا 353؛ رد با not-entitled). پس: (۱) Vendor با Amendment امضاشده ردیف `companyEntitlements[]` جدید با `CompanyReference` تولیدشدهٔ Vendor و `subjectReference` موجود اضافه می‌کند؛ (۲) Customer آن را می‌پذیرد؛ (۳) بستهٔ Provisioning شرکت‌محور Company و اتصال را می‌سازد. هیچ‌کدام به‌تنهایی دسترسی نمی‌دهد. ساخت Company پیش از Amendment در رفتار فعلی رد می‌شود؛ ترتیب معکوس نیازمند تغییر Provisioning و تصمیم جدا است و در این طرح نیست. |
| مجاز در Amendment عادی (فقط افزایشی) | افزودن Company با Subject حقیقی موجود؛ افزودن Subject مستقل جدید (Subject حقوقی جدید فقط همراه با Company صریح همان Subject)؛ افزودن ماژول/Feature به حق Subject؛ تمدید دوره‌ها (تاریخ بزرگ‌تر یا برابر؛ Cloud: همچنان ≤ `ExpiresAtUtc` که خود می‌تواند افزایش یابد)؛ افزودن ماژول/Feature به تخصیص موجود در سقف حق Subject. حذف یا جابه‌جایی Company در Subject حقوقی ممنوع است؛ تخصیص دوم نیز با `legal_subject_requires_exactly_one_company` رد می‌شود. |
| ممنوع در Amendment عادی (هر کاهش) | حذف یا جابه‌جایی هر `CompanyReference` یا تغییر `subjectReference` آن (`company_subject_changed`، `company_references_removed`)؛ حذف ماژول/Feature از حق یا تخصیص؛ **کوتاه‌کردن دوره** از جمله تغییر تاریخ به `null` صریح در Dedicated و جلوآوردن `accessUntilUtc` یا `ExpiresAtUtc` (`term_shortened`)؛ **کاهش هر مقدار** (`maxUsers`، `MaxCount`، `EnumValue`، `limits.maxCompanies`) (`entitlement_reduced`)؛ تغییر نوع یا `deploymentModel`. افزایش مقدار تا تعیین OD-35 همان رفتار v2 است. |
| کاهش/لغو | فقط از مسیر تجاری امضاشدهٔ لغو/کاهش با علت و تاریخچهٔ Vendor (مسیر Amendment و revocation-aware validator موجود در `main`)؛ تغییر فرم یا برداشتن تیک در UI هرگز حق صادرشده را حذف نمی‌کند. جزئیات کدهای علت v3 در طرح PR صدور. |
| کنترل زیرمجموعه بودن | بعد از هر Amendment، قواعد زیرمجموعه‌بودن، تناظر و دوره‌ها (قواعد ۴ تا ۹ بالا) از نو اعتبارسنجی می‌شوند؛ تخصیص جدید نمی‌تواند خارج از حق Subject باشد (قاعدهٔ ۴). |
| ارتقای v2→v3 | Amendment عادی نیست. فقط «ارتقای قرارداد» صریح با نگاشت Subject که اپراتور Vendor می‌دهد (§۷)؛ مجموعهٔ `CompanyReference` و ماژول‌های هر Company دست‌نخورده می‌ماند و هیچ Subject حدسی ساخته نمی‌شود. **ارتقا باید همهٔ تخصیص‌ها را عیناً حفظ کند:** هر ماژول، هر Feature و هر سقف (`maxUsers`، مقدار Featureها) هر Company در v2 باید در v3 هم در `subjects[]` و هم در `companyEntitlements[]` بیاید؛ حذف یا کاهش هر مورد کاهش است و فقط از مسیر تجاری لغو/کاهش امضاشده مجاز است (`upgrade_drops_entitlement`). |

**تثبیت ارجاع‌ها پس از صدور:** `SubjectReference` از لحظهٔ ورود به اولین Payload امضاشدهٔ صادرشده تغییرناپذیر است. `CompanyReference` از لحظهٔ ورود به Payload صادرشده تغییرناپذیر است و فقط وقتی دسترسی می‌دهد که اتصال معتبر به Company محلی داشته باشد (قاعدهٔ موجود: `CompanyReference` بدون binding معتبر به Company محلی تبدیل نمی‌شود). پیش از صدور، هر دو فقط Draft در Vendor هستند.



### سازگاری نسخه‌ها

| سناریو | رفتار |
|---|---|
| Customer قدیمی (v1/v2) با Envelope v3 | `IsSupportedFormatVersion` رد می‌کند (fail-closed)؛ نصب قبلی دست‌نخورده می‌ماند |
| Customer جدید با Envelope v1/v2 | بدون تغییر؛ `ResolveCompany` همان رفتار v2 |
| لایسنس v2 موجود | معتبر می‌ماند؛ **به Subject حدسی نگاشت نمی‌شود**؛ رفتار قبلی تا Amendment صریح |
| Amendment v3 | طبق §۵.۱ (قاعدهٔ موجود `LicenseRevisionRules` برای v2 افزودن Company را رد می‌کند و برای v3 جانشین دارد) |

## ۶) ترتیب Rollout (بدون صدور پیش از Enforcement؛ ترتیب `Proposed` بر پایهٔ دستور مالک 2026-12-07 و ثبت‌شده در D-137)

**اصل غیرقابل‌مذاکره:** Customer Runtime Enforcement باید پیش از باز شدن Gate صدور v3 در Vendor کامل و مستقر شود. Customer نیز Envelope v3 را بدون Enforcement **فعال و تأییدشده** نمی‌پذیرد (fail-closed)؛ اگر Enforcement بعداً خاموش یا Rollback شود، v3 نصب‌شده fail-closed می‌شود، نه اجازهٔ بی‌قید. آماده‌بودن Parser یا ذخیرهٔ Payload کافی نیست؛ در Cloud، صدور پیش از اعمال `accessUntilUtc` در مسیر واقعی عملیات ممنوع است.

| گام | محتوا | شرط عبور |
|---|---|---|
| ۱ | Customer v3 Parser و Validator (Contracts؛ حفظ کامل v1/v2) | آزمون قراردادی v3 شامل Subject بدون Company، تناظر `modules↔moduleTerms`، زیرمجموعه بودن، tampering؛ آزمون `PayloadFormatVersion3_IsNotSupportedYet...` عمداً به‌روز شود |
| ۲ | Customer Subject/Company Resolver (بر پایهٔ Envelope و `CompanySetupRecords`؛ نیاز به Migration Customer در همین گام با بررسی تعیین می‌شود، نه از پیش) | آزمون resolver؛ تصمیم Migration مستند |
| ۳ | Module و Feature Runtime Enforcement (Policy خالص + اتصال به `CompanyModuleActivationService`/گیت Feature و کنترل `accessUntilUtc` در **مسیرهای واقعی عملیات** بر پایهٔ `ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md`؛ مسیرهای تمدید/بازیابی/خروجی داده باز، D-098) | آزمون مثبت/منفی برای هر Call site؛ فلگ ابتدا خاموش |
| ۴ | تست Dedicated و Cloud، تمدید و انقضا | آزمون Integration شامل انقضای یک ماژول Cloud بدون اثر بر ماژول دیگر و Dedicated با پشتیبانی تمام‌شده |
| ۵ | انتشار Customer و تأیید آمادگی هر Installation هدف (نسخه، فلگ روشن، Enforcement فعال؛ شاهد قابل بازرسی) | Installation بدون شاهد هدف صدور نیست؛ سازوکار شاهد بدون جدول موازی در طرح گام ۶ |
| ۶ | Vendor v3 Builder و Amendment پشت Gate دوکلیدی (فلگ پیکربندی + قفل کدی `CustomerConsumerReady=false` در Production؛ فقط «مسیر صدور کنترل‌شدهٔ Staging» گام ۷ از آن مستثنا است)؛ رد صدور برای Installation بدون readiness (`customer_enforcement_not_ready`) | قفل در Production بسته |
| ۷ | End-to-End در Staging با **مسیر صدور کنترل‌شدهٔ Staging** (فلگ پیکربندی فقط-Staging، کلید امضای Staging جدا، فقط برای Installationهای Staging دارای readiness گام ۵) و تأیید مالک محصول | گزارش اجرای واقعی؛ این گزارش پیش‌شرط **صدور Production** است، نه صدور Staging؛ اجرا نشده = اجرا نشده |
| ۸ | باز شدن Vendor Issuance Gate در Production | تصمیم صریح مالک، ثبت در ADR |

v1/v2 بدون تغییر و بدون Subject حدسی می‌مانند. هیچ Migration روی Customer صرفاً از روی این سند اجرا نمی‌شود. **ریل جدا:** تخصیص مستقیم Individual Scope (GAP-S1) فقط پس از ADR AccountingScope، ممیزی S3-0 و پیاده‌سازی Core با `FormatVersion` بعدی وارد می‌شود.

## ۷) طرح Schema و Migration (فقط طرح؛ هیچ‌کدام در این PR ساخته نشد)

اصل: **جدول موازی نساز**. ستون‌ها و جدول موجود در صورت امکان بازاستفاده می‌شوند.

### Vendor (Migration افزایشی، Nullable، بدون Backfill خودکار)

| تغییر | دلیل / بازاستفاده |
|---|---|
| جدول جدید `VendorLicenseSubjects` (`Id`، `CustomerId` FK، `SubjectReference` یکتا، `SubjectKind`، `Descriptor`، `Status`، `CreatedAtUtc`، `RowVersion`) | تنها مفهوم واقعاً جدید. `Customer` یکی است ولی ممکن است چند خریدار حقوقی مستقل داشته باشد. شناسهٔ ملی/کد ملی همچنان فقط در `VendorCustomers` می‌ماند. |
| بازاستفاده از `VendorLicense.CompanyEntitlementsDraftJson` برای Draft v3 (بخش `subjects[]` برای حقوق خریداری‌شده و `companyEntitlements[]` برای تخصیص Company) | بدون ستون جدید؛ سقف ۶۴ KiB و اعتبارسنجی ساختاری موجود |
| بازاستفاده از `VendorInstallation.DeploymentType` برای `deploymentModel` | مقدارهای `Dedicated`/`Cloud` همین الان اعتبارسنجی می‌شوند (G7)؛ ستون جدید نیاز نیست |
| بدون ستون جدید برای پایان قرارداد Cloud | همان `VendorLicense.ValidUntilUtc` / `ExpiresAtUtc` Payload |
| تمدید پشتیبانی/اشتراک هر ماژول | از مسیر موجود Amendment (`VendorLicenseAmendmentRequest`) با تغییر `subjects[].moduleTerms`؛ تغییر تخصیص Company نیز Amendment جداگانه و امضاشده است |
| `AccountingScope` | **هیچ جدول یا ستونی در این طرح نیست.** Schema Core فقط پس از ADR جدا، ممیزی S3-0 و طرح گذار مصوب (AGENTS 5.3). |

برای داده‌های قدیمی: **هیچ Subject به‌صورت خودکار ساخته نمی‌شود.** فهرست موارد مبهم برای Backfill دستی:

- لایسنس‌هایی که مشتریشان `CustomerType = NULL` است (ساخته‌شده قبل از D-127).
- لایسنس‌هایی با چند `Company` که معلوم نیست همگی یک خریدار دارند یا چند خریدار مستقل.
- لایسنس‌های Cloud با `LicenseKind = perpetual` و Dedicated با `term` (ناسازگار با بخش ۴).
- نصب‌هایی که `DeploymentType = NULL` دارند.

هر مورد باید توسط اپراتور Vendor و با Audit تصمیم بگیرد؛ ابزار Backfill فقط گزارش (dry-run) می‌دهد.

### Customer

`CompanySetupRecords` در وضعیت فعلی نگاشت `Company ↔ CompanyReference` را دارد و `SubjectReference` باید از طریق Resolver از Payload امضاشده resolve شود (مرجع حقیقت Envelope امضاشده است، نه یک جدول محلی قابل‌دست‌کاری). **هنوز مشخص نیست آیا این نگاشت برای Resolver کافی است یا به جدول/ستون و Migration جدید در Customer نیاز خواهد بود**؛ این تصمیم تا طراحی و بررسی Resolver (گام ۲ Rollout) باز می‌ماند و هیچ فرضی مبنی بر «عدم نیاز به Migration» پذیرفته نشده است.

## ۸) نگاشت معیارهای پذیرش به رفتار (و پوشش آزمون)

| # | سناریو | رفتار هدف (v3) | پوشش در این PR |
|---|---|---|---|
| ۱ | شخص حقیقی بدون Company، با حق خریداری‌شده | Subject دارای حق و companyEntitlements=[]؛ حق امضاشده و محفوظ؛ Company صوری ساخته نمی‌شود؛ استفادهٔ مستقیم Individual Scope طبق B10 هدف است ولی `NotImplemented` (GAP-S1) | **غیرآزموده.** آزمون فعلی فقط v2 (فهرست خالی ⇒ `company_not_entitled`) را قفل می‌کند؛ آزمون v3 در PR قرارداد لازم است |
| ۲ | مادر خرید می‌کند، زیرمجموعه نه | زیرمجموعه Subject جدا دارد یا اصلاً ردیف entitlement ندارد ⇒ `company_not_entitled` | ✅ آزمون `EntitlementPolicyEngine` |
| ۳ | دو شرکت مستقل، ماژول‌های متفاوت | هر Company به Subject خودش متصل و فقط زیرمجموعه ماژول‌های خریداری‌شده همان Subject را دریافت می‌کند | آزمون تخصیص v3 در PR قرارداد لازم است |
| ۴ | Dedicated، چهار ماژول، فقط یکی تمدید | هر چهار ماژول قابل استفاده؛ فقط پشتیبانی همان یک ماژول تمدید می‌شود | آزمون per-module در PR قرارداد لازم است |
| ۵ | همان وضعیت در Cloud | فقط ماژول با `accessUntilUtc` معتبر `Allow` | طراحی (بدون کد v3 در این PR) |
| ۶ | قرارداد کلی Cloud منقضی | `Restricted` ⇒ دسترسی عادی بسته؛ مسیر تمدید/بازیابی باز (D-098) | ✅ آزمون `Restricted` پس از انقضا؛ گیت در PR چهارم |
| ۷ | سال مالی جدید | هیچ اثری | ✅ آزمون قفل «فیلد مالی در Payload نیست» |
| ۸ | تمدید | Amendment با Sequence بزرگ‌تر ⇒ دسترسی طبق entitlement جدید | قاعدهٔ موجود `LicenseRevisionRules`؛ آزمون‌های قبلی |
| ۹ | شرکت دیگر | Company بدون ردیف `company_not_entitled` | ✅ آزمون (فقط انکار دسترسی) |
| ۹b | عدم حذف داده پس از انقضا/پایان پشتیبانی (B8) | هیچ مسیر حذف داده | **غیرآزموده در این PR؛** آزمون‌ها فقط انکار دسترسی را می‌سنجند. شاهد در PR Runtime |
| ۱۰ | افزودن Company به Subject بدون Company | Amendment طبق §۵.۱؛ بدون تغییر تخصیص‌های قبلی | طراحی؛ غیرآزموده (قاعدهٔ موجود v2 این حالت را رد می‌کند) |
| ۱۱ | تبدیل شخص حقیقی به حقوقی | Scope جدید و خالی؛ داده و مجوز قبلی دست‌نخورده؛ هیچ انتقال خودکار | طراحی (§۳.۱)؛ `NotImplemented` |
| ۱۲ | تخصیص خارج از حق Subject | `allocation_exceeds_purchase` برای عضویت ماژول/Feature | طراحی؛ غیرآزموده (سقف مقداری: OD-35) |

آزمون‌های این PR فقط **قرارداد فعلی** را قفل می‌کنند (invariantهایی که PR دوم نباید بشکند)؛ چون v3 هنوز در کد نیست، قواعد صرفاً v3 (`moduleTerms`، `subjects`) آزمون ندارند و این محدودیت صریحاً گزارش می‌شود.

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

(ارجاع `CustomerSchema.cs:32` و آزمون `DatabaseUpgradeSqlServerTests.cs:184` به D-094 درست است: Migration Trade.) **اصلاح این ارجاع‌ها فعلاً فقط در فهرست کارهای PR مستقل ثبت می‌شود و در این PR انجام نشد**، چون قید PR تغییر هیچ کد/متن UI اجرایی Vendor یا Customer نیست؛ فایل handoff تاریخی هم بازنویسی نمی‌شود. پیشنهاد: PR کوچک جدا که فقط ارجاع را به «D-059/قرارداد v2» عوض کند (رشتهٔ `reason` API و متن UI جزو رفتار قابل‌مشاهده‌اند و باید در همان PR با آزمون هماهنگ شوند).

**وضعیت اجرا (2026-12-16، Issue #988، PR مستقل):** اصلاح انجام شد — همهٔ ردیف‌های جدول فوق (کد، پیام `reason` API، متن UI، کامنت‌های آزمون) به «D-059 + قرارداد v2/v3» تبدیل شدند و assertionهای آزمون (`CustomerProvisioningPackageValidatorTests`، `VendorLicenseConfigurationHttpIntegrationTests`) اکنون `reason` اصلاح‌شده را بازرسی می‌کنند (شامل D-059 و بدون D-094). error code `trade_requires_company_scope` و رفتار اعتبارسنجی بدون تغییر ماند؛ آزمون‌های قواعد دامنهٔ Trade (`TradeEntitlementScopeContractTests`، `TradeEntitlementProvisioningParityTests`) اضافه شدند. ردیف‌های تاریخی (WORK_LOG ~4589، handoff PR #898) بازنویسی نشدند؛ همین بند تصحیح رسمی آن‌هاست. جزئیات: [`handoffs/ISSUE-988-trade-scope-and-unified-module-selection.md`](handoffs/ISSUE-988-trade-scope-and-unified-module-selection.md).

## ۱۰) ریسک‌ها و موارد باز

| شناسه | مورد | وضعیت (2026-12-07) |
|---|---|---|
| OD-30 | الزام Dedicated=perpetual و Cloud=term | `Accepted` (اصلاحیهٔ D-137؛ حفظ شد و برنگشت)؛ فقط صدور و اعتبارسنجی v3؛ v1/v2 دست‌نخورده؛ پیاده‌سازی `NotImplemented` |
| OD-31 | استفادهٔ شخص حقیقی بدون Company و `AccountingScope` | **`Accepted`** (تصمیم مالک؛ B10). جزئیات معماری Scope `Proposed`، پیاده‌سازی `NotImplemented`؛ ADR جدا و ممیزی S3-0 لازم |
| OD-32 | ثبت تاریخ پشتیبانی مستقل هر ماژول Dedicated در Payload امضاشده (اطلاعاتی، بدون قفل) | `Accepted` (وضعیت قبلی حفظ شد)؛ پیاده‌سازی `NotImplemented` |
| OD-33 | سیاست انتقال/ادغام Subject (فروش شرکت، تغییر خریدار) | `NeedsApproval` (تأیید واقعی وجود ندارد)؛ شامل پرسش: آیا و با چه شاهدی Subject `individual` می‌تواند به Company شخصیت حقوقی مستقل تخصیص یابد (فعلاً ممنوع، B3) |
| OD-34 | کدام ماژول‌ها برای Scope نوع Individual مجازند و سقف تخصیص Scope | **باز** (`NeedsApproval`)؛ هیچ فرضی اتخاذ نشده؛ Trade همیشه Company (D-059) |
| OD-35 | سقف مقداری خرید (`maxUsers`، `MaxCount`، `EnumValue`): استخر روی Subject یا per-Company | **باز** (`NeedsApproval`)؛ تا تصمیم، رفتار v2 |
| GAP-S1 | تخصیص مستقیم به `AccountingScope` در Payload | شکاف ثبت‌شده (نه OD)؛ `FormatVersion` بعدی پس از ADR Scope و Core |

ریسک اصلی: نصب‌های قدیمی Envelope v3 را رد می‌کنند؛ ترتیب بخش ۶ اجباری است. ریسک دوم: انتخاب `deploymentModel` از Payload به‌جای پیکربندی محلی باعث می‌شود نصبی که پیکربندی‌اش با Payload نمی‌خواند fail-closed شود؛ این رفتار عمدی است (G5) و باید در Runbook اعلام شود. ریسک سوم: بدون تصمیم OD-35 سقف مقداری قابل تکثیر است. ریسک چهارم: Migration Customer تا طراحی resolver قطعی نیست. ریسک: ناهماهنگی v3 این سند با v3 مربوط به D-133 (Parser ناقص ⇒ رد Envelope)؛ مرجع: هماهنگی D-133 در §۵.

## ۱۱) تاریخچهٔ اصلاحیه‌ها (Append-only)

| تاریخ | تغییر | مبنا |
|---|---|---|
| 2026-12-07 | نسخهٔ اول طرح | `8f1e9a4` |
| 2026-12-07 | اصلاح مالک: حق خریداری‌شده روی Subject (`modules/features/moduleTerms`)، حذف fallback، OD-30/OD-32 `Accepted`، Rollout با Enforcement پیش از صدور | `0b1b722` (شاخهٔ PR) |
| 2026-12-07 | یکپارچه‌سازی: B10 و OD-31 `Accepted`، `AccountingScope`، قاعدهٔ Amendment v3، قواعد تناظر، شکاف GAP-S1، OD-34/OD-35 باز، Rollout هشت‌گامی، رفع تناقض «شخص حقیقی بدون عملیات تا تخصیص Company»، فهرست D-094 | شاخهٔ follow-up `3858ee8` + بازبینی |
| 2026-12-07 | رسیدگی به نظرهای جدید CodeRabbit: قاعدهٔ تعلق Feature به ماژول تخصیص‌یافتهٔ همان Company، مثال کامل `moduleTerms`، هماهنگی D-133، ترتیب «Amendment اول» مطابق کد Provisioning، حفظ تخصیص‌ها در ارتقای v2→v3، مسیر صدور کنترل‌شدهٔ Staging، Migration Customer تعیین‌نشده | بازبینی PR #906 |
| 2026-12-09 | پیاده‌سازی گام‌های ۱ تا ۴ سمت Customer پشت `Licensing:SubjectEntitlementEnforcement:Enabled=false`؛ گیت صدور Vendor و گام‌های ۵ تا ۸ دست‌نخورده؛ جزئیات در handoff | شاخهٔ `claude/customer-v3-runtime-enforcement` |

## ۱۲) پیوست الف) متن پیش از یکپارچه‌سازی (Superseded؛ commit `0b1b722`)

> عیناً از شاخهٔ PR پیش از این یکپارچه‌سازی؛ **منسوخ** است و در تعارض، بخش‌های جاری مقدم‌اند. برای حفظ تاریخچه می‌ماند.

### الف‑۱) §۳ مدل هدف

#### ۳) مدل هدف

```
Customer (VendorCustomer: Individual | Legal)
   └── License Subject (SubjectReference، opaque؛ خریدار واقعی)
         ├── Purchased entitlement: modules + moduleTerms + features
         └── Company allocation: 0..n × CompanyReference
Installation (Dedicated | Cloud) ── maxCompanies
```

**اصل اصلاح‌شده:** حق خریداری‌شده به License Subject تعلق دارد، نه به Company. تخصیص استفاده از آن حق به Company یک رابطهٔ جدا و صریح است. بنابراین خرید شخص حقیقی پیش از ایجاد واحد حسابداری نیز قابل ثبت و امضای معتبر است.

قواعد ثابت:

1. هر Subject می‌تواند صفر یا چند Company داشته باشد. صفر Company یعنی خریدار هنوز واحد حسابداری ایجاد/معرفی نکرده؛ خرید و entitlement او همچنان معتبر و محفوظ است.
2. هر CompanyReference دقیقاً به یک SubjectReference تعلق دارد. یک Company نمی‌تواند هم‌زمان از Subjectهای مختلف entitlement بگیرد.
3. ماژول‌ها و Featureهای خریداری‌شده در سطح Subject ثبت می‌شوند. تخصیص به Company فقط زیرمجموعه‌ای از همان حقوق Subject است؛ تخصیص هرگز حق جدید ایجاد نمی‌کند و از Subject دیگر هم ارث نمی‌برد.
4. Subject می‌تواند قبل از وجود Company ماژول بخرد. پس از ایجاد/اتصال Company واقعی، Vendor با Amendment امضاشده تخصیص را اضافه می‌کند؛ نصب مجدد لازم نیست.
5. برای فعال‌سازی عملیات حسابداری، علاوه بر entitlement معتبر Subject، باید Company به همان Subject تخصیص یافته و ماژول موردنظر به آن Company واگذار شده باشد. خرید بدون تخصیص به Company دلخواه، مجوز اجرای عملیات حسابداری ایجاد نمی‌کند.
6. maxCompanies ویژگی Installation است و با تعداد Subjectها یا مالکیت تجاری یکی نیست.
7. هیچ کلید یا تاریخ entitlement به سال/دورهٔ مالی وابسته نیست.
8. SubjectReference شناسهٔ opaque ساخت Vendor است؛ نام، شناسهٔ ملی، کد ملی یا دادهٔ شخصی در Payload نمی‌آید. هیچ رابطهٔ Parent/Holding/Ownership برای ارث‌بری مجوز تعریف نمی‌شود.

### الف‑۲) §۵ و §۶

#### ۵) قرارداد Payload (FormatVersion = 3، افزایشی نسبت به v2)

نسخهٔ v3 ابرمجموعهٔ v2 است؛ هیچ فیلد v2 حذف یا معنای نسخه‌های قبلی تغییر نمی‌کند. در v3، subjects[].modules/features مرجع حقوق خریداری‌شده و companyEntitlements[] صرفاً مرجع تخصیص است.

```jsonc
{
  "formatVersion": 3,
  "deploymentModel": "dedicated | cloud",
  "subjects": [
    {
      "subjectReference": "<opaque>",
      "subjectKind": "individual | legal",
      "modules": ["finance", "sales"],
      "moduleTerms": [
        {
          "code": "finance",
          "supportUntilUtc": "…",
          "updatesUntilUtc": "…",
          "accessUntilUtc": null
        }
      ],
      "features": [ /* Featureهای خریداری‌شدهٔ همین Subject */ ]
    }
  ],
  "companyEntitlements": [
    {
      "companyReference": "<opaque>",
      "subjectReference": "<opaque>",
      "modules": ["finance"],
      "maxUsers": 25,
      "features": [ /* زیرمجموعه‌ای از Featureهای Subject */ ]
    }
  ]
}
```

قواعد اعتبارسنجی ساختاری v3 (fail-closed):

1. deploymentModel اجباری و فقط dedicated|cloud است؛ Dedicated فقط perpetual و Cloud فقط term می‌پذیرد. این قاعده برای v1/v2 بازتفسیر نمی‌شود.
2. subjectReferenceها یکتا هستند. هر Company باید دقیقاً یک Subject موجود در subjects[] داشته باشد؛ CompanyReference تکراری یا ارجاع به Subject ناموجود رد می‌شود.
3. Subject حقیقی می‌تواند modules=[] و صفر Company داشته باشد؛ این وضعیت برای ثبت خریدار حقیقی قبل از ایجاد واحد حسابداری معتبر است. خالی بودن تخصیص Company به معنی از دست رفتن خرید Subject نیست. Subject حقوقی باید دقیقاً یک Company داشته باشد؛ صفر یا بیشتر از یک با `legal_subject_requires_exactly_one_company` رد می‌شود.
4. هر ماژول در companyEntitlements[].modules باید در subjects[].modules همان Subject باشد. تخصیص ماژول خریداری‌نشده رد می‌شود. Company نمی‌تواند ماژول را از Subject دیگر دریافت کند.
5. هر Feature تخصیص‌یافته به Company باید در Featureهای همان Subject باشد و نوع/ماژول مالک آن با کاتالوگ ثابت تطبیق کند. تخصیص Feature مستقل از UI و صرفاً با Payload امضاشده معتبر می‌شود.
6. برای هر ماژول خریداری‌شده در Subject دقیقاً یک moduleTerms وجود دارد؛ کد تکراری یا خارج از modules[] رد می‌شود. هر Feature نیز باید به ماژول خریداری‌شدهٔ همان Subject تعلق داشته باشد.
7. در Dedicated، accessUntilUtc ممنوع است؛ supportUntilUtc و updatesUntilUtc مستقل و صرفاً برای نمایش/حق خدمات‌اند و انقضای آن‌ها دسترسی ماژول را نمی‌بندد.
8. در Cloud، هر ماژول باید accessUntilUtc داشته باشد و از ExpiresAtUtc قرارداد کلی جلوتر نباشد. در صورت وجود supportUntilUtc باید با accessUntilUtc همان ماژول برابر باشد. انقضای یک ماژول بر ماژول‌های دیگر اثر ندارد.
9. فیلدهای سطح Installation یعنی supportUntilUtc و updatesUntilUtc در v3 مرجع حق هیچ ماژولی نیستند و fallback ایجاد نمی‌کنند؛ فقط برای سازگاری ساختاری/نمایش legacy حفظ می‌شوند.
10. هیچ فیلد parent*، holding*، ownership* یا fiscal* در v3 مجاز نیست؛ تاریخ‌ها UTC و canonical هستند.

### سازگاری نسخه‌ها

| سناریو | رفتار |
|---|---|
| Customer قدیمی (v1/v2) با Envelope v3 | `IsSupportedFormatVersion` رد می‌کند (fail-closed)؛ نصب قبلی دست‌نخورده می‌ماند |
| Customer جدید با Envelope v1/v2 | بدون تغییر؛ `ResolveCompany` همان رفتار v2 |
| لایسنس v2 موجود | معتبر می‌ماند؛ **به Subject حدسی نگاشت نمی‌شود**؛ رفتار قبلی تا Amendment صریح |
| Amendment | `LicenseId`/`InstallationId`/`ProductCode`، `SubjectReference` و `CompanyReference`های قبلی تغییرناپذیرند؛ Sequence افزایشی (قاعدهٔ موجود `LicenseRevisionRules`) |

#### ۶) ترتیب Rollout (بدون صدور پیش از Enforcement)

**اصل غیرقابل‌مذاکره:** Vendor تا زمانی که Customer هدف، اعتبارسنجی v3 و Enforcement واقعی Module/Feature را اجرا و در محیط هدف تأیید نکرده، حق صدور v3 ندارد. آماده‌بودن Parser یا ذخیرهٔ Payload به‌تنهایی کافی نیست.

1. PR قرارداد Customer: افزودن v3 به Contracts (Parser/Canonical Validator/Structural Validation) با حفظ کامل v1/v2؛ تست‌های Subject بدون Company، Company allocation subset، Feature subset، moduleTerms و tampering.
2. PR اجرای Customer: اتصال entitlement Subject و Company allocation به resolver و Runtime Gate برای همهٔ endpointهای ماژول/Feature؛ Dedicated/Cloud Policy و مسیرهای مجاز تمدید/بازیابی/خروجی داده؛ تست منفی/مثبت برای هر ماژول و Feature. این مسیر ابتدا پشت فلگ خاموش می‌ماند.
3. استقرار Customer: نسخهٔ دارای Parser و Enforcement به محیط‌های هدف منتشر و با تست عملیاتی/دو میزبان تأیید می‌شود؛ در این مرحله Gate صدور Vendor همچنان بسته است.
4. PR صدور Vendor: ساخت v3 و Amendment از حقوق Subject و تخصیص Company، همراه با Gate دوکلیدی (تنظیم صریح + قفل کدی CustomerConsumerReady=false). تا تأیید readiness واقعی Customer، هیچ v3 صادر نمی‌شود.
5. آزمون Staging سرتاسری: صدور/امضا → انتقال → اعتبارسنجی Customer → Apply اتمیک → ACK → اجرای واقعی عملیات و رد Feature/ماژول منقضی؛ سپس تأیید مستقل مالک برای بازکردن Gate.
6. v1/v2 بدون تغییر و بدون Subject mapping حدسی می‌مانند. هیچ Migration روی Customer صرفاً از روی این سند اجرا نمی‌شود؛ نیاز آن در PR resolver با بررسی CompanySetupRecords تعیین می‌شود.

### الف‑۳) §۱۰

#### ۱۰) ریسک‌ها و موارد باز

| شناسه | مورد | وضعیت |
|---|---|---|
| OD-30 | الزام Dedicated=perpetual و Cloud=term | Accepted در اصلاحیه D-137؛ پیاده‌سازی NotImplemented |
| OD-31 | شکل «واحد حسابداری شخص حقیقی» در Core بدون Company صوری | `NeedsApproval` (ADR جدا) |
| OD-32 | ثبت تاریخ پشتیبانی مستقل هر ماژول Dedicated در Payload امضاشده، صرفاً اطلاعاتی و بدون قفل نرم‌افزار | Accepted در اصلاحیه D-137؛ پیاده‌سازی NotImplemented |
| OD-33 | سیاست انتقال/ادغام Subject (فروش شرکت، تغییر خریدار) و اثر آن بر `SubjectReference` تغییرناپذیر | `NeedsApproval` |

ریسک اصلی: نصب‌های قدیمی Envelope v3 را رد می‌کنند؛ ترتیب بخش ۶ اجباری است. ریسک دوم: انتخاب `deploymentModel` از Payload به‌جای پیکربندی محلی باعث می‌شود نصبی که پیکربندی‌اش با Payload نمی‌خواند fail-closed شود؛ این رفتار عمدی است (G5) و باید در Runbook اعلام شود.
