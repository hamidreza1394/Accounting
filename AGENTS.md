# دستورالعمل الزامی Agentها و توسعه‌دهندگان

این فایل قرارداد کاری مخزن است. هیچ Agent نباید پیش از مطالعه آن و اسناد مرتبط، کدنویسی را آغاز کند. اگر ابزار از `AGENTS.md` پشتیبانی خودکار ندارد، متن این فایل باید صریحاً در پرامپ شروع کار به آن ارجاع داده شود.

## 1) ترتیب اجباری شروع هر وظیفه
1. `AGENTS.md` را کامل بخوان.
2. `docs/INDEX.md` (نقطه شروع مستندات و ترتیب منابع حقیقت)، سپس `docs/PROJECT_STATUS.md`، `docs/ROADMAP.md`، `docs/ARCHITECTURE.md`، `docs/DECISIONS.md` و `docs/WORK_LOG.md` را بخوان.
3. بر اساس کار، `docs/CODING_STANDARDS.md`، `docs/SECURITY.md`، `docs/TESTING.md`، `docs/DATABASE.md`، `docs/DEVELOPMENT.md` و `docs/REPOSITORY_AUDIT.md` را نیز بخوان.
4. `git status --short`، شاخه فعلی، تغییرات اخیر، Solution، پروژه‌های مرتبط و تست‌ها را بررسی کن. تغییرات کاربر را پاک، reset یا stash نکن مگر با اجازه صریح.
5. Issue را بخوان و پیش از تغییر، هدف، محدوده، معیارهای پذیرش، ریسک و برنامه تست را خلاصه کن.
6. اگر مخزن، مستندات و کد تناقض دارند، یا تصمیم روی داده/امنیت/معماری اثر جدی دارد، قبل از تغییر گزارش بده و تصمیم را حدس نزن.

## 2) قواعد غیرقابل مذاکره
- چارچوب هدف در شاخه مهاجرت فعلی `net10.0` و زبان C# 14 است؛ برای توسعه رسمی از Visual Studio 2026 نسخه 18.0 یا بالاتر استفاده شود.
- .NET 10 LTS تا نوامبر 2028 پشتیبانی می‌شود؛ تغییر Target Framework باید در Issue و تصمیم معماری ثبت و با CI تأیید شود.
- صفحات موجود (از جمله ورود) Razor Pages هستند و رابط کاربری جدید در `ClientApp` با React + TypeScript (strict) + Vite + Tailwind ساخته می‌شود (D-011). منطق دامنه و Use Case را نه در PageModel انباشته کن و نه در کلاینت React؛ کلاینت فقط از `/api/v1` می‌خواند. جابه‌جایی کد قدیمی باید تدریجی، قابل بازبینی و همراه تست باشد و صفحه Razor تا تأیید جایگزین حذف نشود.
- دسترسی به داده هر `Company` فقط از طریق `Infrastructure.Tenancy.CompanyAccessService` و عضویت فعال در دیتابیس تعیین شود؛ در مدل هدف D-087، `Tenant` مرز مالکیت/جداسازی داده مشتری و `Company` شرکت عملیاتی داخل آن است. `TenantId` و `CompanyId` از context معتبر سمت سرور به دست می‌آیند و هیچ‌کدام از ورودی کلاینت یا Claim به‌تنهایی قابل اعتماد نیستند. این اصل الزام D-013 را حفظ می‌کند. API هم‌مبدأ با Cookie و Anti-forgery است؛ توکن در `localStorage` ذخیره نکن (D-012).
- هیچ وابستگی زمان اجرا برای CSS/JS/فونت/آیکون از CDN یا اینترنت خارجی مجاز نیست. دارایی‌های وب باید در `Server/wwwroot/lib/` یا پوشه استاتیک محلی پروژه باشند. لینک‌های معمول به سایت‌های بیرونی در محتوای صفحه، به‌خودی‌خود CDN محسوب نمی‌شوند.
- هر کار رابط کاربری در `ClientApp` باید `docs/UI_COMPONENTS.md` (D-048 و D-049) را رعایت کند: قواعد طراحی/سرعت/ویژوال و قاعدهٔ محلی‌سازی (هر کامپوننت، کتابخانه، فونت، آیکون و تصویر ابتدا داخل پروژه قرار می‌گیرد و در زمان اجرا از هیچ لینک بیرونی خوانده نمی‌شود). پیش از انتخاب یا افزودن کتابخانهٔ جدول، نمودار، تاریخ یا پیوت (و هنگام اجرای مهارت اختیاری `ui-ux-pro-max`) `docs/UI_LIBRARIES.md` (D-049، D-050) را بخوان؛ توکن‌ها، فونت و آیکون پروژه همیشه مقدم‌اند. افزودن وابستگی یا منبع تصویر جدید بدون توجیه، تأیید مالک و ADR ممنوع است. این قاعده برای همهٔ ابزارها و Agentها (Claude، Codex، Copilot، Cursor) و انسان‌ها یکسان است.
- ارتقای نسخه LibMan فقط با به‌روزرسانی واقعی فایل‌های محلی، بررسی مجوز، ثبت نسخه و تست UI معتبر است. صرف تغییر `libman.json` بدون به‌روزرسانی فایل‌های توزیع‌شده ممنوع است.
- نسخه‌های NuGet در `Directory.Packages.props` مدیریت می‌شوند؛ در `.csproj` نسخه را تکرار نکن. بسته‌های EF Core باید در یک خط نسخه سازگار باشند.
- اسرار، رمزها، توکن‌ها، کلیدهای فعال‌سازی و Connection Stringهای محرمانه را در Git قرار نده. در توسعه از User Secrets و در استقرار از Secret Store/Environment استفاده کن.
- هیچ تغییر امنیتی را با خاموش‌کردن Analyzer، حذف تست، یا تضعیف Validation «سبز» نکن.
- از `async`/`await` برای I/O استفاده کن و `CancellationToken` را در مرزهای مناسب منتقل کن. از `.Result`، `.Wait()` و اجرای هم‌زمان روی یک `DbContext` اجتناب کن.
- عملیات تغییردهنده داده باید ضد جعل درخواست (Anti-forgery) داشته باشد؛ مجوزدهی فقط در UI کافی نیست و باید سمت سرور بررسی شود.
- SQL خام فقط با پارامترسازی امن و دلیل مستند؛ هرگز ورودی را به SQL string الحاق نکن.
- Exception را بی‌صدا نبلع. خطاها را با `ILogger<T>` ثبت کن، ولی داده حساس/رمز/توکن را Log نکن.
- SOLID، DRY، KISS، YAGNI، SoC و DDD ابزار تصمیم‌اند، نه هدف مستقل. Design Pattern، Repository عمومی، MediatR، Event Bus، Microservices یا abstraction جدید را بدون نیازمندی واقعی اضافه نکن.
- نام‌گذاری و سبک جدید طبق `.editorconfig` و `docs/CODING_STANDARDS.md` باشد. فایل قدیمی را فقط در محدوده وظیفه هماهنگ کن؛ بازقالب‌بندی کل مخزن در PR عملکردی ممنوع.

