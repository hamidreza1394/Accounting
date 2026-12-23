# ویزارد راه‌اندازی مشتری Vendor — قرارداد مشترک

- **وضعیت:** قرارداد: مطابق D-127 (`Accepted`)؛ پیاده‌سازی: `Implemented` در شاخهٔ `feat/vendor-customer-setup-wizard` (Build و تست کامل Vendor روی SQL Server واقعی و Vitest در 2026-12-01 موفق). تا ادغام و سبز شدن CI، `Verified` نیست. دو مورد `NeedsApproval` در بخش ۵ باز است.
- **بازبینی معماری (opus، 2026-12-01):** این نسخه یافته‌های آن را اعمال کرده است: ترتیب مراحل مطابق سیستم واقعی، حذف فیلدهای متعارض با D-097 و D-100، و محاسبهٔ مراحل فقط از شواهد.
- **ADR:** D-127 (`docs/DECISIONS.md`). ADRهای مرتبط: D-058، D-059/D-060، D-097..D-102، D-109، D-113 و Provisioning v1–v5 (`docs/LICENSING.md`) (بدون تغییر)، D-107، D-125، D-126.

این سند قرارداد بین سرور (`Vendor.Host`) و کلاینت (`Vendor.Web`) است. هر Agent یا توسعه‌دهنده باید فقط مطابق همین سند تغییر دهد؛ تغییر قرارداد باید اول در این سند و ADR ثبت شود.

## ۱. اصول

1. **حداقل اطلاعات اجباری.** هر فیلد یکی از سه دسته است: **Required** (بدون آن، مرحلهٔ حیاتی جلو نمی‌رود)، **Optional** (هر زمان قابل تکمیل) و **Deferred** (فقط پس از راه‌اندازی یا از فرایند فنی پر می‌شود). این دسته‌بندی در اعتبارسنجی سرور، API و فرم کلاینت یکسان است.
2. **پیش‌نویس هیچ‌چیز را فعال نمی‌کند.** ذخیرهٔ ویزارد فقط پیشرفت را ثبت می‌کند. وضعیت مجوز، نصب و Provisioning را تغییر نمی‌دهد. صدور فقط از مسیر تأیید موجود (ثبت درخواست ← تصمیم اپراتور مجاز با همان هویت) و Signer فعلی انجام می‌شود. طبق D-109، در Vendor نسخهٔ اول همان اپراتور مجاز می‌تواند درخواست و تأیید را انجام دهد؛ Approval، Audit، RowVersion و Signer با رفتار fail-closed باقی‌اند و Maker-Checker دونفره فقط با ADR آینده فعال می‌شود.
3. **وضعیت واقعی، نه ادعای UI.** وضعیت «فعال» فقط از نتیجهٔ واقعی ثبت‌شده محاسبه می‌شود. منبع آن فایل پاسخ امضاشدهٔ مشتری (`AcknowledgementResult`) است، نه کلیک کاربر.
4. **بدون تغییر در:**
   - Payload امضاشدهٔ مجوز و قرارداد Licensing v2
   - Provisioning v1–v5 (`docs/LICENSING.md`) و D-113
   - Runtime Gate، Signer، CNG/Key Ceremony و توپولوژی دیتابیس
   - مدل Tenant (D-087)
