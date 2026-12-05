# راهنمای اجرای محلی و راه‌اندازی اولیه Vendor

- **Issue مرتبط:** [#768](https://github.com/hamidreza1394/Accounting/issues/768)
- **دامنه:** اجرای Development روی Windows و SQL Server؛ این سند Runbook محلی است و ادعای آمادگی Production ندارد.

## ۰) پیش‌نیازها و اجرای از صفر

| پیش‌نیاز | نسخه/توضیح |
|---|---|
| Visual Studio 2026 | نسخه 18.0 یا بالاتر با workload مربوط به ASP.NET and web development؛ برای هدف‌گذاری رسمی `net10.0`، Visual Studio 2022 کافی نیست |
| .NET 10 SDK | نسخه مطابق `global.json` (`10.0.100` با `rollForward: latestFeature`)؛ بررسی با `dotnet --info` |
| SQL Server | نسخه 2022 یا بالاتر (Developer/Express)؛ سرویس SQL Server و در صورت نیاز SQL Server Browser فعال |
| Node.js | نسخه 22.12 یا بالاتر (فقط برای ساخت UI مستقل Vendor در `Vendor/Vendor.Web`)؛ اجرای Host بدون ساخت مجدد UI با `wwwroot` موجود در مخزن هم ممکن است |
| Git | برای دریافت مخزن |

ترتیب اجرا از صفر (Windows، با فرم Setup):

1. مخزن را Clone کنید و از ریشه مخزن فایل `Vendor.sln` را در Visual Studio 2026 باز کنید؛ `Template.sln` مربوط به برنامه اصلی Customer است.
2. پروژه `Vendor/Vendor.Host/Vendor.Host.csproj` را به‌عنوان Startup Project و پروفایل `Vendor.Host` را انتخاب کنید.
3. Build کنید: `dotnet restore Vendor.sln` و `dotnet build Vendor.sln --no-restore --configuration Release`.
4. با F5 (Debug) یا Ctrl+F5 اجرا کنید. پروفایل روی `https://localhost:5001` گوش می‌دهد و `DevelopmentSetup:Enabled=true` را فعال می‌کند؛ در نبود اتصال، فرم Setup باز می‌شود (بخش ۲).
5. پس از راه‌اندازی دیتابیس (بخش ۴)، اولین مدیر را بسازید؛ فرمان تعاملی `bootstrap-admin`، پیش‌نیازهای آن و روش وارد کردن امن راز یک‌بارمصرف در بخش «ایجاد اولین مدیر Vendor (one-time bootstrap)» در `Vendor/README.md` آمده است. سپس با `https://localhost:5001/` وارد شوید.
6. سلامت را بررسی کنید: `GET https://localhost:5001/health/live` باید HTTP 200 بدهد (بدون جزئیات دیتابیس)؛ مسیر `/` باید صفحه ورود فارسی RTL را نشان دهد.

اجرای خط فرمان بدون Visual Studio (Windows):

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:FARANO_VENDOR_DevelopmentSetup__Enabled = "true"
$env:ASPNETCORE_URLS = "https://localhost:5001"
dotnet run --project Vendor/Vendor.Host/Vendor.Host.csproj
```

بدون `DevelopmentSetup:Enabled=true`، اجرای خط فرمان فرم Setup را نشان نمی‌دهد و باید اتصال را از Environment یا User Secrets بدهید (بخش ۱.۱). روی غیر-Windows، فرم Setup در دسترس نیست و باید اتصال را صریح بدهید؛ در غیر این صورت Host با پیام اقدام‌پذیر متوقف می‌شود.

### ۱.۱) اتصال از User Secrets (جایگزین Environment)

پروژه `Vendor.Host` دارای `UserSecretsId` است و در Development به‌صورت خودکار User Secrets را می‌خواند. برای اتصال دیتابیس Vendor از User Secrets:

```powershell
dotnet user-secrets init --project Vendor/Vendor.Host/Vendor.Host.csproj
dotnet user-secrets set "ConnectionStrings:VendorDb" "Server=localhost;Database=VendorDb;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True;" --project Vendor/Vendor.Host/Vendor.Host.csproj
```

- مقدار واقعی را فقط روی همان دستگاه وارد کنید؛ هرگز در Git، Issue، PR یا Log قرار ندهید.
- Environment (`FARANO_VENDOR_ConnectionStrings__VendorDb`) بر User Secrets اولویت دارد؛ در صورت تعارض، Environment برنده است.
- User Secrets فقط در Development خوانده می‌شود و جایگزین Secret Store در Staging/Production نیست.

## ۱) انتخاب Solution و پروژه

1. از ریشه مخزن، فایل `Vendor.sln` را در Visual Studio 2026 (نسخه 18.0 یا بالاتر) باز کنید؛ `Template.sln` مربوط به برنامه اصلی Customer است.
2. پروژه `Vendor/Vendor.Host/Vendor.Host.csproj` را به‌عنوان Startup Project انتخاب کنید.
3. در نوار اجرا، پروفایل `Vendor.Host` را انتخاب کنید.
4. Build را روی همین Solution مستقل انجام دهید.

## ۲) رفتار شروع مرورگر و تحویل خودکار نشست

در حالت setup-only، خود پردازش Host مرورگر پیش‌فرض را با آدرس `#setup=...` باز می‌کند. مقدار Challenge فقط در Fragment آدرس قرار می‌گیرد؛ Fragment هرگز در درخواست HTTP به سرور ارسال نمی‌شود، در لاگ‌های سرور/Proxy نمی‌نشیند و صفحه بلافاصله پس از خواندن، آن را از نوار آدرس حذف می‌کند. بنابراین اپراتور نه به کنسول نیاز دارد و نه باید Copy/Paste کند. اعتبارسنجی سمت سرور بدون تغییر است: همان هدر `X-Faranou-Setup-Challenge` با کنسول مقایسه می‌شود و مقدار Challenge هرگز از هیچ Endpoint خوانده نمی‌شود.

- اگر اتصال Vendor DB هنوز پیکربندی/ذخیره نشده باشد، Host وارد حالت setup-only می‌شود و خود برنامه مسیر `/` را به `/development/database-setup` هدایت می‌کند.
- اگر اتصال Vendor DB از Configuration یا Windows Credential Manager بارگذاری شود، Host کامل بالا می‌آید و مسیر `/` صفحه ورود Vendor را نمایش می‌دهد.
- اگر باز شدن خودکار مرورگر شکست بخورد (مثلاً اجرای بدون Desktop)، کد در کنسول چاپ می‌شود و همان مقدار را می‌توان در بخش «ورود دستی کد نشست (فقط برای عیب‌یابی)» وارد کرد.
- صفحه `/development/database-setup` در حالت Host کامل زیر سیاست احراز هویت قرار دارد. بنابراین پاسخ `401` در این مسیر، وقتی دیتابیس از قبل تنظیم شده و هنوز وارد حساب مدیر نشده‌اید، رفتار fail-closed مورد انتظار است؛ برای ورود به پنل از `https://localhost:5001/` استفاده کنید.
- برای اجرای مجدد Setup در حالت Host کامل، ابتدا باید وضعیت اتصال را از منبع پیکربندی‌شده مدیریت کنید؛ این صفحه مسیر عمومی و ناشناس برای تغییر اتصال فعال نیست.

## ۳) فرم اتصال SQL Server

| فیلد | راهنما |
|---|---|
| آدرس SQL Server | برای نمونه محلی از `localhost`؛ برای Named Instance از `SERVER\INSTANCE` مانند `localhost\SQLEXPRESS`؛ برای پورت مشخص از `SERVER,PORT` استفاده کنید. |
| نام دیتابیس Vendor | نام دیتابیس مستقل Vendor، معمولاً `VendorDb`. دیتابیس Customer را انتخاب نکنید. |
| روش ورود Windows | از هویت Windows پردازشی که Host را اجرا می‌کند استفاده می‌کند؛ همان هویت باید روی SQL Server مجوز لازم داشته باشد. |
| روش ورود SQL | فقط وقتی انتخاب کنید که SQL Server authentication فعال و Login مجاز دارید. رمز را در چت، Git یا log قرار ندهید. |
| اعتماد به گواهی سرور | فقط برای SQL محلی/توسعه و زمانی که گواهی قابل اعتبارسنجی نیست، آگاهانه فعال شود. در استقرار واقعی از گواهی معتبر استفاده کنید. |
| نام/رمز Runtime | اختیاری است؛ در صورت خالی‌بودن، جریان Provisioning هویت کم‌اختیار را ایجاد می‌کند. حساب Runtime را با حساب مدیریتی SQL یا `sa` یکی نکنید. |

نکته مهم دربارهٔ «ذخیره به‌عنوان اتصال Runtime»: این دکمه اطلاعات روش ورود اصلی فرم (Windows یا SQL) را در Windows Credential Manager ذخیره می‌کند؛ بنابراین فقط وقتی از آن استفاده کنید که همان هویت از قبل برای Runtime کم‌اختیار آماده شده باشد. از حساب sa، sysadmin یا db_owner استفاده نکنید. فیلدهای جداگانهٔ نام/گذرواژه Runtime فقط در عملیات «راه‌اندازی کامل» برای ایجاد/معرفی هویت Runtime مصرف می‌شوند؛ این دو مسیر را با هم اشتباه نگیرید.

## ۴) ترتیب امن راه‌اندازی

1. صفحه Setup را همان‌طور که Host خودکار باز می‌کند باز بمانید؛ اگر نشست خودکار دریافت نشد، کد کنسول همان پردازش Host را در بخش ورود دستی وارد کنید (با Restart عوض می‌شود).
2. آدرس سرور و نام دیتابیس Vendor را وارد کنید و روش احراز هویت را متناسب با SQL Server انتخاب کنید.
3. ابتدا «آزمون اتصال» را اجرا کنید. این آزمون به کاتالوگ سرور (`master`) وصل می‌شود، بنابراین نبودِ دیتابیس Vendor دیگر به‌اشتباه «دیتابیس در دسترس نیست» گزارش نمی‌شود؛ در نتیجهٔ موفق `databaseExists=false` نمایش داده می‌شود و ساخت دیتابیس به مرحله «راه‌اندازی کامل» می‌ماند.
4. از «بازرسی سرور و دیتابیس» برای مشاهده وضعیت موجود، مالکیت دیتابیس و Migrationها استفاده کنید.
5. فقط پس از بررسی مقصد، «راه‌اندازی کامل» را اجرا کنید. Provisioning می‌تواند دیتابیس را ایجاد کند، Migrationهای Vendor را اعمال کند و Login/User کم‌اختیار Runtime را آماده کند.
6. اگر عملیات در شبکه قطع شد یا نتیجه نامشخص بود، Provisioning را کورکورانه تکرار نکنید؛ ابتدا بازرسی را اجرا کنید.
7. اگر گذرواژه Runtime تولید شد، فقط همان بار نمایش داده می‌شود؛ آن را در محل امن سیستم خود نگهداری کنید و در چت یا log نفرستید.
8. پس از موفقیت، Host را با Stop در Visual Studio متوقف و دوباره اجرا کنید؛ سپس صفحه ورود را در `https://localhost:5001/` باز کنید.

## ۵) خطاهای رایج

### پورت 5001 اشغال است

خطای `Failed to bind to address https://127.0.0.1:5001: address already in use` یعنی پردازش دیگری روی پورت گوش می‌دهد. ابتدا همه اجرای قبلی Vendor را با Stop در Visual Studio یا بستن کنسول همان پردازش متوقف کنید.

برای شناسایی پردازش در PowerShell:

```powershell
Get-NetTCPConnection -LocalPort 5001 -State Listen |
    Select-Object LocalAddress, LocalPort, OwningProcess,
    @{Name="ProcessName";Expression={(Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName}}
```

فقط پس از اطمینان از اینکه PID متعلق به نمونه قدیمی `Faranou.Vendor.Host` است، همان پردازش را متوقف کنید. PID نمونه‌ای و ثابت نیست؛ PID را از خروجی فعلی بخوانید و مقدار قدیمی را دوباره استفاده نکنید.

### صفحه Setup پاسخ 401 می‌دهد

ابتدا `https://localhost:5001/` را باز کنید. اگر صفحه ورود Vendor نمایش داده می‌شود، اتصال از قبل بارگذاری شده و Host کامل است؛ 401 در مسیر Setup مانع ورود عادی نیست. اگر صفحه اصلی هم 401 می‌دهد، خروجی کنسول Host و درخواست Network را بررسی کنید؛ هیچ endpoint یا سیاست احراز هویت را برای رفع خطا ناشناس نکنید.

### اتصال SQL برقرار نمی‌شود

- نام سرور و Named Instance/Port را دوباره بررسی کنید.
- مطمئن شوید SQL Server service و در صورت نیاز SQL Server Browser فعال‌اند.
- روش Windows/SQL را با روش فعال در SQL Server تطبیق دهید.
- مطمئن شوید Login انتخاب‌شده به دیتابیس Vendor دسترسی دارد.
- TrustServerCertificate را فقط برای توسعه محلی و با آگاهی از اثر TLS استفاده کنید.
- متن خطا را بدون Connection String، username/password یا token برای بررسی نگه دارید.
- خطاها طبقه‌بندی می‌شوند و هر پاسخ دقیقاً همان فیلدهایی را دارد که تولید می‌کند:
  - `/test` و `/save`: `success`، `message`، `errorCode` و در خطاهای SQL یک `trackingId` کوتاه. رد شدن هدف ناامن (`InvalidTarget`) یا ورودی نامعتبر (`InvalidInput`) کد دارد اما `trackingId` ندارد، چون پیش از هر تماس با SQL Server رخ می‌دهد.
  - `/inspect`: `success`، مراحل، فیلدهای وضعیت، `message` و در خطا یک `trackingId` (بدون `errorCode`).
  - `/provision`: `success`، مراحل، `message` و در خطا یک `trackingId` (بدون `errorCode`).
  - شناسهٔ پیگیری را در log سرور جست‌وجو کنید؛ همان رکورد کد طبقه‌بندی و «تشخیص ایمن» (شماره/وضعیت خطای SQL یا نوع Exception) را دارد و هیچ رمز، نام کاربری یا Connection String در آن نیست.

## ۶) مرزهای امنیتی که نباید دور زده شوند

- Vendor DB از Customer DB مستقل است؛ هیچ‌گاه Customer DB را به‌عنوان Vendor DB انتخاب نکنید.
- Runtime برنامه نباید با `sa` یا `db_owner` اجرا شود؛ دسترسی Runtime باید محدود به دیتابیس Vendor و نیازهای خواندن/نوشتن باشد.
- Setup فقط Development ویندوز و Loopback است و challenge کنسول، Origin، Antiforgery و Rate Limit باید حفظ شوند.
- هیچ secret یا Connection String واقعی در Git، issue، PR، screenshot یا log منتشر نشود.
- این Runbook جایگزین نصب سرویس Windows، Key Ceremony، Staging یا آزمون دو میزبان نیست.
