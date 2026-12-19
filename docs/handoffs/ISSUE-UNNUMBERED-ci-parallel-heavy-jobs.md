# تحویل وظیفه — ISSUE-UNNUMBERED-ci-parallel-heavy-jobs

- **Issue:** UNNUMBERED (شماره‌ای ثبت نشده است)
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-19
- **وضعیت:** انجام‌شده، منتظر بازبینی/تأیید مالک؛ Merge انجام نشده است

## هدف و معیارهای پذیرش
- [x] `publish`، `publish-windows` و `e2e` پشت `build-and-test` (حدود ۱۴ دقیقه) منتظر نمی‌مانند؛ فقط `secret-scan` (و برای دو Job سنگین `changes`) پیش‌نیاز است.
- [x] هیچ تست، Analyzer یا Guard حذف یا تضعیف نشده است؛ هر Job هنوز باید موفق شود.
- [x] PR که فقط Vendor، مستندات یا metadata مخزن را تغییر می‌دهد `e2e` و `publish-windows` را اجرا نمی‌کند؛ هر مسیر دیگر و هر ابهام و هر push روی `main` همه‌چیز را اجرا می‌کند.
- [x] منطق فهرست مسیرها روی commitهای merge مصنوعی آزموده شده است (حالت‌های مثبت، منفی و fail-safe).
- [x] اجرای واقعی CI روی commit `cbec902` (نتیجه در جدول زیر؛ مسیر «Skipped» هنوز روی یک PR واقعی فقط Vendor/مستندات دیده نشده است).
- [ ] تأیید اینکه Skipped بودن این دو Job در تنظیمات محافظت شاخه، Merge را قفل نمی‌کند (تنظیمات از اینجا قابل مشاهده نبود).

## خلاصه تغییرات
- `.github/workflows/dotnet.yml`: Job جدید `changes` (Linux، چند ثانیه) با خروجی `customer`؛ `publish-windows` و `e2e` فقط وقتی `customer == 'true'` اجرا می‌شوند؛ `needs` سه Job `publish`، `publish-windows` و `e2e` از `[client, build-and-test]` به `[secret-scan]` (و `changes` برای دو Job سنگین) تغییر کرد.
- `docs/TESTING.md`: بند «دامنهٔ اجرای Jobهای `e2e` و `publish-windows`» افزوده شد.
- `docs/WORK_LOG.md`: ورودی همین کار به انتها افزوده شد.