5. **Schema فقط افزایشی.** همهٔ ستون‌های جدید جداول موجود Nullable هستند و جدول جدید هیچ دادهٔ موجودی را تغییر نمی‌دهد. Migration (`20261201064250_VendorCustomerSetupWizard`) روی هیچ دیتابیس واقعی اجرا نمی‌شود. قیدهای CHECK افزوده‌شده در بخش ۶ آمده‌اند.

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
شمارهٔ قرارداد (Required در صورت ثبت)، `Title`، `ContractType` (`Sale`، `Subscription`، `Support`، `Other`)، `SignedAtUtc`، شروع (Required در صورت ثبت)، پایان، `Status`، `Amount` (decimal ≥ 0، `decimal(18,2)`؛ رشتهٔ اعشاری دقیق در API طبق D-128: خروجی `"1250000.00"`، ورودی رشتهٔ دقیق یا JSON number قدیمی)، ارز، `Notes`.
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
| `InstallationCode` | Required (سیستمی): خودکار با الگوی `INS-0001-K7Q2M9XB` (شماره + بخش تصادفی، D-161) اگر خالی باشد؛ پس از ایجاد تغییرناپذیر (`installation_code_immutable`) |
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
| 5 | بازبینی و صدور مجوز | بله | مجوز `Status = Issued` و `LastIssuedSequence ≥ 1` دارد و `InstallationId` مجوز برابر `InstallationId` همین راه‌اندازی است. همان اپراتور مجاز، درخواست صدور را ثبت و از مسیر تصمیم موجود تأیید می‌کند؛ سپس Signer سرور پاکت را امضا می‌کند. کاربر دوم یا مراجعهٔ جداگانه به صف تأیید لازم نیست (D-109). |
| 6 | تنظیمات Provisioning | بله | `ProvisioningRequestId` برای همان مشتری و نصب است. |
| 7 | درخواست فعال‌سازی (بستهٔ امضاشده) | بله | همان اپراتور مجاز درخواست را از مسیر تصمیم موجود تأیید می‌کند؛ درخواست Provisioning `SignedAtUtc != null` دارد و بستهٔ امضاشده آماده تحویل است (D-109). |
| 8 | نصب مجوز و اتمام | بله | `Status = Confirmed`؛ `ConfirmedAtUtc`، `AcknowledgedAtUtc` و `AcknowledgementSha256` غیر NULL؛ و `AcknowledgementResult` ∈ {`Applied`، `AlreadyApplied`}. |

**پیش‌شرط مرحلهٔ ۵:** مجوز پیش‌نویس باید **پیش از صدور** به نصب همین راه‌اندازی متصل شود، چون `InstallationId` در Payload امضاشده قرار می‌گیرد (`VendorLicensePayloadBuilder`) و Provisioning همان را تطبیق می‌دهد (`VendorProvisioningLicenseResolver`). پس از صدور، تغییر نصب فقط با amendment یا مجوز جدید ممکن است. ترتیب مراحل تغییر نکرده است؛ UI در این حالت هشدار می‌دهد و اتصال مجوز پیش‌نویس به نصب را پیشنهاد می‌کند.

- `currentStep` (مرحلهٔ جاری کاربر) تنها حالتی است که کلاینت ذخیره می‌کند. همهٔ علامت‌های «تکمیل» در هر پاسخ از شواهد بالا ساخته می‌شوند (`verifiedSteps`).
- درصد پیشرفت فقط از مراحل حیاتی محاسبه می‌شود.
- شرط مرحلهٔ ۸ هم‌ارز شرط موفقیت در `VendorProvisioningEndpoints` است و با تست واحد پوشش داده شده است؛ این شرط در قواعد ویزارد جداگانه پیاده شده و هم‌ارزی آن با تست حفظ می‌شود، نه با اشتراک کد.

### API
همهٔ Mutationها Anti-forgery، RowVersion و Audit دارند (`vendor.customer-setup.created`، `vendor.customer-setup.updated`، `vendor.customer-setup.completed`، `vendor.customer-setup.cancelled`؛ با خط تیره، چون الگوی `VendorAuditWriter` زیرخط را رد می‌کند). خواندن نیازمند `CustomersRead` و تغییر نیازمند `CustomersManage` است (مجوز منبع‌محور مشتری).

