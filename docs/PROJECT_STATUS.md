## هسته مستقل AI و قراردادهای فاز ۱ — Issue #1084 — 2026-12-30

- **وضعیت کد:** `Implemented` در شاخه `arena/12653b05-accounting`: قراردادهای provider-neutral، registry/resolution، Host Connector، Tool Catalog/Executor، External API boundary، Form Context، Options و Fake-based contract tests در `Modules/AI/AI.Core` و `tests/Template.Tests/AI` افزوده شده‌اند؛ validation، fiscal-period scope، immutable registration snapshots و bounded cancellation نیز سخت‌گیری شده‌اند.
- **وضعیت تأیید:** `.NET CI` روی commit `c2d00c1` موفق است — [run `52714752474`](https://github.com/hamidreza1394/Accounting/actions/runs/52714752474)، شامل Build، هر دو Test shard، Publish، Windows Publish، E2E و skipped-test identity gate. `dotnet restore/build/test` محلی در sandbox اجرا نشده است زیرا .NET 10 SDK در دسترس نیست؛ شواهد سبز فقط به runner میزبانی‌شده محدود است.
- **مرزها:** هیچ Provider SDK، real external call، UI، endpoint، Migration، table یا مالی write افزوده نشده است. Tenant/Company/Period/User/permissions فقط از Host معتبر resolve می‌شوند و External API فقط connection/operation allowlist دارد.
- **مستندات:** [AI_INTEGRATION_ENGINE.md](AI_INTEGRATION_ENGINE.md) و [handoff Issue #1084](handoffs/ISSUE-1084-universal-ai-phase1.md).

## وضعیت پس از ادغام حذف Development License Bypass — 2026-12-19

مبنای این Snapshot: `main@76bc18ca1441b3c2a46c607752f715613d106dd1` (Merge PR #996).

- **Development License Bypass:** حذف‌شده و در main ادغام شده است. سرویس/ثبت DI، معافیت مسیر Trade در Runtime Gate، early-return فعال‌سازی ماژول، فیلد API، بنر UI و کلید تنظیم Development حذف شده‌اند. تست Regression، کلید قدیمی را عمداً به‌عنوان ورودی بی‌اثر نگه می‌دارد.
- **CI پس از Merge روی HEAD فعلی main:** Semgrep موفق (run `50459677420`)، Customer Key Protection Windows Checks موفق (run `50459677373`)، .NET CI ناموفق (run `50459677563`). Vendor CI به‌علت path filter روی این SHA اجرا نشده؛ بنابراین برای این SHA نتیجه Vendor CI نداریم.
- **شکست .NET CI:** Job `e2e`، مرحلهٔ `Check that both server variants start`. assertion مربوط به اعمال واقعی offline-revocation snapshot پاسخ 503 با `offline_revocation_state_unavailable` دریافت کرد. لاگ، شکست read در TPM-backed rollback anchor را با `OfflineRevocationRollbackAnchorUnavailableException` و inner `TpmException` ثبت می‌کند. مسیر fail-closed عمل کرده است؛ علت دقیق سطح TPM هنوز نیازمند بررسی مستقل است.
- **مرز دامنه:** این شکست در Customer runtime/TPM است؛ در PR مخصوص Vendor اصلاح نمی‌شود. هیچ تغییر `Server/**`، Customer consumer یا Migration مشتری در این Snapshot انجام نشده است.
- **وضعیت آمادگی:** حذف bypass در main ادغام شده، اما به‌دلیل شکست E2E و نبود شواهد Vendor CI روی این SHA، تکمیل CI پس از Merge و آمادگی انتشار سراسری تأیید نمی‌شود.
- گزارش تفصیلی: [تحویل بازبینی پس از PR #996](handoffs/ISSUE-UNNUMBERED-development-license-bypass-removal.md).

## تنظیمات انبار، کالا و ویژگی — 2026-12-23

D-155 `Accepted`؛ فرم تنظیمات `Implemented`. E2E این فرم اجرا نشده و Migration روی هیچ دیتابیس مشتری اعمال نشده است. تعریف کالا، ترکیب‌ها، انبار، مرکز نگهداری و انتقال دوره `NotImplemented` است.

## مالکیت Tenant/Company در داده‌های پایهٔ Trade — 2026-12-08

`Implemented` (D-140، PR #924). بخش‌های قدیمی‌تر این سند که Trade را فقط دارای `TenantId` می‌دانند تاریخی‌اند.

## Snapshot تازه Operational Commands — 2026-12-04 (شاخهٔ `arena/338e01db-accounting`، همگام با `main@b4acb3f756707e9d5afa47fe0a582860fb59619a` شامل PR #887 و #888)

- **تکمیل مراحل ۱ تا ۷ سامانه فرمان‌های عملیاتی Vendor/Customer (`Implemented`، **Merged — PR #889، CI green**):**
  1. **مرحله ۱ (همپوشانی دامنه):** `VendorOperationalCommandRules.ScopesOverlap` و `ClassifyOverlapError` + قفل هم‌زمانی SQL Server و ماتریس ۵حالته همپوشانی.
  2. **مرحله ۲ (مصرف‌کننده و اجرای واقعی مشتری):** گسترش افزایشی `VendorOperationalCommandInbox` (`20261204160000_AddVendorOperationalCommandExecutionAndAck`)، اجرای واقعی قفل/رفع قفل (`ExecuteCommands`)، اعمال سرورمحور در `LicenseRuntimeGateMiddleware` با رعایت کامل D-026 (بدون حذف داده)، D-098 (مسدودسازی ورود Cloud با حفظ مسیرهای بازیابی) و D-099 (عدم قفل بر اثر تغییر سخت‌افزار).
  3. **مرحله ۳ (قرارداد و تولید ACK v2):** `VendorCommandAcknowledgementV2` + `TryValidateAndVerifyAnyVersion` سازگار با v1، تولید و خودراستی‌آزمایی رسید سمت مشتری (`CustomerVendorCommandAcknowledgementSigner`) و مسیرهای `GET /api/v1/licensing/vendor-commands/status` و `/acknowledgement`.
  4. **مرحله ۴ (پردازش ACK فروشنده):** Migration افزایشی `20261204150000_VendorOperationalCommandAcknowledgement`، سرویس `VendorOperationalCommandAcknowledgementService` (راستی‌آزمایی امضا و Trust Store مقید به نصب پیش از Idempotency، ضدتکرار `AcknowledgementId`، بازگشت امن از `Failed` به `Applied` و حفظ Audit)، مسیرهای M2M و Import آفلاین و Audit Viewer.
  5. **مرحله ۵ (UI فروشنده و مشتری):** داشبورد KPI، گزارش‌های نصب/شرکت/خطا، فیلتر/مرتب‌سازی، Import رسید آفلاین و Audit در `VendorOperationalCommands.tsx` (۳۲۶/۳۲۶ آزمون موفق + Build) و صفحهٔ مشتری `/licensing/operational-commands` (`OperationalCommandsPage.tsx`، آزمون + Build + `check:offline` موفق).
  6. **مرحله ۶ (آزمون دو میزبان واقعی SQL Server):** پوشش کامل ۲۲ سناریو در `VendorCustomerOperationalCommandsDualHostE2ETests.cs`.
  7. **مرحله ۷ (ممیزی امنیتی و کیفیت):** محدودسازی ایزوله‌سازی نصب در endpointهای status/acknowledgement مشتری، حفظ دسترسی `/licensing/operational-commands` در حالت قفل Cloud (D-098)، گارد دفاع‌در‌عمق رد رسید `Applied` با زمان اتمام پس از `ExpiresAtUtc` سمت Vendor، و همگام‌سازی زنجیرهٔ Migration مشتری پس از `20261204120000_SeedTradeBusinessProfilePermissions` (#888). جزئیات در [Handoff مراحل ۱ تا ۷](handoffs/ISSUE-UNNUMBERED-vendor-operational-commands-stages1-7-2026-12-04.md).

---

## Snapshot تازه Vendor — 2026-12-04 (PR #887 ادغام‌شده در `main@903bec9251893064c5d3e7668bd7b4729f37fe67`)

- **فاز ۱ صدور و مدیریت فرمان‌های عملیاتی فروشنده (`Implemented`، **Merged — PR #887، CI green**):** پیاده‌سازی کامل سمت Vendor بر اساس قرارداد D-131/D-134 بدون تغییر `Server/**`: جداول افزایشی `VendorOperationalCommands` و `VendorOperationalCommandHistories` (Migration `20261204120000_VendorOperationalCommands`)، مرز امضای اختصاصی Fail-Closed (`IOperationalCommandSigningProvider` + `OperationalCommandSigningTrustStore` در `OperationalCommandSigningTrust:Keys`)، مجوزهای `vendor.operational-commands.read`/`issue` و ارزیابی مالکیت منبع، سرویس صدور با قفل ترتیب نصب (`SERIALIZABLE` + `sp_getapplock`)، جلوگیری از تداخل/تکرار فرمان باز، خروجی آفلاین با بررسی یکپارچگی و زنجیرهٔ Audit، و صفحهٔ مستقل فارسی RTL (`VendorOperationalCommands.tsx`). دانلود یا «تحویل‌شده» هرگز ادعای `Applied` سمت مشتری ندارد. جزئیات در [قرارداد API](api/VENDOR_OPERATIONAL_COMMANDS_API.md) و [Handoff فاز ۱](handoffs/ISSUE-UNNUMBERED-vendor-operational-commands-phase1-2026-12-04.md).
- **راستی‌آزمایی محلی:** `Vendor.Web` (`npm run typecheck`، `npm test` با ۳۲۵/۳۲۵ آزمون موفق، `npm run build` با بودجهٔ gzip JS=94.5KB / CSS=16.1KB) و `scripts/check_static_assets.py` سبز شدند؛ Build/Test .NET و آزمون‌های SQL Server در `Vendor CI` اجرا و راستی‌آزمایی می‌شوند.

---

## Snapshot تازه — Issue #982 Operational Readiness (2026-12-15، `arena/91a58b30-accounting`، base `main@a54719ab`)

مأموریت #982 آمادگی عملیاتی و فعال‌سازی کنترل‌شدهٔ چرخهٔ قفل/بازگشایی Vendor↔Customer است (نه بازپیاده‌سازی مراحل ۱–۷). PR #889 مبنای ادغام‌شده است؛ این تحویل دو شکاف دسترسی (شرکت قفل‌شده و sign-in مسیر Recovery) را اصلاح و یک ناسازگاری binding در ACK دارای License را برطرف کرده، پوشش تستی افزوده و Runbook/مستندات عملیاتی را تکمیل می‌کند.

- **Code Complete ✅ Hosted CI روی commit کامل اصلاحات `d9dc5ff21c235d882fa2204ea528091fe10f5eca`:** ۱۹ check موفق؛ job اختیاری `tpm-device-adapter` skipped؛ CodeRabbit و Graphify neutral؛ E2E هر ۴۹ تست مرورگر را گذراند: [Vendor CI](https://github.com/hamidreza1394/Accounting/actions/runs/49525966691)، [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/49525966671)، [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/49525966936)، [CodeQL](https://github.com/hamidreza1394/Accounting/runs/152477771913)، [Semgrep OSS](https://github.com/hamidreza1394/Accounting/runs/152477994075). کد و regression tests روی SHA `7949c46cfc6396da4dcb4cc26a88b01a1c421cf2` نیز CI را گذرانده‌اند. E2E در اجرای اول روی `c91cf6f`، ۱۱ شکست از ۴۹ داشت؛ retry روی همان SHA هر ۴۹ را گذراند و هیچ منبعی بین دو تلاش تغییر نکرد. این شواهد CI است، نه Staging؛ اجرای محلی .NET/SQL انجام نشده است.
- PR #983 آمادهٔ بازبینی است. CodeRabbit در 10:51 UTC روی `23ae6a1` یک review با وضعیت `COMMENTED` (یک یافتهٔ Major و سه Minor مستنداتی) ثبت کرد؛ این تأیید/تصمیم رسمی نیست. یافته‌ها بررسی و در commit docs-only `d9dc5ff` اصلاح شدند. تأیید انسانی، reviewer request یا formal review decision ثبت نشده است. تغییر وضعیت/گزارش جاری پس از CI، فقط سابقه و نتیجه را ثبت می‌کند.
- **Staging Verified ⚠️ Not Run — Infrastructure unavailable:** اجرای واقعی دو میزبان/دو SQL Server مستقل در این sandbox ممکن نبود (بدون .NET 10 SDK، Windows Server و SQL Server pair). Runbook کامل در `VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md` آماده است؛ CI با Staging اشتباه گرفته نشده است.
- **Production Ready ⚠️ Not Run — owner action pending:** Key Ceremony، Trust/Identity در محیط هدف، backup/restore و تأیید مالک انجام نشده؛ هیچ فرمانی روی مشتری Production اجرا نشده و هیچ switch Production تغییر نکرده است.
- **اصلاحات کد:** middleware قفل شرکت دیگر برای Infrastructure به‌صورت کلی bypass نمی‌شود؛ `AuthenticationService` اکنون پس از راستی‌آزمایی رمز حساب Infrastructure و پیش از ثبت audit موفق، callback سیاست ورود را نیز اجرا می‌کند. بنابراین sign-in هنگام قفل نصب فقط با account-kind تأییدشدهٔ Infrastructure و query و فرم دقیق `/licensing/operational-commands` مجاز است. در ACK v2، Vendor اکنون `LicenseId` را با GUID موجود در command امضاشده می‌سنجد (نه `LicenseNumber` نمایشی که به Customer ارسال نمی‌شود). شرکت عادی و مقصدهای دیگر پیش از ساخت نشست رد می‌شوند؛ Recovery و Licensing endpointها path-scoped باقی‌اند.
- **پوشش پذیرش:** تست SQL برای #24 (offline ACK import با CSRF/signature/replay) و #26 (Service/DbContext تازه؛ پایداری DB، نه restart واقعی)؛ تست company gate برای #5/#7/#8/#9 و منع bypass Infrastructure؛ تست Login برای #11/#12. Restart واقعی و سناریوی دو میزبان در Staging همچنان Not Run است.
- **ماتریس/API/Runbook:** `VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md` (کلیدهای واقعی، پیش‌فرض‌ها، مرزهای CNG/PKCS#11، fail-closed، rotation/revocation، switch-off که enforcement را قطع می‌کند؛ تفاوت record-only `Validated` با license binding که فقط در execution بررسی می‌شود)، `api/VENDOR_COMMAND_APPLY_API.md` (رفتار دو سوئیچ، پاسخ‌ها، state و error codeها)، و `VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md` (key ceremony و restart Vendor پس از تغییر ACK trust، معنای جداگانهٔ `state`/`applied` در دو پاسخ، error codeهای کامل، safe staging Unlock smoke، مسیرهای آنلاین/آفلاین، recovery/rollback؛ بدون فرمان Production).
- **حدود enforcement:** مسیرهای معمول HTTP از middlewareهای موجود عبور می‌کنند؛ hosted service نویسندهٔ حسابداری یافت نشد. قفل در SQL trigger/SaveChanges interceptor پیاده نشده؛ SQL مستقیم/ETL دارای دسترسی privileged خارج از مرز HTTP است و طبق Runbook باید با محدودیت credential ممنوع بماند.
- **Migrationها:** هر دو زنجیره و snapshot بررسی شد؛ هیچ `Down` مخرب روی دیتابیس دارای داده اجرا نشد؛ ACK migrationها rollback مخرب evidence/schema دارند و فقط backup restore پس از export شواهد مجاز است.
- **Handoff نهایی:** `handoffs/ISSUE-982-vendor-operational-commands-readiness-2026-12-15.md`.

---

## Snapshot تازه Vendor — 2026-12-01 (مبنای `main@8e3368713bde164c3bbf906cb6aed8def1ede8e5`)

- **main و GitHub Actions:** روی SHA فعلی main تعداد **۲۰/۲۰ Check Run موفق** است: Vendor CI چهار Check، .NET CI هفت Check، Semgrep یک Check، Push on main/CodeQL چهار Check و Scheduled analysis چهار Check. هیچ Check معوق یا ناموفق روی این SHA وجود ندارد. [Vendor CI](https://github.com/hamidreza1394/Accounting/actions/runs/46497937164) · [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/46497937189) · [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/46497937182) · [Push on main](https://github.com/hamidreza1394/Accounting/actions/runs/46497936821) · [Scheduled](https://github.com/hamidreza1394/Accounting/actions/runs/46514271845)
- **PRهای مرجع:** #281، #282 و #284 بسته و ادغام‌شده‌اند. CI پس از Merge روی SHAهای واقعی به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ موفق است؛ ترتیب Authorization پیش از RowVersion/Status در #284 در main است.
- **فرم Provisioning مشتری:** زنجیرهٔ #852 → #853 → #854 باز و stacked است. روی HEAD فعلی #852 هر ۲۱ Check Run، و روی #853 و #854 هرکدام ۱۵ Check Run موفق‌اند. با وجود CI سبز، #852 شش review thread حل‌نشدهٔ CodeRabbit دارد: خطاهای inline سه Select، ارتباط خطای checkbox، بستن/غیرفعال‌کردن تقویم هنگام busy، کنترل U+0080–U+009F در عنوان دوره، سازگاری quoted email با validator سرور، و حفظ انتخاب زیرسیستم پس از refresh ناموفق. Graphify نیز از بین رفتن draft فرم هنگام رفتن از میان‌بر نصب به بخش Installations را گزارش کرده و با ساختار فعلی unmount شدن `BusinessLists` تأیید می‌شود. PRهای #853 و #854 تا اصلاح #852 نباید Merge شوند.
- **Dependabot:** #846 از ۱۵ Check Run، ۱۳ success، یک neutral مربوط به CodeQL و یک skipped مربوط به CodeRabbit دارد؛ اما فقط EF Tools را به 11.0.0 برده و بقیهٔ EF Core را روی 10.0.15 گذاشته است؛ با قاعدهٔ یک‌خط نسخهٔ EF Core سازگار نیست. #847 سه Check از ۱۵ را در Linux/Windows publish و E2E شکست داده؛ علت ریشه‌ای، خروج DLLهای transitive جدید از allow-list انتشار مشتری در گارد G2 است. هیچ‌یک نباید در وضعیت فعلی Merge شوند.
- **#228 / #235 / #392:** سفارش، پرداخت، مطالبات و Amendment در main هستند؛ Vendor-side تحویل/ACK نیز قبلاً ادغام شده است. فرم جدید هنوز در PR stack است. Gate صدور Provisioning v5 همچنان fail-closed و خاموش است (`CustomerConsumerReady=false` و `Provisioning:CompanyReferenceIssuance:Enabled=false`). نگاشت CompanyReference و Migration مشتری در #392 و trust distribution/consumer/ACK و آزمون عملیاتی دو میزبان در #235 مستقل باقی می‌مانند.
- **#236 / #214:** Windows CNG/Certificate Store با SoftwareProtected برای signer مرکزی طبق D-107 در کد است؛ Key Ceremony، ACL هویت سرویس، Trust Store، rotation/overlap و recovery روی Windows Server هدف هنوز عملیاتی Verified نیستند. طبق D-109 self-approval اپراتور مجاز در Vendor v1 پذیرفته است؛ Permission، MFA، RowVersion، Audit و fail-closed پابرجا هستند.
- **#107:** قرارداد checkpoint، verify-before-checkpoint و Development/Test file store در main هستند؛ sink مستقل Production با failure domain و هویت/credential جدا، immutability/retention، alerting و recovery drill هنوز انتخاب و provision نشده است.
- **مرز امنیتی:** هیچ Customer consumer، `Server/**` یا Customer DB migration در PRهای Vendor فرم وارد نشده است؛ هیچ private key یا secret عملیاتی ثبت نشده است.

## Trade — طرح پیشنهادی عملیات بندری و لجستیک (2026-12-01، Issue #855)
- **تعیین تکلیف تکمیلی (2026-12-01):** تصمیم‌های محصول درباره اولویت تعرفه اختصاصی، نگاشت HS، کالای اساسی، روزشماری، ارز/گردکردن، Maker-Checker، اتصال Shipment و مالکیت کاتالوگ بنادر در §16 سند طراحی ثبت شد. فقط ابهام‌های مقرراتی نیازمند مرجع رسمی باقی‌اند: تفسیر ۲۰۰٪، inventory و اعتبار ۱۶ صفحه تعرفه‌های جدید، فهرست کالای اساسی و قواعدی که متن تعرفه صریحاً تعیین نکرده است. تا آن زمان Ruleهای مبهم Published نمی‌شوند.


- سند طراحی: `docs/PORT_OPERATIONS_LOGISTICS_DESIGN.md`؛ handoff: `docs/handoffs/ISSUE-855-port-operations-logistics-design.md`.
- وضعیت: `Proposed` و فقط مستندات. هیچ Entity پایدار، EF mapping، Migration، Schema، API یا UI عملیاتی ایجاد نشده است.
- تصمیم مالک: پوشش تمام بنادر با تفکیک شمال/جنوب/مناطق ویژه؛ محاسبه تعرفه و ثبت صورتحساب واقعی؛ تعرفه رسمی به‌علاوه تعرفه اختصاصی Company.
- نتیجه ممیزی: Trade foundation و مدل‌های Domain خالص پرونده/Proforma وجود دارند؛ عملیات بندری و هزینه‌ها Persistence/API/UI ندارند. گیت Tenant/Company طبق D-120/D-121/S3-0 و entitlement fail-closed پیش‌نیاز پیاده‌سازی عملیاتی هستند.
- ابهام مقرراتی: نامه ۱۴۰۴/۱۲/۲۷ عبارت «به میزان ۲۰۰٪ جدول فوق افزایش می‌یابد» را دارد؛ تفسیر اجرایی تا تأیید مرجع تعرفه باز است. نرخ تجهیزات نامه ۱۴۰۵/۰۱/۱۸ محدود به منطقه ویژه اقتصادی بندر نوشهر است.
- این طرح هیچ تصمیم باز را Accepted نمی‌کند و مجوز شروع S2/Persistence/Migration نیست.

---

## Snapshot تازه Vendor — 2026-11-30 (مبنای `main@b25d41bb04d3c3d9196935c3d3b6a3fa0dd4f915`؛ PR #839 در حال بررسی)

- **main و GitHub Actions:** چهار Workflow روی SHA فعلی main تکمیل و موفق‌اند؛ مجموع **۱۶/۱۶ Check Run**: [.NET CI #46349493190](https://github.com/hamidreza1394/Accounting/actions/runs/46349493190) (۷ Job)، [Vendor CI #46349493214](https://github.com/hamidreza1394/Accounting/actions/runs/46349493214) (۴ Job)، [Semgrep #46349493226](https://github.com/hamidreza1394/Accounting/actions/runs/46349493226) (۱ Job) و [Push on main/CodeQL #46349493434](https://github.com/hamidreza1394/Accounting/actions/runs/46349493434) (۴ تحلیل). هیچ check معلق یا ناموفق روی این SHA نیست.
- **PRهای مرجع:** #281، #282 و #284 ادغام شده‌اند؛ Check Runهای merge SHAهای واقعی به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ موفق‌اند. #282 صریحاً پس از Merge تأیید شد. ترتیب Authorization پیش از RowVersion/Status در #284 برقرار است؛ self-approval اپراتور مجاز طبق D-109 پذیرفته است.
- **زنجیره Amendment ACK:** PR #811 با merge SHA `372b43782317a0bb846d68bf9d7c6b73ee160868` در main است؛ روی همان SHA یک Check Run از ۱۶ شکست خورد. log آن failure در تست UI ماژول Trade، `ProductsPage.test.tsx`، نشان می‌دهد آزمون انتظار یک GET داشت ولی دو GET مشاهده کرد؛ این شکست خارج از Vendor است. CI پس از Merge در PR #812 (۱۶/۱۶)، #813 (۱۶/۱۶) و #815 (۱۶/۱۶) موفق شد و کدهای Amendment ACK اکنون در main هستند. PR #821 فقط شاخهٔ کاری #815 را به‌روز کرد و merge commit آن به‌تنهایی روی main نیست. PR #838 نیز با merge SHA فعلی و ۱۶/۱۶ Check Run موفق در main است.
- **PRهای باز:** [#839](https://github.com/hamidreza1394/Accounting/pull/839) تنها PR جاری Vendor است. #837 به Trade تعلق دارد و در این مأموریت تغییر داده نمی‌شود.
- **#228 / #235 / #392:** سفارش، پرداخت، مطالبات و Amendment نصب‌محور در #722/#738/#739 و تحویل/ACK سمت Vendor در #811/#812 وارد main شده‌اند؛ Issue #393 بسته است. Provisioning v5 همچنان fail-closed و خاموش است (`CustomerConsumerReady=false` و `Provisioning:CompanyReferenceIssuance:Enabled` پیش‌فرض خاموش). CompanyReference mapping و اجرای Migration مشتری در #392 و consumer/ACK، trust distribution و آزمون عملیاتی دو میزبان در #235 مستقل باقی می‌مانند.
- **یافتهٔ امنیتی جدید در PR #839:** مسیر Provisioning ACK فقط KeyId فعال را resolve می‌کرد و key-to-installation scope نداشت؛ Amendment ACK فقط CustomerReference را scope می‌کرد و برای چند Installation یک Customer کافی نبود. PR #839 این دو مسیر را به زوج دقیق `(CustomerReference, InstallationCode)` در `AllowedInstallations[]` مقید می‌کند و همهٔ پاسخ‌های Provisioning ACK را no-store می‌کند. PR هنوز باز است؛ CI نهایی و SQL Server tests pending هستند و Verified/merged محسوب نمی‌شود.
- **#236 / #214:** signer مرکزی Windows CNG/Certificate Store و SoftwareProtected طبق D-107 در کد هستند؛ Key Ceremony واقعی، ACL هویت سرویس، Trust Store عملیاتی، rotation/overlap و recovery روی Windows Server هدف هنوز Operationally Verified نیستند. شرط دو اپراتور متفاوت برای Vendor V1 طبق D-109 منسوخ است؛ Permission، MFA، RowVersion و Audit پابرجا هستند. revocation آفلاین و ضدبازگشت همچنان به آزمون و عملیات مستقل نیاز دارد.
- **#107:** قرارداد checkpoint و file store مخصوص Development/Test موجودند؛ sink مستقل Production با failure domain و identity جدا، retention/immutability، alerting و recovery drill هنوز انتخاب و provision نشده است.
- **#768:** setup محلی و مسیر Windows Service در کد/CI هستند؛ نصب واقعی سرویس، هویت‌های مستقل، ACL، Secret Store، مجوز SQL و آزمون Staging/دو میزبان انجام نشده است. Issue باز می‌ماند.
- **مرز امنیتی:** PR #839 فقط Vendor Host، تست‌های Vendor و مستندات را تغییر می‌دهد؛ هیچ `Server/**`، Customer consumer/schema/Migration یا secret قابل استفاده مجدد در آن نیست.

---

## Snapshot تازه Vendor — 2026-11-29 (مبنای `main@0766208fa663c09e745d45abc372d0a5033eb5ea`؛ پس از Merge PR #810)

- **main و GitHub Actions:** SHA فعلی main برابر `0766208fa663c09e745d45abc372d0a5033eb5ea` است (merge PR #810 در 2026-11-28T15:47Z). سه Workflow روی همین SHA موفق‌اند و مجموع Check Runها **۱۶/۱۶ `success`، صفر معلق** است: .NET CI، Push on main/CodeQL و Semgrep. هر دو CodeRabbit threadهای PR #810 Resolve شده‌اند و Issueهای #802 و #809 بسته‌اند.
- **تست مستقل state صفحه Setup (بازبینی پس از Merge):** اجرای مجدد محلی روی Node v24.22.3 با محتوای main: `node --check` برای setup.js و setup-state.mjs موفق و `node --test tests/vendor-ui/setup-state.test.mjs` با **۱۶/۱۶ موفق، صفر شکست/Skip**.
- **PR جاری:** پیاده‌سازی Vendor-side قرارداد S-B برای رهگیری تحویل و ACK امضاشدهٔ Amendment (Issue #393) در شاخهٔ مستقل آمادهٔ PR است: Migration additive ده ستون روی `VendorLicenseAmendmentRequest`، مهر `IssuedSequence` در صدور، سرویس تحویل با اثبات یکپارچگی پاکت و nonce اختصاصی، Endpoint M2M ACK با validator/trust store موجود، قواعد خالص و ۱۷ تست جدید. اجرای محلی کامل Vendor.Host.Tests با محیط CI-معادل: **۶۶۹ تست، ۵۵۱ موفق، ۰ شکست، ۱۱۸ Skip گیت‌دار**. CI و بازبینی این PR هنوز در انتظارند و هیچ موفقیتی پیش از نتیجهٔ واقعی ادعا نمی‌شود.
- **#393 / #394 (به‌روزرسانی):** مالک در 2026-11-24 گزینهٔ A قرارداد S-B را پذیرفته بود؛ پیاده‌سازی Vendor-side اکنون در PR جاری انجام شده است: metadata تحویل/ACK روی همان ردیف درخواست (بدون جدول ACK جدا)، bind پنج‌گانهٔ ACK (request ID، nonce تحویل، hash payload امضاشدهٔ دقیق، CustomerReference، InstallationCode)، اولین-ACK-برنده، retry دقیق idempotent، Conflict برای digest متفاوت، `Applied` فقط با ACK امضاشدهٔ معتبر و `Rejected` نهایی با allowlist بستهٔ کدهای import مشتری. تولید/انتقال ACK سمت Customer و trust distribution/rotation همچنان #235/#394 است؛ Company-scoped Module/Feature/UserSeat همچنان به binding معتبر #392 وابسته است. هیچ Customer migration یا consumer در این PR مخلوط نشده است.
- **بقیهٔ وضعیت:** همان snapshot 2026-11-28 زیرین برای #228/#392/#235، #236/#214 و #107 معتبر است؛ تغییری در آن مرزها ایجاد نشده است.

## Snapshot تازه Vendor — 2026-11-28 (مبنای `main@569622a534fc91cc3d4160e0b26aa8240a7dca80`؛ پس از تکمیل Issue #802)
- **Issue #814 — بهبود راه‌اندازی محلی و اولین مدیر (PR پیش‌نویس #815، Not Verified):** launch profile به `/` تغییر کرده تا setup-only به فرم DB هدایت شود و full-host صفحه ورود را باز کند؛ `bootstrap-admin` اکنون fallback اتصال ذخیره‌شده Windows Credential Manager را دارد؛ UI ورود/Setup راهنمای ساخت اولین مدیر و فرمان تعاملی را نمایش می‌دهد؛ API ورود نیز اکنون هر دو username و email را مطابق برچسب UI می‌پذیرد؛ promptهای کنسولی تغییرکرده انگلیسی ASCII هستند. تست‌های launch profile، console text و UI guidance اضافه شده‌اند. Build/Test/CI و اجرای واقعی Windows هنوز انجام/تأیید نشده‌اند؛ جزئیات در [handoff #814](handoffs/ISSUE-814-vendor-local-first-run.md) است.

- **main و GitHub Actions:** SHA فعلی main برابر `569622a534fc91cc3d4160e0b26aa8240a7dca80` است. چهار Workflow روی همین SHA تکمیل و موفق‌اند؛ مجموع ۱۶/۱۶ Check Run: [.NET CI #46126744489](https://github.com/hamidreza1394/Accounting/actions/runs/46126744489) (۷ Job)، [Vendor CI #46126744553](https://github.com/hamidreza1394/Accounting/actions/runs/46126744553) (۴ Job)، [Semgrep #46126744520](https://github.com/hamidreza1394/Accounting/actions/runs/46126744520) (۱ Job) و [Push on main/CodeQL #46126744268](https://github.com/hamidreza1394/Accounting/actions/runs/46126744268) (۴ تحلیل). همهٔ Runها در 2026-11-28 بین 08:38Z و 08:49Z تکمیل شدند؛ هیچ شکست یا اجرای ناتمام روی این SHA مشاهده نشد.
- **PRهای Provisioning Issue #802:** #803 (مالکیت/Recovery)، #804 (pipeline هفت‌مرحله‌ای)، #805 (Runtime identity و ممیزی Fail-Closed)، #806 (Bootstrap/Challenge و Endpoint security)، #807 (UI فارسی RTL) و #808 (قرارداد HTTP شکست Provisioning) همگی در main ادغام شده‌اند. Check Runهای merge SHAهای #803/#804/#805/#806/#807/#808 به‌ترتیب ۱۶/۱۶، ۱۶/۱۶، ۱۶/۱۶، ۱۶/۱۶، ۱۶/۱۶ و ۱۶/۱۶ موفق‌اند. Issue #802 بسته شده و گزارش نهایی آن در خود Issue ثبت شده است. این تحویل، آزمون CI را ثابت می‌کند؛ اجرای عملیاتی روی SQL Server سیستم مالک یا Windows Credential Manager واقعی انجام نشده است.
- **PRهای مرجع #281/#282/#284:** هر سه ادغام‌شده‌اند؛ Check Runهای پس از Merge روی SHAهای واقعی به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ موفق‌اند. به‌ویژه در #282 CI پس از Merge نیز ۱۳/۱۳ موفق است. در کد جاری تصمیم Approval، مجوز دسترسی به Resource قبل از افشای RowVersion/Status بررسی می‌شود؛ تست Integration نیز self-review اپراتور مجاز را طبق D-109 می‌پذیرد. Maker-Checker دو نفره برای Vendor V1 الزام نیست.
- **PR جاری:** [#810](https://github.com/hamidreza1394/Accounting/pull/810) برای رفع race صفحه Development Setup باز است و Issue [#809](https://github.com/hamidreza1394/Accounting/issues/809) را دنبال می‌کند. پاسخ دیررس آزمون اتصال می‌توانست پس از شروع Provisioning دوباره Save را فعال کند و اتصال setup را جایگزین Runtime کم‌اختیار در Credential Manager کند. شاخهٔ مستقل، generation token، invalidation هنگام تغییر ورودی/Provisioning، serialization عملیات Save/Delete/Provisioning، ماژول ES محلی و تست‌های regression را اضافه کرده است. تست مستقل Node روی Node v22.16.0 با ۶/۶ موفق اجرا شد؛ CI Node 24، Build .NET، ماتریس HTTP ویندوزی و تست SQL این PR در زمان ثبت این snapshot هنوز در انتظارند و موفق اعلام نمی‌شوند.
- **#228 / #392 / #235:** provisioning intent، قرارداد v4، approval/signing/export و intake اعتبارسنجی‌شدهٔ ACK سمت Vendor در main هستند؛ CompanyReference mapping و Apply سمت Customer نیز وجود دارند. Gate صدور v5 همچنان fail-closed و پیش‌فرض خاموش است. Bootstrap مستقل TenantOwner و اجرای کنترل‌شدهٔ Customer Migration روی Staging انجام نشده‌اند؛ trust distribution/rotation، readiness پایدار، retry/error semantics و آزمون عملیاتی دو میزبان در #235 مستقل باقی می‌مانند. هیچ Customer-side consumer یا Customer migration در PR #810 وارد نشده است.
- **#393 / #394:** Order/Payment/Receivables و Amendment نصب‌محور در main هستند. مالک در 2026-11-24 گزینهٔ A قرارداد S-B را پذیرفته است: Vendor باید metadata تحویل/ACK را روی همان `VendorLicenseAmendmentRequest` نگه دارد و پاکت امضاشده، validator و `ProvisioningAcknowledgementTrustStore` موجود را reuse کند؛ ACK به request ID، nonce هر delivery، hash دقیق payload امضاشده، CustomerReference و InstallationId bind می‌شود؛ retry دقیق idempotent، ACK متفاوت Conflict، Applied فقط پس از Applied/AlreadyApplied معتبر و Rejected terminal است. پیاده‌سازی Vendor-side هنوز در main نیست و اکنون قابل شروع است. تولید/انتقال ACK سمت Customer و trust distribution/rotation همچنان #235/#394 است؛ Company-scoped Module/Feature/UserSeat همچنان به binding معتبر #392 وابسته است. هیچ Customer migration یا consumer در PR محدود به Vendor مخلوط نمی‌شود.
- **#236 / #214:** signer مرکزی Windows CNG/Certificate Store با MachineKey غیرقابل‌استخراج و SoftwareProtected و کنترل‌های fail-closed در main هستند. Key Ceremony واقعی، ACL هویت سرویس، Trust Store، rotation/overlap، recovery و آزمون روی Windows هدف هنوز Operationally Verified نیستند. Approval طبق D-109 با Permission، MFA، RowVersion/concurrency، Audit و fail-closed حفظ شده؛ شرط Requester != Reviewer منسوخ است. موارد عملیاتی signer و revocation end-to-end همچنان بازند.
- **#107:** قرارداد checkpoint، startup guard fail-closed و file store مخصوص Development/Test موجودند؛ sink مستقل Production با failure domain و identity جدا، retention/immutability، alerting و recovery drill هنوز انتخاب و provision نشده است. هیچ file store محلی به‌عنوان Production sink معرفی نمی‌شود.
- **#768:** Windows Service lifetime و فرم setup اتصال DB توسعه‌ای Vendor در کد و CI هستند؛ نصب سرویس، هویت‌های مستقل، ACL، Secret Store، مجوز SQL، Trust، اجرای Visual Studio روی Windows و آزمون واقعی Staging/دو میزبان انجام نشده است؛ Issue باز می‌ماند.
- **Issueهای مرتبط باز:** #107، #214، #228، #235، #236، #392، #393، #394، #396، #768 و #809 (۱۱ مورد). PR باز جاری در این دامنه #810 است. Issue #802 پس از Mergeهای #803 تا #808 بسته شده است.
- **مرز امنیتی:** هیچ کلید خصوصی، رمز، hash رمز، Connection String یا secret قابل استفاده مجدد در Git/artifact/log اضافه نشده است. هیچ تغییر Customer، `Server/**` یا Customer schema/Migration در PR #810 انجام نشده است. Runtime Gate و Provisioning v5 Gate خاموش باقی می‌مانند.

---

## Snapshot تازه Vendor — 2026-11-27 (مبنای `main@110d797fe7a3a40466c7ff3aa520cfa73ff22536`؛ پس از Merge PR #800)

- **main و GitHub Actions:** روی SHA دقیق `110d797fe7a3a40466c7ff3aa520cfa73ff22536` هر ۱۶ Check Run تکمیل و `success` است: .NET CI (۷ Job)، Vendor CI (۴ Job)، Semgrep (۱ Job) و Push on main/CodeQL (۴ تحلیل). اجراها: [.NET #45869907350](https://github.com/hamidreza1394/Accounting/actions/runs/45869907350)، [Vendor CI #45869907458](https://github.com/hamidreza1394/Accounting/actions/runs/45869907458)، [Semgrep #45869907173](https://github.com/hamidreza1394/Accounting/actions/runs/45869907173)، [CodeQL #45869907193](https://github.com/hamidreza1394/Accounting/actions/runs/45869907193). در زمان ممیزی هیچ Run در وضعیت queued یا in-progress نبود.
- **PR #800 / Issue #797:** PR در 2026-11-26T17:41:51Z با merge commit برابر SHA فعلی main ادغام و Issue #797 بسته شد. HEAD نهایی PR برابر `9586e27d92413c371c35ca48b57d2c42094a95f5` بود. فرم محلی تنظیم اتصال Vendor فقط در Development ویندوز و با پرچم صریح فعال است؛ setup-only روی `https://localhost:5001` و loopback bind می‌شود و بدون Persistence/Identity اجرا می‌شود. در full-host mode، endpointها پشت FallbackPolicy احراز هویت Vendor و cookieهای auth/antiforgery با `SecurePolicy.Always` هستند، اما route-specific HTTPS redirect ندارند؛ مرورگر باید از HTTPS endpoint پیکربندی‌شده استفاده کند. اتصال Windows Integrated یا SQL Login پیش از ذخیره در Windows Credential Manager آزموده می‌شود. ابزار DB نمی‌سازد و Migration اجرا نمی‌کند. PR head و CI پس از Merge موفق‌اند؛ اجرای واقعی Visual Studio، گواهی توسعه، Credential Manager و SQL روی دستگاه مالک هنوز انجام نشده است.
- **اصلاحات Solution:** PR #796 (افزودن Licensing.Contracts به Vendor.sln) با merge commit `c71af271d345b8acc1459f248f7c8b4050272477` و PR #799 (اصلاح پیکربندی Debug/Release پروژه‌ها) با merge commit `4a8a028a2a78599b49d04c76b64450f56b16dea3` ادغام شده‌اند. PRهای #794 و #793 نیز به‌ترتیب با merge commitهای `791b99bafa8695d60ebb5484195203015bbbff70` و `bb8ac69440419e9d9c0a38e353e19796e5677d27` در تاریخچه main هستند.
- **وضعیت PRها:** در ابتدای ممیزی صفر PR بازی وجود داشت؛ این snapshot در PR مستنداتی [#801](https://github.com/hamidreza1394/Accounting/pull/801) روی شاخهٔ مستقل ارائه شده است. HEAD ثبت‌شدهٔ آن `429d9e212bcfcbd5ff553f611824db524fd0dbc6` بود؛ هنگام ثبت، ۲ Check Run موفق، ۱ مورد neutral و ۸ مورد در حال اجرا داشت و Merge نشده بود. وضعیت نهایی فقط پس از CI روی HEAD نهایی قابل اعلام است. PRهای تاریخی #281، #282 و #284 روی merge SHA واقعی خود به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ Check Run موفق دارند؛ ترتیب Authorization پیش از RowVersion/Status در #284 حفظ شده است و self-approval اپراتور مجاز Vendor V1 طبق D-109 مجاز می‌ماند.
- **پنجرهٔ GitHub Actions:** از ۱۰۰ اجرای اخیر، ۸۵ موفق، ۱۵ لغوشده و صفر شکست ثبت شده؛ هر ۱۰۰ اجرا تکمیل شده‌اند. این شمارش فقط پنجرهٔ ۱۰۰ اجرای اخیر از مجموع ۱۰٬۸۹۶ اجراست، نه ممیزی تمام تاریخچه.
- **#228 / #392 / #235:** provisioning intent، قرارداد v4، approval/signing/export و intake اعتبارسنجی‌شدهٔ ACK سمت Vendor در کد هستند؛ CompanyReference mapping و Apply سمت Customer نیز در main وجود دارند. Gate صدور v5 همچنان fail-closed و پیش‌فرض خاموش است. Bootstrap مستقل TenantOwner و اجرای کنترل‌شدهٔ Customer Migration روی Staging انجام نشده‌اند؛ trust distribution/rotation، readiness پایدار و آزمون عملیاتی دو میزبان در #235 مستقل باقی می‌مانند.
- **#393 / #394:** Order/Payment/Receivables و Amendment نصب‌محور در main هستند. Company-scoped Module/Feature/UserSeat تا binding معتبر #392 مسدود است. Delivery/ACK/Applied tracking اختصاصی Amendment تا تصویب قرارداد S-B و تعیین محل ذخیره ACK، کلید و retention/audit شروع نمی‌شود؛ انتقال آنلاین/آفلاین و آزمون شبکه‌ای نیز جداگانه باقی است.
- **#236 / #214:** signer مرکزی Windows CNG/Certificate Store با MachineKey غیرقابل‌استخراج و SoftwareProtected و کنترل‌های fail-closed در main هستند. Key Ceremony واقعی، ACL هویت سرویس، Trust Store، rotation/overlap، recovery و آزمون روی Windows هدف هنوز Operationally Verified نیستند. Approval طبق D-109 با Permission، MFA، RowVersion و Audit حفظ شده؛ Maker-Checker دو نفره الزام Vendor V1 نیست.
- **#107:** قرارداد checkpoint، startup guard fail-closed و file store مخصوص Development/Test موجودند؛ sink مستقل Production با failure domain و identity جدا، retention/immutability، alerting و recovery drill هنوز انتخاب و provision نشده است.
- **#768:** Windows Service lifetime برای Vendor و Customer در #787 و فرم setup اتصال DB توسعه‌ای Vendor در #800 پیاده و در CI آزموده شده‌اند؛ نصب سرویس، هویت‌های مستقل، ACL، Secret Store، مجوز SQL، Trust، اجرای Visual Studio روی Windows و آزمون واقعی Staging/دو میزبان انجام نشده است؛ Issue باز می‌ماند.
- **Issueهای مرتبط باز:** #107، #214، #228، #235، #236، #392، #393، #394، #396 و #768 (۱۰ مورد). Issue #797 پس از Merge #800 بسته شده است.
- **مرز امنیتی:** هیچ Customer consumer، `Server/**`، Customer schema/Migration، کلید خصوصی، رمز، hash رمز یا Connection String در این هم‌ترازی مستنداتی اضافه نشده است. Runtime Gate و Provisioning v5 Gate خاموش باقی می‌مانند.

---

## Snapshot تازه Vendor — 2026-11-26 (مبنای `main@bb8ac69440419e9d9c0a38e353e19796e5677d27`؛ پس از Merge PR #793)

- **main و GitHub Actions:** روی SHA دقیق `bb8ac69440419e9d9c0a38e353e19796e5677d27` هر ۱۶ Check Run تکمیل و `success` است: .NET CI (۷ Job)، Vendor CI (۴ Job)، Semgrep (۱ Job) و Push on main/CodeQL (۴ تحلیل). اجراها: [.NET #45587525791](https://github.com/hamidreza1394/Accounting/actions/runs/45587525791)، [Vendor CI #45587525896](https://github.com/hamidreza1394/Accounting/actions/runs/45587525896)، [Semgrep #45587525784](https://github.com/hamidreza1394/Accounting/actions/runs/45587525784)، [CodeQL #45587525265](https://github.com/hamidreza1394/Accounting/actions/runs/45587525265). در ۱۰۰ اجرای اخیر Actions، ۹۲ موفق، ۸ لغوشده و صفر شکست ثبت شده؛ هر ۱۰۰ اجرا تکمیل شده‌اند و این آمار به معنی ممیزی تمام ۱۰٬۸۳۵ اجرای تاریخی نیست.
- **PR #793 / Issue #768:** PR مستنداتی در 2026-11-25 ادغام شد؛ merge commit برابر همین SHA فعلی main است. هر ۱۶ Check Run روی merge SHA موفق‌اند. PR فقط وضعیت Windows Service و آمادگی استقرار را هم‌تراز کرد؛ نصب سرویس، ساخت هویت، ACL، Secret Store، مجوز SQL یا اجرای Staging را انجام نداد.
- **PRهای مرجع:** #281 روی merge SHA `2ee1edc52904833bc28eead5a679185377363c24` برابر ۱۲/۱۲؛ #282 روی `f4a0462b0972e7686a686eca0febfaee680baecf` برابر ۱۳/۱۳؛ #284 روی `81ed5f64ed86ebbae47a433cea63e3655cb1d24b` برابر ۱۳/۱۳ Check Run موفق‌اند. در #284 ترتیب Authorization پیش از RowVersion/Status حفظ شده است؛ self-approval اپراتور مجاز Vendor V1 طبق D-109 همچنان مجاز است.
- **وضعیت PRها:** در ممیزی پیش از ایجاد PR مستنداتی جاری، هیچ PR بازی وجود نداشت. PRهای #281، #282، #284 و #793 همگی ادغام‌شده‌اند.
- **#228 / #392 / #235:** provisioning intent، قرارداد v4، ACK intake سمت Vendor و CompanyReference mapping/Apply در کد وجود دارند؛ Gate صدور v5 همچنان fail-closed و پیش‌فرض خاموش است. Bootstrap مستقل TenantOwner و اجرای کنترل‌شدهٔ Customer Migration روی Staging انجام نشده‌اند. trust distribution/rotation، readiness پایدار، retry/error semantics و آزمون عملیاتی دو میزبان در #235 مستقل باقی می‌مانند؛ هیچ تغییر Customer-side در PR محدود به Vendor مجاز نیست.
- **#393 / #394:** Order/Payment/Receivables در #722، UI فارسی RTL در #738 و Amendment نصب‌محور در #739 در main هستند. Company-scoped Module/Feature/UserSeat تا binding معتبر #392 مسدود است. Delivery/ACK/Applied tracking اختصاصی Amendment تا تصویب قرارداد S-B و تعیین محل ذخیره ACK، کلید و retention/audit شروع نمی‌شود. همگام‌سازی online/offline و آزمون واقعی نیز جداگانه باقی است.
- **#236 / #214:** signer مرکزی Windows CNG/Certificate Store با MachineKey غیرقابل‌استخراج و SoftwareProtected و Runbook در main هستند؛ Key Ceremony واقعی، ACL هویت سرویس، Trust Store، rotation/overlap، recovery و آزمون fail-closed روی Windows هدف هنوز Operationally Verified نیستند. Approval طبق D-109 با حفظ Permission، MFA، RowVersion، Audit و fail-closed است؛ Maker-Checker دو نفره الزام V1 نیست.
- **#107:** قرارداد checkpoint و startup guard fail-closed و file store مخصوص Development/Test موجودند؛ sink مستقل Production با failure domain/identity جدا، retention/immutability، alerting و recovery drill هنوز انتخاب و provision نشده است.
- **#768:** Native Windows Service lifetime برای `Farano Vendor` و `Farano Customer` در PR #787 پیاده شده و CI پس از Merge تأیید شده است. نصب واقعی سرویس‌ها، هویت‌های مستقل، ACL، تنظیمات محیطی/Secret Store، مجوز SQL، Trust و آزمون واقعی Staging انجام نشده است؛ Issue باز می‌ماند.
- **مرز امنیتی:** این snapshot صرفاً وضعیت تأییدشده را ثبت می‌کند. هیچ Customer consumer، `Server/**`، Customer schema/Migration، کلید خصوصی، رمز، hash رمز یا connection string در تغییر مستنداتی جاری اضافه نشده است. Runtime Gate و Provisioning v5 Gate خاموش باقی می‌مانند.

---

---

## Snapshot تازه Vendor — 2026-11-23 (مبنای `main@3c0a61e02056e154f52685e1f6cf9797043a1b77`؛ پس از Merge مأموریت اولین چرخهٔ لایسنس Staging)

این snapshot وضعیت سه PR اصلی مأموریت را بر اساس وضعیت واقعی GitHub پس از Merge ثبت می‌کند. Snapshotهای تاریخی پایین سند عمداً حفظ شده‌اند.

- **PR #771 — Publish G2 guard:** با squash commit `950baa3424d193c1a380d6fc2e90cd74886743d4` ادغام شده است. گارد allow-list و نرمال‌سازی مسیر Windows در main قرار دارد؛ این Merge به معنی تأیید اجرای واقعی چرخهٔ لایسنس نیست.
- **PR #781 — Vendor signed-license-envelope export:** با squash commit `b458a09ad918c1d3fa5c38bb909e25a9d6974978` ادغام شده است. endpoint فقط‌خواندنی صادرات پاکت امضاشده برای انتقال آفلاین در main موجود است؛ CI نهایی PR موفق بود. این قابلیت به‌تنهایی تحویل/ACK سمت Customer یا اعمال واقعی License را ثابت نمی‌کند.
- **PR #782 — First Staging license-cycle runbook:** با squash commit `3c0a61e02056e154f52685e1f6cf9797043a1b77` ادغام شده است. شامل Runbook چرخهٔ اول، handoff Customer و handoff Trade است. چهار نکتهٔ بازبینی CodeRabbit (ترتیب شروع Vendor، نحو PowerShell برای متغیرهای دارای خط تیره، محیط واقعی سرویس Customer برای Gate، و آزمون زوجی Company A/B) اصلاح و threadها resolve شدند. .NET CI شامل build/test، Client، secret scan، publish scripts، publish، E2E و Windows publish همگی موفق؛ Semgrep نیز موفق شد.
- **مرز شواهد CI و عملیات واقعی:** E2E در GitHub Actions صرفاً آزمون خودکار CI است و به معنی اجرای صدور/انتقال/اعمال لایسنس روی دو میزبان واقعی Vendor و Customer نیست. اولین چرخهٔ واقعی Staging هنوز اجرا نشده است؛ Migration مشتری `20261116070805_AddCompanySetupRecords` روی DB هدف اجرا نشده، Key Ceremony و ACL/Trust روی Windows هدف Operationally Verified نیستند، import واقعی انجام نشده و Runtime Gate همچنان پیش‌فرض OFF است و نباید بدون تأیید صریح مالک فعال شود.
- **گیت‌ها و محدودیت‌ها:** Bootstrap مستقل TenantOwner طبق D-110 همچنان NotImplemented؛ trust distribution/rotation و consumer readiness در #235 و sink مستقل Production در #107 همچنان شکاف‌های جدا هستند. `DenyAllTradeModuleEntitlement` بدون تغییر حفظ می‌شود؛ entitlement تجاری `TRADE_IMPORT` به‌تنهایی مجوز عملیاتی Trade یا مجوز کاربر نیست. آزمون زوجی Company A/B تا آماده‌شدن mapping/enforcement مربوطه Blocked/Not Run می‌ماند.
- **دامنه تغییر این مأموریت:** #771 گارد انتشار، #781 endpoint صادرات Vendor و #782 مستندات Runbook/handoff را وارد main کردند؛ هیچ Customer Migration روی دیتابیس واقعی اجرا نشد، هیچ Key Ceremony عملیاتی انجام نشد و هیچ Runtime Gate یا مجوز Trade باز نشد. وضعیت عملیاتی را فقط با شواهد اجرای Staging می‌توان تغییر داد.

---

## Snapshot تازه Vendor — 2026-11-23 (مبنای `main@06fdb015ddd113c2b2b5a715310a83759488cfca`)

این snapshot، وضعیت قبلی `be2283d8` را پس از Mergeهای Vendor در 2026-11-22 به‌روز می‌کند. سابقه و snapshotهای تاریخی پایین سند حفظ شده‌اند.

- **main و PRها:** PR #765 در 2026-11-23 با squash commit `06fdb015ddd113c2b2b5a715310a83759488cfca` ادغام شد و D-117/مدل منطقی مالکیت داده دوره مالی اکنون در main است. PR #763 آخرین Merge کد/قابلیت Vendor پیش از این snapshot است؛ PRهای #755 و #757 تا #763 نیز ادغام شده‌اند و #756 مربوط به Trade است. PRهای باز هنگام ثبت این snapshot: #766 (همین ممیزی)، #767 (Trade، مستنداتی)، #769 (آمادگی استقرار Vendor، Draft) و #770 (گارد Publish G2). وضعیت و CI هرکدام باید بر اساس HEAD جاری GitHub خوانده شود.
- **GitHub Actions روی main دقیقاً:** 12/12 Check Run روی SHA بالا `success` است: .NET CI هفت Job (build-and-test، client، secret-scan، publish-scripts، e2e، publish و publish-windows)، Semgrep یک Job و Push on main چهار تحلیل CodeQL. Runهای متناظر: .NET [45060571229](https://github.com/hamidreza1394/Accounting/actions/runs/45060571229)، Semgrep [45060571224](https://github.com/hamidreza1394/Accounting/actions/runs/45060571224)، CodeQL [45060570843](https://github.com/hamidreza1394/Accounting/actions/runs/45060570843). در 100 اجرای اخیر Actions، 93 موفق و 7 لغوشده و هیچ شکست ثبت‌شده‌ای دیده نشد؛ این آمار به معنی ممیزی تمام 10,424 اجرای تاریخی نیست.
- **PRهای مرجع اکتبر:** #281 با Merge SHA `2ee1edc52904833bc28eead5a679185377363c24` و 12/12 Check Run موفق؛ #282 با `f4a0462b0972e7686a686eca0febfaee680baecf` و 13/13 موفق (CI پس از Merge روی همان SHA نیز موفق)؛ #284 با `81ed5f64ed86ebbae47a433cea63e3655cb1d24b` و 13/13 موفق. اصلاح ترتیب Authorization پیش از RowVersion/Status در کد جاری است. D-109/#724 بعداً self-approval اپراتور مجاز Vendor V1 را پذیرفته و guard قدیمی منع آن نباید برگردد.
- **#228 / #392 / #235:** Vendor intent، provisioning v4، signing/export، ACK intake و readiness diagnostics وجود دارند. Gate صدور v5 همچنان fail-closed و پیش‌فرض خاموش است. CompanyReference mapping و Customer v5 Apply در PRهای #684/#686 پیاده شده‌اند؛ Bootstrap مستقل TenantOwner طبق D-110 هنوز NotImplemented است و فایل Migration مشتری هرچند در مخزن موجود است، روی DB واقعی/Staging اجرا نشده. trust distribution/rotation، consumer readiness و آزمون Staging دو میزبان در #235 کار جداگانه‌اند. هیچ Customer-side code، `Server/**` یا Customer migration در این snapshot تغییر نکرده است.
- **#393 — خرید و زیرسیستم‌های خریداری‌شده:** Order/OrderLine/Payment/Receivables در #722، UI فارسی RTL در #738 و Amendment نصب‌محور (درخواست، approval، candidate، signing و sequence افزایشی) در #739 در main هستند. پرداخت و صدور مستقل‌اند (D-108) و Vendor V1 تک‌اپراتوره است (D-109). Company-scoped Module/Feature/UserSeat تا mapping معتبر #392 مسدود است. Delivery/ACK/Applied tracking اختصاصی Amendment هنوز پیاده نشده؛ تحلیل گزینه A در PR #759 فقط `Proposed` است و هیچ قرارداد، Schema یا API جدیدی را مجاز نمی‌کند. پیش از کدنویسی، تصمیم مالک درباره گزینه قرارداد، محل ذخیره ACK، کلید ACK و retention/audit لازم است.
- **#236 / #214:** signer مرکزی Windows CNG/Certificate Store با MachineKey غیرقابل‌استخراج و سطح `SoftwareProtected` طبق D-107 در کد و Runbook وجود دارد؛ KMS/HSM خارجی پیش‌نیاز Vendor V1 نیست. Key Ceremony واقعی، ACL هویت سرویس، ثبت Trust Store، rotation/overlap، recovery و آزمون fail-closed روی Windows Server هدف هنوز Operationally Verified نیستند. کنترل‌های Vendor-side صدور/ابطال، Approval، RowVersion، Audit و rollback fail-closed در main هستند؛ self-approval طبق D-109 مجاز است. Customer revocation consumer/anti-rollback در #235/#364 مستقل می‌ماند.
- **#107:** قرارداد checkpoint، زنجیره نسخه‌دار، startup guard fail-closed و file store مخصوص Development/Test موجودند. Production sink با failure domain و identity/credential مستقل، immutability/retention، alerting و recovery drill هنوز انتخاب/provision نشده است؛ هیچ fallback محلی به‌عنوان sink مستقل Production مجاز نیست.
- **Work Log:** رکوردهای #281/#282/#284 و تحویل‌های S-B تا S-G و Mergeهای #755/#757–#763 در `docs/WORK_LOG.md` موجودند. PR #765 که WORK_LOG.md را تغییر می‌داد اکنون ادغام شده است؛ این PR ممیزی Vendor فایل WORK_LOG.md را تغییر نمی‌دهد. جزئیات این ممیزی در handoff پیوندشده ثبت شده است.
- **به‌روزرسانی وضعیت PRها (2026-11-23، خوانده‌شده از GitHub API پیش از Merge این PR):** PR #767 (Trade N-5، فقط مستندات) با squash commit `43bec93d57a94ccb696dc2e39a38232c9ef47bc8` ادغام شد و tip `main` اکنون همین SHA است (۹ Check Run success و ۳ Job — publish، e2e، publish-windows — در لحظهٔ ثبت در حال اجرا). PR #769 (آمادگی استقرار Local/Remote Vendor) نیز ادغام شد و راهنمای آن در main است؛ Issue #768 مرجع آن است. PR #770 (نسخهٔ قبلی گارد G2) به‌عنوان superseded بسته شد و جایگزین آن **PR #771** (`agent/vendor-publish-guard-g2-reconciled`) است: در لحظهٔ ثبت، همهٔ Checkها به‌جز `publish-windows` موفق و `publish-windows` با خطای «file outside the D-041 publish allow-list: runtimes\linux-x64\native\libmsalruntime.so» شکست خورده بود (ناسازگاری جداکنندهٔ مسیر Windows با رکوردهای `/` فهرست؛ اصلاح نرمال‌سازی در شاخهٔ #771 ثبت شده و وضعیت نهایی CI باید از GitHub خوانده شود). Merge شدن #771 به رفع این خطا، سبز شدن کامل CI دو محیط و تأیید مالک بر فهرست Allow-list منوط است.
- **نتیجه:** در زمان به‌روزرسانی این snapshot، وضعیت گارد Publish G2 به PR جایگزین #771 منتقل شده است (بسته‌شدن #770 superseded بود)؛ تا رفع خطای Windows path normalization، سبزی کامل CI دو محیط و تأیید مالک بر Allow-list، #771 نباید Merge شود. اقدام کدنویسی بعدی در #393 به تصمیم قراردادی ACK وابسته است؛ #228 به تکمیل Bootstrap D-110 و زنجیره #235 وابسته است و کارهای #236/#107 به محیط/دسترسی واقعی نیاز دارند. هیچ Gate یا provider عملیاتی در این ممیزی فعال نشده است.

جزئیات شواهد و محدودیت‌ها: [handoff ممیزی Vendor در 2026-11-23](handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-23.md).

---

## Snapshot تازه Vendor — 2026-11-22 (مبنای `main@be2283d80f5214d8b530ff3e3fa8fb2281b6e4c6`)

این snapshot از بخش پایین‌تر («مبنای main@eba5e336») جدیدتر است و وضعیت Mergeهای GLM را پس از آن ثبت می‌کند؛ بخش پایین‌تر سابقه است.

- **Mergeهای GLM (هر سه با GitHub API در 2026-11-22 تأیید شد):** PR #745 (ممیزی مجدد Stage 0، فقط مستندات) با ادغام در `2026-11-22T08:24:38Z`؛ PR #746 (ثبت نتیجهٔ واقعی CI مربوط به #745، فقط مستندات) با Squash `c04b440f48` در `13:50:35Z` — CI روی head `470b5cf4` برابر ۱۵/۱۵ Check Run موفق و روی commit ادغام ۱۲ Check پایان‌یافته بدون شکست؛ PR #753 (اتصال Entitlement به مصرف‌کنندگان عملیاتی Vendor — مرحله ۱) با Squash `d60db127cc` در `14:18:50Z`.
- **محتوای PR #753 و CI آن:** تصمیم entitlement در دو نقطهٔ عملیاتی Vendor به `EntitlementPolicyEngine` متولی شد (subset زیرسیستم v1 در `VendorProvisioningLicenseResolver`، انتخاب شرکت/ماژول v2 در `VendorProvisioningCompanyReferenceRules`) و Gate سیاستی payload نهایی amendment (`VendorAmendmentEntitlementPolicy`؛ کد `amendment_payload_policy_invalid`) پیش از امضا وصل شد. اصلاح مأموریت مرور نهایی (commit `6490214e` در همان PR): هر تغییر FormatVersion (v1→v2 و v2→v1) پیش از امضا fail-closed رد می‌شود؛ دو تست رگرسیون ابتدا RED و پس از اصلاح GREEN شدند (کلاس Gate: ۱۲ تست، صفر شکست). CI روی head نهایی PR (`d9e0d8da`): ۱۹ Check Run — ۱۸ `success` و ۱ `neutral` (CodeRabbit؛ به‌عنوان Review موفق شمرده نمی‌شود)، صفر معلق، شامل اجرای تست‌های SQL Server و Windows CNG در محیط CI. CI پس از Merge روی main (`d60db127cc`): ۱۲/۱۲ موفق، صفر شکست/معلق.
- **شواهد محلی #753 (SDK 10.0.100):** build `Vendor.sln` موفق؛ `dotnet test --solution Vendor.sln` = ۴۶۳ کل، ۳۷۵ موفق، ۱۰ ناموفق (دقیقاً همان مجموعهٔ پیش‌موجود محیطی HTTP/SPA روی baseline `main@54847587`)، ۷۸ Skip (SQL Server/SoftHSM محلی؛ در CI سبز شدند)؛ `Licensing.Contracts.Tests` = ۱۶۷/۱۶۷؛ `check_static_assets.py` PASS؛ `git diff --check` تمیز.
- **PRهای Trade (#744، #747 تا #752) توسط عامل دیگر در همان روز ادغام شده‌اند و main فعلی (`be2283d8`) حاصل آن است؛ در این ممیزی به آن‌ها دست‌نخورده شد. تنها PR باز در زمان ممیزی #754 (Trade) بود.**
- **نقشهٔ کارهای باقی‌ماندهٔ Vendor و Open Decisionها (تفصیل در handoff `ISSUE-UNNUMBERED-vendor-stage2-roadmap-2026-11-22.md`):** (۱) tracking تحویل/ACK اختصاصی Amendment (#393/#394؛ §۱۷.۳/۱۷.۴ هنوز `NotImplemented` و نیازمند قرارداد بین‌بخشی با #235)؛ (۲) cache نسخه‌دار رزولوشن (#396؛ مفاد D-058/D-059 برای حالت Cloud با authority مرکزی است و پیاده‌سازی فعلی کاملاً محلی با invariant «بدون cache» ثبت‌شده در کد — نیازمند ADR مالک پیش از تغییر)؛ (۳) enforcement شرکت‌محور در call-siteهای عملیاتی مشتری (#391/#401 — برش‌بندی نیازمند مأموریت مستقل)؛ (۴) D-099 فعال‌سازی مجدد سخت‌افزاری، D-100 سقف نشست (OD-26) و D-101 Update — رفتار `Accepted`، پیاده‌سازی `NotImplemented`؛ (۵) موارد مالک/زیرساخت: بازکردن Gate دوکلیدی v5، اجرای Migration مشتری، Key Ceremony/ACL/rotation (#236)، sink مستقل #107، trust distribution/rotation (#235)، OD-27 (TPM-less offline revocation) و سیاست ویرایش‌پذیری `CustomerNumber` (ریسک binding ثبت‌شده در snapshot قبلی).

## Snapshot تازه Vendor — 2026-11-22 (مبنای `main@eba5e3368dda0c2e859fd9f204603f073b065cf0`)

این snapshot جدیدتر از بخش‌های تاریخی پایین سند است و پیش از Merge شدن PR #745 ثبت شده است.

- **GitHub Actions روی main:** روی SHA دقیق `eba5e336` هر ۱۲/۱۲ Check Run موفق‌اند. این SHA حاصل PR #743 مستنداتی است و Vendor CI به‌علت نبود تغییر در مسیرهای Vendor اجرا نشد؛ آخرین Vendor CI روی main کددار، run [44926165757](https://github.com/hamidreza1394/Accounting/actions/runs/44926165757) روی `ac0ec741` با ۴/۴ Job موفق است.
- **Mergeهای مرجع:** PR #281 با merge SHA `2ee1edc52904833bc28eead5a679185377363c24` و ۱۲/۱۲ Check Run موفق؛ PR #282 با `f4a0462b0972e7686a686eca0febfaee680baecf` و ۱۳/۱۳ موفق؛ PR #284 با `81ed5f64ed86ebbae47a433cea63e3655cb1d24b` و ۱۳/۱۳ موفق. برای #282، CI پس از Merge روی همان SHA تأیید شده است.
- **#284 — ترتیب Authorization:** endpoint تصمیم approval ابتدا نوع/وجود Resource را resolve و دسترسی Customer+Installation (برای Provisioning) یا خود Resource (برای سایر انواع) را بررسی می‌کند؛ فقط پس از موفقیت Authorization، RowVersion و Status درخواست approval خوانده می‌شوند. regression در `VendorCustomerMutationHttpIntegrationTests` با parent/installation ناسازگار و RowVersion عمداً نامعتبر، پاسخ 404 را الزام می‌کند. تصمیم D-109 و PR #724 بعداً self-approval را برای اپراتور مجاز Vendor V1 پذیرفتند؛ guard قدیمی `Requester != Reviewer` نباید بازگردانده شود.
- **#282 — Signing:** اعتبارسنجی کامل payload پیش از فراخوانی signer در main باقی است؛ post-merge checks روی SHA واقعی #282 همگی موفق‌اند.
- **PRهای باز در snapshot:** #745 همین PR مستنداتی Vendor است؛ #744 ممیزی Trade با مالکیت جداگانه است و خارج از دامنه این مأموریت باقی می‌ماند.
- **#228 / #392 / #235:** Vendor intent، signing/export و ACK intake و readiness diagnostics موجودند، اما CompanyReference v5 gate همچنان default-off است. Mapping/Company bootstrap و Customer migration متعلق به #392 است؛ trust distribution، consumer و ACK مشتری در #235 باید جداگانه تکمیل شوند. هیچ‌یک نباید به PR محدود به Vendor منتقل شود.
- **#393 — purchased subsystems:** Order/Payment/Receivables در #722، UI در #738 و Amendment نصب‌محور در #739 در main هستند؛ Company-scoped Module/Feature/UserSeat تا mapping معتبر #392 مسدود است و ACK/Applied و Delivery tracking اختصاصی Amendment باقی مانده‌اند.
- **#236 / #214:** signer مرکزی CNG/Certificate Store با سطح صریح SoftwareProtected طبق D-107 در کد است؛ Key Ceremony، ACL هویت سرویس، Trust Store، rotation/overlap و recovery روی میزبان Production هنوز Not Verified هستند. الزامات signer ابطال آفلاین D-055 و Customer runtime در #235/#364 مستقل‌اند؛ هیچ HSM/KMS یا credential واقعی فرض نشده است.
- **#107:** قرارداد checkpoint و startup guard fail-closed و file store فقط Development/Test موجودند؛ Production sink با failure domain/identity مستقل، retention/immutability، alerting و recovery drill هنوز provision نشده است.
- **اعتبارسنجی محلی:** در این snapshot فقط مستندات تغییر می‌کنند؛ Build/Test محلی اجرا نشده و ادعای اجرای محلی وجود ندارد.

---

## چرخهٔ سفارش و پرداخت Vendor (D-108، Issue #393) — 2026-11-21 (PR #722/#738/#739 در main)

- **پیاده‌شده در main (Merge PR #722، squash commit `c46e200b28a775080faaaa08c9515cf6a112897f`؛ CI روی head ۱۸/۱۸ و پس از Merge روی main سبز):** سه Entity جدید `VendorSalesOrders` (+Lines) و `VendorPaymentRecords` با Migration `20261119175924_VendorSalesOrdersAndPayments` (فقط Vendor DB؛ گیت `has-pending-model-changes` سبز). ثبت پرداخت دستی چندگانه با ستون‌های typed، تأیید مستقل پرداخت با ResourceType جدید `salesOrderPayment` و permissionهای جدید `vendor.payments.read|manage|verify`، تراکنش واحد و self-approval مجاز طبق D-109. وضعیت‌های `Unpaid/PartiallyPaid/Paid` و برچسب `Overdue` صرفاً در زمان خواندن از مبلغ سفارش و جمع پرداخت‌های Verified مشتق می‌شوند؛ گزارش مطالبات `/api/vendor/receivables` صفحه‌بندی‌شده و بدون Scheduler/Broker/درگاه/Ledger (ممنوعیت‌های D-108 رعایت شده). صدور License از پرداخت و پرداخت از صدور کاملاً مستقل‌اند.
- **تست‌ها:** ۱۲ تست واحد قواعد مشتق سبز؛ دو تست Integration چرخهٔ کامل SQL Server (چرخهٔ verify/reject، self-approval مجاز طبق D-109، عدم شمارش Recorded، ناهم‌خوانی ارز) با گیت `FARANO_VENDOR_TEST_SQLSERVER` — اجرا در CI.
- **باقی‌مانده:** Company-scoped Module/Feature/UserSeat تا تکمیل #392 مسدود است؛ ACK/Applied tracking اختصاصی و Delivery tracking جداگانه برای Amendment هنوز باقی‌اند. PaymentAllocation چندسفارشه، درگاه پرداخت و Ledger موازی طبق D-108/S1-b خارج از محدوده‌اند.

## دروازهٔ Runtime License (Issue #396) — 2026-11-19

**مبنای بررسی:** `main@efaaa1c5` (Merge PR #719). این بخش اتصال License به Runtime فرانو طبق D-060 §1-6 و D-098 را ثبت می‌کند.

- **پیاده‌شده (شاخهٔ `agent/396-license-runtime-gate`):** `ILicenseRuntimeStateService` وضعیت نصب را در هر درخواست از `ICustomerLicenseRuntimeEvaluator` (revocation-aware، بدون cache) می‌سازد و `LicenseRuntimeGateMiddleware` قبل از Routing عملیات عادی را کنترل می‌کند: **Unlicensed** → فقط مسیرهای فعال‌سازی/بازیابی (`/api/v1/licensing/*`، `/api/v1/provisioning/*`) و logout باز؛ **Invalid** → fail-closed؛ **Restricted در Dedicated** → خواندن باز، نوشتن عادی 403؛ **Restricted در Cloud** → عملیات عادی بسته با `license_cloud_expired` (D-098). endpoint جدید `GET /api/v1/licensing/status` projection وضعیت/entitlement را فقط از payload امضاشده می‌دهد.
- **پیکربندی:** `Licensing:RuntimeGate:Enabled` پیش‌فرض **خاموش** (rollout مرحله‌ای، هم‌الگوی Gate v5؛ روشن‌کردن تصمیم عملیاتی استقرار است) و `Licensing:DeploymentMode` = `Dedicated|Cloud` (نامعتبر → fail-fast در startup). با gate خاموش رفتار میزبان عین قبل است.
- **تست‌ها:** ۲۳ تست واحد + ۸ تست HTTP روی Pipeline واقعی (gate روشن/خاموش؛ بدون License → 503 `license_required` روی API و صفحهٔ Login، status باز و `unlicensed`). اجرای محلی: `--filter "FullyQualifiedName~LicenseRuntime"` = ۳۱ موفق / ۰ شکست.
- **بدون Migration:** هیچ Schema/داده‌ای تغییر نکرد. هیچ grace ضمنی اضافه نشد (D-059 §7) و هیچ داده‌ای در هیچ حالتی حذف نمی‌شود.
- **باقی‌مانده:** Wizard فعال‌سازی در React، cache نسخه‌دار رزولوشن برای بار بالا (D-058 §Cloud)، enforcement entitlement شرکت‌محور در call-siteهای عملیاتی (#391/#401) و E2E با License واقعی امضاشده (راهنمای Windows).
- **handoff:** `docs/handoffs/ISSUE-396-license-runtime-gate.md`.

## تعیین تکلیف S1-a از سمت Vendor — 2026-11-18

**مبنای بررسی:** `main@ab4ddef16f965b98c21720c5784a1fe068538878` (ادغام PR #707 در `2026-11-18T13:10:04Z`). این بخش، وضعیتMergeهای بعد از snapshot قبلی و خطوط «CI هنوز اجرا نشده»/«تأیید نشد» بخش‌های تاریخی زیر را بر اساس شواهد API بازبینی 2026-11-18 supersede می‌کند؛ سابقه حفظ شده است.

- **Mergeهای تأییدشده:** PR #707 (D-103 V1 — `VendorTenantView` مشتق‌شده فقط-خواندنی) با merge commit `ab4ddef1` ادغام شد؛ CI روی HEAD نهایی PR آن **۱۸/۱۸ Check Run موفق** بود (شامل Vendor CI، e2e، publish-windows، Semgrep و secret-scan). PR #703 نیز با `89c00641` ادغام شده است؛ هیچ PR باز کد-محور Vendor وجود ندارد.
- **تأیید جدید CI post-merge:** روی merge commit `75515092` (PR #699) در main، **۱۵/۱۵ Check Run موفق** — این، محدودیت تأییدنشدهٔ قبلی را رفع می‌کند.
- **S1-a (زنجیرهٔ فعال‌سازی شرکت‌محور) از سمت Vendor: کامل** — (۱) allow-list ACK شرکت‌محور با #699 کامل و CI-verified؛ (۲) اعتبارسنجی ACK امضاشده با رفتار idempotent retry/conflict/fail-closed و تست‌های واحد+SQL Server؛ (۳) مرز `CompanyReference` فقط از payload امضاشده و بدون ستون/جدول در Vendor.Persistence؛ (۴) Gate دوکلیدی صدور v5 بسته و سالم (`CustomerConsumerReady=false` + تنظیم پیش‌فرض خاموش)؛ (۵) تست دو میزبان v4 در main و CI سبز؛ تست دو میزبان v5 پس از بازشدن Gate.
- **باقی‌ماندهٔ S1-a = تصمیم/زیرساخت مالک، نه کد Vendor:** بازکردن Gate دوکلیدی، اجرای Migration `20261116070805_AddCompanySetupRecords` روی دیتابیس واقعی مشتری، سیاست Restore/Clone (OD-06/#364)، Staging دو پردازه/دو ماشین و signer عملیاتی (#236)، bootstrap مدیر Dedicated/Offline (#389) و trust distribution/rotation (#235).
- **پیش‌نیازهای S1-e** (انقضای Cloud و recovery؛ D-098): Issues باز #396 (دروازهٔ license-first)، #384 (اتصال runtime enforcement)، #228/#235؛ و تثبیت قرارداد مشترک بین‌بخشی Vendor/Customer. جزئیات کامل در handoff `ISSUE-UNNUMBERED-vendor-s1-a-status-determination.md` (لینک در `INDEX.md`).
- این بازبینی فقط مستنداتی است: بدون کد، Migration، تغییر تنظیم یا تغییر Gate؛ هیچ موردی از S1-b تا S1-g شروع نشد.

## Snapshot تاریخی ماژول Vendor — 2026-11-18

**مبنای بررسی:** `main@163e0be3a430439b69c13e0c17e8b99e98617fb9`؛ این snapshot، وضعیت قبلی Issue #698 را پس از Mergeهای #699، #700 و #701 به‌روز می‌کند.

### اصلاح محدودهٔ V1 مرز Tenant مشتق‌شده از CustomerAccount (D-103) — افزوده 2026-11-18
- **تصمیم مالک:** در V1، Tenant فقط مفهوم مشتق‌شده و نمایشی از CustomerAccount است؛ Entity/جدول/Migration مستقل، API مستقل، کدهای مجوز مستقل، TenantKey ذخیره‌شده و Maker-Checker مستقل Tenant ممنوع‌اند.
- **Implemented (شاخهٔ اصلاحی `fix/d103-v1-derived-tenant-view-rebased` از `origin/main@b785e014` — شامل PR #706؛ Commitهای `a3cd7137`/`53d66a87`؛ Verified پس از CI):** `VendorTenantView` فقط-خواندنی (`DerivedFrom="customer-account"`, `WorkspaceReference=CustomerNumber`, `Status=وضعیت مشتری`) که در زمان درخواست در چهار مسیر `CustomerResponse` (لیست/جزئیات/ایجاد/ویرایش) ساخته می‌شود؛ ستون فقط-خواندنی «فضای کاری (مشتق از حساب مشتری)» در بخش موجود «مشتریان تجاری» در Vendor.Web.
- **نگهبان scope:** تست Unit نبود شناسه/کلید قابل مدیریت؛ تست Integration SQL Server با تأیید `tenantView` در پاسخ مشتری و تأیید `404` برای `GET/POST /api/vendor/tenants/` (هیچ API مستقل Tenant نباید وجود داشته باشد).
- **بدون تغییر Schema:** هیچ Migration/جدول/ستون/FK جدیدی وجود ندارد؛ `has-pending-model-changes` بدون تغییر؛ دیتابیس مشتری و قراردادهای Canonical و Provisioning/ACK/v5 Gate دست‌نخورده.
- **بدون دوباره‌کاری:** CRUD مشتری/نصب، تعلیق/فعال‌سازی با Maker-Checker موجود، Provisioning/ACK امضاشدهٔ m2m و پنل فارسی RTL موجود استفاده شدند.
- **شاخهٔ سابقهٔ حفظ‌شده:** `feat/tenant-v1-management` با Commit `7e9abc1c` (پیاده‌سازی اولیه با Entity مستقل Tenant) بدون تغییر باقی است و ادغام نمی‌شود.
- **شواهد آزمون (محلی، SDK 10.0.404):** `dotnet test Vendor.sln` = ۳۵۸ کل، ۳۰۴ موفق، ۰ ناموفق، ۵۴ Skip (نیازمند SQL Server؛ تست‌های SQL این شاخه فقط در CI)؛ `npm test` = ۶۸/۶۸؛ بودجهٔ دارایی JS gzip ۹۷,۷۷۲ ≤ ۱۰۲,۴۰۰؛ `check_static_assets.py` PASS؛ `git diff --check` پاک؛ CI هنوز اجرا نشده است.
- **باقی‌مانده/نیازمند تصمیم مالک:** جست‌وجوی سمت سرور، خلاصه و تاریخچهٔ CustomerAccount/Installation (در main وجود ندارد)؛ ثبت `LastSeenAtUtc` از ACK معتبر (نیازمند تغییر handler m2m Provisioning که در بند ۴ مأموریت ممنوع است)؛ Resolve دامنه/Registry/Backfill همچنان NotImplemented (D-103 بندهای ۵..۱۱).
- **handoff:** `docs/handoffs/ISSUE-UNNUMBERED-vendor-tenant-derived-view-correction.md` (UNNUMBERED چون Issue اختصاصی در دسترس نبود؛ مرجع تصمیم D-103 است).

### GitHub و CI
- **main:** `163e0be3a430439b69c13e0c17e8b99e98617fb9` (Merge PR #702؛ پس از #701). PR #700 با SHA `5be1ff7a8f1a3e793062ea1158038640041ea7b9` و PR #701 با SHA بالا ادغام شده‌اند.
- **PRهای جاری:** PR #702 در 2026-11-18 با merge commit `163e0be3a430439b69c13e0c17e8b99e98617fb9` ادغام شد و فقط Trade را تغییر داد. PR #703 همین بازبینی مستنداتی Vendor باز است؛ PR باز کد-محور Vendor وجود ندارد.
- **PR #699 / Issue #698:** با merge commit `755150929b211ac3b952a3c3a7f0856624b11f0d` ادغام شد. چهار کد رد ثابت شرکت‌محور Customer v5 به allow-list محدود ACK در Vendor افزوده شده‌اند.
- **CI روی HEAD نهایی PR #699:** Vendor CI [44042742801](https://github.com/hamidreza1394/Accounting/actions/runs/44042742801) با ۳/۳ Job موفق؛ Semgrep [44042742931](https://github.com/hamidreza1394/Accounting/actions/runs/44042742931) با ۱/۱ Job موفق؛ .NET CI [44042743089](https://github.com/hamidreza1394/Accounting/actions/runs/44042743089) با ۷/۷ Job موفق، شامل Build/Test، E2E و Publish ویندوز/لینوکس.
- **علت شکست اولیهٔ PR #699:** خطای CS0136 در تست SQL Server به‌دلیل نام‌های محلی تکراری `repeatedBody` و `repeated`؛ با تغییر نام به `rejectedRepeatedBody` و `rejectedRepeated` اصلاح شد. منطق تولیدی ACK تغییر نکرد.
- **PRهای مرجع #281/#282/#284:** هر سه Merge شده‌اند. Jobهای runهای ثبت‌شده در اسناد دوباره خوانده شدند و همه موفق بودند: #281 .NET هفت Job، Semgrep یک Job و Push on main چهار تحلیل؛ #282 و #284 علاوه بر آن Vendor CI یک Job نیز موفق داشتند.
- **CI پس از Merge روی pushهای main:** در این اجرا تأیید نشد. GitHub connector موجود فقط Workflow Runهای PR-triggered را فهرست می‌کند؛ برای merge SHAهای #699/#700/#701 خروجی run خالی و Combined Status خالی بود. این محدودیت نه موفقیت است و نه شکست CI روی main.

### وضعیت Provisioning و Licensing
- **#228 / #392:** قرارداد v5، نگاشت Customer-side در `CompanySetupRecords`، Apply اتمیک و `maxCompanies` در main هستند؛ allow-list ردهای شرکت‌محور Vendor نیز با #699 تکمیل شد. بااین‌حال Gate صدور v5 همچنان بسته است: `VendorProvisioningCompanyReferenceGate.CustomerConsumerReady=false` و `Provisioning:CompanyReferenceIssuance:Enabled` پیش‌فرض خاموش. Migration مشتری روی دیتابیس واقعی اجرا نشده و bootstrap مدیر Dedicated/Offline و سیاست Restore/Clone باقی‌اند.
- **#235:** کار Customer-side مستقل است؛ trust-key distribution/rotation، readiness و audit پایدار، retry/error semantics و آزمون Staging دو میزبان/دو process باقی‌اند. این موارد در PR محدود به Vendor تغییر نمی‌کنند.
- **#236/#214:** Vendor-side revocation snapshot و کنترل‌های تراکنشی در کد هستند؛ طبق D-109 همان اپراتور مجاز می‌تواند درخواست و تصمیم را ثبت کند. signer مرکزی License/Provisioning با Windows CNG/SoftwareProtected در PR #720 پیاده‌سازی و Runbook در #736 ادغام شده؛ Key Ceremony واقعی، ACL، Trust Store، rotation و recovery روی میزبان هدف هنوز تأیید نشده‌اند. HSM/KMS خارجی برای signer مرکزی اجباری نیست؛ D-055/D-057 برای offline revocation و Customer anti-rollback مستقل‌اند.
- **#393:** candidate builderهای maxCompanies، Company-scoped Module/Feature/UserSeat و Support/Update در main هستند؛ چرخه Order/OrderLine/Payment/Receivables از #722، UI فارسی RTL از #738 و درخواست/صدور Amendment امضاشده از #739 در main ادغام شده‌اند. Payment و Issuance مستقل‌اند (D-108). Company-scoped add-onها تا mapping معتبر #392 مسدودند؛ ACK/Applied و Delivery tracking اختصاصی Amendment هنوز باقی است.
- **#107:** hash-chain، checkpoint contract و Production startup guard fail-closed در main هستند؛ sink واقعی مستقل با failure domain و credential جدا، immutability/retention و recovery drill عملیاتی هنوز انتخاب/provision نشده است.
- **ریسک هویت مشتری:** `CustomerNumber` در Vendor هنوز قابل ویرایش است، درحالی‌که هنگام صدور برابر `CustomerReference` قرار می‌گیرد. این می‌تواند binding مشتری Provisioning‌شده را ناپایدار کند؛ سیاست اصلاح/تغییر آن نیازمند تصمیم مالک است و در این snapshot هیچ رفتار اجرایی حدس زده یا تغییر داده نشده است.
- **CompanyReference:** برای هر Company جدید فقط سمت سرور با `Guid.NewGuid().ToString("D")` ساخته می‌شود؛ مقدار client-supplied برای Company جدید رد می‌شود. هنگام ویرایش، فقط reference موجود در همان draft پذیرفته و حفظ می‌شود؛ descriptor صرفاً برچسب اپراتوری است. تست‌های `NewCompanyReceivesServerGeneratedGuidDReference`، `ClientSuppliedReferenceForNewCompanyIsRejected` و `ExistingReferenceIsKeptWhenItMatchesTheSameDraft` این قواعد را پوشش می‌دهند.

**وضعیت کلی در 2026-11-21:** PRهای #739 (Rebase، tip `2d181e0d`)، #740 (Squash `b5f8c53d`)، #741 (Squash `755aeba2` از head `811fbb08`) و #742 (Squash `ac0ec741` از head `7a8c1759`) همگی در main ادغام شده‌اند؛ هیچ PR باز یا Draft کد-محور Vendor وجود ندارد. main@ac0ec74115ced3988bc609e1e50ba46866b0920f دارای .NET CI، Vendor CI، Semgrep و Push on main همگی موفق است. Gate صدور v5 و Runtime Gate طبق rollout پیش‌فرض خاموش‌اند؛ CNG مرکزی پیاده‌سازی شده اما Key Ceremony عملیاتی انجام نشده؛ sink مستقل #107 و آزمون‌های End-to-End/Production هنوز باقی‌اند. این وضعیت به معنی Production readiness یا اجرای Migration مشتری نیست.

## وضعیت جاری Vendor/Licensing و مأموریت S1-0 — 2026-11-16

**مبنای بررسی:** `main@947901bb586b6fccf2d14e432a666695ffad6e80` (ادغام PR #695). این بخش، snapshot قبلی «وضعیت جاری ماژول Vendor — 2026-11-16» (مبنا `b05c1c58`) را فقط در وضعیت PRهای #684/#686/#687 و PRهای وابستگی supersede می‌کند؛ بقیهٔ بخش‌های تاریخی سند حفظ شده‌اند.

- **PRهای زنجیرهٔ شرکت‌محور، همگی merge شده‌اند:** #679 (`47e53225`)، #680 (`e2297b41`)، #682 (`ce209432`)، #683 (`b05c1c58`)، #684 (`5f4baf82` — schema `CompanySetupRecords` و Migration `20261116070805_AddCompanySetupRecords` فقط در مخزن)، #686 (`b0eefa37` — مصرف‌کنندهٔ v5 با پذیرش، mapping، apply اتمیک و `maxCompanies` block-new)، #687 (`f8a98713` — استخراج `CustomerCompanyEntitlementResolver`). PRهای وابستگی #692 (jsdom 31 با اصلاح تست `WorkspaceTabStatus.test.tsx`)، #693، #694، #695 نیز merge شده‌اند. نتیجهٔ CI برای SHA ادغام #687 (`f8a98713`) یکدست موفق نبود: `build-and-test` ناموفق شد ([Run](https://github.com/hamidreza1394/Accounting/actions/runs/43825817796/job/133159390504))؛ `publish`، `publish-windows` و `e2e` نیز در همان Run به‌صورت `skipped` ثبت شدند. چک‌های `build-and-test` مربوط به #684 و #686 موفق بودند؛ وضعیت CI هر PR باید جداگانه ارزیابی شود.
- **گیت صدور v5 بسته است:** `VendorProvisioningCompanyReferenceGate.CustomerConsumerReady=false` و `Provisioning:CompanyReferenceIssuance:Enabled` پیش‌فرض خاموش؛ در این SHA هیچ بستهٔ v5 عملیاتی صادر نمی‌شود و هیچ تغییر تنظیمی برای بازکردن آن مجاز نیست مگر در مأموریت مستقل با تأیید مالک. Migration مشتری روی دیتابیس واقعی اجرا نشده است.
- **مأموریت S1-0 (Issue #696):** ممیزی مستندات Vendor/Licensing انجام و تصمیم‌های مالک محصول در شش ADR جدید **D-097..D-102** (پشتیبانی/Update مستقل، انقضای Cloud، فعال‌سازی مجدد سخت‌افزاری، سقف نشست هم‌زمان، Update با تأیید، اطلاعیه و CRM سبک) ثبت شد؛ پرسش‌های باز در OD-20..OD-26؛ هم‌ترازی LICENSING*.md، ROADMAP، AGENT_COORDINATION، INDEX و WORK_LOG در PR مستنداتی این Issue. این PR فقط مستندات است: بدون کد اجرایی، Entity، API، UI، Migration، جدول، تنظیم Runtime یا تغییر کلید امضا؛ وضعیت ادغام آن در تاریخچهٔ PR #697 ثبت می‌شود.
- **به‌روزرسانی 2026-12-25 (D-167، در شاخهٔ کاری، هنوز Merge نشده):** قفل کدی صدور v5 باز شد؛ پرچم تنظیمات همچنان پیش‌فرض خاموش است. دو بند «گیت صدور v5 بسته است» پس از Merge دیگر فقط دربارهٔ پیش‌فرض تنظیمات درست‌اند.
- **Trade:** همچنان `DenyAllTradeModuleEntitlement` (fail-closed)؛ اتصال entitlement واقعی در #401 باقی است.
- **اصلاح تکمیلی پیش از Merge (تصمیم مالک پروژه، 2026-11-16):** مالکیت فنی حوزه‌ها از انتخاب عامل اجرایی تفکیک شد — هیچ زیرسیستم یا بخشی منحصراً یا دائماً به عامل هوش مصنوعی خاصی (GLM، Claude، ChatGPT و غیره) واگذار نشده و اسناد فقط «مالکیت حوزه فنی و قراردادهای بین‌بخشی» را ثبت می‌کنند (بخش جایگزین‌شدهٔ `LICENSING_IMPLEMENTATION_PLAN.md`، قاعدهٔ ۱۱ `AGENT_COORDINATION.md`). شماره ADR بعدی در `AGENTS.md` §5.1 فقط از انتهای واقعی `DECISIONS.md` تعیین می‌شود و عدد ثابت حذف شد.
- **محدودیت این به‌روزرسانی:** تغییر فقط مستنداتی است؛ Build/Test محلی اجرا نشده (قابلیت جدیدی اضافه نشده) و شواهد CI به Runهای merge قبلی ارجاع می‌دهد.

## وضعیت جاری معماری Tenant/Company و S3 — 2026-11-14

- PR #648 / D-087 در `2026-11-14T07:58:56Z` ادغام شد؛ PR #650 هم‌راستاسازی اسناد در `2026-11-14T09:19:13Z` ادغام شد. مبنای ممیزی جاری: `main@b4d38c0999ff1db7c2f8cc9bb78da1c55b27a6ad`.
- D-087 پذیرفته شده است: Tenant مرز مشتری/فضای داده و Company شرکت عملیاتی داخل Tenant است؛ Shared Database و Dedicated Database از یک مدل منطقی و کنترل دسترسی استفاده می‌کنند.
- کد و Schema هنوز تاریخی‌اند: Entity مستقل Tenant وجود ندارد؛ Company فاقد TenantId است و TenantId در چند Entity عملاً Company.Id را نگه می‌دارد. گذار کد/Schema هنوز NotImplemented است.
- ممیزی ایستای منبع کد: Snapshot هسته ۳۳ نگاشت جدول و ۲۰ Migration اصلی؛ Snapshot Trade پنج نگاشت جدول و یک Migration اصلی (سه جدول ایجادشده) دارد. این اعداد از Source/Snapshot هستند و وضعیت دیتابیس واقعی را اثبات نمی‌کنند.
- مسیر دسترسی فعلی نیز legacy است: CompanyAccessService و WorkContextService، TenantId را به‌عنوان CompanyId تفسیر می‌کنند؛ عضویت، نقش، FiscalPeriod و HR به همین قرارداد متکی‌اند. در Trade نیز TradeEntity فقط TenantId دارد.
- Migration Host: PR #665 (ادغام `2026-11-14T19:13:07Z`، `main@1c0eec0`) `DatabaseMigrationHost` را افزود؛ `--migrate` فقط Core و `--migrate --include-trade` اول Core سپس Trade را اجرا می‌کند (شکست Core مانع Trade؛ کد خروج `0..4`؛ `sp_getapplock`؛ بدون Baseline خودکار). هنوز حل‌نشده: اتصال به Entitlement، سیاست Shared/Dedicated، سیاست Trade در نصب فاقد مجوز، رویهٔ Backup/Recovery (OD-17 / D-094 `Proposed`).
- بازبینی اولیه V3.2: گروه B و گزارش‌های R01–R10 هنوز TenantId=Company/OwnerCompany را فرض می‌کنند؛ گروه C باید Tenant و هر دو Company طرف رابطه را جداگانه کنترل کند. V3.2 همچنان Proposed است؛ D-086 فقط قواعد مشخص کسب‌وکار را Accepted کرده است.
- 2026-11-18: ممیزی مالکیت Tenant/Company و آمادگی S3 در `TRADE_TENANT_COMPANY_AUDIT.md`، `TRADE_DECISION_RECONCILIATION.md` و `TRADE_S3_READINESS.md` ثبت شد (فقط مستندات، `Proposed` تا تأیید مالک). D-104 (رابطهٔ یک‌به‌یک Proforma/OrderRegistration) Accepted و NotImplemented است. S3-0 همچنان بسته نشده و D-090..D-096 Proposed هستند.
- موارد باز: اجرای اسکریپت read-only روی SQL Server و خواندن دو Migration History واقعی؛ تکمیل inventory تمام مسیرهای داده؛ تعیین منبع معتبر Company→Tenant؛ قرارداد migration host؛ ERD و طرح گذار مرحله‌ای. CustomerBoundaryId یا عضویت گروه منبع Tenant نیست.
- هیچ Entity، API، Migration، Schema، داده یا تنظیم runtime در این ممیزی تغییر نکرده است.

## وضعیت تصمیم‌ها و S3-0 پس از #666، #668 و #669 — 2026-11-15

- **D-088** (OD-1، `Accepted`): PR #666 در `2026-11-15T05:40:10Z` (`6426af1`) و پیاده‌سازی PR #668 در `2026-11-15T05:57:57Z` (`b6ea191`) ادغام شد. پیاده‌سازی **Partial** است. باقی‌مانده: دلیل اجباری برای اصلاحات مدیریتی؛ فیلد دلیل در Razor؛ حفاظت سطح پایگاه‌داده از `SecurityAuditEvent` (نیازمند تصمیم Schema)؛ ممیزی مسیرهای باقی‌مانده (مثلاً Razor Roles)؛ آزمون خرابی ثبت ممیزی و fail-closed؛ تطبیق استثنای D-071 با بند ۴ D-088.
- **D-089** (OD-6/OD-6a، `Accepted`): PR #669 در `2026-11-15T06:25:21Z` (`9eb281b`). پیاده‌سازی **NotImplemented**: Entity/جدول Tenant، نگاشت `CustomerReference → TenantId`، اعتبارسنجی امضا و Bootstrap ساخته نشده‌اند. چهار شفاف‌سازی `Proposed` (عامل Bootstrap، درخواست در حال انتظار هنگام تغییر نگاشت، ساخت Company، شناسهٔ نصب) نیازمند تأیید مالک است.
- **S3-0d-b:** inventory ایستای تکمیلی در PR #670 ارائه شده؛ Done نیست تا ادغام و تأیید مالک؛ Verified نیست.
- **OD-11/12/13/14/17:** در PR #671 (D-090..D-094) `Proposed`.
- کد و Schema همچنان legacy است؛ هیچ Schema، Migration، Backfill یا تغییر Runtime در این هم‌ترازی انجام نشد.

## وضعیت S3-0e تا S3-0h (طرح گذار Tenant/Company) — 2026-11-14

- چهار handoff در `docs/handoffs/` ثبت شد: `ISSUE-397-s3-0e-tenant-company-ownership-audit.md` (ممیزی مالکیت)، `...-s3-0f-tenant-company-migration-design.md` (طرح Migration)، `...-s3-0g-tenant-company-technical-validation.md` (اعتبارسنجی فنی با آزمایش‌های ایزوله خارج از Repo) و `...-s3-0h-consolidated-tenant-company-migration-plan.md` (طرح تجمیعی، ثبت تصمیم‌ها OD-1..OD-18، گیت‌ها و PR-0).
- وضعیت: همهٔ این خروجی‌ها **Proposed** هستند؛ پیاده‌سازی **NotImplemented** است. تصمیم‌های باز Accepted نشده‌اند و D-087 بدون تغییر Accepted باقی است.
- کد و Schema همچنان legacy است (Company=Tenant؛ ستون‌های `TenantId` مقدار `Company.Id` دارند). هیچ جدول/ستون Tenant، Backfill یا Migration Tenant ساخته نشده (تغییر migration host فقط در #665 به دستور صریح مالک انجام شد) و گیت S3-0g در ROADMAP برقرار است.
- نتایج آزمایش‌های S3-0g فقط در handoff همان مرحله و با برچسب‌های اجرا/اجرا‌نشده ثبت شده‌اند؛ آزمایش‌ها بخشی از Repo نیستند و هیچ تست اجرا‌نشده‌ای به‌عنوان پاس گزارش نشده است.
- نام‌گذاری: ردیف‌های S3-0e/f/g در ROADMAP سرفصل‌های Roadmap‌اند و با نام خروجی‌های کاری handoffها یکی نیستند؛ توضیح در ROADMAP، ردیف S3-0h.

# وضعیت جاری ماژول Vendor — 2026-11-16

**مبنای بررسی:** `main@b05c1c58c5ff9830b10fb0034354ab8309da9b0d`؛ PR #683 در `2026-11-15T17:21:09Z` ادغام شده است.

## GitHub و CI

- **main:** SHA بالا؛ چهار Workflow پس از Merge #683 کامل و موفق‌اند: Vendor CI [43740624610](https://github.com/hamidreza1394/Accounting/actions/runs/43740624610) با ۳/۳ Job، .NET CI [43740624547](https://github.com/hamidreza1394/Accounting/actions/runs/43740624547) با ۷/۷ Job، Semgrep [43740624503](https://github.com/hamidreza1394/Accounting/actions/runs/43740624503) با ۱/۱ Job و Push on main / CodeQL [43740624071](https://github.com/hamidreza1394/Accounting/actions/runs/43740624071) با ۴/۴ تحلیل موفق. در این SHA هیچ Job ناموفق یا در حال اجرا نیست.
- **PRهای باز در بررسی نهایی این اجرا:** #684 (Customer schema برای #392؛ جدا از Vendor؛ head `aeadd602c0e3fc5e0b9569f00fbf9988586964c5`) و #685 (همین PR مستنداتی). #684 هنوز ادغام نشده؛ CI پس از اصلاح تست شمارش شرکت در حال اجراست و schema approval صریح در Issue/ADRهای پذیرفته‌شده یافت نشد؛ تا ثبت approval و تکمیل review ادغام نمی‌شود.
- **PRهای مرجع #281/#282/#284:** هر سه واقعاً ادغام شده‌اند. #281 با merge SHA `2ee1edc52904833bc28eead5a679185377363c24` پس از Merge دارای .NET CI هفت Job موفق، Semgrep و چهار تحلیل Push on main موفق است. #282 با merge SHA `f4a0462b0972e7686a686eca0febfaee680baecf` و #284 با merge SHA `81ed5f64ed86ebbae47a433cea63e3655cb1d24b` هرکدام پس از Merge دارای .NET CI هفت Job، Vendor CI یک Job، Semgrep و چهار تحلیل Push on main موفق هستند.
- **#284 — ترتیب مجوزدهی Approval:** کد جاری در `VendorApprovalEndpoints` ابتدا منبع هدف را resolve و دسترسی به همان Customer/Installation یا منبع را بررسی می‌کند؛ فقط پس از مجوزدهی، RowVersion، وضعیت Pending و self-approval بررسی می‌شوند. هدف ناموجود/غیرقابل‌دسترسی 404 می‌گیرد. تست HTTP/SQL Server با هدف Provisioning دارای Customer/Installation ناسازگار و RowVersion کهنه، 404 را اثبات می‌کند. PR و CI پس از Merge موفق‌اند؛ این اصلاح Verified است.
- **#282 — اعتبارسنجی پیش از Signing:** اعتبارسنجی کامل قرارداد Provisioning پیش از درخواست امضا در main است؛ CI پس از Merge روی SHA واقعی موفق است.
- **PR #677:** مستندات Vendor در `2026-11-15T09:43:56Z` با merge SHA `990e8152b701d39b55cee502bc1508458582d635` ادغام شد؛ .NET CI، Semgrep و Push on main پس از Merge موفق‌اند. چون PR فقط مستندات بود، Vendor CI جداگانه اجرا نشد.
- **زنجیرهٔ صدور شرکت‌محور:** PR #679 قرارداد Provisioning v5 را با merge SHA `47e532258bb514d519fc42a094ecdc8977c18750` ادغام کرد؛ PR #680 تغییرناپذیری CompanyReference را با `e2297b41f5c39fe5d2946e4bfbd21e8ca082de2a`؛ PR #682 اجرای صدور اولیهٔ LicensePayload v2 را با `ce2094321e881d488f953c2ea3276b1f302d29bc`؛ و PR #683 آماده‌سازی Vendor برای Provisioning v5 را با SHA فعلی main ادغام کرد. برای هر چهار merge، .NET CI، Vendor CI، Semgrep و Push on main روی merge SHA موفق‌اند. Issue #681 با PR #682 بسته شده است.

| PR | .NET CI پس از Merge | Vendor CI پس از Merge | Semgrep | Push on main |
|---|---|---|---|---|
| #281 | [۷/۷ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40843230825) | — | [موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40843230797) | [۴/۴ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40843230369) |
| #282 | [۷/۷ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40843073694) | [۱/۱ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40843073693) | [موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40843073640) | [۴/۴ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40843073179) |
| #284 | [۷/۷ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40845416352) | [۱/۱ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40845416309) | [موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40845416374) | [۴/۴ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/40845416241) |
| #677 | [۷/۷ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43700647178) | — (مستندات) | [موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43700647179) | [۴/۴ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43700646440) |
| #679 | [۷/۷ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43725654119) | [۳/۳ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43725654179) | [موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43725654131) | [۴/۴ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43725653921) |
| #680 | [۷/۷ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43728442348) | [۳/۳ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43728442410) | [موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43728442431) | [۴/۴ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43728441807) |
| #682 | [۷/۷ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43733309583) | [۳/۳ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43733309527) | [موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43733309553) | [۴/۴ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43733309122) |
| #683 | [۷/۷ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43740624547) | [۳/۳ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43740624610) | [موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43740624503) | [۴/۴ موفق](https://github.com/hamidreza1394/Accounting/actions/runs/43740624071) |

## وضعیت شکاف‌های Vendor

- **#228 — Provisioning/Purchased Subsystems:** قرارداد `CustomerProvisioningPayload` فعلی (عملیاتی) schema v4 است و v5 فقط در قرارداد وجود دارد (بدون صدور عملیاتی)؛ canonical نسخه‌های v1-v3 ثابت مانده و v4 فقط LicenseId/Sequence را افزوده است. CompanyReference در v4 وجود ندارد. **به‌روزرسانی 2026-11-15 (#392 PR-2، `Implemented` — Merge شده در PR #686 (2026-11-16) با CI سبز؛ صدور عملیاتی غیرفعال):** قرارداد v5 با `companyReference` از PR #679 در `Licensing.Contracts` موجود است و Vendor اکنون مسیر آماده‌شدهٔ v5 را دارد (انتخاب مرجع فقط از Payload v2 امضاشده، Payload/Binding/Export/Idempotency آگاه از v4 و v5) اما پشت Gate دوکلیدی پیش‌فرض خاموش (`Provisioning:CompanyReferenceIssuance:Enabled` و قفل کدی `CustomerConsumerReady=false`)؛ بنابراین هیچ بستهٔ v5 عملیاتی صادر نمی‌شود. Customer هنوز v5 را رد می‌کند و Mapping/Apply ندارد (`NotImplemented`). `VendorProvisioningLicenseResolver` برای LicensePayload v2 با `provisioning_company_reference_mapping_required` fail-closed متوقف می‌شود و CompanyEntitlements را به سطح Installation flatten نمی‌کند. `ParentCompanyReference` در مسیر جاری به RequestId یک provisioning والدِ Confirmed اشاره دارد و جایگزین CompanyReference نیست. #392 مالک mapping معتبر CompanyReference به Company محلی و schema review مشتری است؛ D-089 پذیرفته شده اما Tenant mapping/Bootstrap هنوز پیاده نشده‌اند. قرارداد v5 بدون consumer سازگار #235 و تصمیم #392 نباید صادر شود؛ همین قاعده با Gate بالا در کد اعمال شده است.
- **#393 — Purchased Add-ons:** candidate builderهای maxCompanies (#527)، Company-scoped Module/Feature/UserSeat (#558) و تمدید مستقل Support/Updates (#565) در main هستند. SalesOrder، OrderLine، PaymentRecord و PaymentAllocation در مدل runtime وجود ندارند؛ persistence خرید، Payment Evidence، approval اختصاصی amendment و وضعیت‌های Purchased/Delivered/Acknowledged هنوز NotImplemented هستند. نوع مدرک پرداخت، نقش تأییدکننده و state transitionها باید پیش از پیاده‌سازی تصویب شوند؛ درگاه پرداخت و Ledger موازی لازم نیستند.
- **#214 — Maker-Checker/Revocation:** Vendor-side signed snapshot، trust set مستقل، sequence تراکنشی، immutable history، maker-checker، audit transaction و export در PR #375 موجودند. Customer runtime enforcement و anti-rollback/recovery در #235/#364 جداگانه باقی است. اصلاح ترتیب مجوزدهی Approval در #284 نیز پس از Merge تأیید شد.
- **#236 — Signer:** PKCS#11 و SoftHSM برای Development/Test وجود دارند؛ default signer unavailable/fail-closed است. PR #649 ثبت Audit انتخاب Hardware Assurance در Startup را اضافه کرد، اما این رخداد اثبات وجود HSM نیست. هیچ KMS/HSM واقعی، token، module path عملیاتی، identity یا credential provision نشده است؛ provider Production حدس زده نمی‌شود.
- **#235:** package verifier، trust store عمومی، claim/replay اتمیک، idempotent retry و signed ACK پایه در main وجود دارند. trust distribution/rotation، durable readiness/audit، retry/error hardening، آزمون واقعی دو میزبان/دو OS و offline backup/restore/recovery باقی‌اند. این تغییرات فقط در PR مستقل Customer-side انجام می‌شوند.
- **#107 — Audit checkpoint:** HashVersion، verifier version dispatch، uniqueness، Development/Test file store و regression چندپردازه‌ای موجودند. Production startup guard در نبود sink مستقل fail-closed است؛ اما sink واقعی با failure domain مستقل، هویت/credential جدا، immutability/retention، alerting و recovery drill هنوز انتخاب/اجرا نشده است.
- **#392 — Company binding:** mapping مات و پایدار CompanyReference به Company محلی و هر Customer schema/migration هنوز نیازمند review و تأیید جداگانه است. **وضعیت 2026-11-15:** سمت Vendor (PR-2) آماده و Gate‌شده است؛ جدول Mapping، Customer Apply v5، `maxCompanies` و Bootstrap `NotImplemented` و نیازمند تأیید Schema/تصمیم‌اند. هیچ نگاشت یا Tenant از روی CustomerReference/CompanyId حدس زده نمی‌شود. **به‌روزرسانی 2026-11-16 (بازسازی، `Implemented` — Merge شده در PR #684 و #686 (2026-11-16) با CI سبز؛ صدور Vendor همچنان خاموش):** طبق طرح مصوب مالک، Schema مشتری (`CompanySetupRecords`، Migration `20261116070805`، ایندکس یکتای BIN2) و مصرف‌کنندهٔ v5 (Verifier با `allowCompanyReference`، Apply اتمیک Company+Record، ترتیب Entitlement→Duplicate→Capacity، چهار کد رد جدید با Replay قطعی، `maxCompanies` به‌صورت شمارش کل شرکت‌های نصب با سیاست block-new طبق D-059 §2/§6) پیاده شدند. Bootstrap مدیر از زیرساخت موجود v1–v4 استفاده می‌کند (PR جدیدی ندارد)؛ Gate Vendor دست‌نخورده است و گسترش allow-list ACK سمت Vendor یک PR مستقل نیازمند تأیید مالک است.

## محدودیت‌ها و گام بعدی

- این snapshot بر مبنای GitHub API در 2026-11-16 تهیه شده است. هیچ PR بازی مشاهده نشد؛ Issueهای #228، #214، #236، #107، #235، #392، #393 و #384 همچنان بازند.
- گام فنی بعدی برای #228/#392، تکمیل mapping و Customer consumer در PRهای جداگانه با schema approval است؛ تا آن زمان Gate v5 نباید باز شود. #393 پس از تصویب Payment Evidence/approver/state transitions ادامه می‌یابد.
- KMS/HSM واقعی و sink مستقل #107 فقط پس از انتخاب مقصد، هویت و credential معتبر قابل پیاده‌سازی‌اند. تا آن زمان هیچ ادعای Production-ready یا provisioning end-to-end تأییدشده مطرح نمی‌شود.
- هیچ Customer `Server/**`، Customer DB/Migration، secret، private key، password یا password hash در این به‌روزرسانی تغییر نکرده است.

## یافتهٔ امنیتی خارج از محدوده

- لاگ Job ‏`build-and-test` در .NET CI فعلی main (run [43385807523](https://github.com/hamidreza1394/Accounting/actions/runs/43385807523)) شامل فرمان ساخت SQL Server تستی و آرگومان `sqlcmd -P` است؛ مقدار رمز در این سند بازنشر نشده است. Vendor CI runهای بررسی‌شده چنین markerهایی نداشتند. اصلاح `.github/workflows/dotnet.yml` خارج از محدوده PR Vendor است و در این بازبینی تغییر نکرده؛ باید به‌صورت کار CI مستقل رسیدگی شود.

## محدودیت‌ها و گام بعدی

- این بازبینی فقط وضعیت و handoff را همگام می‌کند؛ هیچ کد اجرایی، `Server/**`، Customer consumer، Customer DB، Customer migration، private key، password، password hash یا credential تغییر نکرده است.
- Build/Test محلی و `git diff --check` محلی اجرا نشدند؛ checkout/runner محلی در این اجرا در دسترس نبود. شواهد موفقیت فقط به Runهای PR-head و Job/Logهای لینک‌شده محدود است.
- شواهد push پس از Merge #281/#282/#284/#649 و CI کامل main@53dd2e از GitHub تازه خوانده شد و در بالا با Run ID ثبت شده است. در snapshot head `a3c00a6`، Required Checkهای `client` و `build-and-test` هنوز در حال اجرا و Code Owner review نیز غایب بود؛ Merge انجام نمی‌شود.
- گام بعدی #228: پس از تعیین mapping و schema در #392 و هماهنگی نسخهٔ consumer در #235، قرارداد نسخه‌دار CompanyReference را جداگانه طراحی و تست کنید؛ تا آن زمان v2 fail-closed باقی بماند. (2026-11-15: سمت Vendor آماده است و با Gate خاموش همان fail-closed باقی می‌ماند؛ روشن‌شدن فقط پس از PR مصرف‌کنندهٔ Customer و تغییر هم‌زمان `CustomerConsumerReady` و تستش.)
- گام بعدی #393: پس از تصویب مدرک پرداخت، هویت تأییدکننده و transitionها، مدل حداقلی Order/OrderLine و PaymentReference را در Vendor DB و PR مستقل پیاده کنید؛ بدون gateway یا Ledger موازی.
- #236 به انتخاب و provision واقعی KMS/HSM و Key Ceremony؛ #107 به انتخاب sink مستقل و هویت جدا؛ #235 به Staging دو میزبان و recovery drill وابسته است.
- تا رفع موانع، هیچ ادعای Vendor Production-ready یا provisioning end-to-end تأییدشده مطرح نمی‌شود.

---

# snapshot تاریخی وضعیت Vendor — 2026-11-08

**مبنای بازبینی:** شاخه `main`، SHA `da8ed012074f8439cb836ea4ae190e3ad2fc542e`. این SHA شامل merge commit مربوط به PR #565 است؛ GitHub Compare نشان می‌دهد main از merge commit #565 به بعد ۵۵ commit جلوتر و صفر commit عقب‌تر است.

## وضعیت GitHub و CI تأییدشده

- **CI شاخه main روی SHA بالا:** ۱۲ Check Run، همگی موفق: .NET build/test، E2E، Linux/Windows publish، client، secret scan، publish scripts، چهار تحلیل CodeQL و Semgrep.
- **PRهای مرجع #281، #282 و #284:** ادغام‌شده؛ post-merge checks به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ موفق. به‌ویژه #282 و اصلاح ترتیب authorization در #284 روی merge commitهای واقعی تأیید شدند.
- **PRهای مرتبط با Vendor/Licensing که post-merge تأیید شده‌اند:**

| PR | موضوع | Merge commit | Check Run پس از Merge |
|---|---|---|---:|
| #472 | License Payload v2 و Company-scoped entitlement | `61d33a1ccdccbb0c3f3a63b36fdc2197ed3f2cc9` | ۱۵/۱۵ موفق |
| #526 | اعمال offline revocation در runtime مشتری | `9966eb6dc79d40589b993f05acf99ff8dfd4786e` | ۱۲/۱۲ موفق |
| #527 | candidate افزایش maxCompanies | `2a62811acdb71bda77288356743be45356685954` | ۱۵/۱۵ موفق |
| #539 | entitlement policy سمت مشتری | `8924831dcca60d63846b980a5cc36ea06551560b` | ۱۲/۱۲ موفق |
| #546 | fail-closed برای Provisioning بدون CompanyReference | `c3404da89d97e54977ec993a20479084922ca891` | ۱۵/۱۵ موفق |
| #548 | TimeProvider در Bootstrap مدیر Vendor | `584f87dabb1ee98162c13055e28c9fa8560dcb87` | ۱۵/۱۵ موفق |
| #558 | candidate افزایش Module/Feature/UserSeat شرکت موجود | `8d9740631e715e17b6d280026a049a89a2596f3b` | ۱۵/۱۵ موفق |
| #565 | تمدید مستقل Support/Updates | `66b60cc48f6454997e260cb1244374114e2bfbd4` | ۱۵/۱۵ موفق |

- **PRهای باز فعلی:** #582، #583، #584، #585، #586 و #587؛ همگی Workspace/UI/HR هستند و هیچ PR باز Vendor وجود ندارد.
- **وضعیت ۱۰۰ اجرای اخیر Actions در زمان بازبینی:** ۸۶ موفق، ۴ در حال اجرا، ۷ لغوشده و ۳ ناموفق. سه شکست متعلق به headهای قدیمی PRهای HR/Workspace است، نه Vendor: در #586 تست Client نتوانست heading «ثبت کارمند» را پیدا کند؛ در E2Eهای #584/#585/#586 heading «فرانو - دوره مالی» پیدا نشد و لاگ SQL Server خطای 18456/State 38 برای دیتابیس FaranouE2E را نشان می‌دهد. headهای جدید این PRها مجدداً در حال اجرا بودند؛ این تغییرات خارج از محدوده Vendor هستند و در این مأموریت دست‌کاری نشدند.

## وضعیت قابلیت‌ها و شکاف‌های Vendor

- **#228 — provisioning و purchased subsystems:** Vendor برای schema v4، Customer/Installation binding، LicenseId و sequence امضاشده، Maker-Checker، signing/export و ACK پایه را دارد. اما resolver عمداً LicensePayload v2 را با `provisioning_company_reference_mapping_required` رد می‌کند؛ ماژول‌های Company-scoped هرگز به فهرست نصب‌محور flatten نمی‌شوند. رفع این مانع به نگاشت پایدار CompanyReference به CompanyId محلی و قرارداد نسخه‌دار در #392 نیاز دارد. #392 باز است و هر migration مشتری باید جداگانه بازبینی و صریحاً تأیید شود. تغییر consumer/ACK مشتری در #235 و PR مستقل باقی می‌ماند.
- **#393 — add-on/amendment:** سه pure candidate builder در main وجود دارند و post-merge CI آن‌ها سبز است: افزایش `maxCompanies` (#527)، افزایش Module/Feature/UserSeat برای CompanyReference موجود در v2 (#558)، و تمدید مستقل `supportUntilUtc`/`updatesUntilUtc` (#565). این builderها فقط candidate می‌سازند؛ Commercial Order/Payment Evidence، persistence درخواست، endpoint، maker-checker اختصاصی amendment، صدور پایدار و وضعیت‌های Purchased/Delivered/Acknowledged هنوز پیاده‌سازی نشده‌اند.
- **#214 — maker-checker/revocation:** منع self-approval، RowVersion، تراکنش، audit chain، sequence و snapshot ابطال در کد وجود دارند. تغییر status در Vendor به‌تنهایی ابطال آفلاین نصب مشتری نیست؛ اعتبارسنجی/مصرف snapshot سمت مشتری باید مستقل تأیید شود.
- **#236 — signer:** PKCS#11/SoftHSM برای Development/Staging و کنترل fail-closed وجود دارد. Production KMS/HSM و credential معتبر provision نشده‌اند؛ provider واقعی یا کلید عملیاتی حدس زده نمی‌شود.
- **#107 — independent audit checkpoint:** قرارداد sink مستقل، startup guard، startup verification، health check و file store توسعه وجود دارند. مقصد مستقل Production، credential separation، immutability/retention و recovery drill هنوز فراهم نیست. Production بدون دقیقاً یک provider مستقل ثبت‌شده باید fail-closed بماند.
- **#235 — customer consumer/ACK:** مسیر پایه consumer/claim/replay/apply/ACK در PRهای قبلی وجود دارد؛ trust distribution، durable audit/readiness، retry/error semantics و آزمون عملیاتی دو میزبان مستقل باقی‌اند. هیچ‌یک نباید در PR محدود به Vendor قرار گیرد.
- **#390 و #391:** قرارداد Company-scoped و entitlement policy پیاده‌سازی و Issues بسته شده‌اند. #389 تصمیم والد D-059/D-060 را نگه می‌دارد؛ #392، #393، #394 و #396 همچنان کارهای باز مرحله‌ای‌اند.

## آخرین تغییر Vendor

- PR #546، #548، #558 و #565 در main ادغام شده‌اند و Check Runهای پس از Merge آن‌ها به‌ترتیب ۱۵/۱۵، ۱۵/۱۵، ۱۵/۱۵ و ۱۵/۱۵ موفق‌اند.
- PR #565 در `2026-11-07T08:46:47Z` ادغام شد. candidate تمدید Support/Updates اکنون در main است؛ تست محلی در آن نشست اجرا نشده بود، اما Vendor CI، .NET CI، E2E، Linux/Windows publish، Secret Scan، Semgrep و CodeQL پس از Merge موفق شدند.
- هیچ ادعای Production readiness برای signer، audit sink یا provisioning v2 مطرح نیست.

---

### بازبینی 2026-11-11 — تأیید CI پس از PR #633

- **مبنای جاری:** `main@3b103a5875a9668bf0c07d305a91685db3fb1db7`؛ این SHA، Merge commit واقعی PR #633 است.
- **PR #633 / Issue #632:** hardening اسرار Vendor CI در 2026-11-10 ادغام شد. پس از Merge، Vendor CI run [42783806157](https://github.com/hamidreza1394/Accounting/actions/runs/42783806157)، .NET CI run [42783805952](https://github.com/hamidreza1394/Accounting/actions/runs/42783805952)، Semgrep run [42783805757](https://github.com/hamidreza1394/Accounting/actions/runs/42783805757) و Push on main run [42783805332](https://github.com/hamidreza1394/Accounting/actions/runs/42783805332) همگی موفق‌اند.
- **Vendor CI:** هر سه Job شامل build/test/package و regression قفل فایل checkpoint روی Ubuntu و Windows موفق‌اند.
- **.NET CI:** هر هفت Job شامل Secret Scan، Client، Publish Scripts، Build/Test، E2E و انتشار Linux/Windows موفق‌اند. لاگ Build/Test: Build succeeded، صفر خطا؛ ۱۱۹۱ تست، ۱۱۸۳ موفق، صفر ناموفق و ۸ Skip. ۳۱۷۸ هشدار Build نیز ثبت شده و به‌عنوان صفر هشدار گزارش نمی‌شود.
- **بازبینی Mergeهای مرجع:** PR #281 (سه Workflow)، #282 (چهار Workflow) و #284 (چهار Workflow) روی Merge SHAهای واقعی خود post-merge موفق‌اند. PR #613 نیز روی Merge SHA خود Vendor CI، .NET CI، Semgrep و Push on main موفق دارد؛ چهار تحلیل CodeQL آن در گزارش CI همان Merge موفق ثبت شده‌اند.
- **وضعیت #228:** Provisioning schema همچنان v4 است و CompanyReference را حمل نمی‌کند؛ resolver برای LicensePayload v2 عمداً با `provisioning_company_reference_mapping_required` fail-closed می‌شود. رفع آن به تصمیم/طراحی binding در #392 وابسته است؛ هیچ Customer migration یا تغییر `Server/**` در این بازبینی انجام نشده است.
- **مرزبندی Production:** signer واقعی KMS/HSM در #236 و sink مستقل Production در #107 هنوز به provider/هویت/credential و سیاست عملیاتی مصوب نیاز دارند. هیچ provider یا credential فرضی اضافه نشده است.
- **محدودیت:** در این بازبینی تست محلی اجرا نشد؛ وضعیت Verified فوق فقط به Runهای واقعی GitHub Actions روی SHAهای ذکرشده متکی است.

## وضعیت ماژول بازرگانی خارجی — S0/S1 (2026-10-31)

- **Foundation:** PR #398 ادغام‌شده در main، commit `6c09765cefe8742668c34deda1c86b881f970332`. پروژه‌های Trade.Domain/Application/Infrastructure، schema پیش‌فرض trade، قراردادهای authorization/entitlement و adapter اولیه در کد وجود دارند.
- **شواهد CI:** طبق بررسی PR #398، هر ۱۲ check نهایی موفق بوده‌اند؛ این شواهد فقط بنیاد و تست‌های همان PR را پوشش می‌دهد و به معنی تکمیل API/use case یا عملیات تجاری نیست.
- **تصمیم‌ها:** D-061/D-062 حفظ شده‌اند؛ D-063 در Issue #399 تصمیم‌های مالکیت Voyage، ادامه پرونده بین دوره‌ها، گزارش چندشرکتی موج اول و enforce لایسنس از S1 را ثبت می‌کند.
- **S1 / Issue #402:** در شاخه `feat/issue-402-trade-permission-catalog` کاتالوگ strongly-typed شامل ۴۶ مجوز اولیه و Migration داده‌ای `20261031140000_SeedTradePermissionCatalog` اضافه شده است. تست واحد و تست Integration مخصوص SQL Server نیز نوشته شده‌اند؛ هنوز Build/Test/CI این شاخه اجرا و تأیید نشده‌اند.
- **رفتار Migration:** فقط PermissionDefinitions درج می‌شود؛ هیچ CompanyRolePermission یا تخصیص نقش ایجاد نمی‌شود. Down فقط ردیف‌های متعلق به همین Migration را که هیچ نقش شرکتی به آن‌ها ارجاع نداده حذف می‌کند.
- **موارد باقی‌مانده S1:** entitlement runtime و API/route gating در #401 (وابسته به قرارداد #390 و مسیر پذیرش/اعتبارسنجی #384)، و UI تخصیص مجوزها. کاتالوگ به‌تنهایی مجوزدهی عملیاتی را فعال نمی‌کند.
- **محدودیت Migration:** Migration فقط به مخزن افزوده شده و روی هیچ دیتابیس مشتری اجرا نشده است. Migrationهای TradeDbContext و ثبت DI/design-time آن همچنان در کار بعدی هستند.
- **S1-a (Issue #403، شاخه `feat/issue-403-trade-access-gate`):** دروازه دسترسی Trade با ترتیب نشست ← عضویت ← WorkContext/دوره ← entitlement ← مجوز، `DenyAllTradeModuleEntitlement` و endpoint capabilities پیاده‌سازی شده‌اند. وضعیت: Implemented محلی؛ تست‌های محلی موفق، CI و SQL Server اجرا نشده؛ Verified نیست. **Blocked:** استخراج entitlement `TRADE_IMPORT` از LicenseEnvelope به #390 و حالت لایسنس runtime وابسته است؛ تا آن زمان Trade در همه محیط‌ها بسته است.

- **به‌روزرسانی 2026-11-13 (بستن مرحلهٔ صفر؛ جایگزین وضعیت‌های «شاخه/Implemented محلی/Blocked» بالا، که تاریخی‌اند):** #402 و #403 بسته و در `main` ادغام شده‌اند (PR #405/#407/#554)؛ #390 بسته؛ #391 بسته (موتور خالص تصمیم، PR #534؛ اتصال runtime انجام نشده)؛ #404/#405/#406 بسته. **باز:** #401، #384، #392، #228 (فقط مانع فعال‌سازی Production، نه توسعهٔ S2/S3؛ جدول در `ROADMAP.md`). Migration ایجاد جدول‌های `trade` هنوز نیست؛ API/UI عملیاتی Trade نیست. `main` پیش از ادغام PR #637 برابر `fbe4b59f` بود (تغییرات پس از `0c9ecff7` فقط D-078). تصمیم‌ها: D-080 (پیش‌فاکتور/ثبت‌سفارش؛ شرط S3): **P-1 گزینهٔ الف `Accepted`** (ImportCase جدید با `ReplacesImportCaseId`)، **سایر بندها `Proposed`+`NeedsApproval`**، **P-2 تا P-5 باز**، D-081 `Accepted` (مسیرها و دامنهٔ نسخهٔ اول؛ شرط S2). ممیزی پایه S0-4 (2026-11-13؛ یک بار؛ کار‌درخت با پایهٔ `0c9ecff7`؛ نتیجهٔ واقعی با تفکیک): **موفق:** Restore؛ Build Release (۰ خطا، ۳۱۷۸ هشدار)؛ `dotnet test` روی SQL Server 2022 واقعی (کانتینر موقت) ۱۱۹۱ تست = ۱۱۸۱ موفق، ۰ شکست، ۱۰ Skip (ویژهٔ Windows)؛ تست‌های Trade ۷۶ موفق/۱ Skip؛ `check_static_assets.py`؛ ClientApp `typecheck`، `build`، `check:offline`. **شکست:** `dotnet test` بدون SQL Server = ۱۱۱۷ موفق، **۲ شکست** (`SafeExceptionRealApplicationTests`)، ۷۲ Skip (با SQL Server برطرف شد)؛ ClientApp `npm test` = ۱۰۵۴ موفق و **۳ شکست در ۲ فایل** (`securityAuditClient.test.ts`: ۱، `SecurityAuditPage.test.tsx`: ۲؛ `object.stream is not a function`؛ دوبار تکرار شد؛ علت و وضعیت روی `main`/CI بررسی نشد). **اجرا نشد:** تست E2E (Playwright). هیچ‌یک از این نتایج `Verified` برای قابلیت Trade نیست؛ فقط وضعیت پایهٔ مخزن است. جزئیات در `docs/handoffs/ISSUE-UNNUMBERED-trade-phase0-design-closure.md`. این اجرا `Verified` برای قابلیت جدید نیست؛ فقط وضعیت پایهٔ مخزن است. **تکمیل 2026-11-13:** D-082 (`Accepted`؛ استاندارد انتخاب اطلاعات و ایجاد سریع، همهٔ زیرسیستم‌ها، `NotImplemented`) و D-083 (`Proposed`+`NeedsApproval`؛ چرخهٔ عمر/حذف/غیرفعال‌سازی اطلاعات پایه) ثبت شدند؛ فقط مستندسازی، بدون کد.
- **به‌روزرسانی 2026-11-13 (S2-1..S2-3):** S2-1 (Migration `InitialTradeMasterData`، #641)، S2-2 (داده‌های مرجع، #640) و S2-3 (مدیریت Party: API، UI `/trade/parties`، سایدبار، #643، SHA ادغام `1fbe1e306aaa342d9bf294ff82bdf08f1488bcdd`) در `main` ادغام شده‌اند؛ CI روی head آزمایش‌شدهٔ #643 سبز و Trade 166/166 روی SQL Server واقعی (`Verified` برای این برش در سطح CI/تست؛ E2E روی Party و Kestrel واقعی اجرا نشده). Trade در تولید با Entitlement بسته غیرفعال است و Migrationهای Trade هنوز توسط میزبان در نصب مشتری اعمال نمی‌شوند (تصمیم مالک باز). S2-4 (کالا: API، UI `/trade/products`، سایدبار «کالاها»، #644، SHA ادغام `6fa65e9e2f0acaa59b39dc46ab69bd1b1a7e6d4c`) نیز ادغام شد؛ CI روی head آزمایش‌شده سبز و Trade 233/233 روی SQL Server واقعی در سه اجرا (تست مرورگر/E2E برای کالا اجرا نشده). D-085 `Proposed`+`NeedsApproval`.

---

# وضعیت اجرایی مرحلهٔ اول — به‌روزرسانی 2026-10-31

**مبنای این به‌روزرسانی:** main پس از ادغام PR #382؛ merge commit برابر `f4027d83d1275204167464928c54ed9a185a68bf`.

- **PR #366 / Issue #364:** state store پایدار مشتری، migration مستقل مشتری، TPM NV Extend adapter برای Windows/Linux، recovery و تست‌های SQL Server اضافه و ادغام شده‌اند. CI نهایی PR #366 سبز بوده است؛ اجرای TPM فیزیکی، ceremony واقعی NV index و secret delivery/rotation هنوز انجام نشده‌اند.
- **PR #362:** قرارداد مصرف snapshot ابطال و `RevocationAwareLicenseEnvelopeValidator` اضافه شده است.
- **PR #382:** فقط `ICustomerLicenseEnvelopeValidator` از DI قابل تزریق است؛ validator خام به‌عنوان dependency داخلی ساخته می‌شود. .NET CI run `41185957406`، Vendor CI run `41185957429` و Semgrep run `41185957415` همگی موفق؛ PR با merge commit بالا ادغام شد.
- **محدودیت مهم #364:** مسیر end-to-end ورود/ذخیرهٔ LicenseEnvelope مشتری و call-site اجرایی که اعتبارسنج revocation-aware را پیش از عملیات تجاری فراخوانی کند، هنوز وجود ندارد. DI registration به‌تنهایی enforcement نیست.
- **سیاست‌های مسدودکننده:** OD-03/04 (grace و عملیات مجاز در حالت Restricted) و OD-05 (عقب‌گرد ساعت) همچنان `NeedsApproval` هستند؛ تا تصویب، رفتار محدودکنندهٔ جدید فعال نمی‌شود.
- **Issue #107:** journal محلی Development/Test و تست قفل بین‌پردازه‌ای ادغام شده‌اند؛ sink مستقل Production، credential separation، retention/immutability، alerting و recovery drill باقی است.
- **Issue #235:** provisioning v4 و تست دو TestServer/دو دیتابیس ادغام شده‌اند؛ آزمون دو ماشین/دو فرایند و عملیات deployment واقعی باقی است. signerهای Production تا provision شدن provider معتبر fail-closed هستند.
- **Issue #236:** PKCS#11/SoftHSM و assurance مرحله‌ای در کد وجود دارد؛ انتخاب و provision واقعی HSM/KMS و عملیات کلید Production هنوز باید جداگانه اثبات شود.

**وضعیت کلی:** بخش‌هایی از زیرساخت Vendor و قراردادهای licensing پیاده‌سازی و CI-verified شده‌اند؛ سامانهٔ لایسنس مشتری end-to-end و کل سامانهٔ Vendor هنوز Production-ready اعلام نمی‌شود.

---

# snapshot تاریخی Vendor و شکاف‌های وابسته — 2026-10-30

**مبنای بازبینی:** شاخه `main`، SHA `78afd4dc3ea02a9816e9e72a3d7d24b969a034dd` (پس از ادغام PRهای #344، #349، #351، #352، #353، #354 و #356).
این بخش snapshot تاریخی در تاریخ 2026-10-30 است؛ وضعیت جاری در ابتدای سند آمده است.

## وضعیت آخرین تغییر و CI

- **PR #329** — تست E2E نسخه ۴ بین Vendor Host و Customer Host ادغام شد؛ merge commit همان SHA مبنای این بازبینی است.
- **.NET CI** run [41052515115](https://github.com/hamidreza1394/Accounting/actions/runs/41052515115): هر ۷ job شامل client، secret-scan، build-and-test، publish-scripts، E2E و انتشار Linux/Windows موفق.
- **Vendor CI** run [41052515292](https://github.com/hamidreza1394/Accounting/actions/runs/41052515292): موفق.
- **Semgrep** run [41052515389](https://github.com/hamidreza1394/Accounting/actions/runs/41052515389): موفق.
- **PR #344 — PKCS#11 ECDSA signer:** ادغام شد؛ adapter برای license و provisioning/package با KeyIdهای مجزا، non-extractable checks، metadata-only audit، health endpoint و SoftHSM integration test اضافه شد.
- **CI PR #344:** .NET CI run 41078370910، Vendor CI run 41078370887 (شامل SoftHSM test) و Semgrep run 41078370883 همگی موفق.
- **PR #349 — Windows CNG Customer ACK:** ادغام شد؛ .NET CI در PR #351 تست‌های اختصاصی CNG را با فیلتر صحیح MTP کشف و اجرا کرد.
- **PR #351 — xUnit v3/MTP Windows filter:** ادغام شد؛ .NET CI run [41088538581](https://github.com/hamidreza1394/Accounting/actions/runs/41088538581) و Semgrep run [41088538577](https://github.com/hamidreza1394/Accounting/actions/runs/41088538577) موفق؛ Windows CNG tests، Windows publish، Linux publish و E2E نیز موفق.
- **PR #352 — Customer ACK key revocation:** ادغام شد؛ .NET CI run [41090537956](https://github.com/hamidreza1394/Accounting/actions/runs/41090537956) و Semgrep run [41090537922](https://github.com/hamidreza1394/Accounting/actions/runs/41090537922) موفق. ۶۸۲ تست .NET (۶۷۸ موفق، ۴ Skip، صفر شکست)، تست CNG ویندوز، انتشار Windows/Linux و E2E موفق شدند.
- **PR #354 — Vendor dashboard readiness:** ادغام شد؛ متن‌های قدیمی «نسخه اولیه رابط» و «عملیات نوشتن در مراحل بعدی» با وضعیت واقعی Vendor جایگزین شدند. Vendor CI `41095191395`، .NET CI `41095191238`، Semgrep `41095191239` و CodeQL `41095184027` همگی موفق شدند؛ شامل Vendor SQL Server integration/EF snapshot/SoftHSM، .NET E2E، Linux/Windows publish و Windows CNG tests.
- **PR #356 — کارت‌های وضعیت داشبورد:** ادغام شد؛ چهار KPI خالی با وضعیت قابلیت‌های مدیریت تجاری، Provisioning v4، Maker-Checker و محدودیت امضای Production جایگزین شدند. Vendor CI `41097366027`، .NET CI `41097365977` و Semgrep `41097366191` روی head PR موفق شدند.
- **مبنای جاری main:** SHA `78afd4dc3ea02a9816e9e72a3d7d24b969a034dd`؛ PR #356 در `2026-10-30T17:35:16Z` ادغام شد. Post-merge .NET CI `41100114950` و Vendor CI `41100114963` در زمان این بازبینی هنوز در حال اجرا هستند؛ Semgrep پس از merge در run `41100115088` موفق است. موفقیت CI پس از merge تا تکمیل دو run دیگر اعلام نمی‌شود. HSM واقعی هنوز provision نشده است.

## وضعیت تصمیم امضا #236 — D-055 Accepted

- مالک معماری deployment-neutral را پذیرفته است: Vendor روی سرور اختصاصی یا cloud قابل میزبانی است؛ دسترسی/مجوز Azure و AWS وجود ندارد؛ بودجهٔ فعلی HSM صفر است.
- D-055 در main پذیرفته شده است؛ Runbook عملیاتی HSM/TPM در PR #341 و Vendor PKCS#11 adapter در PR #344 ادغام شدند. Adapter پشت interfaceهای موجود برای license و provisioning/package قرار دارد؛ کلیدها KeyId نسخه‌دار مجزا دارند، private-key object باید non-extractable باشد، و امضا ECDSA P-256/IEEE P1363 است.
- مطابق تصمیم پذیرفته‌شده D-056 و PR #359، SoftHSM برای Development و Staging مجاز است. سطح اطمینان `Software|Hardware` باید صریح باشد؛ در Production سطح Software فقط با `AcceptSoftwareKeyRisk=true` و رخداد ممیزی در هر startup مجاز است. در نبود این پذیرش، startup fail-closed می‌ماند. HSM سخت‌افزاری واقعی شرط مرحلهٔ ۲ است، نه مانع تکمیل کد مرحلهٔ ۱.
- با بودجهٔ صفر و نبود HSM واقعی، Signing:Pkcs11:Enabled در Production نباید فعال شود؛ providerهای پیش‌فرض unavailable/fail-closed باقی می‌مانند و صدور Production باید 503 بدهد.
- **Customer ACK ویندوز:** PR #349 در main ادغام شده است؛ Windows CNG با KeyName/KeyId مشتق‌شده از InstallationId+KeyVersion، فرمان محلی `dotnet Server.dll --provisioning-ack-key create` و کلید ECDSA P-256 non-exportable اضافه شده است. TPM KSP پیش‌فرض است؛ Software KSP فقط با انتخاب صریح و بدون fallback خودکار مجاز است. PR #351 فیلتر تست را اصلاح کرد و تست‌های CNG واقعاً روی Windows CI اجرا و موفق شدند. این شواهد TPM فیزیکی یا سازگاری تمام نسخه‌های Windows/Server را اثبات نمی‌کند. Provider opt-in است و trust enrollment، durable audit/readiness و آزمون سخت‌افزار واقعی هنوز لازم‌اند. PR #352 ابطال صریح KeyId در Trust Store مشتری، حفظ SPKI برای audit، رد مقدار revocation نامعتبر و overlap چرخش کلید را اضافه کرده است؛ این ابطال config-based است و در برابر restore کامل backup ضد rollback نیست.

- **PR #349 — Windows CNG Customer ACK:** ادغام شد. کلیدها per-installation و versioned هستند؛ فرمان ceremony فقط public SPKI را برمی‌گرداند و signer runtime را فعال نمی‌کند. Windows CI با Software KSP فقط رفتار CNG را می‌آزماید، نه TPM فیزیکی. PR #351 فیلتر MTP را اصلاح کرد؛ تست CNG در run `41088538581` موفق اجرا شد.

## وضعیت Provisioning در main

### قابلیت‌های پیاده‌سازی‌شده و CI-verified

- **قرارداد و entitlement:** PR #319 و D-054، schema v4 را به یک `VendorLicense.Id` و Sequence آخرین envelope امضاشده متصل می‌کنند؛ canonical v1-v3 حفظ شده است. انتخاب زیرسیستم از entitlement تأییدشدهٔ لایسنس می‌آید، نه ورودی قابل‌اعتماد فرض‌شده از مرورگر.
- **مصرف‌کنندهٔ مشتری:** PRهای #302، #305، #306 و #307، trust store مستقل، verifier fail-closed، claim/replay یکتا، اعمال تراکنشی شرکت/دوره مالی/مدیر/عضویت و مجوزهای allow-list شده، enrollment یک‌بارمصرف و مسیر acknowledgement را اضافه کرده‌اند.
- **ورود مدیر اولیه:** PR #308 ورود و ایجاد نشست را تا تکمیل Enrollment رد می‌کند. رمز توسط خود مدیر در Enrollment تعیین می‌شود؛ در این قرارداد رمز موقت قابل‌استفاده‌ای برای «تغییر در اولین ورود» صادر نمی‌شود.
- **تصمیم نهایی Enrollment — PR #358:** مدیر اولیه رمز واقعی خود را در Enrollment تعیین می‌کند؛ تا تکمیل Enrollment ورود و ایجاد نشست مسدود است. پس از Enrollment الزام تغییر رمز در اولین ورود وجود ندارد و `MustChangePassword=false` عمدی است. این تصمیم جایگزین الزام قدیمی D-053 دربارهٔ تغییر رمز در اولین ورود شده است.
- **دریافت acknowledgement در Vendor:** PR #293 اعتبارسنجی امضا و bindingهای درخواست، digest/idempotency و ثبت تراکنشی نتیجه را اضافه کرده؛ PR #294 نتیجه را در تاریخچه Provisioning نمایش می‌دهد.
- **تست دو میزبان:** PR #329 دو TestServer مستقل را با دو اتصال SQL Server و دیتابیس مجزا اجرا می‌کند؛ بسته و acknowledgement از طریق فایل منتقل می‌شوند؛ دستکاری/کلید ناشناخته/فایل ناقص، replay و درخواست هم‌زمان، enrollment یک‌بارمصرف و Confirmed فقط پس از acknowledgement معتبر پوشش داده می‌شوند.
- **اصلاح خطای ورودی HTTP:** PR #318 خطای JSON ناقص/بزرگ را به پاسخ عمومی با status صحیح تبدیل کرده است.

## شواهد CI مربوط به consumer و E2E

- **PR #307:** .NET CI [41010026198](https://github.com/hamidreza1394/Accounting/actions/runs/41010026198)، Vendor CI [41010026058](https://github.com/hamidreza1394/Accounting/actions/runs/41010026058) و Semgrep [41010026110](https://github.com/hamidreza1394/Accounting/actions/runs/41010026110) موفق.
- **PR #308:** .NET CI [41014003705](https://github.com/hamidreza1394/Accounting/actions/runs/41014003705) و Semgrep [41014003694](https://github.com/hamidreza1394/Accounting/actions/runs/41014003694) موفق.
- **PR #329:** .NET CI [41052515115](https://github.com/hamidreza1394/Accounting/actions/runs/41052515115)، Vendor CI [41052515292](https://github.com/hamidreza1394/Accounting/actions/runs/41052515292) و Semgrep [41052515389](https://github.com/hamidreza1394/Accounting/actions/runs/41052515389) موفق؛ jobهای .NET و Vendor روی همان head کامل شدند.

## محدودیت‌های آزمون و Production

- PR #329 دو میزبان HTTP و دو دیتابیس مستقل را در یک فرایند تست اجرا می‌کند؛ **آزمون دو ماشین فیزیکی، دو OS process مستقل یا شبکه واقعی قطع/وصل‌شونده نیست**.
- کلیدهای ECDSA این E2E موقت و test-only هستند. Provider پیش‌فرض امضای لایسنس، provisioning package و acknowledgement همچنان unavailable/fail-closed است؛ بنابراین CI سبز به معنی امکان صدور/اعمال Production نیست.
- تست‌های CI شواهد کد و محیط آزمایش هستند؛ استقرار واقعی cloud/dedicated/offline، backup/restore و بازیابی حادثه هنوز آزمون عملیاتی نشده‌اند.

## شکاف‌های باقی‌مانده و وابستگی‌های عملیاتی

- **#236 — HSM و چرخه کلید:** D-055 و adapter PKCS#11 ادغام شده‌اند، اما HSM واقعی provision نشده و بودجه صفر است؛ Production package/license signing همچنان Blocked/fail-closed است. Runbook مستند است، ولی اجرای واقعی Key Ceremony، rotation/revocation عملیاتی، backup/recovery، HA/DR و آزمون سخت‌افزار Vendor باقی‌اند. Customer ACK Windows CNG، فرمان محلی ceremony، revocation پیکربندی‌شده و تست overlap rotation پیاده‌سازی شده‌اند؛ ثبت/توزیع عملیاتی public key در هر دو Trust Store، durable audit/readiness و آزمون TPM واقعی باقی‌اند. ابطال config-based در برابر restore کامل backup مقاوم نیست. Linux backend در فاز بعدی و جداگانه پیاده‌سازی می‌شود.
- **#107 — checkpoint مستقل Audit:** قرارداد، زنجیره نسخه‌دار، startup guard و runbook وجود دارند؛ adapter واقعی با failure domain، credential، retention/immutability و alerting مستقل هنوز به انتخاب مقصد و دسترسی نیاز دارد. Production Vendor بدون آن باید fail-closed بماند.
- **#214 — ابطال آفلاین:** پروتکل امضاشدهٔ revocation، consumer ضد rollback، انتقال آفلاین و آزمون backup/restore/upgrade هنوز کامل نیستند؛ تغییر Status در Vendor به‌تنهایی لایسنس نصب آفلاین را باطل نمی‌کند.
- **#228 و #235:** مسیر نرم‌افزاری provisioning و تست آن در main موجود است؛ وضعیت Production به signer مورد تأیید و تست عملیاتی وابسته است. #228/#235 را تا تکمیل وابستگی‌های امنیتی/عملیاتی و بازبینی نهایی نباید به‌عنوان Production-ready بسته‌شده معرفی کرد.
- **موارد صریحاً خارج از دامنه D-054:** تجمیع چند لایسنس، افزودن زیرسیستم به شرکت موجود و enforcement اتمیک MaxCompanies پیاده‌سازی نشده‌اند و نباید با fallback ضمنی انجام شوند.

**نتیجه:** جریان Provisioning نسخه ۴ از نظر پیاده‌سازی نرم‌افزاری و تست CI بین دو میزبان آزمایشی تکمیل و تأیید شده است. محصول Vendor هنوز Production-ready نیست؛ موانع اصلی باقی‌مانده، signer خارجی واقعی، checkpoint مستقل Audit، revocation آفلاین و تست عملیاتی است.

---
## Snapshot تاریخی — وضعیت Vendor پس از PR #271

این بخش وضعیت جاری را بر اساس کد و CI ثبت می‌کند؛ بخش‌های قدیمی‌تر سند سابقه‌اند. مبنای این بازبینی: `main` در `365b1b89a7370cba91c01de4f2c43219b5bf04ea`.

## وضعیت CI روی main — 2026-10-29

- **Vendor CI:** موفق؛ آزمون‌ها، ساخت و بسته‌بندی Vendor تکمیل شده‌اند: [run 40825997070](https://github.com/hamidreza1394/Accounting/actions/runs/40825997070).
- **.NET CI:** موفق؛ `build-and-test`، انتشار Linux، E2E مرورگر، `publish-scripts`، ساخت Client و `secret-scan` همگی موفق‌اند؛ انتشار Windows نیز موفق شد: [run 40825997059](https://github.com/hamidreza1394/Accounting/actions/runs/40825997059).
- **تحلیل ایستا:** Semgrep موفق است: [run 40825997067](https://github.com/hamidreza1394/Accounting/actions/runs/40825997067). تحلیل‌های CodeQL برای C#, JavaScript/TypeScript, Python و Actions نیز روی همین commit موفق شده‌اند: [run 40825996663](https://github.com/hamidreza1394/Accounting/actions/runs/40825996663).
- **وابستگی‌های رابط Vendor:** PR #268 (jsdom)، #269 (هم‌ترازی React/React DOM) و #271 (Vite 8.3.5) ادغام شده‌اند. این تغییرها پایداری ابزارهای آزمون/ساخت را بهبود می‌دهند، اما به‌تنهایی اثبات‌کنندهٔ آمادگی Production نیستند.

## شکاف‌های مهم که همچنان باز هستند

- **Provisioning end-to-end (#228):** فرم Vendor درخواست و metadata راه‌اندازی را در control plane ثبت می‌کند؛ ایجاد واقعی شرکت/مدیر در نصب مشتری تا زمان مصرف بستهٔ معتبر و دریافت acknowledgement قابل‌اعتماد انجام‌شده تلقی نمی‌شود.
- **امضای Production (#236 و #214):** provider پیش‌فرض عمداً fail-closed است. KMS/HSM یا سرویس امضای تأییدشده، هویت/دسترسی عملیاتی و چرخهٔ کلید هنوز باید انتخاب و پیکربندی شوند؛ هیچ fallback با کلید نرم‌افزاری اضافه نشود.
- **مصرف‌کنندهٔ مشتری و تأییدیه (#235):** کار جداگانهٔ سمت مشتری است و باید در PR مستقل با بازبینی صریح و آزمون SQL Server انجام شود؛ تغییرات آن نباید در PR محدود به Vendor پنهان شوند.
- **checkpoint مستقل ممیزی (#107):** abstraction و کنترل‌های زنجیرهٔ ممیزی داخل Vendor DB جایگزین sink مستقل با credential و retention جدا نیستند.

نتیجه: CI روی commit فوق سبز است، اما چهار شکاف بالا همچنان مانع اعلام آمادگی کامل Production هستند. این موارد نباید با وضعیت UI یا صرفاً سبز بودن CI بسته شوند.

---

این بخش، وضعیت جاری مبتنی بر کد و CI است؛ بخش‌های قدیمی‌تر این سند سابقهٔ تاریخی‌اند و نباید به‌عنوان وضعیت امروز خوانده شوند.

## قابلیت‌های تأییدشده در main
- **CRUD تجاری:** فرم‌های ثبت/ویرایش مشتری و نصب، ثبت/ویرایش قراردادهای Draft و ثبت/ویرایش metadata لایسنس‌های Draft به API واقعی Vendor متصل‌اند. ویرایش قرارداد/لایسنس پس از خروج از Draft در UI پنهان و در API رد می‌شود.
- **کنترل‌های نوشتن:** مجوزدهی سمت سرور و resource authorization، antiforgery token تازه برای mutation، allow-list ورودی و RowVersion برای ویرایش؛ خطاهای تعارض و ورودی نامعتبر با پاسخ‌های مشخص مدیریت می‌شوند.
- **روابط تجاری:** فهرست‌های قرارداد/نصب/لایسنس امکان فیلتر server-side بر اساس `customerId` دارند. ایجاد/ویرایش لایسنس در API بررسی می‌کند قرارداد و نصب انتخاب‌شده متعلق به همان مشتری باشند؛ این قاعده فقط به UI واگذار نشده است.
- **Audit:** رخدادهای mutation در تراکنش داده نوشته می‌شوند؛ تست SQL Server rollback در صورت شکست audit و تست‌های HTTP احراز هویت/تغییر وضعیت در CI وجود دارند.
- **بهینه‌سازی Audit (Issue #202، PR #203):** ایندکس غیر یکتای PreviousHash و ایندکس یکتای EventHash با Migration مستقل Vendor ادغام شده‌اند. Vendor CI (run 40563642222) و .NET CI (run 40563642237) روی head نهایی PR موفق شدند؛ این بخش Verified است. این بهینه‌سازی جایگزین checkpoint مستقل Audit نیست.
- **نسخه‌بندی و یکتایی زنجیرهٔ ممیزی (Issue #107، PR #212):** `HashVersion=1` برای رویدادهای قدیمی و جدید، رد fail-closed نسخهٔ ناشناخته، preflight دادهٔ ناسازگار و unique index روی `PreviousHash` اضافه شد. Vendor CI روی PR run 40650985169 (77/77 تست) و پس از ادغام run 40651677915 موفق است؛ .NET CI روی PR run 40650985057 موفق شد. مقصد مستقل checkpoint، اجرای مستقیم CLI `dotnet ef migrations add` و کنترل‌های عملیاتی Production هنوز تأیید نشده‌اند.
- **رابط:** Vendor UI مستقل React + TypeScript strict + Vite + Tailwind/shadcn، فارسی RTL و assetهای محلی است. `ManagedSelect` گزینهٔ خالی معتبر مانند «بدون قرارداد» را در کنار گزینه‌های فعال پشتیبانی می‌کند.
- **لایسنس:** PRهای #221–#224 در main ادغام شده‌اند: پاکت امضاشده در دیتابیس Vendor پایدار ذخیره می‌شود؛ صدور پاکت، sequence، وضعیت لایسنس، تصمیم maker-checker و audit در یک تراکنش ثبت می‌شوند. تست SQL Server برای صدور موفق، rollback در شکست audit، تعارض sequence و رقابت صدور وجود دارد. این قابلیت هنوز به معنی آمادگی Production یا فعال‌سازی آفلاین مشتری نیست.
- **امضا و ذخیره‌سازی پاکت (PR #218–#224):** قرارداد ILicenseSigningProvider، ساخت payload canonical، کارخانهٔ envelope، Migration 20261028150000_VendorSignedLicenseEnvelopes و سرویس صدور تراکنشی در main هستند. Provider پیش‌فرض UnavailableLicenseSigningProvider عمداً fail-closed است؛ هیچ کلید خصوصی یا fallback نرم‌افزاری وجود ندارد. امضای Production مبتنی بر KMS/HSM هنوز پیاده‌سازی/پیکربندی نشده است.
- **Issue #214 — گردش‌کار تأیید لایسنس:** PRهای #217–#224 در main ادغام شده‌اند؛ HTTP tests برای antiforgery، RowVersion کهنه، منع self-approval، صدور fail-closed و جداسازی منبع/مشتری وجود دارند. Issue #214 باز است چون signer واقعی Production، پروتکل ابطال آفلاین، runbook و آزمون عملیاتی هنوز تکمیل نشده‌اند.

- **تثبیت E2E ورود (Issue #225، PR #226):** helper ورود Playwright تا پایان navigation فرم POST منتظر می‌ماند، چه ورود موفق باشد و redirect شود چه ورود رد شود و صفحهٔ Login دوباره render شود. .NET CI روی PR head 62fd3e93f64c682a9141ab98d8875f591bcb1468 موفق شد؛ شامل Browser tests با SQL Server، publish Linux/Windows، build/test، client و secret scan.

## شواهد CI
- PR #196 با merge commit `45e843ebe639b0013e9b0bc9d28106eb435e4742` ادغام شد.
- Vendor CI روی head نهایی PR: [40550673063](https://github.com/hamidreza1394/Accounting/actions/runs/40550673063) — موفق؛ شامل تست‌های UI و SQL Server integration، build و publish مستقل Vendor.
- .NET CI روی head نهایی PR: [40550672932](https://github.com/hamidreza1394/Accounting/actions/runs/40550672932) — موفق؛ شامل build/test، گاردهای Migration، E2E، انتشار Linux/Windows و secret scan.
- PR #207 با merge commit `d644ab5d36d00b1ce3763b64f17fd6fe7ef9fbac` ادغام شد؛ Vendor CI [40570240409](https://github.com/hamidreza1394/Accounting/actions/runs/40570240409) و .NET CI [40570240205](https://github.com/hamidreza1394/Accounting/actions/runs/40570240205) روی HEAD نهایی موفق شدند؛ شامل UI/Vitest، asset budget، SQL Server integration، EF snapshot guard، E2E، انتشار Linux/Windows و secret scan.
- شواهد بالا تأیید محدودهٔ تست‌شده‌اند و جایگزین آزمون نفوذ، عملیات Production یا بارسنجی نیستند.

## شکاف‌های باقی‌مانده پیش از Production
- **Bootstrap مدیر اول:** فرمان تعاملی یک‌باره و تست‌های Integration آن در کد موجودند؛ Vendor CI روی HEAD نهایی PR #207 موفق است. اجرای عملیاتی در محیط واقعی، گردش بازیابی و تنظیم Secret Store/Data Protection برای هر استقرار هنوز باید با runbook و دسترسی‌های واقعی تأیید شود.
- **RBAC و resource authorization:** کاتالوگ permission نسخه‌دار، policyهای سمت سرور، مدیریت نقش/تخصیص و `VendorResourceAccessEvaluator` مبتنی بر رکوردهای ذخیره‌شده در کد موجودند؛ تست‌های Vendor در CI سبز هستند. بازبینی مستقل کامل بودن ماتریس مجوزها و جداسازی وظایف، و تأیید عملیاتی حداقل دو مدیر Production هنوز باقی است.
- **Maker-Checker مشتری/نصب:** PR #207 با merge commit `d644ab5d36d00b1ce3763b64f17fd6fe7ef9fbac` ادغام و Verified شد؛ Vendor CI [40570240409](https://github.com/hamidreza1394/Accounting/actions/runs/40570240409) و .NET CI [40570240205](https://github.com/hamidreza1394/Accounting/actions/runs/40570240205) سبز هستند. این پوشش تغییر وضعیت مشتری/نصب است؛ تأیید دو نفره برای صدور/ابطال لایسنس هنوز باقی است.
- **Checkpoint مستقل Audit:** در شاخهٔ Issue #107 قرارداد canonical/versioned و سرویس ایجاد checkpoint پس از verification کامل اضافه شده‌اند، اما هنوز CI-Verified نیستند و هیچ adapter مستقل عملیاتی ثبت نشده است. مقصد immutable با credential جدا، مجوزهای SQL append-only، پایش/retention و runbook همچنان Production blocker هستند؛ hash-chain در همان DB به‌تنهایی در برابر DBA کافی نیست.
- صدور امضاشده با کلید خارج از برنامه (KMS/HSM یا سرویس امضای تأییدشده)، activation آفلاین و چرخهٔ وضعیت لایسنس پیاده‌سازی و آزمون نشده‌اند.
- تست مرورگر/عملیات روی محیط واقعی، backup/restore، بازیابی حادثه و ارزیابی ظرفیت/امنیت Production هنوز باید جداگانه انجام شوند.
- ایجاد شرکت حسابداری، دیتابیس یا اعتبارنامهٔ مشتری از پنل Vendor عمداً انجام نمی‌شود؛ provisioning مشتری نیازمند معماری مستقل و تأییدشده است.

**نتیجه:** CRUD و UI metadata تجاری در محدودهٔ PRهای ادغام‌شده Verified هستند؛ سامانهٔ Vendor هنوز Production-ready اعلام نمی‌شود تا شکاف‌های امنیتی/عملیاتی بالا بسته و تأیید شوند.

---

## Vendor follow-up — Identity SchemaVersion 3 and migration drift (2026-10-26, PR #138)

- **Confirmed root cause:** the SQL Server integration diagnostic compared the runtime design-time model with the migration snapshot and reported five Identity column changes plus a missing passkey UserId index/foreign key. The affected columns are VendorAdminUserTokens.Name, VendorAdminUserTokens.LoginProvider, VendorAdminUsers.PhoneNumber, and both key columns in VendorAdminUserLogins.
- **Migration work in progress:** 20261026084500_VendorAlignIdentitySchemaV3 aligns the model with IdentitySchemaVersions.Version3; its migration target model and VendorDbContextModelSnapshot are updated. Because SQL Server rejects altering columns that participate in primary keys, the migration drops and recreates the affected Identity token/login primary keys around the width changes.
- **CI gate:** PR #137 merged a temporary continue-on-error on the Vendor snapshot check. PR #138 removes that bypass and orders the SQL Server integration test before the strict EF snapshot gate so diagnostic failures remain visible.
- **Verification status:** Not verified. Earlier SQL Server runs exposed the model drift and then the primary-key dependency; the latest migration revision still requires a fresh Vendor CI run, successful dotnet ef migrations has-pending-model-changes, SQL Server integration tests and publish checks. Do not merge PR #138 while any of these fail.
- **Isolation:** no customer accounting DbContext, customer migration or customer database schema was changed.
- **Remaining Production blockers:** secure one-time first-admin bootstrap, forced password-change flow, fine-grained RBAC, maker-checker, audit event wiring and independent checkpoints, and real customer/installation/contract/license APIs plus the signing/KMS/HSM workflow.

---

## Issue #130 — استاندارد RTL فارسی و کمبوباکس قابل مدیریت
- فایل `Vendor/Vendor.Web/index.html` از قبل `lang="fa"` و `dir="rtl"` داشت؛ این مبنا حفظ شد.
- استایل Vendor اکنون جهت/تراز فارسی را صریح می‌کند و برای کنترل‌های جهت‌دار از خواص منطقی CSS استفاده می‌کند. نام کاربری با `dir="auto"` برای متن فارسی/لاتین و رمز عبور و OTP با جهت LTR تعریف می‌شوند تا تایپ فنی به‌هم نریزد.
- کامپوننت `ManagedSelect` برای فرم‌های Vendor اضافه شد: انتخاب اولین گزینه معتبر به‌صورت پیش‌فرض، امکان مقدار کنترل‌شده، label و پیام خطای دسترس‌پذیر، و نمایش «افزودن گزینه» فقط با `canManageOptions` و callback صریح.
- این کامپوننت خودش گزینه‌ها را ذخیره نمی‌کند؛ مجوز باید از API سمت سرور بیاید و callback باید به endpoint واقعی متصل شود. هیچ API یا CRUD تجاری جعلی در این مرحله اضافه نشده است.
- مرز معماری: شرکت‌های حسابداری (از جمله مستقل/مادر/زیرمجموعه) متعلق به دیتابیس نصب مشتری‌اند، نه دیتابیس تجاری Vendor. Vendor مشتری تجاری، نصب و مجوز را مدیریت می‌کند. ایجاد شرکت حسابداری از پنل مرکزی بدون طرح provisioning مستقل و تأییدشده انجام نمی‌شود.
- تست‌های جدید برای جهت RTL، پیش‌فرض اولین گزینه، تغییر انتخاب، پنهان بودن مدیریت گزینه بدون مجوز و پیام خطا اضافه شده‌اند.
- اعتبارسنجی محلی در این محیط اجرا نشد؛ وضعیت تا نتیجه Vendor CI روی PR **Implemented / Not yet Verified** است.

> **Vendor CI follow-up — 2026-10-26:** در PR #129، اجرای run [40280056742](https://github.com/hamidreza1394/Accounting/actions/runs/40280056742) تأیید کرد TypeScript، تست‌های UI، runtime dependency audit، Vite build، بودجهٔ bundle، .NET build و EF CLI snapshot check موفق‌اند؛ اما `dotnet test` در تست احراز هویت به `PendingModelChangesWarning` هنگام Migration runtime برخورد کرد. بررسی Host دو ثبت `AddDbContext<VendorDbContext>` را یافت؛ ثبت تکراری حذف شد تا تنظیم Migration Assembly از `AddVendorPersistence` حفظ شود. این اصلاح هنوز به اجرای مجدد integration tests نیاز دارد؛ وضعیت Verified/سبز نیست. [PR #129](https://github.com/hamidreza1394/Accounting/pull/129).

> **Vendor UI follow-up — Issue #128 (2026-10-26):** پس از ادغام PR #127، بررسی کد نشان داد UI هنوز endpointهای واقعی Passkey/WebAuthn و enrollment مربوط به TOTP را مصرف نمی‌کند. شاخهٔ `feat/issue-128-vendor-passkey-mfa-ui` این جریان‌ها را با WebAuthn بومی، نگهداری راز TOTP فقط در حافظه، پیام‌های خطای فارسی و تست‌های UI اضافه می‌کند. Vendor CI روی main در run [40279335977](https://github.com/hamidreza1394/Accounting/actions/runs/40279335977) شکست خورده بود: تست مسیر SPA با رفتار fallback ناسازگار بود و connection string تست با دیتابیس مورد انتظار authentication test تطبیق نداشت. این دو مورد در شاخه اصلاح شده‌اند؛ تا اجرای CI جدید، تغییرات **Verified نیستند**. هنوز CRUD تجاری و آمادگی Production خارج از این مرحله است.

> **Vendor UI — بهبود عملکرد 2026-10-26:** در شاخهٔ `feat/issue-126-vendor-ui-shell`، Host برای assetهای hashدار Vite در `/assets` کش بلندمدت immutable و برای `index.html` سیاست `no-store` اعمال می‌کند تا هم بارگذاری‌های بعدی سریع‌تر باشند و هم نسخهٔ جدید HTML به فایل‌های قدیمی اشاره نکند. در CI، npm/typecheck/UI tests/audit/build و .NET build موفق بودند؛ تست‌های .NET در run 40277588682 به‌علت متغیر اتصال VendorDb پیکربندی‌نشده شکست خوردند و workflow اصلاح شده است. تا اجرای مجدد CI و آزمون مرورگر/Lighthouse، این تغییر Verified یا اندازه‌گیری‌شده از نظر سرعت محسوب نمی‌شود. [PR #127](https://github.com/hamidreza1394/Accounting/pull/127).

> **Vendor UI — 2026-10-26 (Issue #126, شاخه feat/issue-126-vendor-ui-shell):** اسکلت مستقل Vendor/Vendor.Web شامل React/TypeScript strict/Vite/Tailwind و کامپوننت‌های shadcn، صفحه ورود RTL با password→TOTP متصل به APIهای واقعی، shell مدیریتی و build به Vendor/Vendor.Host/wwwroot ایجاد شده است. Host برای static assets و SPA routeها تغییر یافته و Vendor CI اکنون npm ci/typecheck/test/build و audit وابستگی‌های runtime را اجرا می‌کند. این تغییر هنوز فقط در شاخه است؛ تا CI واقعی سبز نشود Verified نیست و تا Merge در main وضعیت آن Implemented in branch است. صفحات مشتری/نصب/لایسنس placeholder هستند؛ bootstrap مدیر، RBAC و audit checkpoint مستقل همچنان مانع Production هستند. در Vendor CI run 40277399614، npm ci، typecheck، تست‌های UI و build فرانت‌اند موفق شدند؛ Build دات‌نت در commit اولیه به‌علت usingهای مفقود در Program.cs شکست خورد. usingهای لازم در commit 3d317ea206087ae026520a84ada49f61941bf139 اضافه شدند؛ اجرای CI برای commit اصلاحی هنوز در صف است. تست محلی توسط Agent اجرا نشده است.

> **UI component standard — 2026-10-26 (D-048):** shadcn/ui با RTL به‌عنوان استاندارد رابط React پذیرفته شده است. شاخهٔ `feat/shadcn-ui-foundation` پیکربندی پایه و `docs/UI_COMPONENTS.md` را اضافه می‌کند. این مرحله هنوز نصب CLI/dependencies، به‌روزرسانی lockfile و افزودن کامپوننت واقعی را انجام نداده؛ بنابراین shadcn/ui در وضعیت `Partially Implemented` است و تا CI مرحلهٔ نصب سبز نشود نباید به‌عنوان وابستگی قابل استفاده معرفی شود.

# وضعیت پروژه

> **به‌روزرسانی 2026-10-26 — Vendor L2.2 (PR #102 / Issue #117):** D-047 برای استقرار ابری و سرور اختصاصی `Accepted` است. `Vendor.sln`، Host مستقل، `VendorDbContext`، مدل‌های `VendorAdminUser` و `VendorAuditEvent` و Migration اولیه در PR #102 ادغام شده‌اند. CI آن PR (`40220512121` Vendor CI و `40220512124` .NET CI) سبز بود؛ این اجرا بررسی `dotnet ef migrations has-pending-model-changes` را پوشش داد، اما اجرای Migration روی دیتابیس SQL Server اختصاصی در تست integration جداگانه هنوز با Issue #117 اضافه می‌شود. در Issue #117، ثبت DI و Identity stores به ماژول Persistence منتقل و تست‌های مدل، fail-closed و SQL Server integration افزوده شده‌اند. Vendor CI run [40272872248](https://github.com/hamidreza1394/Accounting/actions/runs/40272872248) روی PR #118 سبز شد؛ Restore، Build، model-snapshot check، تست‌ها از جمله Migration واقعی SQL Server و Publish موفق بودند. .NET CI run [40272872260](https://github.com/hamidreza1394/Accounting/actions/runs/40272872260) هنوز در حال اجراست؛ تا پایان آن وضعیت کلی PR نهایی نیست. ورود مدیر، MFA/passkey/TOTP، bootstrap، RBAC، audit writer/verifier/checkpoint، maker-checker، داده‌های تجاری مشتری/قرارداد/لایسنس، امضا و KMS/HSM هنوز کامل نیستند؛ پنل Production-ready نیست. دیتابیس و Migrationهای مشتری تغییر نکرده‌اند.

> **بازبینی مرجع 2026-10-21 (شاخه `docs/architecture-source-of-truth`)** — مبنا: `main` @ `1d39dbf9e0843045e00441bf2778267e9764a3f6`. بخش «وضعیت تأییدشده فعلی» زیر معتبر است؛ بخش‌های بعد از آن تا «هدف» **تاریخی و در موارد مشخص‌شده منسوخ** هستند و برای حفظ سابقه نگه داشته شده‌اند. در تناقض، ترتیب منابع حقیقت D-030 (`docs/INDEX.md`) ملاک است. واژگان وضعیت: `Accepted`, `Implemented`, `Verified`, `Proposed`, `NeedsApproval`, `Deprecated`, `Blocked`, `NotImplemented`.

## وضعیت تأییدشده فعلی (2026-10-21)

### شواهد اجرا
- **CI:** اجرای GitHub Actions شماره `39585708662` روی commit مبنا: هر ۶ Job موفق — Build، ۲۰۴ تست .NET (۰ رد، ۰ Skip) روی SQL Server 2022، گاردهای Migration (`generate_migrations.py --check`، `verify_migration_model.py`، `dotnet ef migrations has-pending-model-changes`)، Job کلاینت، E2E (۱۲ تست)، اسکن آسیب‌پذیری NuGet بدون مورد. این اجرا توسط CI انجام شده است.
- **این بازبینی مستنداتی Build/Test اجرا نکرده است** (`dotnet` در محیط این Agent نصب نیست). ادعاهای «Verified» به اجرای بالا استناد می‌کنند، نه به اجرای محلی.
- اجرای محلی گزارش‌شده در دور قبل (2026-10-21، SDK 10.0.113): ۲۰۴ تست .NET موفق، `check_static_assets.py` PASS، تست‌های کلاینت (۲۴) موفق — طبق `WORK_LOG.md`.

### آنچه `Implemented` است
- Razor Pages + Minimal API `/api/v1` + کلاینت React در `/app`، هدف `net10.0`، EF Core 10، SQL Server.
- مدل چندشرکتی: `Company`، `UserCompanyMembership`، `CompanyRole`، `PermissionDefinition`، `CompanyRolePermission`، `FiscalPeriod`، `SecurityAuditEvent`؛ تعیین دسترسی شرکت فقط با `CompanyAccessService` (D-013).
- **Migrationها وجود دارند:** `InitialCreate`، `AlignSchemaWithModel`، `WidenUserPasswordHash` (مسیر `Infrastructure/Persistence/Migrations`). اظهار قدیمی «Migration ساخته نشده» منسوخ است.
- ورود امن با `PasswordHasher<T>` (ارتقای هش SHA-256 قدیمی هنگام ورود)، Cookie + Anti-forgery، Rate Limiting، CSP/هدرهای امنیتی، اعتبارسنجی مجدد نشست.
- فرایند Publish قطعی و Smoke Test در CI؛ راه‌اندازی اولیه دیتابیس (Issue #22).

### آنچه `NotImplemented` است
- **هیچ ماژول حسابداری** (سند، سرفصل، گزارش) در کد نیست.
- **هیچ سیستم لایسنس/مشتری تجاری/نصب/زیرسیستم** (D-020..D-027؛ `docs/LICENSING.md`).
- **مصرف مجوز عملیاتی:** `PermissionDefinition`/`CompanyRolePermission` در دیتابیس هستند ولی در `Server/` بررسی نمی‌شوند (D-025).
- Global Query Filter (طبق D-013 عمداً وجود ندارد)، OpenAPI.

### وضعیت Activation قدیمی (اصلاح گزاره منسوخ)
`ActivationKeysHandlerMiddleware` **کد مرده است**: `UseActivationKeys()` در `Server/Program.cs` فراخوانی نمی‌شود (از commit `370fe67`، 2026-10-17، Issue #22). گزاره قدیمی «در محیط‌های دیگر فعال است» **منسوخ و نادرست** است. هیچ کنترل لایسنس در برنامه فعال نیست. وجود مشتری Production با Activation قدیمی: **نامشخص**. جزئیات: D-028.

### ریسک‌ها و تصمیم‌های باز
- هویت: چهار دامنه (صفحات `Admin`، Master زیرساختی، نقش شرکتی، مدیر فروشنده) باید طبق D-029 جدا بمانند؛ `UserCompanyMemberships.UserId` بدون FK است.
- دوره ارفاق ۳۰ روزه، فهرست زیرسیستم‌ها، الگوریتم امضا، مسیر گذار Activation قدیمی و کپی ماشین مجازی: `NeedsApproval` (ر.ک. `docs/LICENSING.md` بخش ۶). کپی کامل VM در نصب آفلاین قابل جلوگیری نیست.
- مسیر مرده Google OAuth در صفحه ورود (AUD-2026-10-21-02)؛ نبود فایل `LICENSE` در مخزن؛ ناهمخوانی نام‌ها (Template/TarazAva/Dtat/Faranou)؛ Branch protection مخزن نامشخص؛ شکاف دستور تست `dotnet test Template.sln` در CI با `--solution` لازم در SDK محلی 10.0.113 — ر.ک. `docs/REPOSITORY_AUDIT.md`.

---
**بخش‌های زیر تاریخی‌اند (وضعیت اولیه بازسازی). موارد منسوخ: ذکر «dotnet نصب نیست/Build اجرا نشده»، «Migration نیست»، «پروژه تست موجود نبود»، «Activation فعال است»، و «Google OAuth کامنت شده» (در واقع Handler ثبت نشده است).**

## هدف (تاریخی)
پایه‌سازی پروژه موجود ASP.NET Core Razor Pages برای توسعه مرحله‌ای و قابل بازبینی.

## وضعیت فعلی پس از بازسازی اولیه
- در شاخه `main` هدف‌گذاری به `net10.0` منتقل شده است؛ CI پس از Merge باید سبز شود.
- نسخه NuGetها با Central Package Management در `Directory.Packages.props` متمرکز شده است.
- تحلیلگرهای .NET و تنظیمات Nullable در سطح مخزن فعال شده‌اند.
- پروژه تست اولیه اضافه شده و به Solution افزوده شده است.
- گردش‌کار CI برای Restore، Build و Test اضافه شده است.
- مقادیر MasterPassword و ActivationKeys از فایل‌های تنظیمات حذف شده‌اند؛ مقادیر لازم باید در محیط مناسب پیکربندی شوند.
- حساب مدیر نمونه با اطلاعات تماس و رمز عبور ثابت از EF Core seed حذف شده است؛ ایجاد حساب واقعی باید از مسیر امن مدیریت هویت انجام شود.
- ~~در Development، Middleware فعال‌سازی اجرا نمی‌شود؛ در محیط‌های دیگر فعال است.~~ **منسوخ (2026-10-21):** پس از commit `370fe67` این Middleware به Pipeline متصل نیست (کد مرده)؛ D-028.
- `Program.cs` از محیط استاندارد ASP.NET Core پیروی می‌کند و نبود Connection String را با پیام روشن گزارش می‌دهد.

## محدودیت مهم
در محیط اجرای این بازسازی، `dotnet` نصب نیست؛ بنابراین Restore، Build، Test و بررسی هشدارهای کامپایل اجرا نشده‌اند. فایل‌ها و XML/JSON به‌صورت ایستا بررسی می‌شوند؛ CI باید اولین Build واقعی را انجام دهد.

## ریسک‌های باقی‌مانده
1. پروژه اکنون `.NET 10 LTS` را هدف گرفته است؛ خطاهای Build در CI باید قبل از ادامه توسعه برطرف شوند.
2. احراز هویت فعلی یک راهکار قدیمی با نام کاربری مرکزی و SHA-256 بدون salt است؛ برای تولید مناسب نیست و باید با ASP.NET Core Identity یا PasswordHasher استاندارد جایگزین شود.
3. پروژه `Application` به‌عنوان مرز آماده Use Case ایجاد شده است؛ persistence به `Infrastructure/Persistence` منتقل شده (با حفظ namespace قدیمی `Data`)، اما دسترسی مستقیم به EF Core در PageModelها هنوز وجود دارد و باید مرحله‌ای و همراه تست حذف شود.
4. در مخزن پروژه تست موجود نبود؛ تست اولیه فقط قرارداد تابع Hashing موجود را تثبیت می‌کند و جای تست‌های واقعی را نمی‌گیرد.
5. کتابخانه‌های فرانت‌اند مدیریت‌شده با LibMan هنوز به‌صورت جامع ارتقا داده نشده‌اند تا تغییر Major بدون آزمون UI وارد نشود.
6. صفحات About/Contact/SEO هنوز شامل نام و اطلاعات نمونه صاحب قالب هستند و باید قبل از انتشار با اطلاعات محصول جایگزین شوند.
7. مسیر Google OAuth در صفحه وجود دارد اما ثبت Handler در `Program.cs` کامنت شده است؛ باید فعال یا حذف شود.

## معیار ورود به فاز بعد
- اجرای Restore/Build/Test روی .NET 10 SDK و رفع خطاهای CI.
- بررسی Migration و حفظ داده‌های موجود.
- تعیین مدل احراز هویت، نقش‌ها و مجوزها.
- ثبت Issueهای مهاجرت معماری و افزودن تست برای مسیرهای حیاتی.

## بررسی تکمیلی 2026-10-16
- `docs/REPOSITORY_AUDIT.md` گزارش یافته‌های بررسی ایستا و ریسک‌های باقی‌مانده است.
- `docs/CLASS_REVIEW_INVENTORY.csv` فهرست 199 فایل C# و خروجی اسکن ساده است؛ این فایل به‌تنهایی جای بازبینی رفتاری خط‌به‌خط و تست را نمی‌گیرد.
- Redirect ورود به URL محلی محدود شد؛ Cookie تنظیمات پایه امن‌تری گرفت؛ Middleware قدیمی دیگر Exception را بی‌صدا نمی‌بلعد.
- اسکریپت کنترل دارایی CDN به CI افزوده شد.
- نسخه‌های فعلی Bootstrap (5.2.2) و Bootstrap Icons (1.9.1) هنوز نیاز به ارتقای واقعی فایل‌های محلی دارند؛ این کار به علت نبود شبکه در محیط بررسی انجام نشد.
- Restore/Build/Test هنوز باید روی دستگاه توسعه یا CI اجرا و نتیجه ثبت شود.

## 2026-10-17 — Issue #16: foundation for tenant data model and .NET 10
- Target framework و نسخه SDK در شاخه کاری برای .NET 10 LTS تنظیم شده‌اند؛ تأیید Build واقعی هنوز لازم است.
- مدل‌های Company، UserCompanyMembership، FiscalPeriod، CompanyRole، PermissionDefinition، CompanyRolePermission و SecurityAuditEvent و پیکربندی EF Core آن‌ها اضافه شده‌اند.
- Connection String پیش‌فرض توسعه به ریشه استاندارد `ConnectionStrings:ConnectionString` منتقل شده و از Environment/User Secrets قابل override است.
- **محدودیت:** Login فعلی هنوز Legacy است؛ عضویت جدید هنوز به ASP.NET Core Identity متصل نشده و کنترل کامل Tenant در درخواست‌ها فعال نشده است. Migration رسمی برای دیتابیس‌های موجود و آزمون SQL Server باید جداگانه تکمیل شود.
- **تست:** این تغییر از طریق GitHub API و بدون اجرای SDK در محیط ویرایش اعمال شده است؛ Restore/Build/Test محلی توسط این Agent اجرا نشده‌اند. CI باید نتیجه واقعی را ثبت کند.

## وضعیت پس از Merge مربوط به Issue #16 — 2026-10-17
- PR #17 در `main` ادغام شده است: https://github.com/hamidreza1394/Accounting/pull/17
- Merge commit: `1e0ec4e10799a3a949f33f73659f5b4e656aaff2`.
- مدل پایه چندشرکتی، دوره مالی، عضویت شرکت، نقش/مجوز، رویداد امنیتی، پیکربندی EF Core و تنظیمات قابل تغییر اتصال SQL Server در مخزن ثبت شده‌اند.
- هدف پروژه به .NET 10 / EF Core 10 منتقل شده است.
- **CI سبز نیست/هنوز تأیید نشده:** اجرای CI شاخه Feature با Restore موفق ولی Build ناموفق تمام شد؛ خطاهای مشاهده‌شده مربوط به استفاده از `System.Drawing.Image` در `Server/Pages/Admin/FileManager/PartialViews/_DisplayPictures.cshtml` پس از حذف مرجع `System.Drawing.Common` است. اجرای CI روی Merge commit در زمان ثبت این یادداشت هنوز در حال اجرا بود. وضعیت را از https://github.com/hamidreza1394/Accounting/actions بررسی کن.
- **مهم:** Migration ساخته یا اعمال نشده است؛ `Database.EnsureCreated()` قدیمی باقی مانده؛ Login هنوز Legacy است و ASP.NET Core Identity، tenant resolution، فیلترهای سراسری Tenant، policy authorization و تست‌های cross-tenant تکمیل نشده‌اند.
- این مرحله فقط پایه مدل و پیکربندی است و برای Production آماده نیست.

## 2026-10-17 — Issue #22 first-run database setup (branch in progress)
- پیاده‌سازی اولیه فرم راه‌اندازی دیتابیس، ذخیره محلی محافظت‌شده Connection String، کد یک‌بارمصرف setup، آزمایش اتصال و ایجاد/مهاجرت دیتابیس تازه در شاخه `feature/issue-22-database-first-run-setup` ثبت شده است.
- رشته اتصال صریح از User Secrets/Environment بر تنظیمات محلی مقدم است. رشته اتصال پیش‌فرض از `appsettings.Development.json` حذف شده تا فرم first-run در توسعه قابل استفاده باشد.
- Migration روی دیتابیس دارای جدول‌ها خودکار اجرا نمی‌شود تا دیتابیس قدیمی مبتنی بر `EnsureCreated()` ناخواسته تغییر نکند.
- **وضعیت تأیید:** Restore/Build/Test و اتصال واقعی SQL Server هنوز اجرا/تأیید نشده‌اند. تا بررسی CI و تست SQL Server، این تغییر برای Production تأییدشده نیست.
- گزارش handoff: `docs/handoffs/ISSUE-22-database-first-run-setup.md`.

## 2026-10-19 — Issue #30 تکمیل احراز هویت صفحه ورود
- جریان ورود با DI واقعی، Post/Redirect/Get، پاک‌سازی رمز از `ModelState` تکمیل شد. (اصلاح 2026-10-23: مقصد پیش‌فرض پس از ورود اکنون `/app/` (انتخاب شرکت و دوره مالی) است و حساب Master به `/` می‌رود؛ `/Account/LoginSuccess` فقط Redirect می‌کند.)
- رمز عبور به `PasswordHasher<T>` منتقل شد؛ هش قدیمی SHA-256 پذیرفته و پس از ورود موفق ارتقا می‌یابد.
- Migration `WidenUserPasswordHash` ستون `Users.Password` را به `varchar(255)` بزرگ می‌کند.
- **تأییدشده:** `dotnet restore`, `dotnet build -c Release` (0 error), `dotnet test` (90/90), `scripts/check_static_assets.py`, `git diff --check`.
- **تأییدنشده:** اجرای Migration روی SQL Server واقعی و آزمون End-to-End روی مرورگر در این محیط انجام نشده است.
- گزارش: `docs/handoffs/ISSUE-30-secure-login-authentication.md`.

## 2026-10-20 — ارتقای معماری (شاخه `feature/faranou-modern-architecture`)
- **مبنا:** `main` در `f539a36` (CI سبز).
- **Backend:** سرویس `CompanyAccessService` (تعیین Tenant از عضویت فعال در دیتابیس)، API نسخه 1 در `/api/v1` (نشست، توکن Anti-forgery، خروج، شرکت‌ها، نمای کلی شرکت)، پاسخ 401/403 برای API، `Cache-Control: no-store` و پاسخ خطای عمومی با Log. Claim شناسه کاربر صادر می‌شود و Claimهای `TenantId` حذف شدند.
- **اصلاحات:** داشبورد Razor خطای دیتابیس را دیگر نمی‌بلعد؛ خروج فقط با POST و Anti-forgery؛ ثبت‌نام دیگر موفقیت ساختگی گزارش نمی‌کند؛ منوی مدیریت فقط برای Admin نمایش داده می‌شود (کنترل اصلی همچنان `[Authorize(Roles = Admin)]` است).
- **Frontend:** `ClientApp` با React 19.3، TypeScript 7 (strict)، Vite 8، Tailwind 4؛ داشبورد راست‌چین فارسی در `/app` با داده واقعی (شرکت‌ها و دوره‌های مالی)، حالت خالی/خطا، تاریخ شمسی فقط در نمایش، فونت محلی.
- **تأییدشده:** CI GitHub Actions روی شاخه (Build، همه تست‌های .NET، jsdom، Migration guards، `has-pending-model-changes`، و Job کلاینت) — نتیجه در PR ثبت شده است. محلی: `npm run typecheck`، `npm test` (۱۸ تست)، `npm run build`، `npm run check:offline`، `scripts/check_static_assets.py`، رندر واقعی در Chromium (دسکتاپ/موبایل) با API شبیه‌سازی‌شده.
- **تأییدنشده:** اجرای برنامه روی SQL Server واقعی و آزمون End-to-End ورود → `/app` روی مرورگر با سرور واقعی؛ Build/Test .NET در محیط Agent (NuGet در دسترس نبود) — فقط CI.
- **هنوز وجود ندارد:** هیچ ماژول حسابداری (سند، سرفصل، گزارش)، OpenAPI، Global Query Filter، انتقال صفحه ورود به React.
- گزارش کامل: `docs/handoffs/ISSUE-UNNUMBERED-faranou-modern-architecture.md`.
- **به‌روزرسانی:** PR #38 در `main` ادغام شد (`207d81f`).

## 2026-10-20 — بازبینی امنیتی پس از PR #38 (شاخه `security/post-pr38-hardening`)
- اعتبارسنجی مجدد نشست در هر درخواست، CSP و هدرهای امنیتی، Rate Limiting قابل تنظیم، Exception Handler اختصاصی API، `no-cache` برای index.html کلاینت.
- فرایند انتشار قطعی (`scripts/publish.sh`/`publish.ps1`)، توقف Publish بدون کلاینت، Smoke Test خروجی Publish در CI.
- بررسی آفلاین بازنویسی و با تست پوشش داده شد.
- ۲۷ تست Integration HTTP با `WebApplicationFactory` روی **SQL Server 2022 واقعی در CI**.
- **تأییدشده در CI:** Restore/Build، ۱۶۴ تست .NET (۰ رد، ۰ Skip) با SQL Server، jsdom، گاردهای Migration، `has-pending-model-changes`، اسکن آسیب‌پذیری NuGet (موردی نیست)، Job کلاینت، Publish و Smoke Test.
- **اجرانشده در محیط Agent:** Build/Test .NET (NuGet مسدود)، `publish.ps1` (ویندوز).
- گزارش: `docs/handoffs/ISSUE-UNNUMBERED-post-pr38-security-review.md`.

## 2026-10-20 — پیگیری آمادگی Production (شاخه `security/production-readiness-followup`)
- پایه: `main` @ `2511907` (ادغام PR #39).
- محافظ پوشه خروجی در `publish.sh`/`publish.ps1` با تست؛ اجرای واقعی `publish.ps1` روی Windows در CI.
- Proxy مورد اعتماد، بررسی `AllowedHosts`، دستور تولید اعتبارنامه Master و امکان خاموش‌کردن قالب قدیمی آن.
- حذف inlineهای Razor و اجباری‌شدن CSP آن‌ها (به‌جز PageManager)، Endpoint گزارش CSP (پیش‌فرض خاموش)، اصلاح نام فونت‌ها برای میزبان حساس به حروف.
- E2E مرورگر واقعی ← سرور منتشرشده ← SQL Server 2022.
- **تأییدشده در CI:** ۲۰۴ تست .NET (۰ رد، ۰ Skip) روی SQL Server؛ ۱۲ تست E2E؛ تست‌های محافظ Bash و PowerShell (Linux و Windows)؛ انتشار Linux + Smoke؛ انتشار Windows؛ Job کلاینت؛ اسکن NuGet.
- **نامعین:** دامنه، Proxy و تعداد نمونه Production (پرسش‌های باز در `docs/DEPLOYMENT.md`).
- گزارش: `docs/handoffs/ISSUE-UNNUMBERED-production-readiness-followup.md`.

## 2026-10-21 — ممیزی جامع، تکمیل تیم Agent، تست واقعی (شاخه `fix/comprehensive-quality-hardening`)
- پایه: `main` @ `8244bf3`.
- تیم Subagent به ۹ نقش رسید (۳ مورد جدید: `database-engineer`, `devops-release-engineer`, `code-reviewer`)؛ هیچ Agent قبلی حذف نشد.
- تناقض نسخه .NET 9/10 در `docs/AGENT_START_PROMPT.md`، `docs/prompts/CODEX_PROMPT.md`، `docs/prompts/COPILOT_PROMPT.md` رفع شد (مطابق D-007 واقعی).
- **شکست CI Job `publish` روی `main`@`8244bf3` (Run 39483239598) با شواهد واقعی Flaky تشخیص داده شد، نه Regression:** بازتولید محلی ۶/۶ موفق + `gh run rerun` همان Run با نتیجه `success` در تمام Jobها روی همان commit. جزئیات کامل: `docs/REPOSITORY_AUDIT.md` (AUD-2026-10-21-01).
- **تست‌های واقعی این دور (همگی اجراشده و سبز):**
  - `dotnet test --solution Template.sln --configuration Release` → `total: 204, failed: 0, succeeded: 204, skipped: 0`. (نکته ابزار: سینتکس `--solution` به‌جای مسیر مستقیم Sln در .NET SDK 10.0.113 لازم است.)
  - `python3 scripts/check_static_assets.py` → PASS.
  - `dotnet format Template.sln --verify-no-changes --no-restore` → بدون تغییر لازم.
  - `npm ci && npm run typecheck && npm test -- --run && npm run build && npm run check:offline` در `ClientApp` → همه موفق (۲۴ تست Vitest Pass؛ Build و بررسی آفلاین بدون خطا).
- **ریسک باقی‌مانده بدون تغییر:** مسیر مرده Google OAuth (`AUD-2026-10-21-02`، نیاز به تصمیم حذف/تکمیل)، آسیب‌پذیری Low در `vite` (`AUD-2026-10-21-03`، فقط ابزار توسعه)، عدم امکان تست SQL Server واقعی در این محیط (`FARANOU_TEST_SQLSERVER` اجرا نشد).
- گزارش: `docs/handoffs/ISSUE-UNNUMBERED-comprehensive-quality-hardening.md`.

## انتخاب شرکت و دوره مالی (D-031) — 2026-10-21
- `Implemented` در شاخه `feature/company-fiscal-period-selection` (PR باز، ادغام‌نشده): `/api/v1/context`، Cookie زمینه کاری، صفحه انتخاب، صفحات مسدود، نوار زمینه، کیت UI کوچک.
- `Verified` فقط محلی: ۲۵۳ تست .NET (Provider حافظه‌ای)، ۴۸ تست کلاینت، Build کلاینت و بررسی آفلاین، بررسی بصری با API شبیه‌سازی‌شده. CI و E2E روی SQL Server هنوز اجرا نشده‌اند.
- `Accepted` (D-032، تصمیم کارفرما): Open = ورود عادی، Closed = فقط مشاهده/گزارش، تغییر زمینه حین نشست با ممیزی؛ `Implemented` در شاخه. `NotImplemented`: اِعمال فقط‌خواندنی روی Endpointهای نوشتن آینده.
- `NeedsApproval`: رفتار دوره `Archived` و دوره‌های آینده.
- **بازطراحی صفحه انتخاب (2026-10-23):** `Implemented` در شاخه `feature/work-context-selector-redesign` (PR ادغام‌نشده): جریان اول دوره مالی، بعد شرکت؛ لوگوی رسمی بریده‌شده؛ فونت Vazirmatn (OFL) محلی؛ بدون تغییر API/Schema. `Verified` در این محیط: ۷۶ تست کلاینت، ۴۹۵ از ۴۹۷ تست .NET روی SQL Server واقعی (۲ Skip)، ۲۴ تست E2E؛ بازبینی انسانی نهایی و ابزار دسترس‌پذیری اجرا نشده. جزئیات: `docs/WORK_CONTEXT_SELECTOR_UI.md`.

## آمادگی کاربران هم‌زمان ابری (Issue #49، ممیزی 2026-10-22)

- **وضعیت ظرفیت 100 کاربر:** `NotVerified`. در این دور فقط ممیزی مخزن و مستندات انجام شده؛ آزمون بار روی محیط واقعی اجرا نشده است.
- **شواهد معماری موجود:** Modular Monolith، .NET 10/EF Core 10/SQL Server، Razor Pages + API هم‌مبدأ `/api/v1` + React، Rate Limiting و تنظیمات Reverse Proxy. جزئیات در `docs/CLOUD_CONCURRENCY_READINESS.md`.
- **شکاف‌ها:** آزمون بار قابل تکرار در مخزن یافت نشد؛ تعداد نمونه/مشخصات Production باز است؛ limiter به‌ازای هر نمونه است؛ ماژول‌های حسابداری و آزمون صحت نوشتن مالی هنوز پیاده‌سازی نشده‌اند.
- **محدودیت این ممیزی:** فایل‌های کد و مستندات از GitHub بررسی شدند؛ Build/Test/Load Test در این دور اجرا نشده‌اند. هیچ نتیجه runtime از روی جست‌وجوی کد استنباط نشده است.
- **گام بعدی:** اجرای پرامپ `docs/prompts/CLOUD_CONCURRENCY_IMPLEMENTATION_PROMPT.md` در شاخه مستقل Issue #49، با رعایت کامل `AGENTS.md` و بدون merge خودکار.

## گروه شرکتی، گزارش تجمیعی و تلفیقی (D-033..D-035) — وضعیت پس از ادغام PR #53 (2026-10-22)
- **وضعیت Git:** PR #53 ادغام شده است؛ Merge commit در `main`: `1d30436d25b4f1e76b95e76a764afe249fd84f6f`. [CI](https://github.com/hamidreza1394/Accounting/actions/runs/39826940050): همه Jobهای گزارش‌شده موفق.
- `Implemented`: جداول گروه/عضویت/مالکیت/پروفایل/اجرا/محدوده اجرا، Migration افزایشی `20261022150943_AddCorporateGroups`، قواعد دامنه، `CompanyAccessService.HasPermissionAsync` و `CorporateGroupService`. گزارش محلی قبلی ۳۰۵/۳۰۵ تست SQL Server 2022 در handoff تاریخی ثبت شده است؛ این سطر ادعای اجرای مجدد محلی در این بازبینی نیست.
- `NotImplemented`: API/UI گروه، تخصیص مجوز به نقش‌ها، دفتر/کدینگ، تعدیلات و تطبیق درون‌گروهی؛ `Blocked`: گزارش عددی تا وجود دفتر و کدینگ؛ مرز `CustomerAccount` در ابر مشترک و چرخه کنترلی همچنان `NeedsApproval`.
- Migration روی دیتابیس مشتری/تولید اعمال نشده است.
- گزارش اولیه: `docs/handoffs/ISSUE-UNNUMBERED-corporate-groups-consolidation.md`.

## بازطراحی راه‌اندازی دیتابیس و تنظیمات اتصال (D-036) — 2026-10-23
- **وضعیت Git:** شاخه `feature/database-setup-redesign`؛ Commit/Push/PR انجام نشده و ادغام نشده است. به‌همین دلیل `main` هنوز مسیر قدیمی `TarazAva` را دارد.
- `Implemented` (فقط در شاخه): پوشه تنظیمات `Farano` با سیاست مسیر، رمزنگاری با `ApplicationName=Farano`، مهاجرت فقط‌خواندنی از `TarazAva`، حالت‌های Configured/Setup/Blocked، فرمان `--settings status|migrate`، مراحل و کدهای خطای راه‌اندازی، رد دیتابیس بیگانه، رفع دو علت پیام عمومی «اطلاعات فرم را بررسی کنید»، بازطراحی UI. جزئیات: [`DATABASE_SETUP.md`](DATABASE_SETUP.md).
- **`Verified` محلی توسط Lead (2026-10-23، SDK 10.0.402، SQL Server 2022 واقعی):** build ۰ خطا؛ ۴۸۹ تست، ۴۸۷ موفق، ۰ ناموفق، ۲ Skip (دو تست `chmod` با root)؛ E2E ۱۸ از ۱۸؛ ClientApp ۴۸ از ۴۸؛ `check_static_assets.py` PASS. بدون SQL Server (گزارش Agent پیاده‌ساز، دوباره اجرا نشد): ۴۶۹ موفق/۲۰ Skip. CI هنوز باز نشده.
- `NeedsApproval`: تصمیم D-036 و املای Farano/Faranou.
- **اجرا نشده:** رفتار Windows (DPAPI، Service، IIS، UNC، `HardenWindowsAcl` — فقط کامپایل شده)؛ Login SQL با رمز منقضی/غیرفعال؛ CI؛ دو POST هم‌زمان روی HTTP؛ POST بوت‌استرپ Master روی HTTP.
- **بازبینی:** `code-reviewer` یک دور بدون High؛ `security-reviewer` دو دور، پایان بدون Critical/High/Medium؛ `architect` روی Diff نهایی اجرا نشد.
- **یافته باز:** `AddDataProtection` سراسری تنظیم نشده (AUD-2026-10-23-02). E2E صفحه راه‌اندازی به‌روز و موفق شد (AUD-2026-10-23-01 حل‌شد).
- گزارش: `docs/handoffs/ISSUE-UNNUMBERED-database-setup-redesign.md`.

## مرز مشتری، شرکت پیش‌فرض و برچسب‌های رابطه (D-037..D-040) — 2026-10-23
- **وضعیت Git:** PRهای #65، #67، #68، #69 ادغام شده‌اند (Issue #66 بسته است). PR #68 (`4bcee61`) ستون‌ها و Endpointها را بدون ADR/handoff/`WORK_LOG` ادغام کرد و شرحش می‌گفت Build/Test اجرا نشده. این بازبینی در شاخه `feature/customer-boundary-audit-and-docs` است (Commit/PR در زمان نگارش ثبت نشده).
- `Implemented` (در کد): `Users.DefaultCompanyId` و `POST /api/v1/context/default-company` (D-039)؛ `Companies.CustomerBoundaryId`، `POST .../operator/customer-boundaries/assign` و `GET .../operator/customer-boundaries/diagnostics` (فقط حساب زیرساختی)؛ اعمال مرز در `CorporateGroupService`؛ برچسب‌های `relationshipTypes` در `GET /api/v1/context`؛ پیش‌انتخاب سال/شرکت بدون ورود خودکار (D-038، D-040). تصمیم‌ها: D-037 و D-038 و D-039 و D-040.
- **وضعیت تأیید:** `Verified` در این سند ادعا نمی‌شود. CI اجرا نشده (سقف صورتحساب GitHub؛ Jobها شروع نمی‌شوند). نتیجه اجرای محلی (SQL Server واقعی): ۵۲۴ تست .NET با ۰ شکست و ۲ ردشده، Vitest ۹۴/۹۴، E2E ۲۹/۲۹ — جزئیات در handoff. اجرا نشده: Firefox، Safari، axe، HTTPS پشت Proxy.
- `NotImplemented`: API/UI گروه شرکتی و گزارش گروه؛ نگاشت سمت فروشنده `CustomerAccount` ← (نصب، مرز)؛ رویه اصلاح/ادغام/تفکیک/فروش شرکت؛ تریگر دیتابیس مرز.
- `NeedsApproval`: واژگان برچسب‌ها و نمایش آن برای عضو بدون `corporate-groups.view`؛ رویه اصلاح مرز و تریگر دیتابیس؛ تأیید پسا‌واقع کارفرما برای D-038..D-040 (انحراف پیاده‌سازی: PR #68 پیش از ثبت ادغام شد).
- ریسک‌های باقی‌مانده و شرح: `docs/SECURITY.md` (بخش مرز مشتری) و D-038. گزارش: `docs/handoffs/ISSUE-66-customer-boundary-default-company-audit.md`.

## فاز صفر لایسنس و سامانهٔ مرکزی — 2026-10-24 (فقط مستندات)
- **مبنا:** `main`@`8c1e7a3`؛ شاخهٔ کار `docs/licensing-central-system-phase0`؛ هیچ کد اجرایی، Schema، Migration یا وابستگی تغییر نکرد.
- **شواهد اجرا در همین بررسی (SDK 10.0.402، Linux):** Release Build با ۰ خطا؛ ۴۰۷ تست .NET غیر-Integration موفق (۱۶ ردشده، ۰ ناموفق)؛ ۹۴ تست Vitest و typecheck موفق؛ `check_static_assets.py` PASS. **اجرا نشد:** تست‌های SQL Server/Integration/E2E (Docker در دسترس نیست)، CI، `npm run build`. اعداد ۵۲۴/۲۹ و CI سبز در این سند همچنان نقل از مستندات‌اند.
- **تصمیم‌ها:** D-041 `Accepted` (مشروط به گاردها: همین مخزن با Host/DB/هویت/انتشار مستقل، بدون مخزن جدید)؛ D-042..D-044 `Proposed` + `NeedsApproval`؛ مخزن جدا `Deferred`. فهرست باز: `docs/LICENSING_OPEN_DECISIONS.md`.
- **وضعیت لایسنس:** همچنان `NotImplemented` (هیچ پروژه، جدول، API یا صفحه‌ای ساخته نشد). Activation قدیمی کد مرده است (D-028).
- **یافته‌های ممیزی مجدد:** AUD-2026-10-24-01..09 در `docs/REPOSITORY_AUDIT.md`؛ مهم‌ترین‌ها: نبود مسیر ساخت اولین شرکت/مدیر (01)، نبود گارد جداسازی بستهٔ مشتری و اسکن اسرار (06)، ممیزی قابل‌ویرایش (04)، ریسک حفاظت کلید در Linux (02).
- **اصلاح انحراف مستندات (D-030):** D-031/D-036 در `main` موجودند (یادداشت در `DECISIONS.md`)؛ شمارهٔ ADR بعدی در `AGENTS.md`/`CLAUDE.md` اصلاح شد (D-045).
- **گام بعدی (پس از تأیید مالک):** مرحلهٔ L1 در `docs/ROADMAP.md` فاز 8؛ پیش‌شرط: پاسخ OD-01، OD-02، OD-12.

## وضعیت Vendor بعد از Issue #103 (2026-10-26)
- D-047 باید به‌عنوان معماری پذیرفته‌شده خوانده شود؛ یادداشت تاریخی «پس از تأیید مالک» در بخش‌های قدیمی این فایل به‌روز نشده و دیگر وضعیت جاری نیست.
- شاخهٔ security/issue-103-vendor-auth-mfa-v2 شامل APIهای Identity password→TOTP/passkey، Cookie session، antiforgery، rate limiting و fallback policy فعال/MFA است؛ هنوز در main نیست و CI/بازبینی migration باید موفق شود.
- Migration ثبت‌شدهٔ `20261026045412_VendorAddPasskeySupport` و snapshot به شاخه افزوده شدند؛ workflow دیگر scaffolding موقت ندارد. CI جدید باید نبود drift مدل و اجرای migration را تأیید کند.
- باقی‌مانده‌های اصلی: bootstrap امن نخستین مدیر، اتصال/تکمیل audit chain و checkpoint مستقل، RBAC و maker-checker، مدل مشتری/قرارداد/لایسنس، KMS/HSM، UI پنل و deployment واقعی.
- هیچ schema/migration دیتابیس مشتری تغییر نکرده است.

## Vendor follow-up — ثبت تکراری Identity (2026-10-26)
- کد فعلی پس از merge نشان داد Identity در `AddVendorPersistence` و دوباره در `Vendor.Host/Program.cs` ثبت می‌شود؛ این با معماری مستند «یک محل ثبت persistence/Identity» ناسازگار است.
- شاخهٔ `fix/vendor-identity-registration-single-source` ثبت Identity را به Persistence محدود کرده و SchemaVersion، SignInManager و token providers را در همان ثبت حفظ می‌کند.
- وضعیت: اصلاح پیشنهادی در شاخه، **Not verified** تا سبز شدن Vendor CI و integration tests روی SQL Server. علت ریشه‌ای شکست قبلی هنوز قطعی فرض نمی‌شود.

- CI evidence: Vendor CI run [40285919870](https://github.com/hamidreza1394/Accounting/actions/runs/40285919870) failed only in the runtime auth integration test at `Database.MigrateAsync` with `PendingModelChangesWarning`; frontend checks, .NET build and EF CLI snapshot check passed. PR #132 consolidates Identity registration, but the cause remains **unconfirmed until rerun**.

- **یافتهٔ مهم‌تر دربارهٔ migration:** فایل `20261026045412_VendorAddPasskeySupport.Designer.cs` در `main` غایب بود. شاخهٔ PR #132 اکنون `BuildTargetModel` این migration را اضافه کرده و تست SQL Server، اعمال migration و جدول `VendorAdminUserPasskeys` را صریح بررسی می‌کند. این با شکست runtime `PendingModelChangesWarning` سازگار است؛ تا CI سبز، رفع‌شدن آن تأیید نشده است.

## CI follow-up — SignInManager registration
- Vendor CI run 40286276604 found a compile error (`IdentityBuilder` has no `AddSignInManager` in Persistence project). Follow-up branch moves only SignInManager registration to Vendor.Host while keeping IdentityCore/store registration single-source. Status: Not verified until CI passes.

## Vendor CI follow-up — Issue #134 (2026-10-26)
- Vendor CI run [40287063856](https://github.com/hamidreza1394/Accounting/actions/runs/40287063856) failed during `dotnet build` because `AddDefaultTokenProviders()` is not available from the Persistence class library's current compile-time references. All frontend typecheck/tests/build and asset-budget checks passed in that run; .NET tests were skipped after the build failure.
- Branch `fix/vendor-identity-token-providers` moves only token-provider registration to `Vendor.Host`, retaining IdentityCore/store registration in Persistence and preserving token-provider behavior.
- Status: **Implemented in branch / Not verified** until fresh Vendor CI completes Build, model snapshot check, SQL Server integration tests and publish.

### Issue #134 — CI follow-up 2
- Vendor CI run [40288514593](https://github.com/hamidreza1394/Accounting/actions/runs/40288514593) تأیید کرد خطای قبلی Persistence برطرف شده، اما Build سپس در Host شکست خورد: `AddSignInManager` نیز extension روی `IdentityBuilder` است، نه `IServiceCollection`.
- شاخهٔ PR #135 اصلاح شد تا `AddSignInManager()` و `AddDefaultTokenProviders()` هر دو از طریق یک `IdentityBuilder` در Host ثبت شوند. وضعیت همچنان **Not verified** تا اجرای تازهٔ CI.

## Vendor Issue #195 — مدیریت metadata لایسنس (شاخهٔ در حال اعتبارسنجی)
- **وضعیت:** `Implemented / Not yet Verified` تا موفقیت Vendor CI و .NET CI روی head نهایی.
- فرم ثبت/ویرایش metadata لایسنس Draft به APIهای موجود متصل شده است؛ فهرست‌ها از `customerId` فیلتر می‌شوند تا قرارداد یا نصب مشتری دیگر در انتخاب‌گرها ظاهر نشود.
- تست‌های UI برای ایجاد، روابط اختیاری، تاریخ UTC، مجوز، RowVersion و Draft-only؛ تست HTTP مبتنی بر SQL Server برای فیلتر customerId اضافه شده‌اند.
- **خارج از محدوده:** صدور لایسنس امضاشده، KMS/HSM، activation آفلاین و اعمال لایسنس در برنامه مشتری هنوز پیاده‌سازی نشده‌اند و مانع Production هستند. هیچ migration یا دیتابیس حسابداری مشتری تغییر نکرده است.

## Issue #214 — next signing pipeline slice (2026-10-28)
- PR #219 merged after both Vendor CI and .NET CI succeeded; it adds a validated Vendor-metadata-to-`LicensePayload` mapper and negative tests.
- PR #220 (in progress) adds a provider-backed envelope factory that signs the exact canonical UTF-8 payload bytes and validates result metadata before producing `LicenseEnvelope`. Tests verify the envelope with a temporary test-only ECDSA key and ensure unavailable signer/invalid payloads fail closed.
- Not production-ready: envelope persistence, atomic sequence/status update, approval integration, a real KMS/HSM or remote signer, key rotation/runbook, and operational issuance/revocation tests remain. No customer DB schema changes are permitted.

## Vendor provisioning signer boundary — 2026-10-28 (PR #241)
- PR [#241](https://github.com/hamidreza1394/Accounting/pull/241) merged as `9ff7ae3a1cc9a2a2623335740f8adeb2b536417f`; final PR head was `ca94836f9e46dd4c97b30665d2f1456b63f7300d`.
- Vendor CI run [40745034125](https://github.com/hamidreza1394/Accounting/actions/runs/40745034125) and .NET CI run [40745033978](https://github.com/hamidreza1394/Accounting/actions/runs/40745033978) passed on that head. .NET CI included client/typecheck/tests/build, secret scan, build/test, migration guards, E2E, and Linux/Windows publish.
- Provisioning issuance now injects `IProvisioningSigningProvider` separately from `ILicenseSigningProvider`; default provider remains unavailable/fail-closed. No private key, software fallback, customer-side DB/schema change, or production KMS/HSM adapter was added.
- Vendor onboarding now has the versioned request/approval/export path, but this does **not** mean a customer company/admin was created or that entitlements were activated. A trusted customer-side consumer and signed acknowledgement remain tracked in Issue #235.
- **Production blockers remain:** approved external provisioning/license signer with trusted key IDs and rotation, signature verification before persistence, independent immutable audit checkpoint provider/credentials, operational recovery/alerting, and controlled deployment/backup-restore verification. Vendor must not be described as production-ready until these are addressed and tested.

## وضعیت تأییدشده پس از PRهای #244–#246 — 2026-10-29

- PR #244 با merge commit `96ecc4c49475d04fdaeb889e20f9d6b51354bc8e` ادغام شد؛ اعتبارسنجی بومی فرم درخواست provisioning دوباره فعال است و آزمون رگرسیون وجود دارد. .NET CI روی PR با اجرای [40816378102](https://github.com/hamidreza1394/Accounting/actions/runs/40816378102) موفق شد؛ شامل Build/Test، E2E، publish Linux/Windows و بررسی امنیتی.
- PR #245 با merge commit `381201b478363d5035e2b9d4dd9016ab497d71d8` ادغام شد؛ فرم مشتری Vendor دیگر `noValidate` ندارد و آزمون رگرسیون مربوطه اضافه شده است. .NET CI [40816639908](https://github.com/hamidreza1394/Accounting/actions/runs/40816639908)، Vendor CI [40816639918](https://github.com/hamidreza1394/Accounting/actions/runs/40816639918) و CodeQL [40816647570](https://github.com/hamidreza1394/Accounting/actions/runs/40816647570) موفق شدند.
- PR #246 با merge commit `ecce57cbb5b8c0b058a1cea2643a27a870245b32` ادغام شد؛ اعتبارسنجی بومی فرم‌های قرارداد، نصب و metadata لایسنس فعال است و آزمون‌های رگرسیون اضافه شده‌اند. Vendor CI [40816815620](https://github.com/hamidreza1394/Accounting/actions/runs/40816815620)، .NET CI [40816815563](https://github.com/hamidreza1394/Accounting/actions/runs/40816815563) و CodeQL [40816821910](https://github.com/hamidreza1394/Accounting/actions/runs/40816821910) موفق شدند.
- **محدودهٔ تأیید:** این PRها اعتبارسنجی سمت مرورگر را اصلاح می‌کنند؛ جایگزین اعتبارسنجی سمت سرور نیستند و ایجاد شرکت/مدیر در دیتابیس مشتری را انجام نمی‌دهند. در این PRها هیچ API، schema یا migration مشتری تغییر نکرد.
- **وضعیت پس از ادغام:** اجرای CI روی آخرین `main` با SHA `ecce57cbb5b8c0b058a1cea2643a27a870245b32` آغاز شده است؛ تا زمان تکمیل runهای [40817730196](https://github.com/hamidreza1394/Accounting/actions/runs/40817730196)، [40817728004](https://github.com/hamidreza1394/Accounting/actions/runs/40817728004) و [40817727539](https://github.com/hamidreza1394/Accounting/actions/runs/40817727539)، نتیجهٔ پس از ادغام را موفق اعلام نمی‌کنیم.
- **شکاف‌های مستقل باقی‌مانده:** مصرف‌کنندهٔ قابل‌اعتماد سمت مشتری (#235)، provisioning end-to-end (#228)، signer واقعی KMS/HSM و maker-checker صدور بسته (#236/#214)، و sink مستقل checkpoint ممیزی (#107) هنوز باز هستند. بدون تصمیم/دسترسی زیرساختی، این موارد با کلید نرم‌افزاری یا تأیید جعلی جایگزین نمی‌شوند.

## Issue #235 / D-054 — single-license provisioning v4 (2026-10-30)

- PR [#318](https://github.com/hamidreza1394/Accounting/pull/318) merged. Its regression fix preserves the original HTTP status for BadHttpRequestException, returns a generic problem response and avoids Error-level logging for malformed request bodies. .NET CI and Semgrep succeeded on the PR head.
- PR [#319](https://github.com/hamidreza1394/Accounting/pull/319) is open and implements the approved single-license binding. Its current head is being validated; do not treat it as merged or verified.
- The Vendor UI selects an eligible signed license. The server derives entitlements from the latest verified envelope and accepts only an optional subset. Payload schema v4 carries licenseId and sequence; canonical v1-v3 is preserved.
- License status, validity, customer/installation binding, envelope digest/signature and sequence are checked at request creation, provisioning signing and each export. Provisioning approval uses Serializable isolation to prevent a concurrent license sequence update racing the signing decision.
- Explicitly NotImplemented: atomic MaxCompanies enforcement, adding modules to an existing company, multi-license aggregation. Existing v3 requests are not backfilled or guessed.
- No Vendor DB migration and no Customer DB schema/migration were added in this slice.
- PR #323 is the stacked schema-v4 dual-host E2E update; it must pass CI and owner review of its SQL Server workflow wiring and aliased Server project reference before merge. PR #317 is the superseded v3 test and must not be merged.
- Production signing remains unavailable by default. A deployment must configure the independent public trust set Licensing:TrustedSigningKeys and the approved external private-key signer; the branch does not create or embed a production key.

### CI feedback on D-054 branch (2026-10-30)

- Earlier Vendor CI identified a C# query range-variable collision in the Export endpoint; fixed by renaming the query variables.
- Earlier .NET CI identified one incorrect v3 canonical test vector caused by System.Text.Json escaping; the vector now uses stable ASCII and the canonical + escape.
- SQL Server tests now cover wrong customer/installation, suspended/expired license, revoked key, historical sequence, and stale sequence rejection at provisioning signing.
- Dual-host E2E adds a second export attempt after a newer license sequence is issued; re-export must fail while the previously exported package remains usable by the offline Customer Host.
- The above are fixes to prior failing runs; final CI on the latest branch heads is still pending. No PR is approved for Merge on the basis of those earlier runs.

## 2026-10-31 — Issue #364: customer offline revocation anti-rollback (software milestone merged)
- مالک محصول Migration مستقل دیتابیس مشتری و TPM-based anti-rollback را تأیید کرد؛ تصمیم D-057 پذیرفته شد.
- Branch: `feat/issue-364-tpm-revocation-state-current-main`.
- PR جاری: [#366](https://github.com/hamidreza1394/Accounting/pull/366)؛ CI روی آخرین SHA در حال اجراست.
- Customer-only schema افزوده شد: `CustomerOfflineRevocationStates` در `Data.DatabaseContext` و migration `20261031120000_AddCustomerOfflineRevocationState`. هیچ تغییر VendorDbContext/schema انجام نشده است.
- State store دو مرحله‌ای، SQL Server session application lock، pending signed envelope، recovery از crash قبل/بعد از TPM extend، نگهداری envelope امضاشده و بررسی مجدد digest/hash-chain در هر read را پیاده‌سازی می‌کند.
- TPM NV Extend hash-chain adapter با Microsoft.TSS پیاده‌سازی شده: Windows از TBS و Linux از strict local TPM device استفاده می‌کند؛ هیچ simulator fallback وجود ندارد. بدون TPM section پیکربندی، provider عمداً unavailable/fail-closed است.
- ابزار create-only provisioning برای Windows/TBS و اسکریپت Linux/tpm2-tools محدود به /dev/tpmrm0 افزوده شده‌اند؛ trust resolverهای مستقل license/revocation و DI برای RevocationAwareLicenseEnvelopeValidator نیز ثبت شده‌اند. provisioning واقعی و secret delivery/rotation هنوز اجرا/تأیید نشده‌اند.
- تست‌های SQL Server برای apply، restore قدیمی، recovery دو crash window و concurrency بین دو DbContext و تست‌های config provider اضافه شده‌اند. PR #366 در SHA نهایی ادغام شد؛ .NET CI run 41175579282 و تمام jobهایش، Vendor CI 41175579288 و Semgrep 41175579255 موفق‌اند.
- تست فیزیکی TPM روی Windows 10/11، Windows Server و Linux، اجرای provisioning و secret delivery/rotation، و اتصال call-site عملیاتی مشتری به RevocationAwareLicenseEnvelopeValidator باقی است؛ این مرحله هنوز Production-ready یا Hardware-verified نیست و Issue #364 باز می‌ماند.

## 2026-10-31 — تکمیل کلید مستقل ابطال آفلاین (PR #371)

- PR [#371](https://github.com/hamidreza1394/Accounting/pull/371) با merge commit `6f1a2972e5540de768ffd541f799ce40444c86a0` در `main` ادغام شد؛ این PR نسخهٔ بازسازی‌شدهٔ تغییرات PR #369 روی main به‌روز بود و تغییرات جدیدتر main را حفظ کرد.
- تغییرات: abstraction مستقل `IOfflineRevocationSigningProvider` با پیش‌فرض unavailable/fail-closed؛ الزام سه KeyId نسخه‌دار و متمایز برای license، provisioning/package و offline revocation؛ مسیر PKCS#11 مجزا برای کلید revocation؛ readiness برای هر سه کلید P-256 non-extractable؛ تست واحد و SoftHSM و به‌روزرسانی runbook/key ceremony.
- CI روی head نهایی PR #371 با SHA `5d1a5974972978e8cd3f97534a7a3e394404abc0` موفق شد: .NET CI run [41178574826](https://github.com/hamidreza1394/Accounting/actions/runs/41178574826)، Vendor CI run [41178574828](https://github.com/hamidreza1394/Accounting/actions/runs/41178574828)، Semgrep run [41178574818](https://github.com/hamidreza1394/Accounting/actions/runs/41178574818).
- PR [#369](https://github.com/hamidreza1394/Accounting/pull/369) پس از ثبت توضیح superseded-by-#371 بسته شد؛ هیچ تغییر منحصربه‌فردی از دست نرفت. PR [#370](https://github.com/hamidreza1394/Accounting/pull/370) نیز با موفقیت ادغام شده و شواهد CI مربوط به PR #366 را ثبت می‌کند.
- محدودیت‌ها: این merge به معنی صدور/ذخیره/انتشار signed revocation snapshot، provision شدن HSM فیزیکی، اجرای Key Ceremony عملیاتی یا اتصال نهایی validator به مسیرهای runtime مشتری نیست. این موارد همچنان در #214/#236/#364 پیگیری می‌شوند؛ provider پیش‌فرض fail-closed باقی می‌ماند.

## 2026-10-31 — Issue #214: signed offline revocation snapshot factory (PR #375)
- PR [#375](https://github.com/hamidreza1394/Accounting/pull/375) now combines the canonical snapshot factory with the Vendor transactional workflow: durable immutable snapshot history, global sequence serialization, maker-checker license revocation, and authorized no-store export.
- The service verifies the exact canonical payload signature against an independent public-key trust set before it can persist `Revoked`; license state, approval, snapshot and three audit events share one Vendor transaction. Signer/trust/sequence/audit failures remain fail-closed.
- SQL Server tests cover successful issuance, unavailable signer, audit rollback and concurrent monotonic sequence/cumulative snapshots; trust-store negative coverage is included. No local .NET/SQL Server execution is claimed.
- Current PR head is awaiting fresh .NET CI, Vendor CI, EF migration/snapshot guards and Semgrep; no merge or Verified claim until every required check succeeds.
- Remaining independent gaps: customer runtime enforcement/anti-rollback integration in #235/#364, production key ceremony/provider access under #236, and independent audit checkpoint sink under #107. No customer-side consumer, `Server/**` or customer DB migration is included in PR #375.

## 2026-10-31 — Issue #214: consolidated Vendor offline revocation path (PR #375)
- PR [#375](https://github.com/hamidreza1394/Accounting/pull/375) now contains the Vendor-side signed revocation flow: canonical snapshot factory, independent revocation public trust store, signed snapshot history tied to approval/license, application-lock serialized global sequence, atomic maker-checker/license/snapshot/audit transaction, and authorized antiforgery-protected no-cache export.
- Signature is verified against the configured independent public trust store before any revocation state can commit. A SQL Server trigger now rejects UPDATE/DELETE on persisted signed snapshot rows.
- CI on previous head `0508c553e4cab42f967bc6bcd86e48cefac2ec9a` failed due to missing logger injection and a Gitleaks false positive in a test-only key ID. Both were corrected; latest head `2a9e227b28d9e54dfc08a4378642abaf4395b533` is awaiting fresh CI. Do not claim green until the new runs complete.
- PRs #376/#377 were closed as duplicate stacked implementations; their unique immutable-history hardening is now included in #375.
- Still NotVerified/Blocked: actual customer runtime revocation enforcement call-sites; provisioned Production HSM/KMS signer and independent public-key trust distribution; physical multi-host/offline and backup/restore operational tests.

## 2026-10-31 — independent-process checkpoint regression
- Added a helper executable and a regression test launching eight independent .NET processes that concurrently append the same sequence to one development JSONL checkpoint journal. Exactly one append must succeed; the other seven must reject the duplicate; the final journal must contain one valid record.
- Added a Windows/Linux matrix to the existing Vendor CI workflow (rather than introducing a workflow that cannot run until merged).
- This verifies cross-process locking for the Development/Test adapter only. It does not create a Production checkpoint sink or satisfy independent failure-domain, external retention/immutability, alerting or recovery requirements.
- Local .NET execution was unavailable; the matrix must pass before verification.

## 2026-10-31 — customer validator DI boundary (rebased conflict resolution)
- Reapplied on the current mainline: introduced `ICustomerLicenseEnvelopeValidator`; `RevocationAwareLicenseEnvelopeValidator` implements it; Server DI exposes only the interface and constructs the raw signature/time validator as an internal dependency.
- Added a scoped dual-host DI assertion proving the safe interface resolves while neither raw nor concrete validator is directly registered; unit coverage now targets the interface contract.
- This prevents accidental DI bypass, but is **not end-to-end license enforcement**. Production call-sites, customer envelope storage/import, authorization/audit policy, installation binding and approved OD-03/04 expiry/grace behavior remain unresolved. TPM hardware provisioning and real Windows/Linux verification remain NotVerified.
- Rebuilt this change from current `main` to resolve PR #381's divergence; CI must run on the replacement PR head. No local .NET/SQL Server execution is claimed.

## 2026-10-31 — تصمیم پذیرفته‌شده برای restart-safe license activation (Issue #384)
- D-058 ثبت شد: LicenseEnvelope برای هر Installation یک‌بار وارد می‌شود؛ restart/reboot/recycle نباید درخواست مجدد ایجاد کند؛ OS reinstall که OS identity را تغییر دهد reactivation می‌خواهد؛ Cloud تصمیم license/entitlement را server-side می‌گیرد.
- این فقط تصمیم و scope است؛ import/storage، installation identity binding و runtime enforcement هنوز NotImplemented هستند.
- InstalledLicenses/InstallationIdentity schema و Migration هنوز ایجاد نشده‌اند. قبل از DDL نهایی، OD-08 (secure key provider/provisioning/recovery) و جزئیات OS marker باید در Issue #384 بررسی شوند. OD-06 و OD-03/04/05 همچنان بازند.
- تست واقعی دو میزبان، TPM سخت‌افزاری و recovery drill طبق برنامه به انتهای پروژه موکول است؛ تست‌های کد/CI در PRهای پیاده‌سازی لازم‌اند.

## 2026-10-31 — Issue #384: تأیید سیاست دوحالته کلید هویت نصب
- مالک محصول TPM 2.0 / Microsoft Platform Crypto Provider را مسیر پیش‌فرض تأیید کرد؛ Software CNG / DPAPI فقط با تأیید صریح و ثبت AssuranceLevel پایین‌تر مجاز است. هیچ fallback خودکار مجاز نیست.
- PR #386 در حال پیاده‌سازی Windows CNG installation proof key، فرمان provisioning صریح و تست‌های CNG است؛ تا CI و ادغام، این تغییر در main پیاده‌سازی‌شده محسوب نمی‌شود.
- Persistence دیتابیس مشتری، ثبت durable رضایت/سطح اطمینان، InstalledLicenses import/replace، runtime enforcement و Cloud entitlement resolution هنوز باقی‌اند. OD-06 انتقال/بازیابی و بخش recovery از OD-08 همچنان باز است.

## 2026-10-31 — Issue #384: customer license persistence in PR #387
- PR #386 ادغام شد (commit `010571779e5bbbef9419f7748aa13d3700bd48ec`): Windows CNG installation proof-key ceremony، TPM پیش‌فرض و Software KSP با consent صریح؛ تمام CI checks روی head ادغام‌شده سبز بودند. تست TPM فیزیکی اجرا نشده است.
- PR کاری #387 شامل entity/configurationهای Customer-only برای `InstallationIdentities` و `InstalledLicenses`، RowVersion، history، unique filtered current indexes، FK با Restrict، check constraints و Migration افزایشی `20261031130000_AddCustomerLicensePersistence` است.
- PR #387 ادغام شده و Migration مشتری به‌صورت افزایشی در کد موجود است؛ اجرای Migration روی محیط واقعی همچنان تأیید نشده است. هیچ Vendor schema در این مرحله تغییر نکرده است.
- PR #388 در 2026-10-31 با commit ادغام `75b0af84d5543a2bfb935d893d8bfc37ee330eef` ادغام شد؛ تمام ۷ Job شامل secret-scan، client، build-and-test، publish-scripts، e2e، publish و publish-windows موفق بودند. تست فیزیکی TPM و دو میزبان در این ادغام اجرا نشده است.
- Startup reload/revalidation، runtime enforcement در عملیات حسابداری و Cloud server-side entitlement resolution هنوز تکمیل نشده‌اند.

## 2026-10-31 — وضعیت نیازمندی‌های entitlement پس از D-059

- D-059 و نقشه اجرایی در LICENSING_IMPLEMENTATION_PLAN.md ثبت شده‌اند. وضعیت تصمیم Accepted است؛ قابلیت‌های #390–#394 تا زمان پیاده‌سازی و CI همچنان NotImplemented محسوب می‌شوند.
- ترتیب اجرا: #390 قرارداد نسخه‌دار → #391 enforcement و #392 bootstrap/company creation → #393 add-on issuance → #394 online/offline sync.
- PR #388 ادغام شده است؛ enrollment هویت نصب و import پایدار لایسنس تحویل شده‌اند. Startup reload/revalidation، gate ورود، runtime enforcement و Cloud authoritative entitlement resolution هنوز در Issues بعدی باقی‌اند.

## 2026-10-31 — D-060: معماری سه‌حوزه‌ای و License-first activation

- مالک محصول سه مرز منطقی Vendor CRM & Commercial، Licensing & Entitlement Engine و Customer Deployment & Sync را تأیید کرد. این‌ها ماژول‌های مسئولیتی در Modular Monolith هستند؛ Microservice/DB جدا تحمیل نمی‌شود.
- مسیر Customer باید پیش از Login وضعیت لایسنس را سمت سرور بررسی کند: بدون envelope → Activation Wizard؛ envelope معتبر → Login؛ Restricted → ورود محدود برای read/export/recovery؛ وضعیت نامعتبر → fail-closed/recovery.
- فرم فعال‌سازی چندشرکتی Company referenceهای مجاز را از envelope می‌گیرد و زیرسیستم‌ها/Feature/Seat را فقط نمایش می‌دهد؛ مدیر محلی هر شرکت روی Customer Host ایجاد می‌شود و رمز هرگز به Vendor یا فایل انتقال نمی‌رود.
- Offline exchange با .request.json و .license.json امضاشده است؛ .txt فقط wrapper متنی بایت‌های دقیق بسته است. QR فقط برای challenge کوچک/شناسه اختیاری است.
- D-060 در DECISIONS.md و Issue #396 ثبت شده؛ تمام قابلیت‌های تازه Accepted / NotImplemented هستند. Issue #396 به #384/#390/#392/#394 وابسته است.

## 2026-11-08 — Issue #444: تکمیل مرحلهٔ اول Workspace (PRهای #582..#589 — Open، در انتظار بازبینی مالک)

- زنجیرهٔ ۷ PRی stacked روی `main@da8ed012`: چرخهٔ عمر چهاروضعیتی فرم‌ها (Clean/Dirty/Saving/Error)، نشانگر وضعیت تب‌ها و فهرست تب‌های مشکل‌دار، گارد قطعی تغییر شرکت/دوره با تأیید نهایی و حفظ تب‌های عمومی، ابطال پاسخ دیررس، جریان محلی ایجاد HR در تب فهرست، پولیش Sidebar/Tooltip/تب‌ها و حذف اعلان نمایشی، و تست یکپارچگی تجمیعی + مستندات.
- **هیچ PRی Merge نشده است**؛ ادغام فقط با اجازهٔ مالک. D-076 همچنان `Proposed` است و پیاده‌سازی بر اساس دستور صریح مالک (مأموریت 2026-11-08) انجام شده است.
- **تست واقعی:** vitest هر شاخه سبز (آخرین شاخه: ۹۰۰/۹۰۰)، typecheck/build/check:offline/check_static_assets سبز؛ CI دو PR اول کاملاً سبز، سه PR میانی پس از اصلاح spec E2E و timeout تست در دور جدید Pending. Backend تغییر نکرده است؛ dotnet test اجرا نشد (الزامی نبود؛ Sandbox فاقد SDK/SQL Server).
- **بررسی تصویری واقعی:** مرورگر headless روی bundle تولیدی با API شبیه‌سازی‌شده در ۳۶۰/۷۶۸/۱۰۲۴/۱۲۸۰/۱۴۴۰ + Rail + فرم ایجاد + دیالوگ گارد؛ بدون خطای صفحه؛ آرشیو در شاخهٔ `artifacts/stage-1-ui-preview`.
- جزئیات کامل: `docs/handoffs/ISSUE-444-stage-1-workspace-shell.md` (بخش «تکمیل نهایی مرحلهٔ اول») و `docs/WORK_LOG.md`.

## 2026-11-09 — Issue #444: تکمیل مرحلهٔ سوم پرونده کاربر (PRهای #596، #597، #598، #599، #600، #604 — Merge شده)

- قابلیت‌های مرحلهٔ سوم اکنون در `main` است: Workspace هفت‌تبی پرونده کاربر (lazy + cache per-user)، ابطال مدیریتی نشست با step-up D-073 §1 (رمز + دلیل از کاتالوگ سرور)، اتصال/قطع اتصال پرونده پرسنلی HR از پرونده (D-072)، وضعیت درخواست‌های عضویت بین‌شرکتی کاربر (خواندنی کاربر-محور D-065)، سوابق ورود کاربر هدف، و کاتالوگ واقعی D-075 با یادداشت صادقانه «اتصال لایسنس پیاده‌سازی نشده».
- **تست واقعی:** e2e نهایی `49 passed` روی سرور Publish + SQL Server 2022 شامل ۳ سناریوی پرونده؛ axe WCAG 2.x A/AA صفر نقض روی تب‌ها؛ vitest 927/927؛ تست‌های Backend هدفمند سبز؛ اسکرین‌شات واقعی ۹ نما در `artifacts/ui-preview/stage-3-profile/` و artifact CI.
- **محدودیت‌های صادقانه:** Entitlement/لایسنس هنوز پیاده‌سازی نشده (مرز D-074 حفظ شده؛ D-075/D-076 همچنان `Proposed`)؛ گروه‌بندی زیرسیستمی مجوزها نیازمند نگامت server-owned است (`Proposed` در handoff)؛ MFA و انقضای درخواست Pending همچنان `Proposed`.
- جزئیات: `docs/handoffs/ISSUE-444-stage-3-user-profile.md` (Gap Analysis + شواهد نهایی) و `docs/WORK_LOG.md`.

## 2026-11-08 — Issue #444 / D-077: تخصیص نقش مستقل در سال‌های مالی

- تصمیم محصولی D-077 با تأیید مالک Accepted شد: هویت کاربر یک‌باره و پایدار است؛ تخصیص نقش شرکتی در سال‌های مختلف می‌تواند متفاوت باشد؛ فراخوانی دسترسی از سال مبدأ به مقصد فقط کپی قابل بازبینی است و هیچ ارث‌بری خودکار وجود ندارد.
- نقش در محدوده شرکت باقی می‌ماند؛ محدوده سال/دوره روی تخصیص کاربر به نقش اعمال می‌شود. CompanyRole مشترک در چند سال، با تغییر Permissionهای همان نقش همه تخصیص‌های استفاده‌کننده را متأثر می‌کند؛ UI باید این اثر را نشان دهد و برای تفاوت مستقل از نقش جداگانه استفاده شود.
- **پیاده‌سازی:** `NotImplemented`. این تغییر صرفاً مستنداتی است؛ API، UI، Entity، جدول و Migration جدید ایجاد نشده‌اند.
- **وابستگی مسدودکننده DDL:** D-066 / Issue #488 باید معنای FiscalPeriod در برابر سال مالی/دوره عملیاتی را مشخص کند. تا آن زمان طراحی فیزیکی grant سالانه و Migration انجام نمی‌شود.
- جزئیات: `docs/USER_ACCESS_MANAGEMENT.md` §16، `docs/DECISIONS.md` D-077 و `docs/handoffs/ISSUE-444-fiscal-year-user-access.md`.

- **مرحلهٔ صفر Trade تکمیل شد (2026-11-13):** PR #637 (فقط مستندات؛ هیچ قابلیت عملیاتی Trade پیاده‌سازی نشده) پس از موفق‌بودن همهٔ Check Runها (۱۶ مورد: ۱۳ موفق، ۱ neutral، ۱ skipped CodeRabbit، ۱ neutral Graphify؛ بدون شکست) با squash در `main` ادغام شد؛ SHA نهایی `main`: `1825107437894e941ef51f60802117ba8e057ca4`. هیچ Issue یا تصمیم باز دیگری بسته نشد: OD-001..OD-022 `Open`، D-080 جز P-1 همچنان `Proposed`، D-083 `Proposed`+`NeedsApproval`. S2 آغاز می‌شود؛ تا Merge شاخه‌های S2 همه `NotImplemented`.

## 2026-11-14 — دریافت شواهد زنده SQL Server برای S3-0 (Farano-Local)

- خروجی read-only اپراتور برای دیتابیس `Farano-Local` دریافت شد؛ SQL Server 2022 Developer Edition، نسخه `16.0.1000.6`.
- فقط Schema `dbo` در فهرست جدول‌ها دیده شد؛ هیچ جدول `trade` و هیچ `dbo.__TradeMigrationsHistory` وجود نداشت. این یافته فقط دربارهٔ همین دیتابیس است.
- در `dbo.__EFMigrationsHistory` تعداد ۱۶ Migration Core تا `20261105094700_AddUserSessions` ثبت شده است؛ این عدد با ۲۰ فایل Migration اصلی Source متفاوت است و نباید با آن اشتباه شود.
- Companies همچنان TenantId ندارد؛ FKهای چندین جدول TenantId را به Companies.Id متصل می‌کنند. FKها و Check Constraintهای خروجی همگی فعال و Trusted هستند.
- Unique indexهای EmailAddress و Username در سطح Identity Realm باقی‌اند؛ UserSessions فاقد TenantId و SecurityAuditEvents فاقد CompanyId مستقل است.
- timestamp خروجی `2026-11-18` گزارش شده که از تاریخ ثبت این یادداشت جلوتر است؛ زمان سیستم نیازمند تأیید است.
- S3-0c-b برای Farano-Local تکمیل شد. هیچ Migration، DDL، DML یا تغییر runtime اجرا نشد. S3-0d-b، S3-0e، S3-0f و S3-0g همچنان بازند.
- جزئیات و محدودیت‌های شواهد در `docs/handoffs/ISSUE-397-s3-0-tenant-company-audit.md`، بخش ۱۲ ثبت شد.

## 2026-11-14 — S3-0d-b: دور اول ممیزی مسیرهای داده و دسترسی

- PR #652 با merge commit `d81bb29dc686d582a57904b2fc5b05ec3b7f45d1` ادغام شد؛ S3-0c-b برای Farano-Local تکمیل است.
- دور اول S3-0d-b روی Entityهای Core/Identity/HR/Trade، مسیرهای CompanyAccess/WorkContext، provisioning، membership requests، CorporateGroup، audit، فایل عکس HR و jobهای شناخته‌شده انجام شد.
- یافته محوری: مسیرهای فعلی CompanyAccessService، WorkContextService، provisioning، HR و Trade در عمل CompanyId را در فیلد TenantId حمل می‌کنند. این قرارداد legacy است و D-087 را پیاده نمی‌کند.
- UserSession در سطح User/Identity Realm است و Company context بعد از ورود انتخاب و در هر درخواست مجدداً اعتبارسنجی می‌شود؛ CompanyId/TenantId روی Session الزام هدف نیست.
- عکس HR در SQL به‌صورت BLOB است؛ فایل‌های Trade طبق طراحی خارج SQL خواهند بود، اما storage مدل/adapter هنوز پیاده نشده است.
- S3-0d-b هنوز کامل نیست: همه endpointهای export/report/raw SQL، تست‌های isolation و داده‌های مرجع global نیازمند بررسی تکمیلی‌اند. S3-0e/f/g باز هستند.
- فقط مستندات تغییر می‌کند؛ هیچ کد، Entity، API، Schema، Migration یا داده‌ای تغییر نکرده و Build/Test اجرا نشده است.
- جزئیات: `docs/handoffs/ISSUE-397-s3-0-tenant-company-audit.md` بخش ۱۳.

### تکمیل دور اول جست‌وجوی مسیرهای داده — S3-0d-b
- جست‌وجوی Source برای FromSqlRaw/ExecuteSqlRaw/ExecuteUpdateAsync انجام شد: FromSqlRaw فقط در state ضد rollback نصب/لایسنس؛ ExecuteSqlRaw فقط برای sp_getapplock در provisioning/import لایسنس؛ ExecuteUpdateAsync برای lifecycle نشست User در سطح Identity Realm.
- تست‌های موجود CompanyAccess، TradeAuthorizationAdapter، Trade endpoint gate و DatabaseModel شناسایی شدند؛ این‌ها قواعد فعلی را پوشش می‌دهند، نه اثبات جداسازی Tenant مستقل Shared/Dedicated.
- بازبینی همه گزارش‌ها/Exportها و سناریوهای SQL Server cross-tenant هدف هنوز لازم است؛ S3-0d-b باز می‌ماند.


## وضعیت تصمیم معماری Tenant/Company/Domain — D-103 (2026-11-17)

- مالک محصول D-103 را پذیرفت: Tenant مرز CustomerAccount/فضای کاری است؛ هر مشتری مستقل Tenant جدا دارد و هر Tenant می‌تواند چند Company مستقل داشته باشد.
- دامنه verified فقط به Tenant و context اختیاری Company یا CorporateGroup resolve می‌شود؛ Host مجوز نیست. دامنه گروهی فقط Companyهای دارای عضویت Approved/فعال را نمایش می‌دهد. دامنه مشترک به‌تنهایی معیار ادغام Tenant نیست و CorporateGroup نباید از CustomerAccount عبور کند.
- Cloud: binding مشتری→Tenant از provisioning معتبر Vendor و Registry محلی؛ Dedicated: Tenant از پیکربندی معتبر Installation و تطبیق DB. X-Forwarded-Host طبق D-017 مرجع Tenant نیست. Import از context سمت سرور استفاده می‌کند؛ Manifest D-092 فقط Backfill یک‌باره است.
- **وضعیت:** تصمیم Accepted؛ پیاده‌سازی Tenant entity/schema، registry، host resolution و گذار داده همچنان NotImplemented. این تغییر فقط مستنداتی است؛ هیچ Runtime، Schema، Migration، داده یا تنظیم نصب تغییر نکرده است.
- **گام بعدی:** ادامه S3-0 با شواهد SQL Server واقعی، تکمیل inventory و انتخاب منبع معتبر Company→Tenant؛ بدون Backfill یا Migration تا تصویب طرح و عبور از گیت‌ها.


## Vendor/Licensing — تصمیم‌های D-107 و D-108 (2026-11-19)

- D-107: سیاست امضای مرکزی Vendor برای نسخه اول به SoftwareProtected روی Windows CNG/Certificate Store تغییر کرد؛ TPM/HSM/KMS برای Vendor signer اجباری نیست. پیاده‌سازی Production همچنان NotImplemented تا Provider، تست Windows، کنترل ACL، Audit، rotation و readiness تکمیل شوند.
- D-108: صدور/فعال‌سازی از پرداخت مستقل است؛ دو چرخه Maker-Checker/Audit جدا هستند. هشدار و گزارش مطالبات Unpaid/Partial/Overdue باید در Vendor و با محاسبه read-time ساخته شود؛ بدون scheduler، broker، درگاه یا Ledger.
- D-057 برای anti-rollback snapshot ابطال آفلاین Customer همچنان TPM 2.0 می‌خواهد؛ اثر آن بر Customer فاقد TPM در OD-27 NeedsApproval است.
- این ثبت صرفاً مستنداتی است؛ هیچ Entity، Migration، API، UI، Signing Provider، Gate v5 یا Runtime Enforcement با این تصمیم‌ها فعال نشده است.


## Vendor — Bootstrap مشتری، توپولوژی دیتابیس و Endpoint اختصاصی (D-110..D-113، 2026-11-20)

- D-110 Accepted: هر Tenant مشتری مسیر Bootstrap امن برای ایجاد اولین TenantOwner دارد؛ نام کاربری را مشتری تعیین می‌کند، رمز پیش‌فرض/مشترک وجود ندارد و توکن باید یک‌بارمصرف، امضاشده، منقضی‌شونده و مقید به Tenant/Installation باشد. پیاده‌سازی NotImplemented.
- D-111 Accepted: مدل هدف باید توپولوژی Tenant DB، Company DB، Tenant+FiscalPeriod DB و Company+FiscalPeriod DB را پشتیبانی کند؛ routing و assignment سمت سرور است. Control Plane از Customer Operational Data جدا می‌ماند؛ cross-database FK و فرض distributed transaction ممنوع‌اند. پیاده‌سازی NotImplemented.
- D-112 Accepted: دامنه برای Dedicated اجباری نیست؛ دامنه DNS، IP عمومی با TLS/IP SAN یا IP خصوصی/DNS داخلی روی VPN قابل قبول است. Endpoint هویت Tenant/Installation را تعیین نمی‌کند. قرارداد Provisioning/Endpoint NotImplemented.
- D-113 Accepted: انتخاب اولیه DeploymentMode/DatabaseTopology/Endpoint در خرید؛ تغییر بعدی با درخواست مشتری و تأیید/اجرای مدیر فنی. Shared و Dedicated از معماری منطقی مشترک استفاده می‌کنند. Provisioning lifecycle NotImplemented.
- مرجع جزئیات: [VENDOR_DEPLOYMENT_ARCHITECTURE.md](VENDOR_DEPLOYMENT_ARCHITECTURE.md). این ADRها به معنی ساخت فوری همه توپولوژی‌ها نیستند؛ Tenant DB مسیر پیش‌فرض کم‌هزینه است و قابلیت‌های دیگر مرحله‌ای پیاده می‌شوند.
- D-109 نیز اکنون در main پیاده و پس از Merge PR #724 با ۱۵/۱۵ Check Run موفق Verified شده است؛ این وضعیت به معنی Production readiness کل Vendor نیست.


## Database Routing Foundation، Wizard فعال‌سازی و Runbook CNG در Main (2026-11-20، پس از Merge پنج PR)

- **D-114/D-115 (Accepted، پیاده‌سازی Partial):** ADRهای مالکیت FiscalPeriod و مسیریابی سمت سرور دیتابیس در main (#732). زیرساخت Routing (#734) در main است: Registry سمت سرور تنها منبع Routing؛ `DatabaseTarget` فقط شناسه مرجع و Connection String فقط از مسیر داخلی `IDatabaseConnectionSecrets` برای لایه اتصال (`InternalsVisibleTo`: Infrastructure.Persistence)؛ snapshot پیکربندی یک‌بار در Startup (بدون Reload)؛ رد fail-closed توپولوژی Pending و مقادیر Enum نامعتبر؛ ۳۵ تست Routing سبز. **اتصال `Data.DatabaseContext` به Resolver هنوز انجام نشده و فعال‌سازی چنددیتابیسی نیازمند Issue مستقل و تأیید مالک است.**
- **توپولوژی‌ها:** TenantDatabase، CompanyDatabase و CompanyFiscalPeriodDatabase مجاز؛ «Tenant + FiscalPeriod DB» (گزینه ۳ D-111) Pending Owner Decision و در کد و Startup غیرقابل‌فعال‌سازی.
- **Bootstrap (#733):** چک‌لیست #228 کامل شد — تست SQL «رد قطعی مدیر اولیه تکراری بدون ایجاد مدیر دوم» در main (با SQL Server در CI سبز).
- **Wizard فعال‌سازی (#735):** صفحه فارسی RTL در مسیر `/licensing/activation` با ۱۶ تست Vitest؛ توکن antiforgery از مسیر همیشه-مجاز Provisioning؛ ثبت مجوز همچنان `AccountKind=Infrastructure`. فعال‌سازی Runtime Gate در Production هنوز نیازمند تأیید مالک است.
- **Runbook CNG (#736):** Runbook Key Ceremony/Rotation با کد واقعی تطبیق داده شد؛ **Windows Operational Verification همچنان Not Verified** و اجرای واقعی نیازمند میزبان هدف و تأیید مالک است.
- سلامت Main پس از Merge (`e9f412d8`): Build هر دو Solution سبز؛ Template.Tests ۱۴۳۶ موفق/۱۳۵ skip/۲ شکست محیطی شناخته‌شده بدون SQL Server (در CI سبز)؛ Vitest ۱۲۸۸/۱۲۸۸؛ production build و offline سبز؛ Semgrep بدون یافته؛ صفر تغییر Migration. موارد باز مالک: توپولوژی Pending، اتصال عملیاتی Routing، قرارداد v6، Amendment #393، D-106 و فعال‌سازی Production Gate.


## Vendor — رابط کاربری چرخه فروش و پرداخت (2026-11-20، #393 در انتظار مالک)

- چرخه Backend سفارش تجاری و پرداخت (D-108) از PR #722 در main است؛ در PR جاری فقط رابط کاربری فارسی/RTL آن به Vendor Web اضافه شد: ثبت سفارش با ردیف‌ها، ثبت پرداخت دستی با مرجع رسید، درخواست تأیید/رد پرداخت با RowVersion، گزارش مطالبات باز با مانده بدهی/اضافه‌پرداخت/معوق و نمایش درست درخواست‌های `salesOrderPayment` در صفحه تأییدها.
- قواعد D-108/D-109 در UI نقض نمی‌شوند: پرداخت ثبت‌شده بدهی را کاهش نمی‌دهد و تصمیم نهایی فقط در صفحه «درخواست‌های تأیید» با مجوز `vendor.payments.verify` ثبت می‌شود؛ self-approval طبق D-109 مجاز است. PaymentAllocation چندسفارشه طبق برش مصوب S1-b عمداً خارج از محدوده است.
- تست‌ها: Vitest ۷۵/۷۵ (Vendor Web) و تست SQL Server جدید برای گاردهای تصمیم (stale RowVersion، تکراری، مجوز، Rollback Audit). صدور Amendment از خرید تأییدشده (Stage 2) و Company-scoped add-onها (وابسته به #392) همچنان Blocked و نیازمند تأیید مالک هستند.


## Vendor — اتصال سفارش تأییدشده به Amendment امضاشده (2026-11-20، #393 در انتظار مالک)

- جریان `Order → درخواست صریح Amendment → Candidate → Approval → Signing → Delivery` اکنون قابل استفاده است (وضعیت پرداخت هیچ پیش‌شرطی برای Amendment نیست؛ تأیید پرداخت فقط در چرخه مستقل پرداخت باقی می‌ماند — D-108 §1)؛ کاندید همیشه از آخرین پاکت امضاشده و verify‌شده بازسازی می‌شود و هیچ داده entitlement مشتق‌شده در دیتابیس ذخیره نمی‌شود.
- فقط kinds نصب‌محور (maxCompanies، support/updates) فعال‌اند؛ kinds شرکت‌محور به #392 وابسته و Blocked هستند و builder company-scoped در جریان جدید expose نشده است.
- کنترل‌های D-108/D-109: وضعیت پرداخت هیچ پیش‌شرطی برای ثبت یا صدور Amendment نیست و تأیید پرداخت به‌صورت خودکار چیزی صادر نمی‌کند؛ صدور مستقل از پرداخت و فقط با مجوز `vendor.licenses.issue`؛ RowVersion روی درخواست و approval؛ unique filtered index یک Amendment فعال برای هر ردیف خرید؛ شکست Audit/Singer fail-closed با Rollback کامل.

## Trade — تصمیم‌های مالک دربارهٔ Tenant/Company (2026-11-23)

- **D-090** (OD-11) از `Proposed` به **`Accepted`** رفت؛ **D-119** (Party و Product Company-owned؛ بدون اشتراک خودکار در Tenant)، **D-120** (Rename فیزیکی `TenantId→CompanyId` + ستون واقعی `TenantId`؛ `HasColumnName` ممنوع) و **D-121** (ابتدا زیرساخت Tenant در Core، سپس Migration اصلاحی Trade) `Accepted` هستند. پیاده‌سازی هر چهار `NotImplemented` است؛ هیچ کد، Schema، Migration یا Backfill تغییر نکرد.
- وضعیت واقعی Core از سورس: Entity/جدول `Tenant` وجود ندارد و `Company` ستون Tenant ندارد؛ بنابراین گام ۱ D-121 آغاز نشده است. Trade هنوز فقط `TenantId` دارد که `Company.Id` است (پنج Entity، سه جدول فیزیکی) و `DenyAllTradeModuleEntitlement` متصل است.
- باز می‌مانند: D-091 (ترتیب عملیاتی؛ فقط گام `HasColumnName` آن توسط D-120 جایگزین شد)، D-092..D-096، گیت‌های G0، G5، G6، N-5/N-5b (`TradeAccessContext`/`TradePeriodScope`)، سازوکار انتقال نگاشت Company→Tenant به Trade بدون وابستگی به Core، و جزئیات Backfill/Unique Index. جزئیات و نقشهٔ PRها: `handoffs/ISSUE-UNNUMBERED-trade-tenant-company-owner-decisions-2026-11-23.md`.

## Trade — بستن شکاف‌های S3-0 (2026-11-24، `main@35bd390`)

- **G3 = Verified** روی SQL Server واقعی (شش کلاس PR-D/Rename/Migration Host/مدل؛ کل مجموعه ۱۶۲۳ تست، ۰ ناموفق، ۱۰ Skip نامرتبط). مجوز اجرای Migration نیست.
- **S3-0d-b:** ماتریس HR/Admin/Export/File/Job در PR #788 (مستندات). موارد وابسته به Tenant واقعی `NotVerified`/`Blocked` ماندند؛ اثبات Tenant یا Shared Database ادعا نمی‌شود.
- **G6/SP-1..SP-9:** طبقه‌بندی شد؛ همه به Core Tenant و/یا تصمیم مالک (OD-1، OD-5، OD-7، O-3) وابسته‌اند.
- **S3-0 هنوز بسته نیست.** باز: D-091..D-096، D-083، G0، G4 (باقی‌مانده)، G5، G6، N-5a/N-5b. بسته تصمیم مالک در `handoffs/ISSUE-397-s3-0-gap-closure-g3-g6-owner-package-2026-11-24.md`.

## وضعیت رویداد تمدید اعتبار Proforma — 2026-11-24
- **Implemented (کد و تست، در انتظار CI/تأیید مالک):** `ProformaValidityExtendedEvent` در `Trade.Application/Proformas` — فقط نوع Domain خالص با `TenantId` و `CompanyId` مستقل؛ به هیچ مسیر زمان اجرا متصل نیست.
- **Blocked/NotImplemented:** Aggregate کامل Proforma/Revision، Persistence، API/UI؛ وابسته به A-1، A-3، N-9، P-4، P-5 و گیت‌های S3-0. تصمیم A-2 (کاهش تاریخ) گرفته نشده است.
- جزئیات: `handoffs/ISSUE-UNNUMBERED-trade-proforma-validity-extension-event.md`.

## Trade — ماتریس وضعیت واقعی (2026-11-29، `main@9809baf`)

- مرجع جاری وضعیت هر قابلیت Trade در چهار لایه: `TRADE_STATUS_MATRIX.md`.
- **Implemented و Tested:** زیرساخت ماژول، کاتالوگ مجوز، Gate، Party و Product (API و UI؛ ستون Legacy `TenantId` به‌معنای Company)، داده‌های مرجع، `TradeDocumentNumber`، واحدها، `PaymentPlanCalculator`، `ProformaChangeClassifier`، `ProformaValidityExtendedEvent`، `TradeCompanyAccessContext`.
- **NotImplemented و Persistence Blocked:** BusinessProfile (S3-1)، ImportCase (S3-2)، Proforma Aggregate (S3-3)، OrderRegistration (S3-4)، اسناد و Maker-Checker (S3-5)، کل S4. علت: D-121، چون Core Tenant وجود ندارد و G0، G4، G5 و G6 باز هستند.
- **Accepted در همان روز (D-123؛ NotImplemented):** C-1..C-10 و C-12. P-4 و N-9 بسته شدند. C-13 با یادداشت README حل شد.
- **NeedsApproval:** C-11 (آستانه‌های Maker-Checker، OD-010)، N-5b، A-1، A-2، A-3، P-5، فهرست رویدادهای سررسید، نقش تأییدکنندهٔ دوم، قالب مدرک پروندهٔ جایگزین، و الگوریتم تخصیص و MinorUnits ریال در PaymentPlan.
- **بسته با تصمیم مالک (2026-11-29):** تمدید Proforma منقضی نسبت به سقف Proformaهای جاری پرونده (D-123 بند ۱۲، گزینهٔ A). تمدید فقط بدون نقض سقف مجاز است و تأیید دوم سقف را دور نمی‌زند (fail-closed). وضعیت پیاده‌سازی: NotImplemented.

## Vendor — ویزارد راه‌اندازی مشتری و نشست (2026-12-01، شاخهٔ `feat/vendor-customer-setup-wizard`)

- **D-126 (نشست ۳۰ دقیقه عدم فعالیت با Sliding):** `Implemented` در شاخه؛ تست واحد و Integration روی SQL Server واقعی پاس شد. تا ادغام و سبز شدن CI، `Verified` نیست.
- **D-127 (ویزارد ۸ مرحله‌ای، پروندهٔ مشتری، حداقل اطلاعات اجباری):** `Implemented` در شاخه با Migration افزایشی. Migration روی هیچ محیط واقعی اعمال نشده است.
- **تقویم شمسی یکپارچه در همهٔ تاریخ‌های Vendor:** `Implemented` در شاخه.
- **NeedsApproval:** Mask و Audit دادهٔ شخصی مشتری؛ مسیر `Active` برای لایسنس شرکت‌محور (payload v2) تا Gate دوکلیدی v5 خاموش است؛ سقف مطلق نشست و «خروج از همهٔ دستگاه‌ها».
- جزئیات: `handoffs/ISSUE-UNNUMBERED-vendor-customer-setup-wizard-2026-12-01.md` و `VENDOR_CUSTOMER_SETUP.md`.


## Trade — ضریب تعدیل دستی تعرفه‌های بندری (تصمیم تأییدشده مالک، 2026-12-01)

- کاربر مجاز می‌تواند ضریب دستی تعرفه را در سه سطح تعریف کند: سطح تعرفه/نسخه، سطح خدمت و گروه تعرفه‌ای کالا، و سطح استثنایی ردیف عملیات/محاسبه.
- مقدار پیش‌فرض ۱٫۰۰ است؛ ضریب ۱٫۲۰ یعنی ۲۰٪ افزایش و ۰٫۹۰ یعنی ۱۰٪ کاهش. ضریب مثبت و Decimal است؛ صفر/منفی ممنوع و معافیت کامل باید قاعده مستقل داشته باشد.
- در هر ردیف فقط یک ضریب دستی مؤثر انتخاب می‌شود؛ سطح خاص‌تر جایگزین سطح عمومی‌تر است و ضرایب سطوح با هم ضرب نمی‌شوند. در نبود ضریب منطبق، ۱٫۰۰ اعمال می‌شود.
- ضریب نسخه‌دار، Company-scoped، محدود به بندر/خدمت/گروه/عملیات و دارای تاریخ اعتبار، علت، مستند، Maker/Checker و Audit است. تغییر ضریب محاسبات قبلی را بازنویسی نمی‌کند؛ Snapshot نرخ پایه، ضریب، سطح، مرجع و مبلغ تعدیل‌شده حفظ می‌شود.
- ضریب دستی تعرفه رسمی را بازنویسی یا به نرخ رسمی تبدیل نمی‌کند. اعمال روی تعرفه رسمی نیازمند اختیار و مرجع مستند است. Rule قانونی ۸۰٪/۲۰۰٪ مستقل می‌ماند و ابهام ۲۰۰٪ با ضریب دستی حل نمی‌شود.
- UI در اطلاعات پایه Trade، بخش «مدیریت ضرایب تعرفه» و در محاسبه، نمایش آشکار ضریب مؤثر خواهد داشت. مجوزها در کاتالوگ مشترک Trade تعریف می‌شوند.
- جزئیات و معیارهای پذیرش در §16.2 سند PORT_OPERATIONS_LOGISTICS_DESIGN.md ثبت شد. این تصمیم مجوز عبور از Gateهای P0 یا شروع Migration نیست.


## Trade — تکمیل قرارداد API طراحی عملیات بندری (2026-12-01)

- در سند `PORT_OPERATIONS_LOGISTICS_DESIGN.md` بخش 12.1 افزوده شد: قراردادهای پیشنهادی برای محاسبه تعرفه، مدیریت و انتشار تعرفه/ضریب، ثبت و تأیید صورتحساب، تطبیق و تصمیم مغایرت، تخصیص هزینه و نمای هزینه پرونده.
- برای هر عملیات ورودی، خروجی و مرز مجوز/Company/Tenant/FiscalPeriod مشخص شد. API عمومی برای اعمال ضریب دلخواه ممنوع است؛ محاسبه باید به ضریب نسخه‌دار منتشرشده ارجاع دهد.
- این قرارداد فقط طراحی است و route/DTO/handler/Schema یا Migration ایجاد نمی‌کند. گیت‌های P0 همچنان مانع پیاده‌سازی عملیاتی هستند.


## Trade — تأیید مالک D-092 و D-094 (2026-12-01)

- **D-092 / OD-13:** مرجعیت Manifest نگاشت Company→Tenant برای Backfill با تأیید صریح مالک `Accepted` شد؛ Manifest تأییدشده با SHA256 و هویت تأییدکننده تنها منبع نگاشت است. Claimهای Provisioning فقط شاهد کمکی‌اند.
- **D-094 / OD-17:** سیاست H2 یعنی opt-in صریح `--migrate --include-trade` با تأیید مالک `Accepted` شد؛ سازوکار در Migration Host از PR #665 موجود است و `--migrate` به‌تنهایی Trade را اجرا نمی‌کند.
- **وضعیت اجرا:** هیچ Schema، Migration یا Backfill اجرا نشده است. D-092 همچنان به Schema مصوب، Manifest بایگانی‌شده، Backup/Recovery و مجوز جدا نیاز دارد. D-094 نیز اجرای روی دیتابیس مشتری را بدون Backup و مجوز عملیاتی مجاز نمی‌کند.
- **گیت‌ها:** OD-13 و OD-17 از بخش تصمیمی G0 خارج شدند؛ G0 تا تأیید طرح S3-0h باز است. G4، G5 و G6 باز می‌مانند؛ G6 فقط Tenant دوم در Shared را متوقف می‌کند. D-091، D-093، D-095 و D-096 تغییر نکردند.
- **جزئیات:** `TRADE_S3_READINESS.md`، `TRADE_DECISION_RECONCILIATION.md` و handoff `handoffs/ISSUE-397-s3-0-owner-approval-d092-d094-2026-12-01.md`.

## Vendor — ممیزی فاز صفر و سخت‌سازی پس از PR #875 (2026-12-02)

- **مبنا:** `main@d75c0283449363a00161957118a047b4af817ee4`. ماتریس کامل وضعیت قابلیت‌ها با هفت ستون در `docs/VENDOR_CAPABILITY_STATUS_MATRIX.md` ثبت شد؛ خلاصهٔ یافته‌ها و شواهد در `docs/handoffs/UNNUMBERED-vendor-final-completion-2026-12-02.md`.
- **رفع نقص‌های واقعی (D-130):** یازده یافتهٔ امنیتی/یکپارچگی داده که پس از ادغام PR #875 در `main` باقی مانده بود رفع شد: تراکنشی‌شدن نشست و رویداد ممیزی در ورود TOTP/Passkey، متوقف‌شدن ورود در صورت شکست ریست شمارندهٔ قفل، اتمیک‌بودن ثبت Passkey و ممیزی، پاک‌شدن همیشگی کوکی هنگام خروج، بازخوانی انقضای چالش بازیابی پس از قفل، صدور نشست سمت سرور برای Bootstrap مدیر اول (قابلیت ابطال)، «ایجاد فقط» برای `RowVersion` تهی در تنظیمات SMTP، محدودکردن انتقال گذرواژهٔ Fallback SMTP به همان میزبان/حساب، بازخوانی پرچم 2FA زیر قفل MFA، و نام دیتابیس یکتا برای دو سوئیت تست SQL Server.
- **تعویق ثبت‌شده:** مصرف کد TOTP در شکست صدور نشست و ناهمگام‌سازی `IVendorEmailSender.IsConfigured`؛ دلیل و ریسک در D-130 آمده است.
- **`#768`:** اسکریپت تکرارپذیر `Vendor/deploy/windows/Deploy-VendorHost.ps1` و بخش ۲.۰ Runbook افزوده شد؛ اجرای واقعی روی Windows Server انجام نشده و `Operational Pending` است.
- **قفل‌های بازنشده:** `CustomerConsumerReady = false` (#228/#392) و الزام HSM واقعی برای ابطال آفلاین (D-055) دست‌نخورده باقی ماندند.
- **اجرا نشده:** Build/Test .NET، SQL Server، Windows و Playwright در این محیط؛ هیچ نتیجهٔ سبز یا درصد تکمیلی ادعا نمی‌شود.


## Vendor/Customer — قرارداد پیام‌های عملیاتی و اجرای Seat سمت Customer (2026-12-03)

- **مبنا:** `main@3c3a006e9d7d25c5dc53c624b48e2096375f2cee`؛ شاخهٔ `arena/3f1e369b-accounting` (PR #877). به‌دلیل محدودیت پلتفرم، اسلایس‌های مأموریت به‌صورت Commitهای مستقل روی یک شاخه و یک PR تحویل می‌شوند.
- **قرارداد پیام‌های عملیاتی (D-131):** فرمان قفل/بازگشایی، رسید فرمان و گزارش مصرف/محیط با canonical JSON، اعتبارسنجی امضا روی بایت‌های دقیق، انقضا، Nonce، Sequence و وضعیت‌های مستقل تحویل به `Licensing.Contracts` افزوده شد. **صدور/مصرف/ACK/گزارش در Vendor و Customer: `Not Implemented`.** به‌روزرسانی ۲۰۲۶-۱۲-۰۴ (PR #882، D-134): مصرف در Customer فقط تا ثبت فرمان با وضعیت `Validated` (پیش‌فرض خاموش) پیاده شده؛ اعمال Lock/Unlock پیاده نشده است.
- **اجرای Seat سمت Customer (D-132):** سقف `MaxUsers` با سیاست block-new، اتمیک روی SQL Server و fail-closed در دو مسیر ایجاد/افزودن کاربر شرکتی و تأیید درخواست عضویت اعمال می‌شود. **opt-in و پیش‌فرض خاموش** (`Licensing:SeatEnforcement:Enabled`).
- **سقف نشست هم‌زمان (D-133):** مدل فنی ثبت شد؛ **پیاده‌سازی `Not Implemented`** و رفتار Offline/Cloud چندنمونه‌ای نیازمند تصمیم مالک است.
- **قفل‌های بازنشده:** `CustomerConsumerReady = false`، گیت Runtime، الزام HSM ابطال آفلاین و هیچ Migration یا کلید عملیاتی تغییر نکرده‌اند.
- **اجرا نشده در محیط:** Build/Test .NET و SQL Server (SDK در دسترس نبود)؛ نتیجهٔ معتبر فقط از CI همان PR.


## Vendor — پذیرش ACKهای رد ناشی از Seat (2026-12-03، PR در انتظار CI)

- allow-list Vendor برای ACKهای `Rejected` چهار کد ثابت تصمیم Seat را می‌پذیرد: `seat_license_not_active`، `seat_company_not_provisioned`، `seat_entitlement_missing` و `seat_capacity_exceeded`.
- کدهای موقت `seat_lock_unavailable` و خطای پیکربندی `provisioning_seat_enforcement_unavailable` عمدی خارج از allow-list هستند؛ نباید به‌عنوان نتیجهٔ نهایی ذخیره شوند.
- تست واحد مثبت برای چهار کد و منفی برای دو کد غیرنهایی اضافه شد. تا CI روی HEAD نهایی، وضعیت `Implemented / Not Verified` است. این تغییر Gate را روشن نمی‌کند و به معنی تکمیل Customer consumer نیست.


## ممیزی نهایی Vendor — 2026-12-09 (Issue #929؛ main@d5f7812)

- ممیزی جدید: [ماتریس تکمیل نهایی](../VENDOR_FINAL_COMPLETION_MATRIX.md) و [گزارش جاری](VENDOR_FINAL_COMPLETION_REPORT.md). این بخش تاریخچهٔ Snapshotهای قدیمی را حذف نمی‌کند؛ متن «PR باز» یا «هنوز پیاده نشده» در آن‌ها باید با SHA/تاریخ خودش خوانده شود.
- #889، #923، #925 و #927 همگی MERGED هستند؛ در شروع این نشست هیچ PR بازی وجود نداشت. Subject/Company V3، Snapshot/Revision، redaction مجوزمحور Snapshot و Lock/Unlock/ACK از قبل در main هستند و بازسازی نمی‌شوند.
- **صدور واقعی V3 همچنان Blocked**: `VendorV3IssuanceGate` خطای `customer_enforcement_not_ready` می‌دهد؛ Runtime contract فقط v1/v2 را supported می‌داند. گیت v5 Provisioning نیز بسته است. هیچ gate در این ممیزی تغییر نکرده است.
- قرارداد Usage موجود است، ولی collector/intake/persistence/UI مصرف واقعی در مسیرهای بررسی‌شده یافت نشد؛ metrics Control Plane مصرف Customer نیست. MaxConcurrentSessions enforcement نیز پیاده نشده و با MaxUsers یکسان نیست.
- sink مستقل Production #107، عملیات کلید/ACL/trust/rotation #236 و دو میزبان واقعی/backup-restore #768 **Not Verified/Blocked** باقی‌اند. کاهش entitlement و تغییر Deployment با invariant فعلی مجاز نیستند؛ قرارداد مصوب لازم است.
- baseline این نشست: Vendor.Web typecheck، ۴۰۲ تست در ۳۶ فایل، Vite build به مسیر موقت و runtime npm audit موفق؛ static-assets guard و ۴۸ تست Python انتشار موفق. React act/jsdom warningها ثبت شدند؛ خاموش نشدند. .NET/SQL/CNG و Browser E2E تازه محلی اجرا نشدند.
- CI مشاهده‌شدهٔ مبنا: ۱۲/۱۲ Check Run موفق روی d5f7812؛ آخرین Vendor CI کد مرتبط روی 570407e با ۱۷/۱۷ check مجموع موفق است؛ Vendor CI روی SHA مستنداتی مبنا به‌دلیل path filter اجرا نشده. شواهد قبلی با اجرای تازه این PR یکی نیستند.
- **وضعیت مأموریت:** فقط ممیزی مرحله صفر؛ مراحل ۱–۹ شروع نشده‌اند. نشست فقط شاخه ثابت `arena/07f9a300-accounting` را مجاز می‌داند؛ تحویل مراحل در شاخه‌های مستقل نیازمند نشست مجاز بعدی است. هیچ Merge، deployment، Migration عملیاتی یا ادعای آمادگی انتشار انجام نشد.
