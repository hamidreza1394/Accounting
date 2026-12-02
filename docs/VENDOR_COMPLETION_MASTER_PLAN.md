# طرح جامع تکمیل Vendor فرانو (Vendor Completion Master Plan)

- **سند:** `docs/VENDOR_COMPLETION_MASTER_PLAN.md`
- **تاریخ ممیزی:** 2026-12-02
- **مبنای کد:** `main@fbdf9a2ee16833eb43746c01e53a24bf6e3222e2`
- **نویسنده:** Agent مهندسی ارشد (مأموریت تکمیل Vendor)
- **وضعیت سند:** شواهد وابیزی واقعی؛ هیچ ادعای «Verified» بدون اجرای واقعی ثبت نشده است (D-030).

## ۱) هدف و مرجع

این سند پاسخ مرحلهٔ صفر مأموریت «تکمیل Vendor فرانو» است: مشخص‌کردن دقیق کارهای انجام‌شده، در جریان، باقی‌مانده، مسدود به تصمیم مالک و مسدود به عملیات مالک، به‌همراه معیار پذیرش هر مرحله بعدی. ترتیب منابع حقیقت همان D-030 است: کد در Commit مبنا، نتایج CI/تست، تصمیم صریح کارفرما، PRهای ادغام‌شده، مستندات و در آخر پیشنهاد Agentها.

- قرارداد کاری مخزن: [`AGENTS.md`](../AGENTS.md)
- تصمیمات مرتبط Vendor: D-046, D-047, D-055, D-056, D-057, D-059, D-060, D-097..D-113, D-107, D-108, D-109, D-126, D-127 (در [`DECISIONS.md`](DECISIONS.md))
- اسناد Vendor: [`LICENSING.md`](LICENSING.md)، [`LICENSING_WORKFLOWS.md`](LICENSING_WORKFLOWS.md)، [`VENDOR_ONBOARDING_AND_PROVISIONING.md`](VENDOR_ONBOARDING_AND_PROVISIONING.md)، [`VENDOR_OPERATIONAL_READINESS_CHECKLIST.md`](VENDOR_OPERATIONAL_READINESS_CHECKLIST.md)، [`VENDOR_DEPLOYMENT_ARCHITECTURE.md`](VENDOR_DEPLOYMENT_ARCHITECTURE.md)، [`VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md`](VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md)

## ۲) روش ممیزی