| روش و مسیر | بدنه | پاسخ و خطا |
|---|---|---|
| `POST /api/vendor/customer-setups` | `{ customerId }` | `201 SetupResponse`؛ `409 setup_in_progress` همراه با `{ setupId }`؛ `400 customer_not_found` |
| `GET /api/vendor/customer-setups?customerId=&status=` | | `200 VendorPageResponse<SetupResponse>`؛ `400 invalid_setup_status` |
| `GET /api/vendor/customer-setups/{id}` | | `200 SetupResponse` |
| `PUT /api/vendor/customer-setups/{id}` | `{ currentStep, contractSkipped, contractId?, licenseId?, installationId?, provisioningRequestId?, rowVersion }` | `200`؛ `400 invalid_setup_step`، `400 setup_link_customer_mismatch`، `400 setup_provisioning_installation_mismatch` (`provisioningRequestId` به نصبی غیر از `installationId` ارسالی تعلق دارد، یا `installationId` خالی است)، `400 setup_provisioning_license_mismatch` (Payload امضاشدهٔ درخواست راه‌اندازی به لایسنسی غیر از `licenseId` ارسالی بسته شده، لایسنس خالی است، یا Payload بدون `licenseId` معتبر/قابل‌خواندن است؛ شاهد فقط برای همان لایسنس مرتبط معتبر است)، `409 stale_row_version`، `409 setup_not_in_progress`. رفتن به مرحلهٔ حیاتی بعدی وقتی مرحلهٔ حیاتی قبلی شاهد ندارد: `409 setup_step_not_satisfied` |
| `POST /api/vendor/customer-setups/{id}/complete` | `{ rowVersion }` | `200`؛ `409 setup_step_not_satisfied` اگر هر یک از مراحل حیاتی (۱، ۳، ۴، ۵، ۶، ۷، ۸) در لحظهٔ تکمیل دیگر شاهد نداشته باشد؛ بررسی نهایی شاهد داخل همان تراکنش `Serializable` انجام می‌شود تا ابطال/تغییر هم‌زمان شاهد نتواند بین اعتبارسنجی و Commit قرار بگیرد (تغییر هم‌زمان تا Commit تکمیل منتظر می‌ماند یا پیش از خواندن شاهد دیده و تکمیل رد می‌شود) |
| `POST /api/vendor/customer-setups/{id}/cancel` | `{ rowVersion }` | `200`؛ هیچ رکورد مرتبطی حذف یا غیرفعال نمی‌شود |
| `GET /api/vendor/customers/{id}/summary` | | `200 CustomerSummaryResponse` |

`GET /api/vendor/customers` در هر ردیف `setupSummary` را نیز برمی‌گرداند: `status` (در نبود سابقه `null`)، `currentStep`، `verifiedSteps[]` (محاسبهٔ سرور)، `softwareStatus` و `updatedAtUtc`. این خلاصه شناسهٔ راه‌اندازی، شناسهٔ نصب/لایسنس، `rowVersion` یا PII ندارد. برای هر مشتری فقط راه‌اندازی باز انتخاب می‌شود؛ اگر باز نباشد، آخرین راه‌اندازی نهایی‌شده بر اساس زمان ایجاد انتخاب می‌شود. محاسبهٔ وضعیت نرم‌افزار حتی برای مشتری فاقد راه‌اندازی نیز از شواهد موجود انجام می‌شود. جزئیات برای صفحهٔ پروفایل/ویزارد از endpointهای فعلی دریافت می‌شوند.

فهرست مشتریان در UI همچنان server-paginated است؛ جست‌وجو، فیلترهای وضعیت و مرتب‌سازی فقط روی رکوردهای صفحهٔ فعلی اعمال می‌شوند و این محدودیت کنار کنترل‌ها اعلام شده است. خلاصهٔ راه‌اندازی روی همان پاسخ صفحه با queryهای set-based ساخته می‌شود؛ کلاینت برای هر مشتری درخواست مجزا نمی‌فرستد.

`SetupResponse`: `id`، `customerId`، `status`، `currentStep`، `contractSkipped`، `verifiedSteps[]` (محاسبهٔ سرور)، `contractId`، `licenseId`، `installationId`، `provisioningRequestId`، `softwareStatus`، `createdAtUtc`، `updatedAtUtc`، `completedAtUtc`، `rowVersion`.

