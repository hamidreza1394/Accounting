# تحویل وظیفه — ISSUE-UNNUMBERED-trade-d123-proforma-validity-domain

- **Issue:** UNNUMBERED (ادامهٔ #397؛ مأموریت 2026-11-29، PR-B)
- **Agent/مسئول:** Claude (Lead)؛ بازبینی مستقل: `pr-review-toolkit:code-reviewer` (فقط‌خواندنی)
- **تاریخ:** 2026-11-29
- **مبنا:** شاخهٔ PR-A (`docs/trade-status-matrix-2026-11-29`، #817، `e814c0e`)، که خود از `main@9809baf` است
- **وضعیت:** انجام‌شده؛ بازبینی مالک و CI در انتظار

## هدف و معیارهای پذیرش
- [x] Domain خالص (N-4 گزینهٔ ۱؛ بدون EF، Schema، Persistence، API یا UI) برای بندهای ۱، ۲، ۳، ۴، ۵، ۸ و ۹ D-123
- [x] TDD: ابتدا تست‌ها نوشته و قرمز شدند (۸۴ خطای کامپایل برای نوع‌های ناموجود)، بعد پیاده‌سازی شد
- [x] هیچ تصمیم باز به‌عنوان قانون فرض نشد: فهرست رویدادهای سررسید، محل `ValidUntil` (A-1)، کاهش تاریخ (A-2) و نقش تأییدکننده

## خلاصه تغییرات
| نوع | بند D-123 | رفتار |
|---|---|---|
| `TradeBusinessCalendar` | ۱ | تاریخ تجاری از زمان UTC سرور با قواعد `Asia/Tehran` (پایگاه منطقهٔ زمانی سیستم‌عامل، نه offset ثابت). زمان غیر UTC با `ArgumentException` رد می‌شود. نبود پایگاه منطقهٔ زمانی fail-closed است |
| `ProformaValidity` | ۲، ۵ | `IsExpired` و `IsCurrentByValidity` مشتق‌اند و هیچ وضعیتی ذخیره نمی‌شود |
| `ProformaOrderRegistrationEligibility` | ۳ | Proforma معتبر بدون تأیید قابل استفاده است. Proforma منقضی فقط با `TradeSecondApproval` که درخواست‌کننده‌اش همان کاربر جاری است، به‌علاوهٔ دلیل غیرخالی |
| `TradeSecondApproval` | ۳، ۴ | جفت Maker-Checker؛ تأییدکننده غیر از درخواست‌کننده |
| `ProformaValidityExtendedEvent` (تغییر) | ۴ | `ApproverUserId` الزامی است و با Actor برابر نیست. دو مقدار enum فقط به انتها اضافه شد. نوع به هیچ مسیر زمان اجرا متصل نیست |
| `CompanyIncotermPolicy` | ۸ | زیرمجموعهٔ کاتالوگ ICC 2020 به ترتیب کاتالوگ. کد ناشناخته، تکراری یا فهرست خالی رد می‌شود (بدون اصلاح بی‌صدا). `CatalogDefault` یعنی بدون محدودیت |
| `PaymentDueTerm` | ۹ | سه نوع سررسید. کد رویداد فقط از نظر قالب ASCII بررسی می‌شود. `MaxDays = 36_500` محافظ فنی است، نه حد کسب‌وکاری |

یک ارز در هر Revision (بند ۷) از قبل در `PaymentPlan` برقرار است. بررسی آن روی خطوط کالا با Aggregate آینده انجام می‌شود.

## فایل‌های مهم تغییرکرده
- `Modules/Trade/Trade.Application/Proformas/`: `TradeBusinessCalendar.cs`، `ProformaValidity.cs`، `ProformaOrderRegistrationEligibility.cs`، `TradeSecondApproval.cs`، `CompanyIncotermPolicy.cs`، `PaymentDueTerm.cs` (همه جدید) و `ProformaValidityExtendedEvent.cs` (تغییر)
- `tests/Template.Tests/`: `TradeProformaValidityTests.cs`، `TradeSecondApprovalTests.cs`، `TradeCompanyIncotermPolicyTests.cs`، `TradePaymentDueTermTests.cs` (جدید) و `TradeProformaValidityExtensionTests.cs` (تغییر)
- این handoff، `WORK_LOG.md` و `TRADE_STATUS_MATRIX.md`

## تصمیم‌های فنی
- محل قرارگیری: `Trade.Application/Proformas`، کنار `PaymentPlan` و `ProformaValidityExtendedEvent`، چون `CompanyIncotermPolicy` به کاتالوگ مرجع در Application وابسته است.
- `PaymentDueTerm.MaxDays` و `MaxEventCodeLength` محافظ‌های فنی‌اند و قابل تغییر.

## بازبینی مستقل
- **سطح:** `pr-review-toolkit:code-reviewer`، فقط‌خواندنی، روی Diff چهار Commit اول. حدود ۷۹ هزار توکن، یک رفت‌وبرگشت.
- **یافته ۱ (اطمینان ۸۵؛ اصلاح شد):** `TryEvaluate` درخواست‌کنندهٔ جاری را نمی‌گرفت. کاربر Y می‌توانست با تأییدی که requester آن X و approver آن Y بود، برای خودش ثبت‌سفارش بسازد. اکنون `requesterUserId` الزامی است و عدم تطابق با `ApprovalRequesterMismatch` رد می‌شود. دو تست اضافه شد.
- **یافته ۲ (اطمینان ۸۰؛ اصلاح شد):** `ToUpperInvariant` پیش از بررسی قالب، `ſHIPMENT` (U+017F) را به `SHIPMENT` تبدیل و قبول می‌کرد. اکنون قالب روی ورودی trim‌شده بررسی می‌شود. سه تست اضافه شد (U+017F، U+0131، U+212A).
- موارد بدون مشکل به گفتهٔ بازبین: مرز پایان روز، پایداری enum، نبود راه ساخت نمونهٔ نامعتبر، نبود float/double.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln --no-restore -c Release` | موفق | ۰ خطا. هشدارهای جدید فقط CA1707 در نام تست‌هاست، هم‌سو با قرارداد نام‌گذاری تست‌های موجود |
| `dotnet test --project tests/Template.Tests --no-build -c Release --filter-class "*Trade*"` | موفق | ۵۴۷ تست: ۵۲۱ موفق، ۰ ناموفق، ۲۶ Skip (همه SQL Server). پیش از این PR: ۴۹۱ |
| کلاس‌های جدید جداگانه | موفق | Validity ۱۷، SecondApproval ۵، IncotermPolicy ۱۰، DueTerm ۲۲، ValidityExtension ۱۸ (پس از اصلاح) |
| `dotnet test Template.sln --no-build -c Release` (کامل، پیش از اصلاح یافته‌ها) | ۲ شکست نامرتبط | ۱۸۸۴ تست: ۱۷۴۵ موفق، **۲ ناموفق**، ۱۳۷ Skip. هر دو شکست `SafeExceptionRealApplicationTests` با خطای «Relational-specific methods…» هستند؛ این شکست شناخته‌شدهٔ اجرای بدون SQL Server است (`PROJECT_STATUS.md`، ممیزی S0-4) و ربطی به Trade ندارد |
| تست SQL Server | اجرا نشد | SQL Server در دسترس نبود؛ این PR Persistence ندارد |
| ClientApp و E2E | اجرا نشد | بدون تغییر UI |
| `git diff --check` | موفق | — |

## امنیت، داده و سازگاری
- بدون Schema، Migration، API، `Server/**`، Entitlement یا Vendor.
- شناسه‌های کاربر باید از Session معتبر سمت سرور بیایند. این نوع‌ها فقط مقدار خالی، برابری یا عدم تطابق را رد می‌کنند و مجوز نقش تأییدکننده را بررسی نمی‌کنند (تصمیم باز).
- تغییر امضای `ProformaValidityExtendedEvent.TryCreate` مصرف‌کنندهٔ زمان اجرا ندارد.

## ریسک‌ها و کارهای باقی‌مانده
- Windows: شناسهٔ IANA `Asia/Tehran` در .NET روی Windows از راه ICU پشتیبانی می‌شود و `InvariantGlobalization` در پروژه فعال نیست. Job ویندوزی CI باید این را تأیید کند.
- فهرست رویدادهای کنترل‌شدهٔ سررسید، A-1، A-2 و نقش و مجوز تأییدکننده در انتظار تصمیم مالک.
- پیش‌نیاز #817 پیش‌تر در `main` ادغام شده و Base این PR همین `main` است؛ وابستگی Stacked باقی نمانده است.

## شناسه‌های Git
- Branch: `feat/trade-d123-proforma-validity-domain` (Base اولیه: `docs/trade-status-matrix-2026-11-29` یعنی PR-A؛ Base فعلی: `main`، چون #817 ادغام شده است)
- Commit / PR: در گزارش نهایی

## بازبینی نهایی 2026-11-29 (پیش از ادغام؛ مأموریت ادامهٔ توسعه)
- **یافتهٔ واقعی:** رویداد تمدید دلیل خالی را می‌پذیرفت، در حالی که تصمیم مالک (D-123 بند ۱۲) تأیید دوم و دلیل را هر دو الزامی می‌داند. اصلاح با TDD انجام شد: تست قرمز، سپس افزودن `ReasonMissing` در انتهای enum و `Reason` غیر nullable.
- **بررسی بدون ایراد:** پایان روز inclusive تهران و مرز UTC؛ رد `DateTimeKind` غیر UTC؛ Maker-Checker و تطبیق درخواست‌کننده با کاربر جاری؛ کاتالوگ ۱۱ قاعدهٔ ICC 2020؛ سه نوع `PaymentDueTerm` و رد Unicode غیر ASCII در کد رویداد. تست regression برای look-alikeهای Incoterm افزوده شد (از قبل سبز بود).
- **ریسک باقی‌مانده:** `TradeBusinessCalendar` به پایگاه منطقهٔ زمانی سیستم‌عامل (tzdata روی Linux و ICU روی Windows) وابسته است. نبود آن fail-closed است ولی شکست در `Lazy` تا پایان عمر پروسه کش می‌شود. در استقرار باید وجود `Asia/Tehran` بررسی شود.
- **باز (NeedsApproval، بدون تغییر):** فهرست رویدادهای سررسید، A-1، A-2، نقش و مجوز تأییدکنندهٔ دوم. کنترل سقف بند ۱۲: NotImplemented.
- **بازبینی:** `code-reviewer` مستقل، بدون یافتهٔ مهم.
