# تحویل وظیفه — ISSUE-768-vendor-phase4-windows-publish-manifest

- **Issue:** [#768](https://github.com/hamidreza1394/Accounting/issues/768) — فاز ۴: بستهٔ انتشار مستقل و امن Windows
- **Agent/مسئول:** Arena Agent (Lead)
- **تاریخ:** 2026-12-05
- **وضعیت:** `Implemented` + `Tested` (گارد با ۴۱ آزمون واحد واقعی، اجراشده در همین محیط)؛ Job ویندوزی CI افزوده شد و نتیجهٔ آن روی HEAD نهایی در گزارش PR ثبت می‌شود؛ **نصب/اجرای واقعی بسته روی Windows Server = Pending Operational Verification**.

## هدف و معیارهای پذیرش

- [x] بررسی Workflow فعلی `vendor-ci.yml` و شناسایی دقیق شکاف‌ها (بدون RID ویندوزی، بدون Manifest/Allow-list مستقل)
- [x] Manifest/Policy مستقل برای Artifact واقعی Vendor (`Vendor/deploy/windows/vendor-publish-policy.json`)
- [x] تکمیل Publish ویندوزی Vendor (`win-x64`، Framework-Dependent) در Job مستقل CI
- [x] گارد مستقل اعتبارسنجی محتوا با بررسی محورهای فایل/نام/محتوا (`verify_vendor_publish.py`)
- [x] آزمون گارد در برابر Artifact واقعی (Job ویندوزی) و در برابر سناریوهای فایل غیرمجاز (۴۱ آزمون واحد)
- [x] عدم تغییر گاردهای Customer (فایل‌های `scripts/lib/*` دست‌نخورده؛ آزمون مستقل تفکیک گارد)
- [x] مستندسازی ساخت، اعتبارسنجی، نصب/ارتقا/Rollback (`docs/VENDOR_PUBLISH_ARTIFACT.md` + Runbook §۴.۱)
- [ ] نتیجهٔ CI روی HEAD نهایی (Job `windows-vendor-publish`)
- [ ] نصب واقعی روی Windows Server (Pending Operational Verification)

## خلاصه تغییرات

1. **Policy مستقل:** `Vendor/deploy/windows/vendor-publish-policy.json` — فایل‌های الزامی، Allow-list اسمبلی/بسته، Deny-list اسمبلی‌های Customer (`Server`, `Application`, `Domain`, `Trade.*`, `Dtat*` …)، پسوندها/مسیرهای ممنوع، الگوهای محتوای ممنوع (کلید خصوصی، Secret، Connection String، نشانهٔ پیکربندی Customer، دارایی خارجی) و سقف اسکن متنی. هر کلید اجباری است و نسخهٔ Schema دارد.
2. **گارد مستقل:** `Vendor/deploy/windows/verify_vendor_publish.py` (Python 3، فقط stdlib) — ورودی `--artifact`، اختیاری `--write-inventory` و `--expect-inventory`، کد خروج ۰/۱/۲، خروجی ASCII. منطق: Deny قبل از Allow؛ هر `*.dll` باید در Allow-list باشد **و** `Faranou.Vendor.Host.deps.json` به آن ارجاع دهد؛ هر `*.exe` جز apphost رد می‌شود؛ مارکر کلید خصوصی در همهٔ فایل‌ها حتی باینری جست‌وجو می‌شود؛ JSON فقط با پسوندهای dependency/runtime مجاز است؛ Inventory با sha256 برای شواهد و تشخیص دست‌کاری.
3. **آزمون‌ها:** `Vendor/deploy/windows/tests/test_verify_vendor_publish.py` — ۴۱ آزمون unittest با ساخت Artifact مصنوعی (بدون نیاز به SDK): مسیر سالم، فایل‌های الزامی، مرز Customer، نام گمراه‌کننده، DLL بدون ارجاع در deps.json، exe اضافه، فایل توسعه، `appsettings*`، `launchSettings`، `*.pdb`، `.so`، کلید خصوصی با پسوند و با تغییرنام و داخل باینری، Connection String در runtimeconfig، نشانهٔ `FARANO_CUSTOMER_`، دارایی CDN، Inventory/tamper، اعتبار Policy، تفکیک گارد Customer، و قرارداد CLI.
4. **CI:** Job جدید `windows-vendor-publish` روی `windows-latest` (آزمون گارد → Restore با `win-x64` → Publish → گارد روی Artifact واقعی + Inventory → آپلود بسته و Inventory فقط از main) و گام «Test the Vendor publish guard» در Job موجود `build-test-package`. گام‌های قبلی Publish/بررسی کلید حذف یا تضعیف نشدند.
5. **مستندات:** `docs/VENDOR_PUBLISH_ARTIFACT.md` (محتوای مجاز/ممنوع، ساخت، اعتبارسنجی، CI، تغییر Policy، نصب/ارتقا/Rollback، محدودیت‌ها)، به‌روزرسانی `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md` (§۴.۱) و `docs/VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md`.

## فایل‌های مهم تغییرکرده

- `Vendor/deploy/windows/vendor-publish-policy.json` (جدید) — Policy/Allow-list مستقل Vendor.
- `Vendor/deploy/windows/verify_vendor_publish.py` (جدید) — گارد مستقل.
- `Vendor/deploy/windows/tests/test_verify_vendor_publish.py` (جدید) — ۴۱ آزمون.
- `.github/workflows/vendor-ci.yml` — Job ویندوزی + گام آزمون گارد + فیلتر مسیر صریح برای `Vendor/deploy/windows/**`.
- `docs/VENDOR_PUBLISH_ARTIFACT.md` (جدید)، `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md`، `docs/VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md`، `docs/INDEX.md`، `docs/WORK_LOG.md`.

## تصمیم‌های فنی

- **حذف PDB از بسته:** `-p:DebugType=None -p:DebugSymbols=false` در دستور انتشار؛ Policy پسوند `.pdb` را رد می‌کند (مسیرهای ساخت/فایل افشا نشود). Stack Trace بدون شمارهٔ خط است و PDB خارج از بسته نگهداری می‌شود.
- **نوع انتشار:** Framework-Dependent (`--self-contained false`) با پیش‌نیاز ASP.NET Core Runtime 10 روی میزبان؛ اندازهٔ کمتر و وصله‌شدن Runtime. Self-Contained فقط با افزودن آگاهانهٔ اسمبلی‌های فریم‌ورک به Policy.
- **زبان گارد:** Python (stdlib) به‌دلیل اجرای یکسان روی `ubuntu-latest` و `windows-latest` و امکان اجرای واقعی آزمون‌ها در همین محیط (بدون SDK/PowerShell).
- **دو لایه بودن مرز اسمبلی:** Allow-list نام + ارجاع اجباری در `deps.json`؛ این ترکیب تغییرنام DLL را بی‌اثر می‌کند.
- **تفکیک کامل گاردها:** گارد Vendor هیچ مسیری از `scripts/lib` را نمی‌خواند (آزمون `test_guard_never_references_the_customer_guard`).
- **بدون تغییر** در `Program.cs`، `Schema/**`، `VendorDbContext`، Migrationها، `Server/**`، `Customer/**`، `Licensing.Contracts/**` و هیچ Gate امنیتی؛ تصمیم معماری جدیدی گرفته نشد.

## بررسی و آزمون

| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `python3 -m unittest discover -s Vendor/deploy/windows/tests -p "test_*.py" -v` | **۴۱/۴۱ موفق** | در همین محیط اجرا شد (بدون نیاز به .NET/SQL/PowerShell) |
| اعتبارسنجی ساختاری `vendor-ci.yml` با پارسر YAML واقعی (پکیج `yaml` در Node) | موفق | ۴ Job و ۸ گام Job جدید شناسایی شد |
| `python3 scripts/check_static_assets.py` | موفق (PASS) | بدون ارجاع CDN |
| `git diff --check` | تمیز | — |
| `dotnet restore/publish` و اجرای گارد روی Artifact واقعی | **در این محیط اجرا نشد** | .NET SDK نصب نیست و دانلود آن مسدود است؛ این مورد در CI (`windows-vendor-publish`) اجرا می‌شود |
| `dotnet test Vendor.sln` | اجرا نشد | همان محدودیت SDK؛ کد .NET تغییر نکرده و CI موجود آن را پوشش می‌دهد |
| Job ویندوزی CI روی Artifact واقعی (`3053d053`) | **گارد بسته را رد کرد (۴ تخلف)** — دقیقاً همان رفتار مورد انتظار روی بستهٔ واقعی | `web.config` (تولید IIS) با `IsTransformWebConfigDisabled=true` حذف شد؛ `msalruntime.dll` و سه ورودی `*.Reference` به‌صورت نام‌به‌نام به Policy اضافه شدند؛ قاعده‌ای تضعیف نشد |
| `secret-scan` (Gitleaks) روی این PR | **ناموفق** — مارکر PEM نمونه در فایل تست | اصلاح: مارکرها در تست از قطعات ساخته می‌شوند (`PEM_HEADER + LABEL`) تا هیچ بلوک کلید واقعی‌نما در مخزن نباشد؛ گارد همان مارکر واقعی را در زمان اجرا می‌بیند و رد می‌کند. گارد تضعیف نشد. چون Gitleaks کل بازهٔ Commitهای PR را اسکن می‌کند، دو Fingerprint محدود به همان Commit (فایل تست، قاعدهٔ `private-key`) با توضیح در `.gitleaksignore` ثبت شد — همان رویهٔ موجود در مخزن برای Fixtureهای تست. |

## امنیت، داده و سازگاری

- هیچ Secret، Connection String، کلید یا گواهی واقعی ساخته یا وارد مخزن نشد؛ Policy فقط الگوهای ممنوعه دارد.
- گارد Vendor جدا از گارد Customer است و فایل‌های `scripts/lib/publish-assembly-allowlist.txt` و `scripts/lib/publish-output.sh` تغییر نکرده‌اند (D-041 G2).
- گارد محتوایی، کلید خصوصی را حتی با تغییرنام/پسوند تشخیص می‌دهد؛ اسمبلی مشتری و DLL تزریق‌شده (بدون ارجاع در `deps.json`) رد می‌شوند.
- هیچ Migration/Schema/DbContext/Startup Migration تغییر نکرد؛ هیچ داده‌ای لمس نشد.

## ریسک‌ها و کارهای باقی‌مانده

- **Allow-list به واقعیت بسته وابسته است:** اگر Publish واقعی اسمبلی Microsoft/System جدیدی بیاورد که در Policy نیست، Job ویندوزی آن را با پیام دقیق رد می‌کند؛ رفع آن افزودن آگاهانه به Policy در PR جداگانه است (تضعیف گارد ممنوع).
- **امضای Authenticode** انجام نشده و خارج از دامنهٔ این فاز است.
- **نصب واقعی، HTTPS/Firewall، Backup/Restore** همچنان Pending Operational Verification (فاز ۵).
- گارد تحلیل معنایی ندارد؛ Allow-list بسته + بازبینی PR خط دفاعی اصلی است.

## شناسه‌های Git

- Branch: `arena/b50e1171-accounting`
- Commit: در گزارش PR ثبت می‌شود (پس از Push).
- Pull Request: `build(vendor): add secure Windows publish manifest` (بدون Merge تا تأیید مالک).
