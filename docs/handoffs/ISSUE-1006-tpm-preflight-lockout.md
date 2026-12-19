# تحویل وظیفه — ISSUE-1006-tpm-preflight-lockout

- **Issue:** https://github.com/hamidreza1394/Accounting/issues/1006
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-19
- **وضعیت:** اصلاح پیاده‌سازی شده؛ منتظر CI و Review

## هدف و معیارهای پذیرش
- [x] جلوگیری از تبدیل شکست TPM در preflight به وضعیت مبهم «نصب تازه».
- [x] جلوگیری از TPM read/Extend مجدد در همان درخواست پس از شکست preflight.
- [x] حفظ fail-closed و عدم تغییر سیاست امنیتی TPM.
- [x] افزودن تست رگرسیون برای شمارش دقیق فراخوانی‌ها.
- [ ] Build و Test روی CI سبز.
- [ ] آزمون روی TPM سخت‌افزاری واقعی.

## خلاصه تغییرات
در `TryApplyAsync`، شکست TPM در فراخوانی اولیهٔ `GetCurrentCoreAsync` دیگر به‌صورت `null` تفسیر نمی‌شود. در مسیر Apply، خطای Anchor به caller منتقل و عملیات همان‌جا fail-closed متوقف می‌شود. `GetCurrentAsync` عمومی همچنان رفتار قبلی را حفظ می‌کند.

## فایل‌های مهم تغییرکرده
- `Infrastructure/Persistence/TpmAnchoredOfflineRevocationStateStore.cs` — propagation کنترل‌شدهٔ شکست Anchor در preflight و توقف Apply پیش از خواندن مجدد.
- `Server/Infrastructure/Licensing/Tpm2NvExtendRollbackAnchor.cs` — ثبت کد عددی پاسخ TPM و نوع خطای transport، بدون متن Exception یا داده حساس.
- `tests/Template.Tests/Integration/CustomerOfflineRevocationSqlServerTests.cs` — تست SQL Server برای اطمینان از یک Read، صفر Extend و عدم ایجاد Pending row پس از خطای preflight.
- `docs/WORK_LOG.md` — ثبت یافته و محدودیت‌ها.

## تصمیم‌های فنی
- هیچ retry جدیدی اضافه نشد.
- Adapter فقط `TpmException.RawResponse` را به‌صورت کد hex و operation name ثبت می‌کند؛ Exception message، Authorization، command bytes، NV data و digest ثبت نمی‌شوند.
- هیچ تغییری در DA threshold، TPM policy، NV index attributes، `NO_DA`، secrets، Migration، Schema یا API انجام نشد.
- علت نخستین TPM authorization failure هنوز اثبات نشده است؛ این PR فقط amplification داخلی شکست را حذف می‌کند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| بررسی run `50464103369` و لاگ Job `e2e` | انجام شد | Apply با 503 و `offline_revocation_state_unavailable` شکست خورد؛ TPM در diagnostics پس از شکست `inLockout=1` بود |
| `dotnet build` | اجرا نشده | محیط فعلی به checkout/SDK اجرایی مخزن متصل نیست |
| کد پاسخ TPM در Log | پیاده‌سازی شد؛ منتظر CI | فقط RawResponse عددی و نوع transport؛ هنوز روی شکست واقعی بعدی مشاهده نشده است |
| تست SQL Server جدید | منتظر CI | تست صریحاً SQL Server لازم دارد |
| تست TPM سخت‌افزاری | اجرا نشده | نیازمند میزبان TPM واقعی و اجرای امن مراسم NV index |
| `git diff --check` | اجرا نشده | تغییرات از GitHub Contents API ثبت شده‌اند؛ CI و Review باید diff را بررسی کنند |

## امنیت، داده و سازگاری
- رفتار fail-closed حفظ شده است.
- هیچ داده حساس، Authorization، کلید، digest یا payload جدیدی Log نمی‌شود.
- بدون Migration و تغییر Schema/API.

<!-- coderabbit-ai-generated:v1 -->

<!-- coderabbit-ai-generated-section:v1:dbd978e228c7e51834f159b13359abdd8d1784366faff47c5b3970cebbe2d5e8 -->

## پیگیری بازبینی

- `GetCurrentForApplyAsync` شکست Anchor را از وضعیت نصب تازه جدا می‌کند. مصرف‌کننده پس از شکست خواندن اولیه یا preflight، نتیجهٔ `offline_revocation_anchor_unavailable` را برمی‌گرداند.
- Applier پس از دریافت این نتیجه، بدون خواندن مجدد Anchor، همان خطای API قبلی (`offline_revocation_state_unavailable`) را برمی‌گرداند. خواندن مجدد برای رقابت عادی sequence همچنان برقرار است.
- تست‌های SQL Server شکست خواندن اولیه و preflight و توقف Applier را پوشش می‌دهند. برای شکست در نخستین خواندن مصرف‌کننده، شرط دقیقاً یک Read، صفر Extend و نبود ردیف Pending حفظ شده است.

## ریسک‌ها و کارهای باقی‌مانده

<!-- /coderabbit-ai-generated:v1 -->
- علت اولین TPM authorization failure هنوز مشخص نیست؛ برای تشخیص دقیق‌تر باید کد پاسخ TPM در صورت پشتیبانی امن از TpmException ثبت/آزمایش شود.
- باید تست رگرسیون روی SQL Server در CI سبز شود.
- مسیر واقعی `/dev/tpmrm0` و TBS ویندوز باید روی سخت‌افزار/محیط واقعی بررسی شوند.

## شناسه‌های Git
- Branch: `fix/1006-tpm-lockout-preflight`
- Commitها: در تاریخچه Branch
- Pull Request: در انتظار ایجاد
