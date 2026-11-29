# بررسی مستقل مسیر First Run / Setup در PRهای #813 و #815

- **تاریخ بررسی:** 2026-11-29 (UTC)
- **دامنه:** مقایسهٔ read-only دو PR باز #813 و #815؛ بررسی پیاده‌سازی فعلی، تست‌ها، CI و خروجی React.
- **محدودیت مالکیت:** هیچ شاخه، PR یا فایل کد #813، #815، #811 یا #812 تغییر نکرد. فقط این handoff مستقل اضافه شده است؛ اسناد مشترک `WORK_LOG.md`، `INDEX.md` و `PROJECT_STATUS.md` دست‌نخورده‌اند.
- **مبنای `main`:** `9809baf1544628fae94c0a12a4798bb058dff3fe` هم در شروع و هم در پایان بررسی، مطابق `git ls-remote origin refs/heads/main`.
- **نتیجهٔ اجرایی:** مسیر پیشنهادی معماری **A** است: #815 مبنای پیاده‌سازی واحد باشد و نکات مستنداتی/ورودی SQL مفید #813 به آن منتقل یا در آن حفظ شوند. این توصیه مجوز تغییر یا ادغام نیست. به علت شواهد مشارکت Claude در HEAD #815 و نامشخص‌بودن مالکیت مستقل #813، در این مأموریت هیچ‌کدام ویرایش نشدند.

## ۱. شواهد وضعیت GitHub

