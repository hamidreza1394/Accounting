# تحویل وظیفه — ISSUE-1020: نشست حساب مستقل از Company

- **Issue:** #1020
- **مسئول:** Arena
- **تاریخ:** 2026-12-20
- **وضعیت:** Implemented / Not Verified؛ عضویت و Context حقیقی تکمیل نشده‌اند.

## هدف و محدوده
- مسیر موجود ورود کاربر عادی از پیش برای احراز credential به Company یا FiscalPeriod نیاز ندارد. شناسه نشست آن باید فقط شناسه ردیف سروری باشد؛ صدور یک شناسه تصادفی جایگزین در صورت نتیجه ناقص حذف شد و نتیجه ناقص پیش از صدور cookie با خطا رد می‌شود.
- آزمون جدید ورود حساب عادی با دیتابیس بدون Company، عضویت Company یا FiscalPeriod، تطبیق cookie با ردیف نشست و رد نشست متعلق به کاربر دیگر/ابطال‌شده را بررسی می‌کند. آزمون نتیجه ناقص نیز اضافه شده است. این حساب آزمایشی، Scope حقیقی Provision‌شده نیست.
- مسیر Infrastructure و ارزیابی credential، لایسنس، lockout، Tenant و Company تغییری نکرده است. تغییری در Schema، Migration، Entity یا قرارداد ذخیره‌سازی صورت نگرفته است.

## محدودیت و اتصال بعدی
موفقیت احراز هویت به‌تنهایی عضویت Scope یا مجوز داده ایجاد نمی‌کند. اتصال کاربر به Scope و عضویت فعال باید از persistence نهایی و معتبر سمت سرور و نه Claim یا درخواست کلاینت resolve و در هر استفاده بازاعتبارسنجی شود. منبع عضویت مستقل و رابطه آن با `IAccountingScopeStore` در main فعلی موجود نیست؛ هیچ Store یا قرارداد احتمالی ساخته نشده است. `WorkContextService` و endpoint فعلی کماکان Company/FiscalPeriod محورند؛ ورود به Workspace حقیقی، Context مستقل، provisioning، feature authorization و تست E2E حقیقی انجام نشده است.

## فایل‌ها
- `Server/Pages/Account/Login.cshtml.cs` — رد شناسه نشست، کاربر یا stamp نامعتبر پیش از ساخت principal.
- `Server/Infrastructure/Security/AuthenticationService.cs` — توضیح صریح استقلال نشست عادی از عضویت Company.
- `tests/Template.Tests/LoginAuthenticationTests.cs` — تست نشست بدون Company و ورودی ناقص.

## آزمون
- `python3 scripts/check_static_assets.py`: موفق، خروج ۰.
- `git diff --check`: موفق.
- اجرای محلی .NET: ممکن نبود، (ادعای قدیمی: `dotnet` نبود؛ منسوخ، به بخش راستی‌آزمایی انتهایی مراجعه شود)؛ دانلود SDK و NuGet در شبکه مجاز این محیط نیست.
- CI و آزمون‌های جدید روی SHA این تغییر: در انتظار اجرا؛ هیچ آزمون اجرا‌نشده‌ای موفق فرض نشده است.

## ریسک و بازگشت
این اصلاح صدور cookie برای نتیجه ناقص سرویس داخلی را متوقف می‌کند؛ پاسخ کاربر خطای عمومی است. در نتیجه سالم شناسه قبلاً از ردیف ذخیره‌شده صادر می‌شد. در صورت regression، بازگشت commit همین وظیفه کافی است؛ بدون تغییر داده یا Migration. تا تأیید CI و Review، آماده ادغام نیست.

## به‌روزرسانی راستی‌آزمایی (PR #1019، پس از ادغام main)
- Build: `dotnet build Template.sln -c Release` موفق، ۰ خطا (SDK 10.0.405 در محیط موجود بود؛ جملات قبلی دربارهٔ نبود `dotnet` منسوخ‌اند).
- اجرا: کل `Template.Tests` روی EF Core InMemory: ۲۹۹۴ تست، ۰ شکست، ۴۰۴ Skip (تست‌های SQL Server بدون `FARANOU_TEST_SQLSERVER`). **SQL Server، E2E و Vendor.Host.Tests محلی اجرا نشدند** و فقط CI مرجع است؛ وضعیت همچنان `Implemented / Not Verified` تا CI سبز روی SHA نهایی.
- تست‌های افزوده‌شده در این مرحله: `IndividualEntitlementDecision_*` (۳ تست: انقضای Support در Dedicated، Feature خریداری‌نشده، Trade، شمارش منفی/بیش از سقف، Cloud، نتیجهٔ Runtime ساختگی بدون payload، Binding تهی)؛ `IndividualUserSessionHttpTests` (cookie واقعی: نشست قابل ابطال، نشست کاربر دیگر، دو نشست مستقل، جداسازی داده بدون Company، شکست ذخیرهٔ نشست با interceptor، و نبود ردیف معلق در Context پس از شکست).
- یافتهٔ بازبینی مستقل (code-reviewer و security-reviewer، Low/Medium): پس از شکست `SaveChangesAsync` ردیف‌های Added (نشست، LoginLog، audit) در Context باقی می‌ماندند و `SaveChanges` بعدی می‌توانست ذخیره‌شان کند. اصلاح: `AuthenticationService.DiscardPendingSignIn` پس از شکست آن‌ها را Detach و تغییر `user` را برمی‌گرداند؛ تست با mutation (حذف فراخوانی) شکست خورد و با اصلاح سبز شد.
- محدودیت باقی‌مانده: خطای مبهم پس از commit موفق ممکن است LoginLog/audit موفق را باقی بگذارد؛ نشست با `sign_in_failed` ابطال می‌شود ولی رویداد audit جبرانی ثبت نمی‌شود (Not Implemented).