`CustomerSummaryResponse`: `customerId`، `softwareStatus`، `profileCompleteness`، `missingProfileFields[]`، `contractCount`، `licenseCount`، `installationCount`، `provisioningRequestCount`، `nearestLicenseExpiryUtc`، `supportStatus` (`None`، `Active`، `Expired`)، `warnings[]` (کدها)، `activeSetupId`.

### وضعیت‌های مستقل
- **وضعیت راه‌اندازی نرم‌افزار** (`softwareStatus`)؛ به ترتیب تقدم (اولین شرط برقرار برنده است):
  1. `Failed` (دارای خطای راه‌اندازی): آخرین درخواست Provisioning مشتری در میان همهٔ نصب‌ها (بیشترین `UpdatedAtUtc`، سپس `CreatedAtUtc`) دارای `Status = Failed`، یا `AcknowledgementResult = Rejected`، یا `FailureCode` غیر NULL است.
  2. `Active` (فعال): دست‌کم یک درخواست Provisioning شاهد مرحلهٔ ۸ را دارد.
  3. `InProgress` (در حال راه‌اندازی): راه‌اندازی باز وجود دارد.
  4. `AwaitingActivation` (در انتظار فعال‌سازی): دست‌کم یک مجوز `Issued` وجود دارد.
  5. `Ready` (آماده راه‌اندازی): در غیر این صورت، حتی اگر مجوز پیش‌نویس یا نصب وجود داشته باشد.
- **وضعیت تکمیل پرونده** (`profileCompleteness`):
  - `Basic` (اطلاعات پایه ثبت شده): فقط فیلدهای Required پر شده‌اند.
  - `Incomplete` (اطلاعات تکمیلی ناقص): بخشی از فیلدهای Optional چک‌لیست پر شده است.
  - `Complete` (پرونده تکمیل شده): همهٔ فیلدهای چک‌لیست پر شده‌اند.
  - چک‌لیست بر اساس نوع مشتری تعیین می‌شود. حقوقی: شناسهٔ ملی، کد اقتصادی، نام رابط، موبایل یا تلفن، ایمیل، استان، شهر، نشانی و کد پستی. حقیقی: کد ملی و همان فیلدهای تماس و نشانی.

### هشدارهای خلاصه
- `support_expired` و `supportStatus`: `supportStatus` از `SupportUntilUtc` آخرین پاکت امضاشدهٔ هر مجوز دائمی خوانده می‌شود، پس از مقایسهٔ SHA-256 مقدار `PayloadJson` پاکت با `PayloadSha256` ذخیره‌شده (سازگاری با هش ذخیره‌شده، **نه** اصالت امضا؛ فقط اطلاعاتی، D-097). اگر دست‌کم یک مجوز دائمی پشتیبانی معتبر داشته باشد `Active` است؛ هشدار `support_expired` فقط وقتی است که همهٔ مقادیر موجود گذشته باشند. اگر Payload این فیلد را نداشته باشد، `supportStatus = None` است.
- `license_expiring_soon`: پایان مجوز term کمتر از ۳۰ روز دیگر است.
- `license_expired`
- `no_contract`
- `profile_incomplete`

## ۴. تاریخ (الحاقیهٔ تقویم شمسی)
- مقدار داخلی همیشه تاریخ میلادی ISO (`yyyy-MM-dd`) است.
- مقدار فقط‌تاریخ به صورت نیمه‌شب UTC (`yyyy-MM-ddT00:00:00.000Z`) ارسال و بر اساس روز UTC خوانده می‌شود (نه نیمه‌شب محلی).
- پیش‌فرض `ValidFrom` مجوز روز UTC جاری است، چون `VendorProvisioningLicenseResolver` مقدار `ValidFromUtc > now` را رد می‌کند؛ پیش‌فرض تاریخ شروع قرارداد روز محلی است.
- همهٔ فیلدهای تاریخ Vendor از یک کامپوننت `JalaliDateField` استفاده می‌کنند که هم انتخاب از تقویم و هم تایپ دستی (`۱۴۰۵/۰۹/۱۰` با ارقام فارسی یا لاتین) را می‌پذیرد.
- ترتیب تاریخ‌ها در کلاینت و سرور با همان قواعد بالا بررسی می‌شود.

