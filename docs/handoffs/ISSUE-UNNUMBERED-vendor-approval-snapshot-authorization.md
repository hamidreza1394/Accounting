# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-approval-snapshot-authorization

- **Issue:** `UNNUMBERED` — مستقل‌سازی یافتهٔ امنیتی Snapshot در صف Approval پس از PR #923؛ بدون Issue واقعی جدید
- **Agent/مسئول:** Arena Agent
- **تاریخ:** 2026-12-08
- **وضعیت:** `Merged` (Squash Merge در `570407e00b0159d42f5e0e38c5438470a03fab4b`)

## هدف و معیارهای پذیرش
- [x] فقط Reviewer دارای `vendor.approvals.review` + `vendor.licenses.issue` و منبع معتبر Snapshot را می‌بیند.
- [x] `vendor.approvals.read` به‌تنهایی Snapshot، دلیل و جزئیات Amendment را دریافت نمی‌کند.
- [x] Reviewer بدون `vendor.licenses.read` می‌تواند Snapshot را ببیند و مسیر تصمیم را بدون خطای Authorization طی کند.
- [x] منبع بدون Installation یا با Customer/Installation ناسازگار Snapshot و تصمیم نمی‌گیرد.
- [x] تست HTTP واقعی با Host و SQL Server و تست UI برای حالت مجاز/رد شده اضافه شود.
- [x] CI کامل Vendor روی سرِ ادغام با `main` و بررسی بازبینی.

