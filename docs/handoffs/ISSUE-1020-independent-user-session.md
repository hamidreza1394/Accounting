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
- اجرای محلی .NET: ممکن نبود، `dotnet: command not found`؛ دانلود SDK و NuGet در شبکه مجاز این محیط نیست.
- CI و آزمون‌های جدید روی SHA این تغییر: در انتظار اجرا؛ هیچ آزمون اجرا‌نشده‌ای موفق فرض نشده است.

## ریسک و بازگشت
این اصلاح صدور cookie برای نتیجه ناقص سرویس داخلی را متوقف می‌کند؛ پاسخ کاربر خطای عمومی است. در نتیجه سالم شناسه قبلاً از ردیف ذخیره‌شده صادر می‌شد. در صورت regression، بازگشت commit همین وظیفه کافی است؛ بدون تغییر داده یا Migration. تا تأیید CI و Review، آماده ادغام نیست.