## ۵. خارج از دامنه در این نسخه (Deferred یا NeedsApproval؛ صریح در UI)
- تمدید، تعلیق و ابطال مجوز با دلیل. ابطال آفلاین و amendment فعلی جداگانه‌اند و تغییر نکردند.
- تب «تاریخچه و Audit» به صورت فهرست رویداد. Audit همچنان ثبت می‌شود، ولی endpoint فهرست ندارد.
- فیلدهای بخش «NeedsApproval» مجوز.
- **محدودیت شناخته‌شده:** برای مجوزهای شرکت‌محور (payload v2)، تا وقتی Gate دوکلیدی v5 خاموش است، مرحلهٔ ۶ با `provisioning_company_reference_mapping_required` مسدود می‌ماند؛ پس چنین راه‌اندازی‌ای در پیکربندی فعلی به `Active` نمی‌رسد. تغییری داده نشد؛ تصمیم با مالک است.
- **`NeedsApproval` — نمایش دادهٔ شخصی:** `NationalId`، `NationalCode`، ایمیل و تلفن برای هر دارندهٔ `CustomersRead`، از جمله در فهرست، بدون Mask برگردانده می‌شوند. پیشنهادها: حذف دادهٔ شخصی از فهرست؛ Mask در جزئیات مگر برای `CustomersManage` یا مجوز اختصاصی؛ Audit نمایش کامل. پیاده نشده است.

## ۶. تغییرات پس از پیاده‌سازی (2026-12-01)
اصلاح‌ها و شفاف‌سازی‌هایی که Lead از کد و بازبینی‌ها تأیید کرد و در بدنهٔ بالا اعمال شد (همچنین D-127 بند «اصلاح و شفاف‌سازی پس از پیاده‌سازی»):
- **Schema:** علاوه بر ستون‌ها و جدول، قیدهای CHECK افزوده شد: `CK_VendorCustomers_CustomerType`، `CK_VendorContracts_ContractType`، `CK_VendorContracts_Amount`، `CK_VendorInstallations_DeploymentType`، `CK_VendorCustomerSetups_Status` و `CK_VendorCustomerSetups_CurrentStep` (۱..۸). Migration: `20261201064250_VendorCustomerSetupWizard`؛ فقط افزایشی.
- **`POST /installations`:** `DeploymentType` اجباری است؛ کلاینت قدیمی بدون آن `400 invalid_installation` می‌گیرد.
- **`PUT` مشتری/قرارداد/نصب:** جایگزینی کامل فیلدهای پروفایل/جزئیات است: فیلد ارسال‌نشده یا `null` پاک می‌شود، به‌جز `customerType` (مشتری) و `environment`/`deploymentType` (نصب) که `null` آن‌ها مقدار ذخیره‌شده را حفظ می‌کند. `CustomerNumber` و `InstallationCode` تغییرناپذیرند.
- **خطای اعتبارسنجی مشتری:** `{ error: "invalid_customer", field, reason }` با `reason` ∈ {`required`، `invalid`، `too_long`، `checksum`، `customer_type_mismatch`، `reserved_number_pattern`}. برای خطای طول `customerNumber`، `legalName` و `displayName` ممکن است `field` و `reason` در پاسخ نباشند.
- **شمارهٔ صریح:** شمارهٔ صریح به شکل `PREFIX-` (پیشوند بدون حساسیت به بزرگی/کوچکی حروف) با بیش از ۶ رقم رد می‌شود (ایجاد، و ویرایش مجوز پیش‌نویس مگر شماره بدون تغییر بماند): مشتری `400 { error: "invalid_customer", field: "customerNumber", reason: "reserved_number_pattern" }`، نصب `400 { error: "invalid_installation", field: "installationCode", reason: "reserved_number_pattern" }`، مجوز `400 { error: "invalid_license", field: "licenseNumber", reason: "reserved_number_pattern" }`.
- **پایان دنبالهٔ شماره:** ایجاد مشتری، نصب یا مجوز بدون شمارهٔ صریح، وقتی شماره‌گذاری خودکار به سقف ۹ رقم (999,999,999) برسد، `409 number_sequence_exhausted` برمی‌گرداند؛ چون شمارهٔ صریح حداکثر ۶ رقم است، کاربر نمی‌تواند با یک شمارهٔ دستی این سقف را پر کند.
- **کدهای تازهٔ API:** `400 setup_provisioning_installation_mismatch` و `400 invalid_setup_status`؛ شرط `/complete` همهٔ مراحل حیاتی است (بخش ۳).
- **ارجاع اصلاح‌شده:** D-106 «Excel Import» است؛ ارجاع درست Provisioning v1–v5 (`docs/LICENSING.md`) و D-113 است.

