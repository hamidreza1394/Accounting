# تحویل وظیفه — ISSUE-1006-tpm-preflight-lockout

- **Issue:** https://github.com/hamidreza1394/Accounting/issues/1006
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-19
- **وضعیت:** اصلاح end-to-end پیاده‌سازی شده؛ منتظر CI و Review نهایی

## هدف و معیارهای پذیرش
- [x] خطای TPM از وضعیت «نصب تازه/بدون state» قابل تفکیک باشد.
- [x] شکست Anchor در اولین read، Store preflight، prepare یا extend به Consumer برسد.
- [x] پس از خطای Anchor در همان درخواست هیچ read/extend اضافی از مسیر Consumer/Applier انجام نشود.
- [x] reconciliation برای sequence/concurrency واقعی حفظ شود.
- [x] ورودی نامعتبر/امضای نامعتبر پیش از هر TPM access رد شود.
- [x] Fail-closed، ضد rollback و recovery pending state حفظ شود.
- [x] تست‌های رگرسیون اولین read، Store preflight، prepare، extend و finalize end-to-end افزوده شوند.
- [x] درخواست نامعتبر/امضای نامعتبر پیش از TPM access رد شود.
- [ ] Build و Test روی CI سبز.
- [ ] آزمون روی TPM سخت‌افزاری واقعی.

## خلاصه تغییرات
- قرارداد `IOfflineRevocationStateStore` متد `GetCurrentForApplyAsync` را با پیاده‌سازی پیش‌فرض سازگار اضافه می‌کند؛ Store مبتنی بر TPM آن را با propagation خطای Anchor پیاده می‌کند.
- `OfflineRevocationConsumer` ابتدا امضا و اعتبار payload را بررسی می‌کند، سپس state را از مسیر مخصوص Apply می‌خواند. خطای Anchor در خواندن state یا `TryApplyAsync` به کد پایدار `offline_revocation_anchor_unavailable` تبدیل می‌شود.
- `TpmAnchoredOfflineRevocationStateStore` خطای Anchor را در preflight، prepare و extend دیگر به `false` مبهم تبدیل نمی‌کند؛ خطا به Consumer منتقل می‌شود.
- `CustomerOfflineRevocationApplier` probe مستقل Anchor را حذف می‌کند. برای خطای Anchor وارد reread/reconciliation نمی‌شود؛ reread فقط برای ردهای عادی sequence/concurrency باقی است.
- ثبت تشخیصی TPM فقط RawResponse عددی و نوع خطا را نگه می‌دارد؛ هیچ Auth، payload، digest یا key material لاگ نمی‌شود.

## فایل‌های مهم تغییرکرده
- `Licensing.Contracts/OfflineRevocationConsumer.cs` — قرارداد Apply-read و propagation کد AnchorUnavailable.
- `Infrastructure/Persistence/TpmAnchoredOfflineRevocationStateStore.cs` — propagation خطای Anchor در مراحل Apply.
- `Server/Infrastructure/Licensing/CustomerOfflineRevocationApplier.cs` — حذف probe مستقل و جلوگیری از reread پس از خطای Anchor.
- `Server/Infrastructure/Licensing/Tpm2NvExtendRollbackAnchor.cs` — لاگ امن کد پاسخ TPM (از تغییر اولیه).
- `tests/Template.Tests/Integration/CustomerOfflineRevocationSqlServerTests.cs` — تست Consumer برای شکست اولین read.
- `tests/Template.Tests/Integration/CustomerOfflineRevocationApplierSqlServerTests.cs` — تست end-to-end برای شکست اولین read و شکست read دوم در Store preflight.
- `docs/WORK_LOG.md` — ثبت علت، اصلاح و محدودیت‌ها.

## تصمیم‌های فنی
- خطای Anchor از رد عادی sequence/concurrency جدا شده است؛ این جداسازی برای جلوگیری از read مجدد ضروری است.
- Default interface implementation فقط برای adapter/fakeهای موجود حفظ سازگاری می‌کند؛ Store TPM صریحاً رفتار propagate را override می‌کند.
- Verify امضا پیش از read سخت‌افزار انجام می‌شود تا درخواست نامعتبر موجب مصرف TPM authorization نشود.
- هیچ retry جدید، software fallback، تغییر DA threshold، تغییر NV index attributes، تغییر secret، Migration یا Schema اضافه نشده است.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| بررسی مسیر Consumer → Store → Applier | انجام شد | دو مسیر read failure و مسیر reconciliation بررسی شد |
| تست SQL Server: شکست اولین Anchor read | افزوده شد؛ منتظر CI | یک Read، صفر Extend، بدون state |
<!-- coderabbit-ai-generated:v1 -->

