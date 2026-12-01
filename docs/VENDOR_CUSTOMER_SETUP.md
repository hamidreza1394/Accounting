# ویزارد راه‌اندازی مشتری Vendor — قرارداد مشترک

- **وضعیت:** `Proposed`. پیاده‌سازی در شاخهٔ `feat/vendor-customer-setup-wizard` در جریان است. پس از Build و تست واقعی به `Implemented` تغییر می‌کند.
- **بازبینی معماری (opus، 2026-12-01):** این نسخه یافته‌های آن را اعمال کرده است: ترتیب مراحل مطابق سیستم واقعی، حذف فیلدهای متعارض با D-097 و D-100، و محاسبهٔ مراحل فقط از شواهد.
- **ADR:** D-127 (`docs/DECISIONS.md`). ADRهای مرتبط: D-058، D-059/D-060، D-097..D-102، D-106 (بدون تغییر)، D-107، D-125، D-126.

این سند قرارداد بین سرور (`Vendor.Host`) و کلاینت (`Vendor.Web`) است. هر Agent یا توسعه‌دهنده باید فقط مطابق همین سند تغییر دهد؛ تغییر قرارداد باید اول در این سند و ADR ثبت شود.

## ۱. اصول

1. **حداقل اطلاعات اجباری.** هر فیلد یکی از سه دسته است: **Required** (بدون آن، مرحلهٔ حیاتی جلو نمی‌رود)، **Optional** (هر زمان قابل تکمیل) و **Deferred** (فقط پس از راه‌اندازی یا از فرایند فنی پر می‌شود). این دسته‌بندی در اعتبارسنجی سرور، API و فرم کلاینت یکسان است.
2. **پیش‌نویس هیچ‌چیز را فعال نمی‌کند.** ذخیرهٔ ویزارد فقط پیشرفت را ثبت می‌کند. وضعیت مجوز، نصب و Provisioning را تغییر نمی‌دهد. صدور فقط از مسیر تأیید موجود (Maker-Checker) و Signer فعلی انجام می‌شود.
3. **وضعیت واقعی، نه ادعای UI.** وضعیت «فعال» فقط از نتیجهٔ واقعی ثبت‌شده محاسبه می‌شود. منبع آن فایل پاسخ امضاشدهٔ مشتری (`AcknowledgementResult`) است، نه کلیک کاربر.
4. **بدون تغییر در:**
   - Payload امضاشدهٔ مجوز و قرارداد Licensing v2
   - Provisioning v5 و D-106
   - Runtime Gate، Signer، CNG/Key Ceremony و توپولوژی دیتابیس
   - مدل Tenant (D-087)
5. **Schema فقط افزایشی.** همهٔ ستون‌های جدید Nullable هستند و جدول جدید هیچ دادهٔ موجودی را تغییر نمی‌دهد. Migration روی هیچ دیتابیس واقعی اجرا نمی‌شود.

## ۲. دسته‌بندی فیلدها

### مشتری (`VendorCustomer`)
| فیلد | دسته | قاعده |
|---|---|---|
| `CustomerNumber` | Required (سیستمی) | اگر خالی ارسال شود، خودکار با الگوی `CUS-0001` ساخته می‌شود؛ یکتا. پس از ایجاد تغییرناپذیر است (`customer_number_immutable`)، چون در فایل مجوز و trust store استفاده می‌شود. |
| `CustomerType` | Required برای ثبت جدید | `Individual` یا `Legal`. ردیف‌های قدیمی `null` هستند و «نامشخص» نمایش داده می‌شوند. |
| `LegalName` | Required | برای حقیقی: نام و نام خانوادگی. |
| `DisplayName` | Required | پیش‌فرض کلاینت همان `LegalName` است. |
| `NationalId` (شناسهٔ ملی حقوقی) | Optional | ۱۱ رقم؛ فقط برای `Legal`. یکتا در صورت وجود (`customer_national_id_exists`). |
| `RegistrationNumber`، `EconomicCode` | Optional | فقط برای `Legal`. |
| `NationalCode` (کد ملی) | Optional | ۱۰ رقم با رقم کنترل؛ فقط برای `Individual`. یکتا در صورت وجود (`customer_national_code_exists`). دادهٔ شخصی است: در Log، Audit و پیام خطا نوشته نمی‌شود. |
| تماس: `ContactName`، `ContactTitle`، `Phone`، `Mobile`، `Email`، `FinanceEmail`، `SupportEmail` | Optional | ایمیل با همان قاعدهٔ سرور (`x@y`). |
| نشانی: `Country`، `Province`، `City`، `Address`، `PostalCode` (۱۰ رقم)، `SitePhone` | Optional | |
| `Notes`، `ReferralSource` | Optional | |
| `Status`، `CreatedAtUtc` | سیستمی | |

