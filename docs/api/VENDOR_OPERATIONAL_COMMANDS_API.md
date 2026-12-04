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

## ۴. اصل صداقت وضعیت (بدون Fake Applied)

در فاز ۱ هیچ مسیر یا عملیاتی اجازهٔ تغییر دستی وضعیت به `Applied`، `Acknowledged`، `Imported`، `Validated` یا `Rejected` را ندارد. اثبات اعمال فرمان در سامانهٔ مشتری منحصراً در فاز ۲ پس از دریافت و راستی‌آزمایی ACK امضاشدهٔ مشتری (D-131) انجام خواهد شد.
