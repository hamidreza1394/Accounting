# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-setup-ui-alignment-2026-11-30

- **Issue:** `UNNUMBERED` (مأموریت UI/UX صفحه راه‌اندازی دیتابیس Vendor؛ شماره Issue ثبت نشده است)
- **Agent/مسئول:** Arena Agent (Senior Frontend/UI-UX)
- **تاریخ:** 2026-11-30
- **وضعیت:** انجام‌شده (به‌جز اجرای Build/dotnet که در سندباکس ممکن نبود)

## هدف و معیارهای پذیرش
- [x] تمام Labelهای یک ردیف هم‌تراز (سنجش DOM در ۵ viewport: 1920×1080، 1366×768، 1024×768، 768×1024، 390×844)
- [x] تمام Inputهای یک ردیف دقیقاً از یک ارتفاع شروع می‌شوند (سنجش DOM + Screenshot)
- [x] عرض ستون‌ها برابر (سنجش DOM)
- [x] متن راهنما باعث جابه‌جایی Input نمی‌شود (ردیف اختصاصی hint با ارتفاع رزروشدهٔ یک خط)
- [x] فاصله Label تا Input در همهٔ ستون‌ها یکسان (توکن `--field-gap`)
- [x] Padding کارت‌ها و فاصله‌ها یکپارچه (سامانهٔ فاصله‌گذاری در `:root`)
- [x] فضای خالی غیرضروری کاهش یافت (کارت عنوان، کارت‌ها، دکمه‌های تک‌خطی)
- [x] فرم در نمایشگرهای مختلف درست نمایش داده می‌شود (۵ viewport + بررسی عدم اسکرول افقی)
- [x] هویت بصری فرانو حفظ شد (رنگ‌ها، Radius، سایه، تایپوگرافی بدون تغییر سلیقه‌ای)
- [x] هیچ منطق Backend/API/نشست/Challenge/اعتبارسنجی تغییر نکرد (`setup.js` و `setup-state.mjs` دست‌نخورده)
- [x] تست‌های مرتبط موفق: `node --test` 35/35، syntax checks، `check_static_assets.py`
- [ ] Build و `dotnet test` — در سندباکس اجرا نشد (SDK و دسترسی شبکه به `builds.dotnet.microsoft.com` موجود نبود؛ تغییرات فقط HTML/CSS توکار است)

## علت ریشه‌ای ناهماهنگی تکست‌باکس‌ها
`.field` یک grid با ردیف‌های `auto` و `align-content` پیش‌فرض (`normal` = `stretch`) بود. دو فیلد یک ردیف، در ارتفاع یکسان کش می‌آمدند؛ فیلد دارای متن راهنما (۳ ردیفه) فضای اضافی را بین ۳ ردیف و فیلد بدون راهنما (۲ ردیفه) همان فضا را فقط بین ۲ ردیف تقسیم می‌کرد. نتیجه: ردیف Label در ستون دوم بلندتر، فاصله Label تا Input نابرابر و شروع Inputها در دو ارتفاع متفاوت (+۷ تا ۱۴px جابه‌جایی). متن راهنمای SQL Server با بلندکردن ستون اول، این نابرابری را آشکار می‌کرد.

