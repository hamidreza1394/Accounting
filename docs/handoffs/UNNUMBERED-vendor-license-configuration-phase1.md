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
- **Backend — قیمت/سقف پلن (`VendorLicensingOptions` جدید):** سکشن `Licensing` با پلن‌های seed `standard` (پیش‌فرض: ۱ شرکت/سقف ۱۰۰/پیش‌فرض ۱۰ کاربر) و `professional` (۳/۵۰۰/۲۵)؛ عددگذاری options-driven و قابل override با `FARANO_VENDOR_Licensing__*`. **لیست `Plans` عمداً خالی شروع می‌شود و seedها فقط از طریق `EffectivePlans` سرو می‌شوند** تا binder پیکربندی، seedها را حذف/جایگزین واقعی کند (بستن به لیست غیرخالی، append می‌کند و seed بر تنظیم می‌بُرد).
- **Backend — کاتالوگ محصول (`VendorProductCatalog` جدید):** `FARANOU-BASE` و `FARANOU-PRO`؛ `IsKnown` روی POST و PUT؛ `GET /api/vendor/license-defaults` کاتالوگ + `resolvedProductCode` (از تاریخچهٔ قرارداد/مشتری یا default کاتالوگ) + پیش‌فرض/سقف پلن را برمی‌گرداند.
- **Backend — POST `/api/vendor/licenses/`:** اعتبارسنجی شکل شماره (≤۶۴)، رد الگوی رزرو (`PREFIX-digits` با بیش از ۶ رقم)، یکتایی شماره، کاتالوگ محصول، سقف پلن برای `maxCompanies` **و سقف کاربران پلن برای `maxUsers` هر شرکت** (`limit_above_plan_ceiling`)، دروازهٔ Trade (`trade_requires_company_scope`)، سپس ذخیره؛ شمارهٔ خالی → تولید `LIC-xxxx` با تلاش محدود روی نقض Unique؛ **Idempotency Key** (۱..۶۴ کاراکتر از حروف ASCII، رقم‌ها و `. _ : -` — نویسهٔ فاصله/خالی یعنی «بدون کلید» و هرگز ذخیره نمی‌شود): replay همان کلید با **هر ورودی نرمال‌شدهٔ یکسان** → ۲۰۰ با همان ردیف (مقایسه با **اثر انگشت تغییرناپذیرِ** SHA-256 کل payload نرمال‌شدهٔ Create که روی ردیف ذخیره می‌شود — نه با وضعیت فعلی ردیف)، هر واگرایی (حتی فقط زیرسیستم‌ها/تاریخ‌ها/پلن/والدها) → ۴۰۹ `idempotency_key_mismatch`؛ `PlanCode`، `IdempotencyKey` و `CreateFingerprint` روی ردیف.
- **Backend — PUT `/api/vendor/licenses/{id}`:** عدد شماره اجباری و validated (مقدار صریح غیررزرو پذیرفته و یکتا بررسی می‌شود اما **هرگز بازنویسی نمی‌شود** — شماره بعد از ساخت immutable است)، کاتالوگ محصول، سقف پلنِ **ذخیره‌شده** برای `maxCompanies` **و سقف کاربران همان پلن برای maxUsers هر شرکت**، تغییر `maxCompanies` یا maxUsers شرکتِ باقی‌مانده فقط با `limitChangeReason` (۱..۲۰۰، بدون نویسهٔ کنترل) وگرنه `limit_change_reason_required` (افزودن/حذف شرکت در Draft ساختاری و بدون دلیل؛ مقایسه reference-keyed است و جابه‌جایی ترتیب هرگز به‌عنوان تغییر سقف شمرده نمی‌شود)؛ هر گذار یک رویداد `vendor.license.limits-updated` با کارت `field/plan/from/to/reason` می‌نویسد (کارت شرکت با کلید پایدار `CompanyReference`؛ تغییر ترکیبی = دو رویداد)؛ بدون تغییر سقف `metadata-updated` بدون metadata.
- **Backend — Audit Metadata (`VendorAuditMetadata` جدید + `IVendorAuditWriter`/`VendorAuditWriter`/`VendorAuditChainVerifier`):** allowlist صریح کلیدهای `field, from, plan, reason, to` (سقف ۵۰۰ کاراکتر، مقادیر bounded)؛ نویسنده فقط فرم canonical را می‌نویسد؛ Verifier روی هر metadata خارج از allowlist fail-closed می‌شود (`invalid-event-fields-or-unapproved-metadata`). **allowlist فقط «ساختار» را محدود می‌کند؛ متن آزاد `reason` اسکن PII نمی‌شود** — مسئولیت پرهیز از Secret/PII در reason با اپراتور/کالر است. هر گذار سقف یک کارت مستقل دارد (`maxCompanies` یا `companyMaxUsers` با کلید پایدار `CompanyReference:old/new`)؛ تغییر ترکیبی هر دو گذار را ثبت می‌کند؛ اگر ساخت context اجباری Audit ممکن نشود، درخواست قبل از هر ذخیره‌سازی با `invalid_license` روی `limitChangeReason` رد می‌شود (fail-closed) و reason حاوی نویسهٔ کنترل نیز از همین مسیر رد می‌شود.
- **Backend — انتوریتی/زیرسیستم (`LicenseSubsystemCodes`، `CustomerProvisioningPackageValidator`، `VendorProvisioningRequestRules`):** کد افزایشی `payroll` به allowlist سطح نصب **لایسنس** اضافه شد (کد `finance` برای Accounting حفظ شد — بدون مهاجرت داده/انولوپ امضاشده)؛ Trade فقط در `companies[].modules`. **مسیر Provisioning باریک‌تر از لایسنس است (`IsProvisioningReady`): تا زمان موجود شدن فعال‌سازی سمت مشتری، بستهٔ Provisioning حاوی payroll رد می‌شود** — قبل از ساخت هر شرکتی در Validator قرارداد و با کد دقیق `payroll_provisioning_not_available` در مسیر درخواست Vendor؛ هیچ بسته‌ای payroll را «اعمال‌شده» اعلام نمی‌کند.
- **Persistence:** `VendorLicense.PlanCode` (nvarchar 32) + `IdempotencyKey` (nvarchar 64) + `IdempotencyFingerprint` (nvarchar 64، SHA-256 ورودی‌های نرمال‌شدهٔ Create با جزء شرکت‌های قطعی (بدون GUID سرور)) + Unique index فیلترشدهٔ `IX_VendorLicenses_IdempotencyKey`؛ Migration `20261206000000_VendorLicenseConfiguration` (Additive؛ بدون حذف ستون/جدول) + Designer + Snapshot.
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
- همهٔ دروازه‌ها سمت Backend تکرار شدند (کاتالوگ، سقف پلن شامل maxUsers هر شرکت، دلیل تغییر، Trade)؛ UI فقط UX است و مجوز/Rule سرور دست‌نخورده (`LicensesManage`/`LicensesRead`).
- Audit metadata: allowlist `field/plan/from/to/reason` با سقف طول فقط **ساختار** را محدود می‌کند؛ متن آزاد `reason` اسکن PII نمی‌شود و نباید حاوی Secret/PII باشد (مسئولیت اپراتور/کالر)؛ Verifier نسبت به هر ساختار خارج از allowlist fail-closed است (تست موجود `password` همچنان رد می‌شود).
- Migration کاملاً افزایشی (۳ ستون nullable + ۱ Unique index)؛ بدون حذف/تغییر ستون؛ با SQL Server سازگار است.
- `idempotencyKey` و `IdempotencyFingerprint` در هیچ پاسخ/لاگی بازتاب داده نمی‌شوند؛ metadata Audit ساختار را بسته نگه می‌دارد و ورود PII را با قاعدهٔ اپراتور منع می‌کند، نه با اسکن خودکار.

