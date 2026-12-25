# غیرفعال‌سازی موقت قفل سمت مشتری (فقط Development)

**وضعیت:** موقت (D-169). مالک در 2026-12-25 ادغام در `main` را خواست. پس از تکمیل قفل Vendor باید حذف شود.

## هدف
تا تکمیل قفل سمت Vendor، مالک بتواند برنامهٔ مشتری را بدون لایسنس تست کند.

## تغییر فنی
- کلید `Licensing:RuntimeGate:DevelopmentTestBypass` (پیش‌فرض `false`). خارج از محیط `Development` برنامه با این کلید بالا نمی‌آید.
- با کلید روشن، گیت لایسنس و بررسی مجوز و فعال‌سازی ماژول‌ها عبور داده می‌شود. ورود، عضویت شرکت و مجوز نقش‌ها تغییری نکرده است.
- کلید در `Server/Properties/launchSettings.json` روشن شده است.

## روشن کردن دوبارهٔ قفل
مقدار `Licensing__RuntimeGate__DevelopmentTestBypass` را در `launchSettings.json` در هر دو profile به `false` تغییر دهید (برگشتن به `main` کافی نیست، چون کلید آنجا هم روشن است). برای تست نصب قفل روی سمت مشتری هم کلید باید خاموش باشد.

## تست
- `dotnet build Template.sln -c Release`: بدون خطا.
- `tests/Template.Tests` روی SQL Server 2022 آزمایشی: اجرا ۳۲۱۲، موفق ۳۱۸۲، ناموفق ۰، اجرانشده ۳۰.
- اجرا نشده: سایر پروژه‌های تست، تست‌های ClientApp و اجرای دستی روی Windows.

`Start-TradeDevelopment.ps1` فایل `launchSettings.json` را نمی‌خواند و متغیر محیطی پنجرهٔ جاری را ارث می‌برد. اگر آن را تنظیم کرده‌اید، پیش از تست قفل `$env:Licensing__RuntimeGate__DevelopmentTestBypass = "false"` را اجرا و برنامه را دوباره راه‌اندازی کنید.
