# تحویل وظیفه — اجرای موازی تست‌های .NET در CI

- **Issue:** UNNUMBERED
- **تاریخ:** 2026-12-20
- **وضعیت:** Implemented / Not Verified تا CI روی SHA این PR

## هدف
کاهش زمان `build-and-test` بدون کاهش امنیت یا حذف تست: مرحلهٔ Test (۵۳۸ ثانیه از ~۷۶۰) به دو Job موازی تقسیم شد.

## تغییرات
- `.github/scripts/run-test-shard.sh` (جدید): تخصیص هش‌محور کلاس‌ها به نیمه‌ها و اجرای `dotnet test --filter-class`.
- `.github/scripts/check-skipped-sum.sh` (جدید): گیت Skip روی مجموع نیمه‌ها.
- `.github/scripts/check-test-skips.sh`: خروجی `skipped=N` به `GITHUB_OUTPUT`.
- `.github/workflows/dotnet.yml`: Job قدیمی → `build-and-test-core` (نیمهٔ ۱ + بررسی‌های دیگر)، Job جدید `test-shard-2`، و تجمیع‌کنندهٔ `build-and-test` (همان نام چک الزامی).
- `scripts/tests/test-shards.test.sh` (جدید) و اتصال آن به `publish-scripts`.
- `docs/TESTING.md`، `docs/WORK_LOG.md`.

## امنیت
- هیچ گیت، تست، Analyzer یا REQUIRE flag حذف یا ضعیف نشد. چک الزامی `build-and-test` فقط با موفقیت هر دو نیمه سبز می‌شود؛ نیمهٔ skipped/cancelled شکست است.
- گیت Skip همچنان سقف ۱۶ روی مجموع دارد؛ شمارش خالی/نامعتبر شکست است.
- SQL Server با همان Secret و همان `permissions: contents: read`؛ Action جدیدی افزوده نشد.

## آزمون واقعی
| مورد | نتیجه |
|---|---|
| `bash scripts/tests/test-shards.test.sh`، `check-test-skips.test.sh` | موفق |
| `shellcheck -S style` روی اسکریپت‌های جدید | موفق |
| افراز: ۳ نیمه، تکراری ۰، اجتماع ۲۶۵ از ۲۶۵ کلاس | موفق |
| اجرای محلی دو نیمه (InMemory) | ۱۶۲۵ + ۱۳۶۹ = ۲۹۹۴ تست (برابر اجرای کامل)، ۰ شکست، ۴۰۴ Skip، به‌علاوهٔ ۴۶۶ تست Licensing.Contracts در نیمهٔ ۱ |
| SQL Server محلی، CI | اجرا نشد؛ مرجع CI همین PR |

## ریسک و بازگشت
نامتوازن بودن نیمه‌ها ممکن است صرفه را کم کند (هش، نه اندازه‌گیری). بازگشت: کل PR (همهٔ commitهای آن، شامل اصلاحات بعدی) با یک revert از Squash Commit ادغام‌شده برگردانده شود؛ revert فقط commit اول روی شاخه شکست `modify/delete` می‌دهد چون commitهای بعدی همان اسکریپت‌ها را تغییر داده‌اند. بدون داده یا Migration. تغییر قواعد Branch Protection لازم نیست چون نام چک الزامی ثابت ماند؛ اگر تنظیمات واقعی چک‌های دیگری (مثلاً `build-and-test-core`) را الزامی کرده باشند، باید بررسی شود.

## اصلاح نظرات بازبینی (2026-12-20)
- محافظ «پروژهٔ تست ناشناخته» اکنون مسیرها را از خود ورودی‌های `Project(...)` در `Template.sln` می‌خواند (بدون محدودیت روی نویسه‌های نام) و جداکننده‌ها را یکسان می‌کند؛ مسیرهایی مثل `tests\New-Suite\New-Suite.csproj` و `tests/New.Tests/New.Tests.csproj` دیگر نادیده گرفته نمی‌شوند و Job را شکست می‌دهند.
- فهرست کلاس‌ها دیگر با regex فقط‌ASCII فیلتر نمی‌شود: هر خط غیرخالی یک کلاس است (با `-noLogo`)؛ خطی که فاصله دارد (بنر/خطا) صریحاً شکست می‌خورد و نام غیر ASCII حفظ می‌شود.
- تست‌های جدید در `scripts/tests/test-shards.test.sh` (با Runner جعلی): پروژهٔ ناشناخته با خط تیره/اسلش، نام کلاس غیر ASCII، خط غیرمنتظره، فهرست خالی. جهش (اسکریپت قبلی) ۴ تست را شکست می‌دهد.
- شواهد محلی: ۲۶۵ کلاس، ۳ شارد، بدون تکرار و بدون افتادگی؛ shellcheck تمیز.

- اصلاح دور دوم: مسیر با پیشوند `.\` یا `./` نرمال می‌شود؛ شکست خود Runner هنگام فهرست‌کردن کلاس‌ها دیگر بلعیده نمی‌شود (فقط «بدون خط» با پیام صریح رد می‌شود)؛ تست‌های مربوط افزوده شد.
