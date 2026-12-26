# تحویل وظیفه — ISSUE-UNNUMBERED-auto-setup-and-delete

- **Issue:** `UNNUMBERED` (D-173)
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
- **فعال‌سازی نخست:** `FirstActivationBootstrapToken` (فایل `activation-bootstrap-token.txt` در `Licensing:FirstActivation:BootstrapTokenDirectory` و در نبود آن در `Licensing:DataDirectory` با پیش‌فرض `CommonApplicationData\Faranou\Customer`؛ ۲۴ بایت تصادفی؛ مجوز محدود پیش از نوشتن راز؛ بازبینی ACL فایل موجود؛ Fail-Closed؛ مقایسهٔ constant-time). ترتیب گاردها در همهٔ مسیرهای ناشناس: فعال‌بودن → no-store → محلی‌بودن → توکن → لیمتر مشترک (رفع I). کد جدید ۴۰۳ `activation_bootstrap_required`. توکن فقط تا بسته‌شدن پنجرهٔ بوت‌استرپ لازم است؛ پس از آن state با `{localClient:true, bootstrapWindowClosed:true}` بدون فاز و inspect/activate طبق قاعدهٔ فاز پاسخ می‌دهند (همان واقعیت از قبل در گیت عمومی `/api/v1/licensing/status` منتشر است) تا صفحهٔ پشتیبان اپراتور و تکرارهای idempotent پس از مصرف توکن همچنان کار کنند.
- **UI Vendor.Web:** ستون «وضعیت نصب قفل» (تأیید شده/تأیید نشده) در فهرست و پروفایل؛ کنش «تأیید نصب قفل» فقط با `vendor.installations.manage` + `LockInstallationEvidencePresent=true` + عدم تأیید؛ «حذف مشتری» با معنای آرشیو، غیرفعال با دلیل وقتی تأیید شده. پیام‌ها فارسی در `deleteCustomer.ts` و `confirmInstallation.ts`.
- **UI ClientApp:** گیت «اعتبارسنجی دسترسی محلی» برای توکن بوت‌استرپ روی صفحهٔ فعال‌سازی؛ همهٔ POSTهای جریان فعال‌سازی هدر `X-Activation-Bootstrap` را می‌فرستند؛ خطای `activation_bootstrap_required` انتخاب را ریست می‌کند.
- **نام کاربری:** `VendorProvisioningRequestRules` رد Latin-only پیش از رکورد؛ `CustomerActivationService` از قبل با `Constants.RegularExpression.Username` + طول همان قانون را دارد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `npx tsc --noEmit` در Vendor.Web | موفق | پس از اصلاح `disabledReason` (exactOptionalPropertyTypes) |
| `npx vitest run` در Vendor.Web | موفق | **۷۵۸/۷۵۸** شامل `deleteCustomer.test.ts` بازنویسی‌شده (۱۶ تست آرشیو/تأیید) |
| `npx tsc --noEmit` در ClientApp | موفق | پس از اصلاح هدر اختیاری `apiGetRaw` |
| `npx vitest run` در ClientApp | ۱۶۷۲/۱۶۷۵ موفق | سه شکست CSV-export از قبل در محلی بود (با stash تأیید شد؛ `new Response(Blob)` با Node/undici؛ مرتبط با D-173 نیست) |
| تست‌های .NET (`VendorCustomerDeleteHttpIntegrationTests` بازنویسی، race، FirstActivation) | اجرا نشد محلی | بدون dotnet SDK (TLS sandbox)؛ فقط CI. بازنویسی‌ها: آرشیو بدون حذف وابستگان، رد تأیید بدون مدرک، تأیید idempotent با مدرک، رد آرشیو پس از ابطال/انقضا، بقأ رکوردها، ابطال مشتری آرشیو‌شده، رد صدور/نصب/provisioning آرشیو‌شده، race interleaving |
| Snapshot/Designer | با `VendorModelSnapshotTests` در CI | فقط-افزودنی؛ سازگار با مدل |
| گردش‌های CI ۴–۶ (`build-test-package`) | رفع شد | (۱) مشاهدهٔ SQL رقیب در آزمون رقابت → پنجرهٔ سنجش محدود؛ (۲) آزمون‌های V3 بدون اعتبار بوت‌استرپ D-173 → ارائهٔ اعتبار فایل‌محور (`X-Activation-Bootstrap`) با دایرکتوری ایزولهٔ هر Host و دایرکتوری مشترک میان Hostهای ProcessKill؛ سقف ۲۰ annotation چک‌ران در گردش‌های ۴/۵ شکست‌های V3 را زیر شکست‌های race پنهان کرده بود |

