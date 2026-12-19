# تحویل وظیفه — ISSUE-1006-tpm-preflight-lockout

- **Issue:** https://github.com/hamidreza1394/Accounting/issues/1006
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-19
- **وضعیت:** اصلاح end-to-end و دو یافتهٔ تکمیلی Review پیاده‌سازی شده‌اند؛ CI روی HEAD جدید در حال اجراست

## هدف و معیارهای پذیرش
- [x] خطای TPM از وضعیت «نصب تازه/بدون state» قابل تفکیک باشد.
- [x] شکست Anchor در اولین read، Store preflight، prepare یا extend به Consumer برسد.
- [x] پس از خطای Anchor در همان درخواست هیچ read/extend اضافی از مسیر Consumer/Applier انجام نشود.
- [x] reconciliation برای sequence/concurrency واقعی حفظ شود.
- [x] ورودی نامعتبر/امضای نامعتبر پیش از هر TPM access رد شود.
- [x] تازگی Snapshot پس از انتظار برای state و پس از lock دوم Store، پیش از ایجاد Pending/Extend دوباره اعتبارسنجی شود.
- [x] Fail-closed، ضد rollback و recovery pending state حفظ شود.
- [x] Audit پذیرش در recovery Pending حفظ شود و خطای Query/Save/Commit نتواند entity تغییرکرده را در DbContext باقی بگذارد.
- [x] Audit پذیرش در recovery Pending حفظ شود و خطای Query/Save/Commit نتواند entity تغییرکرده را در DbContext باقی بگذارد.
- [x] تست‌های رگرسیون اولین read، Store preflight، prepare، extend و finalize end-to-end افزوده شوند.
- [x] درخواست نامعتبر/امضای نامعتبر پیش از TPM access رد شود.
- [ ] Build و Test روی CI سبز.
- [ ] آزمون روی TPM سخت‌افزاری واقعی.

## خلاصه تغییرات
- قرارداد `IOfflineRevocationStateStore` متد `GetCurrentForApplyAsync` را با پیاده‌سازی پیش‌فرض سازگار اضافه می‌کند؛ Store مبتنی بر TPM آن را با propagation خطای Anchor پیاده می‌کند.
- `OfflineRevocationConsumer` ابتدا امضا و اعتبار payload را بررسی می‌کند، سپس state را از مسیر مخصوص Apply می‌خواند. پس از انتظار برای SQL/TPM، اعتبار و تازگی امضا را دوباره بررسی می‌کند؛ سپس sequence را جداگانه با state تأییدشده مقایسه می‌کند تا SequenceConflictState برای replay/تعارض حفظ شود. خطای Anchor در خواندن state یا `TryApplyAsync` به کد پایدار `offline_revocation_anchor_unavailable` تبدیل می‌شود.
- `TpmAnchoredOfflineRevocationStateStore` خطای Anchor را در preflight، prepare و extend دیگر به `false` مبهم تبدیل نمی‌کند؛ خطا به Consumer منتقل می‌شود. اگر recovery یک Pending را فعال کند، رویداد OfflineRevocationSnapshotApplied در همان تراکنش SQL ثبت می‌شود. Query مربوط به Audit پیش از تغییر tracked state اجرا می‌شود و در صورت شکست Save/Commit، entityهای تغییرکرده از ChangeTracker جدا می‌شوند تا ذخیره rejection توسط Applier نتواند state پذیرفته‌شده را ناخواسته منتشر کند.
- `CustomerOfflineRevocationApplier` probe مستقل Anchor را حذف می‌کند. برای خطای Anchor وارد reread/reconciliation نمی‌شود؛ reread فقط برای ردهای عادی sequence/concurrency باقی است.
- ثبت تشخیصی TPM فقط RawResponse عددی و نوع خطا را نگه می‌دارد؛ هیچ Auth، payload، digest یا key material لاگ نمی‌شود.

## فایل‌های مهم تغییرکرده
- `Licensing.Contracts/OfflineRevocationConsumer.cs` — قرارداد Apply-read و propagation کد AnchorUnavailable.
- `Infrastructure/Persistence/TpmAnchoredOfflineRevocationStateStore.cs` — propagation خطای Anchor در مراحل Apply.
- `Server/Infrastructure/Licensing/CustomerOfflineRevocationApplier.cs` — حذف probe مستقل و جلوگیری از reread پس از خطای Anchor.
- `Server/Infrastructure/Licensing/Tpm2NvExtendRollbackAnchor.cs` — لاگ امن کد پاسخ TPM (از تغییر اولیه).
- `tests/Template.Tests/Integration/CustomerOfflineRevocationSqlServerTests.cs` — تست‌های SQL Server برای propagation خطای Anchor، recovery و انقضای Snapshot در انتظار lock دوم.
- `tests/Licensing.Contracts.Tests/OfflineRevocationConsumerTests.cs` — تست انقضای Snapshot در حین انتظار برای state و حفظ SequenceConflictState در replay.
- تست SQL Server جدید: انقضای Snapshot در read سوم (پس از state-read و lock دوم) باید بدون Extend و بدون Pending row رد شود.
- `tests/Template.Tests/Integration/CustomerOfflineRevocationApplierSqlServerTests.cs` — تست end-to-end برای شکست اولین read و شکست read دوم در Store preflight.
- `docs/WORK_LOG.md` — ثبت علت، اصلاح و محدودیت‌ها.