## ریسک‌ها و کارهای باقی‌مانده
- تأیید تجاری اعداد پلن توسط مالک (بالا).
- فعال‌سازی زیرسیستم payroll روی بستهٔ مشتری (`Server/**`) خارج از دامنهٔ این Phase است و دست نخورده است؛ تا آن زمان مسیر Provisioning بستهٔ حاوی payroll را رد می‌کند (`payroll_provisioning_not_available`) و هیچ Provisioning ناقصی «موفق» ثبت نمی‌شود.
- اجرای واقعی `dotnet test` فقط در CI؛ در صورت شکست، رفع و ارجاع در همین PR.

## راند بازبینی مستقل (Blockerهای تأییدشده و وضعیت آنها)
یازده مورد صحت از بازبینی مستقل + یافته‌های CodeRabbit روی `d40e9ba`/`0990108` بررسی شد؛ همهٔ موارد هنوز معتبر اصلاح شدند:
1. **اولویت پیکربندی پلن‌ها** — `Plans` خالی شروع می‌شود؛ seed فقط از `EffectivePlans`؛ پیکربندی واقعاً جایگزین seed است.
2. **سقف کاربران شرکت** — `MaxUsersCeiling` روی Create (پلن انتخابی) و PUT (پلن ذخیره‌شده) برای هر شرکت اعمال می‌شود (`limit_above_plan_ceiling` با `field=maxUsers`).
3. **Audit تغییر ترکیبی** — تغییر هم‌زمان `maxCompanies` و maxUsers شرکت، هر دو گذار را به‌صورت دو کارت/دو رویداد ثبت می‌کند.
4. **Fail-closed Audit** — reason با نویسهٔ کنترل در مرز API رد می‌شود؛ اگر context اجباری normalize نشود، درخواست قبل از ذخیره‌سازی با `limit_audit_unavailable` رد می‌شود؛ writer canonical با encoder سازگار با فارسی می‌نویسد (reason فارسی ۲۰۰ نویسه‌ای دیگر از metadata حذف نمی‌شود).
5. **نرمال‌سازی کلید Idempotency** — کلید خالی/فاصله = بدون کلید (NULL)؛ برخورد رشتهٔ خالی در Unique index ناممکن است.
6. **اثر انگشت Create** — replay با SHA-256 تمام ورودی‌های نرمال‌شده مقایسه می‌شود (ستون جدید `CreateFingerprint`)؛ ویرایش بعدی لایسنس replay قانونی را نمی‌شکند؛ تغییر فقط‌زیرسیستم‌ها → ۴۰۹.
7. **معناشناسی مقایسهٔ شرکت‌ها** — `CompanyMaxUsersChanged`/کارت‌ها reference-keyed؛ جابه‌جایی ترتیب هرگز تغییر سقف یا از/به نادرست ثبت نمی‌کند (رفع قبلی `d107b39` حفظ و با metadata کلیدپایه تکمیل شد).
8. **Draft ویزارد** — انتخاب صریح خالی (null) حفظ می‌شود؛ تغییر قرارداد/نصب در مرحلهٔ ۲، مقدار کهنهٔ Draft را برای همان فیلد جایگزین می‌کند (`capturedContractId/capturedInstallationId`)؛ کلیدهای شرکت‌های بازیابی‌شده در namespace جدا هستند و با شرکت جدید تصادم نمی‌کنند؛ defaults (محصول/سقف) روی انتخاب اپراتور در Draft بازنویسی نمی‌شوند.
9. **ویرایش Legacy شرکت‌محور** — مقایسهٔ UI دقیقاً آینهٔ سرور شد (فقط شرکت‌های مشترک reference-keyed)؛ افزودن اولین سقف کاربر به لایسنس Legacy دیگر در UI مسدود نمی‌شود.
10. **صحت Provisioning payroll** — Validator بستهٔ قرارداد و سه نقطهٔ اعتبارسنجی Vendor، payroll را قبل از ساخت شرکت رد می‌کنند؛ تغییر کاتالوگ لایسنس بدون تغییر باقی است.
11. **نگارش مستندات** — ادعای «PII-filter» حذف شد؛ charset کلید idempotency صریح شد؛ محدودیت‌های واقعی ثبت شد.

## شناسه‌های Git
- Branch: `arena/26356e0b-accounting`
- Commitها: `d40e9ba` (feat اصلی) ← `0990108` (رفع نام جدول Migration) ← `6641e2a` (تشخیص پاسخ 400 در تست) ← `d107b39` (semantics سقف maxUsers شرکت) ← `ae10ac8` (ادغام main#897 و رفع تعارض WORK_LOG)
- Pull Request: [#898 — feat(vendor): complete product and license configuration](https://github.com/hamidreza1394/Accounting/pull/898)
