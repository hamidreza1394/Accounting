# تحویل وظیفه — ISSUE-1012-vendor-customer-list-setup-summary

- **Issue:** [#1012](https://github.com/hamidreza1394/Accounting/issues/1012)
- **Agent/مسئول:** Arena Agent Mode
- **تاریخ:** 2026-12-19
- **وضعیت:** PR #1013 باز و آمادهٔ بازبینی؛ CIهای GitHub در زمان ثبت در صف/در حال اجرا هستند.

## هدف و معیارهای پذیرش
- [x] جست‌وجوی صفحه‌ای شفاف، فیلتر وضعیت مشتری/راه‌اندازی و مرتب‌سازی ستون‌های مربوط.
- [x] نمایش درصد و آخرین مرحلهٔ تأییدشده از `verifiedSteps` سرور، وضعیت راه‌اندازی و وضعیت نرم‌افزار.
- [x] خلاصهٔ امن و تجمیعی، بدون PII، شناسهٔ نصب/لایسنس یا `RowVersion` در summary؛ بدون درخواست HTTP برای هر ردیف.
- [x] مدیریت حالت‌های Loading، Empty، Error، Pagination و RTL با تست‌های UI.
- [ ] اجرای Build/Test Backend و آزمون SQL Server در CI (محیط محلی `dotnet` ندارد).

## خلاصه تغییرات
- پاسخ صفحه‌ای `GET /api/vendor/customers/` اکنون خلاصهٔ راه‌اندازی را برای حداکثر ۱۰۰ مشتری همان صفحه برمی‌گرداند.
- اگر راه‌اندازی باز باشد همان انتخاب می‌شود؛ در غیر این صورت جدیدترین راه‌اندازی بسته انتخاب می‌شود. اگر هیچ سابقه‌ای نباشد، summary وضعیت `null` و نرم‌افزار را از دادهٔ جاری نشان می‌دهد.
- انتخاب و محاسبه در Backend و به‌صورت queryهای set-based انجام می‌شود. دادهٔ PII و شناسه‌های عملیاتی اضافه نشده‌اند.
- UI فیلتر و مرتب‌سازی را فقط روی رکوردهای صفحهٔ جاری اجرا می‌کند؛ ادعای جست‌وجوی سراسری ندارد.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Authorization/VendorBusinessEndpoints.cs` — افزودن summary به پاسخ فهرست صفحه‌ای.
- `Vendor/Vendor.Host/Authorization/VendorCustomerSetupEndpoints.cs` — انتخاب آخرین/جاری و ساخت خلاصه از شواهد معتبر به‌صورت تجمیعی.
- `Vendor/Vendor.Web/src/BusinessLists.tsx` — فیلتر، مرتب‌سازی و نمایش خلاصهٔ RTL.
- `Vendor/Vendor.Web/src/BusinessLists.customers.test.tsx` — تست فیلتر، مرتب‌سازی، پیشرفت، نبود setup و جست‌وجوی صفحه‌ای.
- `tests/Vendor.Host.Tests/VendorCustomerSetupHttpIntegrationTests.cs` — آزمون HTTP برای summary، وضعیت نهایی و حذف فیلدهای عملیاتی از خلاصه.
- `Vendor/Vendor.Host/wwwroot/**` — دارایی‌های استاتیک بازتولیدشده با Vite.
- `docs/VENDOR_CUSTOMER_SETUP.md` — قرارداد پاسخ فهرست و محدودهٔ رفتار UI.

## تصمیم‌های فنی
- Migration/Schema/API مستقل جدید ایجاد نشد؛ فقط پاسخ موجود فهرست مشتریان به‌شکل افزایشی گسترش یافت.
- جست‌وجو و فیلتر در مرورگر و روی دادهٔ فعلی صفحه است؛ ترتیب اصلی و صفحه‌بندی همچنان از Backend است.
- مجوز خواندن همان policy فعلی `CustomersRead` است. خلاصه فقط وضعیت تجاری کم‌حساس را شامل می‌شود؛ PII همچنان تحت کنترل موجود `includeProfileDetails` می‌ماند.
- `main` پس از شروع کار تغییر کرد و PR #1004 در `5695348efcde83eedf68f955b212fdda07f7827f` ادغام شد؛ این شاخه با merge غیرمخرب هم‌تراز شد و assetها از سورس ترکیبی بازسازی شدند. هیچ PR موجودی بازنویسی نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `npm ci` | موفق | ۳۵۰ بسته نصب؛ ۰ آسیب‌پذیری در گزارش npm |
| `npm run typecheck` | موفق | بدون خطا |
| `npx vitest run src/BusinessLists.customers.test.tsx` | موفق | ۱۲/۱۲ تست |
| `npm test -- --run` پس از ادغام main | موفق | ۵۶۳/۵۶۳ تست در ۵۲ فایل؛ هشدارهای React `act` و JSDOM چاپ شد |
| `npm run build` | موفق | Vite build؛ فایل اصلی JS برابر 99.58 KiB gzip و CSS برابر 17.78 KiB gzip |
| `python3 scripts/check_static_assets.py` | موفق | هیچ منبع CDN بیرونی یافت نشد |
| `git diff --check` | موفق | بدون whitespace error |
| Build/Test .NET و تست SQL Server | اجرا نشده | `dotnet` در محیط موجود نیست؛ این مورد تا CI Vendor/SQL Server تأیید نشده است |

## امنیت، داده و سازگاری
- بدون Migration، تغییر Schema، مجوز جدید یا دادهٔ PII جدید.
- خروجی summary فاقد `customerId`, `rowVersion`, `licenseId` و `installationId` است؛ آزمون Integration این قرارداد را بررسی می‌کند.
- `verifiedSteps` فقط از قواعد و شواهد Backend ساخته می‌شود؛ کلاینت هیچ گام تأییدشده‌ای را حدس نمی‌زند.

## ریسک‌ها و کارهای باقی‌مانده
- ترجمهٔ query گروه‌بندی/انتخاب راه‌اندازی باید با SQL Server واقعی در Vendor CI اجرا و تأیید شود؛ تست محلی Backend انجام نشده است.
- سیاست این نشست فقط اجازهٔ کار/Push روی شاخهٔ فعلی را می‌دهد؛ Wizard و License Draft هنوز در این PR پیاده‌سازی نشده‌اند و برای PR مستقل به نشست/شاخهٔ جداگانه نیاز دارند.

## شناسه‌های Git و PR
- **Branch:** `arena/974df78b-accounting`
- **Base زمان شروع:** `363be78554b6c6c16b87d59d142c5ed65b5724ec`
- **Base ادغام‌شده:** `5695348efcde83eedf68f955b212fdda07f7827f` (PR #1004)
- **Feature commit:** `9413ffc` — `feat(vendor-ui): تکمیل فهرست مشتریان و خلاصه راه‌اندازی (#1012)`
- **Merge commit:** `21274e64abba168a7d766a7056890ebb5ff3b120`
- **Pull Request:** [#1013](https://github.com/hamidreza1394/Accounting/pull/1013)؛ باز، غیر Draft و Mergeable، آمادهٔ بازبینی.
- **Review threads:** ۰ thread inline در بررسی‌های قبلی؛ دو نکتهٔ غیرمسدودکنندهٔ Pullfrog و CodeRabbit در 2026-12-19 پیگیری شدند.
- **اصلاح Review:** `setupSummarySearchText` هم درصد لاتین و هم نمایش محلی `fa-IR` را جست‌وجو می‌کند؛ regression test برای `29` و `۲۹` اضافه شد. گزارش #1012 در `WORK_LOG.md` بدون تغییر محتوا به بعد از ورودی قبلی منتقل شد.
- **اعتبارسنجی پس از اصلاح (محلی):** typecheck موفق؛ تست هدفمند ۱۳/۱۳؛ Vitest کامل ۵۶۴/۵۶۴ در ۵۲ فایل؛ Vite production build موفق؛ `scripts/check_static_assets.py` و `git diff --check` موفق. build کلاینت vendor script جداگانهٔ `check:offline` ندارد؛ بررسی ایستا و asset list بررسی شدند.
- **CI روی SHA `10135f5be7632add4ef85773b4e1b05c499acb2a`:** .NET CI `build-and-test` موفق (run `50487767915`, attempt 2؛ SQL Server واقعی CI)، `client` موفق در rerun، secret-scan/publish/publish-scripts موفق؛ Vendor CI `build-test-package` موفق با SQL Server، Windows signer/setup HTTP matrix، Windows/Linux checkpoint regression و Windows publish guard موفق (run `50487767859`); CodeQL، Semgrep، Pullfrog و CodeRabbit موفق. `e2e`, `publish-windows`, `tpm-device-adapter` به‌صورت skipped و Graphify neutral طبق path/platform conditions؛ این‌ها موفق اجراشده محسوب نمی‌شوند.
- **CI retry:** اجرای نخست روی SHA همان شاخه (`50487767915`, attempt 1) در `client` → `Unit tests` ناموفق شد، درحالی‌که typecheck و تست محلی سبز بودند؛ rerun فقط Jobهای ناموفق در attempt 2، با همان SHA، همه مراحل client از جمله unit tests/build/offline/runtime audit را پاس کرد. لاگ attempt اول در محیط این نشست از artifact-host مجاز نبود و جزئیات test-specific آن در دسترس نبود.
