# مدل داده لایسنس و تفکیک جداول واقعی از پیشنهادی

> جداول بخش «واقعی» از `Infrastructure/Persistence/Configurations/*` و Migrationهای `main` (commit `1d39dbf`) استخراج شده‌اند. جداول بخش «پیشنهادی» **وجود ندارند** (`NotImplemented`) و تا تأیید کارفرما Migration برایشان نوشته نمی‌شود (D-020..D-025).

## ۱) جداول واقعی مرتبط با Tenant و دسترسی (`Implemented`)

```mermaid
erDiagram
    Companies ||--o{ UserCompanyMemberships : "TenantId"
    Companies ||--o{ CompanyRoles : "TenantId"
    Companies ||--o{ FiscalPeriods : "TenantId"
    CompanyRoles ||--o{ UserCompanyMemberships : "(RoleId, TenantId)"
    CompanyRoles ||--o{ CompanyRolePermissions : "RoleId"
    PermissionDefinitions ||--o{ CompanyRolePermissions : "PermissionId"
    Users ||..o{ UserCompanyMemberships : "UserId (بدون FK)"
    Companies {
        Guid Id
        string Name
        string NationalId
        bool IsActive
    }
    UserCompanyMemberships {
        Guid UserId
        Guid TenantId
        Guid RoleId
        bool IsActive
    }
    CompanyRoles {
        Guid TenantId
        string Code
        string Name
        bool IsActive
    }
    PermissionDefinitions {
        string Code
    }
    FiscalPeriods {
        Guid TenantId
        date StartDate
        date EndDate
    }
```

نکات (مبتنی بر کد):
- خط‌چین `Users → UserCompanyMemberships`: ستون `UserId` **کلید خارجی ندارد** (فقط FK به `Companies` و ترکیبی `(RoleId, TenantId)`).
- `SecurityAuditEvent` جدول ممیزی امنیتی است و در نمودار برای سادگی نیامده است.
- هیچ Global Query Filter وجود ندارد؛ جداسازی با `CompanyAccessService` و فیلتر صریح است (D-013).
- نام دقیق ستون‌ها/جدول‌ها را قبل از استفاده از Migration/Configuration تأیید کنید؛ نمودار خلاصه است.

## ۲) جداول پیشنهادی (`Proposed`، `NotImplemented`)

### الف) دیتابیس سامانه فروشنده (جدا از دیتابیس نصب مشتری)

```mermaid
erDiagram
    CustomerAccount ||--o{ Installation : has
    CustomerAccount ||--o{ Contract : signs
    Contract ||--o{ License : grants
    Installation ||--o{ License : "target of"
    License ||--o{ LicenseModuleEntitlement : includes
    ModuleDefinition ||--o{ LicenseModuleEntitlement : "defines"
    License ||--o{ LicenseLimit : constrains
    License ||--o{ LicenseEvent : audited
    SigningKey ||--o{ License : "signs (kid)"
    Installation ||--o{ ActivationRequest : submits
    ActivationRequest ||--o| License : "answered by"
    CustomerAccount {
        Guid Id
        string LegalName
        string Status
    }
    Installation {
        Guid Id
        string PublicKeyFingerprint
        string Mode
        string Status
    }
    License {
        Guid Id
        string Type
        int Sequence
        date ValidFrom
        date ValidUntil
        date SupportUntil
        date UpdatesUntil
        string Status
    }
    ModuleDefinition {
        string Code
        string Name
    }
    LicenseLimit {
        string LimitCode
        int Value
    }
    SigningKey {
        string Kid
        string PublicKey
        date NotBefore
        date NotAfter
        string Status
    }
```

### ب) دیتابیس نصب مشتری (حداقلی؛ بدون داده تجاری فروشنده)

```mermaid
erDiagram
    InstallationIdentity ||--o{ InstalledLicense : stores
    InstalledLicense ||--o{ LicenseAuditEntry : logs
    InstallationIdentity {
        Guid InstallationId
        string PublicKeyFingerprint
    }
    InstalledLicense {
        Guid LicenseId
        int Sequence
        bytes SignedEnvelope
        date ImportedAt
        string State
    }
    TrustedSigningKey {
        string Kid
        string PublicKey
        date NotBefore
        date NotAfter
    }
```

کلید خصوصی نصب در دیتابیس عادی ذخیره نمی‌شود مگر محافظت‌شده؛ محل ذخیره `NeedsApproval` (D-027). `LicenseAuditEntry` می‌تواند از `SecurityAuditEvent` موجود استفاده کند (تصمیم در ADR آتی).

## ۳) ابهام‌ها و تصمیم‌های لازم

| موضوع | وضعیت |
|---|---|
| نگاشت `PermissionDefinition` به `ModuleCode` (ستون یا کاتالوگ ثابت) | `NeedsApproval` (D-025) |
| رابطه `Company` ابری با `CustomerAccount` (ستون ارجاعی یا جدول رابط در دیتابیس ابری) | **تعیین‌تکلیف‌شده با D-038 (2026-10-23):** ستون ارجاعی به `CustomerAccount` ساخته **نمی‌شود**؛ فقط شناسه مرز مات و تصادفی `Companies.CustomerBoundaryId` (هرگز برابر `CustomerAccount.Id`). نگاشت `CustomerAccount` ← (نصب، مرز) فقط در سامانه کنترلی فروشنده است: `NotImplemented` |
| محل ذخیره کلید خصوصی نصب | انتخاب provider طبق D-058/OD-08 پذیرفته شده؛ recovery و انتقال همچنان باز است |
| جایگزینی/اصلاح FK برای `UserCompanyMemberships.UserId` | تصمیم جداگانه؛ بدون اثر بر این طرح |
| لایسنس در سطح نصب یا شرکت (پیش‌فرض: نصب) | `NeedsApproval` |