## 3) قواعد تغییر و معماری
- هر وظیفه باید به GitHub Issue مشخص متصل باشد.
- روی شاخه مستقل کار کن؛ مستقیماً روی `main` کار یا Push نکن.
- PR کوچک و تک‌موضوعی باشد. تغییرات ناسازگار، تغییر Schema، تغییر احراز هویت یا تغییر API باید دلیل، اثر و راه بازگشت داشته باشند.
- Domain نباید به Server یا Infrastructure وابسته شود. جهت وابستگی لایه‌ها را در `docs/ARCHITECTURE.md` رعایت کن.
- `DbContext` و سرویس‌های وابسته به درخواست معمولاً Scoped هستند؛ Singleton نباید `DbContext` یا state مختص درخواست نگه دارد.
- Configuration از Configuration Providers و Options Pattern دریافت شود؛ مقدار عملیاتی را در کد hardcode نکن.
- ViewModel/DTO را از Entity پایگاه داده جدا نگه دار، به‌ویژه در ورودی‌های کاربر.
- Migration را دستی حذف یا بازنویسی نکن، مگر در شاخه‌ای که هنوز منتشر/اشتراک‌گذاری نشده و تصمیم مستند باشد.

## 4) آزمون و کنترل کیفیت
- پیش از تغییر، رفتار فعلی را در حد ممکن مشخص کن؛ پس از تغییر تست‌های مربوط را اضافه یا اصلاح کن.
- برای منطق دامنه/کاربردی تست واحد؛ برای EF/SQL/Auth/Middleware تست Integration؛ برای مسیرهای حیاتی تست End-to-End مناسب انتخاب کن.
- Restore، Build و Test را اجرا کن. اگر ابزار/شبکه/SDK در دسترس نیست، دقیقاً بگو اجرا نشده؛ نتیجه را جعل نکن.
- دستورات مرجع:
  ```bash
  dotnet restore Template.sln
  dotnet build Template.sln --no-restore --configuration Release
  dotnet test Template.sln --no-build --configuration Release
  python3 scripts/check_static_assets.py
  # کلاینت React
  cd ClientApp && npm ci && npm run typecheck && npm test && npm run build && npm run check:offline
  ```