ارقام فارسی و عربی در ورودی عددی پیش از اعتبارسنجی به لاتین تبدیل می‌شوند، هم در کلاینت و هم در سرور. سرور رشتهٔ خالی را `NULL` ذخیره می‌کند تا ایندکس‌های یکتای فیلترشده تصادم کاذب ندهند. ستون‌ها `nvarchar` با طول محدود هستند.

### قرارداد (`VendorContract`)؛ کل مرحله Optional
شمارهٔ قرارداد (Required در صورت ثبت)، `Title`، `ContractType` (`Sale`، `Subscription`، `Support`، `Other`)، `SignedAtUtc`، شروع (Required در صورت ثبت)، پایان، `Status`، `Amount` (decimal ≥ 0)، ارز، `Notes`.
- قواعد تاریخ: پایان ≥ شروع؛ امضا ≤ پایان.
- نبود قرارداد در همه‌جا «بدون قرارداد» نمایش داده می‌شود.
- انقضای قرارداد مجوز دائمی را باطل نمی‌کند.

### مجوز (`VendorLicense`) — بدون ستون جدید
| فیلد | دسته |
|---|---|
| مشتری، `ProductCode` | Required |
| `LicenseNumber` | Required (سیستمی): اگر خالی باشد خودکار با الگوی `LIC-0001` ساخته می‌شود |
| `LicenseKind` (`perpetual`/`term`) | Required (قاعدهٔ موجود) |
| `ValidFromUtc` | Required |
| `ValidUntilUtc` | Required برای term؛ ممنوع برای perpetual (قاعدهٔ موجود) |
| زیرسیستم‌ها | Required: دست‌کم یکی، فقط از کاتالوگ، بدون پیش‌انتخاب (قاعدهٔ موجود) |
| `MaxCompanies` | Required (≥۱) برای ثبت جدید؛ ستون همچنان Nullable است |
| `GraceDays` | Optional؛ پیش‌فرض سیاست ۳۰ روز، سقف ۹۰ |
| قرارداد، نصب | Optional (قاعدهٔ موجود: هر دو باید متعلق به همان مشتری باشند) |

**`NeedsApproval` و پیاده‌سازی‌نشده (UI این را صریح می‌گوید و فیلد ساختگی ندارد):**
- **تاریخ شروع و پایان پشتیبانی روی مجوز:** با D-097 تعارض دارد. پشتیبانی به‌ازای نصب تعریف می‌شود و منبع آن `SupportUntilUtc` در Payload امضاشده است؛ تمدید فقط از مسیر amendment است. خلاصهٔ مشتری وضعیت پشتیبانی را از همین Payload امضاشده می‌خواند.
- **سقف نشست هم‌زمان:** مدل اعمال آن در D-100 هنوز `NeedsApproval` است.
- **سیاست تمدید خودکار:** چنین مسیری وجود ندارد.
- **سه نوع «اختصاصی دائمی / اختصاصی مدت‌دار / ابری مدت‌دار» و قاعدهٔ «ابری ⇒ مدت‌دار»:** قاعدهٔ تجاری جدید است. `LicensePayload` فیلد Deployment ندارد و D-097 بند ۱ دربارهٔ مجوز مدت‌دارِ اختصاصی باید با مالک روشن شود. فعلاً نوع مجوز همان perpetual/term است و نوع استقرار فقط روی نصب ثبت می‌شود.

### نصب (`VendorInstallation`)
| فیلد | دسته |
|---|---|
| مشتری، `Name`، `DeploymentType` (`Dedicated`/`Cloud`) | Required |
| `InstallationCode` | Required (سیستمی): خودکار با الگوی `INS-0001` اگر خالی باشد؛ پس از ایجاد تغییرناپذیر (`installation_code_immutable`) |
| `Id` (شناسهٔ پایدار) | سیستمی؛ جدا از کد نمایشی |
| `Environment` | موجود؛ پیش‌فرض `Production` |
| `Domain`، `Hostname`، `OperatingSystem`، `ProductVersion`، `Edition`، `Notes` | Optional |
| اثر انگشت سخت‌افزار و کلید نصب | Deferred: فقط از فرایند فنی (فایل امضاشدهٔ مشتری)؛ هیچ فیلد ورودی در UI یا API ندارد |

## ۳. پیشرفت ویزارد (`VendorCustomerSetup`) — جدول جدید

