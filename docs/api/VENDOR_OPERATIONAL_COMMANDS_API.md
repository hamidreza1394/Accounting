# قرارداد API فرمان‌های عملیاتی فروشنده — فاز ۱ (Vendor Operational Commands)

- **وضعیت:** `Implemented` (شاخهٔ `arena/a1a05c8d-accounting`، فاز ۱ — در انتظار CI)
- **مرجع قرارداد پیام:** `Licensing.Contracts/VendorOperationalCommand.cs` (D-131 / D-134)
- **مرجع مصرف‌کنندهٔ سمت مشتری:** `docs/api/VENDOR_COMMAND_APPLY_API.md` (PR #882)
- **مسیر پایه:** `/api/vendor/operational-commands`
- **سیاست هدر:** همهٔ پاسخ‌ها با `Cache-Control: no-store` برگردانده می‌شوند.
- **سیاست CSRF:** همهٔ مسیرهای `POST` به هدر `X-CSRF-TOKEN` (دریافتی از `GET /api/auth/antiforgery`) نیاز دارند.

## ۱. مجوزها و مرز دسترسی

- `vendor.operational-commands.read` (`VendorPermissionCatalog.OperationalCommandsRead`): مشاهدهٔ خلاصه، فهرست، جزئیات/تاریخچه و دانلود فایل امضاشده (خروجی آفلاین).
- `vendor.operational-commands.issue` (`VendorPermissionCatalog.OperationalCommandsIssue`): دریافت فهرست هدف‌های مجاز (`/targets`)، صدور فرمان جدید، ثبت تحویل (`deliver`) و جایگزینی/ابطال (`supersede`).
- همهٔ مسیرها پشت سیاست احراز هویت MFA فعال مدیر فروشنده (`VendorAdminAccessRequirement`) و ارزیابی مالکیت منبع از دیتابیس (`VendorResourceAccessEvaluator`) قرار دارند.

## ۲. مرز امضا و Trust Store مستقل

- امضای فرمان‌های عملیاتی از رابط اختصاصی `IOperationalCommandSigningProvider` استفاده می‌کند (پیش‌فرض: `UnavailableOperationalCommandSigningProvider` به‌صورت Fail-Closed → HTTP `503`).
- کلیدهای عمومی معتبر برای راستی‌آزمایی پیش از ذخیره و پیش از خروجی آفلاین فقط از بخش مستقل `OperationalCommandSigningTrust:Keys` خوانده می‌شوند (`OperationalCommandSigningTrustStore`)؛ این لنگرگاه از Trust Storeهای License، Provisioning، OfflineRevocation و Customer ACK کاملاً جداست.
- پشتیبانی اختیاری `OperationalCommandKey` در `Signing:Pkcs11` و `Signing:CertificateStore` (Windows CNG) بدون شکستن تنظیمات موجود افزوده شده است.

## ۳. Endpointها

| متد و مسیر | مجوز | توضیح |
|---|---|---|
| `GET /api/vendor/operational-commands/summary` | `read` | شاخص‌های تجمیعی وضعیت (`totalCount`, `issuedCount`, `deliveredCount`, `expiredCount`, `supersededCount`, `lockCount`, `unlockCount`) و وضعیت صادقانهٔ آمادگی امضاکننده (`signerConfigured`, `trustedKeyCount`, `readyToIssue`). |
| `GET /api/vendor/operational-commands` | `read` | فهرست صفحه‌بندی‌شده سمت سرور با `page`, `pageSize`, `search`, `status` (`Issued`\|`Delivered`\|`Expired`\|`Superseded`), `action` (`lock`\|`unlock`), `customerId`, `installationId`, `fromUtc`, `toUtc`. |
| `GET /api/vendor/operational-commands/{id:guid}` | `read` + Resource Auth | جزئیات کامل فرمان، وضعیت مؤثر، هشدارهای انقضا/جایگزینی، قابلیت عملیات و تاریخچهٔ ترتیبی تغییر وضعیت (`history`). |
| `GET /api/vendor/operational-commands/targets` | `issue` | دریافت مشتریان مجاز، نصب‌های معتبر مشتری انتخاب‌شده، لایسنس‌های صادرشده و شرکت‌های متصل (`CompanyReference`) همان نصب، به‌علاوهٔ هشدار فرمان‌های باز فعال. |
| `POST /api/vendor/operational-commands` | `issue` + CSRF + Resource Auth | اعتبارسنجی هدف و مالکیت، قفل ردیف ترتیب (`sp_getapplock` + `SERIALIZABLE`)، تخصیص `Sequence` یکنواخت افزایشی در سطح نصب، جلوگیری از تداخل/تکرار فرمان باز (مگر `supersedeOpenCommands=true`)، تولید پاکت امضاشدهٔ D-131، راستی‌آزمایی با Trust Store عمومی، ذخیره + ثبت Audit (`vendor.operational-command.issued`). |
| `POST /api/vendor/operational-commands/{id:guid}/export` | `read` + CSRF + Resource Auth | راستی‌آزمایی مجدد `PayloadSha256` و امضا، رد فرمان منقضی/جایگزین‌شده، ثبت `ExportCount`/`LastExportedAtUtc` + Audit (`vendor.operational-command.exported`) و بازگرداندن فایل JSON امضاشده (`Content-Disposition: attachment`). |
| `POST /api/vendor/operational-commands/{id:guid}/deliver` | `issue` + CSRF + Resource Auth | گذار `Issued` ← `Delivered` با `RowVersion` و ثبت Audit (`vendor.operational-command.delivered`). **هرگز به‌معنای `Applied` سمت مشتری نیست.** |
| `POST /api/vendor/operational-commands/{id:guid}/supersede` | `issue` + CSRF + Resource Auth | گذار فرمان باز (`Issued`/`Delivered`) به `Superseded` با `RowVersion` و ثبت Audit (`vendor.operational-command.superseded`). |

## ۴. اصل صداقت وضعیت و تکمیل مراحل ۱ تا ۷ (اجرای واقعی + ACK v2 + پنل جامع)

در مراحل ۱ تا ۷ (شاخهٔ `arena/338e01db-accounting`، مبنا `main@903bec9`):
- **قواعد همپوشانی دامنه (مرحله ۱):** فرمان در سطح کل نصب (`CompanyReference = null`) با کل نصب و با هر شرکت همپوشانی دارد؛ دو شرکت متفاوت (`Company A` و `Company B`) همپوشانی ندارند و هم‌زمان قابل صدورند.
- **اجرای واقعی سمت مشتری (مرحله ۲):** با فعال‌سازی `Provisioning:VendorCommands:ExecuteCommands = true`، مصرف‌کننده روی جدول موجود `VendorOperationalCommandInbox` (Migration افزایشی `20261204160000_AddVendorOperationalCommandExecutionAndAck`) قفل/رفع قفل واقعی را اجرا و در `LicenseRuntimeGateMiddleware` اعمال می‌کند (D-026 بدون حذف داده، D-098 مسدودسازی ورود عادی Cloud با حفظ مسیرهای بازیابی و `/licensing/operational-commands`، D-099 عدم قفل بر اثر تغییر سخت‌افزار).
- **رسید امضاشده ACK v2 (مرحله ۳):** `VendorCommandAcknowledgementV2` (سازگار با v1) با شناسهٔ یکتا `AcknowledgementId`، زمان واقعی اجرا و امضای ECDSA P-256 خودراستی‌آزمایی‌شده تولید و در ردیف Inbox ذخیره می‌شود؛ مسیرهای مشتری `GET /api/v1/licensing/vendor-commands/status` و `GET /api/v1/licensing/vendor-commands/{commandId:guid}/acknowledgement` نیز افزوده شده‌اند.
- **پردازش ACK سمت فروشنده (مرحله ۴):**
  - `POST /api/vendor/operational-commands/{id:guid}/acknowledgement` (M2M، احراز هویت امضایی با `ProvisioningAcknowledgementTrustStore` مقید به زوج `(CustomerReference, InstallationCode)`، نرخ‌محدود `provisioning-acknowledgement`).
  - `POST /api/vendor/operational-commands/{id:guid}/acknowledgement/import` (ورود رسید آفلاین توسط اپراتور با مجوز `issue` + CSRF).
  - `GET /api/vendor/operational-commands/{id:guid}/audit` (نمایشگر زنجیرهٔ ممیزی امنیتی برای هر فرمان).
  - وضعیت‌های `Applied`, `Failed`, `Rejected`, `Expired` فقط پس از راستی‌آزمایی کامل امضا، `CommandHash`، `Sequence`، `Nonce` و ضدتکرار ثبت می‌شوند (Migration افزایشی `20261204150000_VendorOperationalCommandAcknowledgement`).
- **رابط کاربری فروشنده و مشتری (مرحله ۵):** داشبورد KPI و گزارش‌های وضعیت نصب/شرکت/دلایل خطا، فیلتر/مرتب‌سازی پیشرفته، بارگذاری رسید آفلاین و نمایشگر Audit در `VendorOperationalCommands.tsx` و صفحهٔ `/licensing/operational-commands` (`OperationalCommandsPage.tsx`) در `ClientApp`.
- **آزمون دو میزبان واقعی SQL Server (مرحله ۶):** ۲۲ سناریوی کامل در `tests/Vendor.Host.Tests/VendorCustomerOperationalCommandsDualHostE2ETests.cs`.