- در Claude Code Cloud `dotnet` از پیش نصب نیست: `scripts/dev/install-dotnet.sh` (Hook `SessionStart` آن را خودکار اجرا می‌کند) SDK مورد نیاز `global.json` را نصب می‌کند و `scripts/dev/test-sqlserver.sh up` یک SQL Server 2022 آزمایشی ایزوله در Docker می‌سازد؛ جزئیات و محدودیت‌ها در `docs/DEVELOPMENT.md` بخش «Claude Code Cloud». تست‌های SQL Server/E2E را فقط وقتی «موفق» بنویس که واقعاً روی SQL Server اجرا شده باشند.
- برای تغییر دیتابیس، بررسی migration، مدل و رفتار روی SQL Server را هم گزارش کن. Build موفق به معنی صحت عملکردی یا امنیتی کامل نیست.

## 5) مستندسازی و تحویل اجباری
- فایل‌های مستندات متأثر را در همان PR به‌روزرسانی کن.
- گزارش هر وظیفه را در `docs/handoffs/ISSUE-<number>-<short-name>.md` بساز؛ قالب `docs/handoffs/TEMPLATE.md` را استفاده کن. اگر Issue واقعی هنوز شماره ندارد، `UNNUMBERED` بنویس و شماره جعلی نساز.
- خلاصه گزارش را به انتهای `docs/WORK_LOG.md` اضافه کن؛ سابقه قبلی را پاک یا بازنویسی نکن.
- `docs/PROJECT_STATUS.md` را فقط بر اساس وضعیت تأییدشده به‌روز کن.
- در تحویل بنویس: Issue، خلاصه، فایل‌های تغییرکرده، تصمیمات، دستورات و نتایج تست واقعی، تست‌های اجرا‌نشده، ریسک‌ها، کارهای باقی‌مانده و شناسه PR/Commit در صورت وجود.
- پیش از پایان، `git diff --check` و بازبینی نهایی diff را انجام بده. فایل تولیدی، اسرار، bin/obj و تغییر نامرتبط را وارد PR نکن.

## 5.1) وضعیت‌ها و منبع حقیقت (D-030)
- ترتیب منابع حقیقت در تناقض: (۱) کد در Commit مبنا، (۲) نتایج CI/تست، (۳) تصمیم صریح کارفرما، (۴) PR ادغام‌شده و تاریخچه، (۵) مستندات، (۶) پیشنهاد Agentها. اختلاف کد با ADR را «انحراف پیاده‌سازی» ثبت کن؛ ADR را بی‌صدا تغییر نده.
- واژگان وضعیت: `Accepted`، `Implemented`، `Verified`، `Proposed`، `NeedsApproval`، `Deprecated`، `Blocked`، `NotImplemented`. گفته داخل چت، فایل تست یا Migration دلیل اجرای موفق یا اعمال‌شدن نیست.
- ADR جدید با شماره بعدی واقعی و قالب همان سند ثبت شود؛ شماره بعدی همیشه از انتهای `docs/DECISIONS.md` خوانده می‌شود و هرگز از یک عدد ثابت در این سند یا از حافظه حدس زده نمی‌شود (این سند عمداً شماره جاری را ذخیره نمی‌کند)؛ شماره‌های موجود را تغییر نده. واژگان `Deferred` و `Rejected` نیز مجازند.

## 5.3) مرزهای Tenant، Company و گروه شرکتی (D-033..D-038، D-087)
- مدل هدف D-087: Tenant مرز مالکیت و جداسازی داده مشتری/فضای کاری است؛ Company شرکت حقوقی/عملیاتی داخل همان Tenant است. هر Company دقیقاً به یک Tenant تعلق دارد و هر Tenant می‌تواند یک یا چند Company داشته باشد. TenantId و CompanyId مستقل‌اند.
- Shared Database چند Tenant را در یک DB و Dedicated Database یک Tenant را در DB مستقل نگه می‌دارد؛ مدل منطقی و authorization در هر دو یکسان است. دیتابیس اختصاصی مجوز حذف TenantId یا دورزدن کنترل سمت سرور نیست.
- وضعیت کد (D-140): Entity `Tenant` در Core وجود دارد و داده‌های پایه و جدول‌های Trade دو شناسهٔ مستقل `TenantId` و `CompanyId` دارند. `Company.TenantId` هنوز nullable است (گذار D-092)؛ Trade برای شرکت بدون Tenant دسترسی نمی‌دهد. هر Rename، backfill یا Migration جدید دیگر همچنان تأیید صریح می‌خواهد.
- CustomerBoundaryId طبق D-038 شناسه‌ای مستقل و opaque برای محدودکردن روابط گروهی/مالکیت است؛ نه TenantId است و نه CompanyId. از CustomerBoundaryId، عضویت CorporateGroup یا OwnershipRelationship برای ساخت/حدس Tenant استفاده نکن.
- دسترسی هر Company از CompanyAccessService (عضویت فعال + مجوز نقش) تعیین می‌شود. در مدل هدف، تعلق Company به Tenant نیز از رابطه معتبر دیتابیس resolve و کنترل می‌شود؛ شناسه کلاینت یا Claim به‌تنهایی مجوز نیست. هر query، mutation، export، attachment، report و job باید scope مناسب Tenant و در داده company-owned، Company را صریحاً اعمال کند.
- عضویت شرکت در گروه هیچ دسترسی داده‌ای نمی‌دهد. هر مجوز گروه از CompanyAccessService.HasPermissionAsync و طبق docs/CORPORATE_GROUPS.md بخش ۵ سنجیده شود؛ گزارش گروه مجوز در همه شرکت‌های محدوده می‌خواهد.
- تا وجود دفتر و نگاشت کدینگ، عدد مالی تجمیعی/تلفیقی تولید یا ادعا نکن.