> **ردیف‌های قدیمی (Fail-closed، NeedsApproval):** درخواست راه‌اندازی بدون `licenseId` معتبر در Payload (مثلاً قالب‌های پیش از v4) دیگر شاهد مراحل ۶ تا ۸ حساب نمی‌شود و PUT که چنین لینکی را نگه دارد `400 setup_provisioning_license_mismatch` می‌گیرد. wizard جدید فقط درخواست‌های v4+ می‌سازد؛ اگر در Production ردیف قدیمی وجود دارد، تصمیم مهاجرت/استثنا با مالک است.

## گروه‌بندی بصری هشت مرحله در پنج گروه (2026-12-20)
- **ماهیت:** فقط یک لایهٔ نمایشی است (`Vendor/Vendor.Web/src/lib/customerSetupGroups.ts` و `CustomerSetupGroupNav.tsx`). ترتیب و شمارهٔ هشت مرحله، `currentStep`، `verifiedSteps`، ذخیره‌سازی، Provisioning و API تغییر نکرده‌اند.
- **گروه‌ها:** ۱) مشتری و قرارداد (مراحل ۱ و ۲)؛ ۲) مجوز و نصب (۳ و ۴)؛ ۳) بازبینی و صدور (۵)؛ ۴) راه‌اندازی و فعال‌سازی (۶ و ۷)؛ ۵) نصب مجوز و اتمام (۸).
- **وضعیت مشتق است:** هر مرحله `verified` (فقط از `verifiedSteps` سرور)، `skipped` (فقط مرحلهٔ اختیاری ۲ با `contractSkipped` و بدون شاهد) یا `pending` است. وضعیت گروه از همین‌ها محاسبه می‌شود: `done` (هیچ کاری نمانده)، `partial` یا `pending`؛ مرحلهٔ ردشده هرگز «تأییدشده» شمرده نمی‌شود و درصد پیشرفت همان قرارداد قبلی (فقط مراحل حیاتی) است. حالت «Rejected» در مدل وجود ندارد و ساخته نشد.
- **قفل سازگاری:** اجتماع شناسهٔ مراحل پنج گروه باید دقیقاً با `SETUP_STEPS` برابر، بدون تکرار و با همان ترتیب باشد؛ در غیر این صورت `deriveSetupGroups` خطا می‌دهد و تست شکست می‌خورد.
- **ناوبری:** کلیک روی گروه از همان مسیر محافظت‌شدهٔ مراحل (`navGuard`) و فقط به مرحله‌ای می‌رود که فهرست مراحل هم اجازه می‌دهد.
