# تحویل وظیفه — UNNUMBERED-vendor-license-configuration-phase1

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Arena Agent Mode (شاخهٔ `arena/26356e0b-accounting`)
- **تاریخ:** 2026-12-06
- **وضعیت:** انجام‌شده — PR #898 با شواهد CI سبز (پایین)

## هدف و معیارهای پذیرش
- [x] شمارهٔ لایسنس خودکار/یکتا/مقاوم در برابر Collision فقط توسط Backend (تولید `LIC-xxxx`، اعتبارسنجی مقدار صریح، یکتایی در برابر ردیف‌های دیگر، تلاش محدود روی نقض Unique)
- [x] کد محصول از Product Catalog سمت سرور؛ رد کد ساختگی با `invalid_product`
- [x] حداکثر شرکت و حداکثر کاربران اولیه از پلن/نوع مجوز؛ سقف پلن روی Create و Update؛ تغییر فقط با Permission + دلیل الزامی + ثبت from/to در Audit؛ رد صفر/منفی توسط Backend
- [x] دقیقاً ۶ زیرسیستم (Accounting/Inventory/Sales/Treasury/Payroll/Trade) با حفظ کد سیمی `finance`؛ بدون انتخاب پیش‌فرض؛ حفظ انتخاب‌ها بین مراحل ویزارد؛ Trade فقط Company-scoped مطابق D-094
- [x] فیلدهای کامل اطلاعات لایسنس در فرم مرحلهٔ ۳
- [x] UI فارسی RTL responsive مطابق Design System (بدون وابستگی جدید)
- [x] تست‌های Backend (یکپارچهٔ HTTP+SQL Server) و تست‌های Frontend (۳۲۷)

