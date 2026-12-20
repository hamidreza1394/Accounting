# تحویل وظیفه — ISSUE-1023: خطای صدور cookie و نبود Context

- **Issue:** #1023
- **تاریخ:** 2026-12-20
- **وضعیت:** Implemented / Not Verified تا پایان CI و بازبینی امنیتی.

## تغییر مستقل
ورود کاربر عادی پس از تأیید credential و سیاست لایسنس، ابتدا principal و cookie را صادر می‌کند و فقط پس از موفقیت صدور، ردیف نشست، تغییر hash قدیمی، LoginLog و audit موفق را در یک `SaveChangesAsync` ثبت می‌کند. بنابراین شکست ساخت principal یا `SignInAsync` هیچ ردیف نشست یا success audit ذخیره‌شده‌ای باقی نمی‌گذارد؛ پس از شکست خود `SaveChanges` نیز ردیف‌های معلق Detach می‌شوند. SessionValidator همچنان وجود ردیف، مالکیت کاربر، اعتبار credential، وضعیت حساب/Tenant، انقضا و ابطال را در هر درخواست کنترل می‌کند. مسیر Infrastructure بدون ردیف Session جداگانه حفظ شده است.

اگر پس از تلاش برای صدور cookie مرحله بعدی خطا دهد، Login سعی می‌کند نشست متعلق به همان user/session را با سرویس فعلی ابطال و cookie را پاک کند؛ خطای پاک‌سازی ثبت می‌شود و token درخواست لغوشده به عملیات ابطال منتقل نمی‌شود. **محدودیت:** خرابی پایگاه داده یا خطای مبهم پس از commit ممکن است مانع ابطال شود؛ در این حالت موفقیت ابطال تضمین نشده و گزارش خطا ضروری است. صدور cookie پیش از ثبت نشست همچنین به این معناست که اگر پاسخ زودتر از commit مشاهده شود، بررسی نشست تا زمان ثبت، دسترسی را رد می‌کند؛ یک cookie بدون ردیف هرگز مجوز نیست.

## آزمون‌ها
- تست ساخت cookie ناموفق حتی همراه با بازنویسی hash قدیمی: بدون session، LoginLog، success audit یا تغییر password؛ سپس SaveChanges مجدد و رد principal بدون ردیف.
- تست ترتیب موفق: در زمان صدور cookie ردیفی وجود ندارد و پس از موفقیت دقیقاً همان شناسه نشست ذخیره می‌شود.
- آزمون HTTP موجود بدون Company گسترش یافت: context تهی، رد انتخاب Company/دورهٔ واقعی متعلق به کاربر دیگر و permissions شرکت تهی.
- تست‌های موجود برای نشست ابطال‌شده/کاربر دیگر، stamp، Company و مسیر Infrastructure حفظ شده‌اند.

## محدودیت Scope
`IAccountingScopeStore` موجود فقط binding را با reference بازیابی می‌کند و منبع قابل اعتماد عضویت فعال user-to-scope یا انتخاب Context برای Individual در main کنونی ندارد. افزودن Cookie یا Context عملیاتی مثبت بر مبنای client/claim/store بدون آن رابطه ناامن است. کاربر بدون Company در API کنونی احرازشده اما بدون Company context است؛ این **Individual WorkContext نیست**. پس از در دسترس بودن Persistence نهایی، باید Session و User مجدداً بررسی، عضویت فعال همان user و Tenant از سرور resolve، binding از Store موجود بازخوانی، سپس تصمیم ماژول/Feature از `ModuleAccessPolicy` و جداگانه مجوز عملیاتی و فیلتر مالکیت داده اعمال شوند. بدون آن‌ها و تست Cross-Scope واقعی هیچ دسترسی داده نباید فعال شود.

## اجرای محلی
`dotnet` در محیط موجود نیست؛ تست‌های .NET و SQL محلی اجرا نشده‌اند. وضعیت CI باید برای SHA تغییر بررسی شود. `python3 scripts/check_static_assets.py` و `git diff --check` قبل از commit اجرا می‌شوند.

## فایل‌ها
`AuthenticationService.cs`، `Login.cshtml.cs`، `LoginAuthenticationTests.cs`، `Integration/WorkContextHttpTests.cs`، `docs/WORK_LOG.md`.

## به‌روزرسانی راستی‌آزمایی (PR #1019، پس از ادغام main)
- Build: `dotnet build Template.sln -c Release` موفق، ۰ خطا (SDK 10.0.405 در محیط موجود بود؛ جملات قبلی دربارهٔ نبود `dotnet` منسوخ‌اند).
- اجرا: کل `Template.Tests` روی EF Core InMemory: ۲۹۹۴ تست، ۰ شکست، ۴۰۴ Skip (تست‌های SQL Server بدون `FARANOU_TEST_SQLSERVER`). **SQL Server، E2E و Vendor.Host.Tests محلی اجرا نشدند** و فقط CI مرجع است؛ وضعیت همچنان `Implemented / Not Verified` تا CI سبز روی SHA نهایی.
- تست‌های افزوده‌شده در این مرحله: `IndividualEntitlementDecision_*` (۳ تست: انقضای Support در Dedicated، Feature خریداری‌نشده، Trade، شمارش منفی/بیش از سقف، Cloud، نتیجهٔ Runtime ساختگی بدون payload، Binding تهی)؛ `IndividualUserSessionHttpTests` (cookie واقعی: نشست قابل ابطال، نشست کاربر دیگر، دو نشست مستقل، جداسازی داده بدون Company، شکست ذخیرهٔ نشست با interceptor، و نبود ردیف معلق در Context پس از شکست).
- یافتهٔ بازبینی مستقل (code-reviewer و security-reviewer، Low/Medium): پس از شکست `SaveChangesAsync` ردیف‌های Added (نشست، LoginLog، audit) در Context باقی می‌ماندند و `SaveChanges` بعدی می‌توانست ذخیره‌شان کند. اصلاح: `AuthenticationService.DiscardPendingSignIn` پس از شکست آن‌ها را Detach و تغییر `user` را برمی‌گرداند؛ تست با mutation (حذف فراخوانی) شکست خورد و با اصلاح سبز شد.
- محدودیت باقی‌مانده: خطای مبهم پس از commit موفق ممکن است LoginLog/audit موفق را باقی بگذارد؛ نشست با `sign_in_failed` ابطال می‌شود ولی رویداد audit جبرانی ثبت نمی‌شود (Not Implemented).