## ۴) قواعد داده‌ای

- هیچ ستون یا FK از جداول نصب مشتری به جداول فروشنده نیست.
- تاریخچه لایسنس‌ها و رخدادها حذف نمی‌شود؛ تغییر وضعیت با رخداد ثبت می‌شود.
- انقضا یا ابطال هرگز ردیف داده حسابداری را حذف/تغییر نمی‌دهد (D-026).

## ۵) تکمیل فاز صفر — 2026-10-24 (`Proposed`، `NotImplemented`)

> این بخش ERD بخش ۲-الف را **جایگزین** می‌کند (در تعارض نام‌ها `LicenseRevision`/`AuditEvent` به‌جای فیلدهای `License`/`LicenseEvent` بخش ۲-الف ملاک است؛ بخش ۲-ب و جداول واقعی بخش ۱ بدون تغییرند). `License` فیلد `Type` (`Perpetual` | `Term`، D-022 بند ۱) را دارد؛ `LicenseRevision` بازه‌ها و `Sequence` را. هیچ جدول، ستون یا Migration ساخته نشده است. نام‌ها پیشنهادی‌اند و پیش از Migration با مالک محصول نهایی می‌شوند (D-041 بند ۵). نام `Activation` خالی عمداً به کار نرفته تا با سازوکار قدیمی `ActivationKeys` (D-028، کد مرده) اشتباه نشود؛ نام پیشنهادی `ActivationRequest`.

### الف) ERD تکمیلی دیتابیس فروشنده

```mermaid
erDiagram
    CustomerAccount ||--o{ CustomerContact : has
    CustomerAccount ||--o{ Contract : signs
    CustomerAccount ||--o{ Installation : owns
    CustomerAccount ||--o{ CustomerBoundary : "maps (D-038)"
    Installation ||--o{ CustomerBoundary : "hosts"
    Product ||--o{ Subsystem : offers
    Contract ||--o{ SupportContract : "may include"
    Contract ||--o{ License : grants
    Installation ||--o{ License : "target of"
    License ||--o{ LicenseRevision : "versions"
    LicenseRevision ||--o{ LicenseEntitlement : includes
    Subsystem ||--o{ LicenseEntitlement : "defines"
    LicenseRevision ||--o{ LicenseLimit : constrains
    SigningKey ||--o{ LicenseRevision : "signs (kid)"
    Installation ||--o{ ActivationRequest : submits
    ActivationRequest ||--o| LicenseRevision : "answered by"
    Installation ||--o| Installation : "superseded by"
    CentralAdminUser ||--o{ AuditEvent : "acts"
    CentralAdminUser }o--o{ AdminRole : "has"
    LicenseRevision ||--o{ AuditEvent : "subject of"
    CustomerBoundary {
        Guid BoundaryId "opaque, random, never CustomerAccount.Id"
        Guid CustomerAccountId
        Guid InstallationId
    }
    LicenseRevision {
        Guid LicenseId
        int Sequence
        string Kid
        string PayloadSha256
        date ValidFrom
        date ValidUntil
        date SupportUntil
        date UpdatesUntil
        int GraceDays
        string Status
    }
    Installation {
        Guid Id
        string PublicKeyFingerprint
        string Mode "Dedicated | CloudManaged"
        string Status "Pending | Active | Retired | Revoked"
        Guid SupersededById
    }
    SigningKey {
        string Kid
        string Status "Planned | Active | VerifyOnly | Revoked | Expired"
        date NotBefore
        date NotAfter
    }
    AuditEvent {
        Guid Id
        string PrevHash
        string Hash
        string Action
    }
```

### ب) فهرست موجودیت‌ها، ضرورت و مالکیت

