# تحویل وظیفه — ISSUE-768-vendor-local-test-helper

- **Issue:** [#768](https://github.com/hamidreza1394/Accounting/issues/768)
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-02
- **وضعیت:** Implemented؛ CI روی commit اصلاحی در انتظار

## هدف و معیارهای پذیرش
- [x] اجرای تست محلی Vendor با محیط Development، Connection String placeholder بدون Password و مسیر موقت Data Protection خارج از repo.
- [x] پشتیبانی واقعی از `--no-build` بدون restore/build.
- [x] پاک‌سازی مسیر موقت پس از اجرای موفق و ناموفق.
- [x] حفظ exit code شکست فرمان dotnet.
- [ ] تأیید CI پس از commit اصلاحی.

## خلاصه تغییرات
- تست shell با fake dotnet اکنون سه سناریو را پوشش می‌دهد: اجرای `--no-build`، اجرای پیش‌فرض restore/build/test و شکست test با exit code مشخص.
- سناریوی شکست بررسی می‌کند که exit code به caller برگردد و مسیر موقت Data Protection با EXIT trap پاک شود.

## فایل‌های مهم تغییرکرده
- `scripts/tests/vendor-tests-script.test.sh` — regression برای failure cleanup و exit code.
- `docs/TESTING.md` — قرارداد تست failure cleanup.
- `docs/INDEX.md` — فهرست handoff.
- `docs/WORK_LOG.md` — ثبت مرحله.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ cleanup با EXIT trap موجود حفظ شد.
- هیچ credential، password، connection string واقعی، Customer DB یا Migration تغییر نکرد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `bash scripts/tests/vendor-tests-script.test.sh` | در انتظار CI | تست shell جدید در .NET CI اجرا می‌شود. |
| ShellCheck و `bash -n` | در انتظار CI | روی script و test script. |
| Build/Test .NET | اجرا نشده در این مرحله | تغییر فقط shell regression و مستندات است. |

## امنیت، داده و سازگاری
- fake dotnet فقط exit code کنترل‌شده برمی‌گرداند؛ هیچ secret واقعی وارد test نمی‌شود.
- مسیر Data Protection موقت خارج از repo و در هر دو مسیر success/failure پاک می‌شود.
- هیچ تغییر Customer-side، Schema یا Migration انجام نشده است.

## ریسک‌ها و کارهای باقی‌مانده
- نتیجهٔ CI روی HEAD نهایی باید بررسی شود.
- اجرای عملی Vendor روی Windows/SQL Server همچنان جداگانه طبق Issue #768 لازم است.

## شناسه‌های Git
- **Branch:** `fix/vendor-test-script-shellcheck`
- **Commit:** پس از ثبت commit درج می‌شود.
- **Pull Request:** [#868](https://github.com/hamidreza1394/Accounting/pull/868)