| ستون | نوع |
|---|---|
| `Id` | Guid PK |
| `CustomerId` | Guid FK → Customers (Restrict) |
| `Status` | `InProgress`، `Completed`، `Cancelled` |
| `CurrentStep` | int ۱..۸ |
| `ContractSkipped` | bit؛ کاربر صریحاً «بدون قرارداد» را انتخاب کرده است |
| `ContractId`، `LicenseId`، `InstallationId`، `ProvisioningRequestId` | Guid? FK (Restrict)؛ همه باید متعلق به همان مشتری باشند |
| `CreatedByUserId` | Guid |
| `CreatedAtUtc`، `UpdatedAtUtc`، `CompletedAtUtc?`، `RowVersion` | |

- ایندکس یکتای فیلترشده: `CustomerId WHERE Status = 'InProgress'`. هر مشتری در هر لحظه حداکثر یک راه‌اندازی باز دارد. راه‌اندازی جدید برای مشتری موجود پس از پایان یا لغو قبلی مجاز است.

### مراحل (ترتیب مطابق سیستم واقعی)
در سیستم واقعی، درخواست Provisioning فقط برای مجوزی ساخته می‌شود که `Status = Issued` دارد و پاکت امضاشده‌اش موجود است (`VendorProvisioningLicenseResolver`). پس «بازبینی و صدور» پیش از «تنظیمات Provisioning» می‌آید. عنوان‌های مأموریت حفظ شده‌اند؛ فقط ترتیب ۵ تا ۷ مطابق وابستگی واقعی است.

| # | مرحله | حیاتی | شاهد تکمیل (محاسبه در سرور؛ کلاینت نمی‌تواند ادعا کند) |
|---|---|---|---|
| 1 | مشتری | بله | مشتری وجود دارد. |
| 2 | قرارداد | خیر | `ContractId` متعلق به مشتری است، یا `ContractSkipped = true`. |
| 3 | محصول و مجوز | بله | `LicenseId` متعلق به مشتری است. |
| 4 | نصب | بله | `InstallationId` متعلق به مشتری است. |
| 5 | بازبینی و صدور مجوز | بله | مجوز `Status = Issued` و `LastIssuedSequence ≥ 1` دارد. صدور فقط از مسیر تأیید موجود (Maker-Checker با تأییدکنندهٔ دیگر) و Signer فعلی انجام می‌شود. |
| 6 | تنظیمات Provisioning | بله | `ProvisioningRequestId` برای همان مشتری و نصب است. |
| 7 | درخواست فعال‌سازی (بستهٔ امضاشده) | بله | درخواست Provisioning `SignedAtUtc != null` دارد. |
| 8 | نصب مجوز و اتمام | بله | `Status = Confirmed`، `ConfirmedAtUtc` و `AcknowledgementSha256` غیر NULL، و `AcknowledgementResult` برابر `Applied` یا `AlreadyApplied` (همان شرط `VendorProvisioningEndpoints`). |

- `currentStep` (مرحلهٔ جاری کاربر) تنها حالتی است که کلاینت ذخیره می‌کند. همهٔ علامت‌های «تکمیل» در هر پاسخ از شواهد بالا ساخته می‌شوند (`verifiedSteps`).
- درصد پیشرفت فقط از مراحل حیاتی محاسبه می‌شود.
- وضعیت مراحل ۵ تا ۸ با همان منطق `VendorLifecycleReadinessRules` هم‌خوان است و منطق موازی تازه ساخته نمی‌شود.

### API
همهٔ Mutationها Anti-forgery، RowVersion و Audit دارند (`vendor.customer_setup.created`، `vendor.customer_setup.updated`، `vendor.customer_setup.completed`، `vendor.customer_setup.cancelled`). خواندن نیازمند `CustomersRead` و تغییر نیازمند `CustomersManage` است (مجوز منبع‌محور مشتری).

| روش و مسیر | بدنه | پاسخ و خطا |
|---|---|---|
| `POST /api/vendor/customer-setups` | `{ customerId }` | `201 SetupResponse`؛ `409 setup_in_progress` همراه با `{ setupId }`؛ `400 customer_not_found` |
| `GET /api/vendor/customer-setups?customerId=&status=` | | `200 VendorPageResponse<SetupResponse>` |
| `GET /api/vendor/customer-setups/{id}` | | `200 SetupResponse` |
| `PUT /api/vendor/customer-setups/{id}` | `{ currentStep, contractSkipped, contractId?, licenseId?, installationId?, provisioningRequestId?, rowVersion }` | `200`؛ `400 invalid_setup_step`، `400 setup_link_customer_mismatch`، `409 stale_row_version`، `409 setup_not_in_progress`. رفتن به مرحلهٔ حیاتی بعدی وقتی مرحلهٔ حیاتی قبلی شاهد ندارد: `409 setup_step_not_satisfied` |
| `POST /api/vendor/customer-setups/{id}/complete` | `{ rowVersion }` | `200`؛ `409 setup_step_not_satisfied` تا وقتی مرحلهٔ ۸ واقعاً برقرار نباشد |
| `POST /api/vendor/customer-setups/{id}/cancel` | `{ rowVersion }` | `200`؛ هیچ رکورد مرتبطی حذف یا غیرفعال نمی‌شود |
| `GET /api/vendor/customers/{id}/summary` | | `200 CustomerSummaryResponse` |