| موجودیت | ضروری؟ | مالک داده | روابط و توضیح |
|---|---|---|---|
| `CustomerAccount` | بله | فروشنده | مشتری تجاری فرانو (خریدار). با شرکت حسابداری مشتری یکی **نیست** (D-020). |
| `CustomerContact` | بله (برای قرارداد و اطلاع‌رسانی) | فروشنده | n:1 به `CustomerAccount`. اطلاعات تماس کمینه؛ حساب ورود نیست و هرگز به نصب مشتری نمی‌رود. |
| `Product` | بله | فروشنده | محصول قابل فروش (مثلاً نرم‌افزار حسابداری فرانو). 1:n به `Subsystem`. |
| `Subsystem` (در ERD قدیم: `ModuleDefinition`) | بله | فروشنده | کد پایدار؛ فهرست نهایی `NeedsApproval` (OD-02، OD-15). |
| `Contract` | بله | فروشنده | n:1 به `CustomerAccount`؛ 1:n به `License`. |
| `SupportContract` | بله (حق پشتیبانی/به‌روزرسانی مستقل از حق استفاده است، D-022) | فروشنده | تاریخ شروع/پایان، دامنه، وضعیت. مقادیر `supportUntil`/`updatesUntil` هنگام صدور از آن به Payload کپی می‌شوند. |
| `License` | بله | فروشنده | هویت پایدار لایسنس (`licenseId`)؛ n:1 به `Contract` و به `Installation` هدف. |
| `LicenseRevision` | بله | فروشنده | هر صدور، تغییر، تمدید یا تعلیق یک نسخهٔ **تغییرناپذیر** با `sequence` یکنواخت، `kid`، هش بایت‌های Payload و بازه‌های اعتبار. نسخه‌ها ویرایش یا حذف نمی‌شوند (D-022 بند ۴). |
| `LicenseEntitlement` (قدیم: `LicenseModuleEntitlement`) | بله | فروشنده | زیرسیستم‌های فعال‌شده در هر نسخه. |
| `LicenseLimit` | بله | فروشنده | سقف‌ها (حداقل `maxCompanies`؛ `maxUsers` `Deferred`). |
| `Installation` | بله | فروشنده (ثبت) + نصب (هویت محلی) | مالک مستقیم (`CustomerAccount`) فقط برای نصب `Dedicated` و تهی‌پذیر است؛ در نصب `CloudManaged` چندمشتری تنها مرجع، `CustomerBoundary` است و دو منبع نباید ناسازگار باشند؛ اثرانگشت کلید عمومی؛ وضعیت؛ پیوند «جایگزین‌شده با» برای اتصال مجدد (OD-06). |
| `ActivationRequest` | بله | فروشنده | درخواست دریافت‌شده (آفلاین یا آنلاین) با `requestId` یک‌بارمصرف و نتیجه؛ n:1 به `Installation`، 0..1 به نسخهٔ لایسنس پاسخ. |
| `CustomerBoundary` | بله (برای ابر مشترک و نگاشت D-038) | فروشنده | نگاشت `BoundaryId` مات ← (`CustomerAccount`، `Installation`) با یکتایی (`CustomerAccountId`، `InstallationId`) طبق D-038 و **تنها مرجع** مالکیت در ابر مشترک؛ تولیدکنندهٔ `BoundaryId` (فروشنده یا اپراتور نصب) `NeedsApproval` است. در دیتابیس نصب فقط `Companies.CustomerBoundaryId` است؛ هیچ FK یا ستون ارجاعی به `CustomerAccount` در نصب ساخته نمی‌شود. |
| `SigningKey` | بله | کلید عمومی: فروشنده + نصب؛ کلید خصوصی: فقط محیط امن فروشنده | چرخهٔ عمر: برنامه‌ریزی‌شده، فعال، فقط-تأیید (کلید بازنشسته که لایسنس‌های قبلی را هنوز تأیید می‌کند)، ابطال‌شده، منقضی. |
| `CentralAdminUser` و `AdminRole` | بله | فروشنده | هویت جدا، MFA، نقش‌ها (D-043). هرگز ردیف `Users` نصب نیست (D-029). |
| `AuditEvent` | بله | فروشنده | Append-only با زنجیرهٔ هش (D-043). |

### پ) جداول سمت نصب مشتری (تکمیل بخش ۲-ب)

| موجودیت | محتوا | یادداشت |
|---|---|---|
| `InstallationIdentity` | `InstallationId`، اثرانگشت کلید عمومی | کلید خصوصی در ستون عادی ذخیره نمی‌شود؛ محل: OD-08. |
| `InstalledLicense` | پاکت امضاشده، `Sequence`، تاریخ ورود، وضعیت | فقط آخرین نسخهٔ معتبر + تاریخچه برای ممیزی. |
| `TrustedSigningKey` | `Kid`، کلید عمومی، بازهٔ اعتبار، امضای ریشه | فقط کش «بستهٔ اعتماد»: ردیفی که با کلید ریشهٔ داخل برنامه امضا نشده باشد نادیده گرفته می‌شود (T29)؛ چرخش: OD-07. |
| `LicenseAuditEntry` | رخدادهای ورود/رد/تغییر وضعیت | ممیزی محلی؛ انتخاب بین جدول جدا و `SecurityAuditEvent` در ADR آتی. |
| `LicenseTimeHighWater` | بیشینهٔ زمان مشاهده‌شده | برای «ساعت مؤثر» (OD-05). |
| `CustomerOfflineRevocationState` | آخرین sequence، payload digest، revoked IDs، previous/current TPM anchor digest، generation و envelope امضاشده؛ pending envelope برای recovery | فقط دیتابیس همان نصب مشتری؛ singleton با RowVersion؛ migration مستقل `20261031120000_AddCustomerOfflineRevocationState`. TPM NV Extend hash-chain خارج از backup دیتابیس است (D-057). |
 
### ت) قواعد مالکیت داده

- **داده حسابداری، کاربران و شرکت‌های مشتری:** فقط در دیتابیس نصب؛ هرگز در فروشنده.
- **داده تجاری (مشتری، قرارداد، قیمت، تماس):** فقط در فروشنده؛ هرگز در نصب. در پاکت فقط `customerRef` مات و کمینه است.
- **کلید خصوصی صدور:** فقط محیط امن فروشنده (OD-07). **کلید خصوصی نصب:** فقط همان نصب (OD-08). کلید عمومی هر دو طرف در هر دو سو مجاز است.
- **ارتباط `Company` با `CustomerAccount`:** فقط از مسیر `CustomerBoundary` در فروشنده و `Companies.CustomerBoundaryId` مات در نصب؛ مستقیم هرگز (D-038). یک `CustomerAccount` می‌تواند چند `Installation` و در هر نصب چند `Company` داشته باشد (D-020).
- هیچ ستون یا FK از جداول نصب مشتری به جداول فروشنده نیست (بخش ۴ همین سند).