## تصمیم‌های فنی
- خطای Anchor از رد عادی sequence/concurrency جدا شده است؛ این جداسازی برای جلوگیری از read مجدد ضروری است.
- Default interface implementation فقط برای adapter/fakeهای موجود حفظ سازگاری می‌کند؛ Store TPM صریحاً رفتار propagate را override می‌کند.
- Verify امضا پیش از read سخت‌افزار انجام می‌شود تا درخواست نامعتبر موجب مصرف TPM authorization نشود.
- هیچ retry جدید، software fallback، تغییر DA threshold، تغییر NV index attributes، تغییر secret، Migration یا Schema اضافه نشده است.

## بررسی و آزمون
| فرمان/آزمون | وضعیت روی HEAD فعلی | توضیح |
|---|---|---|
| بررسی مسیر Consumer → Store → Applier | انجام شد | propagation خطای Anchor، حفظ sequence conflict، freshness پس از هر دو انتظار و Audit recovery بررسی شد |
| تست HTTP فعال‌سازی بدون Applier واقعی | اصلاح محیط تست؛ منتظر CI | ثبت Production حذف و پیاده‌سازی fail-closed صریحاً جایگزین شد |
| تست SQL Server: شکست اولین Anchor read | منتظر CI | یک Read، صفر Extend، بدون state |
| تست SQL Server: شکست در Store preflight / prepare | منتظر CI فعلی | به‌ترتیب دو و سه Read؛ صفر Extend؛ بدون state و بدون read بعدی |
| تست SQL Server: شکست در Extend / finalize | منتظر CI فعلی | Pending state برای recovery حفظ می‌شود؛ بدون read بعدی |
| تست ورودی نامعتبر و انقضا حین انتظار | افزوده شد؛ منتظر CI | ورودی نامعتبر صفر TPM read دارد؛ تست‌های قرارداد و SQL Server انقضا در انتظار state و lock دوم را پوشش می‌دهند |
| تست recovery Pending و Audit پذیرش | منتظر CI | رویداد Audit در همان تراکنش ثبت می‌شود؛ query پیش از mutation و detach در failure مسیر EF tracking را ایمن نگه می‌دارند |
| تست‌های concurrent/idempotent apply | منتظر CI فعلی | رقابت sequence و تکرار یکسان پوشش داده شدند |
| Build Release و تست‌های متمرکز Customer | منتظر CI فعلی | نتیجه‌های اجراهای قبلی، جایگزین اعتبارسنجی HEAD فعلی نیستند |
| `git diff --check` | منتظر بررسی نهایی | روی commit نهایی اجرا/تأیید شود |
| TPM سخت‌افزاری واقعی | اجرا نشده | نیازمند میزبان هدف و مراسم NV index |

<!-- یادداشت‌های بازبینی خودکار قبلی؛ وضعیت آن‌ها برای HEAD فعلی باید از CI و Review جدید تأیید شود. -->
<!-- coderabbit-ai-generated:v1 -->
<!-- coderabbit-ai-generated-section:v1:b5a65a692c02e73e80e89a7adb7e0c1d567ca2dc2b700d6ab5e5cd9191be23f6 -->
<!-- /coderabbit-ai-generated:v1 -->
<!-- coderabbit-ai-generated:v1 -->
<!-- coderabbit-ai-generated-section:v1:30507df4d8b64f12fefa8d984f9f218a81fe1399e6335a501564ca7a244b9087 -->
<!-- /coderabbit-ai-generated:v1 -->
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
- CI روی HEAD کد `c5db276e67d302ca101c3e3ee64a6bc66de8214c` باید سبز شود؛ تغییرات بعدی مستندات فقط وضعیت handoff را اصلاح می‌کنند.
- مسیر TBS ویندوز و TPM سخت‌افزاری واقعی هنوز باید روی میزبان هدف بررسی شود.

## اصلاحات پس از Review
- اعتبارسنجی تازگی پس از انتظار اکنون حداقل sequence برابر صفر می‌گیرد و سپس sequence با state تأییدشده به‌صورت مستقل مقایسه می‌شود؛ بنابراین تشخیص replay/sequence conflict برای Applier از بین نمی‌رود.
- Audit recovery حذف نشد؛ برای حفظ invariant ثبت پذیرش پس از توقف reread لازم است. Query قبل از ApplyPending اجرا می‌شود و در failure مربوط به Save/Commit، row و event از ChangeTracker جدا می‌شوند.
- متد GetCurrentForApplyAsync یک extension داخلی قرارداد .NET برای انتقال صریح خطای Anchor است؛ هیچ HTTP endpoint یا schema عمومی تغییر نمی‌کند. این عضو برای حفظ fail-closed بودن GetCurrentAsync عمومی و جلوگیری از اشتباه گرفتن خطای TPM با نصب تازه لازم است.

## شناسه‌های Git
- Branch: `fix/1006-tpm-lockout-preflight`
- Commit: در پایان اعتبارسنجی CI تازه‌سازی می‌شود.
- Pull Request: https://github.com/hamidreza1394/Accounting/pull/1007