<!-- coderabbit-ai-generated-section:v1:b5a65a692c02e73e80e89a7adb7e0c1d567ca2dc2b700d6ab5e5cd9191be23f6 -->

| تست SQL Server: شکست در Store preflight / prepare | موفق پس از ادغام آخر | به‌ترتیب دو و سه Read؛ صفر Extend؛ بدون state و بدون read بعدی |
| تست SQL Server: شکست در Extend / finalize | موفق پس از ادغام آخر | Pending state برای recovery حفظ می‌شود؛ بدون read بعدی |
| تست ورودی نامعتبر | موفق پس از ادغام آخر | صفر TPM read و Extend |
| تست‌های concurrent/idempotent apply | موفق پس از ادغام آخر | رقابت sequence و تکرار یکسان پوشش داده شدند |
| Build و تست‌های متمرکز پس از ادغام آخر | موفق | Build Release با ۰ خطا و ۴۱ تست متمرکز Customer روی SQL Server 2022 بدون شکست یا Skip |

<!-- /coderabbit-ai-generated:v1 -->
<!-- coderabbit-ai-generated:v1 -->

<!-- coderabbit-ai-generated-section:v1:30507df4d8b64f12fefa8d984f9f218a81fe1399e6335a501564ca7a244b9087 -->

| Build Release از `Template.sln` پس از ادغام | موفق | ۰ خطا |
| تست قراردادها و تست‌های متمرکز Customer پس از ادغام | موفق | ۴۶۵ تست قرارداد و ۳۸ تست Customer با SQL Server 2022، بدون شکست یا Skip |
| `git diff --check` | موفق | بررسی فاصله‌ها و علامت‌های تعارض |

<!-- /coderabbit-ai-generated:v1 -->
| TPM سخت‌افزاری واقعی | اجرا نشده | نیازمند میزبان هدف و مراسم NV index |

## امنیت، داده و سازگاری
- مسیر fail-closed حفظ شده است؛ Anchor failure هرگز به نصب تازه تبدیل نمی‌شود.
<!-- coderabbit-ai-generated:v1 -->

<!-- coderabbit-ai-generated-section:v1:3a97c962c361ad712e35f0ff0bd836846d31a679f016a40afac09d05622d781e -->

- مسیر idempotency برای رقابت واقعی حفظ شده و فقط از خطای Anchor جدا شده است.
- پس از ادغام شاخه‌ها، Applier وضعیت تأییدشدهٔ Consumer را برای تشخیص snapshot تکراری یا sequence قدیمی به کار می‌برد؛ فقط رد احتمالی ناشی از رقابت در Store به خواندن مجدد نیاز دارد.
- خطای Anchor کد `offline_revocation_anchor_unavailable` و وضعیت HTTP 503 دارد. بررسی صریح تنظیمات Anchor حفظ شده و امضا پیش از خواندن TPM بررسی می‌شود.

<!-- /coderabbit-ai-generated:v1 -->
- هیچ Migration/Schema یا fallback نرم‌افزاری اضافه نشده است.
- کد پاسخ TPM و نوع خطا metadata غیرحساس‌اند؛ متن استثنا و مواد محرمانه ثبت نمی‌شوند.

## ریسک‌ها و کارهای باقی‌مانده
- علت نخستین TPM authorization failure در run `50464103369` هنوز با شواهد قطعی مشخص نشده است.
- CI روی HEAD نهایی و تست SQL Server واقعی باید سبز شود.
- مسیر TBS ویندوز و TPM سخت‌افزاری واقعی هنوز باید روی میزبان هدف بررسی شود.

## شناسه‌های Git
- Branch: `fix/1006-tpm-lockout-preflight`
- Commit: در تاریخچه شاخه؛ HEAD پس از اصلاحات نهایی باید ثبت شود.
- Pull Request: https://github.com/hamidreza1394/Accounting/pull/1007