## ۶) طرح تکمیلی Issue #384 — persistence فعال‌سازی restart-safe (Approved behavior; schema in PR #387)
مالک محصول رفتار restart-safe، الزام reactivation پس از تغییر OS-installation identity و ایجاد جداول مشتری را تأیید کرده است. طرح schema در PR #387 در حال بررسی CI است؛ تا merge و migration test، روی main اعمال‌شده محسوب نمی‌شود.

### موجودیت‌های مشتری
- InstallationIdentity: تاریخچهٔ نسخه‌دار کلیدهای هویت نصب شامل InstallationId، OS-installation marker digest، public-key fingerprint و SPKI، KeyId/KeyVersion، ProviderName، AssuranceLevel (`HardwareTpm` یا `SoftwareProtected`)، زمان/فاعل تأیید ریسک نرم‌افزاری (در صورت انتخاب)، State، LastVerifiedAtUtc و RowVersion. برای هر InstallationId فقط یک ردیف Current با filtered unique index مجاز است؛ نسخه‌های Retired حفظ می‌شوند. هیچ private key یا secret در جدول ذخیره نمی‌شود. انتخاب SoftwareProtected فقط پس از تأیید صریح و ثبت زمان/عامل مجاز است.
- InstalledLicense: تاریخچهٔ پاکت‌های معتبر شامل InstallationIdentityId، LicenseId، Sequence، InstallationId، Kid، Algorithm، PayloadJson دقیق امضاشده، SignatureBase64، EnvelopeJson اصلی، PayloadDigest، زمان import، State (Current/Superseded) و RowVersion. قید FK با DeleteBehavior.Restrict به InstallationIdentity؛ unique index روی (InstallationId, Sequence) و (LicenseId, Sequence)، و filtered unique index برای یک Current به ازای هر InstallationId. پاکت نامعتبر در این جدول ذخیره نمی‌شود و فقط رخداد رد در audit ثبت می‌شود.
- جایگزینی license در تراکنش: ابتدا signature، trusted key، payload، installation binding، sequence، time و revocation اعتبارسنجی می‌شود؛ سپس رکورد قبلی Current به Superseded و رکورد جدید به Current تبدیل و audit ثبت می‌شود. unique filtered index و RowVersion رقابت همزمان را مهار می‌کنند؛ تاریخچه حذف نمی‌شود.
- restart فقط state را load و دوباره verify می‌کند؛ فایل ورودی دوباره درخواست نمی‌شود مگر نصب identity mismatch/خرابی state/recovery کنترل‌شده.
- CustomerOfflineRevocationState از D-057 مستقل باقی می‌ماند؛ InstalledLicense جایگزین revocation state store نیست.

### هویت OS و کلید نصب
- MachineGuid به‌تنهایی نه راز است و نه اثبات سخت‌افزاری؛ فقط marker کمکی است.
- طراحی باید marker نصب ویندوز را با کلید نصب non-exportable و امضای challenge/اثبات possession bind کند. Private key در DB، backup عادی، log یا package قرار نمی‌گیرد.
- نصب مجدد OS با marker جدید، حتی اگر سخت‌افزار ثابت باشد، activation جدید می‌خواهد. patch/update عادی که marker نصب را حفظ کند، activation را حفظ می‌کند.
- Migration افزایشی مشتری `20261031130000_AddCustomerLicensePersistence` در PR #387 افزوده شده است؛ هیچ جدول Vendor تغییر نمی‌کند. recovery و re-enrollment پس از فقدان کلید همچنان تابع OD-06/OD-08 است.


## ۹) تکمیل مدل بر اساس D-059 — Company-scoped entitlements

- Installation یک Base License/LicenseId دارد؛ Revision یا Amendment تغییرات افزونه را به همان LicenseId و Installation متصل می‌کند و sequence را strictly increasing نگه می‌دارد.
- maxCompanies در scope نصب باقی می‌ماند. UserSeat، Module و Feature در scope هر Company نگهداری/ارزیابی می‌شوند.
- Feature entitlement نوع‌دار است (enabled، max_count یا enum) و کاتالوگ آن توسعه‌پذیر است. کدهای نمونه: analytic account levels/count، cost centers، budgeting، warehouses و POS.
- Seat count بر اساس عضویت فعال هر Company محاسبه می‌شود؛ یک User در دو Company دو Seat مصرف می‌کند.
- کاهش حد، هیچ داده یا عضویت موجودی را حذف نمی‌کند. وضعیت over-limit قابل گزارش است؛ ایجاد/افزایش جدید تا رفع overage رد می‌شود.
- Offline از آخرین envelope/amendment معتبر و پذیرفته‌شده استفاده می‌کند؛ sync آنلاین یا فایل امضاشده است و telemetry دارای LastSyncedAt/freshness است.
- این بخش مدل منطقی مصوب است؛ schema/EF entities/migration فقط در Issues #390–#394 با بررسی جداگانه و Customer/Vendor DB boundary مناسب ایجاد می‌شوند. D-059 به‌تنهایی مجوز migration نیست.


