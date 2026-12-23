# گردش‌کارهای لایسنس (طرح هدف)

> این سند هم گردش‌کارهای هدف و هم وضعیت پیاده‌سازی‌شده را ثبت می‌کند؛ وضعیت هر برش در همان بخش مشخص شده و برای snapshot کلی به `PROJECT_STATUS.md` و `LICENSING_IMPLEMENTATION_PLAN.md` رجوع شود.

## ۱) فعال‌سازی اولیه آفلاین

```mermaid
sequenceDiagram
    participant C as مدیر مشتری
    participant I as نصب (Installation)
    participant V as فروشنده (Control Plane)
    participant S as سرویس صدور
    C->>I: درخواست فعال‌سازی
    I->>I: ساخت/خواندن شناسه نصب و جفت‌کلید نصب
    I-->>C: فایل درخواست (installationId، اثرانگشت کلید، نسخه، requestId)
    C->>V: ارسال فایل (کانال دلخواه، حتی دستی)
    V->>V: بررسی مشتری، قرارداد، سقف‌ها، زیرسیستم‌ها
    V->>S: دستور صدور
    S->>S: امضا با کلید خصوصی (kid)
    S-->>V: فایل پاسخ امضاشده
    V-->>C: تحویل فایل
    C->>I: ورود فایل
    I->>I: بررسی امضا، kid، installationId، requestId، sequence، تاریخ‌ها
    I->>I: ذخیره و ثبت رخداد ممیزی
```

## ۲) تمدید

مانند فعال‌سازی ولی با `sequence` بزرگ‌تر و بدون تغییر `installationId`. پیش از انقضا هشدار نمایش داده می‌شود. فایل با `sequence` کمتر یا مساوی رد می‌شود.

## ۳) چرخه عمر وضعیت لایسنس در نصب

```mermaid
stateDiagram-v2
    [*] --> Missing
    Missing --> Valid: ورود فایل معتبر
    Valid --> ExpiringSoon: نزدیک انقضا (Term)
    ExpiringSoon --> Valid: تمدید
    ExpiringSoon --> Grace: پایان اعتبار
    Valid --> Grace: پایان اعتبار (Term)
    Grace --> Valid: تمدید
    Grace --> Restricted: پایان دوره ارفاق
    Restricted --> Valid: تمدید
    Valid --> Invalid: امضا/نصب نامعتبر
```

- `Perpetual`: انقضای حق استفاده ندارد؛ پایان پشتیبانی/به‌روزرسانی وضعیت را به `Restricted` نمی‌برد.
- در `Restricted`: مشاهده، گزارش، **خروجی/پشتیبان‌گیری**، ورود لایسنس مجاز؛ ثبت/ویرایش/تأیید در زیرسیستم‌های مشمول ممنوع (D-026).
- دوره ارفاق پیش‌فرض ۳۰ روز قابل تنظیم (`NeedsApproval`).

## ۴) ایجاد شرکت

1. کاربر ایجاد شرکت می‌خواهد.
2. سرور مجوز عملیاتی را می‌سنجد (D-025).
3. سرور لایسنس معتبر و `maxCompanies` را می‌سنجد.
4. در صورت رد: پاسخ خطای قابل فهم؛ داده موجود دست‌نخورده.

## ۵) تعویض سخت‌افزار / بازیابی

- با کلید نصب در Backup: بازیابی و ادامه کار.
- بدون کلید: درخواست «اتصال مجدد»؛ تأیید هویت؛ صدور لایسنس جدید؛ بازنشستگی شناسه قدیمی با ممیزی (D-027؛ `NeedsApproval`).

## ۶) چرخش کلید امضا

فروشنده کلید جدید با `kid` جدید می‌سازد؛ کلید عمومی در نسخه جدید نرم‌افزار یا با فایل اعتماد امضاشده به نصب‌ها می‌رسد؛ لایسنس‌های قبلی تا انقضا معتبر می‌مانند (جزئیات `NeedsApproval`).

## ۷) تعلیق/ابطال

در سامانه فروشنده ثبت می‌شود و فقط با فایل جدید یا ارتباط مجدد به نصب می‌رسد؛ تعلیق فوری نصب آفلاین ممکن نیست (D-023).

## ۸) فعال‌سازی و تمدید آنلاین (فاز صفر 2026-10-24، `Proposed`؛ D-042)

قالب و اعتبارسنج همان آفلاین است؛ فقط حمل تغییر می‌کند.

```mermaid
sequenceDiagram
    participant A as مدیر مشتری
    participant I as نصب
    participant V as Endpoint فروشنده
    A->>I: «بررسی/تمدید آنلاین» (اقدام صریح یا زمان‌بندی اختیاری)
    I->>I: ساخت ActivationRequest (فیلدهای Allowlist) و امضا با کلید نصب
    I->>V: ارسال بایت‌های درخواست (HTTPS)
    V->>V: اثبات تملک کلید، requestId یک‌بارمصرف، Rate Limit، ممیزی
    V-->>I: LicenseEnvelope یا خطای یکنواخت
    I->>I: اعتبارسنجی محلی دقیقاً مثل ورود فایل (امضا، kid، installationId، sequence، تاریخ‌ها)
    I->>I: موفق: ذخیره و ممیزی؛ ناموفق: بدون تغییر وضعیت
```

- شکست شبکه یا فروشنده هرگز وضعیت لایسنس فعلی را تغییر نمی‌دهد و عملیات حسابداری را نمی‌بندد.
- در درخواست هیچ داده حسابداری، کاربر یا شرکت نیست.

## ۹) انتقال، بازیابی و اتصال مجدد (`Proposed`؛ D-027، OD-06)

| سناریو | کلید نصب در دسترس؟ | روند | اقدام فروشنده | ممیزی |
|---|---|---|---|---|
| تعویض سخت‌افزار با Backup کامل | بله | بازیابی روی سرور جدید؛ همان شناسه و کلید؛ لایسنس همچنان معتبر | هیچ | نصب: رخداد بازیابی؛ در تماس بعدی فروشنده می‌تواند ببیند |
| بازیابی دیتابیس بدون کلید نصب | خیر | «اتصال مجدد»: کلید و `installationId` **جدید**، فایل درخواست | تأیید هویت مشتری؛ بازنشستگی نصب قدیمی (`Retired`، پیوند «جایگزین‌شده با»)؛ صدور لایسنس جدید برای کلید جدید | رخداد فروشنده با تأییدکنندهٔ دوم (D-043) |
| کپی ماشین (هر دو نسخه کلید دارند) | بله | قابل جلوگیری یا تشخیص آفلاین نیست (T6) | در صورت ارتباط آنلاین هر دو، فروشنده دو درخواست با یک `installationId` می‌بیند و علامت می‌گذارد | رخداد «شناسهٔ تکراری» |
| لایسنس دائمی نصب قدیمی بعد از اتصال مجدد | بله (کلید قدیمی) | آفلاین ابطال‌شدنی نیست؛ محدودیت پذیرفته و در قرارداد اعلام می‌شود | ثبت بازنشستگی؛ پیگیری حقوقی/قراردادی | — |

## ۱۰) ساعت سیستم و «ساعت مؤثر لایسنس» (`Proposed`؛ OD-05)