## خلاصه تغییرات
- سامانهٔ یکپارچهٔ فاصله‌گذاری در `:root` (`--card-pad-*`، `--section-gap`، `--heading-gap`، `--field-gap`، `--col-gap`، `--input-h`، `--hint-line`)؛ همهٔ gap/padding صفحه از توکن‌ها.
- الگوی واحد هر فیلد: سه ردیف `label` / `control` / `hint slot` با `grid-template-rows:auto auto minmax(var(--hint-line),max-content)` و `align-content:start` — Labelها و Inputهای یک ردیم از ساختار هم‌ترازند؛ جای راهنما در همهٔ فیلدها یکسان رزرو می‌شود تا متن راهنما/پیام آتی هرگز Input را جابه‌جا نکند (بدون margin منفی/absolute/hack).
- دو ستونه‌ها: `.grid` با `repeat(2,minmax(0,1fr))` و `--col-gap` ثابت 24px؛ هر سه ردیف فرم (Server/Database، احراز هویت SQL، Runtime) از همان الگو؛ تبدیل به تک‌ستون در ≤640px برای همه به‌طور یکسان.
- کارت‌ها: padding یکنواخت `20px 24px`؛ فاصلهٔ عنوان تا محتوا `12px` در همه‌جا (status، challenge، stages، inspection)؛ کارت عنوان فشرده‌تر (`align-items:center`، badge ۴۸px).
- نوار اقدامات: از grid ستون‌های اجباری به flex با عرض محتوایی — دکمهٔ «ذخیره به‌عنوان اتصال Runtime» دیگر دو خط نمی‌شود و همهٔ دکمه‌ها یک‌خطی/۴۶px؛ در ≤900px دو‌به‌دو و ≤640px تمام‌عرض.
- بخش نشست راه‌اندازی: پیام وضعیت در ناحیهٔ مشخص با padding فشرده؛ ورود دستی کد نشست با الگوی `.field` استاندارد شد (همان ریتم label→input→hint).
- راهنمای جمع‌شونده: padding خلاصه فشرده؛ padding منطقی (`padding-inline`) برای RTL.
- RTL: ویژگی‌های منطقی در موارد نامتقارن؛ ترتیب DOM و اتصال `for`/`id` Label به Input حفظ شد؛ رفتار نشست خودکار/دستی، Challenge، دکمه‌ها و APIها بدون تغییر.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Development/StaticFiles/setup.css` — سامانهٔ فاصله‌گذاری، الگوی `.field`، یکسان‌سازی کارت‌ها، نوار اقدامات، واکنش‌گرا
- `Vendor/Vendor.Host/Development/StaticFiles/index.html` — استاندارد کردن ساختار «ورود دستی کد نشست» با `.field` (تنها تغییر ساختاری)

## تصمیم‌های فنی
- راهنما در ساختار مستقل ردیف hint (زیر Input) با ارتفاع رزروشدهٔ یک خط در تمام فیلدها — گزینهٔ اول مأموریت («فضای مشخص و یکسان برای متن راهنما در تمام فیلدها») با تضمین ثبات جایگاه Input؛ بدون Hack.
- `setup.js`/`setup-state.mjs` عمداً تغییر نکردند؛ هیچ id/name/aria مصرف‌شده در JS تغییر نکرده است.
- عرض پوسته `1120px → 1080px` برای تناسب بهتر نمایشگر بزرگ؛ تغییرات هویت بصری (رنگ/فونت/سایه) نداشتیم.
- تصمیم معماری جدیدی گرفته نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `node --input-type=module --check < setup.js` | موفق | |
| `node --check setup-state.mjs` | موفق | |
| `node --test tests/vendor-ui/setup-state.test.mjs` | موفق | 35/35 pass |
| `python3 scripts/check_static_assets.py` | موفق | PASS: no remote CDN asset references |
| سنجش DOM هم‌ترازی (Chromium 131 headless، ۵ viewport، هر سه ردیف دوستونه + حالت SQL auth) | موفق | label/input هم‌ارتفاع، عرض برابر، gap برابر، بدون اسکرول افقی |
| Screenshot قبل/بعد (۵ viewport + حالت‌های راهنما/SQL auth) | موفق | در `artifacts/vendor-setup-ui/` (خارج از Git) |
| `dotnet build Vendor.sln` | اجرا نشد | SDK در سندباکس نصب نبود؛ نصب از `builds.dotnet.microsoft.com` توسط سیاست شبکهٔ سندباکس مسدود شد. تغییرات فقط HTML/CSS توکار (EmbeddedResource) است و کد C# تغییر نکرده. |
| `dotnet test tests/Vendor.Host.Tests` | اجرا نشد | همان دلیل؛ تست‌های ماتریس HTTP این صفحه در CI روی `windows-latest` اجرا می‌شوند. |
| راستی‌آزمایی قراردادهای متنی تست‌ها روی index.html | موفق | «راه‌اندازی اولیه فرانو» موجود؛ `Read-Host`/`bootstrap-admin` موجود نیست؛ `connection-form` موجود |

## امنیت، داده و سازگاری
- بدون تغییر در منطق اتصال/احراز هویت/نشست/Challenge/antiforgery/Rate limit؛ بدون Migration؛ بدون وابستگی/CDN جدید؛ بدون رمز/راز.
- CSP و هدرهای امنیتی در سمت سرور دست‌نخورده است.

## ریسک‌ها و کارهای باقی‌مانده
- Build و تست‌های dotnet باید در CI/محیط دارای SDK اجرا شود (در سندباکس ممکن نبود).
- تست‌های Windows-only (ماتریس HTTP setup) طبق روال موجود در Job ویندوزی CI اجرا می‌شوند.
- اندازه‌گیری LCP/CLS در مرورگر واقعی عملیاتی انجام نشد («اندازه‌گیری نشد»)؛ چیدمان‌ها بدون پرش و با ارتفاع ثابت کنترل شده‌اند.

## شناسه‌های Git
- Branch: `arena/03d3b125-accounting`
- Commit: (به احترام قاعدهٔ `AGENTS.md` «بدون تأیید صریح Commit/Push نشود»، تغییرات در working tree باقی ماند)
- Pull Request: —