## ۹) مدل پیشنهادی برای سه حوزه و Activation Wizard (D-060) — NotImplemented

این بخش مدل مفهومی است، نه مجوز ساخت Migration. نام جدول/Entity نهایی باید در Issueهای کدنویسی و با بررسی مدل موجود تثبیت شود.

### 9.1 Vendor CRM & Commercial
- CustomerAccount — طرف تجاری/خریدار.
- CustomerContact — مخاطب مجاز تجاری/فنی (بدون credential مشتری).
- CommercialContract — قرارداد، دوره، شرایط و پشتیبانی.
- SalesOrder و SalesOrderLine — خرید پایه یا add-on برای Installation/Company.
- PaymentRecord / PaymentAllocation — پرداخت و تطبیق؛ مرجع مالی تجاری، نه دفتر حسابداری مشتری.
- SupportEntitlement / SupportCase — سطح/تاریخ پشتیبانی و سابقه درخواست.

### 9.2 Licensing & Entitlement Engine
- InstallationLicense — یک LicenseId پایه برای Installation.
- LicenseRevision / LicenseAmendment — sequence و payload امضاشدهٔ revisionهای همان LicenseId.
- CompanyEntitlement — نگاشت opaque Company reference به سقف‌ها/ماژول‌ها/Featureها/Seat.
- FeatureDefinition — کاتالوگ پایدار و type-safe Featureها.
- LicenseRevocation / SigningKeyReference / EntitlementAudit — وضعیت ابطال، شناسه provider کلید و ممیزی؛ private key در DB ذخیره نمی‌شود.

### 9.3 Customer Deployment & Sync
- InstallationIdentity / InstalledLicense — موجودیت‌های Customer موجود/در حال تکمیل در #384؛ وضعیت دقیق کد باید در PRها بررسی شود.
- ActivationCodeGrant — کد فعال‌سازی یک‌بارمصرف، hash امن، CustomerAccount/Installation binding، زمان انقضا/مصرف و وضعیت؛ مقدار خام پس از صدور مجدد قابل بازیابی نیست.
- ActivationRequest — nonce، request ID، Installation binding، public-key fingerprint، schema version، expiry و وضعیت پردازش؛ private key یا activation code ندارد.
- ActivationReceipt / SyncAcknowledgement — ACK امضاشده و idempotency key/hash/sequence.
- CompanySetupRecord — پیوند opaque entitlement reference به Company محلی و وضعیت setup؛ نباید credential در آن ذخیره شود.
- SyncCheckpoint — LastSyncedAt، sequence/cursor و freshness metadata؛ payload telemetry باید حداقلی و قابل ممیزی باشد.

### 9.4 مرز هویت و رمز
User/Identity در Customer Host محلی است. برای هر Company می‌توان مدیر اولیه جدا و membership مستقل ایجاد کرد؛ یک User می‌تواند در چند Company عضویت داشته باشد. Password فقط به شکل ASP.NET Core Identity hash در store موجود Customer ذخیره می‌شود. هیچ Password، password hash، refresh token یا credential در Vendor Commercial tables یا request/license/ACK files قرار نمی‌گیرد.

**وضعیت:** همه موارد بالا به‌جز موجودیت‌های صریحاً ذکرشده در کد فعلی، صرفاً مدل پیشنهادی و NotImplemented هستند؛ قبل از هر DDL باید schema فعلی، روابط، unique constraints، tenant isolation و migration rollout جداگانه بررسی و تأیید شوند.

## ۱۰) قرارداد Payload v2 — Issue #390

- Envelope بیرونی همچنان formatVersion=1 و پروفایل ECDSA P-256/SHA-256 با امضای دقیق 64-byte IEEE P1363 است؛ نسخهٔ payload مستقل است.
- Payload v1 بدون تغییر canonical bytes و با allowlist نصب‌محور قدیمی باقی می‌ماند. کد v1 هرگز `TRADE_IMPORT` را نمی‌پذیرد.
- Payload v2 در `limits.maxCompanies` فقط سقف Installation را نگه می‌دارد؛ `limits.subsystems` باید خالی باشد و هر Company یک `companyEntitlements[]` مستقل دارد.
- هر Company شامل `companyReference` مات، `modules[]`، `maxUsers` مثبت و `features[]` است. شناسه شرکت نباید نام حقوقی، شناسه مالیاتی یا داده حسابداری باشد.
- در v2 کد ماژول `TRADE_IMPORT` در scope همان Company مجاز است؛ finance/sales/inventory/treasury نیز فقط در scope شرکت‌اند.
- Featureهای اولیه و نوع ثابت هر کد:
  - `finance.analytic_account_levels` → `max_count`
  - `finance.cost_centers` → `max_count`
  - `finance.budgeting` → `enabled`
  - `inventory.warehouses` → `max_count`
  - `sales.pos` → `enabled`
