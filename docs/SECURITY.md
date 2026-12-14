# چک‌لیست امنیت

## یافته‌های مهم در نسخه ورودی

> **بازبینی 2026-10-21:** این بخش و «الزامات» وضعیت تاریخی نسخه ورودی را ثبت می‌کنند؛ وضعیت فعلی در بخش «وضعیت فعلی و شکاف‌ها (2026-10-21)» انتهای این سند است. هیچ ادعای امنیتی مطلق نمی‌شود.
- MasterPassword به شکل SHA-256 Base64 در appsettings ذخیره شده بود؛ مقدار قبلی با یک رمز ضعیف/قابل حدس مرتبط بود. مقدار از تنظیمات tracked حذف شده است.
- نام کاربری و برخی Claims در Login به‌صورت hardcode نوشته شده بودند؛ نام کاربری اکنون از تنظیمات می‌آید، اما سازوکار رمز عبور همچنان legacy است.
- یک حساب مدیر با ایمیل/شماره تلفن و رمز عبور آزمایشی در EF Core `HasData` تعریف شده بود؛ این Seed ثابت حذف شد تا حساب پیش‌فرض و اطلاعات شخصی نمونه ساخته نشوند.
- کلیدهای Activation در تنظیمات tracked بودند؛ مقادیر حذف شده‌اند. (به‌روزرسانی: Middleware Activation اکنون کد مرده است و به Pipeline متصل نیست — D-028.)
- مسیر Google OAuth در صفحه ورود هست ولی Handler ثبت نشده (AUD-2026-10-21-02)؛ Client Secret واقعی نباید در مخزن ذخیره شود.
- خطای عمومی سفارشی موجود ممکن است Exception را ببلعد؛ logging و correlation ID در فاز ۱ implement شد و در فاز ۲ (`docs/ERROR_HANDLING.md`) طبقه‌بندی ساختاری، وضعیت وابسته به کد و حفاظت پاسخ آغازشده/هدر stale تکمیل شد.

## اصلاحات امنیتی این بازبینی
- مقصد `ReturnUrl` پس از ورود با `Url.IsLocalUrl` بررسی می‌شود؛ URL خارجی به صفحه اصلی هدایت می‌شود تا Open Redirect جلوگیری شود.
- Cookie احراز هویت HttpOnly و SameSite=Lax است؛ در Production فقط روی HTTPS ارسال می‌شود و عمر 30 دقیقه‌ای با Sliding Expiration دارد. این تغییرها جایگزین سیستم هویت استاندارد و تست امنیتی نیستند.

## الزامات
- پیش از Production، احراز هویت سفارشی با ASP.NET Core Identity یا `IPasswordHasher<TUser>` جایگزین شود؛ SHA-256 خام برای رمز عبور مناسب نیست.
- اصل حداقل دسترسی (Least Privilege)، دفاع در عمق (Defense in Depth) و deny-by-default رعایت شود.
- برای صفحات تغییر‌دهنده داده، Anti-forgery فعال و بررسی شود.
- Cookies: `HttpOnly`, `Secure`, `SameSite` و زمان انقضای مناسب.
- کنترل مجوز سمت سرور انجام شود؛ پنهان‌کردن دکمه UI کنترل امنیت نیست.
- اعتبارسنجی ورودی سمت سرور، encoding خروجی، Query پارامتری و جلوگیری از XSS/SQL Injection.
- محدودسازی تلاش ورود، خطای عمومی login و عدم افشای وجود حساب.
- اسرار فقط در User Secrets (توسعه) یا Secret Store/Environment (استقرار) باشند؛ اگر مقدار واقعی قبلاً commit شده، آن را افشاشده فرض و Rotate کن.
- Dependabot/NuGet audit و اسکن Secretها در CI فعال شوند.
- خطاهای تولیدی نباید Stack Trace یا داده حساس به کاربر نشان دهند.

## تنظیم حساب زیرساختی (Master)