## امنیت، داده و سازگاری
- تنها تغییر مسیر حذف همین endpoint است؛ هیچ داده‌ای دیگر پاک نمی‌شود و هیچ FK غیرفعال نمی‌شود؛ ابطال آیندهٔ مشتری آرشیو‌شده با signer و trust موجود آزمون‌پذیر است.
- مرز فعال‌سازی نخست: loopback + هدر Host محلی + بدون forwarding headers **به‌علاوهٔ** توکن فایل محلی؛ فورواردر same-host بدون خواندن فایل محلی رد می‌شود؛ توکن پس از موفقیت مصرف می‌شود و latch مصرف ماندگار است (Restart/شکست حذف آن را زنده نمی‌کند).
- بدون maker-checker در تأیید (طبق مستند محصول)؛ ادعاها با مدرک پایدار و حسابرسی قابل ردیابی‌اند.

## ریسک‌ها و کارهای باقی‌مانده
- اجرای .NET (بیلد، Snapshot test، integrationهای SQL Server) فقط در CI اعتبارسنجی می‌شود؛ اگر CI شکست بخورد اصلاح در همین شاخه.
- سه شکست محلی CSV-export در ClientApp پیش‌تر از این شاخه بود؛ در CI بررسی می‌شود.
- رفتار E2E مرورگر (گیت توکن، ستون‌ها) دستی/در e2e pipeline؛ در این session اجرا نشد.
- «برگشت از آرشیو» عمداً مسیر UI ندارد (تغییر وضعیت فقط Active↔Suspended)؛ در صورت نیاز محصولی، تصمیم جدید لازم است.

## دور بازبینی PR #1058 (2026-12-26) — رفع ایرادهای امنیتی و رفتاری