- نوع `enum` در wire contract تعریف شده و مقدار آن یک code محدودشده است؛ هیچ کلید enum در catalog اولیه فعال نشده، چون فهرست مقادیر محصولی آن هنوز تعریف نشده است. افزودن key/type/allowed values باید تغییر افزایشی catalog و تست golden باشد.
- `supportUntilUtc` و `updatesUntilUtc` مستقل از `expiresAtUtc` هستند؛ پایان پشتیبانی/به‌روزرسانی لایسنس perpetual را منقضی نمی‌کند.
- `companyEntitlements: []` یعنی هیچ Company مجوز ندارد؛ حذف property در v2 نامعتبر است. حذف/عدم وجود module یا feature یعنی عدم اعطای همان حق. `maxUsers` الزامی و مثبت است؛ null/unlimited semantics ندارد. `maxCompanies=null` یعنی سقف Installation در این payload مشخص نشده است.
- v2 strict unknown-property rejection و canonical serialization دارد. ترتیب company reference، module code و feature code با Ordinal sort می‌شود. v1 parser و canonical output برای سازگاری تاریخی حفظ می‌شوند.
- `LicenseRevisionRules` فقط پس از اعتبارسنجی امضای هر دو Envelope استفاده می‌شود؛ LicenseId، InstallationId و ProductCode ثابت و Sequence باید strictly increasing باشد. این helper state را persist نمی‌کند و جایگزین anti-replay تراکنشی Customer در #391 نیست.
- این PR فقط `Licensing.Contracts` و تست/مستندات را تغییر می‌دهد؛ هیچ Vendor dependency، Customer `Server/**` یا migration دیتابیس مشتری اضافه نمی‌کند.

## ۱۱) مدل مفهومی S1 — پشتیبانی، CRM سبک، فعال‌سازی مجدد، Update و نشست هم‌زمان (2026-11-16؛ `Proposed`، `NotImplemented`)