1. کلون تازهٔ مخزن روی `main@fbdf9a2e` در محیط ایزوله (Linux، بدون Docker و بدون Windows).
2. مطالعهٔ `AGENTS.md`، `CLAUDE.md`، `docs/INDEX.md` و بخش‌های Vendor در `PROJECT_STATUS.md`.
3. مطالعهٔ کامل Issueهای #107، #214، #228، #235، #236، #391، #392، #393، #394، #396 و #401 و بررسی توضیحات به‌روزشدهٔ هر Issue با مأموریت.
4. بررسی PRهای باز (#853، #846، #847) و PRهای ادغام‌شدهٔ اخیر (#722، #738، #739، #741، #742، #753، #811، #812، #849، #850، #851، #852).
5. اجرای واقعی Build، Test (Backend و Frontend) و Publish روی همان Commit مبنا؛ نتایج در بخش ۳ ثبت شده است.
6. تطبیق تصمیمات جدید مالک (D-107، D-109، D-126، D-127) با متن قدیمی Issueها؛ موارد متعارض در این سند بر اساس تصمیم جدید تفسیر شده‌اند.

## ۳) Baseline فنی — شواهد واقعی اجرای محلی (2026-12-02)

| مورد | نتیجه واقعی | توضیح |
|---|---|---|
| نصب SDK | موفق | `scripts/dev/install-dotnet.sh`؛ SDK `10.0.404` طبق `global.json` (rollForward latestFeature) |
| `dotnet restore Vendor.sln` | موفق | بدون خطا |
| `dotnet build Vendor.sln --configuration Release` | موفق | 0 خطا؛ هشدارها: `CA1861` در فایل‌های Migration تولیدشدهٔ EF و `IDE0011`/`CS8604` در `Licensing.Contracts` (بررسی و عمداً بدون تغییر؛ بخش ۸) |
| `dotnet test Vendor.sln --configuration Release` | 761 کل: 631 موفق، 130 Skip، 0 شکست | اجرا با Connection String آزمایشی برای `FARANO_VENDOR_ConnectionStrings__VendorDb`؛ تست‌های Integration بدون `FARANO_VENDOR_TEST_SQLSERVER` به‌صورت امن Skip می‌شوند و CI با `FARANO_REQUIRE_VENDOR_SQLSERVER=1` آن‌ها را الزامی می‌کند |
| دستهٔ Skipها | SQL Server Integration، Windows CNG، PKCS#11/SoftHSM | Docker در محیط ممیزی در دسترس نیست و Windows/SoftHSM فقط در CI اجرا می‌شوند؛ هیچ تستی حذف یا تضعیف نشد |
| `npm ci && npm test` در `Vendor/Vendor.Web` | موفق؛ 152/152 تست | Vitest؛ شامل فرم‌های مشتری/نصب/قرارداد/لایسنس، Provisioning، Approvals، Sales، LifecycleReadiness |
| `dotnet publish Vendor/Vendor.Host` | موفق | خروجی شامل `Faranou.Vendor.Host.dll` و `wwwroot/assets`؛ هیچ فایل `.pfx/.p12/.key` و هیچ نشانگر `PRIVATE KEY` در خروجی نیست (بررسی با find/grep) |
| CI مخزن | آخرین شواهد ثبت‌شده در Issueها | .NET CI روی main (run 43269845265): 7/7 Job موفق، 1209 تست (1201 موفق، 0 شکست، 8 Skip)؛ Vendor CI پس از PR #633: 3/3 موفق. نتایج جدیدتر CI باید در هر PR جداگانه درج شود |

**نتیجهٔ Baseline:** پایهٔ Build/Test/Publish پایدار است و هیچ نقص زیرساختی Vendor-only که نیازمند PR اصلاحی فوری باشد یافت نشد. «تعداد تست‌های موفق» صرفاً با شواهد بالا گزارش می‌شود؛ تست‌های SQL Server/Windows/PKCS#11 در این محیط اجرا نشده‌اند و جای اجرای CI را نمی‌گیرند.

## ۴) ماتریس وضعیت قابلیت‌های Vendor

نمادها: **Implemented** (در main با CI)، **Gated** (در کد هست اما پیش‌فرض خاموش/fail-closed)، **InProgress** (در PR باز)، **PendingOwnerDecision**، **PendingOwnerOperations**، **Open** (Issue باز و کد کامل نیست).

### ۴.۱ چرخهٔ ثبت مشتری و Provisioning (#228)

| قابلیت | وضعیت | ملاحظه و شاهد |
|---|---|---|
| مدیریت مشتری/نصب/قرارداد/لایسنس (metadata) با مجوز سمت سرور، RowVersion و Audit | Implemented | `VendorBusinessEndpoints`، CI سبز |
| Provisioning intent نسخه‌دار v4 در دیتابیس مستقل Vendor | Implemented | `VendorProvisioningRequests`؛ رمز/hash رمز/Secret در هیچ مسیری ذخیره نمی‌شود |
| Approval طبق D-109 (تک‌اپراتور) با Permission، MFA، RowVersion، Audit، Idempotency | Implemented | PR #724 در main؛ guard قدیمی `Requester != Reviewer` حذف شده و نباید بازگردد |
| صدور فقط پس از Signer موفق، Export مجاز، Intake اعتبارسنجی‌شدهٔ ACK | Implemented | `VendorProvisioningIssuanceService`، تست‌های CI |
| Provisioning v5 با `CompanyReference` opaque | Gated | PR #679/#680/#682/#683 در main؛ Gate دوکلیدی: `Provisioning:CompanyReferenceIssuance:Enabled` پیش‌فرض خاموش و `VendorProvisioningCompanyReferenceGate.CustomerConsumerReady=false`. بازکردن Gate نیازمند تصمیم مستقل مالک است |
| Resolver لایسنس Company-scoped | Implemented (fail-closed) | بدون mapping معتبر CompanyReference با `provisioning_company_reference_mapping_required` متوقف می‌شود؛ هیچ flatten کردن entitlement به Installation |
| Readiness diagnostics «وضعیت چرخهٔ مشتری» | Implemented | PR #741 در main؛ فقط خواندن Vendor DB |
| UI فرم راه‌اندازی مشتری (مرحلهٔ ۳ مأموریت) | InProgress | PR باز #853؛ بخش ۵ |

### ۴.۲ Consumer مشتری و ACK (#235)

| قابلیت | وضعیت | ملاحظه |
|---|---|---|
| Verifier بستهٔ امضاشده، Trust Store مستقل، Claim اتمیک Nonce، Idempotent retry، Enrollment یک‌بارمصرف، Signed ACK | Implemented | PR #329 و #684/#686 در main؛ MustChangePassword=false پس از Enrollment طبق PR #358 |
| Intake ACK در Vendor، تطبیق request/nonce/hash/installation/trusted key | Implemented | PR #293/#294؛ Dual-host test در CI (166/166) |
| توزیع/Rotation مستقل Trust Key، readiness پایدار، retry/error semantics کامل، آزمون دو میزبان واقعی و Offline transfer عملیاتی | Open | #235 باز است؛ هیچ‌یک نباید در PR محدود به Vendor مخلوط شود |

### ۴.۳ Signer و Trust (#236، D-107 / D-055 / D-056)

| قابلیت | وضعیت | ملاحظه |
|---|---|---|
| Provider ویندوز CNG/Certificate Store با MachineKey غیرقابل‌استخراج، سطح `SoftwareProtected` | Implemented | PR #720 و Runbook در PR #736؛ سه کلید purpose-separated با KeyId نسخه‌دار |
| PKCS#11 یکپارچه + SoftHSM برای Dev/Staging با `AcceptSoftwareKeyRisk` صریح | Implemented | PR #359؛ Software بدون ریسک صریح در Production fail-closed است |
| Key Ceremony واقعی روی Windows Server هدف، ACL هویت سرویس، ثبت Trust Store، Rotation/Overlap، Recovery و آزمون fail-closed عملیاتی | PendingOwnerOperations | #236 باز است؛ هیچ Provider/Credential واقعی فرض نشده و نباید توسط Agent اجرا شود |

### ۴.۴ چرخهٔ تجاری لایسنس (#214، #393، D-108، D-109)

| قابلیت | وضعیت | ملاحظه |
|---|---|---|
| Maker-Checker عملیات حساس، صدور تراکنشی پاکت امضاشده با `sp_getapplock` و Sequence، rollback کامل | Implemented | PR #217..#224 و #375 در main |
| سفارش/ردیف/پرداخت چندگانه/مطالبات + UI فارسی RTL | Implemented | PR #722/#738 |
| Amendment نصب‌محور با sequence بعدی روی همان LicenseId | Implemented | PR #739؛ D-108: پرداخت مستقل از صدور |
| تحویل/ACK امضاشدهٔ Amendment و وضعیت Delivered/Applied | Implemented | PR #811/#812؛ Issue #393 بسته شد |
| ابطال آفلاین Signed Snapshot با Sequence و Anti-Rollback سمت Vendor | Implemented | snapshot + trust store در main؛ مصرف سمت مشتری در #235/#364 |
| Sync دوحالته Online/Offline (#394) | Open | Issue باز؛ مالکیت transport با Customer Deployment & Sync (D-060)؛ پروتکل موازی ممنوع |

### ۴.۵ Entitlement شرکت‌محور (#391، #401)

| قابلیت | وضعیت | ملاحظه |
|---|---|---|
| قرارداد Entitlement V2 با `CompanyReference` و `TRADE_IMPORT` | Implemented | PR #539 در main؛ #391 بسته شد |
| Candidate builderهای add-on (maxCompanies، Module/Feature/UserSeat، support/updates) | Implemented | PR #527/#558/#565 |
| Enforcement واقعی runtime مشتری (Seat/Module/Feature، fail-closed) | Open | #401 باز است؛ سمت مشتری، مستقل از Vendor |
| Company-scoped Module/Feature/UserSeat در صدور | Blocked | تا mapping معتبر CompanyReference (#392) مسدود است |

### ۴.۶ Audit و آمادگی عملیاتی (#107)

| قابلیت | وضعیت | ملاحظه |
|---|---|---|
| Hash Chain با `HashVersion`، Unique index روی `EventHash` و `PreviousHash`، preflight fail-closed | Implemented | PR #212؛ تست SQL Server در CI |
| Checkpoint canonical/versioned، `IVendorAuditCheckpointStore`، verify-before-checkpoint، startup guard Production، Health check، Development file adapter | Implemented | PR #211 + پیگیری‌های بعدی؛ Development adapter هرگز Production sink نیست |
| Production sink مستقل با credential/retention، تفکیک مجوزهای SQL، Alerting، Recovery drill | PendingOwnerDecision / PendingOwnerOperations | انتخاب مقصد (object storage immutable یا log host مستقل) تصمیم استقرار مالک است؛ هیچ Provider جعلی معرفی نشود |

### ۴.۷ UI/UX پنل Vendor

| قابلیت | وضعیت | ملاحظه |
|---|---|---|
| Design System محلی (پالت، Vazirmatn، Input/Button/Card/Status) بدون CDN | Implemented | PR #849/#850 |
| Business Lists با Pagination سمت سرور و Empty State | Implemented | `BusinessLists.tsx` |
| ProvisioningForm (تقویم شمسی، دورهٔ مالی، زیرسیستم‌ها) | Implemented / InProgress | ادغام‌شدهٔ «۱ از ۳» در main (`6ee9c886`)؛ «۲ از ۳» در PR باز #853 |
| داشبورد overview | ناقص (کارت‌های استاتیک) | کارت‌های وضعیت قابلیت بدون دادهٔ واقعی؛ مرحلهٔ ۴ مأموریت — بخش ۶.۱ |
| ویزارد راه‌اندازی مشتری ۸ مرحله‌ای، پروفایل کامل مشتری D-127، Session Idle Timeout D-126، شماره‌گذاری خودکار CUS/INS/LIC | InProgress | PR باز #853 (شامل Migration `VendorCustomerSetupWizard` و endpointها و تست‌ها) |

## ۵) PRهای باز و خط تلاقی تغییرات

| PR | موضوع | ارزیابی |
|---|---|---|
| **#853** (باز، Draft نیست) | بازطراحی فرم راه‌اندازی مشتری «۲ از ۳»؛ در عمل شامل: پروفایل کامل مشتری/نصب/قرارداد (D-127)، `VendorCustomerSetup` + Migration، شماره‌گذاری خودکار، Session policy (D-126)، RefreshSignIn، VendorUniqueConflictLog با کاهش لاگ EF، تغییرات `App.tsx`/`BusinessLists`/فرم‌ها/`Program.cs`/`VendorDbContext` | مهم‌ترین کار در جریان؛ **هیچ Stage دیگری از مأموریت نباید در همین فایل‌ها موازی کار کند** (تداخل مستقیم با Phases 2/3/5). Base آن (`756a18da`) قدیمی‌تر از main فعلی است و در merge نهایی نیاز به Rebase/هماهنگی دارد |
| #846 / #847 (Dependabot) | Bump `Microsoft.EntityFrameworkCore.Tools` و `Microsoft.Extensions.Hosting.WindowsServices` به `11.0.0` | ارتقای Major؛ باید فقط با تصمیم مالک و هم‌راستا با `Directory.Packages.props` (خط EF Core 10.0.x) بررسی شود؛ Agentها دلسپارند |

**نتیجه:** تا merge شدن #853، امن‌ترین مسیر برای مراحل بعدی، کارهای مستندات‌محور و کارهای فایل‌های جدیدِ مستقل از فایل‌های تغییر یافتهٔ #853 است.

## ۶) نقشهٔ اجرای مرحله‌های بعدی مأموریت

هر مرحله شاخهٔ مستقل از `main` می‌گیرد؛ برای مراحل وابسته به #853، پس از merge آن، Branch جدید از `main` به‌روز گرفته می‌شود. هیچ PR به‌طور خودسرانه Merge نمی‌شود.

### ۶.۱ مرحلهٔ ۴ مأموریت — داشبورد داده‌واقعی (پیشنهاد مشخص، آمادهٔ اجرا پس از #853)

- **Backend:** endpoint فقط‌خواندنی `GET /api/vendor/metrics/overview` در فایل جدید `VendorMetricsEndpoints.cs` با مجوز `vendor.customers.read` و بدون Cache شخصی؛ محاسبه از Vendor DB با `AsNoTracking`:
  - تعداد مشتریان و نصب‌های Active؛ لایسنس‌های منقضی و در آستانهٔ انقضا (پنجرهٔ ۳۰ روز)؛ Provisioning در `AwaitingSigner`/`PendingDelivery` و `Failed`؛ Amendmentهای `Delivered` بدون Applied؛ پرداخت‌های `Recorded` در انتظار تصمیم؛ Approvalهای Pending؛ زمان آخرین `VendorAuditEvent` به‌عنوان proxy سلامت Audit.
  - هیچ دادهٔ حساس، متن Payload، هش یا شناسهٔ ملی در پاسخ نیست؛ فقط شمارنده و زمان.
- **UI:** جایگزینی کارت‌های استاتیک overview در `App.tsx` با همین داده‌ها به‌همراه حالت‌های Loading/Error/Empty و اعداد فارسی؛ بدون نمودار تزئینی.
- **تست:** HTTP Integration (401 ناشناس؛ 200 با دادهٔ واقعی روی SQL Server در CI؛ بدون DB پاسخ fail-closed) + تست Vitest حالت‌های Loading/Error/Empty.
- **چرا فعلاً اجرا نمی‌شود:** تغییر `App.tsx` با PR باز #853 تداخل می‌کند. پس از merge #853 همین طراحی در یک PR مستقل اجرا می‌شود.
- **معیار پذیرش:** همهٔ اعداد نمایش‌داده‌شده از Query واقعی Vendor DB می‌آیند؛ در نبود داده، Empty State صادقانه؛ در نبود مجوز، بخش‌ها پنهان/403؛ CI شامل تست SQL Server سبز.

### ۶.۲ مرحلهٔ ۱۰ مأموریت — سند تفکیک مجوزهای SQL و Runbook Audit (فقط مستندات، بدون تداخل)

- افزودن سند عملیاتی `docs/runbooks/vendor-audit-sql-permissions.md`: جدول SQL runtime principal بدون UPDATE/DELETE روی `VendorAuditEvents`، Migration principal جدا، اسکریپت پیشنهادی `GRANT/DENY` با توضیح، رویهٔ Alert روی شکست verify/checkpoint و گام‌های Recovery drill.
- هیچ Provider یا Credential فرض نمی‌شود؛ فقط قرارداد عملیاتی آمادهٔ اجرای مالک.
- **معیار پذیرش:** بازبینی مالک؛ بدون تغییر کد/Schema؛ سازگار با startup guard موجود.

### ۶.۳ مراحل مسدود یا متعلق به مسیرهای دیگر (قابل شروع توسط Agent نیستند از این PR)

| مورد | Blocker | محل پیگیری |
|---|---|---|
| بازکردن Gate صدور v5 و فعال‌سازی Provisioning CompanyReference | تصمیم مالک + آمادگی consumer مشتری | #228/#392 |
| اجرای Migration `AddCompanySetupRecords` و Bootstrap TenantOwner روی Staging واقعی | اجرای کنترل‌شدهٔ مالک | #392، D-110 |
| Key Ceremony، ACL، Trust Store، Rotation، Recovery روی Windows Server هدف | عملیات مالک | #236 |
| انتخاب و اتصال Production Audit Sink با credential مستقل | تصمیم استقرار مالک | #107 |
| توزیع/Rotation Trust Key، readiness پایدار consumer، آزمون دو میزبان واقعی، Offline transfer | عملیات مشتری/مالک | #235 |
| توزیع Online/Offline sync مدل کامل (#394) | Issue باز؛ مالکیت transport مشترک | #394 |
| First-run gate و Activation Wizard مشتری (#396) | سمت مشتری؛ مستقل از Vendor | #396 |
| Enforcement Entitlement Trade (#401) | سمت مشتری | #401 |
| CustomerNumber قابل ویرایش در Vendor (ریسک ثبت‌شدهٔ `PROJECT_STATUS`) | سیاست اصلاح نیازمند تصمیم مالک | #228 |

## ۷) معیار پذیرش مرحله‌های باقی‌مانده (چک‌لیست اجرایی)

1. هر PR: شاخهٔ مستقل، تغییر محدود، Build/Test/Publish سبز در CI، مستندات و WORK_LOG هماهنگ، بدون Merge خودسرانه.
2. هیچ تستی Skip/Disable یا تضعیف نمی‌شود؛ برای سبز شدن CI، فقط با ریشه‌یابی مستندشده.
3. UI جدید: RTL کامل، حالت‌های Loading/Empty/Error/Success، Validation سمت سرور محور، استفاده از کامپوننت‌های مشترک، بدون Asset بیرونی.
4. امنیت: Authorization سمت سرور، Antiforgery برای تغییرات، Rate Limit، Audit تراکنشی، بدون افشای دادهٔ حساس در پاسخ/Log.
5. دیتابیس: هر تغییر Schema فقط با Migration افزایشی + Snapshot هماهنگ + guard `has-pending-model-changes` سبز؛ Migration مشتری هرگز در PR Vendor مخلوط نمی‌شود.
6. Codex/Agentها ادعای «Verified» بدون اجرای واقعی نمی‌نویسند؛ نتایج CI واقعی ارجاع می‌شود.

## ۸) هشدارهای Build و تصمیم مربوطه

- `CA1861` در فایل‌های Migration تولیدشدهٔ EF و `IDE0011` در `Licensing.Contracts/StructuralValidation.cs`/`TrustedPublicKey.cs` بررسی شد؛ حذف هشدار نیازمند ویرایش فایل‌های تولیدشدهٔ EF یا فایل قرارداد مشترک با Customer است. طبق AGENTS.md تغییر بی‌دلیل قراردادهای عمومی ممنوع است؛ این هشدارها «مستند» می‌مانند و در بازبینی نگهداری `Licensing.Contracts` با تصمیم مالک باید یک‌جا حل شوند. هیچ هشدار جدیدی توسط این مأموریت اضافه نشده است.

## ۹) محدودیت‌های محیط این ممیزی (شفاف‌سازی)

- Docker/SQL Server، Windows، SoftHSM/PKCS#11 Token و Windows Server در این محیط موجود نیست؛ تست‌های وابسته اجرا نشدند و به CI واگذار شدند.
- `dotnet ef migrations add` به‌صورت CLI محلی اجرا نشد؛ فقط guard CI (`has-pending-model-changes`) مرجع مدل است.
- هیچ Secret، Token، Connection String واقعی یا کلید خصوصی ساخته/دریافت/ثبت نشد؛ توکن GitHub کاربر فقط برای فراخوانی API استفاده شد و در هیچ فایلی ذخیره نشد.

## ۱۰) وضعیت‌های عملیاتی که نباید «تکمیل‌شده» فرض شوند

طبق تفکیک «تکمیل کدنویسی» از «Production Readiness»، این موارد Operational Pending هستند تا شواهد واقعی ارائه شود:

1. نصب و اجرای عملیاتی Vendor روی Windows Server (شامل Native Windows Service در #787).
2. Key Ceremony و آزمون fail-closed واقعی Signer.
3. اتصال Audit Sink مستقل و Recovery drill.
4. اجرای Migrationهای مشتری روی دیتابیس واقعی/Staging و Bootstrap مدیر Dedicated/Offline.
5. آزمون دو میزبان واقعی (Vendor/Customer جدا) با شبکهٔ واقعی.