- **توکن بوت‌استرپ — مصرف پایدار:** `Consume()` پیش از حذف فایل، نشانهٔ مصرف `activation-bootstrap-token.txt.consumed` را می‌نویسد و اگر حذف رد شود محتوای فایل را در جا با همان نشانه بازنویسی می‌کند. `TryEnsure()` دیگر پس از مصرف (نه در همان پردازه و نه پس از Restart) توکن نمی‌سازد یا بازنمی‌خواند؛ تنها `ResetForReopenedBootstrapWindow()` (وضعیت نصب تازه) latch را پاک می‌کند.
- **توکن بوت‌استرپ — ACL/مسیر/Fail-Closed:** فایل تازه با مجوز محدود **پیش از** نوشتن راز ساخته می‌شود (Unix: `UnixCreateMode=0600`؛ Windows: DACL محافظت‌شده و بازبینی‌شده). فایل موجود تنها وقتی معتبر است که مجوزش از قبل محدود باشد؛ فایل قابل‌خواندن برای دیگران ترمیم نمی‌شود بلکه **جایگزین** می‌شود (افشای گذشته جبران‌شدنی نیست) و هر شکست Fail-Closed است. `FilePath` دیگر استثنا پرتاب نمی‌کند (مسیر نامعتبر = null + `PathError`)، پیش‌فرض از `Licensing:DataDirectory` می‌آید و لاگ راه‌اندازی مسیر/خطای امن را چاپ می‌کند.
- **ترتیب گارد و فاز:** در POSTها فاز نخست ارزیابی می‌شود؛ پنجرهٔ بسته پیش از limiter/body/antiforgery با `409 activation_closed` پاسخ می‌گیرد و پنجرهٔ باز فقط با توکن معتبر ادامه می‌یابد. رقابت RecoveryRequired→BootstrapPending بسته شد و تکرار فعال‌سازی پس از بسته‌شدن پنجره صریحاً `activation_closed` است (idempotent فقط تا وقتی مدیر در انتظار است).
- **امضای پس از آرشیو:** سرویس صدور با `allowArchivedTarget: true` binding را می‌خواند تا درخواست تأییدشده‌ای که پیش از امضا آرشیو شده در `AwaitingSigner` نماند (دروازهٔ `IsTargetDeliverable` همچنان مشتری معلق را رد می‌کند).
- **تأیید نصب:** بررسی RowVersion به داخل قفل و بعد از پاسخ «قبلاً تأیید شده» منتقل شد، پس تکرار دقیق (حتی با RowVersion اصلی) رکورد ثبیت‌شده را برمی‌گرداند؛ متادیتای Audit تأیید حالا `installationId` و `registrationId` را هم دارد و `VendorAuditMetadata` این دو کلید را می‌پذیرد (ترتیب ثابت حفظ شده).
- **Provisioning/Replay:** پاسخ RequestId از پیش commit‌شده پیش از اعتبارسنجی نسخهٔ فعلی و مستقل از فعال‌بودن مشتری از ردیف ذخیره‌شده برمی‌گردد (`allowArchivedTarget` فقط برای همین خواندن)؛ درخواست تازه برای مشتری آرشیوشده زیر قفل مشتری و خواندن تازه `customer_archived` می‌گیرد؛ امضای تأییدشده و تحویل بستهٔ امضاشده پس از آرشیو کامل‌شدنی می‌مانند (`IsTargetDeliverable`) تا کار پذیرفته‌شده معلق نماند.
- **نام کاربری:** Vendor.Web به قاعدهٔ سرور (۳–۲۰، `^[a-zA-Z0-9._@+-]$`) هم‌تراز شد (فرم، hint، maxLength، پیام خطا) و باندل `Vendor.Host/wwwroot` از سورس بازسازی شد. بررسی محلی در Vendor.Web برای درخواستی که بدنهٔ ذخیره‌شده دارد انجام نمی‌شود (فقط درخواست تازه)، تا بازپخش درخواست قدیمیِ commit‌شده با نام ۲۱–۶۴ نویسه قفل نشود؛ آزمون `QuickInstall.test.tsx` این را می‌سنجد.
- **UI:** گیت توکن، ورود اپراتور/واردات احرازشده را پنهان نمی‌کند؛ متن گیت مسیر پیش‌فرض و کلید `Licensing:FirstActivation:BootstrapTokenDirectory` را نام می‌برد؛ خطای `activation_bootstrap_required`/`activation_closed` در جریان فعال‌سازی با پاک‌شدن انتخاب، پاک نمی‌شود؛ طول نام کاربری مدیر اولیه در فرم فعال‌سازی ۲۰ شد.
- **آزمون‌های اضافه‌شده:** `FirstActivationBootstrapTokenTests` (جدید، بدون SQL)، `FirstActivationHttpTests` (بازنشانی چرخهٔ عمر توکن)، `VendorAuditChainVerifierTests` (کلیدهای متادیتا)، `VendorProvisioningRequestRulesTests` (قاعدهٔ نام کاربری + `IsTargetDeliverable`)، `VendorProvisioningLicenseResolverSqlServerTests` (Replay مشتری آرشیوشده)، آزمون‌های آرشیو/رقابت/تأیید Vendor، و دو آزمون UI برای گیت توکن.
- **اجرا (محلی):** Vendor.Web typecheck + 759 vitest + build سبز؛ ClientApp typecheck + vitest سبز به‌جز ۳ شکست از پیش موجود در تست خروجی CSV Audit (فایل‌های دست‌نخوردنی این PR؛ `new Response(Blob)` در محیط Node). محیط عامل SDK دات‌نت نداشت، بنابراین هیچ آزمون .NET محلی اجرا نشد.
- **اجرا (CI روی همین شاخه، کامل و سبز):** `build-and-test-core` (`Template.sln` + `Template.Tests` شامل `FirstActivationBootstrapTokenTests` و آزمون‌های گارد/توکن)، `build-test-package` (`Vendor.sln` + `Vendor.Host.Tests` روی SQL Server شامل آرشیو، تأیید نصب، Replay و رقابت)، `windows-latest`/`ubuntu-latest checkpoint file-lock regression`، `Windows signer and setup HTTP matrix tests`، `client`، `e2e`، `publish`/`publish-windows`، `Semgrep`، `secret-scan`. سه اصلاح لازم برای سبز شدن: یک بلوک نامتوازن در آزمون `VendorV3SubjectEntitlementTests.FirstActivation.cs:640` (کل بیلد آزمون Vendor را می‌شکست)، امضاهای فراخوانی تازهٔ resolver/token در آزمون‌ها، و ثبت رخداد حسابرسی رد فاز بسته در گارد (`InstallationActivationRejected`) تا تاریخچهٔ ردها مثل قبل حفظ شود.
- **باز هم دستی:** بازبینی ACL فایل توکن روی ویندوز واقعی و E2E مرورگر گیت توکن (در pipeline) جزو اجراهای این دور نیستند.