## خلاصه تغییرات
- Projection صف Approval اکنون پیش از بازگرداندن جزئیات Amendment، مجوز Review/Issue و دسترسی منبع را با `IAuthorizationService` بررسی می‌کند.
- `vendor.licenses.read` عمداً شرط Snapshot نیست؛ مسیر detail موجود همچنان مستقل است.
- `VendorResourceAccessEvaluator` برای Amendment، تطابق Customer لایسنس و وجود Installation متعلق به همان Customer را الزام می‌کند.
- UI در نبود Snapshot مجاز پیام خنثی «Snapshot این درخواست در دسترس نیست.» نمایش می‌دهد؛ بدون نشانهٔ صریحِ legacy و بدون این برداشت که مجوز بررسی یا دسترسی منبع «لازم نیست»، Snapshot حذف‌شده به‌اشتباه «قدیمی» طبقه‌بندی نمی‌شود و کنترل‌ها بر اساس مجوزها غیرفعال می‌مانند.
- دارایی‌های تولیدی Vendor.Web بازسازی شدند.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Authorization/VendorApprovalEndpoints.cs` — کنترل دسترسی Snapshot در projection.
- `Vendor/Vendor.Host/Authorization/VendorResourceAccessEvaluator.cs` — اعتبارسنجی منبع License/Installation برای Amendment.
- `tests/Vendor.Host.Tests/VendorLicenseSubjectHttpIntegrationTests.cs` — ماتریس HTTP/SQL برای مجوزها و منبع نامعتبر.
- `Vendor/Vendor.Web/src/VendorApprovals.tsx` — پیام و رفتار UI هنگام Snapshot ناموجود.
- `Vendor/Vendor.Web/src/VendorApprovals.test.tsx` — تست Reviewer مجاز، Read-only و Reviewer بدون Issue.
- `Vendor/Vendor.Host/wwwroot/**` — خروجی.build تولیدشده از UI.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد. کنترل دسترسی موجود `VendorResourceCatalog` و `IVendorResourceAccessEvaluator` استفاده می‌شود؛ هیچ مجوز سراسری یا Broad Permission جدیدی افزوده نشد است.
- صف Approval همچنان metadata عمومی خود را حفظ می‌کند؛ فقط جزئیات حساس Amendment برای منبع غیرمجاز `null` می‌شود.
- هیچ Schema، Migration، Customer Runtime یا Gate صدور تغییر نکرده است.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `npm ci` | موفق | وابستگی‌های Vendor.Web نصب شدند؛ `npm audit` پنج آسیب‌پذیری موجود گزارش کرد که در این PR تغییر نکرده‌اند. |
| `npm test -- --run src/VendorApprovals.test.tsx` | موفق | ۹/۹ تست. |
| `npm test` | موفق | ۳۶ فایل / ۴۰۲ تست. |
| `npm run typecheck` | موفق | صفر خطا. |
| `npm run build` | موفق | خروجی تولیدی به `Vendor.Host/wwwroot` نوشته شد. |
| `npm run check:offline` | اجرا نشد | اسکریپت در `package.json` وجود ندارد؛ به‌جای آن `python3 scripts/check_static_assets.py` اجرا شد. |
| `python3 scripts/check_static_assets.py` | موفق | بدون ارجاع CDN خارجی. |
| `git diff --check` | موفق | در زمان ثبت اولیه. |
| Build/Test دات‌نت و SQL Server | اجرا نشد محلی | SDK/SQL Server محلی در این محیط موجود نیست؛ شاهد معتبر فقط CI همان SHA است. |

## امنیت، داده و سازگاری
- یافتهٔ CodeRabbit پس از Merge #923 به‌صورت مستقل بررسی و با کنترل دسترسی منبع رفع شد.
- Snapshot، دلیل، BaseSequence و دوره‌های درخواستی برای caller غیرمجاز یا منبع ناسازگار بازگردانده نمی‌شود.
- Approval/Reject از read-only access جدا می‌ماند؛ self-approval مجاز Vendor V1 طبق D-109 تغییر نکرده است.
- هیچ Migration یا داده‌ای تغییر نمی‌کند؛ v1/v2/v3، Customer Consumer و Gate `customer_enforcement_not_ready` دست‌نخورده‌اند.

## ریسک‌ها و کارهای باقی‌مانده
- اجرای محلی .NET/SQL Server ممکن نبود؛ CI باید Build و تست HTTP/SQL را تأیید کند.
- Visual QA واقعی مرورگر ثبت شد (پس از Merge، روی `main@570407e`): Chromium واقعی + Vite Dev Server با API ماک‌شده، در ۱۳۶۶×۹۰۰ و ۳۹۰×۸۴۴؛ پیام «Snapshot این درخواست در دسترس نیست.» دقیقاً یک‌بار رندر شد، عبارت قدیمی «ممکن است مجوز بررسی…» و «ارسال نشده است» در DOM نبود، و هیچ `pageerror` ثبت نشد. اسکرین‌شات‌ها: `docs/handoffs/assets/pr925-browser-missing-snapshot-desktop.png` و `...-mobile.png`. این شاهد رندر مرورگر است، نه E2E با Backend/SQL واقعی.
- نظر Minor CodeRabbit دربارهٔ برچسب legacy رفع و با تست caller کاملاً مجاز با Snapshot حذف‌شده پوشش داده شد. نظر Minor دوم دربارهٔ متن فارسیِ پیام نبود Snapshot نیز رفع شد: متن به «Snapshot این درخواست در دسترس نیست.» تغییر کرد تا این برداشت که مجوز بررسی/دسترسی منبع لازم نیست از بین برود، و دارایی‌های تولیدی بازسازی شدند.
- CI روی `930c6a4` و `91aa197` تماماً سبز بود (۱۹/۱۹ بررسی، از جمله SQL/HTTP واقعی، Build/Test، publish، Windows publish، E2E، CodeQL و Semgrep). شاخه سپس با `main@773175f` (#926) ادغام شد تا تعارض GitHub رفع شود؛ CI سرِ ادغام با `main` نیز تماماً سبز شد (هر ۱۹ بررسی موردنیاز `SUCCESS`؛ CodeRabbit خنثی و تنها Thread آن Resolved است) و GitHub وضعیت را `MERGEABLE` گزارش کرد. پس از رفع نظر Minor دوم و بازسازی دارایی‌ها، CI روی سرِ نهایی `c75ef63` نیز تماماً سبز شد و PR #925 با Squash Merge در `570407e00b0159d42f5e0e38c5438470a03fab4b` ادغام شد (۲۰۲۶-۱۲-۰۸T۲۱:۱۸:۵۵Z). CI پس از Merge روی `main@570407e` نیز سبز است: ۱۷/۱۷ Check Run موفق و Workflowهای Vendor CI `48163771180`، .NET CI `48163771114`، Semgrep `48163771179` و CodeQL `48163769644` همگی `success`.

## شناسه‌های Git
- Branch: `arena/72390eb9-accounting`
- Base: `main@7ac4cc05040ef17ff78e72245d5acd6760c5b020` (PR #923)
- Commit: پیاده‌سازی `7e663c4e7e2563c8152d286a03f938deed71536f`؛ سرِ نهایی پیش از Merge `c75ef638d39379644611c78c9b95eccf5aea6998`.
- Pull Request: https://github.com/hamidreza1394/Accounting/pull/925
- Merge Commit (squash): `570407e00b0159d42f5e0e38c5438470a03fab4b` — ادغام‌شده در ۲۰۲۶-۱۲-۰۸T۲۱:۱۸:۵۵Z
