# تولید خودکار vendor-trust.json (D-170)

## انجام شد
Vendor کلیدهای عمومی را خودکار می‌نویسد؛ برنامهٔ مشتری (Development) و اسکریپت‌های publish آن را برمی‌دارند.

## آزمون‌ها
- اجرا و پاس: `VendorTrustFileExportTests` (۷)، `VendorTrustFileTests` (۱۵)، `publish-output.test.sh` (۴۴).
- اجرای واقعی روی Linux با SoftHSM: Vendor فایل را ساخت و برنامهٔ مشتری سه شناسهٔ کلید را بارگذاری کرد.
- اجرا نشده: امضای خودکار CNG روی Windows، `publish.ps1`، فعال‌سازی کامل با فایل امضاشده، کل `dotnet test` محلی (به CI سپرده شد).

## ریسک و باقی‌مانده
- بسته‌ای که روی سیستم توسعه ساخته شود به کلیدهای توسعه اعتماد می‌کند؛ برای مشتری واقعی کلید عملیاتی را صریح بدهید.
- Vendor و برنامهٔ مشتری باید با یک حساب کاربری اجرا شوند، وگرنه مسیر مشترک متفاوت است.

## به‌روزرسانی پیش از ادغام

- تداخل `docs/DECISIONS.md` و `docs/WORK_LOG.md` پس از ادغام #1054 رفع شد (هر دو متن حفظ شد).
- `scripts/publish.sh`: در macOS مسیر خودکار `~/Library/Application Support/Faranou` شد (همان `LocalApplicationData` در .NET) و تعریف‌نشدن `HOME` دیگر اسکریپت را متوقف نمی‌کند.
- `scripts/tests/publish-output.test.sh`: دو تست تازه؛ پیش از اصلاح ۲ شکست، پس از آن ۴۶ موفق و ۰ ناموفق (شبیه‌سازی `OSTYPE` روی Linux؛ روی macOS واقعی اجرا نشده).