> مأموریت S1-0 (Issue #696) تصمیم‌های D-097..D-102 را ثبت کرد. این بخش فقط مدل مفهومی و مالکیت داده است، نه مجوز Migration. هیچ Entity، جدول یا Migration در این مأموریت ساخته نشده است؛ هر مورد قبل از پیاده‌سازی به Issue، schema review و تأیید مالک نیاز دارد. مرز «Vendor DB در برابر Customer DB» بدون تغییر است (بخش ۴ و ت همین سند).

### الف) فقط Vendor DB (داده تجاری؛ هرگز به نصب مشتری نمی‌رود)
| موجودیت پیشنهادی | هدف (تصمیم مرجع) | یادداشت مالکیت/ضرورت |
|---|---|---|
| `SupportEntitlement` / `SupportPeriod` | دورهٔ پشتیبانی/Update مستقل به‌ازای هر Customer و Installation (D-097 بند ۲) | منبع تجاری صدور amendment تمدید (#393)؛ مقدار فنی فقط با امضای amendment به Payload می‌رسد. |
| `SupportServiceRecord` / `ContactLog` | سوابق خدمات انجام‌شده، تماس‌ها و تمدیدها (D-097 بند ۶، D-102 بند ۵) | append-only؛ فقط رکورد تجاری Vendor؛ بدون credential مشتری. |
| `Announcement` / `AnnouncementTarget` | اطلاعیهٔ فنی/تجاری/امنیتی با هدف‌گیری Customer/Installation/محصول (D-102 بند ۱ و ۴) | دسته‌بندی الزامی؛ ارسال هرگز entitlement را تغییر نمی‌دهد؛ opt-out در OD-25 باز است. |
| `ReactivationRequest` / `HardwareProfileSnapshot` | درخواست فعال‌سازی مجدد و تاریخچهٔ نسخه‌دار مشخصات سخت‌افزار (D-099 بند ۲ و ۸) | فقط مشخصات نسخه‌دار حداقلی (OD-20)؛ هیچ کلید خصوصی و هیچ دادهٔ حسابداری؛ تصمیم تأیید/رد + علت + تأییدکننده audit می‌شود (D-099 بند ۸ و ۱۱). |
| `SalesOrder` / `SalesOrderLine` (تکمیل بخش 9.1) | سفارش خرید پایه/add-on و تمدید؛ ورودی commercial برای amendment (#393) | Payment و صدور طبق D-108 مستقل‌اند؛ مدل typed و Payment Evidence دستی در VendorPayment، بدون Ledger/Allocation. |
| فیلد قراردادی `maxConcurrentSessions` (سطح Installation) | سقف نشست هم‌زمان (D-100) | فقط پس از تأیید OD-26 به Payload نسخه‌دار اضافه می‌شود؛ تبدیل از maxUsers ممنوع. |

### ب) فقط Customer DB (هویت و وضعیت نصب؛ هرگز داده تجاری ندارد)
| مورد | وضعیت |
|---|---|
| `InstallationIdentity`، `InstalledLicense`، `CompanySetupRecords`، `CustomerOfflineRevocationState` | موجود/در حال تکمیل از #384/#684؛ بخش ۶ همین سند. |
| ثبت درخواست/پاسخ reactivation | موجودیت دائمی جدید لازم ندارد: درخواست transient است و فقط رخدادهای audit آن (ارسال، پاسخ، تأیید/رد Vendor) در audit محلی ثبت می‌شود؛ binding جدید همان مسیر import لایسنس است. |
| شمارش کاربران یکتای هم‌زمان (D-100) | در صورت تصویب OD-26، `UserSessions` موجود (D-069/Issue #504) می‌تواند منبع تشخیص نشست‌های معتبر باشد؛ واحد شمارش `UserId` یکتا است، نه تعداد Session. شمارش Session فقط پس از تأیید OD-26 مجاز است؛ جدول موازی ساخته نمی‌شود. رفتار چندنمونه‌ای/Offline نیز در OD-26 باز است. |
| دریافت بستهٔ Update امضاشده (D-101) | بسته transient است؛ نتیجهٔ اعتبارسنجی و تأیید مدیر در audit محلی ثبت می‌شود؛ هیچ جدول vendor-related در Customer ساخته نمی‌شود. |

### ج) قواعد مالکیت S1 (افزوده به بخش ت)
- مشخصات سخت‌افزاری و تاریخچهٔ فعال‌سازی مجدد فقط در Vendor DB؛ در نصب فقط در audit محلی.
- کلید خصوصی Installation هرگز در هیچ DB، فایل Vendor یا بستهٔ انتقال ذخیره/ارسال نمی‌شود (D-058/D-099)؛ درخواست reactivation فقط SPKI و proof-of-possession دارد.
- اطلاعیه‌ها و سوابق CRM فقط Vendor DB هستند و هرگز به فایل لایسنس/provisioning/ACK یا telemetry نصب وارد نمی‌شوند.


## ۱۲) تکمیل مدل تجاری پرداخت و پیگیری سررسید (D-108/D-109؛ Schema/API در PR #722، pending CI/merge)

این بخش قرارداد مدل Vendor DB است. Entityها و Migration افزایشی آن در PR #722 ایجاد شده‌اند؛ تا Merge و CI نهایی، این Schema را در main موجود فرض نکنید و اعمال Migration روی دیتابیس عملیاتی نیازمند rollout مستقل است.

- VendorSalesOrder: مبلغ کل سفارش (TotalAmount از نوع decimal)، ارز سفارش و تاریخ سررسید اختیاری (PaymentDueAtUtc) را نگه می‌دارد. مبلغ کل Snapshot تجاری سفارش است، نه دفتر حسابداری یا محاسبه تسویه.
- VendorPayment: چند رکورد پرداخت دستی برای هر Order؛ فیلدهای typed شامل مبلغ، ارز (برابر ارز سفارش)، روش، مرجع بیرونی، زمان ادعایی پرداخت، زمان/کاربر ثبت، وضعیت بررسی، تأییدکننده/زمان تأیید یا رد، توضیح محدود و metadata محدود مدرک. Payment Evidence به‌صورت JSON آزاد روی Line ذخیره نمی‌شود.
- وضعیت هر Payment: Recorded | Verified | Rejected. فقط Verified در جمع پرداخت‌شده لحاظ می‌شود.
- وضعیت Order در زمان خواندن مشتق می‌شود: Unpaid | PartiallyPaid | Paid؛ اگر باقی‌مانده مثبت و PaymentDueAtUtc < now باشد برچسب Overdue نیز نمایش داده می‌شود. اگر سررسید NULL باشد، سفارش Unpaid/Partial گزارش می‌شود ولی Overdue نیست.
- هیچ PaymentAllocation در نسخه اول وجود ندارد؛ پرداخت به کل Order تعلق دارد، نه Line. هیچ Ledger، حساب دریافتنی، درگاه پرداخت، Bank reconciliation یا جدول تسویه ایجاد نمی‌شود.
- چرخه Payment verification با approval مستقل و ResourceType= salesOrderPayment / Permission= vendor.payments.verify؛ طبق D-109 self-approval برای اپراتور مجاز Vendor v1 مجاز است. چرخه صدور با salesOrderLine / vendor.licenses.issue مستقل است. صدور License/Amendment به وجود Payment یا Verified بودن آن وابسته نیست.
- گزارش Unpaid/Partial/Overdue از query صفحه‌بندی‌شده و تجمیع decimal در زمان خواندن تولید می‌شود؛ scheduler، job، broker یا جدول alert مشتق‌شده لازم نیست. Audit هر تغییر پرداخت، سررسید و وضعیت صدور جداست.

## ۱۱) پیام‌های عملیاتی امضاشده (افزوده ۲۰۲۶-۱۲-۰۳ — D-131)

این پیام‌ها در `Licensing.Contracts` تعریف شده‌اند و خود قرارداد جدول یا Migration ندارد. به‌روزرسانی ۲۰۲۶-۱۲-۰۴ (D-134): Customer فرمان پذیرفته‌شده را در `VendorOperationalCommandInbox` (Migration `20261204070514_AddVendorOperationalCommandInbox`) با وضعیت `Validated` ثبت می‌کند.

| پیام | جهت | امضاکننده | فیلدهای کلیدی |
|---|---|---|---|
| `VendorOperationalCommand` | Vendor → Customer | کلید فرمان Vendor | `schemaVersion`، `commandId`، `sequence`، `customerReference`، `installationId`، `action` (`lock`/`unlock`)، `reasonCode`، `reasonNote`، `referenceDocument`، `issuedAtUtc`، `expiresAtUtc`، `nonce`، `companyReference` (اختیاری)، `licenseId`+`licenseSequence` (اختیاری) |
| `VendorCommandAcknowledgement` | Customer → Vendor | کلید ACK مشتری | `commandId`، `commandSequence`، `commandNonce`، `commandPayloadSha256`، `customerReference`، `installationId`، `result` (`Applied`/`AlreadyApplied`/`Rejected`)، `processedAtUtc`، `errorCode` |
| `CustomerUsageReport` | Customer → Vendor | کلید گزارش مشتری | `reportId`، `sequence`، `customerReference`، `installationId`، `generatedAtUtc`، `productVersion`، `deploymentMode`، `connectionMode`، `licenseStatus`، `installationState`، `licenseId`+`licenseSequence`، `maxConcurrentSessions` (اختیاری)، `companies[]` (`companyReference`، `activeUsers`، `maxUsers`، `activeSessions`، `maxConcurrentSessions`، `modules[]`)، `environment` (اثرانگشت سخت‌افزار به‌صورت SHA-256 و مشخصات فنی)، `previousReportAtUtc` |

- پاکت مشترک: `formatVersion`، `keyId`، `algorithm` (فقط `ECDSA-P256-SHA256`)، JSON canonical و `signatureBase64` (IEEE P1363، ۶۴ بایت).
- `TenantId`/`CompanyId` واقعی در پیام حمل نمی‌شود؛ فقط `customerReference` و `companyReference` امضاشده معتبرند (D-013/D-087/D-103).
- وضعیت‌های تحویل مستقل‌اند و در `VendorMessageDeliveryState` تعریف شده‌اند.
- **محدودیت:** صدور فرمان در Vendor، اعمال فرمان، ACK و Usage Report `NotImplemented` است؛ Customer فقط فرمان را ثبت می‌کند (پیش‌فرض خاموش).

## ۱۳) طرح پیشنهادی License Subject و moduleTerms (D-137؛ Proposed، NotImplemented)

متن کامل و قرارداد هدف اصلاح‌شده در [LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md](LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md) §۳ تا §۷ آمده است. خلاصهٔ درست:

| لایه | تغییر پیشنهادی | بازاستفاده از موجود |
|---|---|---|
| Payload | FormatVersion=3 افزایشی: subjects[] شامل modules/features/moduleTerms خریداری‌شده؛ companyEntitlements[] فقط تخصیص Company شامل subjectReference و زیرمجموعهٔ modules/features | فیلدهای v2 حفظ؛ خرید از تخصیص جدا می‌شود |
| Vendor | جدول افزایشی VendorLicenseSubjects برای هویت Subject | VendorLicense.CompanyEntitlementsDraftJson برای Draft هر دو آرایه؛ VendorInstallation.DeploymentType؛ VendorLicenseAmendmentRequest |
| Customer | Migration هنوز تعیین نشده؛ ابتدا resolver و CompanySetupRecords بررسی می‌شوند | نگاشت CompanyReference فعلی و Envelope امضاشده |

Subject می‌تواند بدون Company entitlement خریداری‌شده داشته باشد. Company فقط می‌تواند ماژول‌ها و Featureهای متعلق به Subject خودش را دریافت کند. هیچ Company صوری ساخته نمی‌شود؛ تخصیص بعدی با Amendment امضاشده انجام می‌شود. هیچ جدول، Entity یا Migration در PR مستنداتی ایجاد نشده است.

### اصلاحیهٔ D-137 — منبع entitlement در Subject و تخصیص به Company (2026-12-07)

در طراحی Payload v3 اصلاح‌شده، مالکیت تجاری entitlement در سطح LicenseSubject ثبت می‌شود و Company فقط تخصیص دریافت می‌کند:

| سطح | فیلدهای مرجع | معنا |
|---|---|---|
| subjects[] | subjectReference, subjectKind, modules[], features[], moduleTerms[] | حقوق خریداری‌شدهٔ Subject، حتی اگر هنوز Company نداشته باشد |
| companyEntitlements[] | companyReference, subjectReference, modules[], features[], maxUsers | تخصیص صریح زیرمجموعه‌ای از حقوق Subject به یک Company واقعی |
| Installation | limits.maxCompanies, deploymentModel, expiresAtUtc در Cloud | ظرفیت نصب و نوع/پایان قرارداد کلی؛ مستقل از مالکیت Subject |

قواعد: هر Company دقیقاً یک Subject؛ ماژول و Feature تخصیص‌یافته باید در entitlement همان Subject وجود داشته باشد؛ خرید بدون Company معتبر است ولی تا تخصیص به Company مجوز عملیات Company-scoped نمی‌دهد. Dedicated فقط perpetual است و پشتیبانی/Update هر ماژول مستقل و غیرقفل‌کننده است. Cloud فقط term است و accessUntilUtc مستقل هر ماژول را اعمال می‌کند؛ پایان یک ماژول بر بقیه اثر ندارد. این قرارداد هنوز برای پیاده‌سازی نیازمند PR مستقل است و هیچ کد یا Schema در این اصلاحیه تغییر نکرده است.

### اصلاحیهٔ دوم بند ۱۳ (2026-12-07؛ Proposed، Append-only)
`AccountingScope` (B10) هیچ جدول یا ستونی در این سند ندارد؛ Schema Core فقط پس از ADR جدا، ممیزی S3-0 و طرح گذار مصوب. تخصیص مستقیم Scope در Payload شکاف `GAP-S1` است. سقف مقداری خرید (`maxUsers`/`MaxCount`) تصمیم باز OD-35 است. Migration Customer تا طراحی resolver قطعی نیست. تناظر یک‌به‌یک `subjects[].modules` و `moduleTerms` الزامی است (سند طراحی §۵).
