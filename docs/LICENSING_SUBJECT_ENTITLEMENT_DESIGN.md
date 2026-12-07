# طراحی License Subject و Entitlement بر پایهٔ مدل تجاری Dedicated و Cloud — `Proposed`

> **وضعیت سند:** طراحی فنی PR مرحلهٔ اول. قواعد کسب‌وکار بخش ۱ با دستور صریح مالک (2026-12-07) `Accepted` هستند؛ قرارداد Payload، Schema و Policy این سند `Proposed` است و تا تأیید صریح مالک اجرا نمی‌شود. **هیچ کد Runtime، Migration، Schema یا رفتار دسترسی در این PR تغییر نکرده است.** مرجع تصمیم: [D-137](DECISIONS.md).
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

Core هر داده حسابداری را زیر یک `Company` نگه می‌دارد و هیچ «واحد حسابداری فردی» بدون `Company` وجود ندارد. بنابراین لایسنس می‌تواند خریدار حقیقی را **بدون Company** نگه دارد (بخش ۳)، ولی **ثبت داده حسابداری** برای او همچنان یک واحد حسابداری لازم دارد. راهکار پیشنهادی (نیازمند ADR و تأیید جدا، در این PR انجام نمی‌شود): `Company` نوع «واحد حسابداری شخص حقیقی» که فقط وقتی خود شخص آن را ایجاد می‌کند ساخته می‌شود، نه به‌صورت خودکار و صوری. تا آن زمان حق استفادهٔ خریدار حقیقی در لایسنس ثبت می‌شود و تخصیص به Company با Amendment انجام می‌شود.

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

## ۷) طرح Schema و Migration (فقط طرح؛ هیچ‌کدام در این PR ساخته نشد)

اصل: **جدول موازی نساز**. ستون‌ها و جدول موجود در صورت امکان بازاستفاده می‌شوند.

### Vendor (Migration افزایشی، Nullable، بدون Backfill خودکار)

| تغییر | دلیل / بازاستفاده |
|---|---|
| جدول جدید `VendorLicenseSubjects` (`Id`، `CustomerId` FK، `SubjectReference` یکتا، `SubjectKind`، `Descriptor`، `Status`، `CreatedAtUtc`، `RowVersion`) | تنها مفهوم واقعاً جدید. `Customer` یکی است ولی ممکن است چند خریدار حقوقی مستقل داشته باشد. شناسهٔ ملی/کد ملی همچنان فقط در `VendorCustomers` می‌ماند. |
| بازاستفاده از `VendorLicense.CompanyEntitlementsDraftJson` برای Draft v3 (افزودن `subjectReference` و `moduleTerms` داخل JSON) | بدون ستون جدید؛ سقف ۶۴ KiB و اعتبارسنجی ساختاری موجود |
| بازاستفاده از `VendorInstallation.DeploymentType` برای `deploymentModel` | مقدارهای `Dedicated`/`Cloud` همین الان اعتبارسنجی می‌شوند (G7)؛ ستون جدید نیاز نیست |
| بدون ستون جدید برای پایان قرارداد Cloud | همان `VendorLicense.ValidUntilUtc` / `ExpiresAtUtc` Payload |
| تمدید پشتیبانی هر ماژول | از مسیر موجود Amendment (`VendorLicenseAmendmentRequest`) با نوع تغییر `moduleTerms`؛ تاریخچهٔ صدور و تمدید حذف نمی‌شود |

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
| ۱ | شخص حقیقی بدون Company | `subjects=[individual]`، `companyEntitlements=[]`؛ مجوز معتبر است و Company صوری ساخته نمی‌شود | طراحی؛ آزمون ساختار فعلی (Payload با فهرست خالی معتبر است) |
| ۲ | مادر خرید می‌کند، زیرمجموعه نه | زیرمجموعه Subject جدا دارد یا اصلاً ردیف entitlement ندارد ⇒ `company_not_entitled` | ✅ آزمون `EntitlementPolicyEngine` |
| ۳ | دو شرکت مستقل، ماژول‌های متفاوت | هر Company با Subject خودش و `modules` خودش | ✅ آزمون |
| ۴ | Dedicated، چهار ماژول، فقط یکی تمدید | هر چهار `Allow`؛ پشتیبانی فقط یک ماژول تمدید | ✅ آزمون Perpetual با پشتیبانی منقضی؛ per-module در PR دوم |
| ۵ | همان وضعیت در Cloud | فقط ماژول با `accessUntilUtc` معتبر `Allow` | طراحی (بدون کد v3 در این PR) |
| ۶ | قرارداد کلی Cloud منقضی | `Restricted` ⇒ دسترسی عادی بسته؛ مسیر تمدید/بازیابی باز (D-098) | ✅ آزمون `Restricted` پس از انقضا؛ گیت در PR چهارم |
| ۷ | سال مالی جدید | هیچ اثری | ✅ آزمون قفل «فیلد مالی در Payload نیست» |
| ۸ | تمدید | Amendment با Sequence بزرگ‌تر ⇒ دسترسی طبق entitlement جدید | قاعدهٔ موجود `LicenseRevisionRules`؛ آزمون‌های قبلی |
| ۹ | حذف داده/شرکت دیگر | هیچ مسیر حذف؛ Company دیگر `company_not_entitled` | ✅ آزمون |

آزمون‌های این PR فقط **قرارداد فعلی** را قفل می‌کنند (invariantهایی که PR دوم نباید بشکند)؛ چون v3 هنوز در کد نیست، قواعد صرفاً v3 (`moduleTerms`، `subjects`) آزمون ندارند و این محدودیت صریحاً گزارش می‌شود.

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
