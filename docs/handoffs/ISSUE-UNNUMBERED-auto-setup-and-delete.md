# تحویل وظیفه — ISSUE-UNNUMBERED-auto-setup-and-delete

- **Issue:** `UNNUMBERED` (D-171)
- **Agent/مسئول:** Arena Agent
- **تاریخ:** 2026-12-26 (بازطراحی؛ نسخهٔ 2026-12-25 با معنای «حذف فیزیکی» منسوخ است)
- **وضعیت:** پیاده‌سازی کامل در شاخهٔ `arena/f97d82d7-accounting`؛ اعتبارسنجی .NET فقط از راه CI (SDK محلی در sandbox در دسترس نیست)
- **مرجع محصول:** دستورالعمل نهایی تلفیقی PR #1053 (تنها مرجع معتبر؛ نسخه‌های قبلی باطل‌اند)

## هدف و معیارهای پذیرش
- [x] سه حالت متمایز و هرگز هم‌ارز نیستند: `CustomerCreated` → `LockIssued` (≠ نصب؛ مانع حذف نیست) → `LockInstallationConfirmed` (نصب و فعال‌سازی واقعی با مدرک معتبر + تأیید صریح اپراتور؛ پایدار ثبت می‌شود). تأیید هرگز از ایجاد مشتری، صدور/ایجاد/تحویل پاکت، درخواست نصب در انتظار، درخواست ثبت‌نام، PendingReview، پاسخ اولیه یا تأیید تأییدنشده استنتاج نمی‌شود.
- [x] حذف مجاز در همهٔ حالت‌های پیش از تأیید (حتی قفل صادرشده، درخواست در انتظار، شروع نصب، مدرک منتظر تأیید)؛ ممنوع پس از تأیید حتی با ابطال قفل یا انقضای اشتراک. تصمیم فقط از وضعیت پایدار.
- [x] گام A از قراردادهای موجود هویت/امضا/ثبت‌نام نصب استفاده می‌کند (پروتکل موازی ساخته نشد). گام B اعتبارسنجی مدرک امضاشده (زنجیرهٔ اعتماد، اتصال CustomerId/InstallationId، correlation، جلوگیری از replay) همان است که سرویس ثبت‌نام هنگام پذیرش انجام داده؛ گام C عملیات صریح اپراتور؛ گام D ستون «وضعیت نصب قفل» و کنش «تأیید نصب قفل» فقط با مدرک معتبر.
- [x] «حذف» = آرشیو: کوچک‌ترین راه‌حل نگه‌داشتنی؛ بدون جدول/Migration اضافه برای آرشیو (فقط سه ستون فقط-افزودنی برای وضعیت تأیید).
- [x] پس از آرشیو: از فهرست فعال پنهان، بدون لایسنس/حکم‌کاری/نصب تازه، حفظ همهٔ رکوردها (لایسنس‌ها، پاکت‌های امضاشده، اصلاحیه‌ها، ابطال‌های امضاشده + توان ابطال آینده، provisioning req/res/ack، فرمان‌های عملیاتی و رسیدها، هویت‌های ثبت‌نام نصب، رد هویت‌های پایانی، ledger replay، PendingReview و رابطهٔ req/res اصلی، تاریخچهٔ حسابرسی). FK غیرفعال نشده است.
- [x] رقابت: تأیید-vs-آرشیو سری‌شده با قفل مشتری + خوانش مجدد درون تراکنش؛ آرشیو پس از تأیید ثبت‌شده رد می‌شود؛ تأیید پس از آرشیو رد می‌شود؛ صدور با ارجاع کهنه به مشتری آرشیو‌شده رد می‌شود.
- [x] یافته‌های A–I بررسی/رفع شدند (C از قبل در سر PR با `54b004c87`؛ I با ترتیب گاردها؛ A+E با طراحی آرشیو؛ B/D/E/G/H با حفظ رکوردها و خوانش سورس تأیید شدند — جزئیات پایین).
- [x] فعال‌سازی نخست: خودکار و آسان می‌ماند اما مرز اعتماد فقط loopback نیست؛ اعتبار بوت‌استرپ محلی یک‌بارمصرف طبق الگوی توکن setup موجود؛ بدون TPM/SoftHSM2/PKCS#11 دستی.
- [x] نام کاربری Quick Install: سرور Latin-only ۳–۲۰ کاراکتر، رد پیش از هر رکورد؛ مسیر فعال‌سازی مشتری هم همان قانون را دارد.

