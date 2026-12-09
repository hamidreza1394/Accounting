# تحویل وظیفه — ISSUE-929-vendor-final-stage-zero-audit

- **Issue:** [#929](https://github.com/hamidreza1394/Accounting/issues/929)
- **مسئول:** عامل توسعه Arena.ai
- **تاریخ:** 2026-12-09
- **وضعیت:** ممیزی انجام‌شده؛ PR #930 ایجاد شد؛ نتیجه CI به تفکیک SHA در گزارش جاری ثبت شده؛ کل مأموریت ناقص/مسدود است.

## هدف و معیارهای پذیرش

- [x] دریافت main و بررسی working tree، PRهای باز، Issueهای مرتبط و چهار PR مرجع.
- [x] تطبیق کد Licensing/Provisioning/Amendment/Security/Commands/Usage/Deployment با وضعیت مستندات.
- [x] ثبت Completed / Partially Completed / Not Implemented / Blocked / Production Not Verified همراه وابستگی و معیار پذیرش.
- [x] inventory ایستای Migration اختصاصی Vendor و تست‌های حساس؛ بدون ادعای اجرای SQL محلی.
- [x] تهیه ترتیب پیشنهادی PRهای ۰–۹ بدون بازسازی قابلیت‌های موجود.
- [ ] پذیرش مالک و Merge؛ این عامل خودسرانه Merge نمی‌کند.

## خلاصه تغییرات و فایل‌ها

- `VENDOR_FINAL_COMPLETION_MATRIX.md`: نقشه شواهد، محدودیت‌ها، اختلاف متن تاریخی با کد و معیار خروج مراحل.
- `docs/VENDOR_FINAL_COMPLETION_REPORT.md`: گزارش جاری و صریح ناقص‌بودن مأموریت؛ PR/Commit/CI پس از ایجاد ثبت می‌شوند.
- `docs/INDEX.md` و `docs/PROJECT_STATUS.md`: اشاره به ممیزی جدید بدون حذف تاریخچه.
- `docs/WORK_LOG.md`: ثبت افزایشی این مرحله.
- این handoff؛ هیچ کد محصول/تست/CI/API/UI/Schema/Migration تغییر نکرده است.

## تصمیم‌ها و بررسی امنیت/معماری

تصمیم معماری جدیدی گرفته نشد. .NET 10/C#14/EF Core10/SQL Server و Host/DB مستقل Vendor حفظ شدند. گیت V3، interlock v5، startup guard Audit و permissionهای Snapshot #925 دست‌نخورده‌اند. Maker-Checker دو نفر متفاوت یا HSM اجباری مرکزی اضافه نشد. اطلاعات secret، کلید عملیاتی یا داده واقعی مشتری وارد diff نشده است.

بازبینی همین عامل روی diff و مسیرهای مربوط انجام شد؛ بازبینی مستقل انسانی یا ابزار/مهارت خارجی اجراشده ادعا نمی‌شود. راهنمای محلی `.agents/skills/faranou-engineering/SKILL.md` خوانده شد. چک لیست ریسک: دسترسی منبع، مرز Vendor/Customer، جعل آمادگی، replay/rollback، دوام Audit و تعارض مدل کاهش/Deployment. اصلاح runtime در محدوده مرحله صفر مجاز نیست.

## بررسی و آزمون واقعی

| فرمان/بررسی | نتیجه |
|---|---|
| `git fetch origin main` و `git status --short --branch` | main و مبنا یکسان `d5f7812`؛ شاخه مجاز پاک بود |
| `gh pr list --state open` | بدون PR باز در شروع |
| `gh pr view 889/923/925/927` | هر چهار MERGED؛ details و checkها بررسی شد |
| `gh issue view` برای #107/#214/#228/#235/#236/#392/#394/#396/#768 | همه باز؛ توضیح تاریخی به‌تنهایی مبنای نبود پیاده‌سازی نیست |
| API rules شاخه main | چهار required status خوانده شد؛ legacy protection API پاسخ 403 داد؛ هیچ قانون تغییر نکرد |
| `npm ci --no-fund --no-audit` در Vendor.Web | موفق |
| `npm run typecheck` | موفق |
| `npm test` | ۴۰۲/۴۰۲، ۳۶ فایل موفق؛ warningهای act/jsdom در ماتریس ثبت شد |
| `npm exec vite build -- --outDir /tmp/vendor-audit/web-build` | موفق؛ tracked wwwroot تغییر نکرد |
| `npm audit --omit=dev --audit-level=high` | موفق، صفر vulnerability گزارش‌شده در runtime scope |
| `python3 scripts/check_static_assets.py` | موفق |
| `python3 -m unittest discover -s Vendor/deploy/windows/tests -p 'test_*.py' -v` | ۴۸/۴۸ موفق |
| inventory متنی Vendor Migration | ۲۳ Migration با Designer؛ CreateTable تکراری در Up استخراج‌شده پیدا نشد |
| .NET restore/build/test، EF CLI، SQL و Windows CNG/PowerShell | اجرا نشده؛ محیط محلی موجود نیست؛ شواهد CI قبلی به تفکیک SHA در ماتریس |
| Browser/Screenshot تازه | اجرا نشده؛ صفحه‌ای تغییر نکرد؛ تصاویر قبلی #923/#927 فقط fixture rendering بودند |

## ریسک‌ها و کارهای باقی‌مانده

- کل مأموریت هنوز تکمیل نیست؛ به‌ویژه V3 Consumer/enforcement، Individual runtime، Audit sink، Usage، Windows ceremony و Staging.
- مسیر کاهش حق/تغییر Deployment با قواعد فعلی مغایر است و نیازمند سیاست قرارداد مستقل است؛ validation حذف نشد.
- این نشست شاخه ثابت دارد؛ PR مستقل مرحله بعد به نشست با شاخه مجاز جدید نیاز دارد. بدون رفع آن، مراحل در همین PR انباشته نمی‌شوند.
- هیچ Customer/Production DB migration، deployment یا Merge انجام نشد.

## شناسه‌های Git

- Branch: `arena/07f9a300-accounting`
- Base: `d5f78127059758347f1e303583ffd86d4c91df61`
- Commit/PR و CI نهایی: [گزارش جاری](../VENDOR_FINAL_COMPLETION_REPORT.md)؛ ثبت پس از ایجاد، بدون شناسه فرضی.

## افزودهٔ بازبینی و CI

- هر چهار status الزامی و ۱۲ job Actions روی `481435eb1bc72e56525bf50a90577f804642fa72` موفق شدند؛ .NET CI run `48233050850`، Semgrep `48233050921` و CodeQL `48233045814`. جزئیات و محدودیت SHA در گزارش جاری است؛ Commit ثبت شواهد نیز باید مجدداً CI سبز بگیرد.
- Backend: ۲۸۸۴ total، ۲۸۷۶ succeeded، صفر failed، ۸ skipped؛ علت تک‌به‌تک Skipها به‌دلیل محدودیت دریافت log از storage خارجی Not Verified؛ هیچ Skip جدید اضافه نشد. warningهای analyzer/culture/hash/style و nullable موجود ثبت و سرکوب نشدند.
- یافته CodeRabbit درباره خطای تاریخی اجرای `migrations script` با `Invalid column name 'IssuedSequence'` با Runbook و کد موجود تطبیق داده شد و به ماتریس/گزارش اضافه شد؛ مسیر دستی صرفاً با backup و تأیید صریح مالک DB است. اجرای SQL یا بازنویسی Migration انجام نشد. بازبینی خودکار جای تأیید مستقل انسانی نیست.

## یادداشت ادامه نشست پس از ادغام مرحله صفر

PR #930 ادغام شده است. شاخه جاری نشست `arena/afecdde9-accounting` از مبنای `ba5e2f5f81e829d8bc2959e94d0559429e754bf2` و وضعیت active است؛ داده‌های تاریخی branch/SHA بالا به نشست قبلی مربوط‌اند. #931 باز و دست‌نخورده می‌ماند.

اصلاح اجرایی مأموریت: blocker مرحله ۱ فقط قابلیت‌هایی را متوقف می‌کند که واقعاً به Customer V3 issuance/enforcement وابسته‌اند. مراحل ۲ تا ۹ و کارهای مستقل خود مرحله ۱ متوقف نمی‌شوند؛ جدول تفصیلی dependency/independent/V3-dependent/currently-actionable در بخش ۸ ماتریس نهایی افزوده شد.

در ادامه، اصلاح UI Sidebar و حالت fail-closed، بازاعتبارسنجی دوره‌ای Trade capability، اصلاح helper پاسخ CSV تست و اجرای Client suite کامل انجام شد. نتایج و limitations دقیق در گزارش جاری افزوده شده‌اند. هیچ Backend .NET، Migration، gate صدور، key/secret، Production DB یا branch/PR دیگری تغییر نکرد؛ .NET/CI جدید و Browser E2E واقعی هنوز نیازمند اجرا در محیط مجازند.