## 5.2) لایسنس و مدل تجاری
- وضعیت Licensing/Vendor مرحله‌ای و جزئی است، نه `NotImplemented` کلی: D-059/D-060 پذیرفته شده‌اند و بخشی از قرارداد v2، Vendor control-plane، provisioning، maker-checker، revocation و amendment در `main` وجود دارد؛ وضعیت دقیق و محدودیت‌ها در `docs/PROJECT_STATUS.md` و `docs/LICENSING*.md` است. تغییر schema/Migration دیتابیس مشتری، consumer سمت مشتری، provider Production یا workflow تجاری جدید فقط در Issue/PR مستقل با دامنه و تأیید صریح مربوط انجام شود؛ CompanyReference یا entitlement شرکت‌محور را بدون binding معتبر به Company محلی تبدیل نکن.
- `ActivationKeysHandlerMiddleware` کد مرده است (D-028)؛ دوباره وصلش نکن و آن را لایسنس معرفی نکن.
- کلید خصوصی صدور، رمز یا داده واقعی هرگز در Git، بسته مشتری، Log یا گزارش نیاید. لایسنس تجاری با مجوز عملیاتی کاربر یکی نیست (D-025). ادعای مصونیت مطلق در نصب آفلاین نکن.

## 6) معیار پایان وظیفه
کار فقط وقتی آماده ادغام است که معیارهای پذیرش بررسی شده، تست‌ها و محدودیت‌های محیط صادقانه گزارش شده، مستندات هماهنگ و diff قابل بازبینی باشد. تأیید نهایی و Merge با مسئول مخزن است.


## 7) هماهنگی چند Agent
- پیش از تقسیم کار بین Codex، Copilot یا Agentهای دیگر، docs/AGENT_COORDINATION.md را بخوان.
- پرامپ عمومی در docs/AGENT_START_PROMPT.md است؛ برای هر ابزار از docs/prompts/CODEX_PROMPT.md یا docs/prompts/COPILOT_PROMPT.md استفاده کن.
- هر Agent فقط Issue و شاخه خودش را تغییر دهد. Git/PR و فایل handoff منبع حقیقت تحویل هستند؛ به خلاصه چت به‌تنهایی اتکا نکن.
- هم‌زمان چند Agent را روی یک working tree مشترک به تغییر فایل‌های هم‌پوشان وادار نکن. مالکیت فایل و ترتیب ادغام را پیشاپیش مشخص کن.
- ادغام توسط Maintainer انجام می‌شود. Agent مجاز نیست بدون اجازه صریح PR خود را merge کند.


## کتابخانهٔ مهارت‌های مشترک Agentها (افزوده 2026-10-26)
- مرجع اصلی کشف مهارت‌ها: https://github.com/VoltAgent/awesome-agent-skills ؛ این مخزن صرفاً فهرست است و مهارت‌های آن باید قبل از استفاده بررسی شوند.
- پیش از هر وظیفه، مهارت مرتبط را از کتابخانه انتخاب و منبع اصلی را در صورت نیاز بخوان؛ هرگز ادعا نکن مهارتی نصب یا اجرا شده مگر شواهد واقعی وجود داشته باشد.
- دستورالعمل عملیاتی مشترک: `.agents/skills/faranou-engineering/SKILL.md`؛ نسخه‌های سازگار در `.claude/skills/`, `.github/skills/` و `.cursor/skills/` قرار دارند.
- ماتریس مهارت‌ها و محدودیت‌ها: `docs/AGENT_SKILL_LIBRARY.md`.
- این راهنما باید در هر PR مرتبط رعایت شود: ASP.NET Core 10، امنیت و threat model، diff review، تست متناسب با نسخه‌های موجود، Persian RTL/local assets، عدم تغییر Migration مشتری بدون تأیید، و گزارش شواهد واقعی تست/CI.