## خلاصه تغییرات (بر پایهٔ سر PR #1053 با ۱۰ کامیت، ادغام در `e78849857`)
- **مدل داده:** `VendorCustomers` += `LockInstallationConfirmedAtUtc (datetimeoffset, null)`، `LockInstallationConfirmedInstallationId (varchar(128), null)`، `LockInstallationConfirmedRegistrationId (uniqueidentifier, null)` — Migration فقط-افزودنی `20261226080000_VendorLockInstallationConfirmation`. حالت آرشیو = `Status = "Archived"` (ستون موجود، بدون constraint تازه). هیچ FK/جدول جدیدی نیست.
- **عملیات تأیید:** `POST /api/vendor/customers/{id}/confirm-lock-installation` — مجوز `vendor.installations.manage` (policy `VendorPermission:v1:` موجود)، antiforgery، rowversion مشتری، idempotent؛ پس از قفل مشتری و خوانش تازه: تأییدشده → پاسخ همان واقعیت؛ آرشیو → `customer_archived`؛ بدون مدرک معتبر → `installation_evidence_missing` (هیچ‌چیز نوشته نمی‌شود). ثبت پایدار + حسابرسی `vendor.customer.installation-confirmed` (متادیتای مجاز `field/from/to`؛ ارجاع مدرک روی ردیف مشتری است).
- **مدرک معتبر:** ردیف `VendorInstallationRegistration` با `Decision="Accepted"` و `Status ∈ {Current, Superseded}` که `CustomerReference == CustomerNumber` یا `InstallationId ∈ کدهای نصب مشتری`؛ تازه‌ترین با `RegisteredAtUtc` سپس `BaselineVersion`. درخواست خام، پاسخ اولیه، PendingReview و Rejected مدرک نیستند؛ عملیات تأیید خودش مدرک نمی‌سازد.
- **آرشیو:** `POST /api/vendor/customers/{id}/delete` → `VendorCustomerArchive.StageAsync` (قفل لایسنس‌ها → مشتری → نصب‌ها با همان ترتیب بقیهٔ سیستم؛ خوانش تازهٔ وضعیت تأیید) → `Status=Archived` + حسابرسی `vendor.customer.archived` (متادیتای `customerNumber`). خطاها: `customer_has_confirmed_installation`، `customer_already_archived`، `customer_has_records`، `stale_row_version`. حذف فیزیکی و حذف وابستگان حذف شد (`VendorCustomerDeletion.cs` حذف گردید).
- **فیلترها و دروازه‌ها:** فهرست مشتریان `Status != Archived`؛ جزئیات با id همچنان قابل خواندن (تاریخچه). صدور لایسنس (`VendorLicenseIssuanceService`)، ایجاد نصب، و provisioning تازه (`VendorProvisioningEndpoints`) برای مشتری آرشیو‌شده `customer_archived` می‌دهند؛ پخش مجوز/ابطال/اشتراک دست‌نخورده. تغییر وضعیت مشتری آرشیو‌شده با قانون موجود Active↔Suspended رد می‌شود.
- **پروتوس‌های حفظ‌شده (خوانش سورس):** replay ثبت‌نام نصب پاسخ امضاشدهٔ ذخیره‌شده را بایت‌به‌بایت بازمی‌پخش و ledger `VendorInstallationRegistrationConsumedRequests` را درون همان commit می‌نویسد (D و E برقرار می‌مانند)؛ ack تأمین‌ها (`/{requestId}/acknowledgement`) و اعتماد امضای آن دست‌نخورده (F)؛ اصلاحیه‌ها و رکوردهای تحویل و PendingReview با آرشیو پاک نمی‌شوند چون آرشیو فقط ستون‌های مشتری را می‌نویسد (B، G، H).
- **فعال‌سازی نخست:** `FirstActivationBootstrapToken` (فایل `activation-bootstrap-token.txt` در `Licensing:FirstActivation:BootstrapTokenDirectory` یا `CommonApplicationData\Faranou\Customer`؛ ۲۴ بایت تصادفی؛ ACL فقط SYSTEM/Administrators/سرویس؛ مقایسهٔ constant-time؛ Consume پس از ایجاد اولین مدیر). ترتیب گاردها در همهٔ مسیرهای ناشناس: فعال‌بودن → no-store → محلی‌بودن → توکن → لیمتر مشترک (رفع I). کد جدید ۴۰۳ `activation_bootstrap_required`. توکن فقط تا بسته‌شدن پنجرهٔ بوت‌استرپ لازم است؛ پس از آن state با `{localClient:true, bootstrapWindowClosed:true}` بدون فاز و inspect/activate طبق قاعدهٔ فاز پاسخ می‌دهند (همان واقعیت از قبل در گیت عمومی `/api/v1/licensing/status` منتشر است) تا صفحهٔ پشتیبان اپراتور و تکرارهای idempotent پس از مصرف توکن همچنان کار کنند.
- **UI Vendor.Web:** ستون «وضعیت نصب قفل» (تأیید شده/تأیید نشده) در فهرست و پروفایل؛ کنش «تأیید نصب قفل» فقط با `vendor.installations.manage` + `LockInstallationEvidencePresent=true` + عدم تأیید؛ «حذف مشتری» با معنای آرشیو، غیرفعال با دلیل وقتی تأیید شده. پیام‌ها فارسی در `deleteCustomer.ts` و `confirmInstallation.ts`.
- **UI ClientApp:** گیت «اعتبارسنجی دسترسی محلی» برای توکن بوت‌استرپ روی صفحهٔ فعال‌سازی؛ همهٔ POSTهای جریان فعال‌سازی هدر `X-Activation-Bootstrap` را می‌فرستند؛ خطای `activation_bootstrap_required` انتخاب را ریست می‌کند.
- **نام کاربری:** `VendorProvisioningRequestRules` رد Latin-only پیش از رکورد؛ `CustomerActivationService` از قبل با `Constants.RegularExpression.Username` + طول همان قانون را دارد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `npx tsc --noEmit` در Vendor.Web | موفق | پس از اصلاح `disabledReason` (exactOptionalPropertyTypes) |
| `npx vitest run` در Vendor.Web | موفق | **۷۵۸/۷۵۸** شامل `deleteCustomer.test.ts` بازنویسی‌شده (۱۶ تست آرشیو/تأیید) |
| `npx tsc --noEmit` در ClientApp | موفق | پس از اصلاح هدر اختیاری `apiGetRaw` |
| `npx vitest run` در ClientApp | ۱۶۷۲/۱۶۷۵ موفق | سه شکست CSV-export از قبل در محلی بود (با stash تأیید شد؛ `new Response(Blob)` با Node/undici؛ مرتبط با D-171 نیست) |
| تست‌های .NET (`VendorCustomerDeleteHttpIntegrationTests` بازنویسی، race، FirstActivation) | اجرا نشد محلی | بدون dotnet SDK (TLS sandbox)؛ فقط CI. بازنویسی‌ها: آرشیو بدون حذف وابستگان، رد تأیید بدون مدرک، تأیید idempotent با مدرک، رد آرشیو پس از ابطال/انقضا، بقأ رکوردها، ابطال مشتری آرشیو‌شده، رد صدور/نصب/provisioning آرشیو‌شده، race interleaving |
| Snapshot/Designer | با `VendorModelSnapshotTests` در CI | فقط-افزودنی؛ سازگار با مدل |
| گردش‌های CI ۴–۶ (`build-test-package`) | رفع شد | (۱) مشاهدهٔ SQL رقیب در آزمون رقابت → پنجرهٔ سنجش محدود؛ (۲) آزمون‌های V3 بدون اعتبار بوت‌استرپ D-171 → ارائهٔ اعتبار فایل‌محور (`X-Activation-Bootstrap`) با دایرکتوری ایزولهٔ هر Host و دایرکتوری مشترک میان Hostهای ProcessKill؛ سقف ۲۰ annotation چک‌ران در گردش‌های ۴/۵ شکست‌های V3 را زیر شکست‌های race پنهان کرده بود |