## خلاصه تغییرات
- **Backend — قیمت/سقف پلن (`VendorLicensingOptions` جدید):** سکشن `Licensing` با پلن‌های `standard` (پیش‌فرض: ۱ شرکت/سقف ۱۰۰/پیش‌فرض ۱۰ کاربر) و `professional` (۳/۵۰۰/۲۵)؛ عددگذاری options-driven (هاردکد در Endpoint نیست) و قابل override با `FARANO_VENDOR_Licensing__*`.
- **Backend — کاتالوگ محصول (`VendorProductCatalog` جدید):** `FARANOU-BASE` و `FARANOU-PRO`؛ `IsKnown` روی POST و PUT؛ `GET /api/vendor/license-defaults` کاتالوگ + `resolvedProductCode` (از تاریخچهٔ قرارداد/مشتری یا default کاتالوگ) + پیش‌فرض/سقف پلن را برمی‌گرداند.
- **Backend — POST `/api/vendor/licenses/`:** اعتبارسنجی شکل شماره (≤۶۴)، رد الگوی رزرو (`PREFIX-digits` با بیش از ۶ رقم)، یکتایی شماره، کاتالوگ محصول، سقف پلن (`limit_above_plan_ceiling`)، دروازهٔ Trade (`trade_requires_company_scope`)، سپس ذخیره؛ شمارهٔ خالی → تولید `LIC-xxxx` با تلاش محدود روی نقض Unique؛ **Idempotency Key** (۱..۶۴ کاراکتر: فقط حروف/ارقام ASCII و نشانه‌های `.`, `_`, `:`, `-`؛ کلید خالی/فاصله = بدون کلید): replay همان کلید → ۲۰۰ با همان ردیف، کلید متفاوت payload → ۴۰۹ `idempotency_key_mismatch`؛ `PlanCode` ذخیره‌شده و `IdempotencyKey` + `IdempotencyFingerprint` (SHA-256 ورودیهای نرمال‌شدهٔ create) روی ردیف.
- **Backend — PUT `/api/vendor/licenses/{id}`:** عدد شماره اجباری و validated (مقدار صریح غیررزرو پذیرفته و یکتا بررسی می‌شود اما **هرگز بازنویسی نمی‌شود** — شماره بعد از ساخت immutable است)، کاتالوگ محصول، سقف پلنِ **ذخیره‌شده**، تغییر `maxCompanies` یا maxUsers شرکتِ باقی‌مانده فقط با `limitChangeReason` (۱..۲۰۰) وگرنه `limit_change_reason_required` (افزودن/حذف شرکت در Draft ساختاری و بدون دلیل، همچون قبل)؛ ثبت `vendor.license.limits-updated` با metadata شامل `field/plan/from/to/reason` (یا `metadata-updated` بدون تغییر سقف).
- **Backend — Audit Metadata (`VendorAuditMetadata` جدید + `IVendorAuditWriter`/`VendorAuditWriter`/`VendorAuditChainVerifier`):** allowlist صریح کلیدهای `field, from, plan, reason, to` (سقف ۵۰۰ کاراکتر، مقادیر bounded)؛ نویسنده فقط فرم canonical را می‌نویسد؛ Verifier روی هر metadata خارج از allowlist fail-closed می‌شود (`invalid-event-fields-or-unapproved-metadata`) — allowlist فقط **ساختار/کلیدها** را می‌بندد و فیلتر محتوایی PII نیست؛ مقدار `reason` متن آزادِ اپراتور است و اپراتورها نباید Secret/PII در آن بنویسند؛ سیستم هیچ Secret/PIIِ خودکاری وارد metadata نمی‌کند.
- **Backend — انتوریتی/زیرسیستم (`LicenseSubsystemCodes`، `CustomerProvisioningPackageValidator`، `VendorProvisioningRequestRules`):** کد افزایشی `payroll` به allowlist سطح نصب اضافه شد (کد `finance` برای Accounting حفظ شد — بدون مهاجرت داده/انولوپ امضاشده)؛ Trade فقط در `companies[].modules`.
- **Persistence:** `VendorLicense.PlanCode` (nvarchar 32) + `IdempotencyKey` (nvarchar 64) + `IdempotencyFingerprint` (nvarchar 64؛ رکورد immutable تصمیم replay) + Unique index فیلترشدهٔ `IX_VendorLicenses_IdempotencyKey`؛ Migration `20261206000000_VendorLicenseConfiguration` (Additive؛ بدون حذف ستون/جدول) + Designer + Snapshot.
- **UI (`Vendor/Vendor.Web/src`):** `subsystemCatalog.ts` (۶ زیرسیستم، برچسب «حسابداری (Accounting)» روی کد `finance`، `payroll` اضافه شد)؛ `CompanyEntitlementsEditor.tsx` (لیبل‌های جدید + `defaultMaxUsers`)؛ `LicenseForm.tsx` (شماره فقط‌خواندنی خودکار، ManagedSelect محصول در create / نمایش read-only در edit، hint سقف پلن، فیلد «دلیل تغییر سقف»، hint Trade، ارسال `idempotencyKey` و بازسازی کلید روی mismatch، غیرفعال‌سازی دکمه هنگام نامعتبر)؛ `CustomerSetupWizard.tsx` (draft state مرحلهٔ ۳ با `LicenseFormDraft`، حفظ انتخاب‌ها بین مراحل، پاک‌سازی پس از ذخیره).

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Authorization/VendorLicensingOptions.cs` — پلن‌ها/سقف‌ها/پیش‌فرض‌ها (options-driven)
- `Vendor/Vendor.Host/Authorization/VendorProductCatalog.cs` — کاتالوگ محصول سمت سرور
- `Vendor/Vendor.Host/Authorization/VendorBusinessEndpoints.cs` — POST/PUT لایسنس، `license-defaults`، idempotency، audit metadata
- `Vendor/Vendor.Persistence/Auditing/VendorAuditMetadata.cs` — allowlist و canonical‌سازی metadata زنجیرهٔ Audit
- `Vendor/Vendor.Persistence/Auditing/VendorAuditChainVerifier.cs` — رد metadata خارج از allowlist (fail-closed)
- `Vendor/Vendor.Persistence/Domain/VendorBusinessEntities.cs` — `PlanCode`/`IdempotencyKey`
- `Vendor/Vendor.Persistence/Migrations/20261206000000_VendorLicenseConfiguration.cs` (+ Designer) — سه ستون و یک Unique index افزایشی
- `Licensing.Contracts/LicenseSubsystemCodes.cs` — `payroll` در allowlist سطح نصب
- `Vendor/Vendor.Web/src/LicenseForm.tsx` و `CustomerSetupWizard.tsx` — فرم/ویزارد مرحلهٔ ۳
- `Vendor/Vendor.Web/src/lib/subsystemCatalog.ts` و `CompanyEntitlementsEditor.tsx` — کاتالوگ/UI زیرسیستم‌ها
- `tests/Vendor.Host.Tests/VendorLicenseConfigurationHttpIntegrationTests.cs` — تست یکپارچهٔ جدید (کاتالوگ/سقف/دلیل/idempotency/دراینوازهٔ Trade/audit)
- `tests/Vendor.Host.Tests/VendorCustomerMutationHttpIntegrationTests.cs` — سازگاری با planCode/ردیف audit

## تصمیم‌های فنی
- **اعداد پلن (`standard` 1/100/10 و `professional` 3/500/25) مستنداتی‌اند و منتظر تأیید تجاری مالک‌اند**؛ از طریق Configuration قابل تغییرند و هیچ عددی در کد Endpoint هاردکد نشده است.
- شمارهٔ لایسنس: ساختِ صریحِ غیررزرو در POST پذیرفته/اعمال می‌شود (یکتایی قبلاً سنجیده)؛ شمارهٔ الگوی رزرو (>۶ رقم) رد می‌شود؛ PUT هرگز شماره را بازنویسی نمی‌کند (پاسخ به تلاش کلاینت همان مقدار ذخیره‌شده است).
- Idempotency فقط در Create؛ مقایسهٔ replay روی **fingerprint ثبت‌شدهٔ هنگام create** (`IdempotencyFingerprint` = SHA-256 ورودیهای نرمال‌شده) — نه روی ردیفِ در حال تغییر — تا ویرایشِ بعدیِ لایسنس replay اصلی را مسموم نکند؛ کلید به‌صورت Unique index فیلترشده ذخیره می‌شود.
- metadata زنجیرهٔ Audit به‌جای «null یا رد»، allowlist کوچک و بسته گرفت؛ هش رویداد همچنان شامل MetadataJson است و تغییر metadata زنجیره را می‌شکند.
- نامگذاری index مطابق قرارداد مخزن `IX_<Table>_<Column>` (بدون `HasName`)؛ نام `UK_` پیشنهادی اصلاح شد.
- بدون ADR جدید؛ رفتارها ذیل D-059/D-060/D-094/D-127 و OD-15 ثبت شدند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `npm run typecheck` (Vendor.Web) | موفق | ۰ خطا |
| `npm test` (vitest، Vendor.Web) روی درخت ادغام‌شده با main | موفق | **۳۲۸/۳۲۸ تست در ۲۸ فایل** |
| `node --test tests/vendor-ui/subsystem-catalog-contract.test.mjs` | موفق | **۲/۲** (drift-guard کاتالوگ) |
| `python3 scripts/check_static_assets.py` | موفق | `PASS: no remote CDN asset references...` |
| Vendor CI — `build-test-package` (شامل `Test Vendor solution` با SQL Server واقعی) | موفق | روی `ae10ac8`: pass در ۷m58s؛ شامل `VendorLicenseConfigurationHttpIntegrationTests` جدید و تستهای اصلاح‌شده |
| .NET CI — `build-and-test` | موفق | روی `ae10ac8`: pass در ۹m9s؛ به‌همراه `client` (۲m13s)، `e2e` (۸m37s)، `publish`/`publish-windows`/`publish-scripts` |
| Vendor CI — ماتریس ویندوز/Checkpoint | موفق | `Windows signer and setup HTTP matrix tests`، `Windows publish artifact and publish guard`، `ubuntu/windows checkpoint file-lock regression` همه pass |
| CodeQL (۴ تحلیل)، Semgrep، secret-scan، CodeRabbit | موفق | همه pass روی `ae10ac8` (۲۰/۲۰ چک موفق) |
| `dotnet build`/`dotnet test` محلی | اجرا نشده | SDK در این محیط محلی نصب نشد (محدودیت شبکه)؛ شاهد معتبر فقط CI همین PR است؛ تعداد دقیق تست‌های dotnet از لاگ قابل خواندن نیست (دانلود Log در این شبکه مسدود است) |

**دو خطای CI که در همین PR رفع شد:** (۱) نام جدول اشتباه در Migration دست‌نویس (`Licenses` به‌جای `VendorLicenses`) که `Cannot find the object "Licenses"` می‌داد؛ (۲) مقایسهٔ `SequenceEqualMaxUsers` حذفِ شرکت در Draft را تغییر سقف محسوب می‌کرد و `limit_change_reason_required` نادرست می‌داد — با `CompanyMaxUsersChanged` (تغییر maxUsers فقط برای شرکتهای باقی‌مانده) اصلاح و با دو assertion تازه در تست پوشش داده شد.

## امنیت، داده و سازگاری
- همهٔ دروازه‌ها سمت Backend تکرار شدند (کاتالوگ، سقف پلن، دلیل تغییر، Trade)؛ UI فقط UX است و مجوز/Rule سرور دست‌نخورده (`LicensesManage`/`LicensesRead`).
- Audit بدون Secret/PII: فقط allowlist `field/plan/from/to/reason` با سقف طول؛ Verifier نسبت به metadata آزاد fail-closed شد (تست موجود `password` همچنان رد می‌شود).
- Migration کاملاً افزایشی (۲ ستون nullable + ۱ Unique index)؛ بدون حذف/تغییر ستون؛ با SQL Server سازگار است.
- `idempotencyKey` در هیچ پاسخ/لاگی بازتاب داده نمی‌شود؛ سیستم هیچ دادهٔ هویتی/Secret در metadata نمی‌نویسد (فقط کلیدهای allowlist با مقادیر bounded)؛ `reason` متن آزاد اپراتور است و نوشتن شمارهٔ ملی/PII/Secret در آن ممنوع است — نه فیلتر خودکار محتوا.

## ریسک‌ها و کارهای باقی‌مانده
- تأیید تجاری اعداد پلن توسط مالک (بالا).
- فعال‌سازی زیرسیستم payroll روی بستهٔ مشتری (`Server/**`) خارج از دامنهٔ این Phase است و دست نخورده است.
- اجرای واقعی `dotnet test` فقط در CI؛ در صورت شکست، رفع و ارجاع در همین PR.

## شناسه‌های Git
- Branch: `arena/26356e0b-accounting`
- Commitها: `d40e9ba` (feat اصلی) ← `0990108` (رفع نام جدول Migration) ← `6641e2a` (تشخیص پاسخ 400 در تست) ← `d107b39` (semantics سقف maxUsers شرکت) ← `ae10ac8` (ادغام main#897 و رفع تعارض WORK_LOG)
- Pull Request: [#898 — feat(vendor): complete product and license configuration](https://github.com/hamidreza1394/Accounting/pull/898)
