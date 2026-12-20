# تحویل وظیفه — ISSUE-1018: تصمیم Entitlement شخص حقیقی

- **Issue:** #1018
- **Agent/مسئول:** Arena
- **تاریخ:** 2026-12-20
- **وضعیت:** Implemented / Not Verified؛ اتصال عملیاتی Blocked

## هدف و معیارهای پذیرش
- [x] ترکیب تصمیم ماژول و Feature برای Scope حقیقی در `ModuleAccessPolicy` بدون Company یا FiscalPeriod.
- [x] رد binding ناسازگار با Tenant، Installation، Subject و Scope امضاشده و رد Feature متعلق به ماژول دیگر.
- [ ] اجرای آزمون‌های .NET و اثبات عدم Regression شرکت‌محور در CI.
- [ ] اتصال عملیاتی پس از وجود منبع معتبر مالکیت، عضویت و Provisioning؛ این تغییر مجوز ورود یا دسترسی داده نمی‌دهد.

## خلاصه و تصمیم فنی
`EvaluateIndividualEntitlement` تنها تصمیم تجاری لایسنس را از همان موتورهای موجود می‌گیرد: binding از `StoredAccountingScope`، payload از نتیجه معتبر Runtime، بررسی ماژول و سپس Feature متعلق به همان ماژول. نتیجه مجوز کاربر نیست. آزمون‌های جدید payload امضاشده، تخصیص Feature، سقف تعداد، Trade، Tenant/Subject/Installation خارجی، فلگ خاموش، تفاوت Deployment و انقضای Cloud را پوشش می‌دهند. کد Company دست‌نخورده است؛ Migration، Entity و Store جدید ساخته نشده است.

## نقطه اتصال و محدودیت امنیتی
پس از فراهم‌شدن خروجی نهایی Persistence/Provisioning، مسیر واقعی باید **در هر درخواست** کاربر و Session را اعتبارسنجی کند، عضویت فعال و مجوز عملیاتی همان Scope را از منبع سروری معتبر احراز کند، Tenant را از resolver معتبر سرور بگیرد و binding مربوط را از `IAccountingScopeStore` با رابطه تأییدشده به همان عضویت بازیابی کند. سپس نتیجه تازه `ICustomerLicenseRuntimeEvaluator` و Installation معتبر را به این تصمیم بدهد. این متد به‌تنهایی امضا، لغو، هویت، عضویت، نقش، session، activation یا جداسازی query را اجرا نمی‌کند؛ هیچ ورودی کلاینت یا Claim به‌تنهایی منبع binding یا Tenant نیست. پس از آن نیز گیت‌های عملیاتی، محافظت درخواست و فیلتر Tenant/Scope در هر داده لازم‌اند. پیاده‌سازی Store و نحوه ارتباط معتبر عضویت با آن در main حاضر وجود ندارد؛ نام Schema یا قرارداد دیگری فرض نشده و endpoint جدیدی باز نشده است. کد provisioning/activation همچنان حالت حقیقی را رد می‌کند. ورود بدون Company، WorkContext مستقل، UI و E2E پیاده‌سازی یا تأیید نشده‌اند.

## فایل‌های مهم
- `Server/Infrastructure/Access/ModuleEnforcementPolicy.cs` — تصمیم ترکیبی صرفاً برای entitlement.
- `tests/Template.Tests/CustomerScopeRuntimeCoreTests.cs` — آزمون‌های مثبت و منفی تصمیم.
- `docs/WORK_LOG.md` — ثبت شواهد.

## بررسی و آزمون
| فرمان | نتیجه واقعی |
|---|---|
| `dotnet --info` و `dotnet test tests/Template.Tests/Template.Tests.csproj --filter FullyQualifiedName~CustomerScopeRuntimeCoreTests` | اجرا نشد؛ (ادعای قدیمی: `dotnet` نبود؛ منسوخ، به بخش راستی‌آزمایی انتهایی مراجعه شود)، خروج 127. نصب‌کننده مخزن به `builds.dotnet.microsoft.com` نیاز دارد که در محیط مجاز نیست؛ NuGet نیز جزو میزبان‌های مجاز نیست. |
| `python3 scripts/check_static_assets.py` | موفق، خروج 0. |
| SQL Server / E2E / Company regression / login / WorkContext | اجرا نشده؛ این تغییر مسیر عملیاتی جدید ایجاد نمی‌کند و جایگزین این آزمون‌ها نیست. |

## امنیت و سازگاری
تغییر حالت enforcement، TPM، امضا، شرط Cloud/Dedicated یا مسیر Company ایجاد نمی‌کند. ادعای قابلیت بهره‌برداری و تأیید امنیتی ندارد. نتیجه مثبت تصمیم لایسنس بدون مجوز مستقل کاربر نباید به داده دسترسی بدهد؛ این مهم نیازمند تست Integration پس از اتصال است.

## شناسه‌های Git
- Branch: `arena/643e462b-accounting`
- Commit / PR: در تاریخچه و PR مربوط به همین Issue.

## به‌روزرسانی راستی‌آزمایی (PR #1019، پس از ادغام main)
- Build: `dotnet build Template.sln -c Release` موفق، ۰ خطا (SDK 10.0.405 در محیط موجود بود؛ جملات قبلی دربارهٔ نبود `dotnet` منسوخ‌اند).
- اجرا: کل `Template.Tests` روی EF Core InMemory: ۲۹۹۴ تست، ۰ شکست، ۴۰۴ Skip (تست‌های SQL Server بدون `FARANOU_TEST_SQLSERVER`). **SQL Server، E2E و Vendor.Host.Tests محلی اجرا نشدند** و فقط CI مرجع است؛ وضعیت همچنان `Implemented / Not Verified` تا CI سبز روی SHA نهایی.
- تست‌های افزوده‌شده در این مرحله: `IndividualEntitlementDecision_*` (۳ تست: انقضای Support در Dedicated، Feature خریداری‌نشده، Trade، شمارش منفی/بیش از سقف، Cloud، نتیجهٔ Runtime ساختگی بدون payload، Binding تهی)؛ `IndividualUserSessionHttpTests` (cookie واقعی: نشست قابل ابطال، نشست کاربر دیگر، دو نشست مستقل، جداسازی داده بدون Company، شکست ذخیرهٔ نشست با interceptor، و نبود ردیف معلق در Context پس از شکست).
- یافتهٔ بازبینی مستقل (code-reviewer و security-reviewer، Low/Medium): پس از شکست `SaveChangesAsync` ردیف‌های Added (نشست، LoginLog، audit) در Context باقی می‌ماندند و `SaveChanges` بعدی می‌توانست ذخیره‌شان کند. اصلاح: `AuthenticationService.DiscardPendingSignIn` پس از شکست آن‌ها را Detach و تغییر `user` را برمی‌گرداند؛ تست با mutation (حذف فراخوانی) شکست خورد و با اصلاح سبز شد.
- محدودیت باقی‌مانده: خطای مبهم پس از commit موفق ممکن است LoginLog/audit موفق را باقی بگذارد؛ نشست با `sign_in_failed` ابطال می‌شود ولی رویداد audit جبرانی ثبت نمی‌شود (Not Implemented).