`ApplicationSettings:MasterPassword` یک **اعتبارنامه هش‌شده** است، نه رمز خام؛ کد آن را با هش‌کننده پروژه بررسی می‌کند (به بخش «احراز هویت صفحه ورود — Issue #30» پایین‌تر مراجعه کنید).

روش توصیه‌شده تولید مقدار جدید:

```csharp
// یک‌بار در محیط توسعه/استقرار اجرا و خروجی را در User Secrets یا Secret Store قرار دهید
new Infrastructure.Security.PasswordHashService().Hash("<password>")
```

```bash
dotnet user-secrets init --project Server/Server.csproj
dotnet user-secrets set "ApplicationSettings:MasterUsername" "your-local-user" --project Server/Server.csproj
dotnet user-secrets set "ApplicationSettings:MasterPassword" "<credential produced by PasswordHashService.Hash>" --project Server/Server.csproj
```

- روش توصیه‌شده `Microsoft.AspNetCore.Identity.PasswordHasher<T>` است: PBKDF2، salt یکتا برای هر مقدار، قالب نسخه‌دار.
- پذیرش قالب قدیمی `Base64(SHA-256)` فقط برای **سازگاری و مهاجرت تدریجی** است؛ برای مقدار جدید از آن استفاده نکن.
- رمز خام را هرگز به‌عنوان `MasterPassword` در `appsettings.json`، User Secrets یا Environment قرار نده؛ مقدار تنظیمات به‌عنوان هش بررسی می‌شود و ورود با رمز خام ناموفق خواهد بود.
- اگر مقدار پیکربندی‌شده هنوز قالب قدیمی داشته باشد، در هر ورود موفق یک `LogWarning` بدون مقدار در Log ثبت می‌شود؛ آن را با مقدار جدید جایگزین کن.
- رمز خام، هش و مقدار تنظیمات هرگز در Log نوشته نمی‌شوند.

## OWASP Top 10 و DevSecOps
هر PR باید اثر تغییر بر Access Control، Cryptographic Failures، Injection، Insecure Design، Security Misconfiguration، Vulnerable Components، Authentication Failures، Integrity Failures، Logging/Monitoring و SSRF را بررسی کند. امنیت بخشی از چرخه توسعه و CI است، نه بررسی انتهایی.


## امنیت راه‌اندازی اولیه دیتابیس — Issue #22 (بازطراحی 2026-10-23)

> جزئیات و ماتریس رفتار: [`DATABASE_SETUP.md`](DATABASE_SETUP.md)؛ تصمیم D-036 (`NeedsApproval`). `Implemented` در شاخه `feature/database-setup-redesign` (ادغام‌نشده). بازبینی مستقل امنیتی (opus) در دو دور: بدون Critical/High/Medium پس از اصلاح؛ یافته‌های F1 و F2 (Medium) و N1..N3 (Low) اصلاح شدند. رفتار Windows (DPAPI/Service/IIS/UNC/`HardenWindowsAcl`) اجرا نشده.

- صفحه تنظیمات فقط وقتی در دسترس است که Connection String از Configuration یا فایل محلی قابل استفاده نباشد. حالت‌ها: Configured / Setup / Blocked؛ فایل موجودِ ناخوانا (`Corrupt`، `Undecryptable`، `LegacyUnreadable`) هرگز صفحه ساده first-run نمی‌دهد و جایگزینی آن کد راه‌اندازی **و** تیک تأیید می‌خواهد و فایل قبلی ابتدا در `backups/` کپی می‌شود. در `AccessDenied` و `UnsupportedVersion` (Blocked) فرم ارائه نمی‌شود و POST جعلی چیزی را تغییر نمی‌دهد.
- دسترسی اولیه با کد تصادفی یک‌بارمصرف (`setup-token.txt` در پوشه تنظیمات، خارج از مخزن) کنترل می‌شود؛ مقایسه با `CryptographicOperations.FixedTimeEquals`؛ در Log نمی‌آید و پس از ذخیره موفق حذف می‌شود. اپراتور آن را فقط روی میزبان برنامه بخواند.
- Connection String کامل با ASP.NET Core Data Protection محافظت می‌شود (`ApplicationName=Farano`، Purpose `Farano.DatabaseConnectionSettings.v2`، حلقه کلید تازه). در Windows کلیدها با DPAPI (پیش‌فرض: وابسته به حساب کاربر جاری) محافظت می‌شوند؛ در Unix مجوز پوشه `700` و فایل `600`. در Windows `HardenWindowsAcl` وراثت را قطع و FullControl را فقط به کاربر جاری، SYSTEM و Administrators می‌دهد (هرگز استثنا پرتاب نمی‌کند؛ شکست = هشدار `WindowsAclNotApplied`)؛ **این کد روی Windows اجرا نشده (فقط کامپایل شده)**. UNC بدون هشدار در کد پذیرفته می‌شود و ACL آن با اپراتور است. حلقه کلید در Linux در حالت rest رمز نیست و با مجوز `700` محافظت می‌شود.
- محل ذخیره: `Farano:Settings:Directory` یا `LocalApplicationData/Farano/Settings`؛ مسیر سفارشی باید absolute و بیرون پوشه برنامه باشد و هرگز به پوشه برنامه fallback نمی‌شود. ProgramData و DPAPI سطح ماشین رد شدند (D-036).
- نام دیتابیس با فهرست مجاز (حرف/رقم/`_`/`-`/نقطه و فاصله میانی؛ حداکثر ۱۲۳ نویسه؛ ZWNJ و سایر نویسه‌های `Cf` رد) و نرمال‌سازی NFKC برای نام سیستمی بررسی می‌شود و مرجع نهایی `DB_ID` سمت سرور است (۱ تا ۴ ← `SystemDatabaseNotAllowed`): نام هم‌ریخت مثل «ｍａｓｔｅｒ» پیش‌تر می‌توانست دور بزند (یافته F1، با آزمایش تأیید شد، اصلاح شد). فهرست مجاز چون نام فایل‌های `.mdf/_log.ldf` از نام ساخته می‌شود لازم است.
- راه‌اندازی یک‌بارمصرف است: پس از مصرف کد یا تغییر وضعیت فایل‌ها `AlreadyConfigured`؛ `Save` هم زیر قفل وضعیت را دوباره می‌سنجد؛ کد راه‌اندازی بازتاب داده نمی‌شود؛ تنظیم‌شدن مسیر پوشه با مقایسه روی مسیر واقعی (لینک‌ها) و ممنوعیت پوشه برنامه، ریشه محتوا و `WebRoot`.
- **ملاحظه SSRF:** دارنده کد راه‌اندازی می‌تواند اتصال خروجی به سرور/پورت دلخواه را از میزبان آزمایش کند. محدودیت نرخ برای حدس کد وجود ندارد (کد ۱۹۲ بیتی). صفحه در حالت Setup/Blocked مسیرهای پوشه سرور را به هر کسی که به صفحه می‌رسد نشان می‌دهد (پیگیری، `NeedsApproval`). صفحه را فقط روی شبکه مورد اعتماد بگذارید.
- فرمان `--settings` را با همان حساب سرویس اجرا کنید؛ `status` ممکن است با چرخش کلید در `keys/` بنویسد.
- فایل قدیمی `TarazAva` فقط‌خواندنی است و هرگز حذف یا تغییر نمی‌شود؛ دیتابیس هرگز `DROP` نمی‌شود؛ فایل‌های `.mdf/.ldf` را برنامه نمی‌سازد/جابه‌جا نمی‌کند.
- از مسیر تنظیمات و `keys/` نسخه پشتیبان امن بگیرید؛ بدون کلید ciphertext قابل بازیابی نیست. دسترسی پوشه فقط برای حساب سرویس/کاربر مجاز باشد.
- در شبکه‌های غیرقابل‌اعتماد، صفحه راه‌اندازی را فقط پشت HTTPS منتشر کنید. کد یک‌بارمصرف جایگزین TLS یا کنترل دسترسی میزبان نیست.
- `TrustServerCertificate`: اتصال همیشه `Encrypt=Mandatory` است؛ این گزینه فقط **اعتبارسنجی گواهی سرور را خاموش می‌کند** و در برابر MITM آسیب‌پذیر است؛ فقط برای سرور محلی/آزمایشی، در تولید گواهی معتبر.
- خطاها فقط با کد خطا، مرحله و شناسه پیگیری (۱۲ hex) نمایش داده و Log می‌شوند؛ Connection String، نام کاربری و رمز در پیام و Log نیستند (`DatabaseSetupRequest.ToString()` و `DatabaseSettingsLoadResult.ToString()` مقدار حساس چاپ نمی‌کنند). فرمان `--settings status` هرگز Connection String چاپ نمی‌کند.
- **ریسک باقی‌مانده:** برنامه تنظیم سراسری `AddDataProtection` ندارد؛ Cookie ورود و Anti-forgery از حلقه کلید پیش‌فرض فریمورک استفاده می‌کنند (پیگیری جداگانه؛ `docs/DEPLOYMENT.md` بخش ۵). نام Farano/Faranou در این جریان `NeedsApproval` است (`DATABASE_SETUP.md` بخش ۱).

## احراز هویت صفحه ورود — Issue #30

- رمز عبور کاربران اکنون با `Microsoft.AspNetCore.Identity.PasswordHasher<T>` (PBKDF2، salt یکتا برای هر رمز، قالب نسخه‌دار) هش می‌شود. هش قدیمی `Base64(SHA-256)` دیگر تولید نمی‌شود.
- سازگاری: هش قدیمی هنوز پذیرفته می‌شود و پس از نخستین ورود موفق در همان رکورد با هش استاندارد جایگزین می‌شود (`SuccessRehashNeeded`). حساب‌هایی که هرگز وارد نشوند هش قدیمی خود را نگه می‌دارند؛ پیش از Production باید یا وارد شوند یا رمزشان بازنشانی شود.
- مقدار هش نامعتبر/بریده در ستون، ورود را با شکست مواجه می‌کند (نه `FormatException`).
- برای نام کاربری ناموجود، همان هزینه محاسباتی بررسی رمز انجام می‌شود تا زمان پاسخ وجود حساب را افشا نکند. حساب‌هایی که هنوز هش قدیمی دارند نیز همین هزینه را می‌پردازند: پس از مقایسه ثابت‌زمانی SHA-256، یک بررسی ساختگی با هش‌کننده فعلی (PBKDF2) اجرا می‌شود که نتیجه‌اش نادیده گرفته می‌شود و برای رمز درست و نادرست یکسان اجرا می‌گردد. هدف، کاهش اختلاف آشکار هزینه دو مسیر است، نه برابری کامل زمان پاسخ؛ اختلاف‌های جزئی در حد نویز باقی می‌ماند و هیچ تضمین ریاضی برای یکسان‌بودن زمان دو مسیر وجود ندارد.
- حساب زیرساختی (`ApplicationSettings:MasterPassword`) هم قالب جدید و هم قالب قدیمی را می‌پذیرد؛ روش تولید مقدار جدید و قواعد آن در بخش «تنظیم حساب زیرساختی (Master)» در بالای همین سند آمده است. اگر مقدار قدیمی پیکربندی شده باشد، در هر ورود موفق یک هشدار (بدون مقدار) در Log ثبت می‌شود.
- ستون `Users.Password` به `varchar(255)` بزرگ شده است (Migration `WidenUserPasswordHash`)؛ Migration داده‌ای را تغییر نمی‌دهد.
- جریان ورود: Post/Redirect/Get، پیام عمومی برای اعتبارنامه اشتباه، پیام اختصاصی غیرفعال/قفل، حذف رمز از `ModelState` پیش از رندر پاسخ، و هدایت به `ReturnUrl` محلی یا مقصد ثابت و محلی بر اساس نوع حساب (`/app/` یا `/`)؛ `ReturnUrl` به صفحات `/Account/Login*` نادیده گرفته می‌شود و `/Account/LoginSuccess` فقط با `[Authorize]` به همان مقصد Redirect می‌کند. مقصد هیچ دسترسی داده‌ای نمی‌دهد: شرکت و دوره را سرور هنگام `POST /api/v1/context` دوباره اعتبارسنجی می‌کند.
- `ReturnUrl` فقط با `Url.IsLocalUrl` پذیرفته می‌شود؛ در غیر این صورت مقصد موقت.


## API و جداسازی شرکت‌ها — 2026-10-20
- API نسخه 1 فقط با Cookie احراز هویت (HttpOnly، SameSite=Lax، Secure در Production) کار می‌کند؛ توکنی در JavaScript یا `localStorage` نیست و CORS فعال نیست (D-012).
- درخواست تغییردهنده API (فعلاً `POST /api/v1/session/logout`) بدون هدر معتبر `X-XSRF-TOKEN` رد می‌شود (400). خروج صفحات Razor هم فقط با POST و Anti-forgery است؛ پیوند GET دیگر نشست را پایان نمی‌دهد.
- دسترسی به شرکت فقط از عضویت فعال در دیتابیس (کاربر فعال + عضویت فعال + شرکت فعال + نقش فعال همان شرکت) تعیین می‌شود و در هر درخواست دوباره بررسی می‌شود؛ Claim یا پارامتر کلاینت مبنای دسترسی نیست (D-013). شرکت غیرمجاز و ناموجود پاسخ یکسان 404 دارند.
- پاسخ‌های API `Cache-Control: no-store` دارند. خطای غیرمنتظره با جزئیات فقط در Log سرور ثبت و به کاربر پیام عمومی داده می‌شود.
- جلسه‌هایی که پیش از این تغییر صادر شده‌اند Claim شناسه کاربر ندارند؛ API برای آن‌ها 401 برمی‌گرداند و کاربر باید دوباره وارد شود. داشبورد Razor برای سازگاری، شناسه را از نام کاربری پیدا می‌کند.
- **باقی‌مانده (تاریخی؛ ۲۰۲۶-۱۰-۲۰):** این فهرست منسوخ است — CSP، اعتبارسنجی مجدد نشست و Rate Limiting در بازبینی‌های بعدی همین سند انجام شده‌اند (D-014، D-015)؛ فقط OpenAPI باقی است.


## بازبینی امنیتی پس از PR #38 — 2026-10-20
### اعتبارسنجی مجدد نشست (D-014)
- هر درخواست احرازشده حساب را بررسی می‌کند: حساب حذف‌شده یا غیرفعال، یا رمز/هش تغییرکرده، نشست را در همان درخواست پایان می‌دهد (صفحات به ورود هدایت می‌شوند، API پاسخ 401 می‌دهد). این شامل نشست‌های Razor و «مرا به خاطر بسپار» هم هست.
- نشست‌های قدیمی بدون Claim `CredentialStamp` یک‌بار باطل می‌شوند.

### CSP و هدرهای امنیتی (D-015)
| مسیر | سیاست |
|---|---|
| `/app/*` | اجباری: `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'` |
| `/api/*` | اجباری: `default-src 'none'; frame-ancestors 'none'` |
| صفحات Razor | اجباری: `object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'` + سیاست سخت‌گیرانه به‌صورت Report-Only |

همه پاسخ‌ها: `X-Content-Type-Options: nosniff`، `Referrer-Policy: strict-origin-when-cross-origin`، `Permissions-Policy` محدود، `Cross-Origin-Opener-Policy: same-origin`. کلاینت React در Chromium زیر سیاست اجباری بدون هیچ خطای CSP اجرا شد.

**موارد inline مانع اجبار CSP در Razor:** اسکریپت inline در `Pages/Shared/PartialViews/_DisplayToastMessages.cshtml` (همه صفحات دارای Toast)، `Pages/DatabaseSetup.cshtml`، `Pages/Admin/MenuItems/Create|Update.cshtml`، `Pages/Admin/PageManager/Delete.cshtml`؛ `<style>` inline در `DatabaseSetup`، `MenuItems/Create|Update` و `Account/LoginSuccess.cshtml`؛ Event handler inline (`onclick`/...) در `MenuItems/Create|Update` و `PageManager/Delete`؛ چند `style="..."`. TinyMCE در صفحات مدیریت هم پیش از اجبار باید بررسی شود.

### Rate Limiting
| سیاست | محدوده | پیش‌فرض (`RateLimiting` در appsettings) |
|---|---|---|
| `api` | همه `/api/v1`، به ازای کاربر (یا آدرس برای ناشناس) | 300 درخواست در 60 ثانیه |
| `api-sensitive` | `antiforgery/token`، `session/logout` و چهار endpoint خواندن اطلاعات هویتی مدیر/شرکت/اعضای نقش (Issue #522) | 30 در 60 ثانیه |
| `login` | فقط POST فرم ورود، به ازای آدرس کلاینت (GET محدود نمی‌شود) | 20 در 60 ثانیه |

چهار endpoint خواندن اطلاعات هویتی (`GET /admin/users`، `GET /admin/users/{userId}`، `GET /companies/{companyId}/users` و `GET /admin/companies/{companyId}/roles/{roleId}/members`) سیاست endpoint-level `api-sensitive` را به‌جای سیاست گروهی `api` اعمال می‌کنند؛ طبق رفتار ASP.NET Core، policy اختصاصی endpoint جایگزین policy گروهی می‌شود. در پیکربندی فعلی `GlobalLimiter` تعریف نشده است؛ بنابراین این مسیرها با حد حساس ۳۰ درخواست در ۶۰ ثانیه محدود می‌شوند، نه با جمع دو حد. مجوزدهی، DTO، فیلتر، صفحه‌بندی و `no-store` تغییر نمی‌کند. تست metadata، policy مؤثر هر مسیر را بررسی می‌کند (Issue #522) و تست رفتاری Integration (`SensitiveReadRateLimitBehaviorTests`) رفتار واقعی Pipeline را اثبات می‌کند: 429 با `Retry-After` و `no-store` و بدنه عمومی بدون افشای حساب، اشتراک پارتیشن یک کاربر بین هر چهار مسیر (تغییر Query، Route یا endpoint بودن بودجه اضافی نمی‌دهد)، بی‌اثر بودن محدودیت برای کاربر دیگر و برای endpoint غیرحساس، و throttling جداگانه درخواست‌های ناشناس روی پارتیشن آدرس (Issue #444، مأموریت ۲).

پاسخ رد: 429 با `Retry-After` (برای API به‌صورت `application/problem+json`). این محدودیت مکمل قفل موقت ۵ تلاش ناموفق در ۱۵ دقیقه به ازای نام کاربری است. **محدودیت:** پشت Reverse Proxy تا پیکربندی ForwardedHeaders، همه کاربران پشت Proxy یک پارتیشن آدرس مشترک دارند.

### خطاهای API
خطای غیرمنتظره در API (حتی پیش از Endpoint Filter، مثلاً هنگام ساخت سرویس) فقط Log می‌شود و پاسخ عمومی `application/problem+json` بدون متن Exception، Connection String یا Stack Trace برمی‌گردد (تست Integration).

فاز ۳ (فرانت‌اند): صفحات مشتری (pre-sign-in و first activation) یک ماژول مشترک `ClientApp/src/api/errorContract.ts` دارند که تنها جايي است که بدنهٔ پاسخ خطا خوانده و ترجمه می‌شود؛ ۵xx فقط با کد پایدار snake_case و هیچ متن خام سرور نمایش داده نمی‌شود، ۴xx فقط کد پایدار + شناسهٔ پیگیری (۳۲ hex) + `isRetryable` + متن فارسی سرور مجاز است، شکست اتصال همیشه به پیام فارسی معمولی ترجمه می‌شود، و این ماژول هیچ تصمیم امنیتی/احراز هویت نگرفته است (جزئیات در `docs/ERROR_HANDLING.md`). شناسهٔ پیگیری صرفاً برای پشتیبانی نمایش داده می‌شود و دادهٔ محرمانه‌ای هم نیست.

### هش‌های SHA-256 قدیمی — برنامه حذف
- هش جدید: `PasswordHasher<T>` نسخه V3 (PBKDF2-HMAC-SHA512، salt تصادفی ۱۲۸ بیتی برای هر رمز، 100,000 تکرار در .NET 10).
- هش قدیمی (`Base64(SHA-256)`، دقیقاً ۴۴ نویسه) فقط در ورود موفق پذیرفته و همان لحظه به V3 ارتقا داده می‌شود؛ ارتقا مهر نشست را عوض می‌کند و نشست‌های دیگر همان حساب را باطل می‌کند.
- شمارش حساب‌های باقی‌مانده: `SELECT COUNT(*) FROM Users WHERE LEN(Password) = 44;`
- **برنامه پیشنهادی:** (۱) از تاریخ استقرار این نسخه، ۹۰ روز فرصت ورود؛ (۲) سپس برای حساب‌های باقی‌مانده رمز تصادفی غیرقابل‌استفاده تنظیم و بازنشانی رمز توسط مدیر الزامی شود؛ (۳) پس از صفرشدن شمارش، پذیرش قالب قدیمی از `PasswordHashService.Verify` حذف شود. حساب زیرساختی (`MasterPassword`) باید همین حالا با مقدار تولیدشده توسط `PasswordHashService.Hash` جایگزین شود. این مراحل نیاز به تصمیم مسئول دارد و اجرا نشده است.


## پیگیری آمادگی Production — 2026-10-20
- **Proxy و میزبان (D-017):** اعتماد فقط به Proxyهای فهرست‌شده؛ پیش‌فرض هیچ. `X-Forwarded-Host` پذیرفته نمی‌شود. برای `AllowedHosts=*` هشدار شروع برنامه ثبت می‌شود. جزئیات: `docs/DEPLOYMENT.md`.
- **CSP (D-018):** inlineهای این صفحات منتقل شدند: `_DisplayToastMessages`، `DatabaseSetup`، `Admin/MenuItems/Create|Update`، `Admin/PageManager/Delete`، `Account/LoginSuccess`، `Account/Login`، `_DisplayPictures` و پاورقی‌ها. CSP سخت‌گیرانه Razor اکنون اجباری است، به‌جز `/Admin/PageManager` (TinyMCE) که Report-Only مانده. تست `ContentSecurityPolicyTests` بازگشت inline و `javascript:` را منع می‌کند و E2E هیچ نقض اجباری در صفحات ورود، خانه، داشبورد، خروج، مدیریت و راه‌اندازی اولیه نیافت.
- **گزارش CSP:** `POST /csp-report` پیش‌فرض خاموش است (`CspReportingEnabled`). فقط Media Typeهای گزارش و حداکثر ۸KB پذیرفته می‌شود، Rate Limit `CspReport` دارد (۲۰ در دقیقه به ازای آدرس) و Log پاک‌سازی‌شده بدون ذخیره ثبت می‌شود.
- **Master (D-019):** مراحل در `docs/DEPLOYMENT.md` بخش ۶ آمده است. هیچ رمز یا هش واقعی در Git یا تست ثابت وجود ندارد؛ تست‌ها رمز را در زمان اجرا تولید می‌کنند.
- **سازگاری کاربران:** منطق ورود کاربران عادی تغییر نکرده است. کاربران فعلی (با هش جدید یا قدیمی) بدون تغییر رمز وارد می‌شوند. فقط ارتقای Master یا خاموش‌کردن قالب قدیمی Master نیاز به ورود مجدد Master دارد.
- **رفع اشکال:** نام فایل‌های فونت در `fontiran.css` با حروف کوچک بود (`IRANSansX-thin`/`light`) و روی میزبان حساس به حروف (Linux) 404 می‌داد. اصلاح شد و یک تست وجود همه URLهای محلی CSS را با حروف دقیق بررسی می‌کند.


## وضعیت فعلی و شکاف‌ها (2026-10-21)
مبنا: `main`@`1d39dbf`؛ شاهد اجرا: CI `39585708662` (این بازبینی مستنداتی خودش تست اجرا نکرده است).

| موضوع | وضعیت |
|---|---|
| Cookie امن، Anti-forgery، اعتبارسنجی مجدد نشست، CSP، Rate Limiting | `Implemented` و در تست‌های CI پوشش دارد (D-012، D-014، D-015) |
| جداسازی شرکت با `CompanyAccessService` | `Implemented` (D-013)؛ بدون Global Query Filter (عمدی) |
| مجوز عملیاتی نقش‌ها | `NotImplemented` — در `Server/` مصرف نمی‌شود (D-025) |
| لایسنس/فعال‌سازی | `NotImplemented`؛ Activation قدیمی کد مرده و قابل جعل بود (D-028) |
| `UserCompanyMemberships.UserId` بدون FK | شکاف؛ ریسک عضویت یتیم (D-029) |
| هش SHA-256 قدیمی | هنوز پذیرفته می‌شود؛ برنامه حذف نیازمند تصمیم (بالاتر) |
| اسکن اسرار در CI | در `dotnet.yml` اسکن اختصاصی اسرار گزارش نشده است؛ بررسی لازم |
| Branch protection مخزن | **نامشخص** (از خارج مخزن قابل تأیید نیست) |
| خطای عمومی HTTP و correlation ID (فاز ۱ و ۲) | `Implemented` — یک مسیر پاسخ خطای یکپارچه با `correlationId` مشترک پاسخ/لاگ (`X-Correlation-Id` هدر پاسخ و `FailureId` در لاگ) بدون انتشار exception/SQL/path در بدنه؛ حذف middlewareهای dead D-028؛ فاز ۲: طبقه‌بندی ساختاری (TLS/Timeout/Network از طریق مدرک ساختاری نه متن)، وضعیت پاسخ از طبقه‌بندی، حذف هدرstale `Retry-After`، no-op روی پاسخ آغازشده؛ جزئیات در `docs/ERROR_HANDLING.md` |

### مرز هویت‌ها (D-029)
نقش `Admin` صفحات قدیمی، حساب Master زیرساختی، نقش/مجوز شرکتی و مدیر فروشنده چهار دامنه جدا هستند. مدیر فروشنده هرگز نباید ردیف `Users` نصب مشتری یا نقش عادی باشد. حساب پشتیبان دائمی یا دسترسی پنهان در نصب اختصاصی ممنوع است.

### الزامات امنیتی لایسنس (طرح؛ `NotImplemented`)
- کلید خصوصی صدور هرگز در Git، بسته مشتری، دیتابیس نصب یا Log نباشد؛ فقط در Secret Store/ماژول سخت‌افزاری فروشنده (D-024).
- بررسی لایسنس سمت سرور؛ پنهان‌کردن منو در React کنترل امنیتی نیست.
- امضا روی بایت‌های دقیق Payload با `kid` و `sequence` یکنواخت؛ `requestId` یک‌بارمصرف.
- هیچ داده مالی یا رمز در فایل درخواست/پاسخ لایسنس نباشد.
- کپی کامل VM در نصب آفلاین قابل جلوگیری نیست؛ ادعای مصونیت نکنید. جزئیات: `docs/LICENSING_THREAT_MODEL.md`.
- «اعلام مسئولانه آسیب‌پذیری»: در این مأموریت مورد فوری جدید که نیازمند اصلاح کد باشد ثبت نشد؛ موارد باز در `REPOSITORY_AUDIT.md` است.

## زمینه کاری: شرکت و دوره مالی (D-031) — 2026-10-21
- انتخاب فقط سمت سرور اعتبار دارد: شرکت از طریق `CompanyAccessService` (عضویت فعال در دیتابیس) و دوره با شرط `TenantId` شرکت تأییدشده جست‌وجو می‌شود؛ شناسه‌ها و Claimهای ارسالی کلاینت مرجع اعتماد نیستند (D-013).
- شرکت غیرمجاز، دوره ناموجود و دوره شرکت دیگر پاسخ 404 یکسان می‌گیرند (بدون نشت وجود داده)؛ دوره غیرقابل‌انتخاب 409؛ `POST`/`DELETE` نیازمند Anti-forgery (400 در غیر این صورت).
- Cookie `.Faranou.WorkContext`: Data Protection با Purpose جدا و محدودیت زمانی، HttpOnly، SameSite=Lax، Secure خارج از Development، بدون Expires؛ وابسته به کاربر و `SessionId` هر ورود، حذف در ورود/خروج؛ دست‌کاری/انقضا/کاربر یا ورود دیگر = انتخاب‌نشده. هیچ مقدار Cookie در Log نمی‌آید.
- لغو عضویت یا غیرفعال‌شدن شرکت در درخواست بعدی اثر می‌کند چون هر خواندن دوباره با دیتابیس سنجیده می‌شود. دوره `Closed` فقط‌خواندنی (`accessMode=readOnly`) است و `Archived` قابل ورود نیست (D-032)؛ **هر Endpoint نوشتن آینده باید `WorkContext.AllowsWrites` را سمت سرور بررسی کند (**استثنا، D-084:** عملیات صریحاً «مستقل از دوره» مثل ایجاد/ویرایش Party و (S2-4، D-085 `Proposed`) Product که اطلاعات پایهٔ سطح Tenant‌اند؛ بقیهٔ کنترل‌ها حفظ می‌شود)** (فعلاً Endpoint نوشتن حسابداری وجود ندارد).
- تغییر زمینه حین نشست فقط با `POST /api/v1/context` (Anti-forgery، بررسی عضویت و تعلق دوره) انجام می‌شود، سطح دسترسی را بالا نمی‌برد و در `SecurityAuditEvents` با `WorkContextSelected`/`WorkContextChanged`/`WorkContextSelectionDenied` ثبت می‌شود (فقط نام رویداد و شناسه کاربر؛ بدون Cookie/توکن).
- **محدودیت‌ها (ادعای امنیت کامل نمی‌شود):** Cookie دزدیده‌شده تا پایان همان نشست قابل استفاده است (هم‌تراز Cookie ورود)؛ نشست‌های قدیمی بدون `SessionId` برای انتخاب باید دوباره وارد شوند؛ تست‌ها با Provider حافظه‌ای محلی اجرا شده‌اند و نتیجه روی SQL Server در CI ثبت نشده است.

## گروه‌های شرکتی و گزارش گروه (D-034) — 2026-10-22
- عضویت شرکت در گروه، نقش هلدینگ یا مالکیت **هیچ دسترسی داده‌ای** نمی‌دهد. هر عملیات گروه با `CompanyAccessService.HasPermissionAsync` (کاربر فعال + عضویت فعال + شرکت فعال + نقش فعال + تخصیص کد مجوز) سنجیده می‌شود؛ جدول کدها و محل سنجش: `docs/CORPORATE_GROUPS.md` بخش ۵.
- گزارش گروه مجوز را در شرکت مالک **و همه** شرکت‌های محدوده می‌خواهد؛ کمبود حتی در یک شرکت کل درخواست را رد می‌کند و نام آن شرکت افشا نمی‌شود.
- گروه ناموجود، غیرفعال یا بدون مجوز مشاهده نتیجه یکسان `NotFound` دارد. شناسه‌های ارسالی گروه/شرکت/دوره/پروفایل فقط «درخواست»اند؛ تعلق دوره به شرکت و پروفایل به گروه در سرویس و با FK ترکیبی دیتابیس کنترل می‌شود.
- ممیزی در `SecurityAuditEvents` (رویدادهای `CorporateGroup*`، `OwnershipRelationship*`، `ConsolidationRun*`، `CorporateGroupAccessDenied`)؛ بدون عدد مالی، Cookie یا توکن.
- نقش `Admin` قدیمی و حساب Master دسترسی ندارند (D-029). Global Query Filter لایه امنیتی کافی شمرده نمی‌شود و اضافه نشد (D-013).
- **محدودیت‌ها:** API، خروجی Excel/PDF و Job پس‌زمینه گروه هنوز وجود ندارند؛ هر کدام در آینده باید همین سرویس را با شناسه کاربر اجراکننده فراخوانی کنند و تست منفی داشته باشند. تخصیص مجوز به نقش‌ها هنوز UI ندارد.

### ریسک‌های باقی‌مانده گروه شرکتی (بازبینی امنیتی مستقل 2026-10-22)
- **بدون یافته Critical/High/Medium.** یافته‌های Low اصلاح شدند: کد گروه یکتا در هر شرکت مالک (جلوگیری از کاوش وجود گروه شرکت دیگر)، نگاشت Deadlock/یکتایی به `Conflict` و پاک‌سازی ChangeTracker، ایندکس `ControlBasis`، ردیف ممیزی برای شرکت عضو/فرعی، پاسخ یکسان `NotFound` در افزودن و پایان عضویت، فیلتر گروه‌ها در SQL.
- **پذیرفته‌شده/باز:** (۱) `ControlCycle` ممکن است وجود زنجیره کنترلی از طریق شرکت‌های نامرئی را نشان دهد (D-034)؛ (۲) خطاهای جمع درصد و کنترل یگانه از روابط مالکان دیگرِ همان شرکت فرعی می‌آیند (کاربر در فرعی مجوز دارد)؛ (۳) ممیزی ردهای دسترسی محدودیت نرخ ندارد — Endpointهای آینده باید پشت Rate Limiter موجود باشند؛ (۴) Down کاتالوگ‌های تخصیص‌یافته را نگه می‌دارد، پس Up بعدی همان دسترسی‌ها را برمی‌گرداند (عمدی)؛ (۵) سرویس `userId` را از فراخوان می‌گیرد: Endpoint آینده فقط از `CompanyAccessService.GetUserId(User)` با `[Authorize]` و Anti-forgery استفاده کند و نام گروه/پروفایل را در خروجی Encode کند.

## کوکی ترجیح نام کاربری — بازبینی PR #67 (2026-10-23)
- `.Faranou.RememberedUsername` فقط پس از ورود موفق و تیک صریح کاربر نوشته می‌شود و فقط نام کاربری دارد؛ HttpOnly، SameSite=Lax، Path=/، ۳۶۵ روز، `Secure` بیرون از Development (هم‌سو با کوکی احراز هویت). رمز هرگز در کوکی/Storage برنامه نمی‌رود؛ ذخیره رمز با Password Manager مرورگر و تأیید کاربر است.
- مقدار هنگام خواندن اعتبارسنجی می‌شود (طول ≤ `MaxLength.Username`، بدون کاراکتر کنترلی) و کدگذاری‌شده نمایش داده می‌شود. با ورود بدون تیک (حتی ناموفق) حذف می‌شود؛ خروج از حساب آن را عمداً نگه می‌دارد. ریسک: دیده‌شدن نام کاربری روی رایانه مشترک.

## مرز مشتری، شرکت پیش‌فرض و Endpointهای اپراتور (D-037..D-040) — 2026-10-23
وضعیت: `Implemented`؛ `Verified` ادعا نمی‌شود؛ CI اجرا نشده (سقف صورتحساب GitHub). بازبینی معماری و امنیتی مستقل روی Diff این کار انجام شد؛ نتیجه آن در handoff `docs/handoffs/ISSUE-66-customer-boundary-default-company-audit.md` و D-038 ثبت شده است.

- **اصل:** `Companies.CustomerBoundaryId` مات و بدون PII است، دسترسی نمی‌دهد و فقط محدود می‌کند؛ تعیین دسترسی همچنان فقط با `CompanyAccessService` (D-013). مرز `null` یعنی Fail-closed. گروه/عضویت/مالکیت فقط داخل یک مرز Provision‌شده و بررسی مرز **داخل** تراکنش‌های Serializable تکرار می‌شود؛ روابط قدیمیِ مرز دیگر در اعتبارسنجی نوشتن نه اثر می‌گذارند نه چیزی فاش می‌کنند. API/UI گروه وجود ندارد.
- **`POST /api/v1/operator/customer-boundaries/assign`:** فقط حساب زیرساختی (غیر آن 404)؛ Anti-forgery؛ Rate Limit `api-sensitive`؛ ۱ تا ۵۰۰ شناسه متمایز؛ 404 برای شناسه ناشناخته؛ 409 برای مرز متفاوت موجود یا عبور رابطه/گروه موجود از مرز؛ تراکنش Serializable؛ Deadlock/Snapshot Conflict (SQL 1205/3960) → 409.
- **`GET /api/v1/operator/customer-boundaries/diagnostics`:** فقط‌خواندنی، فقط حساب زیرساختی (غیر آن 404)؛ شمارش‌ها و حداکثر ۲۰۰ شناسه شرکت حل‌نشده؛ بدون نام.
- **ممیزی:** Provision فقط جزئیات کران‌دار ثبت می‌کند (تعداد + SHA-256 شناسه‌های مرتب‌شده + نام کاربری اپراتور). یافته F1 بازبینی امنیتی: ثبت فهرست شناسه‌ها ستون `DetailsJson` (۴۰۰۰ نویسه) را با بیش از حدود ۱۰۰ شناسه سرریز می‌کرد؛ اصلاح شد. ردها (409 و Anti-forgery) با رویداد `CustomerBoundaryProvisionRejected` و نام اپراتور ثبت می‌شوند.
- **برچسب‌های رابطه:** `unknown` برای مرز `null` یا هر واقعیت مرتبط Provision‌نشده/متقاطع، یک بیت غیرقابل‌تمایز است تا وجود شرکت/مشتری دیگر فاش نشود. `independent` یعنی «رابطه ثبت‌شده‌ای نیست»، نه استقلال حقوقی (D-040).
- **شرکت پیش‌فرض:** `POST /api/v1/context/default-company` با Anti-forgery؛ 404 یکسان برای شرکت ناموجود/غیرمجاز؛ `GET /api/v1/context` پیش‌فرض را فقط در صورت دسترس‌پذیر بودن برمی‌گرداند.

**ریسک‌های باقی‌مانده (پذیرفته/باز؛ `NeedsApproval` برای ردیف‌های دارای برچسب):**
1. اعمال مرز فقط در سطح برنامه است؛ SQL مستقیم یا مسیر نوشتن آینده آن را دور می‌زند. تریگر دیتابیس که به‌روزرسانی «غیرتهی ← متفاوت/تهی» را رد کند پیشنهاد دنبال‌کار است (`NeedsApproval`).
2. اپراتور حساب Master محلی است (راز مشترک، بدون MFA؛ فقط Rate Limit و ممیزی). انتقال به سامانه کنترلی فروشنده (D-021، `NotImplemented`).
3. Provision به GUID اپراتور اعتماد می‌کند؛ اشتباه تایپی می‌تواند شرکت‌های دو مشتری را در یک مرز بگذارد (F5). کاهش پیشنهادی: پارامتر «تعداد اعضای مورد انتظار»/`expectNewBoundary` (پیاده‌سازی نشده).
4. رویه اصلاح/ادغام/تفکیک/فروش شرکت (مرز غیرتهی از راه API تغییر نمی‌کند) نیازمند رویه ممیزی‌شده جدا با تراکنش Serializable و بررسی مجدد روابط است: `NeedsApproval`، `NotImplemented`.
5. برچسب‌ها برای هر عضو شرکت بدون `corporate-groups.view` دیده می‌شوند (فقط روابط داخل یک مرز)؛ تصمیم محصول `NeedsApproval`. اصطلاحات برچسب‌ها نیز `NeedsApproval`.
6. Endpoint تشخیصی همه ردیف‌ها را بارگذاری می‌کند (فقط اپراتور، Rate Limit) و عضویت‌های پایان‌یافته/گروه‌های غیرفعال را محافظه‌کارانه می‌شمارد.
7. کپی کامل VM آفلاین کنترل‌پذیر نیست (D-027) و مرز کنترل لایسنس نیست. درون‌ریزی یک شرکت به دیتابیس ابری مشترک باید با `null` وارد شود.
8. اجرا نشده: Firefox/Safari، axe، HTTPS پشت Proxy، CI.

## Vendor control-plane authentication (Issue #103)
- Uses ASP.NET Core Identity 10 built-in TOTP and WebAuthn/passkey APIs; no custom cryptographic/WebAuthn protocol code.
- Password-only sign-in is rejected for MFA-unenrolled accounts. Password+TOTP uses the short-lived Identity two-factor cookie, which is not sufficient for protected endpoints.
- Passkey assertion is validated before the final application cookie is issued. The administrator must remain enabled and the updated credential counter is persisted.
- The fallback authorization handler re-reads the administrator from the Vendor DB and requires an enabled account plus an amr claim matching an enrolled factor.
- Every auth POST validates antiforgery; credential attempts are rate-limited by remote IP. Auth responses and WebAuthn/TOTP setup payloads are not cacheable.
- Production requires a fully qualified persistent Data Protection key directory, an explicit non-wildcard AllowedHosts list, and an explicit passkey relying-party domain.
- **Session idle timeout (D-126, 2026-12-01):** the application cookie (`__Host-Faranou.Vendor.Auth`) expires after 30 minutes without authenticated activity and slides on authenticated requests (re-issued once the ticket is at least 1 minute old); no absolute lifetime, matching D-069. Requests carrying `X-Faranou-Session-Probe` never renew it. The Identity security stamp is re-validated every minute (password change/reset/recovery invalidates other sessions within that interval) and the refresh keeps the sign-in `amr` claims; account status and permissions are still read from the DB on every request. Vendor.Web returns to sign-in with a Persian message on any session 401 and sends a throttled keep-alive (at most every 5 minutes) only after real keyboard/pointer interaction. The two-factor and remember-MFA cookies keep their short absolute lifetimes.
- Branch-only until CI/review/committed migration complete. Bootstrap, granular RBAC, maker-checker, independent audit checkpoints, and UI remain out of scope.
## سامانهٔ مرکزی Vendor — زنجیرهٔ ممیزی و checkpoint مستقل (Issue #105/#107)

- زنجیرهٔ ممیزی Vendor در main دارای `HashVersion`، verifier نسخه‌دار، یکتایی زنجیره و preflight fail-closed است. تست‌های SQL Server برای duplicate/fork و آزمون‌های CI مربوط در PRهای #212 و بعدی ادغام شده‌اند.
- قرارداد `IVendorAuditCheckpointStore`، verify-before-checkpoint، guard راه‌اندازی Production و JSONL store فقط برای Development/Test در main هستند. قفل بین‌پردازه‌ای و regression چندپردازه‌ای روی Windows/Linux CI بررسی می‌شوند؛ این store محلی Production sink مستقل نیست.
- Hash-chain داخل همان Vendor DB بازنویسی کامل توسط DBA دارای مجوز را متوقف نمی‌کند. فایل محلی یا همان Vendor DB/credential به‌عنوان مقصد مستقل Production پذیرفته نیست.
- **باقی‌ماندهٔ #107:** مقصد مستقل با failure domain و هویت/credential جدا، append-only/immutability، retention، جداسازی مجوز SQL، alerting و recovery/restore drill هنوز انتخاب و provision نشده است. تا آن زمان Production startup در نبود دقیقاً یک `IProductionVendorAuditCheckpointStore` معتبر fail-closed می‌ماند.
- هیچ provider، credential یا retention policy واقعی در این مرحله حدس زده یا اضافه نشده است.

## زیرساخت RBAC در Vendor — Issue #150 (هنوز تأیید Production نشده)
- در Host فروشنده، کاتالوگ نسخه‌دار مجوزها تعریف شده است. شناسه مجوز با نام نقش یا نمایش/مخفی‌بودن اجزای UI یکی نیست.
- سیاست‌های نام‌دار مجوز، گارد موجود حساب فعال و MFA را همراه با مجوز مشخص اعمال می‌کنند.
- مجوزها از Claimهای نقش ASP.NET Core Identity با نوع `vendor:permission:v1` خوانده می‌شوند؛ شناسه‌های ناشناخته باید رد شوند.
- این تغییر فقط زیرساخت اولیه مجوزدهی است. API/UI مدیریت نقش و مجوز، کنترل منبع‌محور مشتری/نصب/قرارداد/لایسنس، گردش‌کار Maker-Checker و checkpoint مستقل ممیزی هنوز تکمیل نشده‌اند.
- تا موفقیت Vendor CI، تست‌های Integration روی SQL Server، گارد Snapshot مدل EF، بررسی بسته انتشار و CI کامل مخزن، این پیاده‌سازی تأییدشده برای Production محسوب نمی‌شود.


## پیگیری امنیت Vendor — گزینه‌های Passkey (Issue #152، 2026-10-26)
- گزینه‌های احراز هویت Passkey نباید بر اساس وجود/وضعیت حساب، فهرست credential متفاوتی افشا کنند.
- پیاده‌سازی در شاخه اصلاحی برای تمام درخواست‌ها از MakePasskeyRequestOptionsAsync(user: null) استفاده می‌کند؛ این روش برای discoverable credentials/ورود بدون نام کاربری مستند شده است.
- وضعیت: Implemented / Not Verified تا زمانی که آزمون HTTP رگرسیون و CI کامل سبز شوند. Anti-forgery، rate limiting و Cache-Control: no-store باید حفظ شوند.
- مرجع: https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys?view=aspnetcore-10.0


## اجبار تغییر گذرواژهٔ اولیه در Vendor — Issue #159
- حساب‌های bootstrap با `MustChangePassword=true` باید پیش از استفاده از APIهای مدیریتی گذرواژه را تغییر دهند؛ گارد در pipeline سمت سرور اعمال می‌شود، نه فقط در رابط کاربری.
- مسیرهای مجاز در این حالت محدود به دریافت anti-forgery، مشاهدهٔ وضعیت نشست، تغییر گذرواژه و خروج‌اند. تغییر گذرواژه از `UserManager.ChangePasswordAsync` و سیاست فعلی Identity استفاده می‌کند.
- endpoint تغییر رمز anti-forgery، بررسی رمز فعلی، اعتبارسنجی سیاست گذرواژه و محدودیت تلاش دارد؛ خطاها جزئیات حساس را افشا نمی‌کنند. رویداد `admin.password.changed` فقط شناسه‌ها و correlation ID را ثبت می‌کند، نه گذرواژه یا هش آن.
- آزمون‌های HTTP با SQL Server و رابط کاربری افزوده شده‌اند؛ وضعیت تا عبور Vendor CI/.NET CI روی آخرین SHA **Implemented / Not Verified** است.
- بدون Migration دیتابیس مشتری و بدون تغییر Schema در این مرحله.


## Vendor: مدیریت نقش و مجوزدهی منبع‌محور (Issue #161)
- endpointهای `/api/admin/roles` و `/api/admin/administrators` باید سیاست `vendor.administrators.manage` و گارد مدیر فعال با MFA داشته باشند.
- API معمولی اجازهٔ ایجاد نقش `Vendor.SuperAdmin`، تغییر مجوزهای آن یا اعطای مجوز `vendor.administrators.manage` به نقش سفارشی را نمی‌دهد. تخصیص نقش SuperAdmin فقط در bootstrap تعاملی یک‌باره مجاز است.
- تغییر نقش، تغییر مجوز و تخصیص نقش با رویداد ممیزی در همان تراکنش SQL Server انجام می‌شوند؛ در صورت شکست append ممیزی، تراکنش commit نمی‌شود.
- `VendorResourcePermissionAuthorizationHandler` ابتدا سیاست پایهٔ مدیر/MFA و مجوز را بررسی می‌کند و سپس `VendorResourceAccessEvaluator` را فراخوانی می‌کند. پیاده‌سازی فعلی شناسهٔ منبع را از رکورد ذخیره‌شده در `VendorDbContext` resolve می‌کند و برای installation/contract/license سازگاری رابطه با Customer را بررسی می‌کند؛ شناسهٔ parent ارسالی به‌تنهایی مدرک مالکیت نیست.
- تست‌های `VendorResourceAuthorizationIntegrationTests` و `VendorPermissionAuthorizationTests` مسیرهای منبع‌محور را پوشش می‌دهند؛ Vendor CI run [40570240409](https://github.com/hamidreza1394/Accounting/actions/runs/40570240409) روی HEAD نهایی PR #207 موفق است.
- **محدودیت صریح:** این شواهد معادل ممیزی نفوذ مستقل یا تأیید کامل ماتریس مجوزهای Production نیست. دسترسی resource-based باید در هر endpoint واقعی فراخوانی شود؛ برای هر مسیر جدید تست منفی cross-customer/IDOR لازم است. نقش‌ها و مجوزها نیز باید قبل از Production به‌صورت مستقل بازبینی شوند.
- این بخش هیچ Migration یا تغییری در دیتابیس حسابداری مشتری ایجاد نمی‌کند. وضعیت پایه: `Implemented / CI-Verified` در محدوده تست‌های موجود؛ آمادگی کامل Production تأیید نشده است.


## وضعیت تأییدشده فعلی Vendor — Maker-Checker مشتری/نصب (2026-10-27, PR #207)
- تغییر وضعیت مشتری و نصب فقط از مسیر درخواست تأیید انجام می‌شود؛ endpointهای قدیمی مستقیم با `approval_required` پاسخ می‌دهند.
- درخواست‌کننده نمی‌تواند درخواست خودش را تأیید/رد کند. تصمیم مستقل، تغییر وضعیت و رویدادهای Audit در یک تراکنش ثبت می‌شوند؛ RowVersion منبع و درخواست از replay و تصمیم روی دادهٔ stale جلوگیری می‌کنند.
- شاهد: merge commit `d644ab5d36d00b1ce3763b64f17fd6fe7ef9fbac`; Vendor CI 40570240409 و .NET CI 40570240205 موفق.
- محدوده: این Verified فقط برای تغییر وضعیت مشتری/نصب است. تأیید دو نفره برای صدور/ابطال لایسنس، checkpoint مستقل Audit، bootstrap/recovery مدیر اول و KMS/HSM همچنان شکاف‌های Production هستند.


## تغییر سیاست تأیید Vendor طبق D-109 (2026-11-19)

- بند تاریخی PR #207 بالا، رفتار زمان پیاده‌سازی در 2026-10-27 را ثبت می‌کند؛ شرط «درخواست‌کننده نمی‌تواند درخواست خودش را تأیید کند» برای Vendor v1 با D-109 superseded شده است.
- در Vendor v1 یک مدیر/اپراتور مجاز می‌تواند درخواست را ثبت و خودش تأیید یا رد کند؛ حساب دوم و جداسازی دو هویت برای تأیید لازم نیست. این استثنا فقط برای Vendor control-plane است و به عضویت بین‌شرکتی یا approvalهای Customer در `Server/**` تعمیم ندارد.
- PR #724 این سیاست را برای approval عمومی، صدور License، Provisioning و Offline Revocation در main پیاده‌سازی کرده است؛ PR #722 نیز چرخهٔ Payment را با همین سیاست هم‌راستا کرده و با squash commit `c46e200b28a775080faaaa08c9515cf6a112897f` در main ادغام شده است.
- MFA، RBAC سمت سرور، authorization منبع‌محور، antiforgery، RowVersion/concurrency، Audit تراکنشی، idempotency و fail-closed signer حفظ می‌شوند. حذف الزام دو هویت به معنی حذف ثبت درخواست، ثبت تصمیم یا Audit نیست.
- Maker-Checker دو‌نفره فقط با تصمیم و Issue مستقل مالک در آینده فعال می‌شود؛ این گذار خودکار نیست.


## Vendor provisioning acknowledgement intake (2026-10-29, PR #293)

- `POST /api/vendor/provisioning-requests/{requestId}/acknowledgement` is a machine-to-machine endpoint. It intentionally does not rely on the Vendor administrator cookie or browser antiforgery token; the signed acknowledgement is authenticated with a public key from the independently configured `ProvisioningAcknowledgementTrustStore`.
- Unknown/revoked key IDs are rejected. The endpoint verifies the exact canonical acknowledgement bytes and binds request ID, nonce, payload SHA-256, customer reference, and installation code before changing state.
- Only a verified `Applied` / `AlreadyApplied` acknowledgement can set `Confirmed`; a verified `Rejected` acknowledgement sets `Failed`. Exporting a package alone never confirms provisioning.
- The Vendor transition rule accepts only these stable, non-sensitive rejection codes emitted by the customer consumer: `provisioning_parent_reference_invalid`, `provisioning_initial_admin_conflict`, `provisioning_license_not_installed`, `provisioning_not_entitled_for_company`, `provisioning_company_reference_conflict`, and `provisioning_company_capacity_exceeded` (the last four are the company-bound outcomes added for Issue #392 and accepted by the Vendor in Issue #698). Free-form diagnostics, SQL/exception text, PII-like values and unknown signed codes are rejected before persistence; invalid acknowledgements leave the request retryable.
- The acknowledgement digest, key ID, outcome, timestamp, status transition, and metadata-only audit event are persisted in one Vendor DB transaction. Exact retries are idempotent and audited; a different acknowledgement for the same request is rejected as a conflict.
- The endpoint has a dedicated IP-based rate limit and bounded request-body limits. This is not a replacement for TLS, host hardening, or independent key lifecycle management.
- **Not production-ready by this change alone:** customer-side provisioning consumer, atomic nonce claim, SQL Server integration proof, and operational KMS/HSM signer remain separate work. No customer database schema or `Server/**` file is changed by the Vendor intake PR.

## Customer acknowledgement signing: provider contract (2026-10-30, Issue #235)
- `ICustomerProvisioningAcknowledgementSigningProvider` signs the exact canonical acknowledgement JSON. The private key is per-installation and remains non-exportable in that installation's TPM or OS-protected secure key store; it is never transferred to Vendor, Git, logs, or a provisioning package. Signing is local/offline and has no runtime internet dependency. D-055 (Issue #236) is Accepted: Vendor package/license signing uses a dedicated PKCS#11 HSM adapter with separate keys, while customer ACK uses its own TPM/OS key. Azure/AWS adapters are out of scope unless separately approved. The current HSM budget is zero, so Vendor Production package/license signing remains unavailable until a real HSM is provisioned. The per-installation Windows CNG customer ACK adapter is implemented, but is opt-in and remains unavailable by default; it requires a pre-provisioned key, matching customer/Vendor trust entries, and explicit deployment enablement. The default provider remains `UnavailableCustomerProvisioningAcknowledgementSigningProvider` (fail-closed) whenever the Windows provider is not explicitly enabled or the host is unsupported.
- **Offline verification before storage.** `CustomerProvisioningApplyService` never stores a provider result as-is. It resolves the returned `KeyId` only in `Provisioning:TrustedAcknowledgementKeys:<keyId>` (Base64 SubjectPublicKeyInfo of an ECDSA P-256 **public** key, deployment configuration) and verifies the signature with the same validator the Vendor uses. The public key must match the one registered in the Vendor `ProvisioningAcknowledgementTrustStore`.
- **Fail-closed codes (HTTP 503, nothing persisted):** `provisioning_acknowledgement_signer_unavailable` (provider missing, `Success=false`, malformed result, or provider exception; only the exception type is logged), `provisioning_acknowledgement_signer_key_untrusted` (KeyId not in the trusted set), `provisioning_acknowledgement_signature_invalid` (wrong length, bad Base64, or does not verify). The business-rejection acknowledgement uses the same path.
- **Provider requirements:** return `KeyId` (<=128 chars, letters/digits/`-`/`_`), a raw IEEE P1363 ECDSA P-256/SHA-256 signature (64 bytes) over exactly the supplied bytes; never throw provider messages, endpoints or key identifiers into logs or results; support cancellation.
- **Status:** the contract and the verification are `Implemented` and covered by the SQL Server test `AcknowledgementSigningFailsClosedAndPersistsNothingUnlessTheSignatureVerifiesOffline`. A production provider is `Blocked` on #236; a test key must never be configured in Production.
### Windows customer ACK provider (Issue #236, implementation stage)
- `WindowsCngCustomerProvisioningAcknowledgementSigningProvider` uses Windows CNG and opens a pre-provisioned ECDSA P-256 key from the explicitly configured Key Storage Provider (KSP). The default KSP is `Microsoft Platform Crypto Provider` (TPM); `Microsoft Software Key Storage Provider` is an explicit OS-protected-store choice only where the deployment security policy accepts its lower hardware assurance.
- KSP selection is exact and explicit. A missing TPM key, inaccessible provider, unsupported OS, invalid key policy, or signing failure returns `provisioning_acknowledgement_signer_unavailable`; there is no automatic TPM-to-software KSP fallback and no key is created during signing.
- The one-time key provisioner creates a signing-only ECDSA P-256 key with `CngExportPolicies.None`; only public SubjectPublicKeyInfo is returned. New versions require new KeyName and KeyId; an existing key is never overwritten. Private-key material is never returned or serialized.
- DI remains fail-closed by default. The Windows provider is registered only when the host is Windows and `Provisioning:CustomerAcknowledgementSigning:Enabled=true`; on other hosts or when disabled, the unavailable provider remains active.
- CI exercises the CNG contract with the Windows Software KSP only as a test fixture; this is not evidence that a TPM exists or that a hardware TPM was tested. Production TPM acceptance still requires an installation-specific hardware test. The Windows OS-version/TPM compatibility matrix has not yet been certified; unsupported combinations fail closed.
- Each signing attempt emits structured metadata-only application log fields (purpose, public KeyId, result/exception type); canonical acknowledgement bytes, signature and key material are not logged. The offline operator command `dotnet Server.dll --provisioning-ack-key create` emits only public SPKI and does not enable runtime signing. Customer trust configuration now supports versioned-key overlap and explicit revocation through `Provisioning:RevokedAcknowledgementKeys:<keyId>=true`; malformed revocation values fail closed. Operational enrollment/distribution of the SPKI in both trust stores, durable per-signature audit, readiness checks, real TPM acceptance and Windows-version compatibility certification remain follow-up work. Configuration-only revocation is not rollback-resistant against restoring an old full-system backup.

## Provisioning apply and enrollment: concurrency control (2026-10-30, Issue #235)
- Under SERIALIZABLE isolation, concurrent identical requests each took shared range locks and then deadlocked on write (SQL Server error 1205); the losers surfaced as unhandled HTTP 500. No duplicate company was created, but the behavior was not idempotent. Found by the SQL Server concurrency tests.
- `CustomerProvisioningApplyService` now takes a transaction-owned `sp_getapplock` (exclusive, 15 s timeout, released on commit/rollback) as the first statement of apply (`faranou:provisioning:apply`) and of enrollment completion/reissue (`faranou:provisioning:enrollment`). Concurrent duplicates queue, then take the normal replay path. A lock timeout returns `provisioning_apply_busy` / `enrollment_busy` (HTTP 409, retryable). Raw SQL is used because EF Core has no application-lock API; the resource is a constant passed as a parameter.
- Status: `Implemented`; verified on SQL Server 2022 (8 parallel apply requests, 4 parallel enrollment attempts).


## Vendor license-envelope trust for provisioning (D-054 / Issue #235)

- Vendor provisioning must not trust license subsystem values supplied by the browser. It resolves the latest stored signed license envelope and verifies its exact payload bytes before deriving entitlements.
- The Vendor host uses a separate deployment-supplied public-key trust set under `Licensing:TrustedSigningKeys`. Each child key is a key ID and contains `PublicKeySubjectPublicKeyInfoBase64` plus optional `Revoked` (boolean). Public keys must be ECDSA P-256 SubjectPublicKeyInfo; key IDs are bounded ASCII letters/digits, hyphen or underscore.
- Unknown, revoked, malformed, or mismatched keys fail closed. An empty trust set rejects all license envelopes. This trust set is independent of the provisioning-package signing trust set and customer acknowledgement trust set.
- Only public verification material may be present in Vendor configuration. The license private key remains in the approved external KMS/HSM signing provider; it must not be stored in source, appsettings, CI variables exposed to build logs, or any customer installation.
- Rotation procedure: add the new public key before issuing with its key ID; keep the old public key trusted for historical signed envelopes while they remain valid; set Revoked only under the approved revocation procedure. Revoking a key prevents new Vendor provisioning operations that depend on envelopes signed by that key.
- A customer that has already received a package while fully offline cannot discover later Vendor-side suspension, key revocation or a newer sequence. This is a protocol limitation, not a claim of offline revocation.
- This branch adds no database migration and no Customer DB schema change. MaxCompanies enforcement, module additions to existing companies and multi-license aggregation remain NotImplemented.


## Vendor central signing: Windows CNG SoftwareProtected provider (D-107, 2026-11-19)

- With D-107 accepted, the first-version Vendor central signer for `ILicenseSigningProvider` and `IProvisioningSigningProvider` may run as `SoftwareProtected` on Windows: certificates from the Windows Certificate Store (StoreName `My`) with CNG ECDSA P-256 MachineKey private keys whose CNG export policy forbids any export. The provider requests a Sign operation only and never receives, serializes or exports private key material.
- The provider is opt-in and off by default: `Signing:CertificateStore:Enabled=true` replaces the unavailable license/provisioning providers; enabling both PKCS#11 and the certificate-store signer at startup is rejected. Non-Windows hosts fail fast at startup when explicitly enabled (no Linux signer in the first version per D-107). Production additionally requires `StoreLocation=LocalMachine` (MachineKey); `CurrentUser` is accepted only outside Production.
- Certificates are selected by thumbprint, one per purpose with distinct versioned KeyIds (`vendor-license-v1`, `vendor-provisioning-v1`, …). Any structural defect fails closed: certificate expired or not yet valid, non-ECDSA or non-P-256 public key, missing/incorrect DigitalSignature KeyUsage, private key missing, private key not CNG, KSP other than Microsoft Software KSP, any non-None export policy, or a non-MachineKey in Production. Failures surface as `signing_provider_unavailable`, so issuance keeps returning 503 instead of falling back to any test key.
- Assurance is explicitly `SoftwareProtected` in configuration, the startup log, health check data and audit; it never claims Hardware/HSM. Production startup audits `vendor.signing.assurance.software-protected-selected` and logs the accepted D-107 risk: a local administrator can trigger signatures without extracting the key, so the signing host must be dedicated with restricted administrative access.
- Each signing attempt is audited metadata-only (`vendor.signing.<purpose>.<keyId>.succeeded|failed`); if the audit append fails, the signature is discarded and the operation fails closed. Canonical payload bytes, signatures and key material are never logged.
- The read-only ceremony command `dotnet Vendor.Host.dll --signing-certificate export-public` prints only public SubjectPublicKeyInfo, KeyId, thumbprint and NotAfter for the two configured certificates so deployment can enrol them under `Licensing:TrustedSigningKeys` and `ProvisioningSigningTrust:Keys`; it never prints private material and never enables signing by itself.
- Offline-revocation snapshot signing stays out of this provider: per D-055 that purpose still requires a real Production HSM, and the offline-revocation provider remains unavailable/fail-closed in the certificate-store branch.
- Status: the provider, its cross-platform unit tests and its Windows-only CNG tests are `Implemented`; the Windows CNG test job runs in Vendor CI. Signing with a real provisioned MachineKey on the target Windows Server (`Implemented/Verified` end-to-end, trust-store enrolment, rotation drill) remains pending the operational key ceremony. CI test keys never enter runtime or Production configuration.

## هویت، دامنه و دسترسی بین‌شرکتی — D-065

الزامات تفصیلی در ACCESS_CONTROL_ARCHITECTURE.md است. Host، CompanyId، GroupId، TenantId و FiscalPeriodId ارسالی کلاینت به‌تنهایی مجوز نیستند. Host mapping فقط context verified را resolve می‌کند. عضویت جدید بین‌شرکتی تا approval مقصد Pending و فاقد هرگونه دسترسی عملیاتی است. Directory هم‌گروه read-only و allowlisted است و role، permission، login history، session، IP، password/hash یا جزئیات امنیتی شرکت دیگر را افشا نمی‌کند. همه queryها، mutationها، exportها، jobها و cacheها باید context کامل را کنترل کنند. TLS، trusted proxy، host-only cookie، anti-forgery، audit، concurrency و تست منفی cross-company/group/period الزامی‌اند.


## نگهداری و آرشیو سوابق امنیتی — Accepted (D-070)

- مدت پیش‌فرض از زمان وقوع UTC: رویداد عادی ۱۲ ماه؛ حساس ۲۴ ماه؛ بحرانی ۳۶ ماه. اگر چند طبقه صدق کند، طولانی‌ترین مدت اعمال می‌شود. این baseline محصول است و جایگزین بررسی قانون/قرارداد حوزه قضایی نیست.
- هیچ کاربر یا مدیر اجازه حذف/ویرایش مستقیم Audit را ندارد. Purge فقط پس از پایان مدت، نبود Legal Hold و تأیید Archive قابل راستی‌آزمایی مجاز است.
- راهکار ساده Cloud و Dedicated: دیتابیس دوم نداریم. یک Job زمان‌بندی‌شده (ترجیحاً ماهانه) سوابق قدیمی یا داده‌های لازم برای کنترل رشد DB را به فایل فشرده و رمزنگاری‌شده در فضای ذخیره‌سازی ارزان منتقل می‌کند.
- فایل آرشیو manifest شامل بازه، تعداد رکورد، نسخه قالب و checksum دارد. فقط پس از تطبیق checksum و تعداد، نسخه دیتابیس در batchهای کوچک حذف می‌شود؛ شکست انتقال به معنی حفظ رکوردهای دیتابیس است.
- مقصد آرشیو در Cloud فضای فایل/Object Storage موجود و در Dedicated مسیر محلی/شبکه‌ای امن است. WORM، دیتابیس دوم، deletion ledger و زیرساخت جست‌وجوی جدا برای مرحله اول الزامی نیستند.
- Restore از Backup قدیمی با اجرای دوباره Job نگهداری و حذف رکوردهای منقضی‌شده همراه می‌شود. Backup جایگزین Archive یا retention نیست.
- افزایش حجم به‌تنهایی مجوز کوتاه‌کردن retention یا حذف زودهنگام نیست؛ در صورت نزدیک‌شدن به آستانه ظرفیت، آرشیو زودتر اجرا یا ظرفیت ذخیره‌سازی افزایش می‌یابد.
- Legal Hold، تغییر سیاست، دسترسی Archive و Purge همگی Audit می‌شوند. مجوز پیشنهادی سطح نصب `security.audit.retention.manage` هنوز در کاتالوگ نیست.
- **وضعیت کد:** NotImplemented؛ هیچ schema/table/job/endpoint/purge با D-070 ایجاد نشده است. جزئیات Provider، Hot Window، SLO و دوره‌های قانونی حوزه قضایی در Issue اجرایی باز می‌مانند.
- مرجع: [D-070](DECISIONS.md#d-070--نگهداری-آرشیو-و-پاکسازی-سوابق-امنیتی-2026-11-03-تکمیل-و-تصویب-2026-11-06).


## مدیر شرکت، سقف تفویض و bootstrap امن — D-071 (2026-11-04)

- **سقف تفویض مبتنی بر تصاحب:** هیچ actor شرکتی نمی‌تواند مجوزی را ایجاد، ویرایش یا تخصیص دهد که خودش در همان شرکت از طریق عضویت فعال ندارد. ارزیابی سقف همیشه درون تراکنش عملیات و از ردیف‌های tracked انجام می‌شود و no-op update روی ردیف‌های مبنای سقف، هر تغییر هم‌زمان را با RowVersion به 409 می‌رساند (fail-closed).
- **مسیرهای تحت کنترل:** Create/Update نقش و جایگزینی مجوزها، تخصیص نقش به عضویت فعال، انتقال گروهی اعضا (سقف روی نقش مقصد؛ منبع نقش سیستمی بسته)، و تأیید عضویت بین‌شرکتی (سقف موجود ISSUE-498 برای مدیر شرکت؛ مدیر نصب بدون سقف).
- **خودافزایی ممنوع:** تغییر نقش خودِ مدیر شرکت از مسیرهای شرکتی 403 است. طبق D-078، ایجاد عضویت همان Company توسط مدیر مجاز همان شرکت می‌تواند در مسیر ایجاد کاربر خودکار Approved/Active شود؛ عضویت در Company دیگر فقط از گردش تأیید مقصد (D-065/D-078) ممکن است و تا تأیید هیچ دسترسی‌ای ایجاد نمی‌کند.
- **نقش‌های سیستمی:** تغییر نقش سیستمی در ویرایش نقش (409) و تخصیص از طریق تأیید عضویت (403) برای همه انواع actor — شامل مدیر نصب — بسته است.
- **Bootstrap امن:** مدیر نصب صف درخواست‌های بین‌شرکتی هر شرکت را می‌بیند و تعیین تکلیف می‌کند؛ این مسیر bootstrap اولین مدیر شرکت خالی را نیز پوشش می‌دهد و Audit `CompanyMembershipApproved/Rejected` دارد. self-approval برای درخواست‌های بین‌شرکتی ممنوع است. مسیر ایجاد عضویت داخلی مدیر مجاز همان Company طبق D-078 مستقل است.
- **دفترچه هم‌گروه:** فقط-خواندنی، اجازه صریح `corporate-groups.directory.view`، scope اثبات‌شده سمت سرور، fail-closed روی مرز مشتری (اعضا + شرکت مالک)، خروجی allowlistشده بدون username/تماس/نقش/مجوز/داده امنیتی و پاسخ 404 برای هر رابطه اثبات‌نشده.
- **عدم افشا:** کاتالوگ مجوز برای مدیر شرکت فقط کدهای سقف او را نشان می‌دهد؛ عضو بدون هیچ مجوزی 404 می‌گیرد. جزئیات و ماتریس: `docs/handoffs/ISSUE-444-company-manager-delegation-ceiling.md`.


## امنیت حساب کاربری و MFA — Accepted (D-073، 2026-11-06)

- مدیر نصب فعال می‌تواند با re-authentication (رمز جاری خودش، تأیید سمت سرور) و علت اجباری از کاتالوگ کدهای مجاز، یک نشست یا تمام نشست‌های فعال «یک کاربر دیگر» همان Installation را باطل کند؛ درخواست ابطال نشست‌های خود مدیر از مسیر مدیریتی با 400 رد می‌شود (مسیر خود-خدمتی D-069) و تغییر نشست + Audit در یک تراکنش SQL واحد commit/rollback می‌شوند. مدیر شرکت چنین اختیاری ندارد. ابطال اضطراری تمام نشست‌های Installation و break-glass خارج از تصمیم است.
- Cloud password recovery از کانال تأییدشده (نسخه اول: ایمیل) با پاسخ غیرقابل enumeration، token تصادفی ۲۵۶بیتی، hash-only، یک‌بارمصرف و انقضای پیش‌فرض ۱۵ دقیقه انجام می‌شود. Dedicated/Offline از رویه محلی کنترل‌شده مدیر نصب استفاده می‌کند.
- Reset مدیریتی فقط آغاز فرایند user-controlled است؛ مدیر هرگز رمز را انتخاب یا مشاهده نمی‌کند. مدیر شرکت فقط با مجوز مستقل `users.credentials.reset` برای عضو فعال همان شرکت می‌تواند درخواست را آغاز کند؛ اثر تغییر رمز روی حساب سراسری همان Installation آشکار و ممیزی می‌شود.
- MFA برای مدیر نصب، مدیران شرکت و حساب‌های دارای دسترسی حساس اجباری است؛ کاربران عادی اختیاری‌اند و مدیر نصب می‌تواند الزام سازمانی را فعال کند. Passkey/WebAuthn ترجیحی، TOTP جایگزین Cloud/Offline؛ SMS و Email OTP عامل دوم نیستند. Recovery Code یک‌بارمصرف و hash-only است.
- رمزهای جدید/تغییریافته حداقل ۸ (D-079؛ قبلاً ۱۵ در D-073) و حداکثر ۱۲۸ نویسه، blocklist رمزهای رایج/افشاشده، بدون composition rules و بدون چرخش دوره‌ای اجباری هستند. حساب قدیمی ناگهان قفل نمی‌شود.
- تکمیل recovery/reset یا تغییر/بازیابی MFA تمام نشست‌های قبلی را باطل می‌کند؛ reset رمز MFA را حذف نمی‌کند.
- **وضعیت کد:** D-069 self-service sessions و ابطال مدیریتی نشست (D-073 §1؛ `Server/Api/AdminUserSessionEndpoints.cs` — سه endpoint با step-up، کاتالوگ دلیل، Audit `AdminUserSessionRevoked`/`AdminUserSessionsRevoked` و بدون Migration جدید) پیاده‌سازی شده‌اند؛ recovery، reset و MFA در Customer هنوز NotImplemented هستند. هیچ endpoint از این خلاصه به‌صورت ضمنی ایجاد نمی‌شود.
- مرجع: [D-073](DECISIONS.md#d-073--امنیت-حساب-کاربری-بازیابی-اعتبارنامه-mfa-و-ابطال-مدیریتی-نشست-2026-11-06).

## ترکیب Permission و Entitlement — Accepted (D-074، 2026-11-06)

- مجوز عملیاتی از CompanyRole/CompanyRolePermissions/CompanyAccessService و حق تجاری از LicenseEnvelope/Entitlement engine می‌آید؛ هر دو مستقل و لازم‌اند.
- ترتیب Customer Host: نشست → Company membership/context → FiscalPeriod/grant (در صورت کاربرد) → Installation/Company Entitlement → permission تخصصی → DataScope/use case.
- خرید لایسنس Permission نمی‌سازد و تخصیص Permission حق تجاری نمی‌سازد. همه خطاها، انقضا، mismatch و وضعیت نامعلوم fail-closed هستند.
- Cloud از مرجع سمت سرور و cache نسخه‌دار/دارای expiry استفاده می‌کند؛ Offline از Envelope امضاشده، sequence و anti-rollback استفاده می‌کند. تماس Vendor برای هر درخواست حسابداری ممنوع است.
- **وضعیت کد:** قرارداد v2 و اجزای Trade gate موجودند؛ runtime واقعی Trade هنوز با DenyAll بسته است و اتصال سراسری همه ماژول‌ها کامل نیست.
- مرجع: [D-074](DECISIONS.md#d-074--ترکیب-مجوز-عملیاتی-و-entitlement-تجاری-در-تصمیم-دسترسی-2026-11-06).


## تغییر زمینه و جداسازی چندشرکتی در رابط و API — D-076 (Proposed، 2026-11-07)

الزامات کارفرما برای قرارداد تغییر شرکت/دورهٔ مالی (جزئیات رفتار: `WORK_CONTEXT_SELECTOR_UI.md`، چرخهٔ تب: `UI_COMPONENTS.md`). همگی بر D-013، D-031، D-032، D-064 و D-065 تکیه دارند و هیچ مدل یا جدول تازه‌ای نمی‌سازند.

- **مرزهای داده طبق D-087:** TenantId مشتری/فضای داده را مشخص می‌کند و CompanyId شرکت عملیاتی داخل Tenant را. این دو شناسه مستقل‌اند؛ هر Company باید به Tenant معتبر تعلق داشته باشد. در Shared Database جداسازی ردیف‌ها Tenant-aware است؛ در Dedicated Database نیز همان قرارداد منطقی و authorization حفظ می‌شود.
- **زمینه معتبر:** CompanyId و FiscalPeriodId باید با عضویت و زمینه معتبر کاربر مطابقت داشته باشند؛ Tenant از رابطه معتبر Company در سمت سرور resolve می‌شود. مقدار مسیر یا query که با زمینه نشست هم‌خوان نباشد رد می‌شود. در `POST /api/v1/context` بدنه `{ companyId, fiscalPeriodId }` درخواست تغییر زمینه است؛ سرور باید شرکت را با عضویت و مجوز کاربر و دوره را با تعلق آن به همان شرکت اعتبارسنجی کند (404 یکسان برای ناموجود/غیرمجاز، بدون نشت وجود داده).
- **Backend مرجع نهایی مجوز است.** `TenantId`، `CompanyId` و `FiscalPeriodId` ارسالی کلاینت (از جمله Cookie، Header، state مرورگر یا مقدار تب‌ها) **به‌تنهایی قابل اعتماد نیستند**؛ UI فقط تلمیح است.
- **اعتبارسنجی مجدد:** سرور در هر درخواست و در هر تغییر زمینه، عضویت فعال کاربر و مجوز دسترسی به شرکت و دورهٔ جدید را دوباره از دیتابیس می‌سنجد (`CompanyAccessService`، D-031/D-032)؛ نتیجهٔ قبلی، Claim یا شناسهٔ ذخیره‌شده در کلاینت مجوز نیست.
- **بی‌اعتبارسازی cache:** تغییر زمینه باید داده‌ها و cacheهای زمینهٔ قبلی را در کلاینت (state، فهرست‌ها، نتایج جست‌وجو، پاسخ‌های در پرواز) بی‌اعتبار کند و هیچ کلید cache نباید فاقد شناسهٔ شرکت/دوره باشد. هر cache سمت سرور (در صورت وجود یا افزوده‌شدن در آینده) باید با `TenantId` و در صورت لزوم دوره کلیدگذاری شود؛ تا زمان وجود چنین cacheای این بند الزام طراحی است، نه ادعای پیاده‌سازی.
- **عدم نشت بین Tenantها:** اطلاعات کاربران و شرکت‌ها (فهرست کاربران، مقصد عضویت، گزارش‌ها، پیام‌های خطا) فقط در محدوده مجاز Tenant و Company برگردانده می‌شوند (D-037..D-040، D-065، D-087). CustomerBoundaryId مرزی جداگانه است و منبع Tenant نیست.
- **وضعیت پیاده‌سازی:** کد فعلی هنوز مدل تاریخی Company=Tenant را دارد؛ الزامات بالا مدل هدف‌اند و تا تکمیل S3-0/مهاجرت مصوب نباید Implemented یا Verified گزارش شوند.
- **مدیر نصب ≠ CompanyRole:** نقش سراسری `Admin` (مدیریت سطح نصب) با `CompanyRole` و مجوزهای عملیاتی شرکت یکسان نیست و یکی به دیگری دسترسی نمی‌دهد (D-064). گذر از فرایند تغییر زمینه نیز سطح دسترسی را بالا نمی‌برد.
- **مدل دسترسی:** مدل موازی `AccessGroup` ساخته نمی‌شود؛ `CompanyRole` همان گروه دسترسی شرکتی است و از ساختار مجوز موجود (`PermissionDefinitions`، `CompanyRolePermissions`) استفاده می‌شود (D-064 بند ۵، D-065).
- **ممیزی:** رویدادهای موجود `WorkContextSelected`/`WorkContextChanged`/`WorkContextSelectionDenied` (D-032) کافی‌اند؛ افزودن رویداد جدید فقط با Issue جداگانه.
- **وضعیت:** این بخش قرارداد/الزام است. اجرای end-to-end آن (به‌ویژه ابطال پاسخ دیررس و cache) `NotImplemented` و تست‌شده نیست؛ به‌عنوان `Verified` گزارش نشود.

## انتخاب اطلاعات، ایجاد سریع و چرخهٔ عمر اطلاعات پایه (2026-11-13)

- **D-082 (`Accepted`):** جستجو، اعتبارسنجی و محدودهٔ Tenant/Company برای فهرست‌های انتخاب و «ایجاد سریع» فقط سمت سرور و با مجوز ایجاد همان موجودیت؛ ایجاد سریع قواعد و مجوزهای فرم اصلی را دور نمی‌زند؛ ایجاد آزاد برای داده‌های مرجع سیستمی/امنیتی مجاز نیست؛ `TenantId` از کلاینت پذیرفته نمی‌شود. وضعیت پیاده‌سازی: `NotImplemented`.
- **D-083 (`Proposed` + `NeedsApproval`):** کنترل حذف/غیرفعال‌سازی فقط سمت سرور، FK با `Restrict`/`NoAction`، ممنوعیت حذف آبشاری، محافظت در برابر Race، ثبت عامل/زمان/علت و عدم بازنویسی Audit. تا تأیید مالک الزام نیست.

## قرارداد مالکیت Tenant/Company در کد — PR-3 (D-087، 2026-11-14)
- **وضعیت:** `Implemented` فقط به‌عنوان قرارداد کد (`Server/Infrastructure/Tenancy/OwnershipScope.cs`)؛ مدل Tenant در Schema همچنان `NotImplemented` است و رفتار امنیتی/مجوزدهی فعلی تغییر نکرده است.
- **قرارداد:** `TenantScope` و `CompanyScope` دو نوع مستقل‌اند (بدون تبدیل ضمنی/صریح به یکدیگر یا به `Guid`) و در `OwnershipScope` با هم می‌آیند. تنها منبع ساخت: `OwnershipScope.FromLegacyCompany(CompanyAccess | WorkContext)`؛ یعنی فقط از عضویت فعالی که `CompanyAccessService` از دیتابیس خوانده است. Factory با `Guid`، رشته یا درخواست وجود ندارد؛ شناسهٔ کلاینت فقط «درخواست» است (D-013، D-087).
- **وضعیت Legacy:** چون Entity/جدول Tenant وجود ندارد و ستون‌های `TenantId` در عمل `Company.Id` را نگه می‌دارند، `FromLegacyCompany` تنها نقطه‌ای است که معادلهٔ «Tenant = Company» را بیان می‌کند. گذار S3-0h فقط همین متد را عوض می‌کند. این برابری دربارهٔ مدل هدف (یک Tenant با چند Company) هیچ ادعایی ندارد.
- **`CustomerBoundaryId` (D-038)** مفهومی جداست و هیچ عضو/تبدیلی به این قرارداد ندارد؛ تست ساختاری استفادهٔ آن به‌جای Tenant را در سورس رد می‌کند.
- **فیلتر Query:** Tenant و Company دو محدودهٔ مستقل‌اند؛ هر Query در صورت نیاز `Tenant.Value` و `Company.Value` را صریح و جداگانه اعمال می‌کند و فیلتر Company جایگزین فیلتر Tenant نیست. **Global Query Filter اضافه نشد** (D-087: پیش از طراحی context ورود، عملیات سیستمی، Jobها و مسیرهای بدون Company جاری و تست‌های منفی). Background Job، Export، گزارش و Raw SQL قرارداد جدید نگرفتند چون ضرورت مشخصی در ساختار فعلی نبود.
- **محدودیت‌های صریح:** (۱) فیلتر Tenant واقعی و مستقل از Company تا وجود Tenant واقعی ممکن نیست؛ (۲) `TradeAccessContext.TenantId` و `TradePeriodScope.TenantId` در Trade عملاً `Company.Id` هستند و Trade نباید به Core وابسته شود؛ تغییر نام/نوع آن‌ها با تصمیم Trade Migration Host جداگانه است؛ (۳) Entityهای فعلی `TenantId` را بدون `CompanyId` جدا دارند و در این PR تغییر نکردند.
- **تست:** `OwnershipScopeArchitectureTests` (رفتار نوع‌ها + Guardهای ساختاری روی سورس واقعی، همراه Fixture منفی): جلوگیری از `CustomerBoundaryId` به‌جای Tenant، ساخت `TenantScope/CompanyScope` فقط در `OwnershipScope`، و ساخت `CompanyAccess`/`WorkContext` فقط توسط سرویس‌های تأییدکنندهٔ خودشان.

## اعتبارسنجی نقش مدیر سیستم در هر درخواست — PR-E1a (R-16، 2026-11-14)
- **علت:** Claim نقش (`ClaimTypes.Role`) هنگام ورود در Cookie نوشته می‌شد و `[Authorize(Roles = Constants.Role.Admin)]` صفحات Razor و `User.IsInRole` در `GET /api/v1/session` فقط همان را می‌خواندند؛ `SessionValidator` کاربر فعال، Password Stamp و Session را بررسی می‌کرد ولی نقش را نه. نقش لغو‌شده تا انقضای Cookie مدیریتی می‌ماند، در حالی که Endpointهای API (`IsInstallationAdministratorAsync`) نقش را از دیتابیس می‌خواندند (دو منطق متناقض).
- **اصلاح:** در همان Query تک‌رفتی `SessionValidator` نقش فعال فعلی کاربر (`Role.IsActive`) هم خوانده می‌شود (بدون Query اضافه، بدون Cache). برای کاربر شرکتی، Claimهای نقش Cookie در هر درخواست با نقش فعلی دیتابیس هم‌تراز می‌شوند (`ReplacePrincipal` + `ShouldRenew`)؛ نقش لغو/غیرفعال/عوض‌شده یعنی بدون Claim مدیر، و Admin صفحات و `isAdministrator` API هر دو همان پاسخ دیتابیس را می‌دهند. Session لغو نمی‌شود و دسترسی عادی بدون تغییر می‌ماند. حساب زیرساخت (Master) همچنان نقش Admin را از پیکربندی دارد.
- **Fail-closed:** خطای دیتابیس در اعتبارسنجی Exception می‌دهد (درخواست شکست می‌خورد) و هیچ نقشی اعطا نمی‌شود؛ رفتار قبلی Session حفظ شده است.
- **تست:** `AdminRoleRevalidationHttpTests` (ورود و Cookie واقعی روی صفحهٔ `[Authorize(Roles = Admin)]`، لغو/غیرفعال‌سازی/تعویض نقش، کاربر غیرفعال، Claim جعلی/قدیمی، خطای دیتابیس، عدم اختلال Session عادی).

## ممیزی صفحات مدیریتی و خروجی اطلاعات — PR-E1b (2026-11-14)
- **دامنه:** ۳۱ فایل Razor با `[Authorize(Roles = Admin)]` و حدود ۹۵ مسیر API (گروه‌های `/admin/*`، دایرکتوری، HR، عضویت و نقش). تنها خروجی CSV: `/admin/security/audit-events/export`؛ فایل‌دهی دیگر: عکس کارمند (با `AuthorizeHrScopeAsync`).
- **نقص واقعی اصلاح‌شده (Medium، مستقل از OD-1):** `Admin/FileManager` مسیر، نام آیتم، نام پوشه و نام فایل را بدون بررسی `..` به مسیر فیزیکی می‌چسباند (خواندن/ایجاد/آپلود/حذف بیرون از `wwwroot` روی Windows). اکنون همهٔ مسیرها از یک نقطه (`ResolveInsideRoot`/`ResolveChildPath`) عبور می‌کنند و خروج از ریشه رد می‌شود. پیش‌فرض عملیات نوشتن در `appsettings.json` غیرفعال است؛ فهرست‌کردن بیرون از ریشه فعال بود.
- **بدون نقص یافت‌شده:** Export ممیزی (Admin بازبینی‌شده از DB، Anti-forgery، سقف ۱۰٬۰۰۰ ردیف، بازهٔ حداکثر ۳۱ روز، بدون IP/Payload، خنثی‌سازی فرمول CSV، ثبت خود Export)، تأیید/رد درخواست عضویت (قید `DestinationTenantId` + مجوز مقصد)، Raw SQL (فقط `sp_getapplock` پارامتری).
- **تحدیث بر پایهٔ D-088 (OD-1 Accepted، 2026-11-15):** فهرست و جستجوی سراسری کاربران، شرکت‌ها و رویدادهای ممیزی برای مدیر نصب **دیگر نقص نیست** و از فهرست نقص‌ها خارج شد. این دسترسی مجاز است، به شرط حفظ الزامات D-088 که هنوز کامل نیستند (شش مورد زیر) و باید پیگیری شوند (وضعیت: `NotImplemented`، PR جداگانه):
  1. ثبت رویداد مشاهده/جستجوی سراسری توسط مدیر نصب (امروز فقط خود Export ثبت می‌شود).
  2. ثبت اصلاح اطلاعات مشتری با هویت مدیر، مشتری، شرکت، زمان، نوع عملیات، مقدار قبلی/جدید و دلیل.
  3. عدم امکان حذف/دست‌کاری `SecurityAuditEvent` توسط مدیر نصب.
  4. گزارش حسابرسی مستقل از دسترسی و تغییرات مدیر نصب.
  5. نقش مدیر نصب مجوزهای مالی/عملیاتی و قواعد تأیید مشتری را دور نمی‌زند (باید با آزمون منفی تأیید شود).
  6. اصلاح اطلاعات مشتری فقط از مسیر سرویس‌ها و قواعد معتبر برنامه، بدون تغییر مستقیم و کنترل‌نشدهٔ داده.
- **همچنان وابسته به Tenant واقعی (S3، بدون اصلاح):** فیلتر `companyId` روی `TenantId` میراثی و `TenantId` در Trade. D-088 Tenant نمی‌سازد؛ فیلتر Tenant جعلی اضافه نشد.
- **Backlog کم‌اهمیت:** `CsvCell("")` برای رشتهٔ خالی `value[0]` می‌خواند (امروز مسیر قابل‌رسیدن ندارد؛ نام خالی `null` می‌شود)؛ `DatabaseSetup` صفحهٔ پیش از نصب است و خارج از دامنه.

## اجرای D-088: ردیابی دسترسی و تغییرات مدیر نصب (2026-11-15)
- **مبنا:** D-088 (OD-1 Accepted). بدون Schema/Migration/Backfill/Tenant؛ فقط روی `SecurityAuditEvent` موجود (جزئیات در `DetailsJson`).
- **ثبت مشاهده/جستجو (الزام ۱):** `InstallationAdminAudit.RecordAccessAsync` پیش از خواندن داده و با ذخیرهٔ فوری (fail-closed) رویداد `InstallationAdminDataViewed`/`InstallationAdminDataSearched` ثبت می‌کند: فهرست/جزئیات/سابقهٔ ورود کاربران، نشست‌ها، فهرست رویدادهای ممیزی، فهرست شرکت‌ها (API)، صفحات Razor کاربران (Index/Details/Update/Delete)، و صف/تاریخچه/تأییدکنندگان درخواست عضویت هر شرکت (استثنای D-071، با `companyId`).
- **ثبت تغییر (الزام ۲):** `UserCreated`/`UserUpdated`/`UserDeleted` با هویت مدیر (`UserId`)، `subjectUserId`، شرکت‌ها، زمان، نوع عملیات، `changes` (فقط فیلدهای تغییرکرده: قبلی/جدید؛ هرگز رمز عبور) و `reason` (حداکثر ۵۰۰ نویسه). `reason` در API اختیاری است و صفحات Razor فیلد دلیل ندارند (`null`).
- **عدم دست‌کاری ممیزی (الزام ۳):** `DatabaseContext.SaveChanges*` هر تغییر/حذف ردیف `SecurityAuditEvent` را با `InvalidOperationException` رد می‌کند؛ آزمون اسکن منبع، `ExecuteUpdate/ExecuteDelete/Remove/Update` روی آن را در کد برنامه ممنوع می‌کند. **محدودیت:** SQL مستقیم روی پایگاه‌داده را متوقف نمی‌کند؛ محافظت سطح DB (Trigger/مجوز) نیازمند تصمیم Schema است و انجام نشد.
- **گزارش مستقل (الزام ۶):** `GET /api/v1/admin/security/installation-admin-activity` (فقط Admin، فقط‌خواندنی، `no-store`، فیلتر بازه/عامل، صفحه‌بندی)؛ مشاهدهٔ خود گزارش هم ثبت می‌شود.
- **الزام ۴ (دور نزدن مجوزها):** آزمون HTTP: مدیر نصب بدون عضویت، دایرکتوری کاربران شرکت و Trade را نمی‌بیند. **یافتهٔ باز برای مالک:** تأیید/رد درخواست عضویت هر شرکت توسط مدیر نصب طبق D-071 بند ۷ مجاز است (ثبت‌شده، بدون نقش سیستمی، بدون خودتأییدی)؛ سازگاری آن با بند ۴ D-088 باید مالک تأیید کند.
- **Backlog:** الزام دلیل و فیلد دلیل در Razor؛ محافظت DB (نیازمند تأیید Schema)؛ ممیزی Razor Roles؛ آزمون خرابی نوشتن ممیزی (fail-closed)؛ صفحه‌بندی Razor Users Index؛ موارد وابسته به Tenant در S3.


## Resolve دامنه و مرز Tenant — D-103 (Accepted، 2026-11-17)

Tenant مرز CustomerAccount/فضای کاری است و هر Tenant می‌تواند چند Company مستقل داشته باشد. دامنه canonical و verified فقط به Tenant و context اختیاری Company یا CorporateGroup lookup می‌شود؛ Host authorization نیست. پس از login، CompanyAccessService، عضویت Approved/فعال و permission سمت سرور باید دسترسی را تعیین کنند. هر CustomerAccount مستقل Tenant جدا دارد و CorporateGroup/Ownership نباید از CustomerAccount عبور کند. دامنه مشترک به‌تنهایی دلیل ادغام Tenant نیست.

در Cloud، binding مشتری به Tenant از provisioning معتبر Vendor و Registry محلی معتبر می‌آید؛ درخواست عادی نباید به تماس زنده Vendor متکی باشد. در Dedicated، Tenant از پیکربندی معتبر Installation resolve و با DB تطبیق داده می‌شود. طبق D-017، X-Forwarded-Host برای تعیین Tenant پذیرفته نمی‌شود. Tenant/Company از body، query، header دلخواه یا فایل Import به‌عنوان مرجع scope قابل تعیین نیست؛ درخواست انتخاب Company (مانند `POST /api/v1/context`) فقط ورودی درخواست است و سمت سرور با عضویت فعال و CompanyAccessService اعتبارسنجی می‌شود. Import از context معتبر سمت سرور استفاده می‌کند. Manifest فقط برای Backfill یک‌باره D-092 است. Host یا Tenant ناشناخته/مبهم/غیرفعال باید fail-closed رد شود. پیاده‌سازی هنوز NotImplemented است؛ هیچ Migration یا تغییر Runtime با این ADR مجاز نشده است.


## پیش‌فرض مالکیت و اشتراک‌گذاری داده‌های مشتری — D-105 (Accepted، 2026-11-18)

- داده‌های عملیاتی/کسب‌وکاری مشتری در مدل هدف به‌صورت پیش‌فرض Company-owned هستند و هر رکورد این گروه باید به Tenant واقعی و Company مالک آن متصل باشد (TenantId + CompanyId).
- Tenant-owned کردن یک نوع داده فقط پس از تصمیم مستقل همان موجودیت مجاز است؛ در آن حالت رکورد مشترک با TenantId و بدون CompanyId مستقیم نگهداری و شرکت‌های مجاز از جدول پیوند صریح همان Tenant متصل می‌شوند.
- اشتراک‌گذاری بین Tenantها ممنوع است، مگر اینکه تصمیم معماری و امنیتی مستقل دیگری تصویب شود. گروه شرکتی، مالکیت، عضویت یا CustomerBoundaryId به‌تنهایی مجوز خواندن/نوشتن داده ایجاد نمی‌کند.
- برای Company-owned، سرور Tenant و Company را از context و رابطه معتبر سمت سرور resolve می‌کند و سازگاری آن‌ها را کنترل می‌کند؛ برای داده مشترک، علاوه بر Tenant scope باید وجود رابطه فعال/مجاز Company با رکورد مشترک و permission عملیات بررسی شود.
- شناسه‌های Tenant/Company/SharedRecord ارسالی از کلاینت، Claim، Header یا فایل Import به‌تنهایی مرجع scope نیستند. Import/Export، فایل پیوست، گزارش، cache و background job نیز باید همان scope را رعایت کنند.
- قواعد دقیق دسترسی، ویرایش، غیرفعال‌سازی، حذف، ممیزی و نگهداری داده مشترک باید در تصمیم همان موجودیت مشخص شوند؛ اشتراک صرفاً با افزودن جدول پیوند، مجوز عملیاتی ضمنی ایجاد نمی‌کند.
- این ADR وضعیت کد legacy را تغییر نمی‌دهد: در برخی مسیرها TenantId هنوز Company.Id است؛ تا تکمیل گیت‌های S3-0 و گذار مصوب، جداسازی Tenant واقعی را Implemented یا Verified گزارش نکنید. هیچ Migration یا تغییر Runtime از این سند مجاز نمی‌شود.


## Bootstrap مشتری و امنیت Endpoint/Database Routing — D-110..D-113

- هیچ رمز ثابت یا مشترک admin برای نصب مشتری تعریف نشود. نام کاربری را مشتری انتخاب می‌کند و رمز را خودش تعیین می‌کند؛ توکن Bootstrap باید امضاشده، یک‌بارمصرف، منقضی‌شونده و مقید به Tenant/Installation باشد.
- Vendor نباید برای ایجاد مدیر اولیه به دیتابیس عملیاتی مشتری دسترسی مستقیم بگیرد. برای Dedicated/Offline، اعتبارسنجی بسته Bootstrap باید محلی و fail-closed باشد.
- Tenant/Company/FiscalPeriod و DatabaseAssignment فقط از پیکربندی/Context معتبر سمت سرور resolve می‌شوند. Connection String، DatabaseId یا مقصد دیتابیس از ورودی کلاینت پذیرفته نشود.
- تغییر دامنه/IP، سرور یا دیتابیس نباید هویت Tenant/Installation یا اعتبار License را تغییر دهد. Host و X-Forwarded-Host منبع مجوز یا Tenant identity نیستند.
- Dedicated عمومی فقط با HTTPS معتبر؛ IP عمومی فقط در صورت گواهی معتبر دارای IP SAN؛ شبکه خصوصی از طریق VPN/DNS داخلی و CA مورد اعتماد. SQL Server مستقیماً به اینترنت منتشر نشود.
- اتصال و DbContext pooling باید tenant-safe باشد؛ state یا connection متعلق به یک Tenant نباید برای Tenant دیگر reuse شود. این موارد هنوز در قالب D-110..D-113 قرارداد هدف‌اند و پیاده‌سازی آن‌ها NotImplemented است.


## بازطراحی ورود، ویزارد گرافیکی راه‌اندازی مدیر مرکزی و بازیابی امن Vendor (2026-11-29)

- **دامنه:** کنترل‌پلین مستقل `Vendor` (`Vendor.Host` و `Vendor.Web`)؛ بدون تغییر در دیتابیس، هویت یا Migrationهای برنامهٔ مشتری.
- **حذف دستورات دستی PowerShell از UI و جایگزینی با ویزارد گرافیکی امن:** در نبود مدیر فعال در دیتابیس `Vendor`، مسیرهای `/api/bootstrap/status`، `/check-username`، `/account`، `/verify-mfa` و `/complete` راه‌اندازی ۴ مرحله‌ای مدیر مرکزی را با قفل تراکنشی SQL Server (`sp_getapplock` روی `"FaranouVendorBootstrap"`) انجام می‌دهند. در محیط‌های غیر Loopback و Production، اجرای ویزارد مقید به راز اپراتوری حداقل ۳۲ بایتی `FARANO_VENDOR_Bootstrap__Secret` است (انطباق کامل با بند ۴ تصمیم `D-047`) و به محض فعال‌شدن اولین مدیر، تمام مسیرهای Bootstrap با `409 Conflict` بسته می‌شوند.
- **تولید آفلاین QR و کدهای بازیابی یک‌بارمصرف MFA:** رمزینهٔ TOTP به‌طور کامل در مرورگر به‌صورت SVG محلی تولید می‌شود و هیچ کلید مشترکی به سرویس بیرونی ارسال نمی‌گردد. هنگام راه‌اندازی MFA، هشت کد بازیابی یک‌بارمصرف تصادفی تولید و روی سرور صرفاً به‌شکل هش SHA-256 در `VendorAdminUserTokens` ذخیره می‌شوند. ورود با کد بازیابی (`POST /api/auth/recovery-code/verify`) دارای محدودیت نرخ، مقایسهٔ ثابت‌زمانی و ابطال آنی کد مصرف‌شده است.
- **بازیابی بدون افشای حساب و بدون ایمیل نمایشی:** مسیرهای بازیابی رمز عبور و نام کاربری با سیاست محدودیت نرخ `vendor-recovery-attempt` محافظت می‌شوند، پاسخ یکسان برمی‌گردانند، توکن ۲۵۶ بیتی با انقضای ۱۵ دقیقه و مصرف یک‌بار صادر می‌کنند و هرگز MFA حساب را غیرفعال نمی‌کنند. در صورت پیکربندی‌نشدن SMTP (`FARANO_VENDOR_Email__Enabled=false`)، سرور با وضعیت صریح `503` از شبیه‌سازی غیرواقعی خودداری می‌کند.
- **عدم نشت اسرار و بومی‌سازی کامل دارایی‌ها:** فونت فارسی `Vazirmatn-Variable.woff2` و تمام آیکون‌ها و نشان رسمی فرانو به‌صورت کاملاً محلی سرو می‌شوند (`check_static_assets.py` بدون وابستگی CDN) و هیچ رمز، کلید TOTP، کد بازیابی یا توکنی در `localStorage`، `sessionStorage`، Query String یا جدول ممیزی ذخیره نمی‌شود.



## Vendor Development SQL identity scope (temporary operational trade-off)
- The Development migration-identity provisioning flow inspects only the requested Vendor database and the selected SQL Server login's server-level roles/permissions. It does **not** enumerate, connect to, inspect, or modify unrelated databases (including databases owned by other applications).
- This deliberately removes the former cross-database `guest CONNECT` and login-mapping audits so an unrelated database cannot block Vendor setup. It also means setup no longer proves that the SQL Server login is unable to enter another database through that database's `guest` principal. `DENY VIEW ANY DATABASE` hides database names; it is **not** an isolation boundary and does not by itself prevent a connection to a known database name.
- No permission or guest setting is changed in another database. Operators must treat cross-database isolation as **not verified** until a separately approved identity model and real SQL Server integration test prove it. This is a temporary accepted trade-off, not a claim of security isolation.

## حداقل‌سازی اطلاعات پروفایل مشتری در Vendor (2026-12-01)

- مجوز `vendor.customers.read` فقط اطلاعات عملیاتی و شناسهٔ پایهٔ مشتری را نمایش می‌دهد؛ فیلدهای هویتی و تماس شامل کدهای ملی/اقتصادی/ثبت، تلفن، ایمیل، نشانی، اطلاعات تماس و یادداشت‌ها در پاسخ فهرست و جزئیات باید `null` باشند.
- نمایش کامل این فیلدها فقط برای کاربری مجاز است که علاوه بر دسترسی خواندن، مجوز `vendor.customers.manage` را داشته باشد. کنترل باید در API و هنگام ساخت DTO انجام شود؛ مخفی‌کردن فیلدها در UI کنترل امنیتی محسوب نمی‌شود.
- پاسخ‌های عملیات ایجاد/ویرایش که فقط با مجوز مدیریت مشتری اجرا می‌شوند می‌توانند اطلاعات کامل پروفایل را برگردانند تا فرم مدیریت دچار از دست رفتن داده نشود.
- تست‌های HTTP باید هر دو حالت را پوشش دهند: کاربر فقط‌خواندنی در فهرست و جزئیات دادهٔ حساس دریافت نکند؛ مدیر مشتری همان داده‌ها را دریافت کند.


## ۲۰۲۶-۱۲-۰۳ — پیام‌های عملیاتی امضاشده و کنترل ظرفیت کاربر (PR #877)

- **پیام‌های عملیاتی (D-131):** فرمان قفل/بازگشایی، رسید فرمان و گزارش مصرف با امضای ECDSA P-256/SHA-256 (IEEE P1363) روی بایت‌های دقیق و محدود UTF-8 پیش از هر parse اعتبارسنجی می‌شوند؛ الگوریتم از ورودی نامطمئن انتخاب نمی‌شود؛ JSON باید canonical باشد و عضو ناشناخته رد می‌شود؛ در **فرمان**، انقضا، `Nonce` و `Sequence` مهار Replay را بر عهده دارند و مصرف‌کننده باید آخرین Sequence را پایدار و Nonce را اتمیک claim کند. در **گزارش مصرف**، تازگی و ترتیب گزارش‌ها موضوعی جداگانه است و مصرف‌کنندهٔ آینده در Vendor باید سقف کهنگی و ترتیب `sequence` گزارش را مستقل از کنترل‌های Replay فرمان اعمال کند. هیچ کلید خصوصی در خود قرارداد یا در متن پیام‌ها قرار نمی‌گیرد؛ کلید خصوصی امضای Vendor هرگز از Vendor خارج نمی‌شود و در Customer وجود ندارد. در مقابل، Customer برای امضای رسید و گزارش یک کلید خصوصی اختصاصی خود (TPM/CNG، مشابه کلید ACK Provisioning موجود) دارد که فقط در همان نصب نگهداری می‌شود و SPKI آن در Vendor ثبت می‌گردد. گزارش مصرف فاقد PII، دادهٔ مالی، رمز و توکن است و فیلدهای متنی محیط، مقادیر شبیه IP/MAC را رد می‌کنند.
- **کنترل ظرفیت کاربر (D-132):** منبع سقف فقط payload اعتبارسنجی‌شدهٔ لایسنس جاری و نگاشت امضاشدهٔ شرکت است؛ هیچ ورودی کلاینتی مجوز ایجاد نمی‌کند. شمارش و درج زیر یک قفل تراکنشی انجام می‌شود (SQL Server). کاهش سقف هیچ کاربر موجودی را غیرفعال نمی‌کند. در حالت فعال، نبود سرویس در DI به رد درخواست می‌انجامد.
- **محدودیت‌ها:** صدور/مصرف واقعی این پیام‌ها و سقف نشست هم‌زمان هنوز پیاده‌سازی نشده‌اند؛ هیچ ادعای امنیتی دربارهٔ آن‌ها مجاز نیست.


## Vendor ACK — کدهای ثابت رد ظرفیت شرکت (2026-12-03)

- Vendor فقط چهار کد پایدار تصمیم Seat را در ACK امضاشدهٔ `Rejected` ذخیره می‌کند: `seat_license_not_active`، `seat_company_not_provisioned`، `seat_entitlement_missing` و `seat_capacity_exceeded`.
- کدهای گذرا/زیرساختی مانند `seat_lock_unavailable` و `provisioning_seat_enforcement_unavailable` مجاز نیستند؛ اولی باید retry شود و دومی خطای عملیاتی 503 است. متن آزاد، diagnostic، PII و کد ناشناخته همچنان رد می‌شوند.
- این allow-list به‌تنهایی Seat Enforcement یا Gate Provisioning v5 را فعال نمی‌کند؛ هیچ تغییر Customer، `Server/**`، Schema یا Migration در این تغییر Vendor انجام نمی‌شود.


## مدیریت خطا در Vendor (فاز ۴ — ۱۴۰۵)

- مسیر خطای Vendor (`Vendor/Vendor.Host/Errors/`) مستقل از مسیر مشتری است اما قرارداد و اصول مشترک را دنبال می‌کند: طبقه‌بندی فقط با نوعِ استثنا و شماره/کلاس SQL (هیچ‌گاه با جستجوی متن استثنا یا keyword-search)؛ پیام فارسی کاربرپسند از کاتالوگ؛ فیلدهای پایدار + `correlationId` ۳۲ hex در هدر و بدنه؛ `Cache-Control: no-store` و `Pragma: no-cache`; `Retry-After` فقط برای خطاهای retryable با Status ≥ ۵۰۰.
- جزئیات فنی (exception, stack trace, connection string, SQL text, token, secret) هرگز در پاسخ API قرار نمی‌گیرد — فقط در لاگ ثبت می‌شود (message text هرگز لاگ نمی‌شود؛ فقط correlation id، method و نوعِ exception full name).
- **Runtime identity ≠ Setup/Migration identity:** حساب runtime (`VendorDb`) هرگز `db_owner`، `db_ddladmin` یا `CREATE DATABASE` ندارد و هیچ‌کدام از آن‌ها به حساب runtime داده نمی‌شوند. ساخت/تکمیل/به‌روزرسانی دیتابیس فقط با حساب مستقل Setup/Migration و در مسیرهای Migration/Development Provisioning انجام می‌شود. راهنمای `database_permission_denied` باریک‌تر می‌شود: فقط مجوزهای لازم Runtime (خواندن جداول عملیاتی + Append به audit) با اتکا بر Setup/Migration؛ هیچ‌گاه پیشنهاد ارتقای runtime به نقش‌های ممنوعه.
- فایل‌های حساس (`Vendor.Host/Development/StaticFiles/`) همچنان با CSP و ACL مخفی؛ گره‌های وضعیت schema guard 503 با `errorCode`/`userMessage` و نه استثنا.
- تست‌های واحد (فاز ۶) برای نگاشت SQL، timeout ≠ cancellation، TLS ≠ auth، Windows permissions ≠ DB permissions، عدم افشای جزئیات، correlation ID بین پاسخ و لاگ و نبود ارتقای db_owner برای Runtime — `VendorErrorHandlingTests.cs`.
- Frontend (فاز ۵): فرم‌ها فقط پیام فارسی curatedِ server را نمایش می‌دهند (`userMessage`)، کد پایدار `errorCode` را برای طبقه‌بندی استفاده می‌کنند، و correlationId پس از اعتبارسنجی نمایش می‌دهند — هرگز متن خام ۵xx، هرگز ادخالِ auth/licensing logic.