## تکمیل نهایی D-169 / D-173 (2026-12-26) — سه ایراد باز CodeAnt در PR #1058

- **ادغام و یکپارچگی:** شاخهٔ کاری `arena/11aa11a9-accounting` هم شاخهٔ PR #1058 (`arena/f97d82d7-accounting`، شامل PR #1062 بازنام‌گذاری D-173 و PR #1063 رفع سه ایراد) و هم `main` (سر `39a329e0` = ادغام #1058) را جذب کرد. تعارض‌های مستندات برطرف و محتوای مالک حفظ شد.
- **شماره‌گذاری نهایی:** مالک شمارهٔ **D-171** را برای کار انبارداری/نوارابزار (PR #1051) نگه داشت، D-172 را برای دکمه‌های فقط‌آیکون و این کار (نصب خودکار/آرشیو مشتری) را به **D-173** بازنام‌گذاری کرد؛ شاخهٔ کاری همین شماره‌گذاری را پذیرفت.
- **سه ایراد CodeAnt — در PR #1063 (مالک) پیاده‌سازی و در main مستقر شدند:**
  - **ایراد الف — اعتماد به فایل توکن موجود (Critical):** فایل موجود تنها در صورتی معتبر است که مجوزهای آن **از قبل** محدود باشد؛ فایلی که هویت محلی دیگر بتواند بخواند یا که بپردازد، ترمیم نمی‌شود بلکه جایگزین می‌شود (افشای گذشته جبران‌شدنی نیست). توکن تازه فقط از مسیر امن (مجوز محدود پیش از نوشتن راز) ساخته می‌شود؛ هر شکست Fail-Closed است.
  - **ایراد ب — مصرف پایدار (Major):** `Consume` لچ ماندگار را **پیش از** حذف می‌نویسد؛ اگر نوشتن لچ شکست بخورد، فایل توکن حذف نمی‌شود بلکه در جا به نشانهٔ مصرف تبدیل می‌شود (Tombstone) و اگر حذف را پلتفرم رد کند همان بازنویسی درجا انجام می‌شود، پس هیچ ترکیب شکست نوشتن/حذف، توکن مصرف‌شده را پس از Restart زنده نمی‌کند.
  - **ایراد ج — امضای تأییدشده پس از آرشیو (Major):** `IssueApprovedAsync` binding لایسنس را با `allowArchivedTarget: true` می‌خواند (پس از گیت `IsTargetDeliverable`)؛ درخواست پذیرفته‌شده‌ای که پیش از امضا آرشیو شده در `AwaitingSigner` معلق نمی‌ماند و تا `PendingDelivery`/تحویل پیش می‌رود، و مشتری معلق همچنان رد می‌شود.
- **آزمون اضافه‌شده در شاخهٔ کاری:** آزمون Integration `AcceptedProvisioningRequestSignsDeliversAndReplaysAfterTheCustomerWasArchived` در `VendorCustomerDeleteHttpIntegrationTests` (ثبت معتبر → تأیید → آرشیو → امضا → تحویل → بازپخش و برابری بایت‌های پاسخ؛ درخواست جدید → `customer_archived`)، هم‌راست با آزمون‌های واحد مالک در `FirstActivationBootstrapTokenTests`.
- **آزمون محلی:** Vendor.Web typecheck + ۷۵۹/۷۵۹ vitest + build سبز (باندل‌ها از سورس); ClientApp typecheck + build سبز، vitest ۱۷۱۸/۱۷۲۱ با همان سه شکست CSV-export از پیش موجود (`Blob.stream` در Node، بی‌ارتباط).
- **.NET/SQL Server:** بدون SDK محلی اجرا نشدند و به CI سپرده شدند.

## شناسه‌های Git
- Branch: `arena/f724fab7-accounting` (بر پایهٔ `arena/f97d82d7-accounting` @ `a75cf48f`)
- PR: https://github.com/hamidreza1394/Accounting/pull/1058 (PR #1053 در آن ادغام شده است)
