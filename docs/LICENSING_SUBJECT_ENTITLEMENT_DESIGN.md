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
| سال مالی / حذف داده | بی‌اثر / هرگز | بی‌اثر / هرگز |

در Dedicated، supportUntilUtc و updatesUntilUtc مستقل هر ماژول اطلاعات تجاری امضاشده‌اند و در تصمیم دسترسی به نرم‌افزار دخالت ندارند. در Cloud، accessUntilUtc مرجع انقضای دسترسی ماژول است؛ چون اشتراک Cloud شامل دسترسی و پشتیبانی همان ماژول است، supportUntilUtc در صورت ارسال باید با accessUntilUtc برابر باشد. هیچ تاریخ سطح Installation جایگزین تاریخ هر ماژول نمی‌شود.

تصمیم خالص برای عملیات ماژول باید زنجیرهٔ زیر را بررسی کند: Payload امضاشده و معتبر → Subject معتبر → Company تخصیص‌یافته به همان Subject → ماژول در entitlement Subject → همان ماژول در تخصیص Company → Policy دوره‌ای Dedicated/Cloud. ورودی شامل SubjectReference، CompanyReference، کد ماژول و زمان است؛ ردهای پایدار شامل subject_not_entitled، company_not_allocated_to_subject، module_not_allocated_to_company و module_subscription_expired هستند. این Policy در PR پیاده‌سازی بعدی و با تست مستقل تعریف می‌شود؛ این PR هیچ Runtime را تغییر نمی‌دهد.

## ۵) قرارداد Payload (FormatVersion = 3، افزایشی نسبت به v2)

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
3. Subject می‌تواند modules=[] و صفر Company داشته باشد؛ این وضعیت برای ثبت خریدار حقیقی قبل از ایجاد واحد حسابداری معتبر است. خالی بودن تخصیص Company به معنی از دست رفتن خرید Subject نیست.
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

## ۶) ترتیب Rollout (بدون صدور پیش از Enforcement)

**اصل غیرقابل‌مذاکره:** Vendor تا زمانی که Customer هدف، اعتبارسنجی v3 و Enforcement واقعی Module/Feature را اجرا و در محیط هدف تأیید نکرده، حق صدور v3 ندارد. آماده‌بودن Parser یا ذخیرهٔ Payload به‌تنهایی کافی نیست.

1. PR قرارداد Customer: افزودن v3 به Contracts (Parser/Canonical Validator/Structural Validation) با حفظ کامل v1/v2؛ تست‌های Subject بدون Company، Company allocation subset، Feature subset، moduleTerms و tampering.
2. PR اجرای Customer: اتصال entitlement Subject و Company allocation به resolver و Runtime Gate برای همهٔ endpointهای ماژول/Feature؛ Dedicated/Cloud Policy و مسیرهای مجاز تمدید/بازیابی/خروجی داده؛ تست منفی/مثبت برای هر ماژول و Feature. این مسیر ابتدا پشت فلگ خاموش می‌ماند.
3. استقرار Customer: نسخهٔ دارای Parser و Enforcement به محیط‌های هدف منتشر و با تست عملیاتی/دو میزبان تأیید می‌شود؛ در این مرحله Gate صدور Vendor همچنان بسته است.
4. PR صدور Vendor: ساخت v3 و Amendment از حقوق Subject و تخصیص Company، همراه با Gate دوکلیدی (تنظیم صریح + قفل کدی CustomerConsumerReady=false). تا تأیید readiness واقعی Customer، هیچ v3 صادر نمی‌شود.
5. آزمون Staging سرتاسری: صدور/امضا → انتقال → اعتبارسنجی Customer → Apply اتمیک → ACK → اجرای واقعی عملیات و رد Feature/ماژول منقضی؛ سپس تأیید مستقل مالک برای بازکردن Gate.
6. v1/v2 بدون تغییر و بدون Subject mapping حدسی می‌مانند. هیچ Migration روی Customer صرفاً از روی این سند اجرا نمی‌شود؛ نیاز آن در PR resolver با بررسی CompanySetupRecords تعیین می‌شود.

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
| ۱ | شخص حقیقی بدون Company | Subject دارای entitlement خریداری‌شده و companyEntitlements=[]؛ حق خرید معتبر و محفوظ است، اما عملیات Company تا تخصیص صریح فعال نمی‌شود | طراحی؛ آزمون v3 در PR قرارداد لازم است |
| ۲ | مادر خرید می‌کند، زیرمجموعه نه | زیرمجموعه Subject جدا دارد یا اصلاً ردیف entitlement ندارد ⇒ `company_not_entitled` | ✅ آزمون `EntitlementPolicyEngine` |
| ۳ | دو شرکت مستقل، ماژول‌های متفاوت | هر Company به Subject خودش متصل و فقط زیرمجموعه ماژول‌های خریداری‌شده همان Subject را دریافت می‌کند | آزمون تخصیص v3 در PR قرارداد لازم است |
| ۴ | Dedicated، چهار ماژول، فقط یکی تمدید | هر چهار ماژول قابل استفاده؛ فقط پشتیبانی همان یک ماژول تمدید می‌شود | آزمون per-module در PR قرارداد لازم است |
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
| OD-30 | الزام Dedicated=perpetual و Cloud=term | Accepted در اصلاحیه D-137؛ پیاده‌سازی NotImplemented |
| OD-31 | شکل «واحد حسابداری شخص حقیقی» در Core بدون Company صوری | `NeedsApproval` (ADR جدا) |
| OD-32 | ثبت تاریخ پشتیبانی مستقل هر ماژول Dedicated در Payload امضاشده، صرفاً اطلاعاتی و بدون قفل نرم‌افزار | Accepted در اصلاحیه D-137؛ پیاده‌سازی NotImplemented |
| OD-33 | سیاست انتقال/ادغام Subject (فروش شرکت، تغییر خریدار) و اثر آن بر `SubjectReference` تغییرناپذیر | `NeedsApproval` |

ریسک اصلی: نصب‌های قدیمی Envelope v3 را رد می‌کنند؛ ترتیب بخش ۶ اجباری است. ریسک دوم: انتخاب `deploymentModel` از Payload به‌جای پیکربندی محلی باعث می‌شود نصبی که پیکربندی‌اش با Payload نمی‌خواند fail-closed شود؛ این رفتار عمدی است (G5) و باید در Runbook اعلام شود.