## فایل‌های مهم تغییرکرده
- `.github/workflows/dotnet.yml` — تنها تغییر رفتاری؛ ۵۶ خط تغییر.
- `docs/TESTING.md` — توضیح قاعدهٔ Skipped و فهرست مسیرهای سبک.
- `docs/WORK_LOG.md`، `docs/handoffs/ISSUE-UNNUMBERED-ci-parallel-heavy-jobs.md` — تحویل.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد (ADR لازم نیست؛ تغییر فقط ترتیب و دامنهٔ اجرای CI است).
- **فهرست مسیرها به‌جای اکشن خارجی:** برای تشخیص مسیرها از اکشن شخص ثالث (مثل `paths-filter`) استفاده نشد تا وابستگی/سطح حمله اضافه نشود؛ یک اسکریپت bash کوتاه روی commit merge شده (`HEAD^1`..`HEAD`) کار می‌کند و `--no-renames` را به کار می‌برد تا جابه‌جایی فایل از مسیر مشتری به Vendor هم «سنگین» حساب شود.
- **Skip در سطح Job (نه `paths` سطح Workflow):** Job ردشده Skipped گزارش می‌شود و برای چک‌های الزامی در GitHub «موفق» محسوب می‌شود؛ `paths` سطح Workflow می‌توانست چک الزامی را برای همیشه Pending نگه دارد.
- **مبنای ایمنی فهرست (واقعی، از کد):** `Template.sln` هیچ پروژهٔ Vendor ندارد؛ هیچ `csproj` بیرون از `Vendor/` و `tests/Vendor.*` به Vendor ارجاع نمی‌دهد؛ `scripts/publish.sh` و `publish.ps1` با G2 مانع ورود Vendor assembly به خروجی مشتری می‌شوند. `deploy/**` و `Licensing.Contracts` عمداً در فهرست سبک نیستند.
- `publish` (حدود ۳ دقیقه) عمداً همیشه اجرا می‌شود تا ساده بماند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| parse با PyYAML از `dotnet.yml` و چاپ `needs`/`if` هر Job | موفق | ساختار Jobها طبق انتظار |
| `actionlint` نسخهٔ 1.7.12 روی `dotnet.yml` | یک هشدار، بدون هشدار جدید | هشدار `runner-label "tpm"` (برچسب سفارشی self-hosted) عیناً در نسخهٔ `main` هم هست؛ خروجی 1 هم برای نسخهٔ اصلی و هم برای نسخهٔ جدید |
| اسکریپت Job `changes` (استخراج‌شده عیناً از YAML) روی ۱۶ حالت merge commit مصنوعی | ۱۶ از ۱۶ موفق | شامل: فقط Vendor، تست‌های Vendor، docs، `vendor-ci.yml`، Vendor+docs، `Server/`، `tests/Customer.ActivationProcessHost`، `Licensing.Contracts`، `Directory.Packages.props`، `dotnet.yml`، ترکیبی، rename از Server به Vendor، پیشروی `main`، رویداد `push`، بدون merge commit، diff خالی؛ اسکریپت آزمون خارج از مخزن اجرا شد و در PR نیست |
| `git diff --check` | موفق | بدون خطا |
| `dotnet build` / `dotnet test` / `check_static_assets.py` / کلاینت | **اجرا نشد** | تغییر فقط Workflow و مستندات است؛ نتیجهٔ .NET و کلاینت فقط از CI همین PR گزارش می‌شود |
| اجرای واقعی Workflow روی PR #1001 (run `50446975456`، commit `cbec902`) | تلاش ۱: همه موفق **به‌جز `client`**؛ تلاش ۲ (فقط Job ناموفق دوباره اجرا شد): `client` موفق | `client` در مرحلهٔ «Unit tests» شکست خورد: یک تست Vitest (`src/components/LicenseActivationPage.test.tsx`، «does not claim a missing license while the status is still being checked»، timeout ۵۰۴۵ms؛ ۱ ناموفق از ۱۵۶۵). این PR هیچ فایل `ClientApp` را تغییر نداده و همان کد روی push به `main` (commit `c871959`) موفق بود؛ تلاش ۲ با همان کد موفق شد → ناپایداری زمانی، نه اثر این تغییر |
| زمان‌بندی تلاش ۱ (همان run) | `changes` ≈ ۶ ثانیه؛ `publish` ≈ ۲m51s؛ `publish-windows` ≈ ۷m55s؛ `e2e` ≈ ۸m43s؛ `build-and-test` ≈ ۱۰m47s؛ کل run ≈ ۱۱m07s | `publish-windows`، `publish` و `e2e` تا پایان `build-and-test` منتظر نماندند؛ این PR چون `dotnet.yml` را تغییر داده «سنگین» تشخیص داده شد و هر دو Job سنگین اجرا و موفق شدند. زمان `build-and-test` بین اجراها متغیر است (۱۳m48s در PR #1000)، پس مقایسهٔ دقیق ممکن نیست |
| مسیر Skipped (`customer=false`) روی GitHub | **اجرا نشد** | فقط با یک PR واقعی فقط Vendor/مستندات پس از این تغییر قابل مشاهده است؛ منطق آن فقط محلی آزموده شد |
| Skipped بودن چک الزامی در Branch Protection | **بررسی نشد** | تنظیمات محافظت شاخه با ابزارهای این جلسه قابل خواندن نبود |

## امنیت، داده و سازگاری
- هیچ چک امنیتی (`secret-scan`، CodeQL، `npm audit`، اسکن NuGet، Guardهای Migration، `check_static_assets.py`) حذف یا تضعیف نشد؛ `secret-scan` همچنان پیش‌نیاز همهٔ Jobهای سنگین است.
- هیچ Secret، رمز یا Connection String جدیدی در فایل‌ها نیست؛ بدون اکشن شخص ثالث جدید و بدون تغییر Permissions.
- بدون تغییر Schema، Migration، API یا رفتار برنامه.

## ریسک‌ها و کارهای باقی‌مانده
- **مصرف دقیقهٔ Windows:** حالا `publish-windows` حتی وقتی `build-and-test` شکست بخورد اجرا می‌شود؛ هزینهٔ آن بیشتر شدن دقیقه‌های Windows در PRهای شکست‌خورده است.
- **صرفه‌جویی هنوز اثبات‌شده نیست:** پیش از تغییر ≈ ۲۴ دقیقه (PR #1000)؛ پس از تغییر روی این PR ≈ ۱۱ دقیقه، اما زمان `build-and-test` بین اجراها متفاوت است و فقط یک اجرا در هر طرف داریم.
- **فهرست مسیر باید نگهداری شود:** اگر کد مشتری روزی به پروژه‌ای زیر `Vendor/` وابسته شود، فهرست سبک باید بازنگری شود (در `docs/TESTING.md` نوشته شد).
- **مشاهدهٔ خارج از دامنه، تغییر داده نشد:** `tests/Vendor.Host.Tests` به `Server/Server.csproj` ارجاع دارد، اما `paths` در `vendor-ci.yml` شامل `Server/**` نیست؛ پس تغییر Server که این تست‌ها را بشکند تا PR بعدی Vendor دیده نمی‌شود. پیشنهاد: Issue جداگانه.
- **کارهای بعدی پیشنهادی (PRهای جدا):** تست Guard انتشار Vendor که در `vendor-ci.yml` دو بار اجرا می‌شود؛ ساخت چندبارهٔ کلاینت؛ رفع تست‌های ناپایدار `IsolatedDatabaseOwnershipTests` و `LicenseActivationPage.test.tsx` (مورد «does not claim a missing license…»)؛ بازبینی `.github/coderabbit.yaml` (در گزارش CodeRabbit نوشته شده فایل پیکربندی اعمال نشده).

## شناسه‌های Git
- Branch: `ci/dotnet-parallel-heavy-jobs`
- Commit: `cbec902729f781f445b8cd4b9f7c831dc0e22e09` (دو commit روی `c871959`: `chore(ci): ...` و `docs: ...`؛ commit سوم همین به‌روزرسانی ثبت نتایج است)
- Pull Request: #1001