| PR | Base | Head | آخرین فعالیت ثبت‌شده | وضعیت mergeability | Review/thread |
|---|---|---|---|---|---|
| [#813](https://github.com/hamidreza1394/Accounting/pull/813) | `main` | `45c80947960cb4ef36de3b5284d4c9a9cce5e92d` | `updatedAt=2026-11-28T17:20:54Z`؛ آخرین commit همان روز 17:20:33Z | `MERGEABLE`, `CLEAN` | بدون review ثبت‌شده، بدون review thread؛ `reviewDecision` خالی |
| [#815](https://github.com/hamidreza1394/Accounting/pull/815) | `main` | `01015cfb91028a9dcd74fffc2b181f64ba031839` | `updatedAt=2026-11-28T19:47:09Z`؛ سه commit نهایی در 19:46:58Z | `MERGEABLE`, `CLEAN` | ۳ thread وجود دارد و همگی resolved هستند؛ review نهایی/approval انسانی ثبت نشده است |

HEAD فعلی #815 در commitهای نهایی، مشارکت مستقیم Claude را ثبت می‌کند (`From: Claude` و Co-Authored-By در دو commit پایانی). بنابراین مالکیت/مشارکت عامل دیگر در این محدوده شواهد دارد؛ فعال‌بودن لحظه‌ای آن عامل از API قابل اثبات نیست. دربارهٔ #813 نیز فعالیت اخیر نویسندهٔ مخزن دیده می‌شود، اما API مالکیت عامل را مشخص نمی‌کند؛ مالکیت مستقل **نامشخص** تلقی شد. چون دو PR سه فایل کد مشترک دارند، هیچ‌کدام را دست‌کاری نکردم.

### CI و قواعد ادغام

در `gh pr checks`، چک‌های اجباری فعلی هر دو PR موفق‌اند: `secret-scan`، `client`، `build-and-test` و `publish-scripts`. سایر چک‌های Vendor CI، CodeQL و Semgrep نیز موفق‌اند؛ CodeRabbit در status فعلی هر دو `skipping` است. وضعیت سبز CI به‌تنهایی به معنی آمادگی فنی یا تأیید انسانی نیست.

قواعد جاری `main-protection` از GitHub API شامل required status checks، حل review threadها، code-owner review و linear history است. با اینکه GitHub برای هر دو PR `CLEAN` گزارش می‌دهد، `reviewDecision` هیچ‌کدام approval نشان نمی‌دهد. پیش از هر merge، مالک مخزن باید تفسیر/اعمال واقعی الزام Code Owner را تأیید کند. هیچ PR ادغام، بسته یا تغییر داده نشد.

### وابستگی‌های #811 و #812 — فقط خواندنی

- **#811** باز است: `feat/vendor-amendment-delivery-ack`، HEAD `1e81090c89651413f2bb7d8a4fec332f582242c4`، base=`main`، چهار thread حل‌نشده، چک‌های جاری موفق، `mergeStateStatus=BLOCKED`.
- **#812** باز است: `feat/vendor-amendment-delivery-ui`، HEAD `6cb0d038998131006f1f85a09c4261389dc3b111`، base=`feat/vendor-amendment-delivery-ack`, بدون thread حل‌نشده، چک‌های جاری موفق. این PR خروجی‌های `Vendor.Host/wwwroot` را تغییر می‌دهد.
- در این مأموریت هیچ‌یک از این دو PR/شاخه/فایل تغییر نکرد. اثر عملی وابستگی: build نهایی #815 باید بعد از ادغام ترتیب Vendor انجام شود، چون #812 نیز bundle را تولید/تغییر می‌دهد.

## ۲. ماتریس مقایسهٔ قابلیت‌ها

| قابلیت/تغییر | #813 | #815 | نتیجه و آنچه باید حفظ شود |
|---|---|---|---|
| شروع Visual Studio از `/` | `launchSettings.json` را از مسیر setup به `/` تغییر می‌دهد | همان تغییر را دارد | یک مقدار واحد نگه داشته شود؛ مسیر ریشه در setup-only به صفحهٔ Setup هدایت می‌شود و در full host رابط React را سرو می‌کند. هر دو تکه فقط یک بار حفظ شوند. |
| Setup page | چند راهنمای فرم و راهنمای SQL Server اضافه می‌کند | نسخهٔ توسعه‌یافتهٔ صفحه، راهنمای بهتر Runtime و بخش گام بعدی ساخت مدیر دارد | بدنهٔ اصلی #815 کامل‌تر است؛ نکتهٔ #813 دربارهٔ `SERVER\INSTANCE` و `SERVER,PORT` و آدرس SQL میزبان Vendor DB حفظ شود. |
| CSS صفحهٔ setup | تغییر کوچک `.field-hint` | layout و بخش‌های setup/next-step بیشتر | CSS نهایی ادغام شود؛ از دو تعریف تکراری و از دست رفتن hint جلوگیری شود. |
| Runbook محلی | `docs/VENDOR_DEVELOPMENT_SETUP_RUNBOOK.md` را اضافه می‌کند؛ شامل VS، رفتار 401، ورودی SQL، خطاهای پورت، ترتیب امن و مرزهای امنیتی | توضیحات را در README و handoff دارد، اما همان Runbook مستقلی ندارد | **محتوای عملیاتی یکتای #813 باید حفظ/منتقل شود**. خود فایل جدید PR قابل انتقال بعد از رفع مالکیت است. |
| First-admin/bootstrap | ندارد | صفحهٔ setup، README و sign-in guidance برای `bootstrap-admin`؛ تغییرات bootstrap command/Program موجود در PR | قابلیت اصلی فقط #815 است؛ حفظ شود، اما secret generation و bundle پیش از آماده‌دانستن مسیر اصلاح شوند. |
| اتصال bootstrap به DB | ندارد | ابتدا `ConnectionStrings:VendorDb` پیکربندی‌شده؛ در نبود آن Credential Manager کاربر جاری؛ سپس اگر هیچ‌کدام نبود خروج با کد 2 | ترتیب در کد واضح است و کم‌ریسک است؛ تست صریح precedence لازم است. |
| Email sign-in | ندارد | lookup نرمال‌شدهٔ Identity برای email پس از username | فقط #815؛ حفظ و تست امنیتی موجود حفظ شود. |
| Regression tests جدید | PR عمدتاً تست جدید ندارد | تست راه‌اندازی/ASCII/راهنمای secret و تغییر تست احراز هویت | #815 پوشش بیشتری دارد؛ اما تست static-string جای آزمون رفتاری نیست و چند سناریوی backend هنوز بدون regression صریح‌اند. |
| مستندات مشترک | `WORK_LOG.md` را تغییر می‌دهد | `WORK_LOG.md`، `INDEX.md` و `PROJECT_STATUS.md` را تغییر می‌دهد | در نسخهٔ نهایی فقط یک وضعیت قطعی و بدون ادعاهای تکراری باقی بماند؛ اسناد مشترک در این مأموریت دست‌نخورده‌اند. |

### فایل‌های مشترک دقیق

- `Vendor/Vendor.Host/Development/StaticFiles/index.html`
- `Vendor/Vendor.Host/Development/StaticFiles/setup.css`
- `Vendor/Vendor.Host/Properties/launchSettings.json`
- `docs/WORK_LOG.md`

#815 علاوه بر این‌ها، `Program.cs`، `VendorBootstrapCommand.cs`، `VendorAuthenticationEndpoints.cs`، `Vendor/README.md`، `Vendor/Vendor.Web/src/App.tsx` و تست‌های مرتبط را تغییر می‌دهد. #813 به‌تنهایی Runbook محلی و handoff اختصاصی اضافه می‌کند.

## ۳. ارزیابی فنی مسیر

### ۳.۱ Routing و رفتار Setup

کد فعلی setup host در `VendorDevelopmentDatabaseSetup.Map` ریشهٔ `/` را در **setup-only** به `/development/database-setup` هدایت می‌کند. در full-host، endpointهای setup بدون `AllowAnonymous` می‌مانند و باید از سیاست احراز هویت پیش‌فرض عبور کنند؛ فرم Setup نیز منبعی برای تغییر آزادانهٔ اتصال محیطی فراهم نمی‌کند. `launchSettings.json` جدید ریشه را باز می‌کند تا هر دو حالت یک ورودی داشته باشند.

صفحهٔ `/development/database-setup` یک صفحهٔ static embedded مستقل است، نه React Router route. React shell در full-host از fallback ریشه استفاده می‌کند. بنابراین «Refresh صفحه Setup» به route مستقل همان صفحه متکی است و «Refresh داشبورد» به fallback ریشه. بررسی کد با این معماری سازگار است؛ اما تست موجود `VisualStudioLaunchProfileUsesTheApplicationRoot` فقط مقدار launch URL را می‌خواند و تست رفتاری صریح برای `GET /` در هر دو حالت setup-only/full-host پیدا نشد.

### ۳.۲ امنیت Backend و Bootstrap

**نقاط مثبت مشاهده‌شده در HEAD #815 و کد موجود:**

- `bootstrap-admin` فقط command-mode است؛ ورودی/خروجی redirect‌شده رد می‌شود و secret به آرگومان فرمان افزوده نشده است.
- اتصال پیکربندی‌شده بر Credential Manager اولویت دارد؛ fallback ذخیره‌شده فقط وقتی مقدار تنظیم‌شده خالی است خوانده می‌شود؛ نبود هر دو منبع با exit code 2 متوقف می‌شود.
- Bootstrap حداقل ۳۲ بایت UTF-8 می‌خواهد، مقایسهٔ راز با hashهای هم‌اندازه و `FixedTimeEquals` انجام می‌شود، و تلاش‌های ردشده audit می‌شوند.
- SQL Server application lock برای جلوگیری از اجرای هم‌زمان استفاده می‌شود؛ هویت pending غیرفعال می‌ماند تا تأیید TOTP؛ retry محدود برای حساب pending و اجرای مجدد پس از تکمیل، fail-closed است.
- مدیریت خطا جزئیات استثنا را در پیام log پنهان می‌کند و نوع استثنا را ثبت می‌کند؛ رمز و راز در آرگومان‌ها قرار نمی‌گیرند.
- Setup در Development + پرچم صریح + Windows فعال می‌شود؛ محدودیت peer/Host loopback، Origin، antiforgery، challenge کنسول، توکن یک‌بارمصرف Provision و rate limit در مسیرها/تست‌های موجود دیده می‌شود. آزمون HTTP setup برای Windows در CI فعلی موفق است.

**ریسک/شکاف باقیمانده در راهنمای secret #815:**

راهنمای نهایی دیگر secret رمزنگاری‌شده تولید نمی‌کند؛ از اپراتور می‌خواهد یک مقدار «حداقل ۳۲ نویسه‌ای» انتخاب کند، آن را با `Read-Host -AsSecureString` بگیرد، سپس برای متغیر محیطی به رشتهٔ plaintext تبدیل کند و همان مقدار را در prompt مخفی برنامه دوباره وارد کند. این از static `RandomNumberGenerator.GetBytes(int)` ناسازگار با Windows PowerShell 5.1 اجتناب می‌کند و secret را چاپ/Log نمی‌کند، اما **طول به‌تنهایی تصادفی‌بودن یا ۲۵۶ بیت entropy را تضمین نمی‌کند**. C# نیز فقط طول بایتی را می‌سنجد، نه entropy را. تست جدید فقط وجود `Read-Host`/prompt و نبود آن overload را به‌صورت متن بررسی می‌کند؛ تولید CSPRNG را assert نمی‌کند. بنابراین ادعای «راز تصادفی» در توضیحات قدیمی/کد با راهنمای نهایی هم‌راستا نیست.

پیشنهاد برای حل: به جای انتخاب دستی، تولید با CSPRNG سازگار با PS 5.1 (`RandomNumberGenerator.Create()` و بافر ۳۲ بایتی) و انتقال محلی بدون echo به prompt؛ پاک‌سازی env/متغیر و material انتقالی در `finally`. این تغییر به بررسی مالک کد و آزمون script واقعی نیاز دارد؛ در این مأموریت انجام نشد.

### ۳.۳ Coverage و موارد fail-closed

- `VendorBootstrapIntegrationTests` پوشش SQL Server برای دو bootstrap هم‌زمان و ایجاد دقیقاً یک مدیر MFA، secret ناموجود و مقایسهٔ secret دارد. آزمون یکپارچه در نبود `FARANO_VENDOR_TEST_SQLSERVER` به‌صورت skip خارج می‌شود.
- در تست‌های موجود مورد صریحی برای precedence منبع اتصال فرمان (`configured` بر `Credential Manager`، fallback به مقدار ذخیره‌شده، و exit=2 در نبود هر دو) پیدا نشد؛ CodeRabbit نیز همین gap را در pre-merge checks مطرح کرده بود.
- `VendorDevelopmentSetupHttpMatrixTests` موارد Origin/challenge/antiforgery، توکن paired و مصرف یک‌بار، no-store، disallowed SQL target و rate limit را پوشش می‌دهد؛ کلاس برای Windows شرط اجرا دارد. چک Windows setup matrix در GitHub موفق است.
- `VendorDevelopmentDatabaseSetupExposureTests` نبود API در حالت غیرفعال/non-Windows و ردشدن سطح Setup را پوشش می‌دهد؛ تست صریح full-host برای اینکه endpoint setup پشت سیاست مدیر/MFA باقی بماند پیدا نشد.
- `VendorLocalStartupConfigurationTests` دربارهٔ ASCII بودن پیام‌های کنسول و راهنمای secret به خواندن سورس متکی است؛ برای پیام‌ها brittle است و رفتار واقعی prompt یا Secret logging را مستقیماً اجرا نمی‌کند.
- تست صریح bootstrap برای ورودی نامعتبر، اجرای مجدد بعد از موفقیت، قطع در مراحل DB/MFA، rollback/audit در خطای DB و اثبات عدم درج secret در log در فهرست تست‌های bootstrap پیدا نشد. برخی کنترل‌ها در کد و تست‌های دیگر هستند؛ این موارد به‌عنوان **شکاف regression قابل‌بررسی** ثبت شده‌اند، نه اثبات آسیب‌پذیری.

### ۳.۴ PowerShell، UX و دارایی‌ها

- `Read-Host -AsSecureString` در راهنمای نهایی برای Windows PowerShell 5.1 قابل استفاده است؛ آزمون واقعی `powershell.exe`/`pwsh` در این محیط ممکن نبود.
- Setup page از فایل‌های محلی embedded CSS/JS استفاده می‌کند؛ `<script>` و `<link>` مسیرهای same-origin هستند. استفاده از CDN برای CSS، JS، فونت یا آیکون در Setup page یافت نشد.
- فرم فارسی/RTL و `dir="ltr"` برای ورودی SQL دارد؛ #815 پیام‌های انگلیسی کنسول را برای code page سازگار می‌کند. از source فقط نمی‌توان کیفیت بصری breakpoints، Keyboard Navigation و تجربهٔ واقعی Visual Studio را تأیید کرد؛ screenshot/browser test اینجا اجرا نشد.

## ۴. Build و وضعیت Bundle

روی snapshot مستقل و read-only از commit `01015cfb` (خارج از درخت Git کاری):

| دستور | نتیجهٔ واقعی |
|---|---|
| `npm ci --ignore-scripts --no-audit --no-fund` | موفق؛ 341 package |
| `npm run typecheck` | موفق |
| `npm test` | موفق؛ 10 فایل و 84 تست |
| `npm run build` | موفق؛ Vite build شد |

با این حال، archive خود PR #815، `wwwroot/index.html` با bundleهای `index-BWPNyls1.js` و `index-CzZzChU9.css` را ارجاع می‌دهد. Build تازه روی همان source، فایل index جدید با `index-BJDf09Ov.js` و `index-Rk5KZpvo.css` تولید کرد. رشته‌های راهنمای bootstrap (`Read-Host` و prompt) در JS تازه وجود داشتند اما در bundle commit‌شده نبودند. PR #815 در فهرست فایل‌های تغییرکرده `Vendor.Host/wwwroot/**` را ندارد. بنابراین تغییرات `App.tsx` در build خروجی موجود در PR قابل مشاهده نیستند تا bundle تازه تولید و commit شود.

این بررسی build را فقط در snapshot `/tmp/vendor-pr815-review` اجرا کرد؛ هیچ bundle در مخزن یا شاخهٔ PR نوشته نشد. عدم همگامی bundle یک مانع انتشار است، هرچند build و تست source موفق‌اند. چون #812 نیز همان `wwwroot` را تغییر می‌دهد، ترتیب نهایی باید با مالک آن هماهنگ شود و bundle فقط یک بار از source نهایی تولید شود.

## ۵. تست‌های این مأموریت و محدودیت‌های محیط

- تست/Build مستقل React در snapshot #815: **PASS**، همان‌طور که در بالا آمده است.
- در `PATH` این sandbox، `dotnet`، `powershell`، `pwsh` و `docker` موجود نیستند.
- ازاین‌رو `dotnet build/test`، اجرای SQL Server integration tests محلی، اجرای واقعی PowerShell 5.1، تست Visual Studio و screenshot مرورگر اجرا نشدند؛ نتیجهٔ هیچ‌کدام موفق فرض نشده است.
- وضعیت CI GitHub برای #813/#815 واقعی و سبز است؛ اما از این status به‌تنهایی نمی‌توان نتیجه گرفت تست SQL Server که skip اختیاری دارد واقعاً در همان اجرا به SQL Server وصل شده است.

## ۶. تصمیم پیشنهادی و طرح ادغام ایمن

### انتخاب هدف: A — #815 مبنا، با انتقال گزینشی #813

دلیل، صرفاً جدیدتر بودن #815 نیست: این PR علاوه بر مسیر ریشه، اجرای bootstrap، fallback اتصال ذخیره‌شده، راهنمای first-admin و regressionهای بیشتری دارد؛ #813 تقریباً پیاده‌سازی مستقل آن قابلیت‌ها را ندارد و عمدتاً navigation/runbook را هدف می‌گیرد. پیاده‌سازی دوم در فایل‌های مشترک هزینهٔ merge و خطر دو تجربهٔ Setup ایجاد می‌کند.

**حفظ شود از #815:** منطق فعلی command bootstrap، ترتیب منبع اتصال، guardهای Setup، ریشهٔ واحد در launch profile، راهنمای admin و تست‌های جدید؛ پس از بررسی امنیت entropy و تولید bundle نهایی.

**حفظ/منتقل شود از #813:** runbook مستقل و راهنمای دقیق Named Instance و port (`SERVER\\INSTANCE` و `SERVER,PORT`) به ورودی Setup/README. توضیحات runtime save و troubleshooting مفید آن نیز پیش از حذف یا کنارگذاشتن PR باید با README #815 تطبیق داده شود.

**حذف/جلوگیری شود:** پیاده‌سازی موازی launch/static page در ادغام هر دو PR؛ محتوای تکراری/متناقض در `WORK_LOG`; هرگونه ادعای «bootstrap secret تصادفی» تا وقتی واقعاً با CSPRNG تولید نشود؛ bundle قدیمی `wwwroot`.

### توالی اجرایی پیشنهادی برای مالک PRها

1. مالکیت و مجوز تغییر #815/#813 به‌صورت صریح بین نویسنده و عامل Claude/عامل‌های دیگر تعیین شود. تا آن زمان کد هر دو دست‌نخورده بماند.
2. #815 به‌عنوان مبنا انتخاب شود؛ Runbook و راهنمای named-instance از #813 به آن منتقل شوند، بدون cherry-pick کور یا overwrite تاریخچه.
3. تولید secret به CSPRNG سازگار با PowerShell 5.1 و انتقال بدون echo اصلاح شود؛ تست منبع/رفتار به‌جای صرفاً string assertion افزوده شود.
4. regressionهای connection-source precedence، route واقعی root در setup-only/full-host، full-host auth policy، invalid/retry/DB failure/audit/no-secret-log bootstrap اضافه یا با شواهد موجود تأیید شوند.
5. React build تولید و `wwwroot` به‌روزرسانی شود؛ با توجه به #812، bundle باید از source یکپارچه و پس از تثبیت آن ساخته شود.
6. اجرا روی Windows واقعی: `dotnet build/test`، setup HTTP matrix، SQL Server integration با دیتابیس disposable، PowerShell 5.1 script، و بررسی مسیرها در Visual Studio؛ سپس screenshot در desktop/mobile/RTL.
7. قواعد `main-protection`، approvals، threadها و checks روی HEAD نهایی دوباره بررسی شوند. این handoff هیچ مجوزی برای merge یا close ایجاد نمی‌کند.

## ۷. وضعیت تغییرات این مأموریت

- **شاخهٔ کاری LMArena:** `arena/88cd1464-accounting` (مطابق شاخهٔ ثابت محیط).
- **تغییر کد:** ندارد.
- **تغییر مستندات:** فقط همین handoff جدید؛ اسناد مشترک تغییر نکردند.
- **Commit/Push/PR جدید:** انجام نشد.
- **PRهای #813/#815:** باز باقی ماندند؛ هیچ‌کدام merge یا close نشدند.