## امنیت، داده و سازگاری
- تنها تغییر مسیر حذف همین endpoint است؛ هیچ داده‌ای دیگر پاک نمی‌شود و هیچ FK غیرفعال نمی‌شود؛ ابطال آیندهٔ مشتری آرشیو‌شده با signer و trust موجود آزمون‌پذیر است.
- مرز فعال‌سازی نخست: loopback + هدر Host محلی + بدون forwarding headers **به‌علاوهٔ** توکن فایل محلی؛ فورواردر same-host بدون خواندن فایل محلی رد می‌شود؛ توکن پس از موفقیت مصرف و فایل حذف می‌شود.
- بدون maker-checker در تأیید (طبق مستند محصول)؛ ادعاها با مدرک پایدار و حسابرسی قابل ردیابی‌اند.

## ریسک‌ها و کارهای باقی‌مانده
- اجرای .NET (بیلد، Snapshot test، integrationهای SQL Server) فقط در CI اعتبارسنجی می‌شود؛ اگر CI شکست بخورد اصلاح در همین شاخه.
- سه شکست محلی CSV-export در ClientApp پیش‌تر از این شاخه بود؛ در CI بررسی می‌شود.
- رفتار E2E مرورگر (گیت توکن، ستون‌ها) دستی/در e2e pipeline؛ در این session اجرا نشد.
- «برگشت از آرشیو» عمداً مسیر UI ندارد (تغییر وضعیت فقط Active↔Suspended)؛ در صورت نیاز محصولی، تصمیم جدید لازم است.

## شناسه‌های Git
- Branch: `arena/f97d82d7-accounting` (ادغام سر `claude/vendor-auto-setup-and-delete` @ `24d4d6239` در `e78849857`)
- PR: https://github.com/hamidreza1394/Accounting/pull/1053