`SetupResponse`: `id`، `customerId`، `status`، `currentStep`، `contractSkipped`، `verifiedSteps[]` (محاسبهٔ سرور)، `contractId`، `licenseId`، `installationId`، `provisioningRequestId`، `softwareStatus`، `createdAtUtc`، `updatedAtUtc`، `completedAtUtc`، `rowVersion`.

`CustomerSummaryResponse`: `customerId`، `softwareStatus`، `profileCompleteness`، `missingProfileFields[]`، تعداد قراردادها/مجوزها/نصب‌ها/درخواست‌های فعال‌سازی، `nearestLicenseExpiryUtc`، `supportStatus` (`None`، `Active`، `Expired`)، `warnings[]` (کدها)، `activeSetupId`.

### وضعیت‌های مستقل
- **وضعیت راه‌اندازی نرم‌افزار** (`softwareStatus`):
  - `Ready` (آماده راه‌اندازی): مجوز یا نصبی وجود ندارد و راه‌اندازی بازی نیست.
  - `InProgress` (در حال راه‌اندازی): راه‌اندازی باز است.
  - `AwaitingActivation` (در انتظار فعال‌سازی): مجوزی `Issued` است، اما پاسخ موفق مشتری نرسیده است.
  - `Active` (فعال): دست‌کم یک درخواست Provisioning شرط مرحلهٔ ۸ را دارد.
  - `Failed` (دارای خطای راه‌اندازی): آخرین پاسخ مشتری ناموفق است یا `FailureCode` دارد.
- **وضعیت تکمیل پرونده** (`profileCompleteness`):
  - `Basic` (اطلاعات پایه ثبت شده): فقط فیلدهای Required پر شده‌اند.
  - `Incomplete` (اطلاعات تکمیلی ناقص): بخشی از فیلدهای Optional چک‌لیست پر شده است.
  - `Complete` (پرونده تکمیل شده): همهٔ فیلدهای چک‌لیست پر شده‌اند.
  - چک‌لیست بر اساس نوع مشتری تعیین می‌شود. حقوقی: شناسهٔ ملی، کد اقتصادی، نام رابط، موبایل یا تلفن، ایمیل، استان، شهر، نشانی و کد پستی. حقیقی: کد ملی و همان فیلدهای تماس و نشانی.

### هشدارهای خلاصه
- `support_expired`: `SupportUntilUtc` در آخرین Payload امضاشدهٔ مجوز دائمی گذشته است. فقط هشدار است و مانع کار نمی‌شود (D-097). اگر Payload این فیلد را نداشته باشد، `supportStatus = None` است.
- `license_expiring_soon`: پایان مجوز term کمتر از ۳۰ روز دیگر است.
- `license_expired`
- `no_contract`
- `profile_incomplete`

## ۴. تاریخ (الحاقیهٔ تقویم شمسی)
- مقدار داخلی همیشه تاریخ میلادی ISO (`yyyy-MM-dd`) است.
- تبدیل به UTC با `dayStartUtc` انجام می‌شود (D-067 و `docs/TIME_CONTRACT.md`).
- همهٔ فیلدهای تاریخ Vendor از یک کامپوننت `JalaliDateField` استفاده می‌کنند که هم انتخاب از تقویم و هم تایپ دستی (`۱۴۰۵/۰۹/۱۰` با ارقام فارسی یا لاتین) را می‌پذیرد.
- ترتیب تاریخ‌ها در کلاینت و سرور با همان قواعد بالا بررسی می‌شود.

## ۵. خارج از دامنه در این نسخه (Deferred یا NeedsApproval؛ صریح در UI)
- تمدید، تعلیق و ابطال مجوز با دلیل. ابطال آفلاین و amendment فعلی جداگانه‌اند و تغییر نکردند.
- تب «تاریخچه و Audit» به صورت فهرست رویداد. Audit همچنان ثبت می‌شود، ولی endpoint فهرست ندارد.
- فیلدهای بخش «NeedsApproval» مجوز.