1. هر ارزیابی لایسنس فقط از `TimeProvider` تزریق‌شده می‌خواند (امروز مسیر زمان یکدست نیست؛ ر.ک. `OD-05`).
2. `ساعت مؤثر = max(ساعت سیستم، LicenseTimeHighWater، issuedAt آخرین لایسنس معتبر)`. این مقدار در هر ارزیابی و هر نوشتن ممیزی به‌روز می‌شود و هرگز کاهش نمی‌یابد.
3. اگر `ساعت سیستم` از `LicenseTimeHighWater` بیش از آستانهٔ تحمل (پیشنهاد: ۲۴ ساعت) عقب‌تر باشد: رخداد ممیزی + هشدار به مدیر؛ ارزیابی با «ساعت مؤثر» ادامه می‌یابد. این رفتار قفل‌کننده نیست.
4. جهش بزرگ رو به جلو نیز ثبت می‌شود (احتمال خرابی ساعت)؛ لایسنس دائمی تحت تأثیر قرار نمی‌گیرد. برای جلوگیری از قفل دائمی با یک پرش تصادفی (مثلاً سال 2099)، پیشروی `LicenseTimeHighWater` در هر ارزیابی سقف دارد (پیشنهاد: ۴۸ ساعت)؛ پرش بزرگ‌تر فقط پس از تأیید صریح مدیر پذیرفته می‌شود و ورود لایسنس تازهٔ امضاشده آن را بازنشانی می‌کند.
5. **محدودیت:** بازگردانی کامل دیتابیس/ماشین `LicenseTimeHighWater` را هم به عقب می‌برد؛ در آفلاین قابل کشف نیست (T5).
6. زمان معتبر آنلاین (NTP یا فروشنده) فقط اختیاری و هرگز الزام نیست.

## ۱۱) ساخت اولین شرکت و مدیر (`Proposed`؛ D-044، OD-14)

```mermaid
flowchart TD
    A[راه‌اندازی دیتابیس تمام شد] --> B[صفحه/فرمان اولین اجرا با توکن یک‌بارمصرف]
    B --> C{نصب تازه؟ هیچ Company وجود ندارد}
    C -- خیر --> X[رد؛ مسیر عادی مدیریت]
    C -- بله --> D[تراکنش: Company + نقش‌ها و مجوزها + FiscalPeriod + کاربر مدیر + عضویت]
    D --> E[ثبت ممیزی؛ ابطال توکن]
```

- توکن: فقط روی کنسول سرور یا فایل با مجوز مالک‌تنها، ذخیرهٔ هش‌شده، انقضای کوتاه، مصرف در همان تراکنش؛ شرط بازبودن، نشانگر دائمی «راه‌اندازی‌نشده» است (نه صرفاً نبود `Company`)؛ Rate Limit روی تلاش‌ها.
- بدون رمز ثابت؛ رمز اولیه توسط مدیر تعیین می‌شود (حداقل طول مطابق سیاست `PasswordHashService`/Master).
- در حالت لایسنس `Missing` ساخت شرکت اول مجاز است؛ سقف `maxCompanies` پس از ورود لایسنس اعمال می‌شود.

## ۱۲) معرفی تدریجی لایسنس برای نصب‌های موجود (`Proposed`؛ D-044، OD-10)

| حالت `EnforcementMode` | رفتار | شرط ورود |
|---|---|---|
| `Off` | هیچ ارزیابی؛ رفتار امروز | پیش‌فرض نسخه‌های پیش از L3 |
| `Observe` | ارزیابی و ممیزی؛ بدون هیچ محدودیت | نخستین نسخهٔ دارای ماژول لایسنس |
| `Enforce` | سیاست کامل (حالت محدود، سقف‌ها)؛ از نسخهٔ اعمال به بعد حداقل ثابت در کد است و فقط لایسنس امضاشده می‌تواند آن را پایین بیاورد (T28) | تأیید مالک + لایسنس اولیه صادرشده برای مشتریان موجود |

بازگشت از `Enforce` به `Observe` با پیکربندی ممکن است و هیچ داده‌ای را تغییر نمی‌دهد.

## ۱۳) جلوگیری از دورزدن سقف شرکت و زیرسیستم از طریق API (`Proposed`؛ D-025)

1. یک نقطهٔ سیاست سمت سرور (مثلاً فیلتر Endpoint یا سیاست Authorization) پیش از اجرای هر عملیات شرکت‌/زیرسیستم‌دار؛ بررسی پراکنده ممنوع است.
2. ورودی کلاینت (کد ماژول، شناسهٔ شرکت، شمارنده) هرگز منبع حقیقت نیست؛ تعداد شرکت‌ها از DB خوانده می‌شود و کد ماژول از نگاشت سمت سرور می‌آید.
3. ترتیب: هویت و نشست ← عضویت فعال ← لایسنس/زیرسیستم ← مجوز عملیاتی ← وضعیت دورهٔ مالی (D-025).
4. شمارش و ایجاد شرکت در یک تراکنش با سطح ایزولاسیون مناسب انجام شود تا درخواست هم‌زمان سقف را دور نزند (الگوی موجود: تراکنش Serializable در `CustomerBoundaryEndpoints`).
5. آزمون ماتریسی: دسترسی مستقیم URL، تغییر بدنهٔ درخواست، درخواست هم‌زمان، عضویت/نقش غیرفعال، لایسنس `Restricted`.
6. تا ورود ماژول‌های حسابداری، تنها نقطهٔ آزمون‌پذیر سقف، ایجاد شرکت است؛ این هنوز مسیر ایجاد شرکت پشتیبانی‌شده‌ای ندارد (D-044).


## ۱۴) Provisioning مشتری با یک لایسنس مشخص (D-054، Issue #228/#235)

1. کاربر Vendor نصب مقصد را انتخاب می‌کند؛ API فقط لایسنس‌هایی را نمایش می‌دهد که envelope امضاشدهٔ آن‌ها با کلید عمومی مورد اعتماد تأیید شده و برای همان مشتری/نصب فعال و در بازهٔ اعتبار هستند.
2. درخواست شامل licenseId و برای LicensePayload v1 در صورت نیاز subset زیرسیستم‌های installation-scoped است. برای LicensePayload v2، `companyReference` فقط selector شرکت از مجموعهٔ payload امضاشده است؛ ورودی مرورگر مرجع معتبر محسوب نمی‌شود و Vendor باید عضویت آن را در envelope بررسی و مقدار نهایی را از همان envelope بردارد. sequence یا فهرست کامل entitlement از کلاینت دریافت نمی‌شود.
3. Vendor در تراکنش Serializable، همان لایسنس را از دیتابیس Vendor resolve می‌کند، آخرین VendorSignedLicenseEnvelope را می‌خواند و digest، signature و binding را کنترل می‌کند. برای LicensePayload v1، sequence و زیرمجموعهٔ installation-scoped در provisioning schema v4 قرار می‌گیرد. برای LicensePayload v2، PR #683 انتخاب `CompanyReference` را فقط از `CompanyEntitlements` در payload امضاشده انجام می‌دهد و payload v5 را با ماژول‌های همان Company آماده می‌کند؛ اما Gate دوکلیدی خاموش است (`Provisioning:CompanyReferenceIssuance:Enabled=false` به‌صورت پیش‌فرض و `CustomerConsumerReady=false` در کد). بنابراین در وضعیت فعلی resolver همچنان با `provisioning_company_reference_mapping_required` fail-closed می‌شود و هیچ بستهٔ v5 صادر نمی‌شود؛ هیچ entitlement شرکتی به سطح Installation flatten نمی‌شود.
4. پیش از امضای بستهٔ Provisioning، Vendor دوباره بررسی می‌کند که لایسنس همان مشتری/نصب و فعال باشد، تاریخ اعتبار نگذشته باشد و sequence payload هنوز آخرین revision امضاشده باشد. در صورت تعلیق، انقضا، تغییر نصب یا صدور revision جدید، امضا رد می‌شود.
5. پیش از هر Export مجدد نیز همین اعتبارسنجی انجام می‌شود. پس از Export موفق، مشتری آفلاین نمی‌تواند تعلیق بعدی یا revision جدید Vendor را کشف کند؛ این محدودیت در قرارداد پذیرفته شده است.
6. idempotency شامل licenseId و sequence امضاشده، به‌علاوهٔ تنظیمات و زیرسیستم مؤثر است. retry یک requestId قدیمی به revision تاریخی خودش متصل می‌ماند و به revision جدیدتر منتقل نمی‌شود.
7. از مرحله ۱ Entitlement (ادغام‌شده در main از PR #753 با commit `d60db127cc`؛ CI روی head نهایی `d9e0d8da` برابر ۱۹ Check Run: ۱۸ `success` و ۱ `neutral` CodeRabbit و CI پس از Merge روی main سبز)، تصمیم entitlement در Vendor متولی `EntitlementPolicyEngine` خالص است: subset زیرسیستم‌های v1 با `EvaluateLegacySubsystem`، انتخاب شرکت با `ResolveCompany` و بررسی ماژول با `EvaluateModule`، و payload نهایی هر amendment با Gate `VendorAmendmentEntitlementPolicy` پیش از امضا بررسی می‌شود؛ این Gate هر تغییر FormatVersion (v1→v2 و v2→v1) را تا وجود نگاشت مصوب مالک با `amendment_payload_policy_invalid` رد می‌کند. کدها/وضعیت‌های HTTP تثبیت‌شده تغییری نکرده‌اند و feature grant و Seat در سطح payload با سمانتیک مصرفی ارزیابی نمی‌شوند (D-054).
7. درخواست‌های تاریخی schema v3 نه backfill می‌شوند و نه به لایسنس حدس‌زده وصل می‌شوند. `Licensing.Contracts` نسخهٔ v5 را به‌صورت additive می‌شناسد. سمت Customer، `CustomerProvisioningPackageVerifier` از PR #686 با `allowCompanyReference=true` v5 را می‌پذیرد و `ApplyAsync` آن را اتمیک اعمال می‌کند؛ اما چون Gate صدور Vendor خاموش است، در عمل هنوز فقط بسته‌های v1-v4 در جریان‌اند. canonical bytes نسخه‌های v1-v3 حفظ شده‌اند؛ Vendor درخواست v3 را دوباره امضا یا Export نمی‌کند و LicenseId/Sequence مفقود را حدس نمی‌زند.
8. candidate builderهای Vendor برای MaxCompanies و Company-scoped Module/Feature/Seat در #393 موجودند. چرخه Order/Payment/Receivables از PR #722، رابط فارسی RTL از PR #738 و درخواست صریح Amendment/Approval/Signing/sequence+1 نصب‌محور از PR #739 در main ادغام و CI-Verified شده‌اند. Payment و Issuance مستقل‌اند (D-108). Company-scoped add-onها تا mapping معتبر #392 مسدودند؛ ACK/Applied tracking اختصاصی و Delivery tracking جداگانه Amendment هنوز باقی است. سمت مشتری، PRهای #684/#686/#687 schema و consumer v5 را در main دارند؛ Gate صدور Vendor (`CustomerConsumerReady=false`) بسته است و هیچ بسته v5 عملیاتی صادر نمی‌شود. Migration مشتری روی DB واقعی اجرا نشده و سیاست Restore/Clone و آزمون دو میزبان باقی‌اند. CI فعلی main@ac0ec741 دارای .NET CI، Vendor CI، Semgrep و Push on main همگی موفق است؛ این وضعیت Production readiness را اثبات نمی‌کند.


## ۱۵) Add-on amendment، bootstrap و entitlement sync (D-059)

### خرید افزونه
1. Vendor سفارش/خرید افزونه را برای CustomerAccount و Installation مشخص ثبت می‌کند؛ Company scope برای Seat/Module/Feature صریح است.
2. پس از کنترل تجاری و maker-checker لازم، amendment روی همان LicenseId صادر می‌شود؛ sequence از آخرین revision پذیرفته‌شده بزرگ‌تر است.
3. payload دقیق امضا می‌شود؛ Customer signature، Installation binding، LicenseId و sequence را بررسی و اتمیک import می‌کند.
4. replay، downgrade، amendment متعلق به نصب/شرکت دیگر و revision نامعتبر رد و ممیزی می‌شود.

### bootstrap مدیر Offline و ساخت شرکت
1. اولین مدیر در Customer Host رمز را محلی تعیین می‌کند؛ رمز یا hash از مرز Customer عبور نمی‌کند.
2. bootstrap یک‌بارمصرف و اتمیک است؛ تا تکمیل آن login عادی ممنوع است.
3. ساخت Company جدید با maxCompanies بررسی می‌شود؛ Cloud از authority مرکزی و Offline از entitlement امضاشده آخرین revision استفاده می‌کند.

### همگام‌سازی
- Online: درخواست/پاسخ احراز هویت‌شده و ضد replay؛ بدون ارسال داده حسابداری/رمز مدیر.
- Offline: export/import فایل امضاشده با همان validation، sequence و binding.
- قطع شبکه نباید license معتبر پذیرفته‌شده را باطل کند؛ usage داده نشده در Vendor stale است تا sync بعدی.


## ۱۶) دروازه شروع برنامه و Activation Wizard (D-060 / #396)

### 16.1 بررسی وضعیت قبل از ورود
1. Customer Host در Startup و روی هر درخواست حساس، state نصب را از persistence/authority سمت سرور می‌خواند؛ React/browser state یا InstallationId ارسالی کاربر معتبر نیست.
2. Unlicensed: صفحه ورود عادی نمایش داده نمی‌شود؛ کاربر به Activation Wizard هدایت می‌شود.
3. Active: هویت نصب و envelope معتبرند؛ صفحه ورود عادی نمایش داده می‌شود.
4. Restricted: لایسنس معتبر ولی مدت‌دار منقضی است؛ مسیر ورود کنترل‌شده برای read/export/recovery مجاز باقی می‌ماند و UI وضعیت تمدید را نشان می‌دهد.
5. InvalidOrUntrusted: امضا، sequence، installation binding یا revocation نامعتبر/نامعلوم است؛ fail-closed و مسیر پشتیبانی/recovery نمایش داده می‌شود.
6. ReactivationRequired: OS identity یا کلید نصب تغییر کرده؛ فرایند کنترل‌شده recovery/reactivation لازم است.

Unlicensed با Restricted یا InvalidOrUntrusted یکی نیست. تصمیم دسترسی سمت سرور enforce می‌شود؛ مخفی‌کردن صفحه یا route در React کنترل امنیتی نیست.

### 16.2 فرم نصب چندشرکتی
- فرم Company referenceهای داخل envelope را نشان می‌دهد؛ کاربر نام و اطلاعات محلی شرکت الف/ب را برای هر reference تکمیل/تأیید می‌کند.
- زیرسیستم‌ها، Featureها، سقف شرکت/کاربر و مقادیر خریداری‌شده برای هر Company از payload امضاشده پر می‌شوند و UI حق افزایش آن‌ها را ندارد.
- برای هر Company مدیر اولیه محلی و عضویت/نقش ساخته می‌شود. حساب User در سطح نصب یکتا است؛ می‌توان مدیرهای جدا برای شرکت‌ها تعریف کرد و یک User هم می‌تواند عضو چند Company باشد. عضویت چندشرکتی برای هر Company یک Seat مصرف می‌کند.
- رمز هر مدیر فقط در فرم محلی Customer Host گرفته و به Identity hash تبدیل می‌شود. رمز/hash/token در Vendor، فایل تبادل، log، audit detail یا telemetry قرار نمی‌گیرد.
- ایجاد Companyهای بعدی پس از فعال‌سازی تحت #392 و maxCompanies است؛ اطلاعات provisioning v4 تکرار/جایگزین نمی‌شود.

## ۱۷) تبادل فایل کلید/لایسنس در Offline (D-060 / #394 / #396)

### 17.1 کد فعال‌سازی و بسته درخواست Customer

کد فعال‌سازی را Vendor با مدت اعتبار قابل تنظیم و مصرف یک‌باره صادر می‌کند و به CustomerAccount/Installation مشخص bind می‌کند. کد مجوز امضاشده نیست؛ فقط اجازه شروع/تکمیل صدور LicenseEnvelope را می‌دهد. در Cloud کد در Customer Wizard و از طریق API احراز هویت‌شده redeem می‌شود. در Offline اپراتور کد را در Vendor Host و پس از دریافت درخواست Installation redeem می‌کند. کد در فایل انتقال، log یا telemetry قرار نمی‌گیرد.

### 17.2 بسته درخواست Customer
Customer Host یک .request.json نسخه‌دار صادر می‌کند که فقط metadata لازم، InstallationId، public SPKI/key version، assurance level، nonce/request ID، زمان/انقضا، contract version و proof-of-possession را حمل می‌کند. Private key، password و داده حسابداری در آن نیست.

### 17.3 پاسخ Vendor
Vendor پس از بررسی Customer/Installation و خرید/تأیید، یک .license.json شامل envelope یا amendment امضاشده صادر می‌کند. Customer فایل را import می‌کند؛ signature، exact signed bytes، Installation binding، nonce، sequence، validity، revocation و idempotency بررسی و سپس به‌صورت اتمیک ذخیره می‌شود.

### 17.4 انتقال متن/رسانه
- .txt فقط wrapper متنی Base64/armored برای همان بایت‌های دقیق بسته است؛ متن قابل ویرایش و بدون امضا مجوز نیست.
- QR فقط برای شناسه/challenge کوتاه‌عمر و کوچک اختیاری است؛ payload کامل entitlement و private key داخل QR قرار نمی‌گیرد.
- انتقال می‌تواند از طریق USB یا شبکه داخلی انجام شود؛ هیچ مسیر به Vendor برای اتصال به Customer DB وجود ندارد.
- Customer برای ACK/usage/status یک بسته امضاشده جدا صادر می‌کند؛ Vendor sequence و request ID را idempotently ثبت می‌کند و freshness را با زمان آخرین sync نشان می‌دهد.

این گردش‌کار هنوز Accepted / NotImplemented است تا PR کد و CI مرتبط ادغام شوند.

## ۱۸) قرارداد نسخه‌دار entitlement و amendment (Issue #390)

1. نصب دارای یک LicenseId پایه است. Envelope بیرونی v1 می‌ماند؛ payload می‌تواند v1 یا v2 باشد.
2. اعتبارسنج ابتدا envelope bounds، algorithm، trusted kid و امضای دقیق PayloadJson را بررسی می‌کند؛ سپس JSON را parse می‌کند. payload v2 علاوه بر آن باید strict schema و canonical byte representation داشته باشد.
3. payload v1 همچنان فقط allowlist نصب‌محور finance/sales/inventory/treasury را می‌پذیرد؛ v1 هیچ entitlement ضمنی برای Trade ندارد.
4. payload v2 سقف `maxCompanies` را در Installation نگه می‌دارد و module/feature/maxUsers را برای هر opaque CompanyReference جداگانه بیان می‌کند. `TRADE_IMPORT` فقط به‌صورت Company-scoped پذیرفته می‌شود.
5. هر feature باید در catalog شناخته‌شده باشد، نوع ثابت catalog را رعایت کند، دقیقاً یک مقدار typed داشته باشد و ماژول مالک آن برای همان Company اعطا شده باشد.
6. amendment پس از اعتبارسنجی مستقل امضا، باید LicenseId، InstallationId و ProductCode قبلی را حفظ و Sequence بزرگ‌تری داشته باشد. Sequence می‌تواند از عدد قبلی بیشتر باشد و الزاماً +1 نیست؛ تکرار/کاهش رد می‌شود.
7. این contract rule به‌تنهایی state یا replay ledger ایجاد نمی‌کند. #391 باید sequence پذیرفته‌شده را اتمیک در Customer ذخیره و هم‌زمانی/replay را کنترل کند؛ #393 صدور amendment را در Vendor و از مسیر خرید/Approval/Signer اضافه می‌کند.
8. support و update end-dateها مستقل از expiry هستند. Perpetual license با پایان support/update منقضی نمی‌شود.


## ۱۹) گردش‌کارهای S1 — پشتیبانی، Update، فعال‌سازی مجدد و انقضا (D-097..D-102؛ `Accepted` رفتاری، `NotImplemented`)

این بخش تصمیم‌های مالک محصول در مأموریت S1-0 (Issue #696) را به گردش‌کار ترجمه می‌کند. هیچ‌یک پیاده‌سازی نشده‌اند و هر قابلیت به Issue/PR مستقل با معیار پذیرش خودش نیاز دارد.

### 19.1 تمدید پشتیبانی و Update مستقل (D-097)
1. Vendor برای هر Customer/Installation، دورهٔ پشتیبانی و Update را مستقل از License مدیریت می‌کند؛ تمدید فقط از مسیر amendment امضاشده با sequence افزایشی (#393) به `supportUntilUtc`/`updatesUntilUtc` payload اعمال می‌شود.
2. مشتری فاقد پشتیبانی در داشبورد Vendor با وضعیت هشدار متمایز نمایش داده می‌شود؛ سوابق خدمات، تماس‌ها و تمدیدها در CRM سبک (D-102) append-only ثبت می‌شوند.
3. پایان پشتیبانی/Update نرم‌افزار Perpetual را غیرفعال نمی‌کند (D-022/D-059)؛ فقط دسترسی به Updateهای جدید محدود می‌شود.

### 19.2 فعال‌سازی مجدد سخت‌افزاری — Online و Offline (D-099؛ توسعهٔ D-058/Issue #384)
1. پس از نصب مجدد Windows یا تغییر سخت‌افزاری مهم، Customer Host با possession کلید غیر-exportable یک درخواست reactivation نسخه‌دار می‌سازد: InstallationId، SPKI/key version جدید، مشخصات سخت‌افزاری نسخه‌دار، requestId/nonce، زمان/انقضا و امضا. تغییر RAM یا کارت شبکه به‌تنهایی درخواست تولید نمی‌کند (تشخیص نسخه‌دار و قابل تنظیم است).
2. **Online:** درخواست مستقیماً به Vendor ارسال می‌شود؛ **Offline:** فایل درخواست صادر و به Vendor منتقل می‌شود (الگوی .request.json بخش ۱۱).
3. Vendor مشخصات قبلی و جدید را مقایسه می‌کند، تاریخچهٔ Installation را نگه می‌دارد و درخواست را به صف تأیید مالک می‌گذارد؛ هیچ پاسخ امضاشده‌ای بدون تأیید صریح مالک صادر نمی‌شود.
4. تأیید مالک: هویت تأییدکننده، زمان و علت audit می‌شود؛ پاسخ جدید امضا و به Installation، requestId، کلید جدید (SPKI) و License revision مشخص bind می‌شود؛ Customer آن را با همان validation ورود لایسنس اعمال می‌کند.
5. رد درخواست: فقط عدم صدور binding جدید است؛ نه Revocation و نه حذف دادهٔ مشتری. نتیجهٔ رد نیز audit می‌شود.
6. اثرانگشت سخت‌افزار به‌تنهایی اثبات هویت نیست؛ اثبات فقط با possession کلید نصب معتبر است. TPM ترجیحی است ولی شرط اجباری نیست؛ رفتار VM/vTPM در OD-22 باز است.

### 19.3 Update با تأیید مدیر مشتری (D-101)
1. بررسی نسخه و اطلاع از Update می‌تواند خودکار باشد؛ نصب بدون تأیید صریح مدیر Customer انجام نمی‌شود.
2. بستهٔ Update پیش از اجرا بررسی می‌کند: امضا (D-045)، Hash، نسخهٔ مقصد و سازگاری با نسخهٔ فعلی؛ هر عدم‌انطباق fail-closed رد می‌شود.
3. پیش از نصب، پشتیبان‌گیری ثبت و مسیر بازیابی بررسی می‌شود؛ Update بدون مسیر بازگشت اجرا نمی‌شود.
4. مشتری Offline همان بستهٔ امضاشده را از طریق فایل دریافت می‌کند؛ بایت‌های بستهٔ Online و Offline یکسان‌اند.

### 19.4 پایان Support، پایان License و انقضای Cloud (D-097/D-098)
1. پایان پشتیبانی/Update: هیچ رفتار runtime نصب عوض نمی‌شود؛ فقط Updateهای جدید از دسترس خارج می‌شوند و داشبورد Vendor هشدار متمایز نشان می‌دهد.
2. پایان License مدت‌دار در Dedicated/Offline: طبق D-059 بند ۷ به Restricted می‌رود (read/export/recovery مجاز؛ نوشتن مسدود؛ بدون grace ضمنی).
3. پایان License در Cloud (D-098): ورود عادی کاربران مسدود می‌شود؛ صفحهٔ وضعیت انقضا و راهنمای تمدید نمایش داده می‌شود؛ مسیر تمدید آنلاین (#394) و بازیابی/حفظ داده برای نقش‌های authorized باز می‌ماند؛ هیچ داده‌ای حذف نمی‌شود.

### 19.5 مسیر recovery
1. بازیابی Backup با همان کلید روی همان سخت‌افزار، یا جابه‌جایی‌ای که از آستانهٔ تغییر سخت‌افزاری نسخه‌دار عبور نمی‌کند، طبق پیشنهاد OD-06(a) می‌تواند بدون صدور binding جدید و با ثبت audit انجام شود؛ این استثنا به معنی مجازبودن انتقال آزاد Installation به سخت‌افزار متفاوت نیست.
2. **تعویض سخت‌افزاری مهم نیازمند reactivation و تأیید مالک Vendor است، حتی اگر کلید قبلی هنوز در دسترس باشد**؛ در این مورد D-099 (تصمیم Accepted و جدیدتر) بر پیشنهاد قدیمی‌تر OD-06(a) مقدم است. درخواست باید با همان کلید نصب موجود اثبات possession شود، مشخصات قبلی/جدید مقایسه و پاسخ جدید به Installation/request/key/revision bind شود.
3. گم‌شدن کلید: گردش‌کار reactivation با تأیید مالک Vendor؛ احراز هویت/مالکیت پس از گم‌شدن کلید قبلی در OD-21 باز است. possession کلید جدید، هویت Installation قبلی را اثبات نمی‌کند؛ تا تعیین OD-21، تأیید مالک Vendor تنها gate این مسیر است و هیچ مسیر خودکاری وجود ندارد.
4. در همهٔ حالت‌ها دادهٔ حسابداری هرگز حذف نمی‌شود و مسیر Backup/Export همیشه برای نقش‌های مجاز باز می‌ماند (D-026/S-08).


### 19.6 سفارش، پرداخت و صدور مستقل + هشدار مطالبات (D-108)

1. Vendor Order با مبلغ کل، ارز و در صورت وجود تاریخ سررسید ثبت می‌شود. Order می‌تواند بدون هیچ Payment وارد گردش صدور شود.
2. هر Payment دستی و مستقل ثبت می‌شود. ثبت‌کننده فقط وضعیت Recorded ایجاد می‌کند؛ تأییدکننده مستقل با vendor.payments.verify آن را Verified یا Rejected می‌کند. ثبت‌کننده نمی‌تواند تأییدکننده باشد.
3. صدور هر Line گردش Maker-Checker جداگانه با vendor.licenses.issue دارد. Payment verification نه شرط ایجاد/تأیید درخواست صدور است و نه آن را خودکار تأیید می‌کند؛ صدور نیز Payment را تأیید نمی‌کند.
4. پس از تأیید صدور، Builder و Signer طبق مسیر اتمیک موجود اجرا می‌شوند. اگر Signer در دسترس نباشد، صدور fail-closed است و هیچ Envelope/Sequence/Audit ناقص commit نمی‌شود. پس از صدور، تحویل و ACK طبق #394 و مسیر آنلاین/فایل امضاشده ادامه می‌یابد.
5. Paymentهای Verified به‌صورت جمع Order محاسبه می‌شوند. وضعیت Order از مبلغ کل و جمع Verifiedها در زمان خواندن مشتق می‌شود: Unpaid، PartiallyPaid یا Paid. Paymentهای Recorded/Rejected از جمع کسر نمی‌شوند.
6. اگر مبلغ باقی‌مانده مثبت باشد، سفارش در فهرست پیگیری پرداخت‌نشده می‌ماند؛ با عبور از سررسید، برچسب Overdue و مبلغ باقی‌مانده نمایش داده می‌شود. بدون تاریخ سررسید، وضعیت Unpaid/Partial باقی می‌ماند و Overdue محاسبه نمی‌شود.
7. داشبورد/گزارش Vendor در زمان درخواست، سفارش‌های Unpaid، Partial و Overdue و مبلغ باقی‌مانده را query می‌کند. محاسبه با TimeProvider و query صفحه‌بندی‌شده انجام می‌شود؛ scheduler، BackgroundService، broker، SMS یا Email در نسخه اول لازم نیست.
8. هشدار مطالبات فقط اعلان/گزارش تجاری داخلی Vendor است. پایان Support/Update و وضعیت License از قواعد مستقل D-097/D-098 پیروی می‌کند؛ عدم پرداخت به‌خودی‌خود لایسنس Perpetual را قفل نمی‌کند و تاریخ‌های Support/Update را تغییر نمی‌دهد.

## ۱۵) گردش‌کار هدف فرمان قفل/بازگشایی و گزارش مصرف (افزوده ۲۰۲۶-۱۲-۰۳ — D-131؛ قرارداد آماده، اجرا `NotImplemented`)

1. **صدور فرمان (Vendor):** اپراتور مجاز نصب را انتخاب، علت و مرجع مستند را ثبت و پیش‌نمایش اثر را مشاهده می‌کند؛ سپس فرمان با `commandId` یکتا، `sequence` یکنوا، `nonce` و انقضا صادر و با کلید فرمان Vendor امضا می‌شود. وضعیت پیام `Created` → `Issued` است.
2. **انتقال:** در Online از کانال امن و در Offline به‌صورت فایل. `Issued` → `Delivered` فقط پس از تحویل واقعی؛ در Offline وضعیت «صادر شده و در انتظار اعمال» نمایش داده می‌شود.
3. **دریافت و اعتبارسنجی (Customer):** امضا روی بایت‌های دقیق، canonical، نسخه، انقضا، اتصال به `installationId`/`customerReference`، `sequence` بالاتر از آخرین فرمان اعمال‌شده و claim اتمیک `nonce` بررسی می‌شود (`Imported` → `Validated`). هر شکست ⇒ `Rejected` و عدم اثر بر وضعیت نصب.
4. **اعمال اتمیک:** تغییر وضعیت کنترل نصب و ثبت Audit در یک تراکنش؛ هیچ دادهٔ حسابداری حذف نمی‌شود (`Applied`). فرمان قدیمی‌تر پس از فرمان جدیدتر هرگز اجرا نمی‌شود.
5. **رسید:** Customer رسید امضاشده (`Applied`/`AlreadyApplied`/`Rejected`) تولید می‌کند؛ در Offline فایل ACK و در Online ارسال مستقیم.
6. **تأیید نهایی (Vendor):** رسید با کلید مورد اعتماد مشتری، `commandId`/`sequence`/`nonce` و هش payload تطبیق داده می‌شود. رسید معتبر `Applied`/`AlreadyApplied` وضعیت پیام را به `Acknowledged` می‌برد. رسید معتبر `Rejected` وضعیت پیام را تغییر نمی‌دهد (وضعیت `Rejected` پایانی است و هرگز به `Acknowledged` نمی‌رود)؛ فقط «رسید معتبر دریافت شد» به‌همراه `errorCode` از فهرست مجاز در رکورد پیام ثبت می‌شود تا اپراتور علت را ببیند. ACK نامعتبر هیچ تغییری در وضعیت یا رکورد پیام نمی‌دهد.
7. **گزارش مصرف:** Customer گزارش نسخه‌دار و امضاشده تولید می‌کند (کاربران فعال و سقف هر شرکت، نشست‌های فعال، ماژول‌ها، وضعیت لایسنس و نصب، Snapshot محیط). Vendor گزارش را اعتبارسنجی و با تاریخ آخرین گزارش و وضعیت کهنگی نمایش می‌دهد. نبود گزارش تازه هرگز معادل مصرف صفر نیست.

**به‌روزرسانی ۲۰۲۶-۱۲-۰۴ (D-134):** از مرحلهٔ ۳ فقط دریافت، اعتبارسنجی و ثبت با وضعیت `Validated` در Customer پیاده شده است (پیش‌فرض خاموش)؛ فرمان ردشده ذخیره نمی‌شود و `sequence` با آخرین فرمان **ثبت‌شده** سنجیده می‌شود. اعمال (مرحلهٔ ۴) و بقیهٔ مراحل پیاده نشده‌اند. معنای پاسخ API: [`api/VENDOR_COMMAND_APPLY_API.md`](api/VENDOR_COMMAND_APPLY_API.md).

**وضعیت واقعی هنگام ثبت D-131:** مراحل ۱ تا ۷ در آن PR پیاده‌سازی نشده‌اند؛ فقط قرارداد، canonical JSON، اعتبارسنج‌های امضا و وضعیت‌های تحویل در `Licensing.Contracts` با تست واحد موجود است. صدور و مصرف واقعی نیازمند جدول‌های وضعیت در Vendor و Customer (Migration)، کلیدهای امضای فرمان/ACK/گزارش و تصمیم مالک برای فعال‌سازی است.

## ۱۲) ثبت هویت سرور اصلی پیش از صدور فعال‌سازی نهایی (قرارداد مرحله‌ای؛ PR اول)

نصب تازه پیش از دریافت بسته فعال‌سازی نهایی، یک InstallationRegistrationRequestEnvelope تولید می‌کند. درخواست شامل شناسه درخواست و nonce تصادفی، CustomerReference ارجاعی، InstallationId، نسخه محصول، metadata عمومی کلید نصب، Hardware Profile و Software Profile است.

- درخواست با کلید خصوصی non-exportable همان نصب امضا می‌شود؛ Vendor کلید خصوصی را دریافت نمی‌کند.
- CustomerReference فقط شناسه ارجاعی است و به‌تنهایی احراز هویت یا مجوز ثبت مشتری محسوب نمی‌شود. Vendor باید آن را با دعوت/مجوز ثبت معتبر یا بررسی اپراتور مجاز به حساب مشتری متصل کند.
- Hardware Profile فقط مشخصات حداقلی و قابل مقایسه را حمل می‌کند؛ شماره سریال خام، MAC Address، Windows MachineGuid، رمز، Connection String، داده حسابداری و اطلاعات شخصی در قرارداد وجود ندارد.
- پاسخ Vendor با کلید مورد اعتماد Vendor امضا می‌شود و به RequestId، Nonce، CustomerReference، InstallationId، Hardware Profile digest و Public Key Fingerprint bind است.
- تصمیم پاسخ یکی از Accepted، PendingReview یا Rejected است. فقط Accepted می‌تواند در مراحل بعدی به صدور/اعمال فعال‌سازی نهایی منجر شود. PendingReview به معنی نصب دوم یا مجوز فعال نیست.
- در Vendor، ثبت اولین سرور باید اتمیک انجام شود؛ اگر مشتری قبلاً سرور اصلی فعال داشته باشد، درخواست دوم به بررسی شواهد و تأیید اپراتور مجاز می‌رود. رد درخواست، نصب/مجوز قبلی را حذف یا revoke نمی‌کند.
- Online، درخواست از HTTPS ارسال می‌شود. Offline، همان envelope به فایل منتقل و در Vendor وارد می‌شود؛ Vendor فقط پس از import می‌تواند آن را ببیند و پاسخ امضاشده را به فایل برمی‌گرداند.
- درخواست و پاسخ باید strict، نسخه‌دار، bounded، canonical و دارای signature verification باشند. Vendor در مراحل بعد RequestId/Nonce مصرف‌شده را برای جلوگیری از replay ثبت می‌کند.
- مقدار AssuranceLevel در درخواست از هویت نصب واقعی می‌آید؛ SoftwareProtected سطح پایین‌تر را آشکارا حفظ می‌کند.

مرز PR اول: فقط قرارداد مشترک و اعتبارسنجی ساختاری/امضای پیام‌ها؛ Endpoint، persistence، محدودیت یک سرور فعال، Hardware collection، Provider fallback اجرایی و UI در PRهای مستقل بعدی هستند.

**به‌روزرسانی ۲۰۲۶-۱۲-۱۸ (اجرای ثبت هویت نصب — Offline-first):** مرز PR اول در یک PR مستقل اجرا شده است؛ قرارداد PR #991 بدون ساختن هیچ قرارداد یا الگوریتم موازی‌ای اجرا شد و فقط یک گسترش درون-PR اختیاری (`BaselineVersion`) گرفت. مسیر اجرایی این فاز فقط **Offline-first فایل امضاشده** است:
- **Customer (Server) — Export/Import فایل:** `WindowsInstallationServerInventoryCollector` واقعاً مشخصات سرور را روی ویندوز جمع می‌کند (Registry + kernel32؛ بدون WMI، بدون شبکه، بدون دسترسی elevated؛ هر fact مستقل و null-safe). نسخه/ویرایش SQL Server روی کانکشن EF خوانده می‌شود: اگر کانکشن بسته باشد فقط برای همین کوئری باز و سپس بسته می‌شود و اگر از قبل باز باشد هرگز بسته نمی‌شود. `InstallationRegistrationProfileMapper` پاک‌سازی bounded/trimmed/control-free را با بررسی ظرفیت قبل از هر کاراکتر و فاصله انجام می‌دهد (هیچ خروجی از `MaxLength` عبور نمی‌کند؛ SoftwareProtected هرگز به HardwareTpm ارتقا نمی‌یابد).
- **امضای با Provider واقعی کلید:** `CustomerInstallationRegistrationService` گزینه‌های امضا را از Provider ثبت‌شدهٔ همان کلید در هویت نصب می‌سازد (TPM 2.0 یا Windows Software KSP)، KeyVersion و MachineKey تأییدشده را حفظ می‌کند و در صورت عدم تطابق Provider/Assurance/KeyId/KeyVersion پیش از امضا Fail-closed می‌شود. کلید خصوصی هرگز از سرور مشتری خارج نمی‌شود.
- **جریان Offline:** `ExportRequestAsync` درخواست امضاشده را در `Licensing:InstallationRegistration:ExchangeDirectory` می‌نویسد؛ اپراتور مجاز Vendor فایل را از `POST /api/vendor/installations/registration/import` وارد می‌کند و فایل پاسخ امضاشده را می‌گیرد؛ `ImportResponseAsync` امضای Vendor را با کلید مورد اعتماد بررسی و binding کامل (RequestId/Nonce/InstallationId/CustomerReference/Fingerprint/Hardware digest) را کنترل می‌کند. پاسخ تکراری (consumed marker)، منقضی، دستکاری‌شده یا مربوط به نصب/درخواست دیگر رد می‌شود. مسیر مستقیم HTTP از Customer به Vendor و Endpoint آنلاین `POST /api/vendor/installations/registration` در این فاز حذف شده‌اند؛ منطق مشترک قرارداد و رمزنگاری برای فاز آنلاین آینده قابل استفادهٔ مجدد است.
- **CustomerReference متصل به مشتری واقعی:** پیش از ایجاد اولین Baseline، Vendor بررسی می‌کند که `CustomerReference` برابر `CustomerNumber` یک `VendorCustomer` فعال، `InstallationId` برابر `InstallationCode` یک `VendorInstallation` فعال همان مشتری، و یک `VendorLicense` معتبر (`Issued`، همان `ProductCode`، در بازهٔ اعتبار) یا `VendorProvisioningRequest` تأییدشده و Acknowledged وجود دارد. امضای کلید نصب به‌تنهایی اثبات مالکیت مشتری نیست؛ درخواست نامعتبر پیش از هر نوشتن ۴۰۳ می‌گیرد.
- **Baseline نسخه‌دار و Replay:** جدول `VendorInstallationRegistrations` تاریخچهٔ نسخه‌دار را نگه می‌دارد و ایندکس یکتای فیلترشده روی `InstallationId` (فقط `Status='Current'`) تضمین می‌کند هر نصب حداکثر یک Baseline فعلی داشته باشد. توجه: این ایندکس یکتایی را **به‌ازای InstallationId** تضمین می‌کند، نه «یک سرور به‌ازای هر CustomerReference»؛ تضمین ثبت سرور اول با تراکنش `Serializable` همراه با بررسی مشتری واقعی و ایندکس بالا انجام می‌شود و نصب دوم همان CustomerReference به PendingReview می‌رود. جدول `VendorInstallationRegistrationConsumedRequests` با `RequestId` (کلید idempotency) و `Nonce` یکتا پاسخ امضاشدهٔ ذخیره‌شده را عیناً برای تکرار یکسان بازمی‌گرداند؛ RequestId با محتوای متفاوت یا Nonce تکراری ۴۰۹ است. درخواست‌های هم‌زمان با Retry محدود پس از Rollback، پاسخ برنده را replay می‌کنند. شکست امضای پاسخ کل تراکنش را Rollback می‌کند تا درخواست مصرف‌شده بدون پاسخ امضاشده باقی نماند.
- **Unicode و طول ستون‌ها:** در `VendorDbContext` و Migration `VendorAddInstallationRegistration`، فیلدهای `CustomerReference`، `RequestId`، `KeyId`، `ResponseKeyId`، `ProductVersion` و `CloudProvider` به `nvarchar` نگاشت شده‌اند؛ `CloudProvider` ظرفیت ۲۵۶ کاراکتر قرارداد را دارد؛ `AssuranceLevel` به `varchar(32)` گسترش یافته تا `SoftwareProtected` (۱۷ کاراکتر) و `HardwareTpm` هر دو ذخیره شوند. Snapshot و Designer هم‌زمان بازتولید شده‌اند.
- **PendingReview قابل رسیدگی:** اپراتور مجاز Vendor می‌تواند با `GET /api/vendor/installations/registration/pending-review` شواهد را ببیند و با `POST /api/vendor/installations/registration/{id}/decision` (Antiforgery + `vendor.installations.manage` + دلیل اجباری) تأیید یا رد کند. تأیید Baseline قبلی همان نصب را `Superseded` و ردیف Pending را `Current/Accepted` می‌کند؛ رد، ردیف را `Rejected` می‌کند. Actor، دلیل، CorrelationId و تصمیم در Audit ثبت می‌شوند و تاریخچه حفظ می‌شود. PendingReview دیگر بدون مسیر رسیدگی نیست.
- **سیاست تغییرات:** تغییر Software facts (OS build، SQL، .NET، نسخهٔ محصول) نسخهٔ Accepted جدید با همان VendorInstallationReference می‌سازد؛ تغییر fingerprint کلید یا هویت سخت‌افزار به PendingReview می‌رود و Baseline فعلی را تا تصمیم معتبر تغییر نمی‌دهد؛ تغییر RAM یا پچ ویندوز Hard Lock نیست. Customer فقط **آخرین پذیرش معتبر** را ملاک Idempotency می‌داند؛ Acceptance تاریخی که Baseline جدیدتری را پشت سر گذاشته هرگز باعث رد درخواست لازم نمی‌شود (سناریوی S1 → S2 → rollback به S1 نسخهٔ جدید می‌سازد).
- **Audit:** رویدادهای Customer فقط metadata (KeyId، RequestId، digestها، تصمیم، ErrorCode) دارند و کلید/Secret/Payload حساس ثبت نمی‌شود. در Vendor عملیات پذیرش، PendingReview و تصمیم اپراتور با Actor و CorrelationId در زنجیرهٔ Audit ثبت می‌شوند.
- **مرز این PR:** انتقال جریان به مسیر آنلاین (پس از این فاز)، UI کامل اپراتور Vendor، enforcement یک‌سرور فعال در صدور مجوز، digest هویت ابری (instance identity) و جدول اختصاصی وضعیت ثبت‌نام در Customer در PRهای بعدی باقی می‌مانند.

**به‌روزرسانی ۲۰۲۶-۱۲-۱۸ (دوم — رفع یافته‌های Capy و CodeRabbit و شکست CI):**
- **Migration بدون عملیات نامرتبط:** Migration `VendorAddInstallationRegistration` دیگر Constraintهای `CK_VendorLicenseAmendmentRequests_Kind`/`KindV3` را حذف/ایجاد نمی‌کند؛ آن Constraintها به‌درستی در `20261208000000_VendorV3SubjectEntitlements` جابه‌جا شده‌اند و در schema قبلی موجودند. با این رفع، اجرای Migration روی دیتابیس تازه و ارتقایافته (و Rollback آن) در CI واقعی SQL Server سبز شد؛ قبلاً همین باگ ۱۸۶ تست SQL Server-gated CI را با `SQL error 3728` می‌شکست.
- **ProductCode از لایسنس واقعی:** درخواست ثبت، `ProductCode` را از Payload لایسنس نصب‌شدهٔ فعلی مشتری (`InstalledLicenses` با State=Current، پس از اعتبارسنجی زمان Import) می‌گیرد؛ هیچ پیش‌فرض پیکربندی ناسازگار با کاتالوگ Vendor (`FARANOU-BASE`/`FARANOU-PRO`) باقی نمانده و بدون لایسنس معتبر، Export با `installation_registration_product_code_unavailable` Fail-closed می‌شود. Fixtureهای تست دیگر ProductCode غیرمجاز Seed نمی‌کنند.
- **تحویل تصمیم Rejected به Customer:** پس از رد اپراتور، تبادل تازهٔ همان هویت (همان fingerprint + hardware digest) یک پاسخ امضاشدهٔ `Rejected` با `installation_registration_rejected_by_operator` می‌گیرد و دیگر ردیف PendingReview تکراری ساخته نمی‌شود؛ Replay همان RequestId همچنان دقیقاً همان پاسخ ذخیره‌شدهٔ قبلی را بازمی‌گرداند و تصمیم تحویل‌شده در Audit (`vendor.installation-registration.rejected-delivered`) ثبت می‌شود.
- **ترتیب امضاشدهٔ Baseline:** قرارداد PR #991 با یک فیلد اختیاری `BaselineVersion` (فقط برای `Accepted`، الزاماً ≥۱، زیر امضای Vendor) کامل شد؛ سمت Customer ترتیب پذیرش‌ها را با این نسخهٔ امضاشده تعیین می‌کند و Import معکوس S1→S2 یا Timestampهای یکسان هرگز Baseline جدیدتر را با قدیمی‌تر جایگزین نمی‌کند. **ملاحظهٔ سازگاری:** این یک گسترش درون-PR است، نه قالب‌بندی بین‌نسخه‌ای — یک پاسخ v1 قدیمی بدون `baselineVersion` با سریالایزر جدید کاننیکال عبور نمی‌کند (serializer مقدار null می‌نویسد و برای `Accepted` نسخهٔ ≥۱ الزامی است)؛ چون این قالب هنوز منتشر نشده، طرفین این PR هر دو سمت جدید را حمل می‌کنند و هیچ پاسخ قدیمی‌ای در محیط وجود ندارد؛ در صورت نیاز به سازگاری واقعی بین‌نسخه‌ای، قالب کاننیکال قدیمی باید جداگانه تعریف و راستی‌آزمایی شود.
- **پایداری Import مشتری (Atomicity/Reconciliation):** وضعیت تصمیم Vendor ابتدا به‌صورت Durable (رویداد Audit) ثبت می‌شود و فقط بعد از آن پاسخ «مصرف‌شده» می‌شود؛ شکست SaveChanges هرگز موفقیت گزارش نمی‌کند و Marker مصرف بدون وضعیت ثبت‌شده باقی نمی‌ماند. Import تکراریِ پاسخی که وضعیتش ثبت شده، همان نتیجهٔ ثبت‌شده را برمی‌گرداند (بدون پذیرش دوم).
- **دلیل فارسی اپراتور:** Metadata تصمیم اپراتور با همان قرارداد Audit (`UnsafeRelaxedJsonEscaping`) سریالایز می‌شود؛ دلیل ۱۰۰–۲۰۰ حرفی فارسی از سقف `MaxJsonChars=500` عبور نمی‌کند و تأیید/رد فارسی روی SQL Server واقعی موفق است (سقف طول ورودی همچنان enforce می‌شود و خطای Audit پنهان نمی‌ماند).
- **Retry کل تراکنش Vendor:** Retry محدود اکنون کل عملیات تراکنش — از جمله خواندن‌های اولیهٔ Serializable — را پوشش می‌دهد؛ Deadlock (SQL 1205) یا نقض Index در هر نقطه به Rollback، پاک‌سازی ChangeTracker، بازخوانی درخواست مصرف‌شده و Replay پاسخ برنده می‌رسد. RequestId یکسان با Hash یکسان پاسخ ذخیره‌شده و با Hash متفاوت ۴۰۹ می‌دهد.
- **تست‌های جدید:** تحویل Rejected + Replay اصل، Import معکوس S1/S2، Timestamp یکسان، پایداری تصمیم و Retry مشتری، ProductCode از لایسنس، تست HTTP دقیق Antiforgery (۴۰۰ + ErrorCode + `no-store` + `Pragma`)، قرارداد Metadata فارسی و تست واقعی SQL Server برای تصمیم فارسی/ایندکس یکتا در CI. تست واقعی Windows CNG (فایل‌های `WindowsCngInstallationRegistrationSignerTests`) فقط در `Customer Key Protection Windows Checks` اجرا می‌شود؛ روی Linux با early-return به‌عنوان Pass گزارش می‌شود (Skip نیست) و کلیدهای تست با unique installation id و Cleanup تضمینی (finally) حذف می‌شوند.

## تغییر زیرسیستم لایسنس سطح نصب (D-158)

در «لایسنس‌ها» دکمهٔ «زیرسیستم‌ها» همان لایسنس را با Sequence بعدی امضا می‌کند و فایل قفل جدید می‌دهد. سفارش فروش و تأیید دوم ندارد. شرایط رد و محدودیت‌ها در D-158 است.
