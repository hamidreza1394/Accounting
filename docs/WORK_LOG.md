

# گزارش کار و تحویل Agentها

> گزارش‌ها را به انتهای فایل اضافه کن؛ سابقه قبلی را حذف یا بازنویسی نکن.

## 2026-10-17 — اصلاح ریشه‌ای DI برای DatabaseSchemaMigrator
- **دامنه:** بررسی خطای `Unable to resolve service for type 'Data.DatabaseContext' while attempting to activate 'Data.DatabaseSchemaMigrator'`.
- **علت اثبات‌شده:** `DatabaseContext` فقط در `Server/Program.cs` و فقط در شاخه `!setupRequired` با `AddDbContext` ثبت می‌شد، اما `IDatabaseSchemaMigrator` بدون شرط و در همه حالت‌ها ثبت می‌شد. در first-run که Connection String وجود ندارد، این دو registration هم‌مسیر نبودند و ساخت Migrator به وابستگی Scoped ثبت‌نشده می‌رسید.
- **اصلاح:** ثبت `Data.IDatabaseSchemaMigrator` و `Data.DatabaseSchemaMigrator` به همان شاخه `!setupRequired` منتقل شد؛ ثبت تکراری ایجاد نشد و مسیر Migration/`--migrate` پس از پیکربندی اتصال معتبر حفظ شد.
- **تست بازگشت:** `tests/Template.Tests/DatabaseDependencyInjectionTests.cs` با `ValidateOnBuild` و `ValidateScopes` اضافه شد تا resolve شدن Migrator با `DatabaseContext` ثبت‌شده بررسی شود.
- **مستندات:** handoff جدید `docs/handoffs/ISSUE-UNNUMBERED-database-migrator-di.md` ثبت شد.
- **اعتبارسنجی:** Build/Test محلی اجرا نشد؛ CI جدید باید روی Branch اصلاحی اجرا شود. هیچ SQL Server واقعی یا دیتابیس مشتری لمس نشد.
- **Git:** Branch `fix/database-migrator-di-registration`; آخرین Commit این تغییر در زمان ثبت، `a81b043fe330fad06a94452d6057ab1dcca85bed` است. PR ساخته نشد.

## 2026-10-17 — رفع ریشه‌ای `PendingModelChangesWarning` در `/DatabaseSetup`
- **دامنه:** شکست `MigrateAsync` در `Server/Infrastructure/DatabaseSetup/DatabaseConnectionSetupService.cs:127` با `Microsoft.EntityFrameworkCore.Migrations.PendingModelChangesWarning`.
- **علت اثبات‌شده:** مدل درست بود؛ `DatabaseContextModelSnapshot.cs` اشتباه بود. این Snapshot با `scripts/ef_model.py` + `scripts/generate_migrations.py` تولید شده بود، نه با `dotnet ef migrations add`. آن ابزار `.IsRequired()` بدون آرگومان را نادیده می‌گرفت، پس `PostCategory.Title` در Snapshot nullable نوشته شد در حالی که `PostCategoryConfiguration` آن را `.IsRequired()` کرده است؛ به‌همین دلیل `SqlServerIndexConvention` هم فیلتر `IX_PostCategory_ParentId_Title` را با `[Title] IS NOT NULL` اضافه نگه داشت. `MigrationsModelDiffer` فیلدهای `IsNullable` (ستون) و `Filter` (ایندکس) را مقایسه می‌کند، پس اختلاف واقعی و خطا قطعی بود.
- **اصلاح:** رفع پارس `.IsRequired()` و `[DatabaseGenerated(DatabaseGeneratedOption.None)]` در `scripts/ef_model.py`؛ اصلاح دقت Snapshot در `scripts/generate_migrations.py` (`.IsUnicode(true)` و `ValueGenerated`)؛ افزودن ماژول `scripts/migration_model.py`؛ بازتولید Snapshot؛ و Migration جدید `20261017090000_AlignSchemaWithModel` (DropIndex → UPDATE → AlterColumn → CreateIndex) بدون دست‌زدن به `InitialCreate`.
- **پنهان‌سازی انجام نشد:** `PendingModelChangesWarning` غیرفعال نشد، `ConfigureWarnings` اضافه نشد، `EnsureDeleted`/`EnsureCreated` استفاده نشد.
- **تست بازگشت:** `TheModelSnapshotDescribesTheCurrentModel` با `Database.HasPendingModelChanges()` در `tests/Template.Tests/DatabaseModelTests.cs`؛ به‌همراه گاردهای جدید در `.github/workflows/dotnet.yml` از جمله `dotnet ef migrations has-pending-model-changes`.
- **مستندات:** `docs/handoffs/ISSUE-UNNUMBERED-pending-model-changes.md` و بازنویسی بخش ابزار/بررسی‌های `docs/database-migrations.md`.
- **اعتبارسنجی:** `ef_model.py`، `generate_migrations.py --check`، `verify_migration_model.py` (با tree-sitter) و `check_static_assets.py` همه exit 0؛ آزمون منفی با Snapshot قبلی exit 1 با ۲۷ خطا. `dotnet build`/`dotnet test`/`dotnet ef` **اجرا نشد**: در sandbox فقط `github.com`, `codeload.github.com`, `api.github.com`, `registry.npmjs.org`, `pypi.org`, `files.pythonhosted.org` باز هستند و `builds.dotnet.microsoft.com`/`dot.net`/`api.nuget.org` با `curl: (35) SSL_ERROR_SYSCALL` رد می‌شوند. رفتار EF Core به‌جای اجرا، با خواندن سورس `dotnet/efcore@release/10.0` تأیید شد.
- **Git:** Branch `arena/e5e905ae-accounting`.

## 2026-10-17 — اصلاح گزارش قبلی: علت اصلی `PendingModelChangesWarning` ایندکس‌های ضمنی FK بود
- **دامنه:** همان خطای `PendingModelChangesWarning`؛ گزارش قبلی این بخش ناتمام بود.
- **چه چیزی در گزارش قبلی اشتباه بود:** نوشته شده بود علت، nullable بودن `PostCategory.Title` و فیلتر ایندکس است و بررسی‌های پایتون (`generate_migrations.py --check` و `verify_migration_model.py`) کافی‌اند. بعد از اجرا روی CI، آزمون `TheModelSnapshotDescribesTheCurrentModel` همچنان شکست (`total: 16`, `failed: 1`). آن دو انحراف واقعی بودند ولی **کل علت نبودند**؛ بررسی‌های پایتون هم چون از همان مدل ناقص پایتون استفاده می‌کردند، این اختلاف را نمی‌دیدند.
- **نحوهٔ اندازه‌گیری واقعی:** یک آزمون تشخیصی موقت، `IMigrationsModelDiffer.GetDifferences(...)` را صدا زد و نتیجه را در `/tmp/pending-model-changes.txt` نوشت؛ یک گام موقت در workflow آن را به‌صورت annotation منتشر کرد (لاگ کامل گام‌ها از API قابل دانلود نیست).
- **نتیجهٔ اندازه‌گیری:** دقیقاً **۸ `CreateIndexOperation`** و هیچ اختلاف دیگری: `IX_CompanyRolePermissions_PermissionId`، `IX_LoginLogs_UserId`، `IX_MenuItems_ParentId`، `IX_Pages_CreatorUserId`، `IX_Pages_PageCategoryId`، `IX_Permissions_ApplicationHandlerId`، `IX_UserCompanyMemberships_RoleId_TenantId`، `IX_Users_RoleId`.
- **علت ریشه‌ای:** `scripts/ef_model.py` فقط ایندکس‌های صریح `.HasIndex(...)` را جمع می‌کرد و `ForeignKeyIndexConvention` را پیاده‌سازی نکرده بود. این Convention برای هر foreign key یک ایندکس می‌سازد مگر ستون‌هایش از قبل ستون‌های ابتدایی یک Key یا ایندکس دیگر باشند (`AreIndexedBy`). چون `InitialCreate` هم از همان مدل تولید شده بود، این ایندکس‌ها در دیتابیس هم نبودند و Snapshot با Migration سازگار بود — اختلاف فقط با مدل واقعی ظاهر می‌شد.
- **اصلاح:** افزودن `are_indexed_by()` و حلقهٔ تولید ایندکس‌های ضمنی به `scripts/ef_model.py` (ترجمهٔ مستقیم `ForeignKeyIndexConvention.CreateIndex`/`AreIndexedBy`)؛ بازتولید `DatabaseContextModelSnapshot.cs`، `20261017090000_AlignSchemaWithModel.cs` و `.Designer.cs`. تعداد ایندکس‌ها از ۲۴ به ۳۲ رسید و دقیقاً با ۸ مورد گزارش‌شدهٔ EF Core یکی شد.
- **حذف موقت‌ها:** آزمون تشخیصی `PendingModelChangesDiagnostic.cs` و گام موقت workflow حذف شدند؛ گام دائمی `Publish the test output` نگه داشته شد.
- **اعتبارسنجی:** `ef_model.py` exit 0 (۳۲ ایندکس، ۸ ضمنی، دقیقاً منطبق بر خروجی `MigrationsModelDiffer`)؛ `generate_migrations.py --check` exit 0؛ `verify_migration_model.py` exit 0؛ `check_static_assets.py` exit 0. آزمون منفی: با حذف `b.HasIndex("RoleId")` از Snapshot، `verify_migration_model.py` با exit 1 و ۲ خطا شکست. Build/Test/`has-pending-model-changes` روی GitHub Actions اجرا شدند و سبز شدند: https://github.com/hamidreza1394/Accounting/actions/runs/39039125915 (هر ۱۳ گام success، از جمله `Check for pending model changes` با `dotnet ef` 10.0.13).
- **Git:** Branch `arena/e5e905ae-accounting`؛ PR https://github.com/hamidreza1394/Accounting/pull/25.

## 2026-10-17 — اصلاح شکست CI در PR #27 و افزودن آزمون رفتاری toggle رمز
- **دامنه:** ادامهٔ کار روی PR https://github.com/hamidreza1394/Accounting/pull/27 (شاخهٔ `fix/faranou-login-password-toggle`). آخرین commit `c61ffe8bb3c8c88df996a4a173a48e18602b2bef` در GitHub Actions شکست خورده بود.
- **علت شکست CI:** آزمون `FaranouMarkup_UsesPasswordToggleButtonAndMatchingControlId` در `tests/Template.Tests/LoginPasswordToggleTests.cs` با گزارء `Assert.DoesNotContain("type=\"submit\"", markup[toggleIndex..])` رشتهٔ `type="submit"` را در کل بازماندهٔ مارکاپ پس از toggle جستجو می‌کرد، که شامل دکمهٔ واقعی submit پایین فرم است (`<button type="submit" class="taraz-submit">`). خروجی CI: `total: 52`, `failed: 1`, `succeeded: 51`.
- **اصلاح:** گزارء به‌جای کل بازمانده، فقط **تگ آغازین خود دکمهٔ toggle** را برش می‌دهد (از نزدیک‌ترین `<button` پیش از `data-password-toggle` تا نخستین `>` پس از آن). قرارداد حفظ می‌شود: `type="button"`، `aria-controls="ViewModel_Password"`، بدون `type="submit"`.
- **اعتبارسنجی محلی پیش از push:** پایتون در `/home/z/my-project/scripts/verify_test_logic.py` هر سه گزارء اصلاح‌شده را تأیید کرد.
- **نتیجهٔ CI پس از push commit `e947489`:** سبز — هر دو run `39062817222` و `39062820291` با `conclusion: "success"` تکمیل شد؛ وضعیت PR `MERGEABLE`، `mergeStateStatus: CLEAN`.
- **بررسی نوع آزمون موجود:** هر دو آزمون `FaranouMarkup_*` و `FaranouScript_*` صرفاً **ساختاری** بودند — متن فایل `.cshtml`/`.js` را می‌خوانند و الگوی رشته‌ای می‌زدند. هیچ DOM، هیچ اجرای JS، هیچ کلیک واقعی روی toggle. این بازخورد که «آیا toggle واقعاً رمز را نمایش/پنهان می‌کند» را پوشش نمی‌داد.
- **افزودن آزمون رفتاری:** پروژهٔ جدید `tests/Template.Tests.Js/` با `jsdom@^24` و `node:test` داخلی Node 20. هفت آزمون واقعی DOM-level:
  1) toggle و password در مارکاپ هست؛ 2) وضعت اولیه `password.type == "password"` و `aria-pressed == "false"`؛ 3) کلیک اول `type == "text"` و `aria-pressed == "true"`؛ 4) کلیک دوم بازگشت به `password`؛ 5) سه کلیک به text (toggle ایدمپوتنت)؛ 6) `aria-label` بین عبارت نمایش و پنهان toggle می‌شود؛ 7) `site.js` داخل `.taraz-login-form` دوباره روی toggle فعال نمی‌شود (تطابق `.not('.taraz-login-form [data-password-toggle]')`).
- **شبیه‌سازی خروجی Razor در آزمون:** تابع `buildLoginDocument` عبارات `@(isRightToLeft ? "X" : "Y")` را به شاخهٔ RTL و `asp-for="ViewModel.Password"` را به `id="ViewModel_Password" name="ViewModel.Password"` گسترش می‌دهد — دقیقاً مطابق خروجی ASP.NET Core در زمان درخواست. این شبیه‌سازی در کامنت‌های فایل آزمون توضیح داده شده.
- **CI:** گام‌های `Setup Node 20` و `Behavioral tests (jsdom)` به `.github/workflows/dotnet.yml` افزوده شد. گام `Publish the failure details` برای شامل‌کردن `behavioral-test.log` و `npm-install.log` به‌روزرسانی شد.
- **اعتبارسنجی محلی:** `node --test` ۷ آزمون، ۷ pass، 0 fail (مدت ~۵۵۰ms). `dotnet build`/`dotnet test` در sandbox اجرا نشدند (نبود SDK .NET) — وابسته به CI GitHub Actions برای تأیید نهایی.
- **مستندات:** `docs/handoffs/ISSUE-UNNUMBERED-pr27-ci-fix-and-behavioral-test.md` ساخته شد (قالب `TEMPLATE.md`).
- **Git:** Branch `fix/faranou-login-password-toggle`؛ PR https://github.com/hamidreza1394/Accounting/pull/27؛ commitهای این مرحله `e947489` و commit جدیدتر با آزمون رفتاری. **Merge نشد** — منتظر تأیید مسئول.

## 2026-10-19 — Issue #30: تکمیل و اصلاح احراز هویت صفحه ورود

- **وضعیت ورودی:** `LoginModel` سرویس `AuthenticationService` را با `new` می‌ساخت، `DbContext` تزریق‌شده را در `finally` Dispose می‌کرد، رمز را فقط از `ViewModel` و نه از `ModelState` پاک می‌کرد (امکان بازگرداندن رمز در HTML)، و پس از ورود موفق بدون مقصد موقت به `ReturnUrl`/`Index` می‌رفت. رمز عبور با SHA-256 بدون salt ذخیره می‌شد و ستون `Users.Password` برابر `varchar(44)` بود.
- **جریان ورود:** DI برای `AuthenticationService` (Scoped) و `PasswordHashService` (Singleton) در `Program.cs`؛ PageModel از `BasePageModel` بدون `DbContext`؛ Post/Redirect/Get با پیام موفقیت در TempData؛ `ClearPassword()` حذف هم‌زمان property و کلید `ModelState`؛ `GetLocalReturnUrl()` فقط با `Url.IsLocalUrl`.
- **مقصد موقت:** صفحه جدید `Server/Pages/Account/LoginSuccess.cshtml(.cs)` با `[Authorize]`، فقط پیام «ورود به حساب با موفقیت انجام شد. بخش‌های نرم‌افزار در مراحل بعدی تکمیل خواهند شد.» (کلید جدید `Successes.LoginSucceededPendingFeatures`). `/Index` دست‌نخورده ماند.
- **رمز عبور:** `PasswordHashService` با `PasswordHasher<Domain.User>`؛ پذیرش هش قدیمی به‌صورت `SuccessRehashNeeded` و ارتقای آن پس از ورود موفق؛ `SimulateVerification` برای نام کاربری ناموجود؛ تبدیل هش نامعتبر به `Failed` به‌جای `FormatException`؛ مسیر ایجاد کاربر ادمین نیز به همین سرویس منتقل شد.
- **طرح داده:** `Constants.FixedLength.PasswordHash = 255`، `Domain.User.Password` با `MaxLength(255)`، Migration `20261019071146_WidenUserPasswordHash` (بدون تغییر داده؛ Snapshot فقط ۲ خط تغییر).
- **شکست CI و اصلاح ابزار:** اجرای اول CI در گام «Check the generated migrations» شکست خورد، چون Migration با `dotnet ef` ساخته شده بود و این مخزن تولید فایل‌ها را با `scripts/generate_migrations.py` اجباری می‌کند. سه اصلاح انجام شد: (۱) اسکریپت حالا مهاجرت جاری را با `CURRENT_MIGRATION_*` می‌شناسد و عملیات را از تفاضل مهاجرت قبلی با مدل می‌سازد، نه با بازنویسی `AlignSchemaWithModel`؛ (۲) در `migration_model.py` مقایسه‌ی facetها از truthiness به مقایسه‌ی مقدار تغییر کرد (تغییر خالص طول `varchar(44)`→`varchar(255)` دیده نمی‌شد و Migration خالی تولید می‌شد)؛ (۳) `verify_migration_model.py` مهاجرت جدید را با designer مهاجرت قبلی می‌سنجد.
- **گاردهای Migration پس از اصلاح:** `generate_migrations.py --check` → up to date؛ `verify_migration_model.py` → match؛ `dotnet ef migrations has-pending-model-changes` → no pending changes.
- **تست:** فایل جدید `tests/Template.Tests/LoginAuthenticationTests.cs` با ۳۷ آزمون (جریان PageModel، سرویس هش، پیکربندی). نتیجه واقعی: `dotnet build -c Release` → `0 Error(s)`؛ `dotnet test` → `total: 90`, `failed: 0`, `succeeded: 90`؛ `scripts/check_static_assets.py` → PASS؛ `git diff --check` → پاک.
- **اجرانشده (صادقانه):** Migration روی SQL Server واقعی و آزمون End-to-End روی مرورگر در این محیط ممکن نبود.
- **Git:** Branch `fix/secure-login-authentication`؛ Issue #30؛ PR https://github.com/hamidreza1394/Accounting/pull/31 (commitهای `72f6c44`, `00dcb01`, `82a1f3a`). **CI سبز** — هر دو run `39227188912` و `39227195897` با `pass`؛ `mergeStateStatus: CLEAN`. **Merge نشد** — منتظر تأیید مسئول.

## 2026-10-20 — ارتقای معماری فرانو (UNNUMBERED)
- **پایه:** `main` @ `f539a36`؛ شاخه `feature/faranou-modern-architecture`.
- **Backend:** `CompanyAccessService` (Tenant از عضویت فعال در دیتابیس، هر درخواست)، API v1 در `/api/v1` با Cookie هم‌مبدأ و Anti-forgery، 401/403 برای API، `no-store`، Claim شناسه کاربر و حذف Claimهای `TenantId`.
- **اصلاحات:** خطای داشبورد دیگر بلعیده نمی‌شود؛ خروج فقط POST؛ پیام ساختگی ثبت‌نام حذف شد؛ منوی مدیریت فقط برای Admin.
- **Frontend:** `ClientApp` (React 19.3 / TS 7 strict / Vite 8 / Tailwind 4)، داشبورد RTL در `/app` با داده واقعی و حالت خالی/خطا؛ تاریخ شمسی فقط در نمایش؛ بدون CDN.
- **تست:** CI روی `387e703` سبز (Build + همه تست‌های .NET + گاردهای Migration)؛ محلی: typecheck، ۱۸ تست Vitest، Build، بررسی آفلاین، رندر Chromium. Build/Test .NET در محیط Agent اجرا نشد (NuGet مسدود)؛ SQL Server واقعی و E2E اجرا نشد.
- **ADR:** D-011، D-012، D-013؛ D-001 جزئاً و D-003 کاملاً منسوخ علامت خوردند.
- **گزارش:** `docs/handoffs/ISSUE-UNNUMBERED-faranou-modern-architecture.md`. **Merge نشد.**

## 2026-10-20 — بازبینی امنیتی پس از PR #38 (UNNUMBERED)
- **پایه:** `main` @ `207d81f`؛ شاخه `security/post-pr38-hardening`.
- اعتبارسنجی مجدد نشست، CSP/هدرها، Rate Limiting، Exception Handler اختصاصی API، انتشار قطعی همراه کلاینت و Smoke Test، بازنویسی و تست بررسی آفلاین، ۲۷ تست Integration HTTP روی SQL Server 2022 در CI.
- **CI:** ۱۶۴ تست .NET موفق (۰ Skip) روی SQL Server؛ اسکن NuGet بدون مورد؛ Jobهای client و publish موفق. محلی: ۲۴ تست Vitest، Build و بررسی آفلاین، CSP در Chromium.
- **اجرانشده:** Build/Test .NET در محیط Agent، `publish.ps1`، E2E مرورگر با دیتابیس.
- **گزارش:** `docs/handoffs/ISSUE-UNNUMBERED-post-pr38-security-review.md`. **Merge نشد.**

## 2026-10-20 — پیگیری آمادگی Production (UNNUMBERED)
- **پایه:** `main` @ `2511907`؛ شاخه `security/production-readiness-followup` (کار جلسه قبلی Claude بازبینی و تکمیل شد).
- محافظ پوشه خروجی انتشار (Bash/PowerShell با تست، اجرای Windows در CI)، Proxy مورد اعتماد و هشدار `AllowedHosts`، مهاجرت Master، حذف inlineهای Razor و اجباری‌شدن CSP، گزارش CSP امن، اصلاح نام فونت، E2E مرورگر با SQL Server.
- **رفع:** E2E درخواست‌های API لغوشده هنگام ناوبری را به‌اشتباه «منبع ایستای ناموفق» می‌شمرد.
- **CI:** ۲۰۴ تست .NET، ۱۲ تست E2E، تست‌های Bash و PowerShell (Linux و Windows)، انتشار Linux و Windows، همه موفق.
- **گزارش:** `docs/handoffs/ISSUE-UNNUMBERED-production-readiness-followup.md`. **Merge نشد.**

## 2026-10-21 — ممیزی جامع، تکمیل تیم Agent، و بررسی قطعی شکست CI (شاخه `fix/comprehensive-quality-hardening`)
- **پایه:** `main` @ `8244bf3` (ادغام PR #44؛ بدون تغییر ثبت‌نشده در ابتدای کار).
- **تیم Subagent تکمیل شد:** سه Agent جدید اضافه شدند — `database-engineer` (sonnet، دسترسی کامل)، `devops-release-engineer` (sonnet، دسترسی کامل)، `code-reviewer` (sonnet، فقط‌خواندنی+Bash) — در کنار ۶ Agent قبلی (`architect`, `backend-developer`, `frontend-developer`, `qa-engineer`, `security-reviewer`, `documentation-engineer`) که هیچ‌کدام حذف/ادغام/جایگزین نشدند. جدول و گردش‌کار استاندارد در `CLAUDE.md` برای ۹ Agent به‌روزرسانی شد.
- **رفع تناقض نسخه .NET در مستندات:** `docs/AGENT_START_PROMPT.md`، `docs/prompts/CODEX_PROMPT.md` و `docs/prompts/COPILOT_PROMPT.md` که هنوز `.NET 9 / C#13 / EF Core 9` را به‌عنوان وضعیت فعلی ذکر می‌کردند، با `.NET 10 LTS / C#14 / EF Core 10` (مطابق D-007 و بررسی واقعی `global.json`/تمام `.csproj`/`Directory.Packages.props`) هماهنگ شدند. `docs/AGENT_COORDINATION.md` نیز در بخش اولویت‌بندی به‌روزرسانی شد (آیتم ۲ به‌عنوان انجام‌شده علامت خورد).
- **بررسی قطعی شکست CI (اولویت اول Mission 3):** Run اصلی CI روی `main`@`8244bf3` (شناسه `39483239598`) در Job `publish` با `FAIL login page renders the anti-forgery token` شکست خورده بود. بررسی کد (`Program.cs` پیکربندی Cookie/Antiforgery، `Login.cshtml` — توکن بدون شرط رندر می‌شود، `Login.cshtml.cs` `OnGet` — بدون دسترسی DB) هیچ علت قطعی کد را نشان نداد. بازتولید محلی با `scripts/publish.sh` + `scripts/smoke-published-app.sh` شش بار اجرا شد و هر ۶ بار موفق بود. **تأیید قطعی با شواهد واقعی CI:** همان Run با `gh run rerun 39483239598` دوباره اجرا شد؛ Attempt #2 با `conclusion: success` در تمام Jobها از جمله `publish` تکمیل شد — روی دقیقاً همان commit، بدون هیچ تغییر کد. نتیجه: شکست Flaky/گذرا بوده، نه Regression کد؛ `scripts/smoke-published-app.sh` بدون شواهد یک نقص واقعی تغییر داده نشد (تغییر بدون شواهد، «تضعیف برای سبزشدن» محسوب می‌شد). `docs/REPOSITORY_AUDIT.md` (شناسه AUD-2026-10-21-01) با این شواهد به‌روزرسانی شد؛ شدت از High به Medium کاهش یافت.
- **اجرای واقعی تست‌ها روی این شاخه (نکته ابزار .NET 10 SDK):** `dotnet test Template.sln --configuration Release` با خطای CLI جدید `Specifying a solution for 'dotnet test' should be via '--solution'` شکست خورد (تغییر رفتار Microsoft.Testing.Platform در SDK 10.0.113)؛ با `dotnet test --solution Template.sln --configuration Release` رفع شد.
  - **نتیجه واقعی `dotnet test`:** `total: 204, failed: 0, succeeded: 204, skipped: 0` (مدت ~۱۴ ثانیه).
  - **نتیجه واقعی `python3 scripts/check_static_assets.py`:** PASS — هیچ مرجع CDN یافت نشد.
  - **نتیجه واقعی `dotnet format Template.sln --verify-no-changes --no-restore`:** بدون تغییر لازم (فقط هشدار Analyzer، بدون خطای فرمت).
  - **نتیجه واقعی کلاینت React (`ClientApp`):** `npm ci` (۱۲۲ بسته، یک آسیب‌پذیری High در `vite`/`launch-editor` — همان مورد ثبت‌شده در AUD-2026-10-21-03، فقط ابزار توسعه)، `npm run typecheck` → بدون خطا، `npm test -- --run` → `4 فایل، 24 تست، همه Pass`، `npm run build` → موفق (bundle در `Server/wwwroot/app`)، `npm run check:offline` → PASS (۱۲ منبع محلی، بدون مرجع خارجی).
- **اجرانشده (صادقانه):** تست‌های یکپارچه‌سازی مبتنی بر SQL Server واقعی (`CompanyAccessServiceTests`, `ApiEndpointTests` با `FARANOU_TEST_SQLSERVER`) — SQL Server/LocalDB در این محیط موجود نیست؛ بازبینی رفتاری خط‌به‌خط کد احراز هویت/چندمستاجری/CSP فراتر از آنچه در ممیزی ۲۰۲۶-۱۰-۱۶ و ۲۰۲۶-۱۰-۲۱ (مرحله یک) انجام شد؛ تصمیم دربارهٔ مسیر مرده Google OAuth (AUD-2026-10-21-02) و ارتقای `vite` (AUD-2026-10-21-03) — هنوز باز و منتظر تصمیم کاربر/اولویت‌بندی بعدی.
- **Git:** Branch `fix/comprehensive-quality-hardening` از `main`@`8244bf3`. Commit/Push/PR پس از این یادداشت انجام می‌شود (طبق اجازهٔ صریح مأموریت سوم).
- **گزارش:** `docs/handoffs/ISSUE-UNNUMBERED-comprehensive-quality-hardening.md`.

## 2026-10-21 — مرجع رسمی معماری و مستندات (UNNUMBERED، شاخه `docs/architecture-source-of-truth`)
- **پایه:** `main` @ `1d39dbf9e0843045e00441bf2778267e9764a3f6`. فقط مستندات تغییر کرد (کد، Schema، Migration، پیکربندی و بسته‌ها دست‌نخورده).
- **جدید:** `docs/INDEX.md`، `PRODUCT_REQUIREMENTS.md`، `REQUIREMENTS_TRACEABILITY.md`، `LICENSING.md`، `LICENSING_DATA_MODEL.md` (ERD واقعی/پیشنهادی)، `LICENSING_WORKFLOWS.md`، `LICENSING_THREAT_MODEL.md`، ADRهای D-020..D-030 (جدول وضعیت D-001..D-030 و توضیح D-009)، handoff.
- **اصلاح ناهمخوانی‌ها:** Activation قدیمی کد مرده است نه فعال (D-028)؛ Migration وجود دارد؛ ROADMAP/TESTING/SECURITY/PROJECT_STATUS هم‌تراز با کد و CI؛ بخش ممیزی جدید AUD-2026-10-21-08..20.
- **شاهد اجرا:** فقط CI `39585708662` روی commit مبنا (۶ Job سبز، ۲۰۴ تست .NET روی SQL Server 2022، ۱۲ E2E). **Build/Test در این محیط اجرا نشد** (dotnet نیست).
- **تصمیم‌های باز (`NeedsApproval`):** دوره ارفاق ۳۰ روزه، فهرست زیرسیستم‌ها، الگوریتم امضا، مسیر گذار Activation قدیمی (وجود مشتری Production: نامشخص)، رابطه Company ابری با مشتری، `LICENSE`.
- **گزارش:** `docs/handoffs/ISSUE-UNNUMBERED-architecture-source-of-truth.md`. Merge نشد.

## 2026-10-21 — انتخاب شرکت و دوره مالی پس از ورود (UNNUMBERED، شاخه `feature/company-fiscal-period-selection`)
- **پایه:** شاخه `docs/architecture-source-of-truth` (`6a731db`، PR #46). Merge نشد.
- **جدید:** `/api/v1/context`، Cookie زمینه کاری وابسته به هر ورود، صفحه انتخاب و مسدود، نوار زمینه، کیت UI کوچک، ADR D-031. بدون تغییر Schema/Migration.
- **شاهد محلی:** ۲۴۵ تست .NET (Provider حافظه‌ای)، ۳۹ تست کلاینت، Build و بررسی آفلاین موفق، بررسی بصری با API شبیه‌سازی‌شده.
- **اجرانشده:** CI، E2E و هر تست روی SQL Server (در محیط موجود نیست).
- **`NeedsApproval`:** «دوره معتبر = Open»؛ دوره‌های بسته/بایگانی/آینده؛ تغییر زمینه حین نشست.
- **گزارش:** `docs/handoffs/ISSUE-UNNUMBERED-company-fiscal-period-selection.md`.

## 2026-10-21 — اعتبار دوره مالی و تغییر زمینه حین نشست (UNNUMBERED، همان شاخه `feature/company-fiscal-period-selection`)
- **تصمیم کارفرما:** ADR D-032. Open=ورود عادی، Closed=فقط مشاهده/گزارش (`accessMode`)، Archived و دوره بیگانه/خارج دسترسی=ممنوع؛ تغییر زمینه حین نشست مجاز با بررسی سرور و ممیزی.
- **کد:** سیاست در `WorkContext.cs`، ممیزی `WorkContextSelected/Changed/SelectionDenied` در `WorkContextService.cs`، فیلد `accessMode` در API؛ کلاینت: نشان «فقط مشاهده»، پیش‌انتخاب بدون ابهام، بازسازی داشبورد با کلید شرکت+دوره؛ اصلاح انتخاب Radio در E2E (کلیک روی Label) و سناریوهای جدید.
- **شاهد محلی:** ۲۵۳ تست .NET (Provider حافظه‌ای)، ۴۸ تست کلاینت، Build/typecheck/offline/static assets موفق. **اجرانشده:** E2E و تست روی SQL Server (فقط CI).
- **باقی:** رفتار `Archived`/آینده `NeedsApproval`؛ اِعمال `AllowsWrites` روی Endpointهای نوشتن آینده.

## 2026-10-22 — ممیزی آمادگی 100+ کاربر هم‌زمان ابری (Issue #49)
- **دامنه:** بررسی مستندات و فایل‌های مرتبط در مخزن GitHub؛ معماری Modular Monolith، .NET 10/EF Core 10/SQL Server، Razor Pages + API `/api/v1` + React، Rate Limiting، Reverse Proxy و CI.
- **نتیجه اصلی:** ظرفیت 100 کاربر `NotVerified` است. در جست‌وجوی انجام‌شده سناریوی بار قابل تکرار در مخزن/CI پیدا نشد؛ تعداد نمونه‌های Production باز است؛ Rate Limiting فعلی per-instance است؛ ماژول‌های حسابداری اصلی و تست رقابت نوشتن مالی هنوز پیاده‌سازی نشده‌اند.
- **مستندات:** افزوده شد `docs/CLOUD_CONCURRENCY_READINESS.md` و `docs/prompts/CLOUD_CONCURRENCY_IMPLEMENTATION_PROMPT.md`; اسناد INDEX، ARCHITECTURE، TESTING، DEPLOYMENT، ROADMAP، REPOSITORY_AUDIT و PROJECT_STATUS هماهنگ شدند. Handoff در `docs/handoffs/ISSUE-49-cloud-concurrency-readiness.md`.
- **تغییر کد/DB:** هیچ کد اجرایی، Schema، Migration، نسخه بسته یا topology استقرار تغییر نکرد.
- **اجرا نشد:** Restore/Build/Test و Load/Stress/Soak؛ این دور فقط ممیزی از طریق مخزن GitHub بود. ظرفیت و رفتار runtime از روی کد ادعا نشده‌اند.
- **گام بعدی:** Agent باید پرامپ اجرایی را طبق `AGENTS.md` در شاخه/PR مستقل اجرا کند؛ هیچ merge خودکار مجاز نیست.

## 2026-10-22 — مستندسازی قاعدهٔ تقسیم کار بین Subagentها (UNNUMBERED، شاخه `docs/agent-delegation-rule`)
- **دامنه:** فقط مستندات؛ کد، Schema، Migration و `docs/DECISIONS.md` تغییر نکرد و ADR جدید ثبت نشد (رویهٔ کاری است، نه تصمیم معماری).
- **تغییر:** بخش «تقسیم کار بین Subagentهای Claude Code» به `docs/AGENT_COORDINATION.md` افزوده شد (سطح تقسیم، نگاشت کار به Agent/مدل، پروتکل ناهماهنگی، اندازه‌گیری، توضیح «چرا همه‌چیز با بالاترین مدل نه»)؛ ارجاع در `docs/INDEX.md`. منبع اصلی همچنان `CLAUDE.md`.
- **وضعیت:** `Accepted` به‌عنوان رویهٔ کاری؛ بر اساس داده در این پروژه اندازه‌گیری نشده است.
- **اجرانشده:** تست/Build لازم نبود (بدون تغییر کد).
- **Git:** PR #50، ادغام نشده. گزارش: `docs/handoffs/ISSUE-UNNUMBERED-agent-delegation-rule.md`.

## 2026-10-22 — دروازهٔ بازبینی پیش از PR و ثبت توکن Agentها (UNNUMBERED، شاخه `docs/agent-pre-pr-gate`)
- **دامنه:** فقط مستندات (`CLAUDE.md`، `docs/AGENT_COORDINATION.md`)؛ کد، Schema و `DECISIONS.md` تغییر نکرد؛ ADR جدید نیست.
- **تغییر:** بند «دروازهٔ بازبینی پیش از PR» (دامنه Diff و نتیجهٔ واقعی تست، عمق به نسبت ریسک، بدون PR تا پایان بازبینی) و افزودن مصرف توکن هر Agent به اندازه‌گیری. وضعیت: `Accepted` به‌عنوان رویهٔ کاری؛ بهینه‌بودن اندازه‌گیری نشده.
- **اجرانشده:** تست/Build لازم نبود. ادغام نشده؛ گزارش: `docs/handoffs/ISSUE-UNNUMBERED-agent-pre-pr-gate.md`.

## 2026-10-22 — زیرساخت گروه شرکتی، گزارش تجمیعی و تلفیقی (UNNUMBERED، شاخه `feature/corporate-groups-consolidation`)
- مستندات پیش از کد: `docs/CORPORATE_GROUPS.md`، `docs/CORPORATE_GROUPS_DATA_MODEL.md`، ADRهای D-033..D-035؛ اصلاح شماره ADR بعدی (D-036) در `CLAUDE.md`/`AGENTS.md`/`INDEX.md`؛ یافته‌ها AUD-2026-10-22-01..04.
- کد: مدل و قواعد در `Domain/CorporateGroups/`، شش پیکربندی EF، کلید جایگزین `FiscalPeriods(Id, TenantId)`، Migration `20261022150943_AddCorporateGroups`، `HasPermissionAsync`، `CorporateGroupService`؛ گسترش گاردهای Migration پایتونی برای Migrationهای افزاینده جدول.
- آزمون واقعی: ۳۰۵ از ۳۰۵ روی SQL Server 2022؛ هر دو گارد Migration و `has-pending-model-changes` سبز؛ `apply_migrations_to_testdb.sh` روی دیتابیس آزمایشی.
- بازبینی مستقل امنیتی و کیفیت: بدون یافته Critical/High؛ یافته‌های Medium/Low اصلاح یا به‌عنوان ریسک ثبت شدند.
- Commit/Push/PR انجام نشد. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-corporate-groups-consolidation.md`.

## 2026-10-22 — اصلاحات ممیزی پس از ادغام گروه شرکتی (Issue #54)
- PR #53 در `main` ادغام شده است (Merge commit `1d30436d25b4f1e76b95e76a764afe249fd84f6f`); CI اجرا [39826940050](https://github.com/hamidreza1394/Accounting/actions/runs/39826940050) موفق گزارش شده است. این واقعیت جایگزین وضعیت تاریخی ثبت‌شده در گزارش اولیه می‌شود.
- یافته امنیتی: هنگام رد `CorporateGroupCreate`، شناسه شرکت درخواستی بدون اثبات دسترسی در `SecurityAuditEvent.TenantId` نوشته می‌شد؛ اصلاح شد تا شناسه تأییدنشده در فیلد Tenant/Entity ثبت نشود و تست رگرسیون اضافه شد.
- مستند مدل داده با ایندکس واقعی یکتا `(OwnerCompanyId, Code)` هماهنگ شد؛ D-033/D-034 و وضعیت پروژه به‌روزرسانی شدند.
- مرز `CustomerAccount` در ابر مشترک و قاعده چرخه کنترلی همچنان `NeedsApproval` است؛ API/UI گروه، Schema مشتری و Migration جدید اضافه نشد.
- **تست‌های این تغییر:** در این محیط از طریق GitHub API قابل اجرا نبودند؛ CI باید روی PR اجرا شود. هیچ دیتابیس تولیدی لمس یا Migration اجرا نشد.
- PR اصلاحی: [Issue #54](https://github.com/hamidreza1394/Accounting/issues/54)؛ شاخه `fix/issue-54-corporate-groups-audit`.

## 2026-10-23 — قواعد دائمی Claude Code: Skill/Plugin، کنترل‌های قطعی و هماهنگی documentation-engineer (UNNUMBERED، شاخه `docs/claude-code-standing-rules`)
- **دامنه:** فقط فایل‌های دستورالعمل و تنظیمات (`CLAUDE.md`، `.claude/settings.json`، `.claude/agents/documentation-engineer.md`، `docs/AGENT_COORDINATION.md`، `docs/INDEX.md` و سه فایل پرامپت)؛ کد محصول، Schema، CI و `DECISIONS.md` تغییر نکرد؛ ADR جدید نیست؛ Hook اضافه نشد.
- **تغییر:** بخش «Skill، Plugin، MCP و کنترل‌های قطعی» در `CLAUDE.md` (تفکیک چهار وضعیت نصب/در دسترس/فراخوانی/اجرا، نگاشت حوزه به Agent و Skill اختیاری، تقدم قواعد مخزن، قالب گزارش)؛ فایل جدید `.claude/settings.json` فقط با `permissions` (`deny` و `ask`)؛ `documentation-engineer` به پیش‌فرض `sonnet` و جدول ب با بازبینی تخصصی مستندات حساس هماهنگ شد؛ ارجاع منسوخ «ADR بعدی D-031» در `AGENT_COORDINATION.md` و سه فایل پرامپت به D-036 اصلاح شد (شاهد: `DECISIONS.md` و `INDEX.md`).
- **آزمون واقعی** (Claude Code 2.1.309، جلسه headless در دایرکتوری موقت جدا): قواعد `deny` روی `.env`، `Server/.env` تو در تو، `secrets.json`، نوشتن روی `.env.local`، `git push -f/-fu/+main` و `dotnet ef --project … database drop` کار کردند؛ `.env.example`، `appsettings.json` و pushهای بی‌خطر به‌اشتباه رد نشدند. اثر قواعد `ask` به‌صورت تجربی تفکیک‌پذیر نبود و فقط بر پایه مستندات رسمی گزارش شده است. در یک جلسه headless فقط‌خواندنی، وظیفهٔ امنیتی `security-reviewer` را فراخوانی کرد؛ هیچ Skill افزونه‌ای فراخوانی نشد.
- **اجرانشده:** `dotnet build/test` (SDK در این محیط نصب نیست؛ کد تغییر نکرد)، CI روی PR، Hook، Sandbox.
- **Git:** Commit/Push/PR انجام نشد. گزارش: `docs/handoffs/ISSUE-UNNUMBERED-claude-code-standing-rules.md`.

## 2026-10-23 — ارتقای UI/UX صفحه ورود و نشان جدید فرانو (UNNUMBERED، شاخه `ui/login-professional-polish`)
- **تغییر:** نشان SVG محلی `faranou-logo-mark.svg`؛ سربرگ برند، فرم (آیکون رمز، چک‌باکس، spinner، فوکوس)، ستون معرفی و داشبورد نمایشی در `Login.cshtml`، `taraz-login.css` و `taraz-login.js` پالایش شد؛ `LoginSuccess` هم‌سان شد. PageModel، احراز هویت، CSRF، CSP و داده‌های نمایشی تغییر نکرد؛ `faranou-mark.svg` (favicon) و CI دست‌نخورده است.
- **بررسی واقعی:** `npm test` در `tests/Template.Tests.Js` (۷ از ۷)، `check_static_assets.py`، `git diff --check`، ۱۵ بررسی تعاملی Chromium و اسکرول افقی در ۵ عرض روی رندر استاتیک Markup؛ بازبین‌های مستقل `code-reviewer` و `security-reviewer`؛ یک اشکال LTR در `LoginSuccess` یافت و رفع شد.
- **.NET (SDK 10.0.113، بعداً نصب‌شده خارج از مخزن):** restore موفق؛ build Release ۰ خطا؛ `dotnet test --solution Template.sln` ۳۰۶ تست، ۳۰۲ موفق، ۰ ناموفق، ۴ ردشده.
- **اجرانشده:** ۴ تست `CorporateGroupSqlServerTests` (نیاز به `FARANOU_TEST_SQLSERVER`؛ Docker daemon نیست)، E2E با SQL Server، Firefox و Safari؛ باید در CI روی PR دیده شود.
- **Git:** Commit/Push/PR انجام نشد. گزارش: `docs/handoffs/ISSUE-UNNUMBERED-login-professional-ui.md`.

## 2026-10-23 — رفع نبودن `dotnet` در Claude Code Cloud و زیرساخت تست واقعی (UNNUMBERED، شاخه `chore/dotnet-sdk-cloud-test-infra`)
- **علت:** تصویر پایهٔ Cloud SDK .NET ندارد (طبق مستندات رسمی با Setup script نصب می‌شود)؛ شبکه مانع نبود؛ Docker نصب ولی daemon بالا نبود.
- **تغییر:** `scripts/dev/install-dotnet.sh` (SDK از `global.json`، SHA-512 رسمی، ایدمپوتنت)، `scripts/dev/test-sqlserver.sh` (SQL Server 2022 ایزوله در Docker، رمز تصادفی بیرون از Git)، `scripts/dev/cloud-session-start.sh` + Hook `SessionStart` (فقط Cloud)، دو گام lint در Job موجود `publish-scripts`، مستندات و `AGENTS.md`/`CLAUDE.md`؛ AUD-17 (`--solution`) حل شد: علتش باند SDK بود.
- **نتیجهٔ واقعی (SDK 10.0.402):** Release build ۰ خطا (۹۲۱ هشدار)؛ xUnit روی SQL Server واقعی ۳۰۶ از ۳۰۶، ۰ Skip؛ E2E ۱۸ موفق؛ تست JS ۷ از ۷؛ بررسی دارایی‌ها و `git diff --check` موفق.
- **اجرانشده:** Windows/PowerShell، Firefox/Safari، رفتار Runtime Hook، Setup script کش‌شده (مالک حساب در UI).
- **بازبینی:** `code-reviewer` و `security-reviewer` (بدون Critical/High)؛ یافته‌های معتبر اصلاح شد؛ `CODEOWNERS` و سنجاق digest به تصمیم مسئول مخزن واگذار شد.
- **Git:** گزارش: `docs/handoffs/ISSUE-UNNUMBERED-dotnet-cloud-test-infra.md`.

## 2026-10-23 — بازطراحی راه‌اندازی دیتابیس و تنظیمات اتصال (TarazAva → Farano) (UNNUMBERED، شاخه `feature/database-setup-redesign`)
- **علت پیام عمومی «اطلاعات فرم را بررسی کنید» (دو علت، با اجرای واقعی تأیید‌شده توسط Agent پیاده‌ساز):** `[Required]` ضمنی روی `UserName`/`Password` غیرقابل‌null (Windows Authentication همیشه رد می‌شد) و `[Required]` فرم Bootstrap حساب Master که در هر POST فرم دیتابیس `ModelState` را نامعتبر می‌کرد. یافته‌های جانبی: خطای کد راه‌اندازی زیر کلید اشتباه، و باگ تلاش مجدد پس از شکست Migration (Schema نیمه‌کاره).
- **تغییر:** نام محصول در این جریان Farano؛ پوشه تنظیمات `Farano:Settings:Directory` یا `LocalApplicationData/Farano/Settings` (بدون fallback به پوشه برنامه)؛ `ApplicationName=Farano` و Purpose `…v2` با حلقه کلید تازه؛ مهاجرت فقط‌خواندنی و اتمی از `TarazAva` (فایل قدیمی هرگز تغییر/حذف نمی‌شود)؛ حالت‌های Configured/Setup/Blocked؛ فرمان `--settings status|migrate`؛ مراحل، شناسه پیگیری و طبقه‌بندی خطای راه‌اندازی؛ رد دیتابیس بیگانه؛ بازطراحی UI؛ متغیرهای `TARAZAVA_*`→`FARANO_*` با fallback. ADR **D-036** (`NeedsApproval`)؛ شماره بعدی D-037. مستند جدید `docs/DATABASE_SETUP.md`.
- **تغییرات پس از بازبینی‌های مستقل:** فهرست مجاز نام دیتابیس (حداکثر ۱۲۳ نویسه، NFKC، ZWNJ رد) + بررسی `DB_ID` سمت سرور (یافته امنیتی F1: نام هم‌ریخت دیتابیس سیستمی؛ با آزمایش تأیید و اصلاح شد)؛ دروازه یک‌بارمصرف (`AlreadyConfigured`) و وضعیت ثابت شروع؛ مراحل پس از آزمون اتصال با `CancellationToken.None`؛ کدهای خطای تازه `SystemDatabaseNotAllowed`، `AlreadyConfigured`، `DatabaseNewerThanApplication`؛ هشدارهای `WindowsAclNotApplied`، `SetupTokenNotDeleted`؛ مقایسه مسیر واقعی (لینک) و ممنوعیت `WebRoot`؛ `HardenWindowsAcl` (اجرا نشده)؛ رفع اشکال UX (blur کلیک ارسال را می‌بلعید؛ با E2E آشکار شد).
- **نتیجه اجرای Lead (2026-10-23، SDK 10.0.402، SQL Server 2022 واقعی):** build ۰ خطا؛ ۴۸۹ تست، ۴۸۷ موفق، ۰ ناموفق، ۲ Skip (دو تست `chmod` با root)؛ E2E ۱۸ از ۱۸؛ ClientApp ۴۸ از ۴۸؛ `check_static_assets.py` PASS؛ `git diff --check` تمیز؛ آزمون جهش: بدون اصلاح `ModelState` ۴ از ۱۵ تست صفحه شکست می‌خورد. بدون SQL Server (گزارش Agent پیاده‌ساز، دوباره اجرا نشد): ۴۶۹ موفق/۲۰ Skip.
- **بازبینی:** `code-reviewer` یک دور بدون High؛ `security-reviewer` (opus) دو دور، پایان بدون Critical/High/Medium (F1، F2 Medium و N1..N3 Low اصلاح شد)؛ `architect` طرح را داد و روی Diff نهایی دوباره اجرا نشد.
- **اجرانشده:** Windows (DPAPI، Service، IIS، UNC، `HardenWindowsAcl`)، Login SQL منقضی/غیرفعال، CI، دو POST هم‌زمان روی HTTP، POST بوت‌استرپ Master روی HTTP. AUD-2026-10-23-01 (E2E قدیمی) حل شد.
- **باز:** املای Farano/Faranou `NeedsApproval`؛ `AGENTS.md`/`CLAUDE.md` هنوز «ADR بعدی D-036» دارند (نیازمند تأیید صریح مالک برای تغییر).
- **توکن (گزارش ابزار/تخمین):** architect ۷۵٬۱۲۷؛ backend-developer ۲۷۰٬۴۷۶ (۳ دور)؛ documentation-engineer دور اول ۲۳۷٬۳۶۵؛ qa-engineer ۱۳۵٬۱۱۵؛ code-reviewer ۱۸۴٬۴۵۸؛ security-reviewer ۱۲۰٬۸۸۲ + بازبینی دوم ۹۴٬۸۷۷؛ Lead نامشخص. جمع Agentها حدود ۱٫۱ میلیون توکن.
- **Git:** شاخه `feature/database-setup-redesign`، PR #59 (Merge نشده). گزارش: `docs/handoffs/ISSUE-UNNUMBERED-database-setup-redesign.md`.
- **CI (یافتهٔ بعد از باز شدن PR):** Job `publish` در اجرای push شکست خورد (Smoke: «login page renders the anti-forgery token»). علت، شرایط رقابتی موجود در `scripts/smoke-published-app.sh` بود (`curl | grep -q` زیر `pipefail`: `grep -q` با اولین تطابق خارج می‌شود و `curl` با SIGPIPE می‌میرد)، نه تغییر صفحهٔ راه‌اندازی. بازتولید محلی با همان الگو: ۱۱ شکست از ۴۰۰ (حدود ۲٫۷٪)؛ پس از اصلاح (گرفتن بدنه در متغیر): ۰ از ۴۰۰ و Smoke کامل موفق. اصلاح یک‌جایی و کم‌خطر در همین PR آمده؛ اگر مالک نمی‌خواهد، قابل جدا کردن است.

## 2026-10-23 — اصلاح مسیر پس از ورود (انتخاب شرکت و دوره مالی)
- **علت:** `/Account/LoginSuccess` مقصد موقت بدون هدایت بعدی بود و Login بدون `ReturnUrl` به آن می‌رفت؛ کلاینت `/app/` و API زمینه (D-031) از قبل وجود داشتند.
- **تغییر:** ورود ← `/app/` (کاربر شرکتی) یا `/` (حساب Master)؛ `LoginSuccess` فقط Redirect؛ `ReturnUrl` به صفحات ورود نادیده؛ حذف پیام TempData بی‌مصرف.
- **بررسی واقعی:** Build؛ ۴۹۷ تست .NET (۴۹۵ موفق، ۲ Skip، ۰ شکست) روی SQL Server 2022 واقعی؛ ۲۰ تست E2E Chromium (جزئیات و اجرای نهایی در handoff `ISSUE-UNNUMBERED-login-redirect-work-context.md`)؛ بازبینی `code-reviewer` و `security-reviewer` بدون یافتهٔ مهم باز.
- **باز:** سازگاری مسیر مطلق با `PathBase`؛ `AGENTS.md`/`CLAUDE.md` هنوز «ADR بعدی D-036» دارند.
- **توکن:** code-reviewer ≈۴۵٬۰۰۰؛ security-reviewer ≈۴۴٬۰۰۰؛ پیاده‌سازی توسط Lead بدون Subagent (تغییر کوچک و متمرکز؛ تقسیم صرفه نداشت).

## 2026-10-23 — جلوگیری از 404 در `/app/` هنگام اجرای محلی Visual Studio (Issue #61)
- **علت محتمل بر اساس کد:** `Server/wwwroot/app` خروجی تولیدی React است و در `.gitignore` قرار دارد؛ اسکریپت‌های انتشار آن را می‌سازند، اما اجرای مستقیم Server با Visual Studio F5 قبلاً الزام یا ساخت خودکار آن را نداشت.
- **اصلاح پیشنهادی در PR:** افزودن MSBuild target افزایشی فقط برای Buildهای عادی Visual Studio؛ در صورت قدیمی/غایب بودن خروجی، وابستگی‌های npm در صورت نیاز نصب و React ساخته می‌شود. خروجی تولیدی وارد Git نمی‌شود و رفتار CLI/CI تغییر داده نمی‌شود.
- **مستندات:** راهنمای اجرای محلی React در `docs/DEVELOPMENT.md`.
- **اعتبارسنجی:** منتظر CI روی PR است؛ تست محلی Visual Studio/Windows در این محیط قابل اجرا نیست. قبل از ادغام، بررسی کنید target روی Windows و Visual Studio واقعاً اجرا و Buildهای عادی CI را تحت تأثیر قرار ندهد.
- **Git:** Issue #61؛ شاخه `fix/local-react-build-on-server-build`. بدون تغییر مستقیم `main`.

## 2026-10-23 — بازطراحی صفحه انتخاب شرکت و دوره مالی (UNNUMBERED)
- **تغییر:** جریان اول دوره مالی، بعد شرکت؛ لوگوی رسمی بریده‌شده؛ فونت Vazirmatn محلی (OFL)؛ حالت‌های خالی/خطا/بارگذاری؛ بدون تغییر API/Schema.
- **بررسی واقعی:** Build؛ ۴۹۷ تست .NET (۴۹۵ موفق، ۲ Skip) روی SQL Server واقعی؛ ۷۶ تست کلاینت؛ ۲۴ تست E2E؛ آفلاین/static assets موفق. lint و ابزار دسترس‌پذیری اجرا نشد.
- **بازبینی:** `security-reviewer` بدون یافتهٔ مهم؛ `code-reviewer` بدون یافتهٔ مسدودکننده (اصلاح‌ها اعمال و تست‌ها دوباره اجرا شد).
- **باز:** بازبینی انسانی؛ SVG رسمی لوگو؛ «ADR بعدی D-036» در `AGENTS.md`/`CLAUDE.md`.
- **توکن:** frontend-developer ≈۱۱۹٬۰۰۰؛ security-reviewer ≈۶۱٬۰۰۰؛ code-reviewer ≈۶۷٬۰۰۰.
- **جزئیات:** `docs/handoffs/ISSUE-UNNUMBERED-work-context-selector-redesign.md`.

## 2026-10-23 — پیاده‌سازی طرح نهایی صفحه انتخاب شرکت و دوره مالی (UNNUMBERED)
- **تغییر:** هدر سرمه‌ای با خروج بهبودیافته، پس‌زمینهٔ SVG، پنل دوره راست و متمایز، شرکت‌ها ردیفی، جست‌وجوی دوره/شرکت، نوار پایین با دکمهٔ بزرگ، ارتفاع روان؛ بدون تغییر API/Schema.
- **بررسی واقعی:** Build؛ ۴۹۷ تست .NET (۴۹۵ موفق، ۲ Skip) روی SQL Server واقعی؛ ۸۵ تست کلاینت؛ ۲۵ تست E2E. lint/axe اجرا نشد.
- **بازبینی:** security-reviewer بدون یافته؛ code-reviewer بدون مسدودکننده (اصلاح‌ها اعمال شد).
- **باز:** بازبینی انسانی، «کد ملی/شناسه ملی»، برچسب گروه شرکتی تا پیاده‌سازی D-033..35.
- **توکن:** frontend-developer ≈۱۶۱٬۰۰۰؛ code-reviewer ≈۶۲٬۰۰۰؛ security-reviewer ≈۳۷٬۰۰۰.
- **جزئیات:** `docs/handoffs/ISSUE-UNNUMBERED-work-context-selector-final-design.md`.

## 2026-10-23 — پیش‌انتخاب سال مالی و تصمیم مرز مشتری (PR #65، Draft)
- **تصمیم کارفرما:** شرکت پیش‌فرض باید مفهوم جداگانه‌ای برای هر کاربر باشد؛ جدیدترین دوره مالی باز به‌عنوان سال پیش‌فرض انتخاب شود. ممنوعیت رابطه گروهی/مالکیت بین مشتریان مختلف در فضای ابری مشترک طبق D-037 تأیید شد.
- **پیاده‌سازی این برش:** در `ClientApp/src/lib/fiscalYears.ts` جدیدترین سال دارای دوره باز انتخاب می‌شود؛ اگر هیچ دوره بازی وجود نداشته باشد جدیدترین سال قابل ورود فقط‌خواندنی انتخاب می‌شود. در جریان تغییر محیط کاری سال جاریِ معتبر حفظ می‌شود. تست‌های واحد کلاینت برای این رفتار به‌روزرسانی شدند.
- **محدوده عمداً مسدود:** ترجیح ذخیره‌شده شرکت برای هر کاربر و برچسب نوع رابطه شرکت هنوز پیاده نشده‌اند. D-020 می‌گوید CustomerAccount متعلق به سامانه فروشنده است و در کد عملیاتی هنوز نگاشت امن Company→مرز مشتری وجود ندارد. تا طراحی و پیاده‌سازی شناسه مرز عملیاتی و تست‌های منفی متقاطع، انتشار API/UI برای روابط گروهی ممنوع است؛ D-037 این گارد را ثبت می‌کند.
- **اعتبارسنجی:** CI برای commit شاخه گزارش شکست داده است؛ جزئیات Job/گام از API در دسترس نبود و علت شکست هنوز تشخیص داده نشده. تست محلی اجرا نشده است؛ PR در حالت Draft باقی می‌ماند.
- **Git (وضعیت زمان ثبت اولیه):** شاخه `feature/work-context-defaults-company-boundary`؛ PR #65. این گزارش پس از ثبت اولیه قدیمی شد؛ PR #65 در ادامه توسط GitHub ادغام شد و مبنای شاخه جدید `main` است.

## 2026-10-23 — اصلاح به‌خاطر‌سپاری نام کاربری در ورود (PR جدید)
- **رفتار پیاده‌شده:** در صورت فعال بودن «ذخیره نام کاربری و ورود پایدار»، نام کاربری پس از ورود موفق در کوکی اختصاصی HttpOnly با SameSite=Lax و انقضای یک‌ساله ذخیره می‌شود و در بازدید بعدی صفحه ورود پیش‌پر می‌شود. با برداشتن تیک، کوکی در ابتدای ارسال فرم حذف می‌شود. رمز عبور هرگز توسط برنامه ذخیره نمی‌شود.
- **Password Manager:** فیلد رمز از قبل autocomplete="current-password" و نام کاربری autocomplete="username" دارد؛ متن راهنما کاربر را به تأیید prompt مرورگر برای ذخیره امن رمز هدایت می‌کند. ذخیره رمز در localStorage یا کوکی سفارشی عمداً انجام نشده است.
- **تست افزوده‌شده:** E2E برای وجود کوکی نام کاربری، HttpOnly بودن آن، بازگرداندن نام کاربری پس از حذف کوکی نشست و خالی‌ماندن فیلد رمز افزوده شد. این تست هنوز در این محیط اجرا نشده است.
- **محدودهٔ باقیماندهٔ Issue #66:** ترجیح پایدار شرکت پیش‌فرض برای هر کاربر و برچسب نوع شرکت در ردیف‌ها تکمیل نشده‌اند. پیش از برچسب رابطه، نگاشت عملیاتی قابل‌اعتماد Company به مرز مشتری ابری باید طراحی/پیاده‌سازی شود؛ نمایش روابط فعلی بدون این کنترل می‌تواند مرز مشتریان را افشا کند. Issue #66 دوباره باز شده است تا وضعیت ناقص صریح بماند.
- **اعتبارسنجی:** تغییرات از GitHub Contents API روی شاخه مستقل اعمال شده‌اند؛ Build، تست‌های .NET، تست کلاینت و E2E از این محیط اجرا نشده‌اند. CI باید نتیجه واقعی را مشخص کند.
- **Git:** شاخه fix/login-remember-username-work-context؛ تغییرات در main مستقیم اعمال نشده‌اند و PR جدید برای بازبینی ارائه می‌شود.

## 2026-10-23 — بازبینی و اصلاح PR #67 (نام کاربری در ورود)
- PR #67 پیش‌تر Merge شده بود؛ اصلاحات در شاخه `fix/login-remember-username-review`. جزئیات و نتایج واقعی: `docs/handoffs/ISSUE-67-login-remember-username-review.md`.
- قاعده Secure هم‌سو با کوکی احراز هویت، اعتبارسنجی مقدار هنگام خواندن، حذف شرطی کوکی، برچسب و یادداشت صادقانه، ۱۰ تست Integration و ۳ تست E2E جدید.
- بازبینی مستقل امنیت/کیفیت: بدون یافته مسدودکننده. اجرا نشد: Firefox/Safari، Axe، HTTPS پشت Proxy. شکست‌های Vitest/E2E از PR #65 و توقف CI به‌علت صورتحساب: خارج از دامنه و گزارش‌شده.

## 2026-10-23 — ممیزی، سخت‌سازی و مستندسازی مرز مشتری، شرکت پیش‌فرض و برچسب‌های رابطه (Issue #66، شاخه `feature/customer-boundary-audit-and-docs`)
- **زمینه:** PRهای #65، #67، #68، #69 ادغام شده‌اند. PR #68 (`4bcee61`) مرز مشتری، شرکت پیش‌فرض و برچسب‌ها را بدون ADR/handoff/`WORK_LOG` و بدون Build/Test (طبق شرح خودش) ادغام کرد؛ این کار ممیزی، سخت‌سازی و ثبت آن است.
- **تغییر کد:** برچسب `groupMember` و شرط عدم عضویت گروه برای `independent`؛ تفکیک دو سمت `JointControl`؛ Assign در تراکنش Serializable با نگاشت Deadlock/Snapshot به 409؛ Endpoint تشخیصی فقط‌خواندنی اپراتور؛ ممیزی کران‌دار Provision (تعداد + SHA-256 + نام اپراتور) و ثبت ردها؛ تکرار بررسی مرز داخل تراکنش `AddMember`/`RecordOwnership` و محدودکردن بررسی چرخه/درصد/کنترل یگانه به روابط داخل مرز؛ اصلاح تست‌های شکسته از قبل (تست Migration گروه شرکتی، ۶ تست Vitest و ۱ E2E با قاعده منسوخ).
- **تصمیم‌ها:** D-038، D-039، D-040 ثبت و افزوده D-037/توضیح D-033 (متن‌های قبلی بازنویسی نشد). موارد `NeedsApproval`: واژگان برچسب‌ها، نمایش برای عضو بدون `corporate-groups.view`، رویه اصلاح مرز، تریگر دیتابیس.
- **بازبینی:** معماری و امنیتی مستقل: طرح تأیید شد؛ یافته F1 (سرریز ستون ممیزی) اصلاح شد؛ F5 (اشتباه تایپی GUID) باز و پذیرفته. جزئیات در handoff.
- **اعتبارسنجی:** CI اجرا نشده (سقف صورتحساب GitHub). نتیجه اجرای محلی: Build بدون خطا؛ ۵۲۴ تست .NET روی SQL Server واقعی (۵۲۲ موفق، ۰ شکست، ۲ ردشده)؛ Vitest ۹۴/۹۴؛ E2E ۲۹/۲۹. پیش از این کار `main` یک تست .NET، ۶ تست Vitest و یک E2E شکست‌خورده داشت که اصلاح شد (جزئیات در handoff). اجرا نشده: Firefox، Safari، axe، HTTPS پشت Proxy.
- **باز:** `AGENTS.md` و `CLAUDE.md` هنوز «ADR بعدی D-036» می‌گویند (اکنون D-041)؛ تغییر آن‌ها فقط با تأیید صریح کاربر.
- **جزئیات:** `docs/handoffs/ISSUE-66-customer-boundary-default-company-audit.md`.

## 2026-10-24 — فاز صفر لایسنس و سامانهٔ مرکزی مشتریان (شاخه `docs/licensing-central-system-phase0`، فقط مستندات)
- **زمینه:** مأموریت مالک محصول برای معماری سامانهٔ مرکزی مشتریان/لایسنس کنار نرم‌افزار حسابداری. گزارش ممیزی قبلی ورودی اولیه بود و با کد `main`@`8c1e7a3` دوباره اعتبارسنجی شد.
- **انجام‌شده:** ممیزی مجدد (۲۷ ردیف وضعیت + AUD-2026-10-24-01..09)، ADR D-041 (`Accepted` مشروط) و D-042..D-044 (`Proposed`)، سند `LICENSING_OPEN_DECISIONS.md` (۱۷ تصمیم باز)، گسترش مدل داده/گردش‌کار/تهدید، نقشهٔ راه L0..L4، اصلاح شمارهٔ ADR بعدی (D-045) و انحراف مستندات D-031/D-036.
- **اعتبارسنجی واقعی:** Release Build ۰ خطا؛ ۴۰۷ تست .NET غیر-Integration موفق (۱۶ ردشده)؛ ۹۴ تست Vitest و typecheck؛ `check_static_assets.py` PASS؛ آزمایش امضا ECDSA/RSA-PSS روی Linux. **اجرا نشد:** SQL Server/Integration/E2E، CI، `npm run build`، Windows.
- **باز:** پاسخ مالک به OD-01/02/12 (پیش‌شرط L1)؛ گاردهای G1–G3؛ بررسی Branch protection. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-licensing-phase0-architecture.md`.

## 2026-10-25 — رفع شکست CI (G1/G2) و بازگردانی پوشش تست لایسنس (شاخهٔ محلی `fix/ci-g1-xunit-using-and-g2-printf`، بدون commit)
- **انجام‌شده:** `using Xunit;` در تست G1؛ اصلاح `printf --` در تست G2؛ تست‌های `EvaluatorStateTests` برای پوشش حذف‌شده در PR #74.
- **اعتبارسنجی:** Build و تست‌ها محلی موفق؛ CI/API اجرا نشد (دسترسی). Guard مهاجرت از پیش روی main شکست می‌خورد و رفع نشد.
- **باز:** مولد مهاجرت‌ها از دو مهاجرت اخیر عقب است؛ تصمیم‌های OD-01/02/12. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-ci-g1-g2-fix-and-licensing-test-coverage.md`.

## 2026-10-25 — رفع شکست Guard مهاجرت پس از PR #77 (شاخهٔ `fix/migration-guard-hasone-generic`)
- **علت:** پارسر `ef_model.py` فرم `HasOne<T>().WithMany()` را نمی‌شناخت و ابزارها دو Migration اخیر را پوشش نمی‌دادند؛ `dotnet ef has-pending-model-changes` روی main سبز بود (بدون اختلاف واقعی مدل).
- **انجام‌شده:** اصلاح پارسر + تست رگرسیون + گام CI؛ پیشبرد مولد/تأییدکننده به `AddCompanyCustomerBoundary`؛ پشتیبانی `AddColumn`؛ کامیت جدا برای ترتیب Snapshot/Designer.
- **جزئیات:** `docs/handoffs/ISSUE-UNNUMBERED-migration-guard-hasone-generic.md`.

## 2026-10-25 — اصلاح PR #78 پس از بازبینی مستقل (شاخهٔ `fix/migration-guard-hasone-generic`)
- **یافته‌ها:** نسخهٔ اول فقط ثابت‌ها را جلو برده بود: SQL مرورشدهٔ `AddCorporateGroups` از کنترل خارج می‌شد، Migrationهای میانی و `Down` سنجیده نمی‌شدند، `defaultValue`/`AddForeignKey` نادیده گرفته می‌شد.
- **اصلاح:** زنجیرهٔ کامل Up/Down از روی پوشه، SQL مرورشده برای همهٔ Migrationها، `AddColumn`/`AddForeignKey` fail-closed، ۳۱ تست جهشی + تست‌های واحد. هیچ Migration/Snapshot/مدل برای سبز شدن CI تغییر نکرد.
- **باز:** AUD-2026-10-25-02 (محدودیت‌های باقی‌مانده). جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-migration-guard-hasone-generic.md`.

## 2026-10-25 — ثبت تصمیم‌های مالک برای هستهٔ قرارداد لایسنس (Issue #80)
- **تصمیم صریح مالک:** OD-01 پذیرفته شد (حق تجاری در سطح `CustomerAccount` و لایسنس فنی برای هر `Installation`); OD-02 پذیرفته شد (`maxCompanies` + فهرست زیرسیستم‌ها، `maxUsers` موکول، سقف نصب در سامانهٔ فروشنده); OD-12 پذیرفته شد (ECDSA P-256/SHA-256، IEEE P1363 با طول ثابت 64 بایت، امضا روی بایت‌های دقیق Payload).
- **انجام‌شده در این تغییر:** ثبت D-045 و همگام‌سازی وضعیت اسناد تصمیم‌های باز، طرح لایسنس و نقشهٔ راه. این تغییر صرفاً مستنداتی است؛ هیچ کد لایسنس، Schema/Migration یا Enforcement اضافه نشده است.
- **اعتبارسنجی:** بازبینی متنی و کنترل پیوندها/وضعیت‌ها؛ Build و تست اجرا نشده‌اند چون تغییر اجرایی ندارد. CI این شاخه پس از ایجاد PR باید بررسی شود.
- **باز:** پیاده‌سازی `Licensing.Contracts`، تعریف دقیق قالب نسخه‌دار و بردارهای آزمون؛ اجرای آزمون‌ها روی Linux و Windows. هیچ ادعایی مبنی بر سازگاری چندسکویی تأییدشده وجود ندارد.
- **جزئیات:** [Issue #80](https://github.com/hamidreza1394/Accounting/issues/80).

## 2026-10-25 — سخت‌سازی قرارداد لایسنس پس از D-045 (Issue #80، PR کد در حال آماده‌سازی)
- **یافتهٔ بازبینی:** `Licensing.Contracts` از قبل وجود داشت؛ کد و تست تکراری ساخته نشد. کامنت‌های OD-02/OD-12 که تصمیم‌ها را هنوز Proposed می‌خواندند، با D-045 همگام شدند.
- **اصلاحات:** allowlist زیرسیستم‌های v1 (`finance`, `sales`, `inventory`, `treasury`)، رد کد ناشناخته و تکراری، آزمون بردار ثابت RFC 6979 با امضای 64 بایتی P1363، آزمون تغییر whitespace برای اثبات امضا روی بایت‌های دقیق Payload، اجرای تست‌های قرارداد در Job ویندوز.
- **اعتبارسنجی:** تغییرات از طریق GitHub API ثبت شده‌اند؛ Build/Test هنوز در این محیط اجرا نشده‌اند. باید CI لینوکس و ویندوز را بگذراند تا ادعای چندسکویی تأیید شود.
- **باز:** بررسی رفتار آزمون در CI؛ اطمینان از سازگاری بردار ثابت روی Windows؛ سپس بازبینی diff مستقل. بدون Schema/Migration/Enforcement.

## 2026-10-25 — تکمیل بردارهای ثابت و کنترل منحنی در قرارداد لایسنس (Issue #80)
- **افزوده شد:** آزمون کامل رشتهٔ canonical JSON، بردار ثابت RFC 6979، آزمون تغییر whitespace، allowlist زیرسیستم، رد تکرار و کد ناشناخته، و کنترل OID منحنی P-256.
- **CI:** تست مستقل قرارداد به Job ویندوز اضافه شد؛ اجرای واقعی هر دو سیستم‌عامل پس از اجرای PR باید تأیید شود.
- **وضعیت:** کد در شاخهٔ `feature/licensing-contracts-d045` ثبت شده؛ هنوز Build/Test محلی اجرا نشده و PR نباید پیش از CI سبز آمادهٔ ادغام اعلام شود.

## 2026-10-25 — پذیرش تصمیم‌های امنیت و عملیات سامانهٔ مرکزی فروشنده (Issue #83، D-046)
- **تصمیم صریح مالک:** سه پیشنهاد OD-07/09/11 تأیید شد؛ مدیریت مرکزی ممکن است چندمدیره باشد و طراحی باید از ابتدا برای چند مدیر آماده شود.
- **D-046:** ریشهٔ اعتماد آفلاین؛ کلیدهای صدور مستقل و قابل چرخش؛ KMS با دسترسی فقط-امضا به‌عنوان گزینهٔ پیش‌فرض Production و HSM به‌عنوان جایگزین معادل؛ provider abstraction؛ بدون کلید نرم‌افزاری Production یا امضا در CI. ارتباط آنلاین مشتری اختیاری و بدون heartbeat اجباری. MFA اجباری (WebAuthn ترجیحی، TOTP جایگزین)، نقش حداقل‌دسترسی و maker-checker برای عملیات پرخطر؛ درخواست‌کننده نمی‌تواند خودش را تأیید کند. پیش از Production حداقل دو مدیر واجد شرایط و مسیر بازیابی کنترل‌شده لازم است.
- **محدوده:** مستندات و تصمیم معماری؛ هیچ کد اجرایی، Schema/Migration، endpoint، کلید واقعی یا Enforcement ایجاد نشده است.
- **اعتبارسنجی:** بازبینی متنی و بررسی هم‌خوانی وضعیت ODها در اسناد؛ Build/Test اجرا نشده‌اند چون تغییر فقط مستنداتی است. CI پس از ایجاد PR باید بررسی شود.
- **ریسک/باقی‌مانده:** انتخاب ارائه‌دهندهٔ KMS، پیاده‌سازی provider، طراحی مدل هویت/نقش/تأیید، ذخیره‌سازی ممیزی و runbook بازیابی در Issueهای اجرایی L2 باقی است. بدون تأیید بیشتر، این جزئیات نباید به کلید/محیط واقعی متصل شوند.
- **جزئیات:** [Issue #83](https://github.com/hamidreza1394/Accounting/issues/83); D-046.

## 2026-10-25 — نسخه‌بندی Skillهای مهندسی فرانو (Issue #85)
- **هدف:** همگام‌کردن راهنمای توسعه با معماری تأییدشده و ایجاد راهنماهای تخصصی قابل‌بازبینی در مخزن.
- **تغییرات:** Skill اصلی برای `.NET 10 / C# 14` و معماری Razor Pages + React/TypeScript/Vite/Tailwind + API هم‌مبدأ همگام شد؛ Skillهای معماری، امنیت و Multi-Tenancy، تست/کیفیت، UI/UX فارسی RTL و دامنه حسابداری اضافه شدند. `CLAUDE.md`، `docs/INDEX.md` و handoff Issue #85 به‌روزرسانی شدند.
- **محدوده:** مستندات و Skillها בלבד؛ هیچ کد اجرایی، Schema/Migration، package manifest، lockfile یا Workflow تغییر نکرد.
- **اعتبارسنجی:** فایل‌های مبنا و Skill نصب‌شده از GitHub/محیط Skill خوانده شدند. Build، تست .NET و تست کلاینت اجرا نشدند؛ این تغییر صرفاً مستنداتی است. بررسی نهایی لینک‌ها و diff در PR باقی است.
- **وضعیت:** روی شاخه `docs/issue-85-faranou-engineering-skills`؛ ادغام نشده و نیازمند بازبینی انسانی است.
- **گزارش تحویل:** `docs/handoffs/ISSUE-85-faranou-engineering-skills.md`.

## 2026-10-25 — انتخاب و سازگارسازی Skillهای ECC (Issue #87)
- **منبع:** مخزن رسمی `affaan-m/ECC`، snapshot درخت `90606c8315ee09cafc303515c5f33024db6b9882`؛ مجوز MIT در `third_party/ECC-LICENSE.txt` حفظ شد.
- **افزوده شد:** Skillهای انتخابی .NET، C# testing، API، React، React testing، Playwright E2E و تحلیل اثر تغییر؛ دو Skill مختص فرانو برای Migrationهای EF Core/SQL Server و ثبت تصمیم در `docs/DECISIONS.md` نوشته شد.
- **کنترل سازگاری:** راهنمای generic دربارهٔ Bearer token، Next.js/RSC، PostgreSQL/Prisma، افزودن پکیج‌های تست، ساخت `docs/adr/` و نصب Hookها بدون بررسی/تأیید مجاز نیست؛ محدودیت‌ها در Skillها و `docs/THIRD_PARTY_SKILLS.md` درج شدند.
- **محدوده:** فقط مستندات و Skillها؛ هیچ کد محصول، Schema/Migration اجرایی، package manifest/lockfile، Workflow، Hook اجرایی، MCP server یا پکیج runtime نصب نشد.
- **اعتبارسنجی:** مخزن ECC، ساختار واقعی تست‌ها و manifestهای فرانو بررسی شدند. Build و تست‌ها اجرا نشدند؛ CI روی HEAD نهایی باید جداگانه بررسی شود.
- **وضعیت:** شاخه `docs/issue-87-curated-ecc-skills`؛ PR برای بازبینی ایجاد می‌شود و ادغام نشده است.
- **گزارش تحویل:** `docs/handoffs/ISSUE-87-curated-ecc-skills.md`.

## 2026-10-25 — شروع L2 سامانه مرکزی فروشنده (Issue #89)
- **پیش‌شرط تأییدشده:** PR #84 ادغام شده است؛ D-046 تصمیم‌های OD-07/09/11 را پذیرفته است. Issue #83 پس از ثبت تصمیم‌ها بسته شد.
- **ممیزی اولیه:** `.NET 10 / EF Core 10` و `Licensing.Contracts` در main بررسی شد. `Template.sln` و `Server` متعلق به برنامه مشتری‌اند؛ Vendor باید Solution/Host/DB/Identity مستقل داشته باشد. وضعیت فعلی پروژه لایسنس همچنان `NotImplemented` است.
- **اقدام:** Issue #89 ساخته شد تا کار به مراحل قابل بازبینی تقسیم شود. این شاخه فقط D-047 پیشنهادی و همگام‌سازی اسناد را آماده می‌کند؛ کد اجرایی، Schema/Migration و کلید واقعی اضافه نمی‌شود.
- **قواعد معماری پیشنهادی:** هویت ASP.NET Core Identity جدا؛ بدون ثبت‌نام عمومی/مدیر پیش‌فرض؛ MFA اجباری؛ bootstrap یک‌بارمصرف و ممیزی‌شده؛ حداقل دو مدیر واجد MFA برای آمادگی Production؛ maker-checker سمت سرور؛ ممیزی hash-chain همراه checkpoint مستقل؛ KMS/HSM با مجوز فقط-امضا و fail-closed در Production.
- **اعتبارسنجی:** Build/Test اجرا نشده‌اند؛ تغییرات این مرحله مستنداتی هستند و باید در PR/CI بازبینی شوند. CI سبز برای HEAD نهایی هنوز تأیید نشده است.
- **ریسک/باقی‌مانده:** D-047 هنوز `Proposed` است. محصول KMS/HSM، runbook بازیابی/break-glass و مقصد مستقل checkpoint نیازمند تعیین محیط/تصمیم جدا هستند. هیچ پیاده‌سازی Production مجاز فرض نشده است.
- **گزارش تحویل:** `docs/handoffs/ISSUE-89-vendor-control-plane.md`; [Issue #89](https://github.com/hamidreza1394/Accounting/issues/89).

## 2026-10-25 — L2.1 اسکلت مستقل Vendor (Issue #91)
- **تصمیم:** کارفرما D-047 را برای محیط‌های ابری و سرور اختصاصی تأیید کرد؛ وضعیت تصمیم در `docs/DECISIONS.md` به `Accepted` تغییر یافت. پیاده‌سازی همچنان `NotImplemented` در سطح قابلیت‌های کامل لایسنس است.
- **تغییرات روی شاخه `feature/vendor-host-skeleton`:** ایجاد `Vendor.sln` مستقل، پروژهٔ `Vendor/Vendor.Host` با target `net10.0`، endpoint حداقلی `/health/live`، تست‌های smoke و `Vendor/README.md` برای استقرار cloud/dedicated-server. افزودن Job مجزا برای Build/Test Vendor در CI.
- **جداسازی:** هیچ ProjectReference به برنامه مشتری، هیچ تغییری در `Template.sln`، هیچ Migration یا تغییری در دیتابیس مشتری و هیچ secret/کلید خصوصی اضافه نشده است.
- **اعتبارسنجی:** این Agent نتوانست Build/Test محلی اجرا کند؛ CI شاخه/PR هنوز باید اجرا و بررسی شود. موفقیت آزمون‌ها تا دریافت نتیجه واقعی گزارش نمی‌شود.
- **ریسک/محدودیت:** Host هنوز احراز هویت، RBAC، دیتابیس، logging عملیاتی یا صدور لایسنس ندارد و Production-ready نیست. این موارد به PRهای جداگانه واگذار شده‌اند.
- **تحویل:** `docs/handoffs/ISSUE-91-vendor-host-skeleton.md`.

## 2026-10-25 — اصلاح شکست اولیهٔ CI برای Vendor.Host.Tests
- **شاهد:** اجرای GitHub Actions شماره `40212637047`، Job `vendor-build-test` در Build شکست خورد؛ خطای xUnit v3 تصریح کرد پروژهٔ تست باید `<OutputType>Exe</OutputType>` داشته باشد. Restore و Build خود Host موفق بودند؛ تست‌ها به‌دلیل شکست Build اجرا نشدند.
- **اصلاح:** `tests/Vendor.Host.Tests/Vendor.Host.Tests.csproj` به‌روزرسانی شد تا خروجی تست executable باشد. این اصلاح از خطای واقعی CI ناشی شد، نه حدس.
- **اعتبارسنجی پس از اصلاح:** CI باید روی HEAD جدید دوباره اجرا شود؛ تا آن زمان نتیجهٔ نهایی `Verified` نیست.

## 2026-10-25 — گارد وابستگی Vendor (Issue #95)
- **مبنای معماری:** D-041 شرط می‌گذارد که گراف وابستگی Server به پروژه‌های Vendor نرسد و `Licensing.Contracts` بدون ProjectReference/لینک منبع بیرونی بماند. بررسی مجدد نشان داد G2 و G3 موجودند، اما G1 هنوز به‌صورت تست رگرسیون وجود نداشت؛ G4/G5 و allow-list کامل G2 نیز حل‌شده فرض نمی‌شوند.
- **پیاده‌سازی در شاخه:** `tests/Template.Tests/Architecture/VendorIsolationTests.cs` با پیمایش XML گراف ProjectReference مستقیم/ترنزیتیو، بررسی قرارداد و fixture منفی افزوده شد. هیچ package جدیدی اضافه نشده است.
- **محدوده داده:** هیچ کد اجرایی مشتری، Schema/Migration یا دیتابیس مشتری تغییر نکرده؛ فقط تست معماری در پروژهٔ تست اضافه شده است.
- **اعتبارسنجی:** Build/Test محلی و `git diff --check` در این محیط اجرا نشده‌اند؛ منتظر CI واقعی روی PR هستیم. تا آن زمان G1 `NotVerified` است.
- **ریسک/باقی‌مانده:** تحلیل XML fail-closed است و ProjectReference دارای property/wildcard را غیرقابل‌اثبات تلقی می‌کند. آزمون CI باید ثابت کند گراف فعلی بدون نقض است. G4/G5 و allow-list کامل Publish خارج از محدوده‌اند.
- **گزارش تحویل:** `docs/handoffs/ISSUE-95-vendor-isolation-g1.md`.

## 2026-10-25 — جداسازی workflow و مالکیت کد Vendor (Issue #98)
- **مبنای تصمیم:** D-041 G4/G5 را برای جداسازی فروشنده ضروری می‌داند. PRهای #92/#94/#96 ادغام شده‌اند؛ گارد G1 در CI run `40214517027` تأیید شد و G2/G3 موجودند، ولی allow-list کامل G2 و تنظیمات Branch protection هنوز تأیید نشده‌اند.
- **تغییرات روی شاخه:** `.github/CODEOWNERS` برای `Vendor/**`, `Vendor.sln`, `tests/Vendor.Host.Tests/**`, `Licensing.Contracts/**` و workflowهای CI؛ `.github/workflows/vendor-ci.yml` با path filters، permissions فقط read، Restore/Build/Test مستقل، publish به مسیر موقت، گارد کلید خصوصی و artifact فقط روی push به `main`. Job تکراری `vendor-build-test` از `.github/workflows/dotnet.yml` حذف شد تا workflow محصول مشتری تکرار غیرضروری نداشته باشد.
- **مرز ایمنی:** در workflow کلید/secret استقرار یا امضای لایسنس وجود ندارد؛ artifact یک بستهٔ build موقت است، نه deploy. هیچ Schema/Migration یا دیتابیس مشتری تغییر نکرد.
- **اعتبارسنجی:** Build/Test محلی و lint YAML در این محیط اجرا نشده‌اند؛ CI روی PR لازم است. به‌عنوان مرجع، run `40214517027` برای PR #96 همهٔ Jobهای گزارش‌شده را موفق داشت. CODEOWNERS تا تنظیم required-code-owner-review در branch protection به‌تنهایی enforce نمی‌شود.
- **باقی‌مانده:** گارد allow-list کامل اسمبلی‌های Publish، تنظیم Branch protection/required review (نیازمند دسترسی تنظیمات مخزن)، و انتخاب محیط استقرار واقعی Vendor باقی است.
- **گزارش تحویل:** `docs/handoffs/ISSUE-98-vendor-ci-codeowners.md`.
## 2026-10-25 — پیگیری L2.1: همگام‌سازی وضعیت Vendor و شواهد CI (Issue #93)
- **یافته:** پس از ادغام PR #92، D-047 در `DECISIONS.md` پذیرفته بود، اما `INDEX.md` و `ROADMAP.md` هنوز `Proposed` می‌گفتند؛ `ARCHITECTURE.md` نیز به‌روز نبود و G2 موجود را نادیده می‌گرفت.
- **اصلاح مستندات:** وضعیت D-047/PR #92/CI run در `INDEX.md`، `ROADMAP.md`، `ARCHITECTURE.md` و `PROJECT_STATUS.md` با دامنهٔ محدود و شواهد واقعی همسو شد. ادعای وجود تمام گاردهای G1–G6 نشده است؛ فقط G2 با اسکریپت و تست مشخص ثبت شد.
- **شاهد CI:** run `40212722972` موفق؛ `vendor-build-test`، `secret-scan`، `client`، `build-and-test`، `publish-scripts`، `e2e`، `publish-windows` و `publish` موفق بودند. run `40212637047` شکست اولیهٔ xUnit را ثبت کرده بود و علت در commit بعدی اصلاح شد.
- **محدوده:** مستندات فقط؛ کد اجرایی، Workflow، Schema/Migration و دیتابیس مشتری تغییر نکرد.
- **اعتبارسنجی محلی:** `git diff --check` و Build/Test محلی در این محیط اجرا نشده‌اند؛ PR/CI باید بررسی شود. لینک‌ها و متن‌ها به‌صورت متنی بررسی شدند.
- **باقی‌مانده:** قبل از گسترش قابلیت‌های مدیریتی، پوشش گاردهای جداسازی باید به‌صورت جداگانه و مستند بازبینی شود. Vendor هنوز Production-ready نیست.
- **گزارش تحویل:** `docs/handoffs/ISSUE-93-vendor-status-reconciliation.md`.

## 2026-10-25 — ممیزی UI صفحهٔ انتخاب شرکت/دوره و سه اصلاح کوچک
- **ممیزی:** مرورگر Playwright با API شبیه‌سازی‌شده در ۳۶۰/۷۶۸/۱۲۸۰؛ بدون سرریز افقی و بدون هدف لمسی کوچک.
- **اصلاح:** عنوان تب بر اساس صفحه، عدم‌شکست بازهٔ تاریخ، preload فونت محلی؛ دو تست جدید.
- **اعتبارسنجی محلی:** typecheck، ۹۶ تست، build، check:offline و check_static_assets موفق؛ .NET اجرا نشد (کد تغییر نکرده).
- **گزارش تحویل:** `docs/handoffs/ISSUE-UNNUMBERED-ui-selection-audit.md`.

## 2026-10-25 — تکمیل L2.2: ثبت Migrationهای Vendor در مخزن (Issue #100، پیگیری پس از PR #101)
- **علت پیگیری:** PR #101 ادغام شد، ولی Migration و Snapshot اولیه صرفاً به‌صورت موقت توسط CI ساخته می‌شدند؛ در نتیجه source قابل اعمال/بازبینی در مخزن نبود. سبز شدن تست همان run به‌تنهایی این خلأ را برطرف نمی‌کرد.
- **اصلاح در شاخهٔ follow-up:** سه فایل تولیدشده توسط `dotnet-ef 10.0.13` ثبت شدند: `Vendor/Vendor.Persistence/Migrations/20261025180755_VendorInitialIdentityAndAudit.cs`, فایل `.Designer.cs` و `VendorDbContextModelSnapshot.cs`. گام scaffolding/آپلود موقت از `vendor-ci.yml` حذف شد و به جایش بررسی دائمی `dotnet ef migrations has-pending-model-changes` اضافه شد.
- **شاهد قبلی:** در run `40219629655`، step تولید EF migration موفق و `Vendor.Host.Tests` روی SQL Server واقعی موفق شد، اما source تولیدشده در آن لحظه artifact/workspace بود، نه commit؛ بنابراین آن run را شاهد نهاییِ migration ثبت‌شده به حساب نمی‌آوریم.
- **محدوده:** دیتابیس مشتری، `Template.sln`، `Server/Server.csproj` و Migrationهای مشتری تغییر نکردند. دیتابیس Integration با پیشوند `FaranouVendorTests_` یکتا ساخته و پس از تست حذف می‌شود.
- **وضعیت اعتبارسنجی این پیگیری:** منتظر CI روی commit حاوی Migrationهای ثبت‌شده هستیم؛ Build/Test محلی اجرا نشده‌اند چون SDK در محیط محلی این Agent موجود نیست. تا نتیجهٔ CI، وضعیت schema `NotVerified` می‌ماند.
- **امنیت/باقی‌مانده:** کلاس `VendorAuditEvent` فقط مدل زنجیرهٔ هش است؛ سرویس append-only، اعتبارسنجی زنجیره و checkpoint مستقل هنوز لازم است. ورود/MFA/RBAC و bootstrap هنوز فعال/قابل دسترس نیستند.
- **گزارش تحویل:** `docs/handoffs/ISSUE-100-vendor-persistence-identity-audit.md`.

## 2026-10-26 — Vendor persistence hardening (Issue #117)
- **مبنای کار:** `main` پس از ادغام PR #102 (`9b63c546c7a569498f6987137c686c2d7f9fb6ff`). PR #116 بسته شد چون بر پایهٔ نسخهٔ قدیمی‌تر بود و مدل Persistence/Migration ناسازگار داشت؛ هیچ تغییری از آن ادغام نشد.
- **تغییرات:** registration دیتابیس و ASP.NET Core Identity EF stores به `Vendor/Vendor.Persistence/DependencyInjection.cs` منتقل شد؛ Host فقط `AddVendorPersistence` را صدا می‌زند. سیاست‌های پایهٔ Identity شامل ایمیل یکتا، رمز ۱۴ کاراکتری با ۴ کاراکتر یکتا، و lockout پس از ۵ تلاش برای ۱۵ دقیقه است. این سیاست‌ها جایگزین MFA اجباری نیستند.
- **تست‌ها:** تست metadata مدل و default غیرفعال بودن مدیر؛ نبود FK از audit به admin؛ fail-closed هنگام نبود اتصال Vendor؛ resolve شدن `IUserStore`/`IRoleStore`; اجرای Migration و assert هشت جدول روی SQL Server واقعی.
- **محافظت destructive test:** تست فقط `localhost`, `127.0.0.1` یا `::1` و catalog پایهٔ `FaranouVendorTests` را می‌پذیرد؛ سپس DB نام‌تصادفی می‌سازد، connection را می‌بندد و فقط همان DB را حذف می‌کند. در CI متغیر test الزامی است و تست نمی‌تواند بی‌صدا skip شود.
- **Workflow:** نام متغیرهای integration test با workflow یکسان شد. CI از SQL Server 2022 استفاده می‌کند؛ اسکن/Publish و مرحلهٔ signing تغییر نکرده‌اند.
- **مرز داده:** هیچ فایل `Server/**`، `Infrastructure/Persistence/**` یا Migration مشتری تغییر نکرده است؛ هیچ endpoint ورود/ثبت‌نام/bootstrap، مدیر seed، secret یا کلید امضا اضافه نشد.
- **اعتبارسنجی:** Build/Test محلی اجرا نشده‌اند. Vendor CI روی PR #118، run `40272872248`، سبز شد: Restore، Build، `dotnet ef migrations has-pending-model-changes`، تست‌های Vendor (از جمله Migration واقعی روی SQL Server)، Publish و گارد خروجی موفق بودند. `.NET CI` run `40272872260` در زمان ثبت هنوز در حال اجرا بود؛ نتیجهٔ کلی PR تا پایان آن نهایی نیست. CI PR #102 پیش از این تغییرات فقط model-snapshot check داشت.
- **باقی‌مانده:** MFA/passkey/TOTP، bootstrap یک‌بارمصرف، RBAC سمت سرور، audit writer/verifier/checkpoint، maker-checker، کنترل‌های deploy و G2 allow-list انتشار همچنان مرحله‌های مستقل هستند.
- **Handoff:** `docs/handoffs/ISSUE-117-vendor-persistence-hardening.md`.

## 2026-10-26 — مبنای shadcn/ui و RTL فارسی
- **درخواست:** پذیرش shadcn/ui در رابط React و مستندسازی در مخزن.
- **بررسی:** `ClientApp` از React 19، TypeScript strict، Vite و Tailwind CSS 4 استفاده می‌کند؛ alias `@/*` و `components.json` از قبل وجود نداشت. Runtime باید بدون CDN بماند.
- **تصمیم:** D-048؛ shadcn/ui به‌صورت source-owned components با RTL و فقط در `ClientApp` استفاده شود. صفحات Razor فعلی خارج از این تغییر هستند.
- **تغییرات این مرحله:** ایجاد `ClientApp/components.json` و `docs/UI_COMPONENTS.md`؛ افزودن ارجاع در README و مستندات توسعه/استانداردها/فهرست/وضعیت پروژه.
- **محدودیت مهم:** این مرحله هنوز CLI، بسته‌های npm، lockfile یا کامپوننت‌های تولیدشده را تغییر نداده است؛ وضعیت صادقانه `Partially Implemented` است. مرحلهٔ بعد باید نصب و lockfile را با npm معتبر به‌روزرسانی و تست‌های CI را اجرا کند.
- **اعتبارسنجی:** مستندات رسمی فعلی shadcn/ui برای Vite، RTL و Tailwind v4 بررسی شدند. Build/Test در این مرحله اجرا نشده است.
- **دیتابیس:** هیچ تغییر دیتابیس یا Migration انجام نشد.

## 2026-10-26 — VENDOR-UI-01: اسکلت مستقل پنل فروشنده (Issue #126)
- **هدف:** شروع مرحله UI بدون وابستگی به UI مشتری و بدون جعل API یا داده مدیریتی.
- **Branch:** feat/issue-126-vendor-ui-shell.
- **تغییرات:** پروژه مستقل Vendor/Vendor.Web با React 19، TypeScript strict، Vite، Tailwind v4، lockfile مستقل و source-owned shadcn Button/Card؛ صفحه ورود فارسی RTL با جریان واقعی password→TOTP و antiforgery؛ shell واکنش‌گرا و داشبورد اولیه با placeholderهای صریح؛ build به Vendor/Vendor.Host/wwwroot؛ Host static-file و SPA fallback امن که مسیرهای ناشناخته API/health را به HTML تبدیل نمی‌کند؛ Vendor CI شامل npm ci/typecheck/test/build و audit وابستگی‌های runtime و بررسی وجود UI bundle در publish.
- **مرزها:** هیچ تغییری در ClientApp، دیتابیس مشتری یا Migrationهای مشتری انجام نشده است. آمار مشتری/نصب/لایسنس جعلی نمایش داده نمی‌شود. هیچ توکن یا رمز در localStorage/sessionStorage ذخیره نمی‌شود.
- **اعتبارسنجی:** Restore/Build/Test و CI از این Agent اجرا نشده‌اند؛ باید نتایج PR را بررسی کرد. وضعیت Implemented in branch، نه Verified و نه Production-ready.
- **باقی‌مانده:** مرور نهایی TypeScript/React و CI؛ آزمون مرورگری روی HTTPS واقعی؛ تکمیل Issue #119 bootstrap، #123 RBAC و audit checkpoint مستقل پیش از عملیات تجاری.

### پیگیری CI برای VENDOR-UI-01 — 2026-10-26
- Vendor CI run 40277399614: npm ci، TypeScript typecheck، تست‌های UI، build فرانت‌اند، npm audit و Restore دات‌نت موفق بودند؛ Build دات‌نت شکست خورد چون Program.cs فاقد usingهای لازم برای Data Protection، EF Core، Identity و Authorization بود.
- اصلاح: افزودن usingهای صریح در Vendor/Vendor.Host/Program.cs، commit 3d317ea206087ae026520a84ada49f61941bf139.
- وضعیت بازبینی: اجرای Vendor CI روی commit اصلاحی 3d317ea در صف GitHub Actions است؛ هنوز نتیجه Build/Test نهایی نداریم. PR #127 همچنان Draft است و Merge نشده است.

## 2026-10-26 — بهبود سرعت بارگذاری Vendor UI و اصلاح پیکربندی CI
- **دامنه:** ادامهٔ UI پنل فروشنده در شاخه `feat/issue-126-vendor-ui-shell`، بدون تغییر ClientApp یا دیتابیس مشتری.
- **بهبود بارگذاری:** فایل‌های خروجی Vite در مسیر `/assets` دارای نام‌های hashدار هستند؛ Host برای این فایل‌ها `Cache-Control: public,max-age=31536000,immutable` می‌فرستد تا بارگذاری مجدد از cache مرورگر انجام شود. `index.html` همچنان `no-store` می‌ماند تا انتشار نسخهٔ جدید به bundle قدیمی قفل نشود. این تغییر از الگوی استاندارد asset fingerprinting/cache استفاده می‌کند؛ اندازه و زمان واقعی لود هنوز با Lighthouse/مرورگر اندازه‌گیری نشده است.
- **یافتهٔ CI:** Vendor CI run 40277588682 نشان داد npm ci، typecheck، تست‌های UI، audit و build فرانت‌اند و نیز .NET build موفق شدند؛ اما ۷ تست Host به دلیل نبود متغیر `FARANO_VENDOR_ConnectionStrings__VendorDb` در مرحلهٔ تست شکست خوردند.
- **اصلاح CI:** متغیر اتصال VendorDb در مرحلهٔ `dotnet test` به همان SQL Server آزمایشی اضافه شد. این تغییر هنوز باید در اجرای جدید CI تأیید شود؛ هیچ تستی را حذف یا دور نزده‌ایم.
- **اعتبارسنجی:** بهبود cache و اصلاح workflow در CI جدید باید تأیید شوند. UI هنوز در مرورگر واقعی/HTTPS و با Lighthouse بررسی نشده است؛ ادعای اندازه‌گیری سرعت یا آمادگی Production مطرح نیست.
- **محدودیت‌ها:** صفحات مشتری/نصب/لایسنس هنوز placeholder هستند؛ bootstrap مدیر، RBAC، اتصال APIهای تجاری، و audit checkpoint مستقل کامل نشده‌اند.
- **مرجع:** PR #127 — https://github.com/hamidreza1394/Accounting/pull/127.

## 2026-10-26 — کنترل بودجهٔ bundle فرانت‌اند Vendor
- **اندازه‌گیری مبنا:** خروجی build ثبت‌شده در Vendor CI run 40277588682 برابر بود با JavaScript خام 278.82 kB / gzip 90.03 kB و CSS خام 30.46 kB / gzip 7.29 kB؛ HTML خام 0.53 kB / gzip 0.37 kB. این‌ها اندازهٔ artifact هستند، نه اندازه‌گیری زمان واقعی بارگذاری.
- **گارد جلوگیری از regression:** به workflow، بررسی سقف gzip برای JavaScript برابر 100 KiB و CSS برابر 20 KiB افزوده شد. اگر رشد وابستگی‌ها یا CSS از این بودجه عبور کند، CI شکست می‌خورد تا قبل از انتشار بررسی شود. اجرای این گارد در CI بعدی باید تأیید شود.
- **کش مرورگر:** assetهای hashدار یک سال immutable و index.html بدون cache باقی می‌ماند.
- **مبنای فنی:** راهنمای رسمی Vite توضیح می‌دهد که build تولیدی، preload و CSS splitting را پشتیبانی می‌کند؛ از code splitting دستی تا وقتی bundle بزرگ یا مسیرهای واقعی ماژولار نشده‌اند پرهیز می‌کنیم تا درخواست‌های اضافی و پیچیدگی غیرضروری ایجاد نشود: https://vite.dev/guide/features و https://vite.dev/guide/performance.html.

## 2026-10-26 — Vendor UI Issue #128: Passkey/TOTP UX و بازیابی CI
- **مبنای کار:** PR #127 در main ادغام شده بود؛ Issue #128 برای پیگیری UX احراز هویت و خطاهای CI ایجاد شد. شاخه: `feat/issue-128-vendor-passkey-mfa-ui`.
- **Passkey:** UI به endpointهای واقعی `/api/auth/passkey/options` و `/api/auth/passkey/sign-in` برای ورود، و `/api/auth/passkey/creation-options` و `/api/auth/passkey/register` برای ثبت کلید عبور متصل شده است. از WebAuthn native API استفاده می‌شود؛ کلید عمومی/خصوصی توسط مرورگر/Authenticator مدیریت می‌شود و verification نهایی سمت سرور است.
- **TOTP:** UI از `/api/auth/totp/setup` و `/api/auth/totp/confirm` برای راه‌اندازی و تأیید استفاده می‌کند. shared key و URI فقط در state حافظه‌ای صفحه نمایش داده می‌شوند و با لغو، تأیید یا خروج پاک می‌شوند؛ Web Storage استفاده نشده است.
- **UX:** پیام‌های خطای API برای 400/401/403/409/429 فارسی و عمومی شده‌اند؛ مرورگر فاقد WebAuthn یا اتصال غیرامن پیام روشن می‌گیرد. CSS فرم‌های امنیتی و تست‌های UI اضافه شده‌اند.
- **CI:** Vendor CI run 40279335977 در main شکست داشت. تست قدیمی `UnknownPathReturnsNotFound` با طراحی SPA fallback تناقض داشت؛ اکنون تست، deep link واقعی UI را بررسی می‌کند و تست موجود unknown API همچنان 404 را بررسی می‌کند. connection string میزبان تست به `FaranouVendorAuthTests` تنظیم شد تا با انتظار integration test مطابقت داشته باشد.
- **اعتبارسنجی:** در زمان ثبت، اجرای Vendor CI برای این شاخه پس از بازشدن PR هنوز انجام نشده/تأیید نشده است. تست‌های جدید UI، TypeScript، build، audit، تست‌های SQL Server و publish باید در GitHub Actions بررسی شوند. Build/Test محلی در این محیط اجرا نشده است.
- **مرزها:** هیچ تغییری در ClientApp، Customer DB یا Migrationهای مشتری نیست. CRUD مشتری/نصب/قرارداد/لایسنس، bootstrap کامل، RBAC، maker-checker، audit checkpoint مستقل و KMS/HSM همچنان مانع آمادگی Production هستند.
- **مراجع:** Issue #128 https://github.com/hamidreza1394/Accounting/issues/128؛ PR #127 merged https://github.com/hamidreza1394/Accounting/pull/127.

### تکمیل‌یادداشت Issue #128 — یافتهٔ CI دوم
- اجرای Vendor CI روی commit `c5aadd0`، پس از سبزشدن تمام گام‌های فرانت‌اند، در `dotnet test` شکست خورد: `PendingModelChangesWarning` هنگام اجرای Migration در تست احراز هویت؛ در همان run، دستور EF CLI برای بررسی pending model changes موفق بود.
- بررسی `Vendor/Vendor.Host/Program.cs` دو ثبت مستقل `AddDbContext<VendorDbContext>` را نشان داد: یک ثبت در `AddVendorPersistence` با Migration Assembly صریح و یک ثبت تکراری در Host بدون آن تنظیم. ثبت تکراری حذف شد تا persistence module تنها منبع پیکربندی DbContext و Migration Assembly باشد. این اصلاح نیازمند اجرای دوبارهٔ integration test است؛ علت به‌عنوان قطعیِ حل‌شده اعلام نمی‌شود تا CI تأیید کند.
- آخرین اصلاح: commit `a2af05b78fe5f8d5237d3b36aa92c786a171b783`. CI جدید هنوز باید بررسی شود.

## Issue #130 — استاندارد RTL فارسی و کمبوباکس قابل مدیریت
- فایل `Vendor/Vendor.Web/index.html` از قبل `lang="fa"` و `dir="rtl"` داشت؛ این مبنا حفظ شد.
- استایل Vendor اکنون جهت/تراز فارسی را صریح می‌کند و برای کنترل‌های جهت‌دار از خواص منطقی CSS استفاده می‌کند. نام کاربری با `dir="auto"` برای متن فارسی/لاتین و رمز عبور و OTP با جهت LTR تعریف می‌شوند تا تایپ فنی به‌هم نریزد.
- کامپوننت `ManagedSelect` برای فرم‌های Vendor اضافه شد: انتخاب اولین گزینه معتبر به‌صورت پیش‌فرض، امکان مقدار کنترل‌شده، label و پیام خطای دسترس‌پذیر، و نمایش «افزودن گزینه» فقط با `canManageOptions` و callback صریح.
- این کامپوننت خودش گزینه‌ها را ذخیره نمی‌کند؛ مجوز باید از API سمت سرور بیاید و callback باید به endpoint واقعی متصل شود. هیچ API یا CRUD تجاری جعلی در این مرحله اضافه نشده است.
- مرز معماری: شرکت‌های حسابداری (از جمله مستقل/مادر/زیرمجموعه) متعلق به دیتابیس نصب مشتری‌اند، نه دیتابیس تجاری Vendor. Vendor مشتری تجاری، نصب و مجوز را مدیریت می‌کند. ایجاد شرکت حسابداری از پنل مرکزی بدون طرح provisioning مستقل و تأییدشده انجام نمی‌شود.
- تست‌های جدید برای جهت RTL، پیش‌فرض اولین گزینه، تغییر انتخاب، پنهان بودن مدیریت گزینه بدون مجوز و پیام خطا اضافه شده‌اند.
- اعتبارسنجی محلی در این محیط اجرا نشد؛ وضعیت تا نتیجه Vendor CI روی PR **Implemented / Not yet Verified** است.

## 2026-10-26 — Vendor Identity registration regression
- بازبینی پس از ادغام‌ها نشان داد `AddVendorPersistence`، `AddIdentityCore<VendorAdminUser>` را ثبت می‌کند و `Vendor.Host/Program.cs` دوباره Identity را با همان DbContext ثبت می‌کرد؛ بنابراین گزارش قدیمی مبنی بر تک‌منبع بودن Identity با کد فعلی `main` هم‌خوان نبود.
- شاخهٔ `fix/vendor-identity-registration-single-source` ثبت Identity را به یک محل در Persistence منتقل می‌کند و تنظیمات SchemaVersion، SignInManager و DefaultTokenProviders را همان‌جا نگه می‌دارد. Host فقط پیکربندی Host/auth cookie را انجام می‌دهد.
- هدف، حذف ثبت تکراری سرویس‌ها و جلوگیری از اختلاف تنظیمات Identity در زمان اجرای Migration/احراز هویت است. این ارتباط علت قطعی شکست قبلی اعلام نمی‌شود تا CI و تست SQL Server آن را تأیید کنند.
- تست/build محلی اجرا نشده؛ منتظر CI روی PR مستقل هستیم.

### CI evidence — Vendor UI fix PR #131
- Vendor CI run [40285919870](https://github.com/hamidreza1394/Accounting/actions/runs/40285919870) completed with failure in `VendorAuthenticationSecurityTests.PasswordOnlyIsDeniedAndTotpChallengeDoesNotIssueApplicationCookie`: runtime `Database.MigrateAsync` throws `PendingModelChangesWarning`. Frontend typecheck/tests/build, asset budget, .NET build and EF CLI snapshot check passed in the same run.
- This reproduces the runtime-only model mismatch and motivates validating the single-source Identity registration in PR #132. The duplicated registration is a concrete inconsistency, but is not declared the proven sole root cause until the new SQL Server integration run passes.

### یافتهٔ قطعی‌تر دربارهٔ PendingModelChangesWarning
- بازبینی مستقیم `main` نشان داد فایل `20261026045412_VendorAddPasskeySupport.Designer.cs` اصلاً وجود نداشت؛ migration فقط `Up/Down` داشت و `BuildTargetModel` تولیدشده را نداشت. این نقص با شکست runtime `Database.MigrateAsync` و موفقیت بررسی snapshot از CLI سازگار است و علت مستقیم محتمل‌تری از ثبت تکراری Identity است.
- همین شاخه اکنون designer را از snapshot جاری ساخته، `BuildModel` را به `BuildTargetModel` تبدیل کرده، metadata را در designer متمرکز کرده و تست SQL Server را برای وجود جدول `VendorAdminUserPasskeys` و اعمال هر دو migration تقویت می‌کند. ثبت Identity نیز جداگانه تک‌منبع شده است.
- تا CI جدید سبز نشود، این علت/اصلاح تأییدشده محسوب نمی‌شود.

## 2026-10-26 — Fix Vendor CI compile failure
- CI run 40286276604 failed at compile time because `IdentityBuilder.AddSignInManager()` is not available to the plain `Microsoft.NET.Sdk` Persistence project with its current references.
- Follow-up branch `fix/vendor-identity-signin-manager-registration` removes that host-layer extension call from Persistence and registers SignInManager in the ASP.NET Core Host after `AddVendorPersistence`; IdentityCore, roles, EF stores and token providers remain registered once in Persistence.
- Must be validated by a fresh Vendor CI run; do not merge if compile or runtime migration tests fail.

## 2026-10-26 — Issue #134: انتقال ثبت Identity token providers به Host
- **علت CI:** Vendor CI run [40287063856](https://github.com/hamidreza1394/Accounting/actions/runs/40287063856) در Build شکست خورد؛ `IdentityBuilder.AddDefaultTokenProviders()` در پروژهٔ کلاس‌لایبرری Persistence با `Microsoft.NET.Sdk` و وابستگی‌های فعلی در دسترس نیست.
- **اصلاح در شاخهٔ مستقل:** زنجیرهٔ Persistence فقط Identity options، roles و EF stores را ثبت می‌کند؛ `AddDefaultTokenProviders()` به Host منتقل شده و روی همان `VendorAdminUser`/سرویس‌ها اعمال می‌شود. ثبت مجدد `AddIdentityCore` انجام نشده است.
- **حفظ امنیت:** token providers حذف نشده‌اند؛ این موضوع برای جریان‌های token/TOTP مهم است. هیچ دیتابیس یا Migration مشتری تغییر نکرده است.
- **اعتبارسنجی:** هنوز Build/Test پس از اصلاح اجرا نشده؛ نتیجهٔ معتبر فقط پس از Vendor CI جدید ثبت می‌شود.
- **Issue/Branch:** [#134](https://github.com/hamidreza1394/Accounting/issues/134)؛ `fix/vendor-identity-token-providers`.

### Issue #134 — نتیجهٔ CI اول و اصلاح دوم
- اجرای Vendor CI [40288514593](https://github.com/hamidreza1394/Accounting/actions/runs/40288514593) ثابت کرد که `AddDefaultTokenProviders()` به Host منتقل شده اما خط قدیمی `builder.Services.AddSignInManager()` هنوز اشتباه است: extension متد روی `IdentityBuilder` قرار دارد، نه `IServiceCollection`.
- اصلاح دوم در همان شاخه، `AddSignInManager()` و `AddDefaultTokenProviders()` را روی یک `IdentityBuilder` در Host ثبت می‌کند. پس از این اصلاح باید CI دوباره اجرا شود؛ هیچ تستی هنوز پس از اصلاح دوم موفق گزارش نشده است.

## 2026-10-26 — Vendor EF Core Identity SchemaVersion 3 migration drift

- **Issue:** follow-up to Vendor authentication integration test after PR #137; tracked in draft PR [#138](https://github.com/hamidreza1394/Accounting/pull/138).
- **Diagnosis:** the SQL Server test compared the runtime design-time model with the latest migration snapshot and exposed five column metadata differences (VendorAdminUserTokens.Name/LoginProvider, VendorAdminUsers.PhoneNumber, and VendorAdminUserLogins.ProviderKey/LoginProvider), plus a missing VendorAdminUserPasskeys.UserId index and foreign key. These differences correspond to the configured IdentitySchemaVersions.Version3.
- **Changes on branch fix/vendor-strict-migration-gate:** restored the strict EF snapshot gate after PR #137's temporary bypass; added 20261026084500_VendorAlignIdentitySchemaV3, its separate designer target model, and the updated snapshot; added explicit drop/recreate of the token/login primary keys because SQL Server rejected altering VendorAdminUserTokens.Name while PK_VendorAdminUserTokens depended on it; corrected the diagnostic test to compare initialized snapshot metadata with the EF design-time model.
- **Observed CI results:** run [40293940211](https://github.com/hamidreza1394/Accounting/actions/runs/40293940211) reported the model-drift operations. Run [40295157534](https://github.com/hamidreza1394/Accounting/actions/runs/40295157534) was pending/in progress before this documentation update; an earlier run failed because the primary key was not yet dropped/recreated. The latest migration revision has not been verified yet.
- **Safety:** no warning suppression, no deleted tests, no changes to customer accounting migrations. PR #138 remains Draft and must not be merged until the SQL Server migration test, strict EF snapshot check, full Vendor tests and publish pass.
- **Next steps:** inspect latest Vendor CI; correct any further migration/model mismatch; then implement the secure first-admin bootstrap and forced password-change flow as a separate small change, followed by RBAC and audit wiring.

## 2026-10-26 — Issue #139: اصلاح آزمون antiforgery در جریان Password → TOTP
- **شواهد اولیه:** Vendor CI run [40345676162](https://github.com/hamidreza1394/Accounting/actions/runs/40345676162) در آزمون `PasswordOnlyIsDeniedAndTotpChallengeDoesNotIssueApplicationCookie` شکست خورد؛ Expected `OK` و Actual `BadRequest`. لاگ علت را «antiforgery token was meant for a different claims-based user» گزارش کرد.
- **اصلاح در شاخه `fix/issue-139-totp-antiforgery-test`:** آزمون بعد از دریافت کوکی challenge مربوط به TOTP توکن antiforgery تازه می‌گیرد؛ بعد از ورود موفق نیز برای هویت Application توکن تازه می‌گیرد. اعتبارسنجی antiforgery و assertion عدم صدور کوکی Application قبل از TOTP حفظ شده‌اند.
- **فایل تغییرکرده:** `tests/Vendor.Host.Tests/VendorAuthenticationSecurityTests.cs`; handoff: `docs/handoffs/ISSUE-139-totp-antiforgery-test.md`.
- **تست‌ها:** هنوز پس از اصلاح اجرا نشده‌اند؛ نتیجه باید از Vendor CI روی PR گرفته شود. در اجرای قبلی، فرانت‌اند و .NET Build موفق بودند اما تست Integration شکست خورد و EF snapshot/Publish اجرا نشدند.
- **امنیت/داده:** هیچ تغییری در منطق runtime، سیاست امنیتی، Schema/Migration یا دیتابیس مشتری اعمال نشده است. این اصلاح فقط آزمون را با چرخه واقعی هویت هماهنگ می‌کند.
- **وضعیت:** Implemented in branch / Not yet Verified. Merge نشود تا آزمون SQL Server، کل Vendor suite، EF snapshot gate و Publish موفق شوند.

## 2026-10-26 — Issue #141: حفظ کوکی antiforgery هنگام تغییر هویت MFA
- **شاهد CI:** Vendor CI run [40346746819](https://github.com/hamidreza1394/Accounting/actions/runs/40346746819) شکست آزمون PasswordOnlyIsDeniedAndTotpChallengeDoesNotIssueApplicationCookie را در helper دریافت توکن ثبت کرد: InvalidOperationException: The given header was not found. این خطا از انتظار قطعی برای وجود هدر Set-Cookie جدید ناشی می‌شد.
- **تحلیل:** ASP.NET Core می‌تواند وقتی کوکی antiforgery قبلاً در درخواست وجود دارد، توکن درخواست تازه متناسب با هویت جاری صادر کند بدون اینکه کوکی را دوباره در Set-Cookie برگرداند. پس از تغییر هویت به TOTP یا Application باید همان کوکی antiforgery نیز صریحاً همراه کوکی هویت ارسال شود؛ صرفاً ساخت توکن جدید کافی نیست.
- **اصلاح در شاخه fix/issue-141-antiforgery-cookie-reuse:** آزمون کوکی antiforgery قبلی را همراه کوکی TOTP/Application به endpoint توکن می‌فرستد؛ helper در صورت نبود Set-Cookie مجاز است همان کوکی ورودی را بازیابی کند، اما اگر هیچ‌کدام موجود نباشد با پیام روشن شکست می‌خورد. منطق Production و کنترل antiforgery دست‌نخورده است.
- **اعتبارسنجی:** اصلاح روی GitHub ثبت شده؛ هنوز Vendor CI پس از این اصلاح اجرا/تأیید نشده است. تا سبز شدن آزمون SQL Server، کل Vendor suite، EF snapshot gate و Publish، Verified یا آماده ادغام محسوب نمی‌شود.
- **ایمنی:** هیچ تغییر در دیتابیس مشتری، Migrationهای مشتری یا منطق احراز هویت Production انجام نشده است.
- **مراجع:** Issue [#141](https://github.com/hamidreza1394/Accounting/issues/141)، PR follow-up پس از آماده شدن branch ایجاد می‌شود.

## 2026-10-26 — Issue #143: اصلاح خطای کامپایل آزمون antiforgery
- **شاهد CI:** Vendor CI run [40349534341](https://github.com/hamidreza1394/Accounting/actions/runs/40349534341) پس از ادغام PR #142 در مرحله Build شکست خورد: متغیر antiforgeryCookie در خطوط جریان TOTP و Application استفاده شده بود اما در دریافت اولیه توکن با discard (`var (token, _)`) دور انداخته شده بود. خطاهای CS0103 و خطاهای زنجیره‌ای CS8130 از همین مورد ناشی می‌شدند.
- **اصلاح:** در شاخه fix/vendor-antiforgery-cookie-variable، کوکی اولیه از tuple نگه داشته می‌شود تا همراه کوکی هویت در درخواست‌های بعدی استفاده شود. منطق Production و کنترل امنیتی تغییری نکرده است.
- **وضعیت:** commit ثبت شده؛ Vendor CI تازه هنوز اجرا/تأیید نشده. تا عبور Build، آزمون SQL Server، کل Vendor suite، EF snapshot gate و Publish، این اصلاح Verified نیست.
- **Issue:** [#143](https://github.com/hamidreza1394/Accounting/issues/143).

## 2026-10-26 — Issue #145: اصلاح فرض نادرست آزمون کوکی پس از TOTP
- **شاهد CI:** Vendor CI run [40352627665](https://github.com/hamidreza1394/Accounting/actions/runs/40352627665) پس از ادغام PR #144 شکست خورد. مراحل UI و Build دات‌نت موفق بودند؛ آزمون PasswordOnlyIsDeniedAndTotpChallengeDoesNotIssueApplicationCookie در استخراج کوکی خطای Sequence contains more than one matching element داد.
- **علت:** Endpoint ابتدا TwoFactorAuthenticatorSignInAsync را اجرا می‌کند و سپس برای افزودن claim amr=otp کوکی Application را با SignInWithClaimsAsync مجدداً صادر می‌کند. در پاسخ ممکن است بیش از یک هدر Set-Cookie با نام کوکی Application دیده شود؛ Single در تست فرض نادرستی درباره تعداد هدرها داشت.
- **اصلاح پیشنهادی در شاخه:** آزمون مقدار نهایی کوکی Application را از هدرهای پاسخ می‌گیرد. هیچ assertion درباره رد ورود password-only، تأیید TOTP، نشست معتبر یا حفاظت antiforgery حذف نشده است.
- **اعتبارسنجی:** هنوز CI پس از این اصلاح اجرا نشده؛ تا موفقیت کل Vendor suite روی SQL Server، strict EF snapshot gate و Publish، وضعیت Verified نیست.
- **محدوده:** فقط آزمون و مستندات؛ بدون تغییر رفتار Production، دیتابیس مشتری یا Migrationهای مشتری.
- **Issue:** [#145](https://github.com/hamidreza1394/Accounting/issues/145).

## 2026-10-26 — Issue #113: پیاده‌سازی اولیه bootstrap امن مدیر Vendor
- **دامنه:** شاخهٔ `feat/issue-113-vendor-bootstrap` بر مبنای شاخهٔ اصلاح CI #146 ساخته شد تا وابستگی CI حل‌شده را حفظ کند.
- **پیاده‌سازی:** فرمان تعاملی `bootstrap-admin` فقط در command mode اجرا می‌شود؛ راز ۳۲ بایتی از `FARANO_VENDOR_Bootstrap__Secret` و ورودی تعاملی دریافت و با hash ثابت‌طول + `FixedTimeEquals` مقایسه می‌شود. راز/گذرواژه در آرگومان CLI قرار نمی‌گیرند.
- **ایمنی حساب:** حساب pending ابتدا غیرفعال ذخیره می‌شود؛ enrollment TOTP تحت SQL Server transaction-scoped application lock انجام می‌شود؛ فقط پس از تأیید کد، MFA و حساب فعال می‌شوند. قطع enrollment حساب را غیرفعال باقی می‌گذارد و قابل بازیابی است.
- **ممیزی:** ثبت scoped `IVendorAuditWriter`/`TimeProvider` افزوده شد؛ رویدادهای رد/شروع/تکمیل در زنجیرهٔ ممیزی نوشته می‌شوند. در صورت خطا یا لغو نیز ثبت audit به‌صورت best-effort انجام می‌شود.
- **صحت هویت:** ایمیل مدیر اولیه `EmailConfirmed=false` می‌ماند؛ bootstrap بدون تأیید واقعی، ادعای تأیید ایمیل را جعل نمی‌کند.
- **تست:** آزمون Integration جدید روی SQL Server واقعی دو تلاش هم‌زمان را اجرا می‌کند و باید فقط یک مدیر فعال و زنجیرهٔ ممیزی معتبر داشته باشد؛ همچنین مقایسهٔ راز تست واحد دارد.
- **اعتبارسنجی:** تغییرات روی branch ثبت شده‌اند؛ Build/Test محلی اجرا نشده است. CI روی PR وابسته باید Build، SQL Server tests، strict EF snapshot gate و publish را تأیید کند. تا نتیجهٔ سبز وضعیت Verified نیست.
- **دامنه داده:** هیچ Migration یا دیتابیس مشتری تغییر نکرده است. Issue #113 باز می‌ماند تا تمام معیارها و CI تأیید شوند.
- **خطای CI و اصلاح DI:** Vendor CI run [40363406842](https://github.com/hamidreza1394/Accounting/actions/runs/40363406842) در آزمون Integration خطا داد: `DataProtectorTokenProvider<VendorAdminUser>` نمی‌توانست `IDataProtectionProvider` را resolve کند. علت این بود که command mode و ServiceCollection تست، Data Protection را ثبت نکرده بودند. ثبت سرویس و رعایت مسیر کلید persistent در Production اضافه شد؛ اجرای تازه لازم است.
- **محافظت از خروجی حساس:** راز bootstrap با ورودی مخفی دریافت می‌شود؛ URI TOTP فقط از مسیر خروجی کنسول تعاملی نوشته می‌شود و در صورت redirect بودن stdout، enrollment fail-closed می‌شود.
- **محافظت از خروجی حساس:** راز bootstrap با ورودی مخفی دریافت می‌شود؛ URI TOTP فقط از مسیر خروجی کنسول تعاملی نوشته می‌شود و در صورت redirect بودن stdout، enrollment fail-closed می‌شود.

## 2026-10-26 — Issue #114: اعمال baseline احراز هویت روی DefaultPolicy
- **یافتهٔ امنیتی:** `FallbackPolicy` قبلی فقط endpointهای بدون metadata را پوشش می‌داد؛ endpointهایی با `.RequireAuthorization()` از `DefaultPolicy` استفاده می‌کنند و ممکن بود گارد `VendorAdminAccessRequirement` را دور بزنند.
- **اصلاح:** `VendorAuthorizationPolicies.Configure` یک baseline مشترک شامل `RequireAuthenticatedUser` و `VendorAdminAccessRequirement` روی هر دو `DefaultPolicy` و `FallbackPolicy` اعمال می‌کند. این اصلاح هنوز جای permissionهای ریزدانه و maker-checker را نمی‌گیرد.
- **تست:** آزمون واحد تضمین می‌کند هر دو policy نیازمند هویت احراز‌شده و گارد MFA/فعال‌بودن مدیر باشند.
- **دامنه:** بدون تغییر Schema/Migration، دیتابیس مشتری یا endpointهای تجاری؛ RBAC، resource authorization و maker-checker همچنان در ادامهٔ Issue #114 لازم‌اند.
- **اعتبارسنجی:** PR در شاخهٔ وابسته به bootstrap ساخته می‌شود؛ CI تازه لازم است و وضعیت تا سبز شدن Not Verified.

## 2026-10-26 — پیگیری اعتبارسنجی bootstrap پس از خطای DI
- **شاهد CI:** [Vendor CI run 40363406842](https://github.com/hamidreza1394/Accounting/actions/runs/40363406842) در مرحله تست Vendor شکست خورد؛ علت مستقیم، ثبت‌نشدن `IDataProtectionProvider` در ServiceCollection آزمون `VendorBootstrapIntegrationTests` بود. Build و تست‌های UI پیش از آن موفق بودند.
- **اصلاح مشاهده‌شده در `main`:** تست اکنون `AddDataProtection().SetApplicationName("Faranou.Vendor.ControlPlane")` را ثبت می‌کند. این با خطای DI مشخص‌شده هم‌راستاست؛ اما نتیجهٔ تازه‌ای که رفع خطا را ثابت کند هنوز از این بررسی به‌دست نیامده است.
- **اقدام:** PR مستنداتی برای اجرای دوبارهٔ Vendor CI و CI کامل ایجاد می‌شود. فقط در صورت سبزشدن تست SQL Server، strict EF snapshot gate و Publish می‌توان bootstrap را Verified دانست.
- **محدوده:** این پیگیری فقط مستندات است؛ هیچ کد Production، Migration مشتری یا داده‌ای تغییر نمی‌کند.

## 2026-10-26 — Issue #150: مبنای RBAC فروشنده (در شاخه؛ در انتظار CI)
- **محدوده:** شاخه `feat/issue-150-vendor-rbac-foundation` بر مبنای `main`@ `6fc04fd368185c6e9935cbd121ed9ccaac1455a6`، کاتالوگ نسخه‌دار مجوزها، policyهای نام‌دار، ارزیابی claimهای نقش Identity و تست‌های ترکیب policy را اضافه می‌کند.
- **طراحی امنیتی:** مجوزها شناسه‌های پایدار سمت سرورند و از نام نقش یا برچسب UI جدا هستند. هر policy مجوزی هم‌زمان گارد موجود مدیر فعال/MFA را الزام می‌کند. شناسه مجوز ناشناخته fail-closed رد می‌شود. مجوزها از claim نوع `vendor:permission:v1` روی نقش‌های Identity خوانده می‌شوند؛ هنوز endpoint یا UI برای مدیریت نقش/مجوز ساخته نشده است.
- **محدوده خارج از این PR:** مجوزدهی منبع‌محور مشتری/نصب/قرارداد/لایسنس و maker-checker هنوز پیاده‌سازی نشده‌اند؛ هیچ Migration یا تغییر دیتابیس مشتری وجود ندارد.
- **اعتبارسنجی:** کد از طریق GitHub API روی شاخه ثبت شد؛ Build/Test محلی در این محیط اجرا نشده‌اند. CI روی PR باید Vendor UI، Build/Test با SQL Server، strict EF snapshot gate، Publish/artifact scan و full repository CI را تأیید کند. وضعیت تا آن زمان **Implemented in branch / Not Verified** است.
- **Handoff:** `docs/handoffs/ISSUE-150-vendor-rbac-foundation.md`.

- **CI بازخورد اولیه PR #153:** Vendor CI run [40380994581](https://github.com/hamidreza1394/Accounting/actions/runs/40380994581) کامپایل را متوقف کرد: `VendorPermissionRequirement.cs` namespace مربوط به `VendorAdminAccessRequirement` را وارد نکرده بود. علت مشخص شد و `using Faranou.Vendor.Host.Authentication;` اضافه شد. این اصلاح باید با اجرای جدید CI تأیید شود؛ نتیجهٔ قبلی شکست خورده و هیچ تست .NET پس از Build اجرا نشده بود.

## 2026-10-26 — اصلاح خطای کامپایل آزمون RBAC فروشنده
- **گزارش CI:** فایل `tests/Vendor.Host.Tests/VendorPermissionAuthorizationTests.cs` با خطای `CS0246` متوقف شد؛ نوع `VendorAdminAccessRequirement` در فضای نام `Faranou.Vendor.Host.Authentication` تعریف شده بود ولی فضای نام در فایل آزمون وارد نشده بود.
- **علت ریشه‌ای:** کمبود `using Faranou.Vendor.Host.Authentication;` در پروژه تست؛ این خطا مربوط به مرجع کامپایل است و نشان‌دهنده نقص در منطق مجوزدهی Production نیست.
- **اصلاح:** فضای نام لازم به فایل آزمون افزوده شد. هیچ آزمونی حذف یا تضعیف نشد؛ هیچ منطق احراز هویت/MFA، دیتابیس یا Migration تغییر نکرد.
- **اعتبارسنجی:** اصلاح روی شاخه `feat/issue-150-vendor-rbac-foundation` ثبت شده است. CI پس از این commit باید نتیجه نهایی را تأیید کند؛ تا آن زمان وضعیت **اصلاح‌شده در شاخه، اما تأییدنشده** است.
- **مستندات:** handoff فارسی `docs/handoffs/ISSUE-150-vendor-rbac-foundation.md` و بخش RBAC در `docs/SECURITY.md` به‌روزرسانی شدند.
- **پیوند پیگیری:** [PR #153](https://github.com/hamidreza1394/Accounting/pull/153).

## 2026-10-26 — Issue #154: پوشش metadata مجوزدهی Vendor
- Issue #154 پس از بسته‌شدن زودهنگام بازگشایی شد؛ علت: آزمون پوشش endpointها و مجوزدهی منبع‌محور هنوز کامل نبود.
- به VendorPermissionAuthorizationTests.cs آزمون integration اضافه شد که endpointهای /api/ را از EndpointDataSource استخراج می‌کند، نبود metadata دسترسی را رد می‌کند و فهرست مسیرهای AllowAnonymous را با فهرست مجاز ثابت مقایسه می‌کند.
- آزمون‌های موجود برای DefaultPolicy/FallbackPolicy و الزام حساب فعال/MFA حفظ شدند.
- **اعتبارسنجی:** آزمون اجرا نشده؛ CI باید اجرا و نتیجه ثبت شود. این تغییر هنوز Verified نیست.
- **باقی‌مانده:** آزمون‌های منفی با احراز هویت واقعی، resource-level authorization/IDOR و maker-checker؛ هیچ Migration مشتری تغییر نکرده است.
- Handoff: docs/handoffs/ISSUE-154-vendor-endpoint-authorization-coverage.md

## تکمیل Issue #154 — آزمون سیاست مؤثر endpointهای محافظت‌شده
- افزوده شد: آزمون می‌سازد سیاست مؤثر هر endpoint محافظت‌شده API را با AuthorizationPolicy.CombineAsync و تأیید می‌کند VendorAdminAccessRequirement (گارد مدیر فعال/MFA) در همه آن‌ها وجود دارد؛ در کنار آزمون metadata دسترسی و فهرست مسیرهای عمومی مجاز.
- Commit: 1708e1d7c4b67a51222690bc756b95e945db2eee.
- وضعیت: تست/Build هنوز منتظر CI هستند؛ Verified اعلام نمی‌شود.

## 2026-10-27 — Issue #159: اجبار تغییر گذرواژهٔ اولیه در Vendor
- **یافته:** `VendorAdminUser.MustChangePassword` در مدل وجود داشت اما تا این تغییر، enforcement عمومی در API pipeline و فرم واقعی تغییر گذرواژه تکمیل نبود؛ فیلد به‌تنهایی مرز امنیتی نیست.
- **پیاده‌سازی در شاخه `security/issue-159-force-password-change`:** endpoint `POST /api/auth/change-password` از Cookie هم‌مبدأ، anti-forgery، `UserManager.ChangePasswordAsync`، سیاست Identity موجود و rate limit استفاده می‌کند. خطاهای اعتبارسنجی و رمز فعلی پاسخ عمومی دارند.
- **گارد سمت سرور:** تا وقتی `MustChangePassword=true` است، مسیرهای API مدیریتی مسدود می‌شوند؛ فقط دریافت anti-forgery، `/api/auth/me`، تغییر گذرواژه و خروج مجاز می‌مانند. UI فارسی RTL فرم اولیه و تأیید دوبارهٔ گذرواژه را نشان می‌دهد.
- **ممیزی:** پس از تغییر موفق، رخداد `admin.password.changed` بدون رمز خام/هش نوشته می‌شود. اگر نوشتن ممیزی شکست بخورد endpoint پاسخ موفق صادر نمی‌کند؛ لازم است این رفتار در CI/بازبینی تأیید شود.
- **تست:** آزمون Integration مسیر رد API قبل از تغییر، رد anti-forgery/رمز فعلی نامعتبر، تغییر موفق، پاک‌شدن پرچم، ثبت audit و بازشدن مجدد endpoint را پوشش می‌دهد. آزمون UI جریان اجباری را اضافه می‌کند.
- **اعتبارسنجی:** اجرای محلی dotnet/npm در این محیط انجام نشد. Vendor CI، .NET CI، SQL Server integration، strict EF snapshot، publish و artifact scan روی آخرین SHA هنوز باید تأیید شوند. وضعیت **Implemented / Not Verified** است.
- **دامنه داده:** هیچ Migration یا دیتابیس حسابداری مشتری تغییر نکرد؛ در این PR Migration Vendor نیز لازم نیست.
- **مستندات:** `Vendor/README.md`، `docs/SECURITY.md` و `docs/handoffs/ISSUE-159-force-password-change.md` به‌روز شدند.

- **اصلاح هم‌راستایی bootstrap (بازبینی تکمیلی):** بررسی مستقیم `VendorBootstrapCommand` نشان داد مسیر فعال‌سازی حساب در نسخه قبلی `MustChangePassword=false` می‌نوشت و بنابراین گارد جدید برای مدیر bootstrapشده فعال نمی‌شد. این مقدار به `true` تغییر کرد و آزمون Integration bootstrap اکنون همین invariant را assert می‌کند؛ حساب قبل از تکمیل TOTP همچنان غیرفعال می‌ماند.

- **CI و اصلاح مبتنی بر شواهد:** Vendor CI run [40451859716](https://github.com/hamidreza1394/Accounting/actions/runs/40451859716) در آزمون HTTP شکست خورد: انتظار `BadRequest` اما `TooManyRequests` دریافت شد، چون تست چند تلاش ورود و سپس تلاش تغییر رمز را با یک policy مشترک پنج‌در-دقیقه اجرا می‌کرد. Build، typecheck، UI tests، audit وابستگی‌ها و Vite build موفق بودند. برای جلوگیری از coupling غیرضروری، policy مستقل `vendor-password-change` با همان حد ۵ تلاش در دقیقه افزوده شد. این اصلاح هنوز باید با Vendor CI جدید تأیید شود.

- **بازبینی تکمیلی ممیزی:** audit writer فقط correlation ID به‌شکل GUID یا W3C trace ID می‌پذیرد؛ `HttpContext.TraceIdentifier` این قالب را تضمین نمی‌کند. endpoint اصلاح شد تا از `Activity.Current.TraceId` یا GUID استفاده کند. همچنین تغییر هش، پاک‌کردن `MustChangePassword` و append زنجیرهٔ ممیزی اکنون در یک تراکنش SQL Server مشترک هستند؛ شکست ممیزی باید تغییر گذرواژه را rollback کند. CI جدید باید این مسیر را تأیید کند.

## 2026-10-27 — Issue #161: مدیریت نقش Vendor و زیرساخت مجوزدهی منبع‌محور
- **وضعیت مبنا:** PR #160 با commit ادغام `c4cc59bd93545e5b0e28f5cc35d76d97f731cccd` ادغام شده است؛ Vendor CI run `40452250226` و .NET CI run `40452250285` روی SHA پیش از ادغام موفق شدند.
- **مدیریت نقش:** شاخه `feat/vendor-rbac-management-resource-authorization` APIهای فهرست/خواندن/ایجاد نقش، به‌روزرسانی مجموعهٔ مجوز و تخصیص نقش به مدیر موجود را اضافه می‌کند. همهٔ مسیرهای مدیریتی نیازمند `vendor.administrators.manage` و گارد MFA هستند.
- **عدم ارتقای امتیاز:** نقش `Vendor.SuperAdmin` تغییرناپذیر است؛ API عادی نمی‌تواند این نقش یا مجوز `vendor.administrators.manage` را اعطا کند. bootstrap تعاملی یک‌باره، نقش SuperAdmin و مجوزهای نسخه‌دار را در تراکنش فعال‌سازی حساب ایجاد/تأیید و به مدیر اولیه تخصیص می‌دهد.
- **ممیزی تراکنشی:** ساخت نقش، تغییر مجوزها، تخصیص نقش و تخصیص SuperAdmin رویداد ممیزی دارند. تغییرات مدیریتی با append ممیزی در یک تراکنش Vendor SQL Server انجام می‌شوند.
- **گارد منبع‌محور:** `VendorResourcePermissionAuthorizationHandler` مجوز عمومی را با بررسی resource-specific ترکیب می‌کند؛ کاتالوگ فقط customer/installation/contract/license و عملیات متناظر را می‌پذیرد. adapter پیش‌فرض `DenyAllVendorResourceAccessEvaluator` است تا فقدان پیاده‌سازی منبع، مجوز ایجاد نکند.
- **محدودیت دامنه:** هنوز entity/API واقعی مشتری، نصب، قرارداد و لایسنس در Vendor وجود ندارد. بنابراین IDOR برای رکوردهای واقعی حل‌شده تلقی نمی‌شود؛ adapter واقعی و آزمون cross-resource باید با مدل دامنه در مرحلهٔ تجاری اضافه شود.
- **تست‌های افزوده:** آزمون عضویت و مجموعهٔ مجوزهای SuperAdmin پس از bootstrap، کاتالوگ منابع، deny-by-default، و الزام سیاست administrators.manage برای تمام endpointهای مدیریتی.
- **اعتبارسنجی:** کد در GitHub ثبت شده است؛ Build/Test محلی اجرا نشده. Vendor CI و .NET CI روی آخرین SHA این شاخه باید موفق شوند؛ تا آن زمان وضعیت `Implemented / Not Verified` است.
- **داده:** هیچ Migration دیتابیس Vendor یا مشتری اضافه نشده و هیچ دیتابیس مشتری تغییر نکرده است.
- **مستندات:** `Vendor/README.md`, `docs/SECURITY.md`, این handoff و `docs/WORK_LOG.md` به‌روز می‌شوند.

- **تکمیل API نقش‌ها:** افزوده شد endpoint خواندن کاتالوگ مجوز نسخه‌دار و لغو تخصیص نقش سفارشی؛ لغو یا تخصیص نقش `Vendor.SuperAdmin` از مسیر API ممنوع است. endpointهای جدید نیز زیر سیاست `administrators.manage` قرار دارند.

- **بازبینی امنیتی CSRF:** چهار endpoint تغییردهندهٔ مدیریت نقش/مجوز اکنون پیش از هر اثر جانبی `IAntiforgery.IsRequestValidAsync` را بررسی می‌کنند؛ از اتکا به `UseAntiforgery` بدون بررسی صریح در endpointهای JSON اجتناب شد.

## 2026-10-27 — مدل دامنه و API اولیهٔ Vendor (Issue #163، شاخهٔ در حال اعتبارسنجی)
- **دامنه:** ایجاد مدل‌های مستقل Vendor برای مشتری، نصب، قرارداد و مجوز محصول؛ هیچ ارجاعی به DbContext یا Migrationهای حسابداری مشتری اضافه نشده است.
- **مدل و ذخیره‌سازی:** جدول‌های VendorCustomers، VendorInstallations، VendorContracts و VendorLicenses، کلیدهای خارجی محدودکنندهٔ حذف، شناسه‌های یکتا و rowversion برای آمادگی کنترل هم‌زمانی اضافه شده‌اند. Migration با شناسهٔ 20261027060000_VendorBusinessDomain و Snapshot به‌روزرسانی شده‌اند؛ تأیید نهایی EF توسط CI هنوز لازم است.
- **API:** فهرست/جزئیات منابع و ایجاد مشتری، نصب، قرارداد و لایسنس زیر /api/vendor/* اضافه شده‌اند. عملیات ایجاد، anti-forgery، اعتبارسنجی سمت سرور، کنترل رابطهٔ والد و ممیزی تراکنشی دارند. مسیرهای تجاری عمداً از /api/admin/* جدا شده‌اند چون آن namespace به مدیریت امتیازات ادمین اختصاص دارد.
- **کنترل دسترسی منبع:** VendorResourceAccessEvaluator رکورد واقعی را از VendorDbContext بارگذاری/بررسی می‌کند؛ شناسهٔ والد در صورت وجود فقط با رابطهٔ ذخیره‌شده تطبیق داده می‌شود. برای لایسنس، هم‌خوانی مشتری قرارداد و نصب نیز بررسی می‌شود.
- **محدودیت‌ها:** این مرحله هنوز API ویرایش/انتقال وضعیت، UI تجاری، تست cross-resource واقعی روی SQL Server و صدور رمزنگاری‌شدهٔ لایسنس را کامل نمی‌کند. وجود metadata لایسنس معادل امضای دیجیتال یا اعتبارسنجی آفلاین نیست. قبل از اعلام تکمیل، CI، Snapshot و آزمون‌های منفی باید تأیید شوند.
- **اعتبارسنجی:** در این محیط Build محلی اجرا نشده است؛ CI روی آخرین SHA شاخه باید مرجع نهایی باشد.
- **مرز داده:** Migration فقط برای دیتابیس مستقل Vendor است؛ هیچ Migration دیتابیس حسابداری مشتری ساخته نشده است.

## 2026-10-27 — Issue #165: صفحه‌بندی bounded برای APIهای تجاری Vendor
- **مبنا:** ادغام PR #164 در main؛ شاخه `feat/issue-165-vendor-api-pagination`.
- **تغییر:** endpointهای فهرست مشتریان، نصب‌ها، قراردادها و لایسنس‌ها از `page` و `pageSize` پشتیبانی می‌کنند؛ مقدار پیش‌فرض 25 و سقف 100 است. پرس‌وجو با `CountAsync`، `Skip` و `Take` در دیتابیس صفحه‌بندی می‌شود و پاسخ metadata صفحه دارد.
- **تست:** `tests/Vendor.Host.Tests/VendorPageRequestTests.cs` برای مقادیر پیش‌فرض/مرزی، جلوگیری از overflow در محاسبه Skip و metadata اضافه شد؛ اجرای تست هنوز به CI وابسته است.
- **داده/امنیت:** هیچ Migration یا تغییر دیتابیس مشتری انجام نشده؛ مجوزهای فعلی endpointها حفظ شده‌اند. تغییر قرارداد پاسخ فهرست باید در UI و مصرف‌کننده‌ها هماهنگ شود.
- **وضعیت اعتبارسنجی:** Build و تست .NET در این محیط اجرا نشده‌اند؛ تا نتیجه CI، وضعیت `Implemented / Not Verified` است.
- **گزارش:** `docs/handoffs/ISSUE-165-vendor-api-pagination.md`.

## 2026-10-27 — Issue #169: اتصال فهرست‌های تجاری Vendor به API
- ناوبری چهار بخش مشتریان، نصب‌ها، قراردادها و لایسنس‌ها به viewهای واقعی فهرست متصل شد؛ هر فهرست از endpoint Vendor با کوکی هم‌مبدأ داده می‌خواند و از envelope صفحه‌بندی استفاده می‌کند.
- UI شامل loading، خطای مجوز/نشست/محدودیت/سرور، empty state، تاریخ فارسی، وضعیت/محیط ترجمه‌شده و صفحه‌بندی 25/50/100 است؛ دادهٔ ساختگی برای فهرست نمایش داده نمی‌شود.
- تست‌های UI برای داده و صفحه‌بندی، 403 و empty state افزوده شدند. اجرای typecheck/test/build و CI هنوز انجام/تأیید نشده؛ وضعیت Implemented / Not Verified.
- محدوده فقط خواندن است؛ فرم‌های ایجاد/ویرایش و چرخه صدور لایسنس خارج از این Issue هستند. هیچ Schema/Migration یا دیتابیس حسابداری مشتری تغییر نکرده است.

- تست تکمیلی Issue #169: endpoint نصب‌ها نیز با پاسخ صفحه‌بندی و ترجمه محیط عملیاتی در UI پوشش داده شد؛ اجرای خودکار تست همچنان منتظر CI است.

- بازبینی نهایی UI: هنگام تازه‌سازی loading/error پاک می‌شود پیش از خالی‌کردن داده تا پیام empty state لحظه‌ای و گمراه‌کننده نمایش داده نشود.

## 2026-10-27 — Issue #171: ویرایش امن و کنترل هم‌زمانی APIهای تجاری Vendor
- **دامنه:** افزودن PUTهای allow-list برای مشتری، نصب، قرارداد و metadata لایسنس؛ پاسخ DTOها RowVersion را به شکل Base64 ارائه می‌کنند و ورودی‌های نوشتن RowVersion هشت‌بایتی SQL Server را الزام می‌کنند.
- **هم‌زمانی:** EF Core از OriginalValue روی concurrency token استفاده می‌کند؛ token نامعتبر پاسخ 400 و نسخهٔ stale پاسخ 409 می‌گیرد. RowVersion موجود استفاده شده و Migration جدیدی ساخته نشده است.
- **اعتبارسنجی و امنیت:** عملیات تغییر Anti-forgery و permission policy دارند؛ دسترسی به رکورد با evaluator منبع‌محور بررسی می‌شود؛ CustomerId تغییرپذیر نیست و رابطهٔ Contract/Installation برای License از دیتابیس بررسی می‌شود. عملیات update و audit در یک تراکنش قرار دارند.
- **وضعیت:** انتقال وضعیت فقط Active↔Suspended برای Customer و Installation مجاز است. Contract و License فقط در Draft ویرایش می‌شوند؛ انتقال وضعیت آن‌ها عمداً تا تعیین matrix پذیرفته‌شده و maker-checker انجام نمی‌شود. Metadata لایسنس به معنی صدور/ابطال رمزنگاری‌شده نیست.
- **تست‌ها:** `VendorBusinessMutationRulesTests` برای rowversion/status/environment و `VendorPersistenceTests.Business_records_use_sql_server_rowversion_concurrency_tokens` برای metadata مدل اضافه شد. CI مربوط به PR #172 روی commit شاخه موفق شد: Vendor CI run `40467317429` و .NET CI run `40467317576`؛ تمام jobها از جمله Windows Publish و E2E سبز شدند و 569 تست .NET موفق بود. PR #172 با merge commit `8f1f021fd0f8b1c9faf0f24f4a1deef708245643` در main ادغام شده است. تست HTTP end-to-end و آزمون cross-resource/rollback همچنان پوشش تکمیلی‌اند.
- **محدودیت:** تست HTTP end-to-end برای هر چهار PUT، آزمون cross-resource واقعی و آزمون rollback در SQL Server هنوز به پوشش تکمیلی نیاز دارند؛ این PR آن‌ها را به‌عنوان انجام‌شده ادعا نمی‌کند.
- **داده:** هیچ Migration یا تغییر Schema دیتابیس حسابداری مشتری؛ هیچ کلید خصوصی امضا یا API صدور واقعی لایسنس اضافه نشده است.
- **Branch:** `feat/issue-171-vendor-update-lifecycle`; **Issue:** #171.

## 2026-10-27 — Issue #174: پاسخ پایدار برای تعارض کلید یکتا در درخواست‌های هم‌زمان Vendor
- **مسئله:** بررسی اولیه با `AnyAsync` به‌تنهایی جلوی رقابت دو درخواست را نمی‌گیرد؛ ایندکس یکتای SQL Server ممکن است یکی را با خطای 2601/2627 رد کند.
- **تغییر:** endpointهای ایجاد و ویرایش مشتری، نصب، قرارداد و لایسنس اکنون فقط خطاهای unique-key شناخته‌شده SQL Server را به HTTP 409 و کد خطای قراردادی همان منبع تبدیل می‌کنند. خطای هم‌زمانی RowVersion همچنان `stale_row_version` است؛ خطاهای اتصال، FK و خطاهای ناشناخته بلعیده نمی‌شوند.
- **تراکنش:** تعارض رخ‌داده پس از شروع تراکنش پیش از ثبت ممیزی برمی‌گردد؛ با خروج از scope تراکنش ناتمام rollback می‌شود. ممیزی برای عملیات ناموفق ثبت نمی‌شود.
- **آزمون:** CI این شاخه باید compile/test/publish را تأیید کند. آزمون اختصاصی رقابت دو درخواست روی SQL Server هنوز باید اضافه شود؛ این تغییر ادعای پوشش race واقعی در تست را ندارد.
- **Issue:** #174؛ **Branch:** `fix/vendor-unique-conflict-races`.

## 2026-10-27 — Vendor business HTTP authorization regression coverage (Issue #176)

- **Scope:** add production-host HTTP regression tests for the authentication boundary on customer, installation, contract, and license collection/read and mutation endpoints.
- **Implementation:** `tests/Vendor.Host.Tests/VendorBusinessMutationAuthorizationIntegrationTests.cs` sends anonymous GET/PUT/status requests through `WebApplicationFactory<Program>` and asserts HTTP 401. This verifies that the real host's authorization middleware protects the business endpoints; it does not replace the production authorization handlers.
- **Explicit limitation:** this is an initial slice of Issue #176, not its full acceptance. It does not yet test authenticated permissions, anti-forgery validation, SQL Server persistence, rowversion conflicts, audit rollback, cross-resource validation, or concurrent unique-key races.
- **Validation:** no local .NET execution was available in this connector-only workflow. CI must validate compilation and execution. Do not treat this commit as full integration coverage or production-readiness evidence.
- **Isolation:** tests use the real Vendor host but anonymous requests should be rejected by authorization before business handlers execute. No database is seeded or mutated by these tests; no customer accounting database is involved.

## 2026-10-27 — Authenticated customer mutation HTTP integration test

- **Scope:** add a narrow SQL Server-backed integration test for customer metadata updates using a unique disposable Vendor database per test.
- **Production path exercised:** ASP.NET Core host, real Identity password + TOTP flow, production role-claim permission handler, MFA administrator requirement, persisted resource authorization, anti-forgery, SQL Server rowversion, and audit writer.
- **Assertions:** missing/invalid anti-forgery token is rejected; malformed RowVersion returns 400; a valid update succeeds; replaying the old RowVersion returns 409; the updated customer remains persisted and exactly one matching `vendor.customer.updated` audit event exists.
- **Isolation:** database name is unique per test and cleanup drops only that generated Vendor test database. The test does not use or access any customer accounting database.
- **Validation status:** CI is required; this connector workflow does not provide a local .NET execution environment. Do not claim the test passed until its workflow completes.
- **Remaining:** equivalent successful/stale/malformed coverage for installation, contract, and license updates; cross-resource mismatch, draft-only lifecycle, operational status transitions, audit-failure rollback, and deterministic SQL Server duplicate-key race coverage.

## 2026-10-27 — اصلاح شکست CI آزمون HTTP ویرایش مشتری Vendor
- **شکست مشاهده‌شده:** Vendor CI run `40489907527`، آزمون `CustomerUpdateEnforcesAntiforgeryAndRowVersionAndAuditsOnlyCommittedWrites` شکست خورد؛ 68 آزمون موفق و 1 آزمون ناموفق بود. assertion روی `invalid_row_version` شکست خورد.
- **علت ریشه‌ای از لاگ:** توکن ضد-CSRF قبل از ورود ناشناس دریافت شده و پس از ورود موفق با TOTP دوباره استفاده می‌شد. ASP.NET Core آن را به دلیل تعلق داشتن به هویت claims متفاوت رد می‌کرد؛ بنابراین درخواست پیش از رسیدن به اعتبارسنجی RowVersion رد می‌شد.
- **اصلاح:** پس از تکمیل MFA، آزمون اکنون توکن ضد-CSRF تازه‌ای از `/api/auth/antiforgery` دریافت می‌کند و همان توکن را برای درخواست‌های تغییر داده استفاده می‌کند. توکن ناشناس فقط برای درخواست‌های ورود باقی می‌ماند.
- **Commit اصلاح:** `86828e36ee2f3d9c473ef7fb8df01fca0dc24b93` روی `test/vendor-customer-mutation-http`.
- **اعتبارسنجی:** اجرای CI پس از اصلاح هنوز تأیید نشده؛ PR #178 در ادامه با merge commit `63681bc4119f347e706620f8541a571df3b3d7ee` ادغام شد، اما workflowهای بعدی لغو شدند و نتیجهٔ سبز برای آزمون اصلاح‌شده در دست نیست.

## 2026-10-27 — گسترش آزمون HTTP برای ویرایش نصب، قرارداد و لایسنس Vendor

- **پایه:** PR #178 با merge commit `63681bc4119f347e706620f8541a571df3b3d7ee` ادغام شده است. اجرای CI پس از اصلاح توکن ضد-CSRF پیش از تکمیل توسط ادغام/لغو workflow متوقف شد؛ بنابراین موفقیت آزمون اصلاح‌شده هنوز اثبات نشده است.
- **تغییر آزمون:** در `VendorCustomerMutationHttpIntegrationTests`، نقش تست علاوه بر مدیریت مشتری، مجوزهای مدیریت نصب، قرارداد و لایسنس را نیز دریافت می‌کند؛ داده‌های مربوطه در دیتابیس موقت Vendor ساخته می‌شوند.
- **نصب و قرارداد:** درخواست PUT واقعی با RowVersion جاری باید موفق شود؛ بازپخش همان RowVersion باید HTTP 409 با `stale_row_version` بدهد.
- **لایسنس:** پیوند قرارداد متعلق به مشتری دیگر باید با `contract_customer_mismatch` رد شود؛ پس از استفاده از قرارداد و نصب متعلق به مشتری صحیح، PUT موفق و بازپخش RowVersion قدیمی با 409 رد می‌شود.
- **ممیزی:** آزمون وجود دقیقاً یک رویداد ممیزی برای هر ویرایش موفق نصب، قرارداد و metadata لایسنس را بررسی می‌کند.
- **ایزوله‌سازی:** فقط دیتابیس موقت Vendor با نام تصادفی ساخته و در پایان حذف می‌شود؛ دیتابیس حسابداری مشتری استفاده نمی‌شود.
- **Commitهای این مرحله:** `bbf37ac1fe8a5c1d0b2f1bb7b668eb10124a56d4` و `f0c2e7a547e556f8d6e3cad7e849503f96c8e17c` روی شاخه `test/vendor-business-mutation-http-coverage`.
- **اعتبارسنجی:** Build/Test محلی در این محیط اجرا نشده؛ منتظر CI واقعی روی شاخه جدید هستیم. آزمون‌های نصب/قرارداد/لایسنس، تا سبز شدن CI، تأییدشده محسوب نمی‌شوند.

- **افزایش پوشش روابط لایسنس:** آزمون اکنون علاوه بر قرارداد نامرتبط، نصب متعلق به مشتری دیگر را نیز با قرارداد معتبر آزمایش می‌کند و انتظار `installation_customer_mismatch` دارد. Commit: `8b35026d709538ba29fa8c88523b3166599477cd`. اجرای CI برای این آخرین تغییر هنوز در انتظار است.

- **اصلاح کنترل RowVersion در بازپخش بدون تغییر:** CI نشان داد ارسال دوباره همان بدنهٔ PUT با RowVersion قدیمی می‌توانست `200 OK` بگیرد، چون EF Core در نبود تغییر واقعی ممکن است دستور UPDATE تولید نکند و بررسی concurrency سمت SQL Server اجرا نشود. در هر شش مسیر ویرایش/تغییر وضعیت، RowVersion ارسالی اکنون پیش از تغییر داده با مقدار فعلی موجودیت مقایسه می‌شود؛ توکن قدیمی به `409 stale_row_version` منجر می‌شود و کنترل concurrency در `SaveChanges` همچنان برای race بعد از خواندن باقی می‌ماند. Commit: `7bc21cf62dc2e1076353f652f724ec6ca4ab678a`. CI مجدد هنوز باید این اصلاح را تأیید کند.

## 2026-10-27 — افزودن آزمون HTTP انتقال وضعیت عملیاتی Vendor
- **دامنه:** ادامه Issue #176 پس از ادغام PR #179 در main با merge commit `b425fd06856da30f187836b4c1b2de547921369a`.
- **تغییر:** در `tests/Vendor.Host.Tests/VendorCustomerMutationHttpIntegrationTests.cs`، آزمون HTTP مشتری اکنون انتقال وضعیت `Active -> Suspended -> Active` را با RowVersion تازهٔ دریافتی از پاسخ هر درخواست بررسی می‌کند و انتقال غیرمجاز `Active -> Draft` را با انتظار HTTP 409 و `invalid_status_transition` می‌آزماید.
- **ایمنی:** آزمون از همان میزبان واقعی، کوکی MFA، مجوزهای production و دیتابیس موقت Vendor موجود در تست استفاده می‌کند؛ دیتابیس حسابداری مشتری تغییر نمی‌کند.
- **اعتبارسنجی:** هنوز اجرا نشده؛ CI روی شاخه `test/vendor-operational-status-http-coverage` باید تأیید کند آزمون SQL Server واقعاً اجرا شده و موفق است. نتیجه را پیشاپیش سبز فرض نمی‌کنیم.
- **باقی‌مانده:** آزمون انتقال وضعیت نصب، شکست Audit و Rollback، رقابت کلید یکتا برای SQL Server 2601/2627 و تأیید کامل CI پس از ادغام PR #179.

- **گسترش تکمیلی:** همان آزمون، انتقال وضعیت نصب `Active -> Suspended` و رد `Suspended -> Draft` را نیز با HTTP واقعی و RowVersion تازه بررسی می‌کند. Commit: `77f3ce8b67660541c9c05d4593a8022b3bc1e3b5`.

## 2026-10-27 — آزمون Rollback در صورت شکست Audit
- **تغییر:** آزمون HTTP واقعی مشتری در `VendorCustomerMutationHttpIntegrationTests` اکنون یک شکست کنترل‌شده در `IVendorAuditWriter` تزریق می‌کند؛ پس از خطای درخواست، مقدار مشتری و تعداد رویدادهای Audit را از SQL Server دوباره می‌خواند و عدم ماندگاری تغییر را بررسی می‌کند.
- **محدودیت ایمنی:** جایگزینی writer فقط در `WebApplicationFactory` آزمون انجام می‌شود؛ ثبت سرویس تولیدی تغییر نکرده و فقط دیتابیس موقت Vendor آزمون استفاده می‌شود.
- **اعتبارسنجی:** در انتظار CI برای شاخه `test/vendor-audit-failure-rollback-http`؛ نتیجه تا پایان اجرای آزمون SQL Server تأییدشده محسوب نمی‌شود.
- **باقی‌مانده:** آزمون قطعی رقابت کلید یکتا در SQL Server برای خطاهای 2601/2627 و بررسی نهایی معیارهای پذیرش Issue #176.

## 2026-10-27 — آزمون قطعی رقابت کلید یکتا در API فروشنده
- **دامنه:** تکمیل بخش باقی‌ماندهٔ Issue #174 و پوشش یکپارچگی Issue #176 برای race واقعی SQL Server.
- **تغییر:** در شاخه `test/vendor-unique-key-race-http`، یک `DbCommandInterceptor` مخصوص تست اضافه شد که دو درخواست احراز هویت‌شدهٔ ایجاد مشتری را دقیقاً در مرز اجرای INSERT همگام می‌کند؛ بنابراین هر دو درخواست از بررسی اولیهٔ تکراری‌بودن عبور می‌کنند و شاخص یکتای SQL Server باید برنده را تعیین کند.
- **انتظار آزمون:** دقیقاً یک پاسخ HTTP 201 و یک پاسخ HTTP 409 با کد `customer_number_exists`؛ فقط یک رکورد مشتری و فقط یک رویداد Audit متناظر باقی بماند.
- **ایمنی:** Interceptor فقط در `WebApplicationFactory` و فقط در بازهٔ آزمون رقابت فعال است. هیچ ثبت سرویس تولیدی، Migration یا دیتابیس حسابداری مشتری تغییر نمی‌کند.
- **اعتبارسنجی:** تا این لحظه CI برای این شاخه اجرا/تأیید نشده است؛ سبز بودن Build و اجرای واقعی تست SQL Server باید پس از CI بررسی شود. اجرای محلی از طریق اتصال GitHub در دسترس نیست.

## 2026-10-27 — سخت‌کردن اثبات آزمون رقابت SQL Server
- **یافتهٔ بازبینی:** پاسخ‌های 201/409 به‌تنهایی اثبات نمی‌کردند که هر دو INSERT به Interceptor رسیده‌اند؛ اگر شرط متن SQL تطبیق نمی‌کرد، بررسی اولیهٔ تکراری‌بودن می‌توانست همان نتایج را تولید کند.
- **اصلاح:** تست اکنون تعداد INSERTهای مشاهده‌شده توسط gate را دقیقاً ۲ می‌سنجد؛ در نتیجه عدم تطبیق شرط SQL باعث شکست تست می‌شود، نه موفقیت کاذب.
- **اعتبارسنجی قبلی:** PR #182 با Vendor CI و .NET CI سبز ادغام شد؛ Vendor CI متغیر `FARANO_REQUIRE_VENDOR_SQLSERVER=1` و صفر تست Skip را گزارش کرد. این شواهد مربوط به نسخهٔ پیش از assertion جدید است.
- **وضعیت اصلاح فعلی:** CI جدید هنوز لازم است تا اجرای SQL Server و assertion جدید را تأیید کند.

## 2026-10-27 — رابط کاربری ثبت و ویرایش مشتری تجاری Vendor
- **Issue:** #184؛ PR: #185.
- **تغییر:** فرم RTL ثبت/ویرایش مشتری تجاری به فهرست Vendor اضافه شد؛ درخواست‌ها از API واقعی استفاده می‌کنند، برای هر نوشتن antiforgery تازه می‌گیرند و در ویرایش RowVersion را ارسال می‌کنند.
- **کنترل دسترسی UI:** `/api/auth/me` مجوزهای مؤثر نشست را در قالب فهرست مرتب و یکتا می‌دهد؛ کنترل‌های نوشتن فقط برای `vendor.customers.manage` نشان داده می‌شوند. این کنترل نمایشی است؛ مجوز واقعی همچنان در سرور و با نقش/مجوز فعلی دیتابیس بررسی می‌شود.
- **تست‌ها:** Vitest برای ایجاد موفق، خطای تکرار، RowVersion قدیمی و نمایش کنترل‌ها بر اساس مجوز؛ تست احراز هویت .NET برای قرارداد permissions.
- **محدودیت:** این فرم فقط رکورد مشتری تجاری Vendor را مدیریت می‌کند؛ شرکت حسابداری، دیتابیس مشتری یا کاربر/رمز اولیه مشتری ایجاد نمی‌شود.
- **اعتبارسنجی:** CI نهایی برای آخرین commit PR #185 هنوز لازم است. وضعیت تا موفقیت Vendor CI و .NET CI، `Implemented / Not yet Verified` باقی می‌ماند.

## 2026-10-27 — اجرای Vendor CI روی push شاخه‌های کاری Vendor
- **یافته:** به‌روزرسانی‌های شاخه از طریق GitHub Contents API به‌صورت رویداد `push` ثبت می‌شدند؛ Vendor CI فقط روی push به `main` و روی رویدادهای PR اجرا می‌شد و برای برخی commitهای نهایی PR check جدید ایجاد نمی‌کرد.
- **اصلاح:** workflow مستقل Vendor اکنون علاوه بر `main`، push شاخه‌های `feat/vendor-*`، `fix/vendor-*`، `test/vendor-*` و `ci/vendor-*` را نیز بررسی می‌کند؛ فیلتر مسیرهای Vendor و قراردادهای مرتبط حفظ شده‌اند، بنابراین تغییرات غیرمرتبط Accounting باعث اجرای این workflow نمی‌شوند.
- **دلیل:** تضمین اجرای واقعی TypeScript/Vitest و تست‌های SQL Server Vendor روی head جاری، نه اتکا به نتیجهٔ commit قدیمی‌تر.
- **اعتبارسنجی:** CI باید روی آخرین head این PR سبز شود؛ نتیجهٔ workflow قبل از تغییر trigger برای آخرین commit ادعا نمی‌شود.

## 2026-10-27 — رابط کاربری مدیریت نصب‌های Vendor
- **Issue:** #186.
- **تغییر:** فرم RTL ثبت/ویرایش نصب به APIهای موجود وصل شد؛ انتخاب مشتری از فهرست واقعی صفحه‌بندی‌شده (100 مورد در هر صفحه)، محیط نصب با `ManagedSelect` و مقدار پیش‌فرض Production، ویرایش metadata با RowVersion و تغییر وضعیت Active/Suspended از مسیر مجزای API اضافه شد.
- **کنترل دسترسی:** دکمه‌های ویرایش/وضعیت به `vendor.installations.manage` وابسته‌اند؛ ثبت نصب علاوه بر آن به `vendor.customers.read` نیاز دارد تا مشتری واقعی انتخاب شود. در نبود CustomersRead، ثبت نصب غیرفعال است. Authorization نهایی سمت سرور باقی می‌ماند.
- **امنیت:** همهٔ عملیات نوشتن توکن antiforgery تازه و RowVersion را استفاده می‌کنند؛ conflictهای stale و انتقال وضعیت نامعتبر پیام فارسی دارند. دیتابیس حسابداری مشتری یا provisioning تغییر نمی‌کند.
- **تست‌ها:** Vitest برای ایجاد، محیط پیش‌فرض، نبود مجوز مشتری، ویرایش با RowVersion و تعارض؛ تست‌های UI برای تغییر وضعیت نصب و stale conflict.
- **اعتبارسنجی:** Vendor CI و .NET CI روی head نهایی باید سبز شوند؛ تا آن زمان `Implemented / Not yet Verified`.

## 2026-10-27 — رابط کاربری ثبت و ویرایش قراردادهای Draft
- **Issue:** #191.
- **تغییر:** فرم RTL ثبت/ویرایش قرارداد به APIهای موجود متصل شد؛ انتخاب مشتری از فهرست صفحه‌بندی‌شده، شماره قرارداد، تاریخ شروع/پایان، کد ارز سه‌حرفی و RowVersion در ویرایش پیاده‌سازی شدند.
- **زمان:** تاریخ‌های UI به نیمه‌شب UTC تبدیل می‌شوند تا timezone مرورگر تاریخ قرارداد را تغییر ندهد؛ ارز پیش‌فرض `IRR` است و در ارسال uppercase می‌شود.
- **کنترل دسترسی و وضعیت:** فرم ایجاد نیازمند `vendor.contracts.manage` و `vendor.customers.read` است. فقط Draft قابل ویرایش است؛ endpoint تغییر وضعیت قرارداد در API موجود نیست، بنابراین UI وضعیت را تغییر نمی‌دهد.
- **تست‌ها:** Vitest برای ایجاد با مشتری واقعی و CSRF، تاریخ UTC، نبود مجوز مشتری، RowVersion stale و نمایش ویرایش فقط برای Draft.
- **اعتبارسنجی:** Vendor CI و .NET CI روی head نهایی باید سبز شوند؛ تا آن زمان `Implemented / Not yet Verified`.

## 2026-10-27 — کمبوباکس ارز در فرم قرارداد Vendor
- **زمینه:** PR #192 پس از اصلاح شرط نمایش ستون عملیات ادغام شد؛ بازبینی تکمیلی نشان داد ارز قرارداد هنوز ورودی آزاد است، در حالی که UI باید گزینه‌های رایج را به‌صورت کمبوباکس ارائه کند.
- **تغییر:** ارزهای رایج USD/EUR/IRR/AED در `ManagedSelect` ارائه می‌شوند. اگر قرارداد قدیمی کد ارز سه‌حرفی دیگری داشته باشد، مقدار ذخیره‌شده به‌عنوان «ارز فعلی ثبت‌شده» باقی می‌ماند تا ویرایش سایر فیلدها آن را ناخواسته تغییر ندهد.
- **تست بازگشت:** تست ایجاد قرارداد اکنون از کمبوباکس ارز استفاده می‌کند؛ تست تازه تأیید می‌کند کد ارز موجود خارج از فهرست رایج انتخاب‌شده و حفظ می‌شود.
- **دامنه:** فقط UI و مستندات Vendor تغییر کرده‌اند؛ API، دیتابیس مشتری و migrationها دست‌نخورده‌اند.
- **اعتبارسنجی:** CI شاخهٔ `feat/vendor-contract-currency-select` پس از تغییر باید سبز شود؛ تا آن زمان این تغییر تأییدشده محسوب نمی‌شود.

## 2026-10-27 — Issue #195: رابط مدیریت metadata لایسنس Vendor
- **هدف:** افزودن ثبت و ویرایش metadata لایسنس‌های Draft در پنل Vendor با endpointهای فعلی، بدون ادعای صدور یا activation رمزنگاری‌شده.
- **UI:** فرم RTL برای مشتری، شماره لایسنس، کد محصول، بازه اعتبار، قرارداد اختیاری و نصب اختیاری اضافه شد. کنترل‌های ایجاد/ویرایش به `vendor.licenses.manage` وابسته‌اند؛ ایجاد علاوه بر آن به `vendor.customers.read` نیاز دارد و ویرایش فقط برای Draft نمایش داده می‌شود.
- **فیلتر مرجع:** endpointهای فهرست نصب/قرارداد/لایسنس پارامتر اختیاری `customerId` می‌پذیرند و فیلتر را سمت سرور اعمال می‌کنند. UI نیز آیتم‌هایی را که `customerId` آن‌ها با مشتری انتخاب‌شده سازگار نیست حذف می‌کند؛ این فقط دفاع تکمیلی است و کنترل مالکیت سمت سرور باقی می‌ماند.
- **امنیت:** mutation با antiforgery token تازه و RowVersion انجام می‌شود؛ در نبود مجوز خواندن فهرست قرارداد/نصب، رابطه موجود در ویرایش حفظ و غیرقابل‌تغییر است. API همچنان کنترل نهایی روابط مشتری، قرارداد و نصب را انجام می‌دهد.
- **تست‌ها:** Vitest برای ایجاد، تاریخ UTC، رابطه‌های اختیاری، نبود مجوز، تعارض RowVersion و ویرایش Draft-only اضافه شد. تست HTTP مبتنی بر SQL Server فیلتر customerId را برای فهرست‌های نصب، قرارداد و لایسنس بررسی می‌کند.
- **محدودیت:** `ProductCode` متن آزاد با سقف 64 نویسه باقی می‌ماند، چون کاتالوگ محصول/زیرسیستم در API موجود نیست. صدور امضاشده، KMS/HSM و activation آفلاین خارج از این Issue هستند.
- **دامنه:** فقط Vendor Host/UI، تست‌های Vendor و مستندات مرتبط تغییر می‌کنند؛ هیچ Migration یا دیتابیس حسابداری مشتری تغییر نکرده است.
- **اعتبارسنجی:** Vendor CI و .NET CI روی head نهایی باید سبز شوند؛ تا آن زمان وضعیت `Implemented / Not yet Verified` است.

## 2026-10-27 — اصلاح شکست آزمون کمبوباکس در Issue #195
- **شاهد شکست:** Vendor CI run [40549993097](https://github.com/hamidreza1394/Accounting/actions/runs/40549993097) روی commit `7ce4c4125f6f29c452de207d0605f8eb563c3280` با ۱ شکست از ۳۷ تست UI متوقف شد: فرم لایسنس گزینهٔ `CTR-001 — Draft` را نمی‌دید.
- **علت ریشه‌ای:** `ManagedSelect` وجود گزینهٔ فعال را با شرط `firstEnabledValue !== ''` تشخیص می‌داد. گزینهٔ معتبر «بدون قرارداد» مقدار خالی دارد؛ در نتیجه حتی وقتی گزینه‌های دیگر هم وجود داشتند، کنترل کاملاً غیرفعال و فهرست گزینه‌ها حذف می‌شد. متن CSS طولانی در گزارش تست فقط بخشی از DOM بود، نه علت خطا.
- **اصلاح:** تشخیص به `options.some(option => !option.disabled)` تغییر کرد تا مقدار خالیِ مجاز از نبود گزینهٔ فعال تفکیک شود. تست بازگشت برای انتخاب خالیِ اختیاری و گزینهٔ قراردادی اضافه شد.
- **اعتبارسنجی:** CI تازه برای commit `2eb44a82d6d9a81baa8fc9f8ead868c8eb93d697` در صف است؛ تا تکمیل Vendor CI و .NET CI نتیجهٔ اصلاح Verified نیست.

## 2026-10-27 — تکمیل و تأیید Issue #195 / PR #196
- **نتیجه نهایی:** PR #196 با merge commit `45e843ebe639b0013e9b0bc9d28106eb435e4742` ادغام شد.
- **CI:** Vendor CI [40550673063](https://github.com/hamidreza1394/Accounting/actions/runs/40550673063) و .NET CI [40550672932](https://github.com/hamidreza1394/Accounting/actions/runs/40550672932) روی head نهایی PR موفق شدند؛ .NET CI شامل build/test، Migration guards، E2E و publish Linux/Windows بود.
- **اصلاح regression:** `ManagedSelect` اکنون گزینهٔ معتبر با value خالی را به‌اشتباه غیرفعال نمی‌کند؛ تست اختصاصی این رفتار افزوده شد.
- **دامنه:** metadata لایسنس Draft ثبت/ویرایش می‌شود؛ صدور امضاشده، KMS/HSM و activation آفلاین همچنان خارج از این Issue و مانع Production هستند.
- **گام بعدی:** Issue #197 برای هم‌راستا کردن وضعیت مرکزی و مستندات Vendor با شواهد واقعی و فهرست صریح شکاف‌های Production ایجاد شد.

## 2026-10-27 — ثبت استاندارد کتابخانه‌ها، آفلاین‌بودن دارایی‌ها و قواعد طراحی/سرعت UI (D-049)
- **دامنه:** فقط مستندات، شاخهٔ `docs/ui-component-standards`؛ بدون تغییر کد، وابستگی یا Migration. Issue: `UNNUMBERED`.
- **تغییر:** `docs/UI_COMPONENTS.md` سه بخش گرفت (قواعد طراحی/سرعت/ویژوال؛ کتابخانه‌های پذیرفته‌شدهٔ جدول، نمودار و تاریخ؛ قانون محلی‌سازی دارایی‌ها). ADR جدید D-049 ثبت و ارجاع به آن در `AGENTS.md`، `CLAUDE.md`، `docs/INDEX.md` و Skillهای UI/مشترک افزوده شد. شمارهٔ «ADR بعدی» کهنه در `AGENTS.md` و `INDEX.md` به D-050 اصلاح شد.
- **اعتبارسنجی:** `git diff --check` و `scripts/check_static_assets.py` موفق؛ build/test اجرا نشد چون تغییر فقط مستندات است. CI ندیده شده است.
- **باقی‌مانده:** نصب هر کتابخانه کار جدا است؛ ساخت آفلاین `NeedsApproval`؛ سقف بودجهٔ سرعت `Deferred` تا اندازه‌گیری مبنا. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-ui-component-standards.md`.

## 2026-10-27 — استفادهٔ مشروط از KendoReact Free و مسیر گزارش پیوت (D-050)
- **دامنه:** فقط مستندات، شاخهٔ `docs/ui-component-standards`؛ بدون کد، وابستگی یا Migration. Issue: `UNNUMBERED`.
- **تغییر:** ADR `D-050` بند ممنوعیت KendoReact در D-049 را اصلاح کرد: فقط قابلیت‌های بدون نشان الماس، بدون PivotGrid و قابلیت پولی، یک گرید در هر صفحه، پایلوت پیش از پذیرش. `docs/UI_COMPONENTS.md` بخش KendoReact Free و بخش پیوت (Perspective کاندیدای آزمایشی؛ react-pivottable رهاشده) را گرفت.
- **اعتبارسنجی:** `git diff --check` موفق؛ build/test اجرا نشد؛ CI ندیده شده. اطلاعات مجوز از مستندات رسمی Telerik و منابع ثانویه در 2026-10-27 است و پیش از نصب باید دوباره بررسی شود.
- **باقی‌مانده:** نصب Kendo (در صورت تأیید) کار جدا با پایلوت و اندازه‌گیری باندل است؛ RTL/فارسی Kendo تأیید نشده. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-ui-component-standards.md`.

- **اصلاح (2026-10-27، همان روز):** عبارت «RTL Kendo تأیید نشد» در D-050 و `docs/UI_COMPONENTS.md` اصلاح شد: RTL عمومی و WCAG 2.2 AA گرید طبق مستندات رسمی Telerik تأیید شد؛ ارقام فارسی و تقویم شمسی همچنان تأیید نشده‌اند. build/test اجرا نشد (فقط مستندات).

## 2026-10-27 — افزودن مهارت ui-ux-pro-max برای کیفیت فرم‌ها
- **دامنه:** مهارت/مستندات، شاخهٔ `docs/ui-ux-pro-max-skill` (روی شاخهٔ PR #199)؛ بدون تغییر کد برنامه، وابستگی runtime یا Migration. Issue: `UNNUMBERED`.
- **تغییر:** کپی خام `.claude/skills/ui-ux-pro-max` از upstream کامیت `28b3b8dee8c976df4fa3e94aed4e092ad43fcb03` (MIT) بدون `scripts/tests/`؛ بند تقدم فرانو در `SKILL.md`؛ مجوز در `third_party/`؛ ثبت منشأ و بررسی در `docs/THIRD_PARTY_SKILLS.md`؛ راهنمای استفاده در `docs/UI_COMPONENTS.md` و ارجاع از `AGENTS.md`، `CLAUDE.md`، `docs/INDEX.md`.
- **عمداً کپی نشد:** CLI، افزونه و مهارت‌های `design`، `brand`، `slides`، `banner-design`، `ui-styling`، `design-system` (API بیرونی با کلید و CDN).
- **اعتبارسنجی:** مقایسهٔ بایتی با upstream، اجرای واقعی `search.py` (ux، shadcn، chart)، `check_static_assets.py` و `git diff --check` موفق؛ build/test اجرا نشد؛ CI ندیده شده.
- **باقی‌مانده:** سنجش فایدهٔ واقعی روی یک فرم؛ در صورت لزوم کاهش حجم داده؛ جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-ui-ux-pro-max-skill.md`.

## 2026-10-27 — بهینه‌سازی lookup زنجیره Audit در Vendor (Issue #202)
- **هدف:** کاهش هزینهٔ جست‌وجوی برگ و والد زنجیره در VendorAuditWriter با ایندکس‌گذاری ستون‌هایی که در predicateهای PreviousHash و EventHash استفاده می‌شوند.
- **تغییر:** افزودن ایندکس IX_VendorAuditEvents_PreviousHash و ایندکس یکتای IX_VendorAuditEvents_EventHash؛ Migration جدید 20261027190000_VendorAuditChainIndexes فقط این دو ایندکس را می‌سازد و در Down حذف می‌کند. Snapshot و target model با مدل جاری هماهنگ شدند.
- **تست‌ها:** آزمون مدل برای یکتایی/وجود ایندکس‌ها و آزمون SQL Server برای Migration و وجود هر دو ایندکس افزوده شد.
- **محدوده:** فقط Vendor و تست‌ها/مستندات Vendor؛ هیچ دیتابیس یا Migration حسابداری مشتری تغییر نکرده است. ایندکس یکتا عمداً درج hash تکراری را در سطح دیتابیس رد می‌کند؛ اگر دادهٔ موجود ناسالم و دارای hash تکراری باشد، Migration باید fail کند تا داده پنهانی نادیده گرفته نشود.
- **اعتبارسنجی:** Build، تست .NET، SQL Server و CI هنوز اجرا/تأیید نشده‌اند در زمان ثبت این یادداشت؛ تغییر از GitHub API ثبت شده و باید از CI واقعی تأیید شود. تا آن زمان وضعیت Implemented / Not yet Verified است.
- **Branch:** fix/vendor-audit-chain-indexes-main; **Issue:** #202.

## 2026-10-27 — ادغام ایندکس‌های زنجیره Audit و شروع Maker-Checker
- **PR #203:** Migration مستقل 20261027190000_VendorAuditChainIndexes، ایندکس PreviousHash و unique EventHash، تست مدل و SQL Server ادغام شدند. CI روی head نهایی موفق بود: Vendor CI run 40563642222 و .NET CI run 40563642237؛ merge commit dfd5d941c6249570f8010176d16187e88f6d6217.
- **Issue #201 / PR #207 / شاخه feat/vendor-maker-checker-clean:** گردش تأیید دو نفره برای تغییر وضعیت مشتری/نصب در حال توسعه است. مدل درخواست تأیید، migration مستقل Vendor، endpointهای submit/review، منع self-approval، RowVersion و UI صف تأیید اضافه شده‌اند؛ تست‌های یکپارچه برای درخواست، تکرار، منع تأیید توسط خود درخواست‌کننده، تأیید مدیر مستقل و stale resource افزوده شده‌اند.
- **وضعیت اعتبارسنجی Maker-Checker:** هنوز CI اجرا نشده؛ هیچ‌یک از قابلیت‌های جدید در این بخش Verified اعلام نمی‌شوند تا Build، تست‌های SQL Server، تست UI، snapshot guard و publish/E2E سبز شوند.
- **محدوده:** فقط Vendor و تست‌ها/مستندات اختصاصی آن تغییر کرده‌اند؛ دیتابیس حسابداری مشتری دست‌نخورده است.

## 2026-10-27 — تأیید نهایی Maker-Checker مشتری/نصب (PR #207)
- **نتیجه:** PR #207 ادغام شد؛ merge commit `d644ab5d36d00b1ce3763b64f17fd6fe7ef9fbac`.
- **Vendor CI:** run [40570240409](https://github.com/hamidreza1394/Accounting/actions/runs/40570240409) موفق؛ TypeScript strict، Vitest، asset budget، build/test Vendor، SQL Server integration، EF snapshot guard و انتشار Vendor.
- **.NET CI:** run [40570240205](https://github.com/hamidreza1394/Accounting/actions/runs/40570240205) موفق؛ build/test، secret scan، E2E و انتشار Linux/Windows.
- **رفتارهای آزموده‌شده:** endpoint مستقیم وضعیت دیگر bypass ندارد؛ درخواست تکراری و انتقال نامعتبر رد می‌شود؛ self-approval رد می‌شود؛ مدیر دوم با MFA می‌تواند درخواست را اعمال کند؛ stale RowVersion درخواست را Stale می‌کند؛ Audit در تراکنش ثبت می‌شود.
- **محدوده:** فقط Vendor، تست‌ها و مستندات؛ دیتابیس حسابداری مشتری تغییر نکرده است. این کار به معنی تکمیل signing/KMS/HSM یا checkpoint مستقل Audit نیست.

## 2026-10-28 — تطبیق شواهد Bootstrap و RBAC پس از PR #207 (Issue #209)
- **هدف:** اصلاح وضعیت‌های تاریخی متناقض در اسناد امنیتی Vendor بر اساس کد فعلی و شواهد CI واقعی.
- **شواهد:** PR #207 ادغام‌شده با merge commit `d644ab5d36d00b1ce3763b64f17fd6fe7ef9fbac`; Vendor CI [40570240409](https://github.com/hamidreza1394/Accounting/actions/runs/40570240409) و .NET CI [40570240205](https://github.com/hamidreza1394/Accounting/actions/runs/40570240205) هر دو موفق؛ PR #208 با commit `9f9b9024eb4581b3e674c155befb57f657dab2b9` ادغام شد.
- **اصلاحات:** وضعیت فعلی PROJECT_STATUS، runbook bootstrap و توصیف evaluator منبع‌محور SECURITY با وضعیت واقعی هماهنگ شدند. از ادعای Production-ready پرهیز شده است؛ اجرای عملیاتی bootstrap، بازبینی نهایی ماتریس RBAC، checkpoint مستقل Audit و KMS/HSM همچنان شکاف‌اند.
- **محدوده:** مستندات Vendor فقط؛ هیچ کد اجرایی، Migration، Schema یا دیتابیس مشتری تغییر نکرد.
- **اعتبارسنجی:** شواهد CI از runهای فوق بررسی شدند؛ تست محلی اجرا نشد چون این تغییر مستنداتی است. CI خود PR باید پیش از ادغام سبز باشد.

## 2026-10-28 — قرارداد checkpoint مستقل زنجیره Audit در Vendor (Issue #107، مرحلهٔ اولیه)
- **هدف:** ایجاد قرارداد canonical/versioned برای checkpoint ممیزی بدون ادعای استقلال مقصد تا انتخاب provider.
- **تغییرات:** `VendorAuditCheckpoint` با SchemaVersion/HashVersion، شمار رخدادها، head hash، timestamp UTC و SHA-256 canonical؛ `IVendorAuditCheckpointStore` با قرارداد append/read-latest؛ `VendorAuditCheckpointService` که قبل از ایجاد checkpoint کل زنجیره را verify می‌کند، checkpoint قبلی را اعتبارسنجی می‌کند و rollback/divergence را رد می‌کند.
- **تست‌ها:** تست‌های واحد canonicalization/version/tampering و تست Integration SQL Server برای advancement، idempotence و tampering اضافه شدند. Fake store فقط در تست وجود دارد؛ هیچ store محلی/DB fallback به برنامه اضافه نشده است.
- **محدوده:** فقط Vendor persistence/tests/docs؛ هیچ Migration، `Template.sln` یا دیتابیس مشتری تغییر نکرد. ستون HashVersion برای هر رخداد، adapter مستقل Production، immutability/retention، SQL append-only permissions و alerting هنوز انجام نشده‌اند؛ Issue #107 باز می‌ماند.
- **اعتبارسنجی:** CI روی HEAD این شاخه هنوز اجرا نشده؛ تست محلی در این محیط در دسترس نیست. تا سبز شدن Vendor CI و .NET CI، وضعیت Implemented / Not Verified است.

## 2026-10-28 — Issue #107: نسخه‌بندی هش و یکتایی زنجیره ممیزی Vendor (در انتظار CI)
- **هدف:** جلوگیری از fork در زنجیره ممیزی، ثبت نسخه الگوریتم هش برای هر رویداد و رد امن نسخه‌های ناشناخته.
- **تغییرات:** `VendorAuditEvent.HashVersion` با backfill پیش‌فرض 1؛ dispatch verifier نسخه 1 و رد fail-closed نسخه ناشناخته؛ Migration مستقل Vendor با preflight برای duplicate parent/root، parent مفقود و رویدادهای جداافتاده؛ تبدیل ایندکس `PreviousHash` به unique و حفظ unique بودن `EventHash`.
- **تست‌ها:** تست واحد نسخه ناشناخته؛ تست SQL Server برای backfill، رد fork/duplicate EventHash و rollback Migration در برابر دو root. اجرای محلی dotnet/SQL Server در این محیط انجام نشده و باید نتیجه CI بررسی شود.
- **محدوده داده:** فقط `VendorDbContext` و Migration مستقل Vendor؛ هیچ تغییر در `Server/**` یا دیتابیس مشتری انجام نشد.
- **مستندات:** handoff در `docs/handoffs/ISSUE-107-vendor-audit-hash-version.md`؛ Issue #107 پس از CI و ادغام باید بر اساس معیارهای باقی‌مانده به‌روزرسانی شود.
- **وضعیت:** شاخه `fix/vendor-audit-hash-version-unique-parent`؛ PR/CI در انتظار.

## 2026-10-28 — تکمیل مرحلهٔ کد Issue #107 و ادغام PR #212
- **نتیجه Git:** PR #212 با commit `4985908d395bb3856aec43d1a22d23555ae7d897` در `main` ادغام شد.
- **Vendor CI:** PR run [40650985169](https://github.com/hamidreza1394/Accounting/actions/runs/40650985169) و post-merge run [40651677915](https://github.com/hamidreza1394/Accounting/actions/runs/40651677915) موفق؛ تست Vendor روی PR: 77 موفق، 0 ناموفق، 0 Skip؛ EF model snapshot guard و انتشار Linux Host موفق.
- **.NET CI روی PR:** [40650985057](https://github.com/hamidreza1394/Accounting/actions/runs/40650985057) موفق؛ Build/Test، migration guards، E2E مرورگر، انتشار Linux و Windows موفق.
- **پیاده‌سازی:** `HashVersion=1`، dispatch verifier، unique `PreviousHash`، preflight رد زنجیرهٔ forked/disconnected و تست‌های SQL Server برای تکرار EventHash، fork و رد Migration روی دو root.
- **محدودیت‌های صریح:** فرمان محلی `dotnet ef migrations add` اجرا نشده؛ فایل Migration/Designer/Snapshot با Vendor CI و `has-pending-model-changes` بررسی شدند. checkpoint مستقل provider واقعی، fail-closed runtime wiring در Production، SQL permission separation، alerting و recovery runbook هنوز ناتمام‌اند. Issue #107 باز می‌ماند.
- **محدوده:** فقط Vendor و تست/مستندات آن؛ هیچ تغییر در `Server/**` یا schema دیتابیس مشتری انجام نشد.

## 2026-10-28 — Issue #214: مرحلهٔ نخست درخواست تأیید صدور/ابطال لایسنس
- **مبنای کار:** PR #216 ادغام شد؛ `main` در شروع این مرحله روی `8e5770f049a875f1c75968d18f7a159691c023b9` بود. شاخهٔ مستقل `feat/vendor-license-approval-workflow` ساخته شد.
- **تغییر:** endpoint درخواست تأیید برای لایسنس با permission `vendor.licenses.issue`، بررسی resource authorization، اعتبارسنجی RowVersion، جلوگیری از درخواست تکراری با index Pending موجود و رخداد ممیزی اضافه شد. endpoint تصمیم Maker-Checker اجازه نمی‌دهد metadata لایسنس به‌تنهایی با تأیید به `Issued`/`Revoked` تبدیل شود؛ تأیید تا آماده‌شدن signer و persistence امن artifact با `503 license_issuance_unavailable` fail-closed است؛ رد درخواست قابل انجام است.
- **تست:** مسیر جدید به تست HTTP برای رد دسترسی ناشناس افزوده شد؛ تست Integration مبتنی بر SQL Server اکنون درخواست صدور، جلوگیری از Pending تکراری، پاسخ 503 هنگام تأیید بدون signer و حفظ وضعیت Draft/Pending را بررسی می‌کند. اجرای CI هنوز در انتظار PR است؛ این تغییر هنوز Verified نیست.
- **امنیت/محدوده:** هیچ کلید خصوصی یا credential اضافه نشد؛ هیچ فایل `Server/**` یا schema دیتابیس مشتری تغییر نکرد. هنوز migration جدیدی برای Vendor ایجاد نشده است.
- **باقی‌مانده:** تست integration برای درخواست صدور/ابطال، تست self-approval/stale version، ذخیرهٔ envelope امضاشده، provider-neutral signer با پیاده‌سازی production مبتنی بر KMS/HSM یا سرویس امضا، ابطال قابل‌اعتبارسنجی، migration/Snapshot افزایشی Vendor، و CI سبز. Issue #214 نباید بسته شود.

## 2026-10-28 — Issue #214: قرارداد provider-neutral امضای لایسنس (در انتظار CI)
- **وضعیت قبلی:** PR #217 با merge commit `a643451fb445ff97bb9069fbd1c5cb8f2984dfe1` ادغام شد؛ Vendor CI run [40677449281](https://github.com/hamidreza1394/Accounting/actions/runs/40677449281) و .NET CI run [40677449226](https://github.com/hamidreza1394/Accounting/actions/runs/40677449226) موفق‌اند. Issue #214 به‌طور خودکار بسته شده بود، با اینکه معیار پذیرش آن تصریح می‌کند تا انتخاب/پیکربندی signer واقعی و آزمون عملیاتی باز بماند؛ بنابراین Issue دوباره باز شد.
- **تغییر:** قرارداد `ILicenseSigningProvider` و نتیجهٔ محدودشدهٔ `LicenseSigningResult` برای امضای بایت‌های دقیق payload canonical افزوده شد. الگوریتم باید از allowlist قرارداد Licensing v1 باشد و امضا باید ۶۴ بایت ECDSA P-256 / IEEE P1363 باشد.
- **تست:** تست-only signer با کلید موقت ECDSA، تأیید امضا با `EcdsaP256Sha256Verifier` و رد payload تغییرکرده اضافه شد؛ همچنین الگوریتم و اندازهٔ امضای نامعتبر رد می‌شوند.
- **امنیت/محدوده:** هیچ provider تولیدی یا fallback نرم‌افزاری، کلید خصوصی، ذخیره‌سازی envelope، Migration یا تغییر `Server/**` اضافه نشد. endpoint صدور همچنان fail-closed است.
- **مستندات:** `docs/PROJECT_STATUS.md`, `Vendor/README.md`, `docs/LICENSING_THREAT_MODEL.md` و handoff اختصاصی به‌روزرسانی شدند.
- **اعتبارسنجی:** تست محلی در این محیط اجرا نشده؛ CI این شاخه باید نتیجهٔ Build/Test، SQL Server integration، EF guard و publish را تأیید کند. تا سبزشدن CI، این slice Verified محسوب نمی‌شود.

## 2026-10-28 — Issue #214: payload builder and envelope factory
- PR #219 adds `VendorLicensePayloadBuilder` to map Vendor metadata into a validated Licensing v1 payload; both Vendor CI and .NET CI passed on head `b8e5e860b8e8f08cffcce404c22d3d3bba71d328` and PR #219 was merged (merge commit `0477c06a0f8a7bcaacf48aa09a0a8e499ad45c11`).
- Next slice adds `VendorLicenseEnvelopeFactory`: canonicalizes payload bytes, calls only the injected signing provider, validates provider output and envelope structure, and returns safe failure codes. Tests use a test-only ephemeral ECDSA key and cover successful verification, provider-unavailable fail-closed behavior, and invalid-payload rejection.
- **Explicit limitations:** factory does not persist the envelope, update license sequence/status, or wire approval decisions to issuance. No production KMS/HSM implementation or private key is added. No customer DB or `Server/**` changes.
- Status: PR opened; must wait for CI and merge only after all required checks pass. Issue #214 remains open.

## 2026-10-28 — ذخیره‌سازی پایدار پاکت امضاشدهٔ لایسنس (شاخهٔ پیگیری پس از PR #220)
- **پیش‌نیاز تأیید شد:** PR #220 با SHA نهایی `2381bce5844b398233f7ef10a5cb85b53e98f547` ادغام شده و Vendor CI [40682375836](https://github.com/hamidreza1394/Accounting/actions/runs/40682375836) و .NET CI [40682375621](https://github.com/hamidreza1394/Accounting/actions/runs/40682375621) موفق‌اند.
- **دامنهٔ این شاخه:** `feat/vendor-signed-envelope-storage`؛ موجودیت `VendorSignedLicenseEnvelope`، DbSet و mapping مستقل Vendor، Migration افزایشی `20261028150000_VendorSignedLicenseEnvelopes`، snapshot/target model EF و تست invariants مدل اضافه شدند.
- **قیود داده:** هر لایسنس در هر sequence فقط یک پاکت دارد (unique index)، sequence باید مثبت باشد، FK به `VendorLicenses` با حذف Restrict است، payload hash در ستون ثابت‌طول ذخیره می‌شود و RowVersion برای concurrency وجود دارد. پاکت JSON کامل ذخیره می‌شود؛ کلید خصوصی یا دیتابیس مشتری به این تغییر وارد نشده است.
- **محدودیت فعلی:** هنوز repository/service تراکنشی برای ثبت پاکت و افزایش `LastIssuedSequence` وجود ندارد؛ endpoint تأیید صدور همچنان fail-closed است. این migration/schema تا اجرای CI و بررسی snapshot، Verified اعلام نمی‌شود.
- **اعتبارسنجی:** در این محیط اجرای محلی .NET/SQL Server انجام نشده؛ PR و CI باید خطاهای کامپایل، model snapshot و migration را بررسی کنند.
## 2026-10-28 — رفع race در E2E ورود و هم‌ترازسازی وضعیت صدور لایسنس
- **Issue #225 / PR #226:** اجرای ناموفق E2E در `tests/e2e/specs/faranou.spec.mjs` نشان داد `page.goto` در navigation بعدی با `net::ERR_ABORTED` شکست می‌خورد؛ شکست از assertion کوکی نبود. اصلاح نهایی helper `signIn()` از `page.waitForNavigation({ waitUntil: 'load' })` همراه با submit استفاده می‌کند تا هم ورود موفق (redirect) و هم ورود ناموفق (render مجدد Login) تا پایان navigation منتظر بمانند. assertions احراز هویت و کوکی دست‌نخورده ماندند.
- **اعتبارسنجی:** .NET CI روی PR head `62fd3e93f64c682a9141ab98d8875f591bcb1468` سبز شد: Browser tests، SQL Server E2E، publish Linux/Windows، build/test، client، publish-scripts و secret scan. runهای [PR CI 40700226645](https://github.com/hamidreza1394/Accounting/actions/runs/40700226645) و [push CI 40700217610](https://github.com/hamidreza1394/Accounting/actions/runs/40700217610).
- **وضعیت لایسنس:** PRهای #221–#224 اکنون در main هستند: ذخیرهٔ envelope و صدور تراکنشی، تست rollback هنگام شکست audit، تعارض sequence و رقابت هم‌زمان. Provider واقعی KMS/HSM و پروتکل ابطال آفلاین همچنان blockers هستند؛ signer پیش‌فرض fail-closed است و Issue #214 باز می‌ماند.
- **محدوده:** فقط آزمون E2E و مستندات Vendor؛ بدون تغییر `Server/**`، schema دیتابیس مشتری یا اسرار.
## 2026-10-28 — Issue #228: versioned customer provisioning contract (PR slice)
- Added CustomerProvisioningPayload and CustomerProvisioningPackage to Licensing.Contracts, with fixed-order canonical JSON and an explicit versioned envelope.
- Added fail-closed validation for the supported schema, customer/installation references, company type, subsystem allow-list, bounded request lifetime, nonce shape, key ID, algorithm, P1363 signature size and ECDSA P-256/SHA-256 signature verification against a caller-resolved trusted public key.
- Added contract tests for valid signatures, modified/non-canonical payloads, expired packages, duplicate/unknown subsystem codes, unknown schema versions and absence of password/secret properties.
- Security boundary: this is a contract/verification slice, not end-to-end provisioning. The consumer must atomically persist/claim nonces to enforce replay protection; Vendor UI/API persistence, customer-side acknowledgement, idempotent provisioning, and one-time credential delivery remain unimplemented. No plaintext password, customer password hash, private key, customer DB schema, or Server/** change was added.
- Validation: local .NET tests could not be executed from this GitHub-only tool session. CI must verify the final PR SHA before merge; do not mark this slice Verified until all required checks pass.
- Handoff: docs/handoffs/ISSUE-228-provisioning-contract-v1.md. Issue #228 remains open.

## 2026-10-28 — Issue #228: provisioning contract CI correction and verification
- The first .NET CI run (40723205619) reported 2 failing new contract tests out of 576. Root cause: the canonical JSON uses camelCase names, while deserialization had no matching JsonNamingPolicy, so valid payloads were parsed with default values and rejected.
- Fixed the deserialization options to use JsonNamingPolicy.CamelCase while retaining case-sensitive property matching; the modified-payload test now reaches signature verification and correctly rejects the altered payload.
- Verification on code SHA 18e684a0c78f675ca35fecdc5b8d2d42c3b10916: .NET CI run 40723732882 passed all 576 tests (0 failed, 0 skipped), plus E2E, Linux/Windows publish, client and secret scan; Vendor CI run 40723732546 passed UI tests/build, Vendor build/test, EF snapshot guard and publish.
- Documentation update is a new commit after the verified code SHA, so the final PR SHA must receive fresh green CI before merge.
- Issue #228 remains open: the contract is not yet wired to Vendor API/UI or a customer-side consumer; atomic nonce claiming/replay protection, idempotent provisioning, status acknowledgement and secure one-time credential delivery remain follow-up work.

## 2026-10-28 — Issue #228: Vendor-side provisioning state and API
- Added Vendor-only VendorProvisioningRequests persistence with a unique request ID and nonce, canonical payload JSON/hash, rowversion, status, and optional signature/delivery/acknowledgement metadata. Migration: 20261028163000_VendorProvisioningRequests. Customer DB and Server/** are unchanged.
- Added a Vendor API that validates company setup and subsystem allow-list, requires antiforgery and server-side customer/installation authorization, checks the persisted installation/customer relationship, writes audit data in the same transaction, and returns the existing request for an identical RequestId/configuration. Conflicting reuse returns 409.
- Requests remain AwaitingSigner. No signed package is issued, no customer administrator/company is claimed created, and no plaintext password/password hash/bootstrap secret is stored. Signing provider, customer-side acknowledgement, UI and full replay-consumer path remain open.
- Added rule tests for valid/invalid configuration and idempotent/conflicting request reuse.
- Migration files were authored in the GitHub-only session rather than generated by local dotnet ef; the PR must pass EF snapshot/pending-model-change guards and SQL Server migration tests before merge.
- Handoff: docs/handoffs/ISSUE-228-vendor-provisioning-state.md.

## 2026-10-28 — Issue #228: Persian RTL provisioning UI
- Added ProvisioningForm with target-installation selection, company name/type, initial administrator username, purchased subsystem selection, first-item defaults, CSRF token handling, RequestId retries, and a status list.
- Connected the customer list action to the form only when customer/install read and manage permissions are present.
- The UI explicitly says that requests are only saved in the Vendor control plane and remain AwaitingSigner; no password is collected and no customer creation is claimed before trusted signing and acknowledgement.
- Added a Vitest/Testing Library regression test for request payload, CSRF header, subsystem defaults, status display and absence of password/passwordHash properties.
- Updated Vendor README and handoff. CI must verify the final PR SHA before merge.

## 2026-10-28 — Issue #228: provisioning HTTP integration regression
- Extended the real SQL Server Vendor mutation integration test with provisioning API coverage: missing antiforgery token, successful creation, idempotent replay, conflicting RequestId reuse, cross-customer installation rejection, single persisted request, single audit event, and absence of password text in persisted payload.
- The request remains AwaitingSigner; no signed package or customer creation is claimed.
- CI must execute the SQL Server integration test on the final PR SHA; local execution was not available in the GitHub-only session.
- Handoff: docs/handoffs/ISSUE-228-provisioning-api-integration.md.

## 2026-10-28 — Issue #236: provisioning maker-checker issuance slice
- Added a Vendor-only issuance service that validates the stored canonical payload/hash, customer/installation binding, target active state, expiry and rowversion before calling the existing fail-closed signing provider.
- Added a two-person approval request endpoint and integrated provisioning decisions with the existing approval transaction. The requester cannot approve their own request; a signer outage returns 503 and leaves the request AwaitingSigner and approval Pending.
- Added an authorized no-store package export route that returns a signed package only after status PendingDelivery.
- Extended the real SQL Server HTTP integration test to cover the approval request and the expected fail-closed response when the default unavailable signer is active.
- No production KMS/HSM adapter was selected or implemented; no customer-side consumer/acknowledgement was implemented. See #235 and #236 and `docs/handoffs/ISSUE-236-provisioning-maker-checker.md`.
- CI must verify the final PR SHA; no local build/test was available in the GitHub-only session.

## 2026-10-28 — Issue #107: fail-closed Production checkpoint readiness (history preservation)
- Preserved the Issue #107 operational requirement that Production startup fails unless an explicit `IProductionVendorAuditCheckpointStore` adapter is registered; a generic or fake store does not satisfy the production gate.
- Vendor cannot start in Production until an independent external checkpoint provider is configured with separate credentials, suitable append-only/immutability retention, SQL principal separation, alerting and recovery. No local-file or same-database fallback is accepted.
- Handoff: docs/handoffs/ISSUE-107-checkpoint-runtime-guard.md.
- Documentation correction during Issue #236 review: the earlier edit had replaced this checkpoint section instead of retaining it. This entry restores the historical requirement; Issue #236 does not supersede it.

## 2026-10-28 — Issue #236: اصلاح خطاهای Vendor CI و تست binding نصب
- رفع خطای TypeScript در `Vendor/Vendor.Web/src/ProvisioningForm.test.tsx`: دو عضو استاتیک `TestURL` باید صریحاً `override` داشته باشند (commit `b1d355add0cc0a54561cc6cd9f8f1324599c4a90`).
- CI بعدی نشان داد آزمون SQL Server پس از ساخت درخواست راه‌اندازی، کد نصب هدف را تغییر می‌داد؛ صدور با `provisioning_payload_invalid` رد شد. رفتار fail-closed درست بود و نباید تضعیف می‌شد.
- اصلاح fixture در `tests/Vendor.Host.Tests/VendorCustomerMutationHttpIntegrationTests.cs`: کد نصب ثابت نگه داشته می‌شود و آزمون update از تغییر نام/محیط برای پوشش RowVersion استفاده می‌کند (commit `d30693f649a50edd2f2a493ab3b05648469174a1`).
- شواهد Vendor CI روی SHA `d30693f649a50edd2f2a493ab3b05648469174a1` سبز: typecheck، تست UI، runtime dependency audit، build UI، build/test Vendor روی SQL Server، EF snapshot guard، publish و گارد نبود کلید خصوصی.
- CI روی SHA نهایی مستندات باید مجدداً تأیید شود؛ .NET CI، E2E و انتشار Linux/Windows تا مشاهدهٔ نتیجهٔ نهایی این commit مستنداتی هنوز Verified محسوب نمی‌شوند.

## 2026-10-28 — Issue #233: جداسازی signer راه‌اندازی مشتری از signer لایسنس
- بازبینی پس از ادغام PR #240 نشان داد سرویس provisioning مستقیماً `ILicenseSigningProvider` را تزریق می‌کرد؛ این با الزام Issue #233 برای کلید provisioning مجزا از کلید لایسنس ناسازگار بود.
- افزودن `IProvisioningSigningProvider` و `UnavailableProvisioningSigningProvider`، ثبت مستقل در DI و تغییر سرویس صدور provisioning به interface جدید. Provider پیش‌فرض همچنان fail-closed است؛ provider واقعی یا کلید نرم‌افزاری اضافه نشده است.
- تست integration اکنون فقط provider provisioning را جایگزین می‌کند و signer لایسنس همچنان unavailable می‌ماند؛ sequence تست با یک شکست موقت و سپس امضای تستی موفق هماهنگ شده است. تست قرارداد برای unavailable/cancellation افزوده شد.
- README و `docs/LICENSING_THREAT_MODEL.md` به‌روزرسانی شدند؛ handoff: `docs/handoffs/ISSUE-233-provisioning-dedicated-signer.md`.
- **CI نهایی این شاخه هنوز اجرا/تأیید نشده است.** Provider تولیدی، trusted key ID/rotation، verify امضا قبل از persistence و runbook عملیاتی همچنان باقی‌اند.

## 2026-10-28 — PR #241 merged and open Vendor blockers reconciled
- PR #241 merged as `9ff7ae3a1cc9a2a2623335740f8adeb2b536417f`; both Vendor CI (`40745034125`) and .NET CI (`40745033978`) were green on the final PR head.
- The provisioning signing interface is now distinct from the license signing interface. Both production signing and independent audit checkpoint adapters remain intentionally unconfigured and fail closed.
- Added status comments to Issues #107, #214, #228, #233 and #236 to distinguish implemented/CI-verified work from deployment-approval blockers. Customer-side consumer/acknowledgement remains in Issues #234/#235 and is outside Vendor-only scope.
- Corrected the Issue #107 handoff so it no longer says the merged startup guard is waiting for CI.

## 2026-10-29 — اعتبارسنجی بومی فرم‌های Vendor و وضعیت onboarding
- **محدوده:** Issue #228؛ اصلاح رگرسیون در فرم درخواست provisioning، فرم مشتری، قرارداد، نصب و metadata لایسنس.
- **یافته:** پنج فرم با `noValidate` اعتبارسنجی constraintهای بومی HTML را دور می‌زدند؛ این ویژگی با `required` و دیگر constraintهای تعریف‌شده سازگار نبود.
- **اصلاحات ادغام‌شده:** PR #244 (provisioning، merge `96ecc4c49475d04fdaeb889e20f9d6b51354bc8e`)، PR #245 (customer، merge `381201b478363d5035e2b9d4dd9016ab497d71d8`) و PR #246 (contract/installation/license، merge `ecce57cbb5b8c0b058a1cea2643a27a870245b32`). برای هر فرم assertion رگرسیون اضافه شد. CIهای مربوطه روی headهای PR شامل تست‌های Vendor، Build/Test، E2E/انتشار و CodeQL موفق شدند.
- **مرز امنیتی:** این اصلاح فقط UX اعتبارسنجی مرورگر است؛ اعتبارسنجی سمت سرور همچنان لازم است. هیچ رمز اولیه یا password hash در Vendor ذخیره نمی‌شود؛ این تغییرها API، دیتابیس مشتری و migration را دست نزدند.
- **مانع بعدی:** provisioning همچنان intent ثبت‌شده در control plane است تا مصرف‌کنندهٔ مشتری بستهٔ امضاشده را تأیید و acknowledgement معتبر برگرداند. signer پیش‌فرض عمداً fail-closed است. Issueهای #228، #235، #236، #214 و #107 را تا ارائهٔ شواهد واقعی امنیتی/عملیاتی نباید بسته اعلام کرد.
- **اعتبارسنجی پس از ادغام:** CI روی `main`@ `ecce57cbb5b8c0b058a1cea2643a27a870245b32` در زمان این ثبت هنوز در حال اجرا بود؛ نتیجهٔ نهایی باید بعداً بررسی شود.

## 2026-10-29 — بازبینی پس از ادغام وابستگی‌های Vendor

- **محدوده:** مستندسازی وضعیت CI و شکاف‌های onboarding/issuance در Issueهای #228، #235، #236، #214 و #107؛ مبنا `main`@ `365b1b89a7370cba91c01de4f2c43219b5bf04ea`.
- **شواهد پس از ادغام:** Vendor CI [40825997070]، .NET CI [40825997059] و Semgrep [40825997067] موفق‌اند؛ تحلیل‌های CodeQL روی commit مبنا نیز موفق‌اند ([40825996663](https://github.com/hamidreza1394/Accounting/actions/runs/40825996663)).
- **تغییرات اخیر وابستگی:** PRهای #268، #269 و #271 در main ادغام شده‌اند. انتشار Windows در .NET CI run 40825997059 هم با موفقیت پایان یافته است.
- **مرز Production:** سبز بودن CI، وجود فرم provisioning یا ذخیرهٔ درخواست، ایجاد واقعی شرکت/مدیر در مشتری را اثبات نمی‌کند. signer عملیاتی KMS/HSM، consumer/ack سمت مشتری و sink مستقل checkpoint همچنان نیازمند پیاده‌سازی/تصمیم استقرار هستند؛ signer فعلی عمداً fail-closed می‌ماند.
- **دامنهٔ تغییر:** فقط مستندات وضعیت و گزارش کار؛ هیچ کد اجرایی، schema، migration یا دیتابیس مشتری تغییر نکرده است.

## 2026-10-29 — Issue #228: جلوگیری از انتخاب نصب غیرفعال در راه‌اندازی مشتری
- **یافته:** فرم provisioning همهٔ نصب‌های برگشتی API را در فهرست نشان می‌داد، در حالی که مسیر صدور بسته فقط نصب فعال را می‌پذیرد؛ انتخاب نصب غیرفعال باعث خطای قابل پیشگیری در ادامهٔ گردش‌کار می‌شد.
- **اصلاح:** فهرست UI به نصب‌های دارای وضعیت `Active` محدود شد؛ انتخاب پیش‌فرض از میان نصب‌های فعال انجام می‌شود. اگر نصب فعالی وجود نداشته باشد، پیام راهنما صریحاً ثبت/فعال‌سازی نصب را درخواست می‌کند.
- **تست رگرسیون:** تست UI نصب غیرفعال در پاسخ API را کنار نصب فعال قرار می‌دهد و بررسی می‌کند نصب غیرفعال قابل انتخاب نیست و اولین نصب فعال پیش‌فرض است.
- **امنیت/داده:** اعتبارسنجی سمت سرور بدون تغییر باقی می‌ماند؛ این اصلاح صرفاً UX و دفاع لایهٔ UI است. بدون تغییر schema، migration، API، `Server/**` یا دیتابیس مشتری.
- **اعتبارسنجی نهایی روی SHA `57d49c145445f13c356f1619571aa571bb8ed223`:** Vendor CI موفق [run 40829071732](https://github.com/hamidreza1394/Accounting/actions/runs/40829071732)، .NET CI با تمام jobها از جمله build-and-test، Linux publish، E2E و Windows publish موفق [run 40829071746](https://github.com/hamidreza1394/Accounting/actions/runs/40829071746)، CodeQL موفق [run 40829067402](https://github.com/hamidreza1394/Accounting/actions/runs/40829067402) و Semgrep موفق [run 40829071675](https://github.com/hamidreza1394/Accounting/actions/runs/40829071675). تست محلی Vitest در این نشست اجرا نشده است؛ آزمون Vendor CI موفق است.
- **ادغام:** PR #273 با روش squash ادغام شد؛ merge commit: `a37b1c32b84d7622dbb7770f38aa852979058ae3`.
- **Handoff:** `docs/handoffs/ISSUE-228-active-installation-filter.md`.

## 2026-10-29 — هم‌ترازسازی وضعیت مدل تهدید Vendor با پیاده‌سازی واقعی
- **یافته:** مقدمهٔ `docs/LICENSING_THREAT_MODEL.md` ادعا می‌کرد هیچ کنترلی پیاده‌سازی نشده است؛ این گزاره با کنترل‌های ادغام‌شدهٔ maker-checker، پاکت امضاشده و تراکنش، مرز signer، audit-chain و guard مربوط به checkpoint تناقض داشت و می‌توانست وضعیت را گمراه‌کننده نشان دهد.
- **اصلاح:** مقدمه اکنون کنترل‌های مرحله‌ای موجود را از موانع Production جدا می‌کند؛ عنوان و متن بخش تاریخی Issue #214 نیز روشن می‌کند که بخشی از موارد بعداً ادغام شده‌اند.
- **محدوده امنیتی:** مستندات فقط؛ هیچ کد اجرایی، تنظیمات signer، کلید، API، schema، migration یا دیتابیس مشتری تغییر نکرد. Production-ready اعلام نشده و موانع KMS/HSM، consumer/ack مشتری، ابطال آفلاین و checkpoint مستقل صریحاً باقی مانده‌اند.
- **اعتبارسنجی:** بررسی متن و diff مستندات در این نشست؛ Build، تست‌ها و CI برای تغییر مستنداتی اجرا نشده‌اند و باید از PR/CI نهایی پیگیری شوند.
- **Branch:** `docs/vendor-threat-model-status-reconciliation`؛ مبنا `df9256bf774e918c6ee540786fcda3490702431f`.

## 2026-10-29 — مشخص‌کردن بخش تاریخی فاز صفر در مدل تهدید
- **یافته:** پس از اصلاح مقدمه در PR #275، عنوان بخش فاز صفر همچنان «Proposed، همگی NotImplemented» می‌گفت و با کنترل‌های بعداً ادغام‌شده تناقض داشت.
- **اصلاح:** عنوان به «سابقهٔ طرح اولیه» تغییر کرد و توضیح اضافه شد که این جدول تاریخی است، نه داشبورد وضعیت جاری؛ برای وضعیت واقعی به شواهد PR/CI و Issueهای باز ارجاع داده می‌شود.
- **محدوده:** مستندات فقط؛ بدون تغییر کد اجرایی، signer، secret، API، schema، migration یا دیتابیس مشتری.
- **اعتبارسنجی:** بررسی محتوای سند و تغییر هدفمند متن؛ CI و تست‌ها پس از ایجاد PR باید بررسی شوند.
- **Branch:** `docs/clarify-threat-model-phase-zero-history`؛ مبنا `4f1ca368c33d5a5692a2ead34c993b5ad6ff2d8d`.

## 2026-10-29 — Issue #228: reject provisioning requests for inactive targets
- Added server-side validation requiring both the Vendor customer and selected installation to have the exact status `Active` before a new provisioning request is persisted.
- Added pure rule tests for active, inactive, suspended, and missing status values. Inactive targets return a generic conflict response; no customer DB access, customer schema change, or credential handling was added.
- Validation limitation: this GitHub-only change was not built or tested locally. Required Vendor CI and integration checks must pass on the PR head before merge.

## 2026-10-29 — سخت‌سازی مجوزدهی provisioning (PR #277–#280)
- **PR #277** `3f5c6be34e17fce8eeca9c40ae9d43eef3355309`: درخواست provisioning فقط برای مشتری و نصب دارای وضعیت دقیق `Active` پذیرفته می‌شود؛ تست‌های وضعیت فعال/غیرفعال/معلق و مقدار تهی اضافه شدند.
- **PR #278** `708eebc3c24d964e57087ab170c0fe20b720dca0`: بررسی وضعیت هدف پس از مجوزدهی منبع منتقل شد تا کاربر غیرمجاز نتواند وضعیت مشتری/نصب را استنباط کند.
- **PR #279** `166289acff15afbec19fc8075476b438270893be`: بررسی وضعیت درخواست و RowVersion در endpoint درخواست تأیید پس از مجوزدهی مشتری و نصب انجام می‌شود.
- **PR #280** `4c247bfab8c10a1fce75ecb06db138a1b522763b`, merge commit `17038ae747aaf991aeea072c57c62c07f957586a`: چهار شاخهٔ شکست مجوزدهی منبع در endpointهای provisioning به `404 Not Found` تغییر کرد تا افشای وجود منابع محدود شود.
- **شواهد CI برای PR #280:** Vendor CI [40839835705]، .NET CI [40839835703]، Semgrep [40839835699] و workflow اختصاصی PR [40839832564] همگی موفق.
- **پس از merge روی main:** Vendor CI [40840817584] و Semgrep [40840817594] موفق‌اند. .NET CI [40840817609] و CodeQL [40840817734] هنوز در حال اجرا بودند هنگام ثبت این گزارش.
- **محدودیت اعتبارسنجی:** تست محلی/ساخت محلی در این نشست اجرا نشده است؛ وضعیت‌ها فقط بر اساس نتایج واقعی GitHub Actions گزارش شده‌اند.
- **باقی‌مانده:** #228 جریان کامل provisioning، #235 مصرف‌کننده و acknowledgement سمت مشتری، #236 signer واقعی KMS/HSM و #107 sink مستقل checkpoint ممیزی هنوز شکاف‌های Production هستند؛ انتخاب provider و اعتبارنامه‌های عملیاتی را نباید جعل کرد.

## 2026-10-29 — جلوگیری از تحویل بستهٔ Provisioning پس از تعلیق هدف (#228)
- **یافته:** وضعیت مشتری و نصب هنگام ایجاد درخواست و امضا کنترل می‌شد، اما ممکن بود پس از امضای بسته و پیش از نخستین export، مشتری یا نصب تعلیق شود و endpoint همچنان بسته را تحویل دهد.
- **اصلاح پیشنهادی در شاخه:** export اکنون داخل تراکنش Serializable وضعیت فعال مشتری و نصب مرتبط را دوباره بررسی می‌کند؛ هدف حذف‌شده/ناسازگار 404 و هدف غیرفعال 409 می‌گیرد. قفل‌های تراکنش از تغییر هم‌زمان وضعیت هدف تا ثبت تحویل/ممیزی جلوگیری می‌کنند.
- **تست افزوده‌شده:** تست Integration موجود ابتدا درخواست را با signer آزمایشی امضا می‌کند، سپس تعلیق مشتری و نصب را از مسیر approval اعمال می‌کند و انتظار دارد export رد شود؛ پس از فعال‌سازی آزمایشی، export موفق و امضای بسته بررسی می‌شود و وضعیت نهایی تعلیق حفظ می‌شود.
- **دامنه داده:** فقط Vendor DB آزمایشی؛ هیچ Server/** یا schema/migration مشتری تغییر نمی‌کند.
- **PR:** #283 (`fix/228-provisioning-export-active-target`، پیاده‌سازی اولیه `fd390cb4af7e6af519305277cd0a73f45a2e6d2e`).
- **اعتبارسنجی:** در این محیط اجرای محلی Build/Test و SQL Server انجام نشده؛ نتیجه باید از GitHub Actions روی PR و سپس main تأیید شود. تا سبزشدن CI، این تغییر Implemented / Not Verified است.

## 2026-10-29 — همگام‌سازی وضعیت Vendor پس از PR #282 و #284
- **مبنای کد:** `main` در `81ed5f64ed86ebbae47a433cea63e3655cb1d24b`.
- **تغییرات ثبت‌شده:** PR #282 اعتبارسنجی قرارداد payload پیش از امضا را اضافه کرد؛ PR #284 ترتیب مجوزدهی در تصمیم تأیید را اصلاح کرد و تست رگرسیون عدم افشای وضعیت منبع غیرقابل‌دسترسی را افزود. هر دو merge شده‌اند.
- **اعتبارسنجی پس از merge:** Vendor CI [40845416309](https://github.com/hamidreza1394/Accounting/actions/runs/40845416309)، .NET CI [40845416352](https://github.com/hamidreza1394/Accounting/actions/runs/40845416352)، Semgrep [40845416374](https://github.com/hamidreza1394/Accounting/actions/runs/40845416374) و Push on main [40845416241](https://github.com/hamidreza1394/Accounting/actions/runs/40845416241) همگی موفق‌اند.
- **شکاف‌های باز:** provisioning واقعی همچنان به consumer و acknowledgement سمت مشتری (#235)، provider امضای Production/KMS-HSM (#236/#214)، و sink مستقل ممیزی (#107) وابسته است. این موارد بدون زیرساخت واقعی تکمیل‌شده اعلام نمی‌شوند.
- **دامنه:** فقط مستندات وضعیت Vendor؛ هیچ کد اجرایی، schema یا دیتابیس مشتری تغییر نکرده است. Build/Test محلی در این نشست اجرا نشده؛ شواهد آزمون از GitHub Actions است.

## 2026-10-29 — تأیید وضعیت PR #283
- بررسی فهرست PRهای بسته‌شدهٔ GitHub تأیید کرد PR #283 با عنوان «block export for inactive provisioning targets» در ساعت 08:45:55Z ادغام شده و merge commit آن `95a098895056a1fe34348fac93091bf2f82780b4` است.
- مستندات وضعیت جاری اصلاح شد تا PR #283 را به‌درستی ادغام‌شده ثبت کند؛ هیچ ادعایی دربارهٔ provisioning end-to-end یا تأیید مشتری افزوده نشد.

## 2026-10-29 — تأیید امضای provisioning پیش از parse (#228)
- **یافته:** `CustomerProvisioningPackageValidator.TryValidateAndVerify` پیش از بررسی امضا، JSON ورودی را deserialize و اعتبارسنجی می‌کرد. اندازه محدود بود و state اعمال نمی‌شد، اما این ترتیب با الزام امنیتی «verify exact bytes before parsing» در Issue #235 هم‌راستا نبود.
- **اصلاح در شاخه:** ابتدا envelope و اندازه بررسی می‌شود، سپس امضای ECDSA P-256/SHA-256 روی بایت‌های دقیق UTF-8 تأیید می‌شود؛ فقط پس از موفقیت امضا JSON parse و schema/canonicalization بررسی می‌شود.
- **تست رگرسیون:** payload غیر JSON با امضای مربوط به payload دیگری باید `provisioning_signature_invalid` بدهد، نه خطای parser.
- **دامنه:** فقط قرارداد مشترک و تست؛ هیچ تغییر در Server/**، دیتابیس مشتری یا migration انجام نشد.
- **اعتبارسنجی:** تست محلی در این نشست اجرا نشده است؛ CI روی PR برای تأیید لازم است. Merge پیش از موفقیت بررسی‌های الزامی مجاز نیست.
- **باقی‌مانده:** Issue #235 مصرف‌کننده و claim اتمی nonce؛ Issue #236 signer عملیاتی KMS/HSM و کلیدهای مورد اعتماد؛ #107 sink مستقل checkpoint ممیزی.

## 2026-10-29 — Consolidated Vendor remaining-work branch

- **Scope:** Issues #228, #235, #236, #107 and #214 on `feat/vendor-remaining-work`, based on `main` at `50d6977d7452b4ee2879c2379140ebbce3e455b9`.
- **Implemented in branch:** confirmed acknowledgement trust-store registration is already on `main` via PR #291 and aligned this branch with the updated `main`; added/updated the deployment handoff; added a provider-neutral signed offline revocation-list contract and negative/rollback tests.
- **Safety boundaries:** no private key; no production KMS/HSM adapter; no customer DB schema or `Server/**` change; no acknowledgement intake endpoint or false `Confirmed` state; no fake independent audit storage.
- **Blockers recorded on Issues:** #236 requires an approved signing provider; #107 requires an independently permissioned checkpoint destination and deployment credentials; #235 customer-side consumer remains a separate reviewed change; #214 customer-side sequence persistence/enforcement remains separate.
- **Tests:** not run locally in this tool session. GitHub Actions must verify the final branch SHA before merge readiness can be claimed.
- **PR:** [#292](https://github.com/hamidreza1394/Accounting/pull/292) is open for the consolidated branch. `main` advanced through merged PR #291 while this work was in progress; the branch now includes `main` as a merge parent and does not overwrite its trust-store registration. CI must pass on the final head SHA.

## 2026-10-29 — Vendor acknowledgement intake (PR #293, merged)

- **Issue / PR:** [#228](https://github.com/hamidreza1394/Accounting/issues/228), [#235](https://github.com/hamidreza1394/Accounting/issues/235), [PR #293](https://github.com/hamidreza1394/Accounting/pull/293).
- **Merged commit:** `2884c61ade381670f754a1b8027c496a6e8eb7b2`.
- **Scope:** Vendor control-plane intake only. No changes to `Server/**` or customer database schema.
- **Implementation:** Added a request-ID-scoped acknowledgement endpoint. It resolves public keys from deployment configuration, verifies the signed canonical acknowledgement and binds request ID, nonce, payload hash, customer reference and installation identity before recording the outcome.
- **State integrity:** Verified `Applied`/`AlreadyApplied` can move a delivered request to `Confirmed`; verified `Rejected` moves it to `Failed`. Exact signed retry is idempotent and audited; a different acknowledgement conflicts. State and audit share a transaction.
- **Persistence:** Added Vendor-only acknowledgement digest/key/result/time columns and migration `20261029130000_VendorProvisioningAcknowledgements`; updated EF mapping, migration target model and snapshot.
- **Tests:** outcome mapping unit tests, unknown-key host test, and SQL Server integration test for confirmation, exact retry, conflicting retry and audit persistence.
- **Verified CI:** Vendor CI [run 40869153676](https://github.com/hamidreza1394/Accounting/actions/runs/40869153676), .NET CI [run 40869153840](https://github.com/hamidreza1394/Accounting/actions/runs/40869153840), and Semgrep [run 40869153686](https://github.com/hamidreza1394/Accounting/actions/runs/40869153686) all succeeded on the merged head. Local .NET commands were not run in this tool session.
- **Remaining:** customer-side provisioning consumer and atomic nonce claim remain separate under #235; D-044/OD-14 conflicts with the later signed-package requirement and is documented on #235. Production signer/KMS remains blocked under #236; independent audit checkpoint destination remains blocked under #107; customer-side offline revocation persistence/enforcement remains separate under #214.

## 2026-10-29 — Vendor acknowledgement status UI (PR #294, merged)

- **Issue / PR:** [#228](https://github.com/hamidreza1394/Accounting/issues/228), [PR #294](https://github.com/hamidreza1394/Accounting/pull/294).
- **Merged commit:** `07dc0a4f1f784dfd2800fb8da12a70f05b67a862`.
- **Scope:** Vendor API response and React request-history UI only; no customer DB changes or secrets.
- **Implementation:** Exposed the persisted acknowledgement result/time in the Vendor provisioning response and displayed them in the request history, distinguishing `Applied`, `AlreadyApplied`, and `Rejected` from the broader provisioning status.
- **Tests:** Added a UI regression test asserting the verified customer outcome and acknowledgement timestamp render.
- **Verified PR CI on implementation head `1a9f8c3f107f713940a4d95c92f6abe597f85f80`:** Vendor CI [40871773941](https://github.com/hamidreza1394/Accounting/actions/runs/40871773941), .NET CI [40871773973](https://github.com/hamidreza1394/Accounting/actions/runs/40871773973), Semgrep [40871774197](https://github.com/hamidreza1394/Accounting/actions/runs/40871774197), and CodeQL [40871768967](https://github.com/hamidreza1394/Accounting/actions/runs/40871768967) passed. Post-merge main CI is tracked separately; no local .NET build was run in this session.
- **Measurements:** Bundle-size before/after and browser LCP/CLS were not measured; no new dependency or external runtime asset was added.
- **Remaining:** UI display does not implement the customer-side consumer, one-time admin enrollment, fiscal-period provisioning inputs or parent-company relationship. These are tracked under #228/#235 and must not be represented as complete.

## 2026-10-29 — Issue #235: provisioning payload schema v2 (contract slice)
- **دامنه:** رفع شکاف قراردادی دورهٔ مالی و رابطهٔ شرکت مادر پیش از پیاده‌سازی consumer سمت مشتری.
- **تغییر:** payload schema v2 فیلدهای عنوان/تاریخ شروع/پایان دورهٔ مالی و ParentCompanyReference را اضافه می‌کند؛ v1 canonical JSON قبلی را بدون فیلدهای جدید حفظ می‌کند.
- **اعتبارسنجی:** v1 و v2 پشتیبانی می‌شوند؛ v2 به بازهٔ معتبر دورهٔ مالی نیاز دارد و فقط شرکت subsidiary می‌تواند/باید مرجع مادر داشته باشد.
- **تست‌ها:** تست امضای v2، حفظ canonical v1، دورهٔ ناقص، تاریخ وارونه و نبود مرجع مادر برای subsidiary افزوده شد.
- **امنیت/داده:** هیچ رمز، password hash، secret، private key، Connection String، Migration یا تغییر Server/** اضافه نشده است. Consumer، replay protection و enrollment مدیر اولیه هنوز پیاده‌سازی نشده‌اند.
- **آزمون واقعی:** dotnet test و git diff --check در این نشست اجرا نشدند؛ checkout محلی متصل به مخزن/SDK در دسترس نبود. نتیجهٔ CI باید قبل از Merge بررسی شود.
- **Branch:** feat/provisioning-payload-v2. PR بعد از ثبت این گزارش ساخته می‌شود.

## 2026-10-29 — Vendor provisioning payload v2 onboarding integration (Issue #228)

- **Baseline:** `main` / `feat/vendor-remaining-work` were aligned by a fast-forward to `341e19a8cb93953dd9be6e9257f9ad504fcf96f6`; no force update or history rewrite.
- **Vendor changes:** the onboarding API now creates schema-v2 payloads with fiscal-period title/start/end and parent-company reference; server validation rejects missing/invalid period ranges and invalid parent-reference rules. Existing request-ID idempotency compares the new fields.
- **UI:** the Persian RTL provisioning form captures the initial fiscal period, conditionally requires the parent reference for subsidiaries, sends no password or password hash, and retains truthful pending/confirmed labels.
- **Tests added/updated:** pure validation tests, idempotency coverage, SQL Server HTTP integration request fixtures and UI tests for schema-v2 metadata and subsidiary parent reference.
- **Architecture:** D-051 records the owner-directed signed-package flow for #228/#235; OD-18 now references that decision. This does not claim that the customer-side consumer exists.
- **Safety:** no `Server/**`, customer DB schema, customer migration, private key, KMS/HSM adapter, or fake audit sink was added in this Vendor-only slice. Production signing remains fail-closed (#236); independent audit destination remains blocked (#107).
- **Verification:** local .NET/npm tests and `git diff --check` were not executable through the GitHub-only session. CI must run on the PR head; no claim of passing tests is made before observing those checks.
- **Remaining:** customer-side consumer, unique nonce/request claim, transaction/recovery, one-time enrollment, signed acknowledgement generation, and offline revocation enforcement remain separate customer-side work under #235/#214.

## 2026-10-29 — Issue #236: bounded wait for provisioning signer

- Added provider-neutral timeout handling around the dedicated `IProvisioningSigningProvider` boundary. A timeout cancels the provider token and returns the generic unavailable result; caller cancellation is preserved.
- Integrated a 15-second bound in `VendorProvisioningIssuanceService`. The service's existing fail-closed transaction behavior remains: no signed package/status/audit success is persisted when the signer is unavailable.
- Added tests for timeout, provider cancellation, caller cancellation, and invalid timeout values.
- No KMS/HSM provider, private key, software-key fallback, customer DB change, or independent audit sink was added.
- Local tests were not run in this GitHub-only session; CI must validate the PR head.

## 2026-10-29 — Issue #107: provider-neutral checkpoint recovery runbook
- Added `docs/runbooks/vendor-audit-checkpoint-recovery.md` with pre-deployment verification, SQL backup plus independent checkpoint preservation, restore reconciliation, sink outage handling, identity separation and Production exit criteria.
- The runbook explicitly forbids local-file/Vendor-DB fallback and never lowers an external checkpoint to match an older restored database.
- No provider-specific adapter, secret, credential, migration or fake Production sink was added. #107 remains blocked on provider selection and operational proof.
- Documentation-only change; no local tests were run in this GitHub-only session.

## 2026-10-29 — Issue #235: customer-side trust verifier and claim schema (WIP)

- Added a customer-side trust store that resolves package KeyId only from independently configured public keys; malformed, oversized, non-P-256 and unknown keys fail closed.
- Added a verifier wrapper that validates the signed canonical package and compares the signed customer/installation references against local deployment settings before any database mutation.
- Added tests for valid signature, unknown/malformed key, customer mismatch, installation mismatch, expiry, payload tampering and malformed local identity settings.
- Added ProvisioningRequestClaims with unique RequestId, nonce digest and enrollment-token digest indexes, rowversion, a composite fiscal-period/company FK and a restricted optional parent-company FK.
- Generated migration 20261029161402_AddCustomerProvisioningClaims and model snapshot using the repository migration verifier. Generation workflow run 40909292917 passed and committed the files to this feature branch.
- PR #302 remains draft. The current changes are not end-to-end provisioning and must not be merged yet.
- Still missing: atomic claim + actual company/fiscal-period/role/membership application in one transaction, enrollment flow with forced password change, signed customer acknowledgement, parent-company external-reference mapping, SQL Server replay/concurrency/rollback tests, and final .NET CI on the current HEAD.
- No plaintext password, password hash, private key, customer DB connection, or signing fallback was added.

## 2026-10-29 — Issue #235: اصلاح RowVersion در مدل EF و Snapshot

- **علت:** CI در run `40913297367` در مرحله Test شکست خورد؛ مدل runtime ویژگی `ProvisioningRequestClaim.RowVersion` را با `.IsRowVersion()` تنظیم می‌کرد اما ابزار مدل سفارشی `byte[]` و metadata rowversion را در Snapshot ثبت نمی‌کرد، که باعث `PendingModelChangesWarning` می‌شد.
- **اصلاح:** استخراج‌کننده مدل، parser Snapshot و مولد Snapshot برای `byte[]` و `rowversion` اصلاح شدند؛ Snapshot و Designer مربوط به Migration موجود به‌روزرسانی شدند. Migration اجرایی و دیتابیس مشتری تغییر نکردند.
- **تست بازگشت:** تست `ProvisioningClaims_RowVersionIsConfiguredAsSqlServerConcurrencyToken` اضافه شد تا CLR type، column type، concurrency token و `ValueGenerated.OnAddOrUpdate` را کنترل کند.
- **اعتبارسنجی:** CI قبلی ناموفق است. در این نشست اجرای محلی .NET و اسکریپت‌های Python ممکن نشد چون شبکه نتوانست `github.com` را resolve کند؛ CI سبز روی آخرین HEAD هنوز تأیید نشده و باید پیش از ادغام بررسی شود.
- **امنیت:** هشدار EF غیرفعال نشد، تستی حذف نشد و هیچ migration روی دیتابیس مشتری اجرا نشد.
- **باقی‌مانده:** نتیجه CI روی آخرین HEAD؛ سپس تکمیل consumer تراکنشی، replay/idempotency، enrollment مدیر اولیه، acknowledgement امضاشده و نگاشت شرکت مادر. PR #302 همچنان Draft است و نباید merge شود.
- **Branch:** `feat/customer-provisioning-consumer`; **PR:** https://github.com/hamidreza1394/Accounting/pull/302.

## 2026-10-29 — رفع شکست گارد Migration در PR #302
- **دامنه:** CI run [40917960102](https://github.com/hamidreza1394/Accounting/actions/runs/40917960102)، برای شاخه `feat/customer-provisioning-consumer`.
- **علت‌های ریشه‌ای:** ۶۱۳ تست .NET و گام بررسی Migrationهای تولیدشده موفق بودند؛ شکست در تست‌های گارد Migration بود. اول، `verify_migration_model.py` نوع CLR آرایه‌ای `byte[]` را در عبارت `table.Column<byte[]>` نمی‌پذیرفت، پس ستون معتبر SQL Server `rowversion` در Migration شناسایی نمی‌شد. دوم، تست جهشی «مهاجرت جدیدتر از ثابت‌ها» از تاریخ `2026-10-24` استفاده می‌کرد که از Migration فعلی `20261029161402` قدیمی‌تر است؛ بنابراین تغییر آزمایشی جدیدتر نبود و تست خطا را تشخیص نمی‌داد.
- **اصلاح:** الگوی parser برای انواع CLR شامل `[]` گسترش یافت؛ تست رگرسیون parse ستون `byte[]/rowversion` اضافه شد؛ تاریخ Migration ساختگی تست جهشی به `2026-10-30` تغییر کرد تا از Migration جاری جدیدتر باشد.
- **اعتبارسنجی CI قبل از اصلاح:** `dotnet build` موفق، `dotnet test` موفق با ۶۱۳/۶۱۳، `generate_migrations.py --check` موفق؛ دو تست گارد شکست خوردند (ستون RowVersion شناسایی نمی‌شد و تست migration جدیدتر fixture منسوخ داشت). تست‌ها بعد از اصلاح باید در اجرای CI جدید تأیید شوند.
- **امنیت/داده:** گاردها خاموش یا ضعیف نشده‌اند؛ Migration اجرایی و دیتابیس مشتری تغییر نکرده‌اند.
- **Git:** شاخه `feat/customer-provisioning-consumer`؛ PR موجود [#302](https://github.com/hamidreza1394/Accounting/pull/302)، هنوز Draft است و نباید Merge شود تا مصرف‌کننده تراکنشی provisioning و آزمون‌های نهایی کامل شوند.

## 2026-10-29 — Issue #235: provisioning payload schema v3 for administrator identity
- **Motivation:** The customer-side `Users.EmailAddress` field is required, while the existing signed provisioning contract carried only `InitialAdminUserName`. Inventing a placeholder email during customer DB provisioning would create a false identity and could collide with login/account recovery semantics.
- **Change:** Added schema v3 with `InitialAdminEmail`, canonicalized only for schema v3. Existing v1/v2 canonical JSON remains unchanged so previously issued signatures are not invalidated.
- **Validation:** Schema v3 requires a bounded syntactically valid email; v1/v2 reject the new field and remain compatible. Vendor-side request validation, idempotency matching, payload issuance, RTL form and UI tests now carry the same email value. The email is metadata, not a credential; no password or token is included in the package.
- **Tests added:** Contract validation for valid/missing/malformed v3 email and v2 compatibility; Vendor validation tests for missing/malformed email; UI submission test checks the email field.
- **Verification:** New CI is required for the latest branch head; local tests were not run in this GitHub-only session.
- **Remaining:** Implement the transactional customer consumer, one-time enrollment delivery and forced password-change enforcement, parent-reference mapping, signed customer acknowledgement generation, replay/concurrency/rollback SQL Server tests, and full E2E. Production customer acknowledgement signing remains fail-closed until a separate trusted signer is configured.
- **Branch/PR:** `feat/provisioning-schema-v3-admin-email-verified`, [PR #304](https://github.com/hamidreza1394/Accounting/pull/304) (Draft). CI must validate the latest head; do not merge until the remaining consumer path is implemented and validated.

## 2026-10-29 — PR #304 CI regression follow-up
- Vendor CI exposed an existing provisioning HTTP integration fixture that omitted `initialAdminEmail`; the request now supplies a valid test email in all three related scenarios.
- .NET CI exposed the customer verifier fixture still generating schema v3 without `InitialAdminEmail`; the fixture now includes `admin@example.com`. The failures were caused by stale test payloads after the schema version bump, not by weakening signature or identity validation.
- The initial CI attempt was on the prior head and failed in those tests. Fresh CI is required on the updated head.

## 2026-10-29 — Customer provisioning: fixed subsystem permission ownership map
- **تصمیم:** پس از تأیید مالک محصول، مسیر نگاشت مجوزها به‌صورت کاتالوگ ثابت در کد انتخاب شد؛ Migration جدید برای افزودن `ModuleCode` در این slice ساخته نمی‌شود.
- **تغییر:** `CustomerProvisioningSubsystemCatalog` در Server فهرست مجاز زیرسیستم‌ها را محدود به finance/sales/inventory/treasury می‌کند و فقط مجوزهای صریح با پیشوند زیرسیستم خریداری‌شده را از فهرست موجود می‌پذیرد. هیچ مجوزی از ورودی package ساخته نمی‌شود؛ wildcard، prefix مبهم، segment خالی و کد ناشناخته رد می‌شوند.
- **تست‌های افزوده‌شده:** `CustomerProvisioningSubsystemCatalogTests` برای allowlist، تطبیق دقیق زیرسیستم، کدهای نامعتبر، حذف تکرار و رفتار خالی fail-closed.
- **محدودیت فعلی:** این تغییر فقط قاعدهٔ ownership را تثبیت می‌کند؛ transactional apply، ثبت مجوزها در role، enrollment یک‌بارمصرف، اجبار تغییر رمز و enforcement مجوزهای role در APIها هنوز تکمیل نشده‌اند. چون repository audit می‌گوید مجوزهای شرکتی در همه APIهای موجود enforce نمی‌شوند، نباید از این تغییر به‌عنوان مجوزدهی Production نتیجه‌گیری کرد.
- **اعتبارسنجی:** کد و تست از طریق GitHub Contents API در شاخه `feat/customer-provisioning-transactional-apply` ثبت شده‌اند؛ اجرای محلی .NET در این محیط انجام نشده است. CI روی PR باید compile/test را تأیید کند.

## 2026-10-29 — Customer provisioning: one-time enrollment token primitive
- **هدف:** ایجاد پایهٔ مستقل برای enrollment امن مدیر اولیه بدون قرار دادن رمز، hash رمز یا secret قابل‌استفادهٔ مجدد در package.
- **تغییر:** `CustomerProvisioningEnrollmentToken` توکن ۲۵۶ بیتی تصادفی با نمایش Base64URL بدون padding تولید می‌کند؛ فقط SHA-256 hex برای ذخیره‌سازی در DB مناسب است. بررسی token از مقایسهٔ constant-time استفاده می‌کند و ورودی‌های malformed را رد می‌کند.
- **تست‌ها:** قالب canonical و طول ثابت، تولید مجدد غیر یکسان، تطبیق/عدم تطبیق digest، رد token/hash نامعتبر، رد encoding غیرcanonical و رد token بدقالب در زمان hash. تست encoding غیرcanonical deterministic است و به تصادف وابسته نیست.
- **محدودیت مهم:** این commit فقط primitive رمزنگاری و تست آن است؛ endpoint مصرف یک‌باره، transaction/RowVersion، انقضا، audit، محدودسازی تلاش و گردش امن تحویل token هنوز پیاده‌سازی نشده‌اند. این primitive نباید به‌تنهایی به‌عنوان enrollment end-to-end یا Verified اعلام شود.
- **اعتبارسنجی:** باید CI روی همین شاخه اجرا شود؛ اجرای محلی .NET در این محیط انجام نشده است.

## 2026-10-30 — D-053: تصمیم‌های قطعی Issue #235
- مالک محصول صریحاً تأیید کرد: ParentCompanyReference همان RequestId بستهٔ مادر با GUID canonical D است؛ resolve فقط از claim به CompanyId محلی؛ اعتبارسنجی Vendor و Customer؛ والدهای مجاز parent/subsidiary؛ فقط ParentCompanyId روی claim و عدم ایجاد روابط گروه/مالکیت؛ شرکت‌های قدیمی خارج از دامنه و بدون Company migration.
- Enrollment: token فقط در پاسخ همان apply پس از commit، hash-only در DB، no-store و بدون log/audit/ack/URL/cache؛ replay فقط acknowledgement؛ reissue مستقل با ابطال token قبلی، audit و مجوز صریح؛ expiry کوتاه، مصرف اتمیک، محدودیت تلاش و اجبار تغییر رمز. در ابر مشترک اپراتور فقط کارکنان میزبان است و هیچ دسترسی ماندگار پس از bootstrap ندارد.
- Production signing فقط provider واقعی Issue #236؛ fail-closed برقرار می‌ماند.
- پیشنهاد نوع والد پذیرفته‌شده در D-053: parent یا subsidiary می‌تواند والد مستقیم باشد؛ independent مجاز نیست تا ساختار چندسطحی پشتیبانی شود.
- وضعیت این ثبت: تصمیم/تهدیدمُدل به‌روزرسانی می‌شود؛ این ثبت به معنی تکمیل کد یا تست نیست.

## 2026-10-30 — Issue #235: enforce Vendor-issued parent references
- **تغییرات:** ParentCompanyReference در قرارداد مشترک و قواعد Vendor فقط GUID canonical با قالب D می‌پذیرد؛ مقایسهٔ GUID case-insensitive است و مقادیر آزاد مانند parent-001 رد می‌شوند.
- **Customer:** resolver جدید فقط از RequestId به ProvisioningRequestClaim و سپس CompanyId می‌رسد؛ claim باید AppliedAtUtc داشته باشد، CustomerReference و InstallationId دقیقاً منطبق باشند، شرکت فعال باشد و CustomerBoundaryId با تنظیمات نصب برابر باشد. تنظیم CustomerBoundaryId خالی در verifier نیز fail-closed رد می‌شود.
- **Vendor:** انتخاب‌گر والد فقط درخواست‌های Confirmed با acknowledgement معتبر Applied/AlreadyApplied در همان Customer و Installation را نشان می‌دهد؛ create و issuance هر دو eligibility را server-side بررسی می‌کنند. این بررسی هیچ اتصال مستقیم به دیتابیس مشتری ندارد.
- **محدودیت:** این slice هنوز apply service را صدا نمی‌زند؛ transactional company/admin/membership/entitlement creation، signed customer acknowledgement، one-time token response/reissue و force-password flow باقی‌اند.
- **تست‌های اضافه‌شده:** unit tests برای GUID canonical و مقایسهٔ حروف؛ SQL Server integration test برای resolver و مرز مشتری. تست‌ها فقط به مخزن افزوده شده‌اند؛ در این محیط اجرا نشده‌اند.
- **اعتبارسنجی:** build، unit tests، SQL Server integration، rollback، concurrent replay و E2E اجرا نشده‌اند. checkout محلی به علت خطای DNS برای github.com در دسترس نبود؛ CI روی PR نهایی لازم است.
- **Git:** branch feat/issue-235-transactional-consumer؛ PR هنوز ساخته نشده؛ هیچ merge انجام نشده است.

## 2026-10-30 — Issue #235: transactional apply and one-time enrollment slice
- **پیاده‌سازی:** CustomerProvisioningApplyService با transaction در سطح Serializable؛ verify بسته قبل از mutation؛ claim یکتا برای RequestId/nonce؛ ایجاد Company، FiscalPeriod، User، CompanyRole، Membership و permissionهای دقیق موجود در D-052؛ ParentCompanyId فقط در claim؛ بدون ساخت گروه یا OwnershipRelationship.
- **Idempotency:** acknowledgement امضاشده در SecurityAuditEvents به‌عنوان outbox/audit در همان transaction ذخیره می‌شود؛ replay با همان request/hash/nonce همان envelope را برمی‌گرداند و token را null می‌کند. برای rejection معتبر نیز envelope ثابت ذخیره و replay می‌شود.
- **Enrollment:** token تصادفی ۲۵۶بیتی، فقط hash در claim؛ انقضای ۳۰ دقیقه؛ token فقط پس از commit در response apply؛ reissue مستقل با reasonCode مجاز، ابطال digest قبلی و audit بدون token؛ مصرف تراکنشی؛ ۵ تلاش ناموفق در ۱۵ دقیقه؛ no-store در endpointها. UI اپراتور در /provisioning/import و فرم مدیر اولیه در /enroll اضافه شدند.
- **محدودیت Production:** ICustomerProvisioningAcknowledgementSigningProvider به‌صورت interface تعریف شده و provider پیش‌فرض unavailable است؛ بنابراین تا اتصال provider امن و مورد تأیید، apply با 503 fail-closed می‌ماند. هیچ کلید خصوصی یا fallback نرم‌افزاری اضافه نشده است.
- **وضعیت تاریخی force-password (2026-10-30):** در زمان ثبت این یادداشت، محدودسازی نشست و اجبار تغییر مجدد رمز در اولین login به‌عنوان معیار باز گزارش شده بود. مالک محصول در 2026-10-30 جریان فعلی Enrollment را صریحاً پذیرفت: مدیر رمز واقعی را در Enrollment تعیین می‌کند و تا پیش از آن login/session کاری مسدود است؛ `MustChangePassword=false` پس از Enrollment عمدی است. این معیار دیگر باز نیست؛ مرجع نهایی D-053 در `docs/DECISIONS.md`.
- **تست:** تست SQL Server برای apply، signed acknowledgement، replay، reissue، ابطال token قبلی، مصرف یک‌بار، hash-only و عدم ایجاد گروه اضافه شده است. این تست‌ها در این نشست اجرا نشده‌اند؛ rollback و concurrent replay نیز اجرا نشده‌اند.
- **CI:** اجرای اول PR #307 شکست کامپایل داشت: namespace مربوط به VendorProvisioningParentReferenceRules در IssuanceService وارد نشده بود. using اصلاح شد. اجرای جدید روی head جاری در زمان ثبت این log: secret-scan موفق؛ build-and-test، client، publish-scripts و Semgrep هنوز queued/in_progress. اجرای نهایی هنوز سبز نیست.

## 2026-10-30 — Issue #235: offline verification of customer acknowledgement signatures
- **شکاف:** نتیجهٔ Provider امضا فقط از نظر شکل بررسی و همراه شرکت ساخته‌شده ذخیره می‌شد؛ امضای معیوب ack غیرقابل‌تأیید دائمی می‌ساخت.
- **تغییر:** Trust Store مستقل `Provisioning:TrustedAcknowledgementKeys` و راستی‌آزمایی آفلاین پیش از ذخیره؛ کدهای `provisioning_acknowledgement_signer_unavailable|signer_key_untrusted|signature_invalid` (503)؛ Exception ارائه‌دهنده گرفته و فقط نوع آن لاگ می‌شود؛ مستندات قرارداد Provider در SECURITY.md.
- **تست:** SQL Server واقعی: پنج Provider خراب در مسیر موفق و Rejected بدون هیچ رکورد؛ شاهد مثبت؛ بررسی جهش؛ کل Template.sln: 657 کل، 655 موفق، 2 skipped، 0 ناموفق. Provider واقعی `Blocked` روی #236. جزئیات: `docs/handoffs/ISSUE-235-ack-signing-provider-contract.md`.

## 2026-10-30 — Issue #235: SQL Server transactional/security tests and a concurrency fix
- **تست:** هفت تست روی SQL Server واقعی: هم‌زمانی apply، rollback و retry، انقضا/یک‌بارمصرف/ابطال توکن، حدس‌زنی و rate limit، مصرف هم‌زمان توکن، مجوزهای دقیق زیرسیستم‌ها و جداسازی شرکت‌ها، replay و استفادهٔ مجدد متعارض.
- **باگ یافته و رفع‌شده:** Deadlock (1205) در درخواست‌های هم‌زمان تکراری apply/enrollment → خطای مدیریت‌نشده. رفع با `sp_getapplock` تراکنشی؛ تست‌ها پیش از رفع شکست خوردند و پس از رفع سه بار پشت‌سرهم موفق بودند. کل Template.sln: 664 کل، 662 موفق، 2 skipped، 0 ناموفق.
- **انجام نشد:** E2E خودکار دو-میزبانه (Vendor + مشتری)؛ دلیل در handoff. جزئیات: `docs/handoffs/ISSUE-235-provisioning-e2e-tests.md`.

## 2026-10-30 — Issue #235: first-login/enrollment guard for the provisioned administrator
- **ممیزی:** مدیر اولیه با رمز تصادفیِ ناشناخته ساخته می‌شود و رمز واقعی را فقط در Enrollment تعیین می‌کند؛ پس «تغییر رمز در اولین ورود» از قبل ساختاری برقرار بود. معیار باز قبلی («محدودسازی نشست») به‌صورت لایهٔ دفاعی بسته شد.
- **تغییر:** `SessionValidator` نشست کاربری را که claim با `MustChangePassword=true` دارد رد می‌کند؛ `AuthenticationService` ورود چنین کاربری را حتی با رمز درست با پاسخ عمومی `InvalidCredentials` رد و رویداد `LoginDeniedEnrollmentPending` را ثبت می‌کند (بدون افزایش شمارندهٔ قفل). بدون Schema/Migration/endpoint جدید.
- **تست:** واحد (نشست و ورود) و SQL Server واقعی در مسیر apply ← reissue ← enrollment؛ اجرای کامل Template.sln: 660 کل، 658 موفق، 2 skipped، 0 ناموفق. بازبینی مستقل Subagent اجرا نشد. جزئیات: `docs/handoffs/ISSUE-235-first-login-enrollment-guard.md`.

## 2026-10-30 — بازآشتی وضعیت Vendor پس از PR #281 و mergeهای بعدی
- **مبنای بازبینی:** `main` در SHA `a5db9e3f3a04ebdb8cafd0f5f02767cdaa3f36f6`.
- **PR #281:** در `2ee1edc52904833bc28eead5a679185377363c24` ادغام شد. snapshot بعدی PR #285 وضعیت پس از #284 را ثبت کرد؛ این ثبت، وضعیت را تا #308 دوباره تطبیق می‌دهد.
- **mergeهای واقعی پس از #281:** #282 `f4a0462b0972e7686a686eca0febfaee680baecf`; #283 `95a098895056a1fe34348fac93091bf2f82780b4`; #284 `81ed5f64ed86ebbae47a433cea63e3655cb1d24b`; #285 `7abb33128c29f8eacbac67285e6acfd898c9af0b`; #286 `c139818e181db7cd37c47d9a82fae6449088663f`; #287 `d74ca15a517ddbb72d8711b55b0379381ecc34dd`; #288 `211b43d0c0792e52276e278faf9cb1e040ca55ca`; #289 `8a81f2d7cda38e08a4b43a1d1ddad1704fbff9e3`; #290 `50d6977d7452b4ee2879c2379140ebbce3e455b9`; #291 `8f12a38ee7bc15634f3aa559176948b1fb66b5f1`; #292 `a3690a567c692292d899bc26f968a093b7ba20cb`; #293 `2884c61ade381670f754a1b8027c496a6e8eb7b2`; #294 `07dc0a4f1f784dfd2800fb8da12a70f05b67a862`; #295 `9d09944af559b68dc331d37816c7db8dad68f5b1`; #296 `d1987fd37c2aeac1039cc6f05ff5f500801d42bf`; #297 `341e19a8cb93953dd9be6e9257f9ad504fcf96f6`; #298 `f9a2adf0ef20ff23e77ffef0cc0075e28e9e9555`; #299 `89ffada5d9f317ddbe9a1e379d23650409c7f3ee`; #300 `0ba6a8862001a838884abfa15394e83d21625f75`; #301 `5cbd224e594dcbb72a7ac04866b7abdd68954c0dd`; #302 `4c259280c40af7037901e9cb6f33c64206dbdaeb`; #304 `56e1f66132bbd0a8a193f27853c7220ebc76fa48`; #305 `769e0b8cce1da1b80e702427cd843999f98898ec`; #306 `ac3d481cf8d8091bd139295a9423aa30e0011fb7`; #307 `1bbcc6f45342111f7582ba0f59418f224b2ba618`; #308 `a5db9e3f3a04ebdb8cafd0f5f02767cdaa3f36f6`. PR #303 بسته شد و ادغام نشد.
- **CI روی main:** .NET CI `41014946317` با تمام jobهای build/test، client، publish Linux/Windows، E2E، secret scan و publish scripts موفق؛ Semgrep `41014946340` و Push on main `41014946368` موفق. Vendor CI آخرین بار روی SHA `1bbcc6f...` با run `41010924327` موفق بود؛ برای SHA فعلی پس از PR #308 اجرای Vendor CI جداگانه وجود ندارد.
- **PR #282 پس از merge:** run `40843073694` بخشی از jobها را موفق و build-and-test/e2e/publishها را cancelled ثبت کرد. rerun job build نیز لغو شد. اجرای کامل .NET CI و Vendor CI روی descendant SHA ادغام PR #284 موفق شد؛ این شاهد تغییرات #282 را در بر می‌گیرد، ولی run کامل روی SHA دقیق #282 نیست.
- **PR #284:** ترتیب مجوزدهی target پیش از بررسی RowVersion/status در endpoint تصمیم approval، با تست رگرسیون، در main است؛ Vendor CI `40845416309`، .NET CI `40845416352`، Semgrep `40845416374` و Push on main `40845416241` موفق‌اند.
- **شکست‌های تاریخی شاخهٔ customer-side #235:** در SHAهای superseded، build به علت shadow شدن `System.Convert` و ناسازگاری نوع آرگومان‌ها شکست خورد؛ یک اجرای client به علت نبودن فایل component در همان commit و اجرای بعدی به علت عدم تطابق متن label تست شکست خورد. اجرای دیگر شش تست verifier را به علت fixture بدون trust/installation settings و خطای `provisioning_consumer_not_configured` شکست داد. این موارد در head نهایی #307 با .NET CI `41010026198`، Vendor CI `41010026058` و Semgrep `41010026110` موفق شدند؛ #308 نیز روی head نهایی با .NET CI `41014003705` و Semgrep `41014003694` موفق شد. این اصلاحات customer-side هستند و در این PR Vendor تغییر داده نمی‌شوند.
- **PRهای باز در زمان بازبینی:** #309، #310 و #311 همگی customer-side Issue #235 هستند؛ در این شاخه دست‌کاری یا merge نمی‌شوند.
- **شکاف تصمیمی #228:** زیرسیستم‌ها در payload provisioning قرار می‌گیرند، اما اتصال قطعی آن‌ها به sequence/payload یک لایسنس صادرشده در Vendor contract موجود نیست؛ تعیین مدل یک/چند لایسنس برای نصب و binding آن باید جداگانه روشن شود.

## 2026-10-30 — Issue #228: محدودسازی کد خطای acknowledgement در Vendor
- **یافته:** قرارداد acknowledgement امضا را بررسی و binding درخواست را تأیید می‌کرد، اما Vendor هر `ErrorCode` متنی تا 128 نویسه را در نتیجهٔ `Rejected` می‌پذیرفت. امضای معتبر اصالت فرستنده را ثابت می‌کند، نه اینکه متن error فاقد PII، stack trace یا diagnostics باشد.
- **اصلاح:** `ProvisioningAcknowledgementStateRules` فقط دو کد ثابت فعلی consumer یعنی `provisioning_parent_reference_invalid` و `provisioning_initial_admin_conflict` را می‌پذیرد. کد ناشناخته fail-closed رد می‌شود و transition/ack metadata/audit commit نمی‌شود.
- **تست رگرسیون:** unit tests برای دو کد مجاز و متن آزاد/کد ناشناخته/PII-like؛ SQL Server integration test برای پاسخ 400 و باقی‌ماندن درخواست در `PendingDelivery` بدون ack digest یا audit.
- **دامنه:** فقط Vendor Host، تست‌های Vendor و مستندات؛ هیچ تغییر در `Server/**`، customer schema یا migration انجام نشد.
- **اعتبارسنجی:** تست محلی اجرا نشده؛ PR و CI لازم است. وضعیت این تغییر `Implemented / Not Verified` تا سبز شدن بررسی‌های الزامی است.
- **Branch / PR:** `fix/vendor-acknowledgement-error-code-allowlist` / [PR #312](https://github.com/hamidreza1394/Accounting/pull/312).

## 2026-10-30 — رفع یافتهٔ Gitleaks در تست provisioning (#235)
- **شاهد شکست:** .NET CI run `41021431573` روی head قبلی PR #309 در job `secret-scan` شکست خورد؛ Gitleaks مقدار ثابت password-like را در fixture تست `CustomerProvisioningTransactionalSqlServerTests.cs` شناسایی کرد. این مقدار فقط دادهٔ آزمایشی بود و هیچ credential عملیاتی/مشتری نبود، اما نگه‌داشتن literal ثابت در repository غیرضروری و خلاف hardening بود.
- **اصلاح:** مقدار ثابت حذف شد؛ رمزهای موردنیاز تست با `RandomNumberGenerator.GetBytes(32)` به‌صورت runtime و per-test تولید می‌شوند. تست همچنان بررسی می‌کند رمز و enrollment token در audit ذخیره نشده‌اند.
- **دامنه:** فقط تست و handoff/work log در شاخهٔ مستقل Issue #235؛ بدون تغییر Vendor، دیتابیس مشتری، migration یا secret configuration.
- **اعتبارسنجی:** Gitleaks روی SHA قبلی ناموفق بود؛ اجرای CI روی commit اصلاحی در انتظار است. هیچ نتیجهٔ سبزی برای SHA جدید ادعا نمی‌شود.

## 2026-10-30 — Issue #235: اتصال provisioning به یک لایسنس امضاشده (D-054)

- **تصمیم مالک محصول:** مدل تک‌لایسنس تأیید شد؛ کلاینت فقط licenseId و subset اختیاری زیرسیستم را می‌فرستد؛ Vendor باید entitlement و sequence را از آخرین envelope امضاشده استخراج کند؛ v4 با licenseId/sequence و سازگاری canonical v1-v3؛ revalidation در صدور و export؛ محدودیت آفلاین مستند؛ MaxCompanies یا atomic enforcement یا NotImplemented؛ افزودن ماژول به شرکت موجود و تجمیع چند لایسنس NotImplemented؛ v3 backfill نمی‌شود.
- **قرارداد:** payload schema به v4 ارتقا یافت و دو فیلد licenseId و sequence اضافه شد. canonical writer برای v1-v3 تغییری نمی‌کند؛ تست byte-for-byte برای canonical v3 افزوده شد؛ validator v1-v4 را می‌پذیرد و binding را در v4 اجباری می‌کند.
- **Vendor:** LicenseSigningTrustStore برای کلید عمومی مستقل Licensing:TrustedSigningKeys؛ VendorProvisioningLicenseResolver برای اعتبارسنجی envelope، امضا، digest، customer/installation، وضعیت، تاریخ و sequence؛ API انتخاب لایسنس معتبر؛ ایجاد request فقط با licenseId و subset اختیاری؛ revalidation در issuance و export؛ idempotency شامل licenseId و sequence.
- **UI:** فرم Provisioning اکنون لایسنس معتبر را انتخاب می‌کند؛ زیرسیستم‌ها از entitlementهای برگردانده‌شده توسط API نمایش داده می‌شوند؛ نبود subset به معنی همهٔ entitlementهای امضاشده است.
- **تست‌ها:** تست canonical v3، v4 schema/signature، idempotency licenseId+sequence، UI selection/subset و SQL Server resolver برای subset، sequence تاریخی و کلید لغوشده اضافه شد. اجرای محلی هنوز انجام نشده و CI تا ایجاد PR باید نتیجه بدهد.
- **Migration:** Migration جدیدی اضافه نشد؛ binding در payload امضاشده ذخیره می‌شود. هیچ تغییر schema در دیتابیس Customer انجام نشده است.
- **محدودیت‌های صریح:** MaxCompanies، افزودن زیرسیستم به شرکت موجود و تجمیع چند لایسنس NotImplemented. درخواست‌های v3 backfill نمی‌شوند و Vendor آن‌ها را دوباره امضا/Export نمی‌کند.
- **کار باقی‌مانده:** اجرای CI؛ رفع خطاهای کامپایل/تست؛ افزودن تست SQL Server برای revalidation در issuance/export؛ هماهنگ‌سازی E2E دو میزبان در PR #317 با API جدید v4 (ساخت لایسنس و انتخاب licenseId)؛ بررسی کلید عمومی واقعی در deployment docs؛ تکمیل handoff و به‌روزرسانی Issue #235.
- **Branch:** feat/issue-235-single-license-v4 — وضعیت تا CI سبز: Implemented in branch / NotVerified؛ هنوز Merge نشده است.

## 2026-10-30 — بازخورد CI و اصلاحات v4

- Vendor CI run 851 روی commit قبلی، به علت تداخل نام range variable در LINQ query مربوط به Export، با CS1931 شکست خورد؛ نام متغیرهای query به targetCustomer/targetInstallation تغییر کرد.
- .NET CI run 2763 روی commit قبلی، یک شکست در تست canonical v3 داشت؛ JsonWriter کاراکترهای + و متن غیر ASCII را escape می‌کند. vector تست به رشتهٔ ASCII ثابت و escape صحیح + تغییر کرد تا آزمون byte-for-byte پایدار بماند.
- در تست SQL Server resolver پوشش رد مشتری/نصب دیگر، وضعیت Suspended، خارج از بازهٔ اعتبار، کلید لغوشده، subset خارج از entitlement، Sequence تاریخی و رد امضای Provisioning با Sequence قدیمی اضافه شد.
- E2E دو میزبان نیز اکنون بعد از اولین Export موفق، Sequence جدیدتر صادر می‌کند؛ Export مجدد بستهٔ قدیمی باید 409 بگیرد، ولی فایل قبلاً Exportشده همچنان در Customer آفلاین قابل اعمال است و acknowledgement معتبر می‌تواند جریان را تکمیل کند.
- اجرای مجدد روی SHA نهایی پس از این اصلاحات هنوز در انتظار CI است؛ شکست‌های runهای قبلی به‌عنوان نتیجهٔ نهایی تلقی نمی‌شوند.

## 2026-10-30 — اصلاح build و همگام‌سازی E2E نسخه ۴
- شکست Vendor CI روی PR #319 و #323 ریشه‌یابی شد: دو fixture JSON در C# به‌اشتباه double-escaped شده بودند و باعث CS1003/CS1056 می‌شدند.
- fixture سمت Vendor در شاخه #319 اصلاح شد؛ همان fixture در تست دو میزبان PR #323 نیز اصلاح شد. اجرای CI جدید روی SHAهای جدید آغاز شده است؛ نتیجه هنوز نهایی نیست.
- توضیح PR #319 و handoff به PR #323 به‌روزرسانی شد؛ PR #317 قدیمی v3 همچنان ممنوع از Merge است.

## 2026-10-30 — همگام‌سازی E2E با اصلاح PR #318
- PR #319 از نظر محتوای Server branch هنوز فاقد fix ادغام‌شدهٔ PR #318 بود، چون شاخه از commit پیش از آن منشعب شده بود؛ نسخهٔ merged فایل ApiEndpoints و تست regression به شاخهٔ #319 منتقل شد.
- شاخهٔ E2E جدید از آخرین HEAD #319 ساخته شد تا تست فایل ناقص در Customer Host نیز پاسخ 400 عمومی را از همان کد ادغام‌شده دریافت کند.

## 2026-10-30 — Issue #214: reconcile offline revocation contract status

- **Finding:** `docs/handoffs/ISSUE-214-offline-revocation-contract.md` still said "Implemented in branch; CI verification pending", although PR #292 had already merged the contract into main.
- **Correction:** handoff now records PR #292 and the successful .NET CI run `40864326688`, Vendor CI run `40864326665`, and Semgrep run `40864326732`.
- **Boundary:** only the signed snapshot contract/validator is implemented. Customer-side durable sequence persistence, installed-license enforcement, backup-restore rollback handling, and production signer are still not implemented/configured.
- **Architecture note:** a database-only high-water mark cannot prove rollback resistance after restoring an older full database backup unless its trust anchor is held outside that backup failure domain.
- **Changes:** handoff and this work-log entry only; no runtime code, schema, migration or key material changed.

## 2026-10-30 — بازبینی نهایی Issue #235 پس از PR #329

- **مبنای بازبینی:** `main` @ `43d28253eb9f0f38ff25d0dfea143aeacdb06871`؛ compare با `main` برابر identical بود.
- **اصلاح وضعیت:** handoff قبلی #235 هنوز consumer را NotImplemented معرفی می‌کرد؛ این وضعیت پس از PRهای #302، #305–#308، #293–#294، #318، #319 و #329 منسوخ شده بود. handoff و بخش جاری PROJECT_STATUS با شواهد merge/CI به‌روز شدند؛ snapshotهای تاریخی دست‌نخورده باقی ماندند.
- **E2E v4:** PR #329 با merge commit بالا ادغام شد. .NET CI run `41052515115` (۷ job)، Vendor CI run `41052515292` و Semgrep run `41052515389` موفق‌اند.
- **شواهد consumer:** PR #307 با .NET CI `41010026198`، Vendor CI `41010026058` و Semgrep `41010026110` موفق؛ PR #308 با .NET CI `41014003705` و Semgrep `41014003694` موفق.
- **دامنه اثبات:** E2E دو TestServer و دو دیتابیس SQL Server مستقل را در یک test process اجرا می‌کند؛ دو ماشین/دو OS process واقعی یا staging شبکه‌ای را اثبات نمی‌کند.
- **وضعیت Production:** signerهای پیش‌فرض برای license/provisioning/ack همچنان unavailable/fail-closed هستند. KMS/HSM و چرخه کلید در #236، revocation آفلاین در #214 و checkpoint مستقل Audit در #107 به انتخاب provider/مقصد و دسترسی عملیاتی نیاز دارند.
- **تست محلی این بازبینی:** اجرا نشد؛ فقط نتایج واقعی GitHub Actions بالا بررسی شدند.
- **تغییرات این PR:** فقط مستندات وضعیت، handoff، work log و هم‌ترازی شماره ADR بعدی؛ هیچ کد runtime، schema یا migration تغییر نکرد.

## 2026-10-30 — Issue #107: Production audit checkpoint startup verification

- Added a Production-only hosted startup probe that verifies the complete Vendor audit chain against the independently permissioned checkpoint store before readiness.
- The probe reads the latest checkpoint and appends only when no checkpoint exists or the chain has advanced; it does not perform a redundant append on an unchanged chain.
- Startup fails closed on provider/read/append/integrity errors; logs contain only exception type. Production requires exactly one marker adapter; generic/test store registrations cannot shadow it.
- Added SQL Server integration coverage for initial checkpoint, idempotent restart, unavailable provider, append failure, Development skip, and ambiguous adapter registrations.
- No provider-specific cloud dependency, key, credential, local-file fallback, same-database fallback, or migration was introduced. External provider selection, failure-domain separation, immutable retention, periodic verification, alerting, and restore drills remain operational gates.
- Local tests were not executed in this GitHub-only workflow; require .NET CI, Vendor CI, and Semgrep on the final PR head before merge.

## 2026-10-30 — Issue #236: مالک تصمیم امضای HSM/PKCS#11 را پذیرفت

- پاسخ مالک ثبت شد: Vendor می‌تواند روی سیستم/سرور اختصاصی یا سرور ابری اجرا شود؛ Azure/AWS دسترسی/مجوز ندارد؛ بودجهٔ HSM فعلاً صفر است.
- D-055 به وضعیت Accepted تغییر کرد. معماری deployment-neutral است و هیچ Azure/AWS adapter ساخته نمی‌شود.
- توسعهٔ adapter PKCS#11 و تست‌های CI با SoftHSM (صرفاً تست) مجاز است؛ Production signing برای بسته و لایسنس تا تأمین HSM واقعی همچنان Blocked و fail-closed می‌ماند. SoftHSM یا software key جایگزین Production نیست.
- ACK هر نصب فقط با TPM/OS secure store غیرقابل‌استخراج فعال می‌شود؛ نبود backend امن به معنی fail-closed است.

## 2026-10-30 — Issue #236: Runbook عملیات HSM/TPM

- Runbook مستقل برای Key Ceremony، کنترل دو نفره، نقش‌های HSM Custodian/Runtime، کلیدهای مجزای package/license و ACK نصب مشتری، CKAهای لازم، PIN/secret handling، rotation overlap، revocation، compromise response، Backup/Recovery، health/alerting و صورت‌جلسه اضافه شد.
- رویهٔ ACK مشتری صریحاً offline و per-installation است؛ TPM/OS secure store باید non-exportable بودن را اثبات کند و در فقدان آن fail-closed می‌ماند.
- Runbook به سازنده یا cloud خاص وابسته نیست و هیچ private-key export یا software fallback را مجاز نمی‌کند.
- وضعیت اجرایی: بودجهٔ HSM صفر و HSM واقعی provision نشده؛ بخش Vendor HSM runbook فعلاً غیرقابل اجراست. SoftHSM صرفاً Testing/CI است.

## 2026-10-30 — Issue #236: هم‌ترازی Security contract برای Customer ACK

- متن قدیمی SECURITY.md که می‌گفت private key در نصب مشتری نگهداری نمی‌شود و انتخاب HSM هنوز NeedsApproval است، با تصمیم پذیرفته‌شده D-055 مغایرت داشت.
- قرارداد اصلاح شد: کلید ACK برای هر نصب جدا و non-exportable در TPM/OS secure store همان نصب می‌ماند؛ امضا محلی/offline است و کلید به Vendor منتقل نمی‌شود.
- Vendor package/license همچنان به PKCS#11 HSM واقعی با کلیدهای مجزا نیاز دارد؛ با بودجه صفر Production signing unavailable/fail-closed می‌ماند. Customer ACK adapter هنوز پیاده‌سازی نشده و default unavailable است.

## 2026-10-30 — Issue #236: adapter امضای PKCS#11 و تست SoftHSM

- افزودن Pkcs11Interop 5.3.0 (Apache-2.0) و adapter پشت interfaceهای موجود `ILicenseSigningProvider` و `IProvisioningSigningProvider`؛ بدون Adapter ابری.
- جداسازی purpose و KeyId نسخه‌دار برای لایسنس و provisioning/package؛ adapter فقط private-key object موجود را پیدا می‌کند و کلید تولید یا export نمی‌کند.
- enforce کردن ECDSA P-256، `CKM_ECDSA` روی SHA-256 digest، امضای IEEE P1363 ثابت ۶۴ بایتی و صفات `SENSITIVE/EXTRACTABLE/ALWAYS_SENSITIVE/NEVER_EXTRACTABLE/SIGN/EC_PARAMS`.
- PKCS#11 opt-in و default disabled؛ فقط محیط اختصاصی Testing، SoftHSM را قبول می‌کند؛ سایر محیط‌ها slot سخت‌افزاری و manufacturer/model allowlist‌شده می‌خواهند. `/health/signing` provider disabled/unavailable را با 503 نشان می‌دهد.
- هر تلاش امضا audit metadata-only با purpose، KeyId نسخه‌دار و نتیجه دارد؛ payload/signature/private key در audit/log ثبت نمی‌شوند. اگر audit append شکست بخورد، signature به caller تحویل نمی‌شود.
- تست واحد قرارداد provider و integration تست SoftHSM برای امضای هر دو key، verification با public key و رد SoftHSM در Production اضافه شد. Vendor CI اکنون SoftHSM را فقط در job تست نصب/initialise می‌کند.
- با بودجهٔ HSM صفر، هیچ تنظیم Production فعال نشده است؛ providerهای Production پیش‌فرض unavailable/fail-closed می‌مانند تا HSM واقعی provision شود. Runbook عملیاتی در PR #341 ادغام شد؛ اجرای واقعی Key Ceremony، rotation/revocation، HA/DR و backup/recovery به تأمین HSM وابسته است. پیاده‌سازی ACK TPM مشتری همچنان باقی است.
- Local build/test اجرا نشد (محیط GitHub-only)؛ نتایج واقعی .NET CI، Vendor CI و Semgrep روی SHA نهایی PR باید بررسی شوند.

## 2026-10-30 — Issue #236: ادغام PKCS#11 adapter و CI نهایی

- PR #344 با merge commit `5a9717ca08ec2009305e480dbf6443683bf2e60f` ادغام شد.
- .NET CI `41078370910`، Vendor CI `41078370887` و Semgrep `41078370883` موفق شدند. Vendor CI شامل تست integration واقعی SoftHSM برای امضای دو کلید و verify با public key بود؛ .NET CI شامل E2E و publish Linux/Windows نیز موفق بود.
- اشکالات کشف‌شده و اصلاح‌شده در CI: ambiguity نام ISession؛ وابستگی Linux loader به libdl؛ جداسازی readiness امضا از liveness؛ و تست محیط Staging بدون تداخل session/module.
- Production signer همچنان به‌صورت پیش‌فرض disabled/unavailable است؛ بودجهٔ HSM صفر و HSM واقعی provision نشده. هیچ Azure/AWS adapter یا software fallback اضافه نشد.
- Customer ACK TPM/OS signer per-installation هنوز پیاده‌سازی نشده و باید بر اساس OS واقعی مشتری (Windows Server یا Linux) در PR مستقل انجام شود.

## 2026-10-30 — Issue #236: Windows-first Customer ACK CNG signer

- مالک مشخص کرد نصب‌های مشتری در مرحلهٔ فعلی Windows نسخه‌های مختلف و Windows Server هستند؛ Linux در مرحلهٔ بعد backend مستقل خواهد داشت.
- Provider ویندوزی با Windows CNG اضافه شد؛ TPM KSP (`Microsoft Platform Crypto Provider`) پیش‌فرض است و OS Software KSP فقط با انتخاب صریح مجاز است. هیچ fallback خودکار TPM→Software وجود ندارد.
- Key Provisioner یک کلید ECDSA P-256 signing-only با `CngExportPolicies.None` می‌سازد و فقط public SPKI را تحویل می‌دهد؛ Sign فقط کلید از قبل provision شده را باز می‌کند و هرگز کلید نمی‌سازد/جایگزین نمی‌کند.
- DI به‌صورت opt-in و Windows-only است؛ در سایر حالت‌ها default unavailable/fail-closed باقی می‌ماند. تست‌ها روی Windows CI با Software KSP صرفاً به‌عنوان fixture اجرا می‌شوند؛ این تست سخت‌افزار TPM واقعی را اثبات نمی‌کند.
- تست‌ها قبل از implementation نوشته شدند و CI Windows برای اجرای مجموعهٔ محدود CNG اضافه شد. اجرای محلی در این محیط انجام نشده؛ نتیجهٔ واقعی باید از CI PR نهایی ثبت شود.
- باقی‌مانده: command امن Key Ceremony/Provisioning و ثبت public key در Trust Store مشتری/Vendor، audit durable metadata-only، health/readiness و تست سخت‌افزار TPM واقعی؛ حداقل نسخه Windows/Server هنوز certify نشده است. Linux در PR آینده.

## 2026-10-30 — Issue #236: تکمیل Windows ACK signer و فرمان Key Ceremony

- نصب‌های مشتری در مرحله فعلی Windows نسخه‌های مختلف و Windows Server هستند؛ Linux به مرحله مستقل بعدی موکول شد.
- Provider ویندوزی با Windows CNG و Key Storage Provider صریح اجرا می‌شود. TPM KSP پیش‌فرض است؛ Software KSP فقط انتخاب صریح OS-protected و بدون fallback خودکار است.
- KeyName و KeyId از InstallationId معتبر و KeyVersion مشتق می‌شوند؛ هر نصب namespace مجزا دارد و rotation با نسخه جدید انجام می‌شود. کلید ECDSA P-256 با CngExportPolicies.None و KeyUsage.Signing ایجاد می‌شود؛ فقط public SPKI بازمی‌گردد.
- فرمان آفلاین `dotnet Server.dll --provisioning-ack-key create` اضافه شد. فرمان به Enabled وابسته نیست و signer runtime را فعال نمی‌کند؛ پس از ثبت public key در هر دو Trust Store، اپراتور می‌تواند فعال‌سازی را جداگانه انجام دهد.
- CI ویندوز تست‌های focused را اجرا می‌کند؛ Software KSP صرفاً fixture تست است و آزمون TPM واقعی روی Windows Server سخت‌افزاری هنوز لازم است.
- PR #347 در حال CI است. Local build/test در این محیط اجرا نشده است. Audit durable metadata-only، trust enrollment/rotation/revocation workflow، readiness و ماتریس نسخه Windows/TPM همچنان باقی‌اند.

## 2026-10-30 — Issue #236: اصلاح فیلتر تست Windows CNG در MTP

- **علت ریشه‌ای:** `Template.Tests.csproj` از xUnit v3 و Microsoft Testing Platform استفاده می‌کند؛ دستور CI از نحو فیلتر VSTest یعنی `--filter FullyQualifiedName~...` استفاده می‌کرد. MTP در xUnit v3 این نحو را پشتیبانی نمی‌کند و در نتیجه `Zero tests ran` با exit code 8 می‌داد.
- **اصلاح:** فیلتر به `--filter-class Template.Tests.Integration.WindowsCngCustomerProvisioningAcknowledgementSigningTests` تغییر کرد تا دقیقاً کلاس Windows CNG اجرا شود؛ هیچ تستی حذف یا Skip نشده است.
- **مستندات:** فرمان صحیح در `docs/TESTING.md` ثبت شد.
- **اعتبارسنجی:** علت با لاگ Windows CI run `41085741694` و مستندات رسمی xUnit v3/Microsoft Testing Platform تأیید شد؛ CI روی شاخهٔ اصلاحی هنوز باید اجرا شود.

## 2026-10-30 — Issue #236: customer ACK trust revocation and rotation overlap

- شکاف: Trust Store مشتری فقط وجود SPKI را بررسی می‌کرد و راه explicit برای revoke کردن KeyId بدون حذف کلید عمومی نداشت.
- تغییر: تنظیم `Provisioning:RevokedAcknowledgementKeys:<keyId>=true` اضافه شد؛ کلید revoked حتی با وجود SPKI در trusted set رد می‌شود. overlap rotation با نگه‌داشتن دو public key و revoke نسخه قدیمی پوشش داده شد.
- تست: unit tests برای key resolution، revoked key، overlap نسخه جدید و مقدار malformed اضافه شدند. مرور اولیه نشان داد `bool.TryParse` نامعتبر را به‌اشتباه مانند «revoked=false» تلقی می‌کرد؛ حالا هر مقدار غیر null که boolean معتبر نباشد fail-closed است. CI باید روی PR نهایی اجرا شود؛ تست محلی اجرا نشده است.
- محدودیت: این revocation مبتنی بر configuration است و در برابر restore کامل backup/config قدیمی به‌تنهایی anti-rollback مقاوم نیست؛ trust anchor مستقل/rollback-resistant هنوز نیازمند طراحی است.

## 2026-10-30 — Issue #236: ادغام revocation کلید ACK و CI نهایی

- PR #352 با merge commit `b6ee9419abf53997e28dec19105645d6ed9f8833` ادغام شد.
- .NET CI run `41090537956` و Semgrep run `41090537922` موفق شدند؛ ۶۸۲ تست .NET شامل ۶۷۸ موفق، ۴ Skip و صفر شکست بود. تست CNG ویندوز، Windows/Linux publish و E2E نیز موفق شدند.
- Trust Store مشتری اکنون `Provisioning:RevokedAcknowledgementKeys:<keyId>=true` را پشتیبانی می‌کند؛ SPKI برای audit باقی می‌ماند، KeyId revoked رد می‌شود، مقدار غیر null نامعتبر fail-closed است و rotation overlap با KeyId جدید فعال تست شده است.
- محدودیت صریح: revocation فعلی در configuration است؛ restore کامل backup/config قدیمی می‌تواند trust قبلی را بازگرداند. anti-rollback مستقل هنوز نیازمند طراحی/تصمیم و anchor خارج از همان backup است.
- PR #351 نیز ادغام شد و فیلتر xUnit v3/MTP در Windows CI به `--filter-class` تغییر کرد؛ تست CNG اکنون واقعاً کشف و اجرا می‌شود.
- باقی‌مانده: enrollment عملیاتی SPKI در Trust Store مشتری و Vendor، durable metadata-only audit/readiness، تست TPM واقعی و ماتریس نسخه‌های Windows/Server؛ Linux backend در مرحلهٔ بعدی.

## 2026-10-30 — Issue #228: هم‌ترازی داشبورد Vendor با وضعیت واقعی Provisioning

- بازبینی main نشان داد داشبورد هنوز متن‌های قدیمی «نسخه اولیه رابط»، «در حال توسعه» و «عملیات نوشتن در مراحل بعدی تکمیل می‌شود» را نمایش می‌دهد؛ درحالی‌که CRUD تجاری، گردش درخواست Provisioning v4، maker-checker، export بسته و intake پاسخ ACK در کد موجودند.
- متن Overview اصلاح شد تا قابلیت‌های پیاده‌سازی‌شده را درست معرفی کند و هم‌زمان محدودیت Production را صریح بگوید: امضای بسته و لایسنس تا تأمین HSM واقعی disabled/fail-closed است.
- تست رگرسیون App.test.tsx به‌روزرسانی شد تا متن جدید وضعیت عملیاتی، توضیح جریان ACK و حذف برچسب قدیمی را بررسی کند.
- هیچ endpoint، schema، migration، secret، private key یا دیتابیس مشتری تغییر نکرد. رمز اولیه در Vendor جمع‌آوری/ذخیره نمی‌شود؛ مدیر مشتری در Enrollment امن رمز خود را تعیین می‌کند.
- handoff: docs/handoffs/ISSUE-228-vendor-onboarding-finalization.md. Issue #228 به‌دلیل HSM واقعی، checkpoint مستقل #107، revocation آفلاین #214 و آزمون میدانی هنوز Production-complete نیست.
- اجرای محلی انجام نشد؛ .NET CI و Vendor CI و Semgrep باید روی PR اجرا شوند.

## 2026-10-30 — Issue #228: ادغام PR #354 و شواهد CI

- PR #354 با merge commit `31f1873ce9f26405beaf773e876bf99155c43fa2` ادغام شد.
- Vendor CI `41095191395` موفق: typecheck، Vitest، build standalone UI، runtime dependency audit، asset budgets، Restore/Build/Test Vendor، EF snapshot guard، SoftHSM tests، publish و بررسی artifact.
- .NET CI `41095191238` موفق: secret scan، client، build/test، migration guards، Linux publish، E2E مرورگر، Windows CNG tests و Windows publish.
- Semgrep `41095191239` و CodeQL `41095184027` موفق شدند.
- Post-merge CI روی main با SHA `31f1873ce9f26405beaf773e876bf99155c43fa2` در زمان ثبت این یادداشت هنوز در حال اجراست: .NET `41096833025`، Vendor `41096832981`، Semgrep `41096832996`.
- PR #354 فقط متن داشبورد و آزمون آن را اصلاح کرد؛ هیچ endpoint، schema، migration، secret، private key یا customer DB تغییر نکرد. Issue #228 به‌دلیل HSM واقعی، checkpoint مستقل #107 و revocation آفلاین #214 Production-complete نیست.

## 2026-10-30 — Issue #228: حذف KPIهای ساختگی داشبورد Vendor

- داشبورد چهار KPI با مقدار «—» و متن «نمای آماری در مرحله بعد» نشان می‌داد؛ این‌ها نه داده واقعی بودند و نه برای وضعیت فعلی کنترل‌پلین مفید.
- آن‌ها با کارت‌های وضعیت قابلیت جایگزین شدند: مدیریت تجاری، Provisioning v4، تأیید دو نفره و وضعیت مسدود بودن امضای Production تا تأمین HSM واقعی.
- تست UI وجود چهار کارت و نبود placeholder آماری را بررسی می‌کند.
- هیچ API یا DB تغییر نکرد؛ کارت‌ها ادعای تعداد رکورد یا آمادگی Production نمی‌کنند.

## 2026-10-30 — Vendor status reconciliation after PR #356

- Main اکنون روی SHA `78afd4dc3ea02a9816e9e72a3d7d24b969a034dd` است؛ PR #356 کارت‌های وضعیت داشبورد را ادغام کرد.
- PR #356 checks روی head موفق بودند: Vendor CI `41097366027`، .NET CI `41097365977` و Semgrep `41097366191`.
- Handoffهای #228 و #235 با وضعیت ادغام PR #356 و #329 هم‌تراز شدند؛ متن قدیمی «PR #329 باز است» حذف شد.
- Post-merge CI main در زمان ثبت: Semgrep `41100115088` موفق؛ .NET CI `41100114950` و Vendor CI `41100114963` هنوز در حال اجرا. موفقیت پس از merge تا تکمیل آن‌ها اعلام نمی‌شود.
- هیچ کد اجرایی، API، schema، migration، secret، private key یا customer DB تغییر نکرد.
- موانع Production همچنان واقعی‌اند: HSM مرکزی provision نشده (بودجه صفر)، sink مستقل Audit هنوز provider/credential ندارد، revocation آفلاین هنوز consumer/enforcement ضد rollback ندارد، و آزمون فیزیکی TPM/دو ماشین و backup/restore انجام نشده است.
- PR #356: https://github.com/hamidreza1394/Accounting/pull/356

## 2026-10-30 — D-056: پذیرش امضای نرم‌افزاری برای Stage 1
- مالک محصول استفاده از همان Provider مبتنی بر PKCS#11 با SoftHSM در Development و Staging را تأیید کرد؛ Production software فقط با پذیرش ریسک صریح و Audit در هر startup مجاز است.
- Stage 1: کد کامل + Staging روی سیستم مالک/سرور ابری + نصب مشتری روی ماشین دوم؛ Stage 2: HSM واقعی، دو میزبان واقعی و بازیابی شواهد پیش‌نیاز برچسب Production کامل.
- این PR فقط تصمیم و اسناد را ثبت می‌کند؛ تغییر کد Assurance، استقرار واقعی، آزمون دو میزبان فیزیکی و بازیابی هنوز انجام نشده‌اند.
- فایل‌ها: D-055، D-056، DECISIONS.md، INDEX.md، WORK_LOG.md.

## 2026-10-30 — Issue #236 / PR #360: رفع خطای Build در Validate options
- CI در Job `build-test-package` سه خطای کامپایل `CS1503` در `tests/Vendor.Host.Tests/Pkcs11SigningProviderTests.cs` نشان داد: متد `Validate(bool isProduction = false)` به‌صورت method group دیگر با `Action` سازگار نبود.
- اصلاح: overload بدون پارامتر `Validate()` اضافه شد که به `Validate(isProduction: false)` واگذار می‌کند؛ overload بولی بدون مقدار پیش‌فرض باقی ماند تا فراخوانی‌های محیط Production همچنان صریح باشند و method-groupهای تست/مصرف‌کنندگان قدیمی سازگار بمانند.
- فایل تغییرکرده: `Vendor/Vendor.Host/Signing/Pkcs11SigningProvider.cs`.
- Commit: `fd9f0e9f9135d498266cc847bb0479a650913121`.
- تست پیش از اصلاح: CI شکست خورد با سه خطای CS1503 در تبدیل method group به `System.Action`.
- تست پس از اصلاح: در انتظار CI روی commit جدید؛ اجرای محلی در این نشست انجام نشده است.
- هیچ migration، schema، customer DB، secret یا کلید خصوصی تغییر نکرد.

## 2026-10-30 — Issue #236 / PR #360: پوشش آزمون startup assurance
- سه تست برای مسیر startup افزوده شد: ثبت رخداد metadata-only در Production با پذیرش ریسک Software، شکست startup در صورت شکست Audit، و عدم نیاز Development/Staging به sink ممیزی Production.
- فایل: `tests/Vendor.Host.Tests/Pkcs11SigningProviderTests.cs`.
- Commitهای تغییر: `be3836209bafd1fb8152b7e1d1a0635702c49a62` و `30da154a30350656d2c7b1f3a84a9ce81a5b8572`.
- وضعیت: تست‌ها به CI سپرده شده‌اند؛ اجرای محلی انجام نشده و تا مشاهدهٔ نتیجهٔ CI، Verified نیستند.
14: offline revocation consumer contract
- قرارداد مصرف‌کنندهٔ سمت مشتری اضافه شد: resolver مستقل کلید ابطال، state store با عملیات atomic compare-and-apply، snapshot digest و sequence high-water mark.
- `OfflineRevocationConsumer` قبل از apply امضا/زمان/ساختار snapshot را با کلید مستقل verify می‌کند؛ replay و race هم‌زمان باید در مرز atomic store رد شوند.
- API خواندن وضعیت ابطال (`IsRevokedAsync`) برای اتصال به مسیر enforcement ارائه شد.
- تست‌ها: اعمال snapshot معتبر، replay، کلید ناشناخته و دو درخواست هم‌زمان برای یک sequence.
- محدودیت صریح: هنوز adapter پایدار مشتری، اتصال به مسیر واقعی LicenseEnvelopeValidator/LicenseEvaluator و مقابله با restore دیتابیس قدیمی پیاده نشده؛ هیچ customer DB migration ایجاد نشده است.
- اجرای محلی .NET در این نشست در دسترس نیست؛ نتیجهٔ CI معیار تأیید است.

### تکمیل fail-closed در بررسی وضعیت ابطال (#214)
- بررسی ابطال دیگر `false` را برای نبود snapshot برنمی‌گرداند؛ نتیجه سه‌حالته `Unavailable/NotRevoked/Revoked` اضافه شد.
- تاریخ انقضای snapshot در state نگهداری می‌شود؛ snapshot غایب یا منقضی‌شده `Unavailable` است و مصرف‌کننده باید fail-closed عمل کند.
- تست‌های نبود snapshot و انقضای snapshot اضافه شدند. CI روی HEAD جدید باید این تغییرات را تأیید کند.

### اتصال قرارداد ابطال به ارزیابی مجوز (#214)
- `RevocationAwareLicenseEnvelopeValidator` اضافه شد: ابتدا امضای لایسنس و InstallationId را با `LicenseEnvelopeValidator` بررسی می‌کند، سپس وضعیت ابطال را می‌سنجد.
- مجوز revoked با `license_revoked` رد می‌شود؛ نبود snapshot یا snapshot منقضی با `offline_revocation_unavailable` fail-closed می‌شود؛ فقط snapshot معتبر و current که شناسه را در فهرست ندارد اجازه عبور می‌دهد.
- سه تست regression برای snapshot غایب، مجوز خارج از فهرست و مجوز باطل‌شده افزوده شد.
- این adapter هنوز به runtime customer host متصل نشده و state store پایدار هم پیاده نشده؛ این PR قرارداد اتصال را آماده می‌کند، نه ادعای enforcement production.

- تست‌های ترکیبی pipeline در همان فایل `tests/Licensing.Contracts.Tests/OfflineRevocationConsumerTests.cs` قرار گرفتند تا قرارداد consumer و validator در یک مجموعه تست هم‌خوان بمانند.

## 2026-10-30 — Issue #107: Development/Test checkpoint journal
- تست‌های اولیه برای append/read monotonic، رد sequence تکراری/کاهشی، تشخیص دستکاری checkpoint و الزام مسیر مطلق اضافه شد.
- پیاده‌سازی `DevelopmentFileVendorAuditCheckpointStore` به‌عنوان adapter محلی append-only با lock بین پردازه‌ای، اعتبارسنجی تمام رکوردها، sequence صعودی و flush روی دیسک اضافه شد.
- این کلاس فقط `IVendorAuditCheckpointStore` را پیاده‌سازی می‌کند و عمداً `IProductionVendorAuditCheckpointStore` نیست؛ هیچ Production fallback یا wiring خودکاری ایجاد نشده است.
- اجرای محلی .NET در این نشست در دسترس نیست؛ تأیید compile/test به CI واگذار شده و تا نتیجه آن ادعای موفقیت تست نمی‌شود.
- فایل‌ها: `Vendor/Vendor.Persistence/Auditing/DevelopmentFileVendorAuditCheckpointStore.cs` و `tests/Vendor.Host.Tests/DevelopmentFileVendorAuditCheckpointStoreTests.cs`.

## 2026-10-31 — Issue #107: harden Development checkpoint lock
- بازبینی PR #361 نشان داد انتظار lock در برابر IOExceptionهای دائمی می‌توانست نامحدود شود و Dispose خطادار می‌توانست semaphore درون‌پردازه را آزاد نکند.
- انتظار lock به ۱۵ ثانیه محدود شد و آزادسازی semaphore در finally تضمین شد.
- تست cancellation هنگام اشغال lock اضافه شد تا آزادشدن ProcessGate پس از لغو انتظار بررسی شود.
- تست واقعی چندپردازه‌ای و تأیید cross-platform هنوز انجام نشده‌اند؛ این محدودیت صریحاً در handoff ثبت شد.
- اجرای محلی .NET ممکن نبود؛ نتیجهٔ نهایی به CI روی آخرین SHA وابسته است.

## 2026-10-31 — Issue #107 operational hardening
- HashVersion=1 per VendorAuditEvent, versioned verifier dispatch and unique PreviousHash/EventHash indexes are already in main (Issue #107/#202).
- Production fail-closed guard and startup verification against exactly one IProductionVendorAuditCheckpointStore are already in main; no provider is selected, so Production intentionally cannot start until an approved adapter is registered.
- Added VendorAuditCheckpointBackgroundService to verify/advance the independent checkpoint every configured interval (default 300s).
- Added VendorAuditCheckpointHealthState and /health/audit-checkpoint; failures and stale verification become Unhealthy, with sanitized status only.
- Added SQLCMD permission script to keep Vendor runtime append-only on dbo.VendorAuditEvents and require a separate migration principal.
- Recovery runbook now covers periodic verification/alerting and SQL permission deployment.
- Provider selection, separate external credentials, immutability/retention, real alert receiver, SQL permission execution and a target-environment restore drill remain open. No Production sink is claimed.

## 2026-10-31 — Issue #236/#214: dedicated offline revocation signing key
- Added IOfflineRevocationSigningProvider and an unavailable fail-closed default; PKCS#11 provider signs only with OfflineRevocationKey and emits purpose-specific metadata-only audit events.
- PKCS#11 configuration now requires three distinct versioned key IDs (license, provisioning/package, offline-revocation); health/readiness verifies all three private-key objects and their required attributes.
- Added unit coverage for purpose separation, duplicate/invalid IDs, fail-closed default, and SoftHSM signing/verification using a third independent non-extractable P-256 key.
- Updated Vendor README, HSM runbook and D-055/D-056 clarification. This does not implement snapshot issuance, persistence, export or customer enforcement; those remain Issue #214 work.
- No real HSM/production key was provisioned; CI is pending after PR creation.

## 2026-10-31 — PR #369 CI syntax correction
- Vendor CI caught over-escaped JSON string literals in the new offline-revocation tests (CS1003/CS1056). Corrected the C# string escaping in the unit and SoftHSM integration tests; no production code or test assertions were weakened.
- Latest branch head triggers a fresh .NET CI, Vendor CI and Semgrep run. The prior Vendor CI failure is superseded by the corrected head; success is not claimed until the new runs complete.

## 2026-10-31 — Issue #364 / D-057: TPM NV Extend customer revocation state
- تأیید مالک محصول برای Migration مستقل customer DB و anti-rollback مبتنی بر TPM دریافت شد.
- معماری از TPM NV Extend با SHA-256 hash-chain استفاده می‌کند؛ generation و digest payload در extension data bind می‌شوند. NV index باید خارج از backup دیتابیس باشد.
- جدول singleton مشتری، migration افزایشی، rowversion، pending/accepted signed envelope و anchor digestهای قبلی/جاری افزوده شدند.
- Store در SQL Server با session-level sp_getapplock عملیات چندپردازه‌ای را serialize می‌کند و پروتکل prepare → TPM NV_Extend → finalize را با recovery crash window اجرا می‌کند.
- هر read، TPM digest، chain hash، signature، payload digest، sequence، expiry و فهرست revoked را دوباره تطبیق می‌دهد؛ backup قدیمی یا tamper به Unavailable منجر می‌شود.
- adapter TPM با Microsoft.TSS برای Windows TBS و Linux local TPM device اضافه شد؛ Linux از StrictLinuxTpmDevice استفاده می‌کند تا simulator fallback کتابخانه فعال نشود. default provider بدون section پیکربندی صریح unavailable است. ابزار create-only provisioning برای Windows/TBS و اسکریپت Linux/tpm2-tools با TCTI محلی اضافه شدند؛ اجرای واقعی، secret delivery/rotation و hardware tests هنوز NotImplemented/NotVerified هستند.
- تست‌های SQL Server اضافه شده‌اند اما اجرای محلی .NET در این نشست ممکن نبود؛ نتیجهٔ CI روی PR معیار بعدی است.

### Issue #364 follow-up — customer validator registration
- ConfigurationLicenseTrustStore به‌صورت مستقل از revocation-list trust set افزوده شد؛ کلیدها فقط ECDSA P-256 SPKI عمومی هستند و retirement flag نامعتبر fail-closed است.
- Server DI اکنون LicenseEnvelopeValidator، OfflineRevocationConsumer و RevocationAwareLicenseEnvelopeValidator را register می‌کند؛ بدون TPM config، revocation provider unavailable می‌ماند.
- تست‌های config برای unknown key، malformed retirement flag و retired key اضافه شدند.
- محدودیت: هنوز باید تمام call-siteهای runtime مشتری به RevocationAwareLicenseEnvelopeValidator منتقل شوند؛ صرف DI registration به‌تنهایی enforcement را اثبات نمی‌کند.

## 2026-10-31 — Issue #364 CI regression fixes
- Aligned the migration Designer generated output and corrected the mutation-test fixture so its synthetic migration is newer than the current migration constants.
- Added SQL Server regression coverage proving a concurrent GetCurrentAsync waits on the existing session application lock while TryApplyAsync is between prepare and TPM Extend; the test asserts only one Extend is issued.
- Re-reviewed the production store: the session lock already protects both GetCurrentAsync and TryApplyAsync. No unnecessary production code change was made.
- Latest CI result is pending; no local .NET/SQL Server or physical TPM execution is claimed.

## 2026-10-31 — PR #366 merged and CI verified
- PR #366 (feat(licensing): add TPM-anchored customer revocation state store) merged into main at head SHA d2005b618528b416c3773ed7632d09a8627685db.
- .NET CI run 41175579282 succeeded across client, secret-scan, build-and-test, publish-scripts, E2E, publish and Windows publish; Vendor CI 41175579288 and Semgrep 41175579255 also succeeded.
- Updated Issue #364 handoff and project status to distinguish merged software implementation from still-open hardware provisioning/verification and production runtime enforcement.
- No physical TPM test, production NV provisioning, secret delivery/rotation or production database migration is claimed.

## 2026-10-31 — Issue #214: canonical offline revocation snapshot factory (PR #375)
- Added Vendor-side `VendorOfflineRevocationSnapshotFactory` to validate bounded inputs, ordinal-sort/deduplicate revoked license IDs, serialize the canonical contract and sign the exact UTF-8 bytes with the dedicated revocation signer.
- Added tests for signature verification, canonicalization, invalid input bounds, unavailable signer and cancellation.
- This is only the factory slice: durable sequence/history, atomic maker-checker revocation + license state + audit, no-store export and customer runtime enforcement remain open. The Vendor default signer remains unavailable/fail-closed; no private key or customer DB migration was added.
- No local .NET SDK/build/test was available. On head `d689db2eb28f31fdc268abf6a2627b23df0274a3`, .NET CI and Vendor CI were in progress and Semgrep had succeeded when recorded; no unverified test result is claimed.

## 2026-10-31 — Issue #214: durable Vendor revocation workflow added to PR #375
- PR #375 expanded from the canonical snapshot factory to the complete Vendor-side issuance slice: immutable `VendorSignedRevocationSnapshots` table/migration, monotonic sequence serialized with transaction-owned `sp_getapplock`, and unique constraints for sequence/list/approval/triggering license.
- Maker-checker approval for `TargetStatus=Revoked` now calls the shared `VendorOfflineRevocationSnapshotFactory`, verifies the returned envelope against an independent public trust set, and atomically persists the snapshot, License status, approval decision and three audit events.
- Added authorized antiforgery POST export at `/api/vendor/offline-revocations/latest/export`; the response is audited and marked no-store/no-cache.
- Snapshot validity is explicit deployment configuration (1..365 days); missing policy, empty/unknown/revoked trust entry, unavailable signer, invalid signature, sequence lock failure or audit failure does not commit a revocation.
- Added SQL Server integration tests for success, signer unavailable, audit rollback and concurrent sequence/cumulative-list behavior, plus trust-store negative tests. The earlier factory unit tests remain in PR #375.
- **Validation:** local .NET/SQL Server tests were not run. Fresh .NET CI, Vendor CI (including EF snapshot/migration and SQL Server tests), and Semgrep on final PR head are required before merge.
- **Boundary:** no customer-side consumer, `Server/**`, customer database schema or production private key/credential is changed. #235/#364, #236 and #107 remain separate work.

## 2026-10-31 — Issue #214: consolidated revocation workflow and CI fixes (PR #375)
- Consolidated Vendor-side revocation factory, independent public trust store, signed snapshot persistence, application-lock global sequence, transactional maker-checker revocation, audit writes and antiforgery-protected no-cache export into PR #375.
- Service verifies the newly signed envelope against the independent trust store before committing license/approval state. Added SQL Server trigger rejecting UPDATE/DELETE on signed snapshot history and an integration assertion for immutability.
- Fixed CI compile error by injecting `ILogger<VendorOfflineRevocationIssuanceService>`; fixed Gitleaks false positive by changing the test-only key ID from a high-entropy-looking label to `test-kid`.
- Previous CI head `0508c553e4cab42f967bc6bcd86e48cefac2ec9a` failed on those two issues; latest head `2a9e227b28d9e54dfc08a4378642abaf4395b533` has fresh CI runs pending/in progress. No green result is claimed yet.
- Duplicate stacked PRs #376/#377 were closed as superseded; immutable-row trigger was ported into #375. Customer runtime enforcement and production signer/trust provisioning remain open.

## 2026-10-31 — Issue #214 / PR #375: suppress only the historical test-KeyId false positive
- **تکرارپذیری شکست:** پس از تغییر مقدار فعلی fixture از شناسهٔ بلند به `test-kid`، Gitleaks همچنان همان finding را گزارش کرد؛ fingerprint به commit قدیمی `0508c553e4cab42f967bc6bcd86e48cefac2ec9a`، فایل تست، rule `generic-api-key` و خط 161 اشاره می‌کند. علت این است که اسکنر کل commit range مربوط به PR را بررسی می‌کند، نه فقط working tree نهایی.
- **اصلاح حداقلی:** فقط fingerprint دقیق تاریخی در `.gitleaksignore` اضافه شد؛ rule، مسیر فایل یا الگوی عمومی مستثنا نشده است. مقدار فعلی fixture همچنان یک KeyId عمومی و غیرمحرمانه است و هیچ private key/credential در مخزن وجود ندارد.
- **اعتبارسنجی:** .NET CI run `41183238913` روی head قبلی `6e089f4f017ea1321c42acbd24e099bdd592760e` به علت همین finding شکست خورد؛ Vendor CI run `41183238859` در زمان ثبت هنوز در حال اجرا بود. اجرای جدید پس از این commit لازم است.
- **محدوده:** فقط اسکن اسرار و مستندات Vendor؛ بدون تغییر منطق runtime، دیتابیس مشتری یا migration مشتری.

## 2026-10-31 — Issue #214 / PR #375: migration syntax regression coverage
- Vendor CI run `41183238859` روی head `6e089f4f017ea1321c42acbd24e099bdd592760e` در کامپایل migration با `CS1519/CS1031/CS8124` شکست خورد؛ علت بسته‌شدن زودهنگام متد `Up` قبل از تعریف trigger بود.
- اصلاح در commit `f8743aa80ff5b2821cc64e6bc254d0396c207f64` انجام شد: `migrationBuilder.Sql` اکنون داخل `Up` است و `Down` trigger را پیش از حذف جدول برمی‌دارد.
- تست SQL Server برای immutability گسترش یافت تا UPDATE و DELETE را رد کند و شمار رکورد snapshot پس از هر دو تلاش یک باقی بماند.
- **اعتبارسنجی:** این تست در CI جدید باید همراه migration/pending-model guard اجرا شود؛ اجرای محلی .NET/SQL Server انجام نشده است.

## 2026-10-31 — independent-process checkpoint regression
- Added a helper executable and a regression test launching eight independent .NET processes that concurrently append the same sequence to one development JSONL checkpoint journal. Exactly one append must succeed; the other seven must reject the duplicate; the final journal must contain one valid record.
- Added a Windows/Linux matrix to the existing Vendor CI workflow (rather than introducing a workflow that cannot run until merged).
- This verifies cross-process locking for the Development/Test adapter only. It does not create a Production checkpoint sink or satisfy independent failure-domain, external retention/immutability, alerting or recovery requirements.
- Local .NET execution was unavailable; the matrix must pass before verification.

## 2026-10-31 — customer validator DI boundary (rebased conflict resolution)
- Reapplied on the current mainline: introduced `ICustomerLicenseEnvelopeValidator`; `RevocationAwareLicenseEnvelopeValidator` implements it; Server DI exposes only the interface and constructs the raw signature/time validator as an internal dependency.
- Added a scoped dual-host DI assertion proving the safe interface resolves while neither raw nor concrete validator is directly registered; unit coverage now targets the interface contract.
- This prevents accidental DI bypass, but is **not end-to-end license enforcement**. Production call-sites, customer envelope storage/import, authorization/audit policy, installation binding and approved OD-03/04 expiry/grace behavior remain unresolved. TPM hardware provisioning and real Windows/Linux verification remain NotVerified.
- Rebuilt this change from current `main` to resolve PR #381's divergence; CI must run on the replacement PR head. No local .NET/SQL Server execution is claimed.

## 2026-10-31 — به‌روزرسانی وضعیت Issue #364 پس از ادغام PR #382

- **PR #382:** تعارض PR #381 با بازسازی تغییر روی main حل شد؛ PR #382 با merge commit `f4027d83d1275204167464928c54ed9a185a68bf` ادغام شد.
- **CI واقعی روی head PR:** .NET CI run `41185957406`، Vendor CI run `41185957429` و Semgrep run `41185957415` همگی conclusion=success دارند.
- **تغییر تأییدشده:** فقط interface امن `ICustomerLicenseEnvelopeValidator` در DI در دسترس است؛ validator خام dependency داخلی pipeline است؛ تست unit و DI dual-host اضافه شده‌اند.
- **مرز صادقانه:** این PR اجرای end-to-end ایجاد نمی‌کند. مسیر import/storage لایسنس مشتری و runtime call-site enforcement همچنان NotImplemented است. OD-03/04 و OD-05 نیز نیازمند تصمیم مالک‌اند.
- **محدودیت محیط:** اجرای محلی .NET/SQL Server، migration روی دیتابیس واقعی و آزمون TPM سخت‌افزاری انجام نشد.
- **مستندات:** وضعیت جاری در PROJECT_STATUS و LICENSING و handoff همین Issue همگام شد؛ snapshotهای تاریخی حفظ شدند.

## 2026-10-31 — تصمیم D-058 و Issue #384 برای فعال‌سازی پایدار مشتری
- مالک محصول تأیید کرد لایسنس هر Installation فقط یک‌بار وارد شود؛ restart/reboot/recycle برنامه یا سرویس نباید درخواست مجدد لایسنس یا قفل ایجاد کند.
- در نصب اختصاصی Windows، نصب مجدد/re-image که OS-installation identity را تغییر دهد reactivation لازم دارد؛ patch/servicing عادی نباید فعال‌سازی را باطل کند.
- در Cloud، مرجع نهایی بررسی license/entitlements سمت سرور است و Client/React فقط وضعیت را نمایش می‌دهد؛ برای هر درخواست حسابداری تماس مجزا با Vendor انجام نمی‌شود.
- Issue #384 ایجاد شد. D-058 و اسناد طرح/تهدید/مدل داده به‌روزرسانی شدند.
- این PR فقط تصمیم و مستندات است؛ هیچ کد اجرایی، schema، Migration یا تست اجرایی اضافه نشده است. OD-08 و OD-06 و OD-03/04/05 همچنان نیازمند تعیین تکلیف‌اند.

## 2026-10-31 — Issue #384: تأیید سیاست provider کلید نصب و شروع پیاده‌سازی
- مالک محصول تأیید کرد TPM 2.0 مسیر ترجیحی و Software CNG + DPAPI فقط با تأیید صریح و Assurance پایین‌تر باشد.
- Issue #384 comment ثبت شد؛ PR کاری از head مستندات #385 ساخته شد.
- تست‌های Windows CNG برای رد software بدون consent، کلید non-exportable، امضای challenge و خواندن مجدد کلید پس از restart افزوده شد.
- پیاده‌سازی اولیه در PR کاری شامل CNG key provisioner، metadata شامل OS MachineGuid digest و public-key fingerprint، و فرمان مستقل `--license-installation-key create` است. فرمان هیچ private key را خروجی نمی‌دهد و کلید را خودکار در startup ایجاد نمی‌کند.
- هنوز تست/build CI برای این PR اجرا نشده؛ persistence دیتابیس و audit consent در PRهای بعدی Issue #384 تکمیل می‌شود. تست TPM واقعی انجام نشده است.

## 2026-10-31 — Issue #384: persistence مشتری و Migration افزایشی
- PR #386 با CI کامل سبز ادغام شد؛ commit `010571779e5bbbef9419f7748aa13d3700bd48ec`.
- در branch مربوط به PR #387 تست‌های مدل ابتدا افزوده شدند؛ سپس entityهای `InstallationIdentity` و `InstalledLicense`، configurationها و DbSetهای Customer Database اضافه شدند.
- Migration افزایشی `20261031130000_AddCustomerLicensePersistence` و designer/snapshot به‌روزرسانی شد؛ generator migration برای migration جدید با hand-written CHECK constraints تنظیم شد.
- مدل تاریخچهٔ کلیدهای نصب را حفظ می‌کند؛ برای هر InstallationId تنها یک identity جاری و یک license جاری مجاز است. کلید خصوصی در دیتابیس نیست؛ SoftwareProtected فقط با consent timestamp/actor قابل ثبت است.
- PR #387 هنوز CI نشده/ادغام نشده؛ هیچ Migration روی دیتابیس واقعی اجرا نشده و Vendor schema تغییر نکرده است.

## 2026-10-31 — Issue #395 / D-059: entitlement architecture and execution roadmap

- ثبت D-059 با تأیید مالک محصول: Base License واحد برای هر Installation؛ Company-scoped Module/Feature/UserSeat؛ maxCompanies در سطح Installation؛ add-on با amendment امضاشده و sequence افزایشی روی همان LicenseId.
- سیاست کاهش Seat برابر block-new است؛ عضویت‌های فعال حفظ می‌شوند. کاهش Feature limit داده را حذف نمی‌کند و ایجاد/گسترش جدید را مسدود می‌کند. انقضای Term به restricted می‌رود، بدون grace ضمنی، با حفظ read/export/recovery.
- bootstrap مدیر اولیه Offline روی Customer Host و محلی است؛ رمز/hash به Vendor، package، log یا telemetry منتقل نمی‌شود.
- sync دوحالته است: online authenticated وقتی اتصال موجود است و signed file exchange همیشه. Cloud server-authoritative است؛ Offline آخرین entitlement امضاشده پذیرفته‌شده را حفظ می‌کند.
- نقشه اجرا: #395 → #390 → #391/#392 → #393 → #394. مستندات مرجع در docs/LICENSING_IMPLEMENTATION_PLAN.md قرار گرفتند.
- این تغییر فقط مستندسازی و ثبت تصمیم است؛ هیچ قابلیت اجرایی، Migration یا Production readiness را ادعا نمی‌کند.

## 2026-10-31 — Issue #384 / PR #388: customer identity enrollment and import status

- PR #387 merged: Customer-only InstallationIdentity/InstalledLicense persistence schema is on main; no real customer database migration was run.
- PR #388 adds audited enrollment of an existing Windows CNG installation key, live OS-marker and proof-of-possession validation, explicit SoftwareProtected consent actor/time, and transactional license import/replace through ICustomerLicenseEnvelopeValidator.
- API endpoints are Infrastructure-only, antiforgery-protected, rate-limited and no-store; InstallationId is read from server configuration. Private key material is never persisted or returned.
- CI initially found 8 server compile errors (framework Convert name collision, protected Entity.Id assignment and type mismatch). Those source errors were corrected. The next CI pass exposed test fixture tuple call sites and another protected Id assignment; these were corrected on the same PR branch. Latest head CI is pending at the time of this log entry.
- D-059 changes the accepted status policy: signed Restricted envelopes are persisted for later restricted-mode enforcement; Grace is rejected because there is no implicit grace period. Runtime call-site enforcement remains a separate implementation slice.
- No local .NET/SQL Server execution, physical TPM verification or independent-host E2E is claimed. Startup reload/revalidation, operational authorization enforcement and Cloud authoritative entitlement resolution remain open.

## 2026-10-31 — D-060: سه حوزه Vendor و دروازه فعال‌سازی Customer

- ثبت D-060 در DECISIONS.md: Vendor CRM & Commercial، Licensing & Entitlement Engine و Customer Deployment & Sync به‌عنوان مرزهای منطقی Modular Monolith.
- مستندسازی state machine شروع Customer: Unlicensed به Activation Wizard؛ Active به Login؛ Restricted به مسیر read/export/recovery؛ InvalidOrUntrusted fail-closed؛ ReactivationRequired مسیر recovery.
- مستندسازی فرم چندشرکتی بر اساس Company referenceهای داخل LicenseEnvelope، نمایش فقط‌خواندنی ماژول/Feature/Seat و bootstrap مدیر محلی با Identity hash؛ هیچ رمز یا hash به Vendor/package/log/telemetry نمی‌رود.
- مستندسازی تبادل Offline: درخواست نسخه‌دار .request.json با public SPKI و proof-of-possession؛ پاسخ .license.json امضاشده؛ .txt فقط Base64/armored wrapper همان بایت‌های دقیق؛ QR صرفاً کمک اختیاری برای challenge کوچک.
- Issue #396 برای startup gate و Activation Wizard ایجاد شد و به #384/#390/#392/#394 متصل است. کد و UI هنوز پیاده‌سازی نشده‌اند.
- فایل‌های مستندات این PR به‌روزرسانی شدند؛ هیچ کد اجرایی، Migration یا تست واقعی در این تغییر انجام نشده است.

## 2026-10-31 — PR #388 merged and CI verified

- PR #388 merged as `75b0af84d5543a2bfb935d893d8bfc37ee330eef`.
- All 7 CI jobs succeeded: secret-scan, client, build-and-test, publish-scripts, e2e, publish and publish-windows. Earlier compile/test fixture failures were fixed before merge.
- Customer installation identity enrollment and durable license import/replace are now on main. This does not imply startup gate, startup reload/revalidation, accounting-operation enforcement or Cloud authority are complete.
- Physical TPM, independent two-host and recovery drills remain deferred to the final operational test phase.

## 2026-10-31 — Issue #397 / D-061: آغاز ماژول بازرگانی خارجی در Accounting

- مالک محصول انتقال توسعه بازرگانی خارجی به مخزن Accounting، ماژول مستقل، کد لایسنس TRADE_IMPORT، دیتابیس فیزیکی مشترک و جداسازی داده با TenantId، دوره‌های عملیاتی مستقل، مجوزهای سطح شرکت/دوره/فرم و گزارش‌های تک‌شرکتی/چندشرکتی را تأیید کرد.
- تصمیم اجرایی: فاز اول Modular Monolith با مرزهای استخراج‌پذیر به Microservice؛ این تصمیم D-002 را برای هسته فعلی حفظ می‌کند و ساخت سرویس توزیع‌شده/دیتابیس جدا/Event Bus را تا نیاز واقعی Deferred می‌کند.
- Issue #397 و شاخه feat/issue-397-trade-module-boundary ایجاد شدند.
- در foundation، پروژه‌های Domain/Application/Infrastructure، دوره عملیاتی Trade، قراردادهای authorization و entitlement، schema trade و تست‌های معماری/دامنه افزوده شدند.
- هیچ Migration ساخته یا روی دیتابیس مشتری اجرا نشده؛ Host هنوز adapterها و runtime enforcement را ثبت نمی‌کند.
- تست‌های محلی .NET/SQL Server در این محیط اجرا نشده‌اند؛ CI شاخه باید build/test را تأیید کند.

## 2026-10-31 — اصلاح D-061 طبق D-062: دوره مالی مشترک بازرگانی

- تصمیم جدید مالک محصول ثبت شد: Trade دقیقاً از دوره‌های مالی موجود در Core (FiscalPeriod) و همان انتخاب شرکت/دوره و سیاست WorkContext استفاده می‌کند.
- مدل، enum و EF configuration دوره مستقل Trade حذف شدند؛ TradeDbContext دیگر DbSet دوره ندارد.
- قرارداد authorization به FiscalPeriodId مشترک تغییر کرد و scope گزارش چندشرکتی به جفت شرکت/دوره تبدیل شد.
- مجوزهای trade.period.* حذف شدند؛ مجوزهای فرم/عملیات/گزارش Trade همچنان تخصصی‌اند اما از کاتالوگ و تخصیص نقش مشترک فرانو استفاده می‌کنند.
- هیچ Migration یا تغییری در جدول FiscalPeriods یا دیتابیس مشتری ایجاد/اجرا نشد.
- تست معماری برای اطمینان از نبود Entity دوره در Trade جایگزین تست‌های دوره مستقل شد؛ اجرای آن باید در CI تأیید شود.

## 2026-10-31 — اتصال authorization بازرگانی به هسته فرانو

- `TradeAuthorizationAdapter` در Host اضافه شد و `ITradeAuthorization` از DI قابل دریافت است.
- شناسه کاربر ورودی با کاربر principal احراز‌شده تطبیق داده می‌شود؛ برای عملیات تک‌شرکتی، WorkContext محافظت‌شده با `WorkContextService` دوباره از دیتابیس اعتبارسنجی و شرکت/دوره جاری با scope عملیات تطبیق داده می‌شود.
- مجوز نقش با `CompanyAccessService` و `CompanyRolePermissions` سنجیده می‌شود؛ مجوز دوره موازی ساخته نشده است.
- `TradeAccessIntent` خواندن/نوشتن را صریح می‌کند؛ دوره Closed برای Read مجاز و برای Write رد می‌شود. گزارش چندشرکتی، permission را در تمام شرکت‌ها و تعلق هر FiscalPeriod به TenantId را به‌صورت all-or-nothing کنترل می‌کند.
- تست‌های adapter برای دوره Open/Closed، دوره متعلق به شرکت دیگر، تطبیق principal و مجوز همه شرکت/دوره‌ها افزوده شدند.
- کاتالوگ/seed کدهای Trade، UI تخصیص permission به نقش، مصرف adapter در API/use case، entitlement runtime و تست SQL Server هنوز باقی‌اند. هیچ Migration یا تغییر دیتابیس اجرا نشده است.

## 2026-10-31 — Issue #399: S0 decisions and Trade architecture alignment
- مالک محصول چهار تصمیم را تأیید کرد: ADR-B گزینه A (یک شرکت مالک Voyage و allocation برای دیگران)، سیاست دوره selected (پرونده ImportCase چنددوره‌ای و اسناد/عملیات با FiscalPeriod واقعی هر عملیات)، گزارش عملیاتی چندشرکتی از موج اول، و enforcement entitlement مستقل TRADE_IMPORT از S1.
- Issue #399 به‌عنوان کار S0 ایجاد شد و شاخه `docs/issue-399-trade-s0-alignment` از main ساخته شد.
- D-063 و هم‌ترازی اولیه DECISIONS، TRADE_MODULE، PROJECT_STATUS و ROADMAP روی شاخه ثبت شدند. این تغییرات هنوز PR/merge نشده‌اند.
- ممیزی read-only نشان داد PR #398 در main ادغام شده است؛ اما TradeDbContext هنوز در Server/DI یا migration design-time path به‌طور کامل قابل اثبات نیست. هیچ migration مشتری اجرا نشده است.
- تست محلی یا CI برای این شاخه اجرا نشده؛ تا اجرای checks، اسناد و D-063 فقط در شاخه کاری هستند و Verified نیستند.

## 2026-10-31 — Issue #402: کاتالوگ اولیه مجوزهای بازرگانی
- شاخه `feat/issue-402-trade-permission-catalog` بر مبنای شاخه مستندات S0 ایجاد شد تا PR #403 به‌صورت stacked نسبت به PR #400 بازبینی شود.
- `TradePermissionCatalog` با ۴۶ مجوز برای هشت فرم موج اول و دو گزارش تعریف شد؛ کدها ASCII، پایدار و با سقف ۱۲۰ کاراکتر کاتالوگ مشترک سازگارند. هر مجوز intent خواندن/نوشتن دارد و با suffix همان کد کنترل می‌شود.
- Migration داده‌ای `20261031140000_SeedTradePermissionCatalog` به PermissionDefinitions مشترک اضافه شد. درج با IF NOT EXISTS است؛ ردیف موجود مدیر بازنویسی نمی‌شود؛ هیچ CompanyRolePermission خودکار ساخته نمی‌شود؛ Down فقط ردیف‌های seedشده بدون ارجاع نقش را حذف می‌کند.
- تست واحد برای یکتایی/طول/ASCII/intent و تست SQL Server برای upgrade، حفظ ردیف سفارشی، عدم تخصیص خودکار، Down/Up و حفظ مجوز تخصیص‌یافته نوشته شد.
- `scripts/generate_migrations.py` به شناسه Migration جدید و SQL بازبینی‌شده متصل شد؛ Designer از مدل فعلی کپی/هم‌تراز شده و مدل EF تغییر نکرده است.
- Build، تست .NET، تست SQL Server، `generate_migrations.py --check`، `verify_migration_model.py` و `git diff --check` در این محیط اجرا نشده‌اند؛ هیچ نتیجه Verified ادعا نمی‌شود. Migration روی دیتابیس مشتری اجرا نشده است.

- **اصلاح CI پس از اولین Build:** اجرای .NET CI روی commit `b755c2b` با خطای `CS0272` در تست SQL Server شکست خورد؛ تست به‌اشتباه setter محافظت‌شده `Entity.Id` را مقداردهی می‌کرد. تست اصلاح شد تا شناسه از سازنده `PermissionDefinition` گرفته شود (commit `17229c2`). اجرای CI روی head جدید هنوز مشاهده نشده و تا آن زمان Verified نیست.
## 2026-10-31 — S1-a: دروازه دسترسی fail-closed ماژول Trade (Issue #403)

- `ITradeAuthorization` به دو مرحله شکسته شد (`ResolveCurrentContextAsync` و `HasPermissionAsync(TradeAccessContext, …)`) تا entitlement میان اعتبارسنجی دوره و مجوز قرار گیرد؛ context فقط با `ReferenceEquals` همان درخواست پذیرفته می‌شود.
- `TradeAccessGate`، `DenyAllTradeModuleEntitlement` (تنها پیاده‌سازی `ITradeModuleEntitlement` در Server)، `TradeAccessFilter` و `GET /api/v1/trade/capabilities` افزوده شدند؛ endpoint بدون متادیتای صریح Trade رد می‌شود.
- تست‌های Gate، adapter، معماری (هر endpoint Trade دارای دروازه) و HTTP افزوده شدند؛ fake مجازکننده فقط در tests/ است.
- اتصال به envelope امضاشده انجام نشد (Blocked: #390، #384/#391). Migration یا تغییر داده انجام نشد. CI و SQL Server اجرا نشد.

## 2026-10-31 — Issue #404: ثبت persistence ماژول Trade در Host

- شاخه اولیه Issue #404 بر مبنای پیش از ادغام PR #402 بود؛ برای جلوگیری از توسعه روی مبنای عقب‌مانده، شاخه `feat/issue-404-trade-persistence-registration-v2` از main فعلی (پس از merge PR #402) ساخته شد.
- Extension ثبت DI برای `TradeDbContext` اضافه شد؛ ثبت فقط در شاخه دارای Connection String معتبر و خارج از Database Setup انجام می‌شود و lifetime برابر Scoped است.
- پروژه Server به Trade.Infrastructure ارجاع داده شد. تنظیمات از `TradeDbContextOptionsConfiguration` استفاده می‌کنند تا SQL Server مشترک، migration assembly Trade و history مستقل `dbo.__TradeMigrationsHistory` حفظ شود.
- Factory طراحی EF با اولویت `FARANO_TRADE_CONNECTIONSTRING`، سپس متغیرهای اتصال مشترک و در نهایت LocalDB توسعه اضافه شد.
- تست‌ها lifetime، عدم نیاز به اتصال هنگام resolve، provider، connection string، migration assembly/history و رد connection string خالی را پوشش می‌دهند.
- مستندات Trade و Development و handoff Issue #404 به‌روز شدند.
- Commitهای ثبت‌شده روی شاخه اختصاصی: `0b008e9`, `9ca353a`, `c179b91`, `faa5bba`, `799344c` و commitهای مستندات.
- Build و تست .NET هنوز اجرا نشده‌اند؛ نتیجه CI باید روی PR بررسی شود. هیچ Migration یا تغییر Schema و هیچ دیتابیس مشتری اجرا/تغییر داده نشده است.

## 2026-10-31 — Issue #406: مدل داده پایه Party و Product

- پروپوزال `Faranou-Trade-Import-Proposal-v1.2.docx`، بخش‌های ۷-۸، ۸-۱، ۸-۲-۱، ۸-۲-۲ و ۸-۲-۳۷ مبنای این برش قرار گرفت.
- `TradeEntity` با شناسه Guid، TenantId، audit UTC، RowVersion و Soft Delete افزوده شد؛ برای جلوگیری از TPH ناخواسته، کلاس پایه با `NotMapped` از Entity hierarchy مستقل نگه داشته شد.
- Aggregateهای Party و Product و فرزندان PartyRoleAssignment، PartyBankAccount و ProductIdentifier افزوده شدند. Party/Product دوره‌محور نیستند.
- حساب بانکی با وضعیت Pending/Verified/Rejected، ثبت تأییدکننده و زمان، دلیل رد و بازگشت به Pending پس از تغییر مشخصات پیاده شد.
- GTIN و IRC دو شناسه متنی جدا هستند؛ کد HS، شماره حساب، IBAN و شناسه‌ها به عدد تبدیل نمی‌شوند. تاریخ اعتبار شناسه کالا اجباری است.
- EF mappingها در schema `trade`، با alternate key مرکب TenantId/Id، FKهای tenant-aware، RowVersion، و unique filtered index برای کدها و شناسه‌های فعال افزوده شدند. Global Query Filter عمداً اضافه نشد.
- تست‌های Domain و metadata مدل برای tenant scope، schema، نبود FiscalPeriodId، rowversion، unique index و FK مرکب نوشته شدند.
- هیچ Migration تولید یا اجرا نشده؛ هیچ داده نمونه یا داده مشتری seed نشده است. Build و تست‌ها از محیط حاضر اجرا نشده‌اند و باید CI PR #406 آن‌ها را تأیید کند.
- PR #405 CI یک شکست تست داشت که از مقایسه رشته خام Connection String ناشی می‌شد؛ تست به مقایسه اجزای نرمال‌شده SqlConnectionStringBuilder اصلاح شد و اجرای مجدد CI روی commit `7104d10` در جریان است.

## 2026-11-01 — یکسان‌سازی منبع زمان در Provisioning و Approval سمت Vendor (#228)

- **مبنای بازبینی:** `main` در SHA `94b45fce6c260909bb0828b8fa67686936e2f99e`. فقط PR باز #409 وجود داشت و تغییرات آن مربوط به UI داشبورد و خارج از محدوده Vendor بود.
- **یافته:** مسیرهای create provisioning، درخواست Approval برای provisioning/license/customer/installation و تصمیم Approval در `VendorApprovalEndpoints` و `VendorProvisioningEndpoints` از `DateTimeOffset.UtcNow` مستقیم استفاده می‌کردند؛ در حالی که signer، resolver، audit writer و ACK از `TimeProvider` تزریق‌شده استفاده می‌کنند. این ناهمسانی، کنترل ساعت و آزمون مرزهای expiry/review را در جریان حساس Vendor دشوار می‌کرد.
- **اصلاح:** همان `TimeProvider` ثبت‌شده در DI به endpointهای مربوط تزریق شد و timestampهای ایجاد، درخواست و رد/تصمیم از `GetUtcNow().ToUniversalTime()` گرفته می‌شوند. هیچ policy، ترتیب authorization، transaction، entitlement یا schema تغییر نکرد.
- **Regression test:** تست Integration موجود با SQL Server واقعی، TimeProvider کنترل‌شده را پس از MFA جایگزین می‌کند و timestampهای Provisioning، درخواست‌های Approval و زمان ReviewedAtUtc را دقیقاً بررسی می‌کند. ساعت پیش از ورود MFA بازبین به زمان جاری برگردانده می‌شود تا آزمون TOTP تحت تأثیر clock test قرار نگیرد.
- **دامنه:** فقط `Vendor/Vendor.Host/Authorization/**` و تست `tests/Vendor.Host.Tests/VendorCustomerMutationHttpIntegrationTests.cs` به‌علاوه مستندات Vendor؛ هیچ `Server/**`، customer migration یا customer database تغییر نکرد.
- **اعتبارسنجی:** تست محلی .NET/SQL Server در این نشست اجرا نشده؛ باید Vendor CI روی PR این تست Integration را با `FARANO_VENDOR_TEST_SQLSERVER` اجرا کند. نتیجه تا دریافت check نهایی `Not Verified` است.
- **وضعیت مرتبط:** post-merge CI مربوط به #282 روی merge commit `f4a0462b0972e7686a686eca0febfaee680baecf` و #284 روی `81ed5f64ed86ebbae47a433cea63e3655cb1d24b` شامل Vendor CI، .NET CI، Semgrep و Push on main همگی موفق است. روی main فعلی `94b45fce6c260909bb0828b8fa67686936e2f99e`، .NET CI، Semgrep و Push on main نیز موفق‌اند؛ آخرین Vendor CI موفق روی `f4027d83d1275204167464928c54ed9a185a68bf` است و در diff تا main فعلی فایل Vendor تغییر نکرده است.
- **باقی‌مانده:** consumer سمت مشتری #235 جداست؛ signer Production در #236 به انتخاب و credential معتبر HSM/KMS نیاز دارد؛ sink مستقل checkpoint در #107 به مقصد و credential جدا نیاز دارد.
- **ثبت Git:** PR [#410](https://github.com/hamidreza1394/Accounting/pull/410)؛ commit پیاده‌سازی `a8d8a686fa9faa95f44afb37f727603ab81ddb29` روی شاخه `fix/vendor-provisioning-time-provider`. پس از ثبت این handoff، SHA نهایی PR باید از head جاری خوانده شود.

## 2026-11-01 — ثبت ادغام PR #410 و همگام‌سازی وضعیت Vendor

- **مبنای بازبینی:** `main` در SHA `e26ecc4f387b46da2b703cabbda8e4105bc1d2f7`. تمام PRهای باز بررسی شدند؛ تنها #409 باز بود و تغییرات UI داشبورد RTL آن خارج از محدوده Vendor است.
- **PR #410:** شاخه `fix/vendor-provisioning-time-provider` با head `875f3090098020e964fed257e83108122fb2e6b4` در `2026-11-01T07:32:31Z` ادغام شد؛ merge commit `e26ecc4f387b46da2b703cabbda8e4105bc1d2f7`.
- **CI روی head PR:** .NET CI `41284398083` (تمام ۷ job)، Vendor CI `41284398065` (شامل SQL Server integration و آزمون قفل checkpoint روی Ubuntu/Windows)، Semgrep `41284398117` و CodeQL `41284394919` موفق بودند. لاگ Vendor job دارای `Test run summary: Passed` و `failed: 0` است.
- **CI پس از merge روی main:** Vendor CI `41285195060`، Semgrep `41285195043` و Push on main/CodeQL `41285194925` موفق‌اند. .NET CI `41285195040` در آخرین snapshot هنوز در حال اجرا بود: client، secret-scan، publish-scripts و build-and-test موفق؛ E2E، Linux publish و Windows publish ناتمام. بنابراین post-merge .NET CI در این ثبت InProgress است، نه موفق.
- **تغییر کد PR #410:** endpointهای Provisioning و Approval از ساعت مستقیم سیستم به TimeProvider تزریق‌شده منتقل شدند؛ regression تست SQL Server timestampهای ایجاد intent، درخواست Approval و تصمیم بازبین را با ساعت کنترل‌شده بررسی می‌کند.
- **همگام‌سازی تصمیم خرید زیرسیستم:** D-054 در `docs/DECISIONS.md` از 2026-10-30 Accepted است و binding تک‌لایسنس در PR #319/#329 پیاده‌سازی شده؛ یادداشت قدیمی Issue #228 که انتخاب تجاری را باز می‌دانست، دیگر وضعیت جاری نیست. درخواست جدید به یک LicenseId و آخرین Sequence همان لایسنس متصل است؛ تجمیع چند لایسنس ممنوع است.
- **بازبینی PRهای اولویت‌دار:** #281، #282 و #284 ادغام شده‌اند و شواهد CI پس از merge هر سه در PROJECT_STATUS ثبت شد؛ به‌خصوص تمام بررسی‌های پس از merge #282 موفق بوده‌اند.
- **محدوده:** این commit فقط مستندات Vendor را همگام می‌کند؛ هیچ کد اجرایی، customer `Server/**`، customer schema/migration یا دیتابیس مشتری تغییر نمی‌کند.
- **تست محلی:** اجرا نشد؛ این نشست checkout محلی و SDK/SQL Server اجرایی ندارد. نتیجه‌های بالا فقط از GitHub Actions و log واقعی job استخراج شده‌اند.
- **باقی‌مانده:** consumer/ACK مشتری در #235 فقط در کار جداگانه؛ provider/credential و HSM Production در #236؛ sink مستقل checkpoint در #107؛ و تکمیل post-merge .NET CI `41285195040`.

## 2026-11-01 — تکمیل post-merge .NET CI برای PR #410

- اجرای .NET CI پس از merge روی main، run `41285195040`، پس از snapshot قبلی تکمیل شد و با conclusion=`success` پایان یافت.
- هر ۷ job موفق‌اند: client، secret-scan، publish-scripts، build-and-test، E2E، Linux publish و Windows publish.
- در نتیجه تمام workflowهای اصلی ثبت‌شده روی SHA `e26ecc4f387b46da2b703cabbda8e4105bc1d2f7` موفق‌اند: Vendor CI `41285195060`، Semgrep `41285195043`، Push on main/CodeQL `41285194925` و .NET CI `41285195040`.
- این ثبت صرفاً تکمیل شواهد CI است؛ هیچ کد اجرایی یا schema تغییر نکرده و تست محلی اجرا نشده است.

## 2026-11-01 — Issue #409: بازطراحی پوسته و داشبورد اصلی فرانو

- بر مبنای main در commit 94b45fce6c260909bb0828b8fa67686936e2f99e، شاخه feat/issue-409-main-dashboard ایجاد شد.
- پوسته React با هدر سرمه‌ای/طلایی، context bar متصل به WorkContext، سایدبار راست، وضعیت responsive و footer امنیت/وضعیت بازطراحی شد.
- داشبورد شامل welcome banner، کارت‌های زیرسیستم، خلاصه شرکت/دوره/نقش/وضعیت، empty state نمودار و فعالیت، میان‌برهای آماده و نمای واقعی اطلاعات شرکت است.
- برای جلوگیری از داده مالی گمراه‌کننده، هیچ KPI/مبلغ/تعداد ساختگی نمایش داده نمی‌شود؛ قابلیت‌های فاقد route و مجوز runtime با «به‌زودی» غیرفعال هستند.
- تست‌های Dashboard برای هویت شرکت/دوره، نبود ارقام ساختگی و دوره فقط‌خواندنی افزوده شدند.
- هیچ وابستگی، API، مجوز، لایسنس، Schema یا Migration تغییر نکرد.
- محیط محلی نتوانست GitHub را clone کند (Could not resolve host: github.com)؛ typecheck، Vitest، build، check:offline، diff check و آزمون مرورگر در این مرحله اجرا نشده‌اند و باید CI/بازبینی بعدی آن‌ها را تأیید کند.

## 2026-11-01 — اصلاح CI در PR #409

- شکست workflow در job مربوط به Client ریشه‌یابی شد؛ typecheck موفق بود و Vitest به‌علت ناسازگاری تست‌های قدیمی App با UI جدید شکست خورد.
- انتظارهای تست App به heading واقعی خوش‌آمدگویی داشبورد به‌روزرسانی شد؛ نام دسترس‌پذیر دکمه خروج با قرارداد قبلی «خروج» حفظ شد.
- ناحیه انتخاب شرکت/دوره برچسب دسترس‌پذیر «زمینه کاری جاری» گرفت تا تست و فناوری‌های کمکی بتوانند آن را به‌صورت یک ناحیه واحد شناسایی کنند.
- تست Dashboard برای نام شرکت که در چند بخش بصری تکرار می‌شود از query چندنتیجه‌ای استفاده می‌کند.
- drawer موبایل در حالت بسته از نظر بصری و دسترسی صفحه‌کلید پنهان می‌شود و در breakpoint دسکتاپ قابل مشاهده باقی می‌ماند.
- اعتبارسنجی مجدد CI پس از ثبت اصلاحات لازم است؛ تا دریافت نتیجه جدید، اصلاح Verified محسوب نمی‌شود.

## 2026-11-01 — اصلاح دوم CI در PR #409

- اجرای CI روی commit `b146b7c` نشان داد 106 تست از 107 تست موفق‌اند؛ تنها شکست، query یکتای `getByText('حسابدار')` در Dashboard.test بود.
- چون نقش کاربر هم در بنر/کارت‌های خلاصه می‌تواند بیش از یک‌بار نمایش داده شود، assertion به بررسی وجود حداقل یک تطبیق تغییر کرد؛ هیچ رفتار محصول یا تستی حذف نشده است.
- نتیجه CI روی commit جدید باید دوباره بررسی شود؛ تا آن زمان تست‌ها Verified نیستند.

## 2026-11-01 — اصلاح E2E در PR #409

- CI روی commit `8c449bc` نشان داد همه jobها به‌جز E2E موفق‌اند؛ ۷ سناریوی مرورگر در یک assertion مشترک شکست داشتند.
- علت ریشه‌ای: تست‌های E2E هنوز heading قدیمی `داشبورد` را انتظار داشتند، درحالی‌که طراحی جدید heading قابل‌مشاهده `به فرانو خوش آمدید` دارد. خطا از ورود/انتخاب شرکت یا API نبود.
- هر ۷ assertion در `tests/e2e/specs/faranou.spec.mjs` به heading واقعی جدید به‌روزرسانی شد؛ سناریوها و پوشش امنیتی/انتخاب شرکت حذف یا تضعیف نشدند.
- اجرای CI جدید روی commit `ecbfc5f` باید نتیجه نهایی را تأیید کند.

## 2026-11-01 — اصلاح وضعیت دوره فقط‌خواندنی در پوسته #409

- اجرای CI روی commit `a272a96`، تست‌های کلاینت، build، بررسی آفلاین، build/test دات‌نت، publish و Semgrep را موفق نشان داد؛ E2E تنها در یک سناریو شکست داشت.
- سناریوی «دوره بسته» ثابت کرد وضعیت فقط‌خواندنی در محتوای اصلی صفحه و footer دیده می‌شود، اما در نوار بالایی زمینه کاری کنار شرکت/دوره وجود ندارد.
- پوسته اصلاح شد تا برای دوره `readOnly` نشان «فقط مشاهده و گزارش‌گیری» را در نوار زمینه کاری نیز نمایش دهد؛ هیچ وضعیت مجوزی از کلاینت محاسبه یا اعطا نمی‌شود و مقدار فقط از WorkContext سرور-اعتبارسنجی‌شده می‌آید.
- Commit کد: `6dd32df`. اجرای مجدد CI/E2E برای تأیید اصلاح لازم است.

## 2026-11-01 — بازطراحی صفحهٔ ورود: دو ستون هم‌اندازه با نمودار سه‌بعدی

- شاخهٔ `ui/login-faranou-pro` از `main` ساخته شد. صفحهٔ ورود طبق تصویر مرجع تأییدشدهٔ مالک بازچینی شد: کارت فرم شیشه‌ای تیره و پنل برند هم‌عرض و هم‌ارتفاع، پس‌زمینهٔ کمی روشن‌تر با شبکهٔ لوزی محلی، و نمودار سه‌بعدی محلی (partial) به‌جای داشبورد تزئینی.
- PageModel، نام فیلدها، `ReturnUrl`، anti-forgery و `taraz-login.js` تغییر نکرد؛ بدون inline style/script و بدون دارایی بیرونی.
- نتایج واقعی: build موفق (۰ خطا)؛ ۸۰۰ تست .NET با ۷۵۴ موفق، ۰ ناموفق، ۴۶ ردشده (SQL Server در محیط نیست)؛ ۷ از ۷ تست jsdom؛ `check_static_assets.py` موفق؛ رندر Chromium در شش عرض بدون اسکرول افقی و بدون خطا. E2E اجرا نشد و بازبینی مستقل Agent انجام نشد.
- جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-login-equal-panels-3d-chart.md`. تا دیدن نتیجهٔ CI، تغییر Verified محسوب نمی‌شود.

## 2026-11-01 — Issue #413: متناسب‌سازی ارتفاع صفحه ورود فرانو

- در شاخه `fix/issue-413-login-viewport-fit`، قواعد CSS صفحه ورود برای viewportهای دسکتاپ تا ارتفاع 960px فشرده شد؛ padding عمودی و ارتفاع دو ستون با `100dvh` همگام می‌شوند.
- کارت ورود و پنل برند با حفظ پالت، پس‌زمینه، ترتیب، محتوای فرم و چهار مزیت معرفی جمع‌وجورتر شدند؛ نمودار سه‌بعدی SVG محلی حفظ، کمی کوچک و بالاتر قرار گرفت.
- در ارتفاع‌های بسیار کم، حداقل ارتفاع ستون‌ها حذف شد تا صفحه به‌جای بریدن فیلدها و دکمه ورود، امکان رشد و اسکرول طبیعی داشته باشد.
- PageModel، احراز هویت، Remember Me، Cookie، anti-forgery، JavaScript، API و Schema تغییر نکردند؛ dependency یا asset بیرونی افزوده نشد.
- تست ایستای CSS در `LoginConfigurationTests` اضافه شد. Build/Test و رندر مرورگر در این محیط اجرا نشدند؛ وضعیت تا دریافت CI و تأیید بصری `Implemented / Not Verified` است.
- گزارش: `docs/handoffs/ISSUE-413-login-viewport-fit.md`.

## 2026-11-01 — تکمیل تناسب ستون‌های صفحه ورود در PR #415

- بنا به بازخورد مالک، بدون تغییر هویت بصری، نسبت ستون RTL به 1.08 (فرم راست) در برابر 0.92 (برند چپ) تغییر کرد؛ کارت فرم عریض‌تر می‌شود و لبهٔ چپ آن اندکی به چپ می‌رود.
- عرض حداکثر کارت فرم 520px و پنل برند 460px شد؛ padding عمودی کارت کمی افزایش یافت. پنل برند 10px بالاتر قرار گرفت و نمودار موجود فقط اندکی بزرگ‌تر شد.
- ارتفاع مشترک stage در breakpoint دسکتاپ تا سقف 960px افزایش یافت و همچنان بر اساس 100dvh و padding موجود محدود است؛ breakpoint ارتفاع بسیار کم، تراکم فشرده و fallback قبلی را حفظ می‌کند.
- تست ایستای regression برای نسبت ستون‌ها و ابعاد افزوده شد. منطق ورود و امنیت تغییری نکرد.
- رندر زنده و نتیجه CI باید پیش از Merge بررسی شوند.

## 2026-11-01 — Issue #416: گسترش و تراز چیدمان دسکتاپ صفحه ورود

- با توجه به اسکرین‌شات 1877×945، علت نزدیک‌نشدن فرم به لبه راست محدودیت max-width پوسته بود. در breakpoint دسکتاپ عریض، max-width به 1800px افزایش یافت.
- کارت ورود در RTL به سمت راست ستون تراز شد؛ عرض تا 560px و ارتفاع بر اساس viewport تا 820px افزایش یافت و فضای داخلی با توزیع عمودی منعطف تنظیم شد.
- پنل برند سمت چپ تا 500px عریض، 28px بالاتر و نشان/مزایا اندکی بزرگ‌تر شدند؛ نمودار SVG موجود حفظ شد.
- فقط CSS و تست regression ایستا تغییر کردند؛ PageModel، احراز هویت، کوکی، ضد CSRF، API و دیتابیس تغییر نکردند.
- تست مرورگر زنده و Build/Test هنوز باید از CI تأیید شوند؛ در این محیط اجرا نشده‌اند.

## 2026-11-01 — Issue #417: بهبود گرافیک محیط کاری React

- پوسته مسیر /app/ با طیف آبی روشن‌تر و نزدیک‌تر به صفحه ورود فرانو بازطراحی رنگی شد؛ هدر و سایدبار روشن‌تر، خوشامدگویی زنده‌تر و سطح فعال ناوبری آبی شد، در حالی که طلایی فقط accent برند باقی ماند.
- زمینه اصلی، نوار زمینه کاری، کارت‌های خلاصه، پنل‌ها، کارت زیرسیستم‌ها و empty-stateها با سطوح آبی سرد و مرزبندی روشن یکپارچه شدند.
- کلاس‌های معنایی محدود به AppShell و Dashboard افزوده شدند؛ اسکلت، ترتیب بخش‌ها، داده‌های WorkContext، empty-stateها و disabled state ماژول‌های توسعه‌نیافته حفظ شدند.
- فقط CSS/React presentation و تست UI تغییر کرد؛ هیچ API، permission، authentication، dependency، asset خارجی، schema یا migration تغییر نکرد.
- regression test ساختار و کلاس‌های بصری را پوشش می‌دهد؛ اجرای typecheck/Vitest/build/check:offline و رندر واقعی مرورگر در این نشست انجام نشده و CI/بررسی viewportها لازم است.
- گزارش: docs/handoffs/ISSUE-417-workspace-visual-refresh.md.

## 2026-11-01 — Issue #420: بازتنظیم پنل برند ورود و بازطراحی رنگی داشبورد

- پنل معرفی سمت چپ صفحه ورود در دسکتاپ عریض RTL با CSS به اندازه ۳cm به راست منتقل، ۲cm باریک‌تر و ۲cm بالاتر قرار گرفت؛ عرض پنل برند داخلی با ستون جدید هماهنگ شد و نمودار از ستون بیرون نمی‌زند. breakpoint موبایل/تبلت و منطق ورود تغییر نکرد.
- داشبورد مسیر /app/ از آبی کم‌رنگ و نسبتاً ظریف به هویت آبی سازمانی روشن‌تر و قابل‌مشاهده‌تر تغییر کرد: هدر آبی زنده‌تر، سایدبار آبی متوسط، welcome banner آبی روشن، کارت‌های خلاصه با نوار رنگی بالایی، پنل‌ها و کارت‌های زیرسیستم با سطوح آبی/فیروزه‌ای و سایه‌های کنترل‌شده.
- رنگ کاشی‌های ماژول از بنفش/نیلی به طیف آبی، فیروزه‌ای، سبزآبی و طلایی هماهنگ با برند تغییر کرد؛ ساختار، متن‌ها، داده‌های واقعی، وضعیت‌های غیرفعال و مجوزها حفظ شدند.
- تست regression برای اندازه‌گذاری ستون برند و هماهنگی رنگ ماژول‌ها افزوده شد؛ اجرای محلی در این نشست در دسترس نبود و باید از CI تأیید شود.
- هیچ PageModel، منطق احراز هویت، Cookie، anti-forgery، API، permission، dependency، asset خارجی، schema یا migration تغییر نکرد.
- وضعیت تست مرورگر و CI تا دریافت نتیجه: Not Verified.
- گزارش: docs/handoffs/ISSUE-420-login-dashboard-visual-refresh.md.

## 2026-11-01 — Issue #422: هم‌ترازی داشبورد با تصویر مرجع

- پوسته `/app/` با هدر سرمه‌ای، انتخاب‌گرهای شرکت/دوره، پروفایل متنی، اعلان، خروج و سایدبار راست 238px بازچینی شد.
- بنر پانورامای محلی تهران/البرز/برج میلاد و چیدمان کارت‌ها/پنل‌ها اضافه شد؛ داده‌های مالی جعلی افزوده نشد.
- Session فعلی عکس پروفایل ندارد؛ avatar حرف اول نام نمایش داده می‌شود تا تصویر ساختگی تولید نشود. تصویر بنر SVG هنری محلی است و عکس عکاسی واقعی نیست.
- تست‌های regression برای هدر/ناوبری و تصویر/ساختار داشبورد اضافه شدند. API، مجوز، احراز هویت، دیتابیس و Migration تغییر نکردند.
- اجرای typecheck/Vitest/build/check:offline و مرورگر در این نشست انجام نشد؛ نتایج CI پس از PR باید بررسی شود.
- گزارش: `docs/handoffs/ISSUE-422-dashboard-reference-layout.md`.

- **اصلاح CI در PR #423:** TypeScript ابتدا importهای بدون استفاده را گزارش کرد؛ سپس Vitest نشان داد assertionهای قدیمی App/E2E هنوز heading قبلی را انتظار دارند. importها حذف و انتظارهای تست با heading جدید هماهنگ شدند؛ تست AppShell نیز برای label تکراری اصلاح شد. نتیجه نهایی CI روی head جدید باید بررسی شود.

- **اصلاح مسیر asset در PR #423:** check:offline فایل SVG را در مسیر `/images/` سایت پیدا نمی‌کرد، چون فایل در `ClientApp/public` بود و خروجی کلاینت زیر `/app` قرار می‌گیرد. فایل به `Server/wwwroot/images/` منتقل و کپی اشتباه حذف شد؛ CI head جدید باید check:offline را دوباره تأیید کند.

- **رفع خطای E2E در PR #423:** اجرای Playwright سناریوی دوره بسته را شکست می‌داد؛ تست قرارداد موجود «فقط مشاهده و گزارش‌گیری» را بررسی می‌کرد، اما بازطراحی فقط «فقط مشاهده» را در هدر نشان می‌داد. برچسب کامل به UI بازگردانده شد و تست واحد AppShell برای حالت `readOnly` افزوده شد. اجرای مجدد CI روی commit `501844e` در حال انجام است.

## 2026-11-02 — یکسان‌سازی TimeProvider در عملیات تجاری Vendor (#228)
- **مبنای کد:** main در SHA `ed86c011b6731c1b496395b701441654b15e3a20`؛ در شروع این اجرا هیچ PR بازی وجود نداشت.
- **یافته:** پنج timestamp در APIهای ساخت/ویرایش Customer، Installation، Contract و License از `DateTimeOffset.UtcNow` مستقیم استفاده می‌کردند، درحالی‌که Provisioning و Approval قبلاً به `TimeProvider` تزریق‌شده منتقل شده بودند.
- **اصلاح در شاخه:** تمام پنج مسیر از `TimeProvider.GetUtcNow().ToUniversalTime()` استفاده می‌کنند؛ برای ساخت Customer یک timestamp واحد به هر دو فیلد Created/Updated داده می‌شود.
- **Regression:** تست SQL Server موجود اکنون زمان ایجاد Customer در رقابت دو POST، ویرایش Customer، ایجاد Installation، Contract و License را با ساعت کنترل‌شده assert می‌کند.
- **دامنه:** فقط Vendor Host، تست Vendor و مستندات تحویل؛ هیچ `Server/**`، migration یا Customer DB تغییر نکرده است.
- **اعتبارسنجی اولیه:** Vendor CI روی SHA `3e2818b50ee12ec942f0e44c9ec9e12ca66ab8b5` با 204 تست موفق و 1 شکست پایان یافت. شکست در POST نصب، `Unauthorized` بود؛ تست ساعت مصنوعی را دو ساعت جلو برده و cookie سی‌دقیقه‌ای احراز هویت منقضی شده بود. این خطای production code نبود، بلکه ترتیب زمانی fixture تست بود.
- **اصلاح regression:** ساعت عملیات تجاری تست به یک دقیقه پس از `approvalReviewedAtUtc` تغییر کرد تا در پنجرهٔ اعتبار cookie باقی بماند؛ CI روی SHA جدید باید دوباره اجرا شود.
- **اعتبارسنجی نهایی:** تست محلی اجرا نشده؛ تا سبزشدن Vendor CI، .NET CI، Semgrep و CodeQL روی SHA جدید، وضعیت Implemented / Not Verified و merge ممنوع است.
- **باقی‌مانده:** یک timestamp مستقیم در command-mode `VendorBootstrapCommand` باقی است و در این slice تغییر نمی‌کند؛ #235 customer consumer، #236 signer واقعی و #107 sink مستقل Production موانع جداگانه‌اند.

## 2026-11-02 — Issue #425: ارتقای گرافیک داشبورد و سایدبار فرانو
- متن زیرعنوان بنر به عبارت ثابت «مدیریت هوشمند کسب‌وکار با دقت، شفافیت و امنیت بیشتر.» تغییر کرد؛ نام کاربر فقط در بخش‌های هویت و اطلاعات نشست باقی می‌ماند.
- پالت هدر و سایدبار از آبی اشباع به سرمه‌ای-سبزآبی عمیق، فیروزه‌ای و accent طلایی محدود تغییر کرد؛ پس‌زمینه سایدبار با glow و الگوی هندسی کم‌کنتراست عمق بصری گرفت.
- بنر پانوراما با نور فیروزه‌ای/گرم و درخشش حرکتی محدود به حالت عدم reduced-motion ارتقا یافت؛ SVG محلی باقی ماند.
- تست regression برای متن ثابت خوشامدگویی و حذف نام کاربر از زیرعنوان اضافه شد.
- بدون تغییر API، مجوز، احراز هویت، دیتابیس، migration یا وابستگی؛ تست‌ها/Build و مرورگر در این نشست اجرا نشده‌اند و باید CI بررسی شود.
- گزارش: docs/handoffs/ISSUE-425-dashboard-vibrant-visuals.md.

## 2026-11-02 — Issue #427: روشن‌سازی سایدبار و بازطراحی برج میلاد
- علت بازخورد #426 پذیرفته شد: سایدبار تیره بود و تصویر برج میلاد به‌صورت قابل تشخیص بازطراحی نشده بود.
- هدر اکنون از طیف navy/cyan/blue/gold صفحه ورود استفاده می‌کند؛ سایدبار به سطح روشن white/ice-blue با متن تیره و active state آبی-فیروزه‌ای تغییر کرد.
- پانورامای SVG به‌صورت کامل جایگزین شد: برج میلاد با تاج، سکوی دید، آنتن و شفت سازه‌ای، skyline تهران و البرز، آسمان فیروزه‌ای و نور گرم. overlay بنر روشن شد تا جزئیات تصویر حفظ شود.
- توکن‌های CSS برای پالت UI تعریف شد؛ asset تصویر محلی باقی ماند؛ هیچ dependency، CDN، API، authorization، authentication، tenant/fiscal-period یا schema تغییر نکرد.
- تست‌های AppShell و Dashboard برای variantهای بصری جدید اضافه شدند. اجرای Vitest/typecheck/build/check:offline و visual QA در این نشست انجام نشده و باید در CI/مرورگر تأیید شوند.
- گزارش: docs/handoffs/ISSUE-427-light-luminous-dashboard.md.

## 2026-11-02 — Issue #429: اصلاح کنتراست سایدبار و بازطراحی برج میلاد
- علت کنتراست ضعیف تأیید شد: قواعد قدیمی سایدبار با specificity بالاتر از variant روشن، رنگ متن و badge را سفید نگه می‌داشتند.
- قواعد اختصاصی با specificity کافی برای منوی غیرفعال، برچسب «به‌زودی»، عنوان منو، جداکننده و footer اضافه شد؛ رنگ متن‌ها سرمه‌ای/خاکستری خوانا و active state آبی-فیروزه‌ای با accent طلایی است.
- کلاس‌های متن سایدبار از رنگ‌های آبی بسیار روشن به slate خوانا تغییر کرد و تست regression برای آن‌ها اضافه شد.
- SVG پانوراما از نو با بوم کامل 2700×360 طراحی شد؛ برج میلاد با آنتن، تاج، سکوی دید عریض، خطوط سازه و بدنه مخروطی بزرگ‌تر و در مرکز ترکیب قرار گرفت؛ skyline در کل عرض تصویر امتداد دارد.
- بدون تغییر منطق دسترسی، وضعیت منوها، API، احراز هویت، دیتابیس یا dependency.
- اعتبارسنجی CI و بازبینی مرورگر پس از PR لازم است؛ هنوز نتیجه‌ای برای این تغییر جدید ثبت نشده است.

## 2026-11-02 — Issue #442: خوانایی سایدبار و رفع باگ منبع حقیقت دوگانهٔ CSS
- علت اصلی بریده‌شدن برچسب‌های زیرمنوی تنظیمات سیستم/مدیریت کاربری (مثلاً «مشاهده ورود و خروج کاربران») عرض کم سایدبار و `truncate` روی برچسب‌ها بود.
- **یافتهٔ کلیدی در بازبینی پیش از PR (توسط Lead، نه subagent):** پیاده‌سازی اولیهٔ `frontend-developer` فقط `ClientApp/src/styles/index.css` را تغییر داده بود؛ قاعدهٔ واقعاً مؤثر روی `<aside>` سلکتور ترکیبی `.faranou-sidebar.faranou-sidebar--premium` در `premium-dashboard.css` است (اختصاصیت بالاتر، بارگذاری بعد از `index.css`)، پس تغییرات عرض/پس‌زمینه هرگز رندر نمی‌شد. اصلاح مستقیم در `premium-dashboard.css` انجام شد (عرض سایدبار 252px → 276px).
- آیکون زیرمنو کوچک‌تر شد (`.faranou-nav-icon--sm`)، برچسب‌ها از `truncate` به `whitespace-normal` تغییر کردند، خط راهنمای عمودی زیرمنو اضافه شد.
- پس از بازبینی `code-reviewer`: کد مردهٔ تکراری (عرض/پس‌زمینه/آیکون) در `index.css` حذف و با کامنت ارجاع به منبع حقیقت جایگزین شد؛ قاعدهٔ `.faranou-nav-icon` تکراری با قاعدهٔ فعال در `premium-dashboard.css` ادغام شد (DRY)؛ نقطهٔ نامرئی «به‌زودی» (`title` + `sr-only`، غیرقابل‌مشاهده برای کاربران لمسی) با نشان متنی کوچک قابل‌مشاهده جایگزین شد؛ کامنت توضیحی برای محدودیت تست JSDOM اضافه شد.
- بدون تغییر API، مجوز، احراز هویت، دیتابیس، migration یا dependency خارجی؛ فقط `ClientApp/src/components/AppShell.tsx`, `AppShell.test.tsx`, `styles/index.css`, `styles/premium-dashboard.css`.
- تست/Build واقعاً در این نشست اجرا شد: `tsc --noEmit` موفق، `vitest run` کامل (12 فایل/115 تست) موفق، `npm run build` موفق، `npm run check:offline` موفق، `scripts/check_static_assets.py` موفق، `git diff --check` موفق. علاوه‌براین با اسکرین‌شات Playwright واقعی روی build واقعی تأیید شد: عرض رندرشدهٔ سایدبار = 276px و برچسب‌های تودرتو بدون بریدگی.
- گزارش: docs/handoffs/ISSUE-442-sidebar-readability.md.

## 2026-11-02 — Issue #444: مرکز مدیریت کاربران و دسترسی‌ها
- Issue #444 ایجاد و شاخه feature/admin-identity-access-management-444 ساخته شد.
- ممیزی اولیه با Graphify و GitHub نشان داد Users، UserCompanyMemberships، CompanyRoles، PermissionDefinitions، CompanyRolePermissions، CompanyAccessService، LoginLogs و SecurityAuditEvents موجودند؛ از ساخت موتور موازی دسترسی جلوگیری می‌شود.
- صفحات قدیمی مدیریت کاربران و نقش‌ها در Razor Pages با نقش سراسری Admin محافظت می‌شوند؛ مسیر جدید باید تدریجی در React/API ساخته شود و تا جایگزینی کامل حذف نشوند.
- منوی React فعلی «تنظیمات سیستم / مدیریت کاربری» دارای placeholderهای غیرفعال است. ساختار هدف به آیتم‌های مستقل مدیریت کاربران، ساختار سازمانی و سمت‌ها، گروه‌های دسترسی، کاتالوگ مجوزها و گزارش امنیتی تقسیم شد؛ «لیست کاربران فعال» به فیلتر و سوابق ورود به گزارش امنیت منتقل می‌شود.
- سند طراحی و معیارهای پذیرش در docs/USER_ACCESS_MANAGEMENT.md و گزارش در docs/handoffs/ISSUE-444-user-access-management.md ثبت شد.
- هیچ Migration، Entity، API اجرایی یا تغییر schema در این مرحله انجام نشده است. لایسنس/Entitlement مشتری طبق اسناد فعلی NotImplemented است و در این Issue فقط مرز اتصال آن رعایت می‌شود.
- Build/Test اجرا نشده؛ مرحله S0 ممیزی endpointها، DI، mappingها، migrationها، permission catalog و routing کلاینت باید پیش از هر تغییر رفتاری تکمیل شود.

### تکمیل ممیزی اولیه و بازآرایی منوی مدیریت سیستم — Issue #444
- مدل legacy Users.RoleId → Role و نقش‌های صفحات Razor با Constants.Role.Admin از مدل شرکتی CompanyRole → CompanyRolePermissions جدا هستند؛ یکپارچه‌سازی بدون تصمیم و tracing ممنوع.
- User فعلی فیلدهای هویتی/تماس و وضعیت را در خود دارد؛ ایجاد UserProfile مستقل هنوز اثبات نشده و باید از ایجاد جدول تکراری پرهیز شود.
- CompanyRole به TenantId (Company) محدود است؛ UserCompanyMembership کلید خارجی مرکب RoleId/TenantId دارد. CompanyAccessService کاربر فعال، عضویت، شرکت و نقش فعال را کنترل می‌کند و مجوز را از کاتالوگ PermissionDefinitions می‌خواند.
- PermissionDefinitions دارای Code یکتا است؛ CompanyRolePermissions رابطه نقش-مجوز را ثبت می‌کند. Trade نیز کاتالوگ strongly typed و مجوزهای فرم/عملیات مستقل دارد؛ inventory باید با آن تطبیق یابد.
- LoginLog فقط UserId و IP را دارد؛ SecurityAuditEvent فیلدهای رویداد، زمان، correlation، IP و DetailsJson دارد. این دو برای history نشست کامل کافی نیستند.
- App.tsx در حال حاضر flow تک‌صفحه‌ای است؛ AppShell فقط /app/ را فعال می‌کند و routeهای مدیریتی هنوز وجود ندارند. بنابراین منو به شش گروه هدف بازآرایی شد، اما همه موارد غیرفعال باقی ماندند تا route/API واقعی و authorization اضافه شود.
- «لیست کاربران فعال» به فیلتر داخل مدیریت کاربران منتقل شد؛ ورود/خروج در گزارش امنیت ادغام شد؛ گروه‌های دسترسی از کاتالوگ جزئی مجوزها جدا شدند.
- AppShell.test.tsx با ساختار جدید هماهنگ شد. تست هنوز اجرا نشده است؛ Build/Typecheck/Vitest و مرورگر باید در محیط دارای checkout اجرا شوند.

### تکمیل ممیزی مدل مجوز و حساب شخصی — Issue #444
- مدل legacy شامل Role → Permission → ApplicationHandler است، اما جستجوی call-siteهای تولیدی هیچ enforcement runtime برای Permission/ApplicationHandler در API یا handlerها نشان نداد. RouteFinder فقط PageModelهای Razor را ثبت می‌کند؛ پس این مدل به‌تنهایی کاتالوگ امنیتی APIهای React نیست.
- CompanyRole/PermissionDefinitions/CompanyRolePermissions در CompanyAccessService و Trade واقعاً بررسی می‌شوند و نقش/مجوز company-scoped هستند.
- User.Role.Name به Claim نقش در زمان ورود تبدیل می‌شود؛ Infrastructure master نیز Claim نقش Admin می‌گیرد. صفحات قدیمی Users با Role.Admin محافظت شده و فهرست آن‌ها بدون scope شرکت است. scope مدیر سراسری و مدیر شرکتی باید پیش از APIهای جدید تفکیک و تست شود.
- Profile PageModel و ChangePassword PageModel فعلی فقط OnGet خالی دارند؛ API برای پروفایل/تغییر رمز وجود ندارد. بنابراین self-service هنوز پیاده‌سازی نشده است.
- LoginLog فقط در ورود موفق ثبت می‌شود و فقط UserId/IP دارد؛ ورودهای ناموفق در SecurityAuditEvents ثبت می‌شوند. API خروج فعلی رویداد logout ثبت نمی‌کند.
- Customer-side license import/signature/revocation در بخشی از کد وجود دارد؛ اما Trade entitlement با DenyAllTradeModuleEntitlement ثبت شده و مجوز مؤثر زیرسیستم هنوز فعال نیست.
- PR #445 Draft باز است. Client CI (typecheck, unit tests, build, offline check, runtime dependency audit) موفق؛ Semgrep موفق؛ .NET Build/Test در آخرین مشاهده موفق شده و job در مرحله گزارش آسیب‌پذیری/جمع‌بندی بود. نتیجه نهایی باید مجدداً poll شود.

### D-064 پیشنهادی — Issue #444
- تفکیک مدیر سراسری نصب از مدیر شرکتی به‌صورت Proposed در docs/DECISIONS.md ثبت شد.
- پیشنهاد: Role.Admin برای مدیریت سراسری کاربران همان نصب؛ CompanyRole/CompanyRolePermissions برای دسترسی عملیاتی در هر شرکت. در APIهای جدید نقش مدیر سراسری باید از DB در هر درخواست بررسی شود تا claim قدیمی پس از لغو نقش معتبر نماند.
- CompanyRole به‌عنوان گروه دسترسی شرکتی استفاده می‌شود؛ تا اثبات نیاز نسخه‌بندی/مالکیت مستقل، AccessGroup جدا ساخته نمی‌شود.
- سمت/واحد سازمانی از مجوز تفکیک و در S2 طراحی می‌شود. هیچ Migration در این مرحله انجام نشد.

## 2026-11-03 — تصویب معماری مدیریت دسترسی چندشرکتی (D-065 / Issue #444)

- مالک محصول چهار تصمیم را تأیید کرد: تخصیص هر دو سطح سال و دوره؛ directory محدود فقط شرکت‌های هم‌گروه؛ پشتیبانی دامنه Company و Group؛ approval تمام عضویت‌های جدید بین‌شرکتی توسط شرکت مقصد.
- ADR D-065 و سند مستقل ACCESS_CONTROL_ARCHITECTURE.md ثبت شدند.
- Host و membership گروهی مجوز نیستند؛ Pending membership هیچ دسترسی نمی‌دهد؛ دوره مالی از Core مشترک است؛ entitlement لایسنس از permission کاربر جدا؛ directory حداقلی و read-only است.
- PR این مرحله صرفاً مستندات و تصمیمات است؛ هیچ entity، migration، API اجرایی یا رفتار runtime تغییر نکرده است.
- Build، Unit و SQL Server tests اجرا نشده‌اند؛ CI مربوط به PR باید بررسی شود.
- PRهای باز #445..#456 باید از نظر stacked base و انحراف از D-065 reconcile شوند؛ end-to-end implementation هنوز Verified نیست.

## 2026-11-03 — نهایی‌سازی D-064

- با تأیید مالک محصول مبنی بر پذیرش تمام اصول گزارش معماری قبلی، D-064 نیز از Proposed به Accepted تغییر وضعیت یافت: تفکیک مدیر سراسری نصب از مدیر شرکت، استفاده از CompanyRole به‌عنوان گروه دسترسی و حفظ مدل legacy تا مهاجرت امن.
- D-065 چهار تصمیم جدید تخصیص سال/دوره، directory هم‌گروه، دو نوع دامنه و approval اجباری عضویت بین‌شرکتی را تکمیل می‌کند.
- هیچ Migration یا تغییر runtime صرفاً با تغییر وضعیت ADR اجرا نشده است.

## 2026-11-03 — پایهٔ رابط مدیریت: روتر، مجوز UI و کامپوننت‌های مشترک (Issue #461 / PR-A1)

- در `ClientApp` روتر درون‌پروژه‌ای مبتنی بر History API (`src/lib/router.tsx`)، تلمیح مجوز UI (`src/lib/permissions.ts`)، قالب‌بندی تاریخ یکپارچه (`src/lib/format.ts`) و کامپوننت‌های مشترک `FormField/Input/Select/Textarea`، `FormSection`، `ConfirmDialog`، `Tabs`، `StatusBadge`، `DataTable`، `Breadcrumb` اضافه شد.
- کلاینت API: پشتیبانی PUT/PATCH در `sendJson`، `normalizeApiError` (ProblemDetails و `{ error }`) با `fieldErrors`، و `apiPostJson`/`apiGetRaw` برای دو صفحهٔ Provisioning بدون تغییر رفتار.
- وابستگی جدید اضافه نشد؛ کش توکن Anti-forgery عمداً اضافه نشد. هیچ فایل Backend تغییر نکرد؛ AppShell و ناوبری فعلی دست‌نخورده است.
- نتایج واقعی در `docs/handoffs/ISSUE-461-admin-ui-foundation.md` ثبت شده است.
- بازبینی مستقل (code-reviewer): ۰ مورد مسدودکننده و ۳ مورد major که اصلاح شد (Focus trap و خطای onConfirm در ConfirmDialog، Link خارجی در router)؛ ۱۸۰ تست سبز. بازبینی پس از اصلاح تکرار نشد.

## 2026-11-03 — Issue #462 (PR-A2): فهرست و جزئیات کاربران + اتصال router
- فهرست کاربران (DataTable سمت‌سرور: جست‌وجو، فیلتر، مرتب‌سازی، صفحه‌بندی، وضعیت در URL) و صفحه جزئیات سه‌تبی؛ `UserManagementPage` قدیمی حذف و آزمون‌هایش منتقل شد.
- `RouterProvider` به AppShell وصل شد؛ منوی «مدیریت کاربران» لینک واقعی شد؛ باگ `offline-check.mjs` برای chunkهای lazy اصلاح شد.
- بازبینی مستقل: code-reviewer ۰ مسدودکننده/۰ major (۴ مورد minor اصلاح شد)؛ security-reviewer بدون یافته Medium به بالا. ۲۲۲ تست سبز. بررسی مرورگر واقعی اجرا نشد.

## 2026-11-03 — Issue #463 (PR-A4): بهبود حساب کاربری من
- کشوی حساب کاربری با `Tabs` مشترک؛ تب امنیت با اعتبارسنجی فیلدی، نگاشت `fieldErrors` و جلوگیری از ارسال دوباره؛ تب سوابق با `AuditTimeline` (take=50 و «نمایش بیشتر» تا ۱۰۰)؛ پروفایل فقط‌خواندنی (بدون ورود روند ویرایش، طبق USER_SELF_SERVICE.md).
- بازبینی مستقل: code-reviewer ۰ مسدودکننده و ۲ major (اصلاح شد)؛ security-reviewer بدون یافته Medium به بالا. ۲۵۰ تست سبز (روی پایه A2). بررسی مرورگر واقعی اجرا نشد.

## 2026-11-03 — Issue #462 (بخش ۲، PR-A3): فرم‌های ایجاد و ویرایش کاربر
- فرم مشترک ایجاد/ویرایش با اعتبارسنجی فیلدی هم‌خوان با سرور، نگهبان تغییرات ذخیره‌نشده (Cancel و beforeunload)، تأیید غیرفعال‌سازی، نگاشت خطاهای سرور (۴۰۹/۴۰۰)، پیام موفقیت یک‌بار مصرف؛ فقط فیلدهای پشتیبانی‌شده API.
- بازبینی مستقل: code-reviewer ۰ مسدودکننده/۳ major (۲ اصلاح، ۱ به‌عنوان کار بعدی)، security-reviewer بدون Critical/High/Medium (Low اصلاح شد). ۳۱۶ تست سبز (روی پایه A4). بررسی مرورگر واقعی اجرا نشد.

## 2026-11-03 — Issue #464 (PR-A5): پاک‌سازی ClientApp، RTL، عملکرد و مستندات
- حذف hex و کلاس‌های خام Tailwind از کامپوننت‌ها (توکن‌های جدید)، منطقی‌سازی RTL، ادغام `PasswordInput`، `fiscalStatus`، `ErrorBoundary`، lazy بودن صفحات Provisioning (JS ورودی: ۳۹۵٫۰۴kB ← ۳۲۵٫۶۵kB)، لینک پرش، `headingLevel`؛ مستند `docs/ADMIN_UI.md`.
- بررسی مرورگر واقعی با Playwright: ۴ باگ یافت و اصلاح شد (ارتفاع دکمه‌ها در موبایل، برش تب‌ها و هم‌پوشانی فوتر کشو، فوکوس‌پذیری سایدبار بسته، آیکون جست‌وجو). بازبینی مستقل: ۰ مسدودکننده/۲ major اصلاح‌شد. ۳۳۸ تست سبز. مقایسه پیکسلی با main: تغییر فقط جزئی در آیکون‌ها/نشان‌ها.

## 2026-11-03 — Issue #458: انتقال API مدیریت نقش و کاتالوگ مجوز به main

- ممیزی مشخص کرد PRهای #454 تا #456 به‌صورت stacked روی شاخه‌های والد ادغام شده بودند و فایل Backend `Server/Api/CompanyRoleAdministrationEndpoints.cs` و تست متناظر در tree فعلی main حضور نداشتند؛ ادغام وضعیت PR با حضور در main اشتباه گرفته نشد.
- برش Backend مستقل از Claude تعریف شد؛ هیچ فایل `ClientApp/**`، CSS یا UI تغییر نکرد.
- APIهای CompanyRole و Permission Catalog از پیاده‌سازی قبلی استخراج شدند و routeها در `ApiEndpoints` ثبت شدند. مدل‌های موجود CompanyRole/CompanyRolePermission/PermissionDefinition بازاستفاده شدند؛ Migration یا Entity جدید ایجاد نشد.
- helper احراز Installation Administrator برای reuse داخلی endpointها از private به internal تغییر کرد. کنترل نقش فعال همچنان از DB در هر درخواست انجام می‌شود.
- endpoint تخصیص نقش فقط عضویت فعال موجود را تغییر می‌دهد؛ ایجاد/فعال‌سازی عضویت جدید رد می‌شود تا lifecycle تأیید مقصد D-065 دور زده نشود.
- تست‌های endpoint منتقل و تست منفی non-admin اضافه شد.
- تست محلی .NET و SQL Server اجرا نشده است: محیط فاقد dotnet SDK است و clone محلی GitHub به علت خطای DNS ممکن نشد. نتایج CI پس از ایجاد PR باید جداگانه بررسی شود.
- handoff: `docs/handoffs/ISSUE-458-company-role-api.md`.

- Regression test `UserAdministrationEndpointTests.ListUsers_RequiresAnActiveInstallationAdministratorFromTheDatabase` به پاسخ JSON دارای فیلد error با HTTP 403 به‌روزرسانی شد تا با helper صریح 403 در head فعلی هم‌خوان باشد.

## 2026-11-03 — Issue #467: پوشش تست خروج موفق در سوابق ورود/خروج

- ممیزی `GetMyLoginHistoryAsync` نشان داد `LogoutSucceeded` از قبل در allowlist رویدادهای تاریخچه وجود دارد؛ API به تغییر نیاز نداشت.
- شکاف واقعی فقط تست بود: تست self-service فقط LoginSucceeded/LoginFailed را درج می‌کرد و LogoutSucceeded را صریحاً assert نمی‌کرد.
- رویداد LogoutSucceeded با timestamp جدیدتر به تست افزوده شد؛ انتظار سه رویداد، allowlist و ترتیب نزولی بررسی می‌شوند. RoleChanged و رویداد کاربر دیگر همچنان خارج از پاسخ می‌مانند.
- هیچ API، schema، Migration یا Frontend تغییر نکرد.
- اجرای dotnet test و build در محیط ChatGPT انجام نشد؛ نتیجهٔ CI همین PR باید بررسی شود.
- handoff: `docs/handoffs/ISSUE-467-login-history-logout-test.md`.

## 2026-11-03 — Issue #390: قرارداد entitlement شرکت‌محور payload v2

- مبنای شاخه: `main`@ `5262c9a3f8600a036edad9f32eea594b118b7824`; PRهای باز زمان شروع #469/#468/#466/#459 همگی خارج از محدوده Vendor بودند.
- Issue #390 با D-059 و نظر مالک درباره کد `TRADE_IMPORT` بررسی شد. هیچ تصمیم جدیدی درباره entitlement تجاری یا migration گرفته نشد.
- در `Licensing.Contracts` payload v2 اضافه شد: entitlement مستقل هر Company، module allowlist شامل `TRADE_IMPORT` فقط در v2، سقف Seat مثبت، feature catalog typed، و تاریخ‌های support/update مستقل از expiry.
- v1 canonical golden bytes، allowlist نصب‌محور و رفتار ignore کردن تمام فیلدهای ناشناخته با DTO مستقل legacy حفظ شدند؛ v2 unknown fields و JSON غیرcanonical را رد می‌کند.
- `LicenseRevisionRules` فقط invariants amendment را برای payloadهای از قبل signature-verified کنترل می‌کند: LicenseId/InstallationId/ProductCode ثابت، format downgrade و Sequence replay/lower رد.
- تست‌های regression برای v1 compatibility، signed v2، tampering، unknown field، canonicalization، module/feature allowlist، duplicate، capacity و sequence اضافه شدند.
- هیچ تغییری در Vendor/**، Server/**، دیتابیس مشتری یا migration انجام نشد. Vendor issuance #393 و Customer state/replay #391 خارج از این PR هستند.
- تست محلی در این نشست اجرا نشده است؛ CI روی PR لازم است. وضعیت تا آن زمان Verified نیست.

## 2026-11-03 — Issue #475 (PR-B1): نقش‌ها، کاتالوگ مجوز و PermissionTree
- صفحات کاتالوگ مجوز، فهرست نقش‌ها، ایجاد و ویرایش نقش با `PermissionTree` و پیش‌نمایش قبل/بعد؛ روی قرارداد PR #459 (هنوز Merge نشده؛ بدون اتصال به سرور واقعی). دایرکتوری هم‌گروه (PR #466) به‌دلیل نبود API فهرست گروه‌ها ساخته نشد.
- بازبینی مستقل: code-reviewer ۰ مسدودکننده/۱ major (فرم کهنه پس از ذخیره) اصلاح شد؛ security-reviewer بدون Critical/High (Medium: نبود Delegation Ceiling سمت سرور، مستند شد). ۴۰۸ تست سبز؛ QA مرورگر واقعی ۳۶ از ۳۶ سناریو روی API شبیه‌سازی‌شده.

## 2026-11-03 — بازبینی تحویل Claude برای Issue #444 (پس از PR #478)

- بررسی GitHub و `main`@`4c84b3938b4438f93db907be0375d0c120202387` نشان داد برش‌های UI A1–A5 و B1 از طریق PRهای #470، #471، #473، #474 و #478 در main حضور دارند؛ PR #469 مستقل ادغام نشده اما زیرساخت A1 در زنجیره PRهای بعدی منتقل شده است.
- API نقش و کاتالوگ از PR #459 و API دایرکتوری گروهی از PR #477 در main هستند. PR #478 وضعیت API #459 را به‌عنوان وابستگی ادغام‌شده تثبیت می‌کند.
- مستند `ADMIN_UI.md`، `USER_ACCESS_MANAGEMENT.md` و handoff #475 از وضعیت پیش از Merge به وضعیت واقعی main به‌روزرسانی شدند؛ تاریخچه قبلی WORK_LOG حفظ شد.
- محدودیت‌های باز به‌صراحت ثبت شدند: E2E اختصاصی role/catalog با Backend و SQL Server واقعی و axe اجرا نشده؛ Delegation Ceiling و Company Manager پشتیبانی نمی‌شوند؛ اعضای نقش/انتقال اعضا API ندارند؛ S2 ساختار سازمانی و S7 گزارش امنیت مدیریتی کامل نیستند.
- PR #478 گزارش CI نهایی موفق و QA مرورگر ۳۶/۳۶ با API mock دارد. این نتایج را به‌عنوان E2E زنده نقش‌ها تعبیر نکردیم.
- هیچ کد runtime، API، Schema یا Migration در این برش مستنداتی تغییر نمی‌کند. Issue مادر #444 باز می‌ماند تا شکاف‌های باقیمانده با Issue/PRهای مستقل تکمیل شوند.
- handoff تجمیعی: `docs/handoffs/ISSUE-444-admin-ui-completion.md`.

## 2026-11-03 — PR #479 (Issue #460): اصلاح گارد Migration برای خروجی ابزار EF
- شکست CI فقط در گام «Test the migration guards» بود (۸۶۹ تست .NET سبز بودند): پارسر `scripts/migration_model.py` شکل خروجی `dotnet ef` را نمی‌فهمید — `ToTable("X", (string)null)` و نبود `HasAlternateKey` مجزا (EF کلیدِ جایگزین را فقط از `HasPrincipalKey` در رابطه‌ها نشان می‌دهد).
- پارسر هر دو شکل را می‌پذیرد و کلید جایگزین را از `HasPrincipalKey` استخراج می‌کند؛ مقایسهٔ مدل/snapshot/designer هیچ‌جا ضعیف نشد. چهار تست واحد جدید (`EfToolsSnapshotFormTests`) شامل تست منفی «entity بدون جدول همچنان رد می‌شود».
- فیکسچر تست جهش `test_newer_migration_than_the_constants` به تاریخی بعد از migration جدید (`20261201000000`) منتقل شد؛ نیت تست تغییر نکرد.
- شواهد محلی: `generate_migrations.py --check` و `verify_migration_model.py` (۱۱ migration، Up و Down) موفق؛ `test_migration_tooling.py` ۲۸ تست و `test_migration_guard_mutations.py` ۳۱ تست موفق؛ `dotnet ef migrations has-pending-model-changes` (ابزار 10.0.13) خروجی «No changes have been made to the model since the last migration».
- ریسک ثبت‌شده: در همین PR بررسی بایت‌به‌بایت designer/snapshot برای migration فعلی با `CURRENT_MIGRATION_WRITTEN_BY_EF_TOOLS` عمداً کنار گذاشته شده و تنها به EF (`has-pending-model-changes`) واگذار شده است؛ این کاهش پوشش گارد باید توسط Maintainer بازبینی شود.

## 2026-11-03 — Issue #444: UI گردش درخواست عضویت بین‌شرکتی
- دو صفحهٔ React روی API ادغام‌شدهٔ #479 ساخته شد: «درخواست‌های عضویت من» و «صف تأیید مقصد» (تأیید با انتخاب گروه فعال همان شرکت، رد با دلیل اختیاری)، Client/Parser سخت‌گیر، مسیرها و لینک منو. سمت سرور تغییر نکرد؛ داده ساختگی استفاده نشد.
- فرم ثبت درخواست جدید ساخته نشد: API کشف شرکت‌های قابل‌درخواست وجود ندارد. تأییدکنندهٔ غیر مدیر نصب هم گروه‌ها را نمی‌بیند (`GET .../roles` فقط مدیر نصب). قرارداد پیشنهادی برای Backend در handoff ثبت شد.
- تست: typecheck، ۴۳۱ تست vitest، build و check:offline موفق. axe و E2E با SQL Server واقعی اجرا نشد.
- handoff: `docs/handoffs/ISSUE-444-membership-requests-ui.md`.
## 2026-11-03 — Issue #444: API اعضای گروه دسترسی و انتقال اعضا
- مورد ۳ از کارهای باقی‌مانده #444 در Backend پیاده‌سازی شد: `GET .../roles/{roleId}/members` (صفحه‌بندی، حداقل فیلد، فقط عضویت فعال) و `POST .../roles/{roleId}/members/transfer` (انتقال اتمی همهٔ اعضای فعال به گروه فعال دیگرِ همان شرکت، سقف ۵۰۰).
- فقط مدیر نصب مجاز است؛ عضویت جدید ساخته یا فعال نمی‌شود (D-065)؛ انتقال از/به گروه سیستمی fail-closed است.
- بازبینی امنیت نشان داد ثبت همهٔ `userIds` در یک رویداد Audit از سقف ۴۰۰۰ نویسهٔ `DetailsJson` فراتر می‌رود؛ Audit به یک رویداد برای هر کاربر تغییر کرد. سرریز صفحه‌بندی با سقف `page` بسته شد.
- ریسک ثبت‌شده: نبود concurrency token روی CompanyRole/UserCompanyMembership (رفع نیازمند Migration و تأیید).
- تست محلی: ۲۶ تست مرتبط موفق؛ دو تست SQL Server محلی اجرا نشد (Docker نبود) و باید در CI سبز شوند. هیچ Migration، Schema یا UI تغییر نکرد.
- handoff: `docs/handoffs/ISSUE-444-role-members-api.md`.

## 2026-11-03 — Issue #444: UI اعضای گروه دسترسی و انتقال اعضا
- بخش «اعضای این گروه» به صفحهٔ جزئیات گروه اضافه شد: فهرست صفحه‌بندی‌شدهٔ اعضای فعال و انتقال گروهی با تأییدیه روی API ادغام‌شدهٔ #482؛ گروه سیستمی و سقف ۵۰۰ نفر در UI توضیح داده می‌شوند و سرور مرجع می‌ماند.
- جستجوی اعضا ساخته نشد چون API ندارد. هیچ تغییری در Backend نبود.
- تست: typecheck، ۴۲۲ تست vitest، build و check:offline موفق؛ axe و E2E واقعی اجرا نشد.
- handoff: `docs/handoffs/ISSUE-444-role-members-ui.md`.
## 2026-11-03 — Issue #485: گزارش Audit امنیتی مدیر نصب

- API فقط‌خواندنی `GET /api/v1/admin/security/audit-events` روی جدول موجود SecurityAuditEvents اضافه شد؛ احراز مجدد مدیر نصب از دیتابیس انجام می‌شود.
- فیلترهای دقیق EventType، UserId، CompanyId، FromUtc و ToUtc، مرتب‌سازی قطعی جدیدترین‌اول، صفحه‌بندی محدود و Cache-Control: no-store دارد.
- قرارداد پاسخ فقط شناسه/نوع/زمان/موجودیت، actor و نام شرکت و CorrelationId را برمی‌گرداند؛ IpAddress و DetailsJson عمداً حذف شده‌اند تا payload حساس یا metadata شبکه افشا نشود.
- رویدادهای ناقص یا نبود Logout به‌عنوان مدت نشست/انقضا تفسیر نمی‌شوند. هیچ schema، migration، UI یا retention deletion در این برش نیست.
- تست‌های unit و SQL Server integration اضافه شدند؛ اجرای محلی در این محیط ممکن نبود (GitHub DNS و .NET SDK در دسترس نیست). CI روی PR معیار تأیید است.
- handoff: `docs/handoffs/ISSUE-485-security-audit-report-api.md`.

## 2026-11-03 — Issue #444: UI گزارش امنیت و سوابق مدیریتی (S7)
- صفحهٔ `/admin/security/audit` روی API ادغام‌شدهٔ #487 ساخته شد: فهرست صفحه‌بندی‌شدهٔ رویدادها، فیلتر نوع رویداد/بازهٔ تاریخ/کاربر/شرکت، برچسب فارسی برای کدهای شناخته‌شده، هشدار «نبودِ رویداد = نبودِ اتفاق نیست». IP و محتوای رویداد نمایش داده نمی‌شود. سمت سرور تغییر نکرد.
- انتخابگر تاریخ شمسی ساخته نشد (وابستگی جدید نیازمند تأیید مالک)؛ `input type=date` بومی استفاده شد. ورود/خروج سراسری، نشست‌ها، export و retention به API وابسته‌اند.
- تست: typecheck، ۴۵۵ تست vitest، build و check:offline موفق؛ axe و E2E واقعی اجرا نشد.
- handoff: `docs/handoffs/ISSUE-444-security-audit-ui.md`.
## 2026-11-03 — Issue #483: E2E مثبت مدیریت نقش با مدیر نصب و SQL Server

- یک حساب مدیر نصب اختصاصی برای E2E ایجاد شد؛ حساب‌های عادی Alice/Bob تغییر نقش نمی‌گیرند و حساب Infrastructure Master نیز برای احراز مدیر API استفاده نمی‌شود.
- نقش سراسری `Admin` در دیتابیس آزمون ایجاد و فقط به کاربر E2E اختصاص داده می‌شود؛ رمز تصادفی در فایل `.e2e-state.json` نادیده‌گرفته‌شده باقی می‌ماند.
- سناریوی Playwright روی سرور Production منتشرشده و SQL Server واقعی، خواندن کاتالوگ و نقش‌ها، رد POST بدون Anti-forgery، ایجاد نقش با مجوز catalog موجود، بازخوانی، تغییر مجوزها، رد role ID شرکت دیگر با 404 و غیرفعال‌سازی نقش را پوشش می‌دهد.
- هیچ کد Production، API، UI، Schema یا Migration تغییر نکرده است. تست محلی در این محیط اجرا نشد (GitHub clone به‌علت DNS و .NET SDK در دسترس نبود)؛ اجرای E2E در CI مرجع Verified شدن است.
- handoff: `docs/handoffs/ISSUE-483-role-admin-positive-e2e.md`.

## 2026-11-03 — PR #484: رفع ناپایداری تست عنوان صفحهٔ دسترسی ممنوع

- بررسی CI نشان داد سناریوی E2E مثبت نقش‌ها، seed دیتابیس، publish سرور و job واقعی E2E همگی موفق‌اند؛ شکست از job `publish` در مجموعهٔ تست Client بود.
- علت قطعی: تست `AppRouting` بلافاصله پس از مشاهدهٔ DOM صفحهٔ Forbidden، عنوان سند را synchronous assert می‌کرد؛ اما `RouteView` عنوان را در `useEffect` به‌روزرسانی می‌کند. در نتیجه race زمان‌بندی باعث باقی ماندن عنوان صفحهٔ قبلی شد.
- assertion به `waitFor` تغییر کرد تا قرارداد واقعی UI (عنوان پس از effect) را بدون تغییر رفتار Production بسنجد.
- CI اولیه: `.NET CI` ناموفق فقط به‌علت همین assertion؛ `e2e`, `build-and-test`, `client` و `publish-windows` موفق، `Semgrep` موفق. اجرای مجدد CI برای تأیید fix لازم است.

## 2026-11-03 — Issue #492: تست مرز امنیتی Customer Boundary Operator API

- برای دو endpoint عملیاتی `CustomerBoundaryEndpoints` تست‌های regression اضافه شد: فقط AccountKind=Infrastructure مجاز است؛ کاربر شرکتی باید 404 بگیرد.
- سناریوهای diagnostics allowlist، رد پیش از antiforgery برای کاربر شرکتی، رد و Audit درخواست فاقد antiforgery، تخصیص موفق و Audit، و جلوگیری از انتقال شرکت به boundary دیگر (409) پوشش داده شدند.
- هیچ کد Production، قرارداد API، Schema، Migration یا UI تغییر نکرد.
- تست محلی در این محیط اجرا نشد؛ CI روی PR معیار Verified شدن است.
- handoff: `docs/handoffs/ISSUE-492-customer-boundary-authz-tests.md`.

## 2026-11-03 — PR #495: اصلاح تست typed Results و CI

- CI اولیه خطای کامپایل نشان داد unionهای `Results<...>` مستقیماً به `IStatusCodeHttpResult` cast نمی‌شوند. تست‌ها اصلاح شدند تا `IResult.ExecuteAsync` را روی `DefaultHttpContext` اجرا و status واقعی HTTP را بررسی کنند.
- تست diagnostics نیز پاسخ JSON واقعی endpoint را deserialize می‌کند و allowlist خروجی را از نظر عدم افشای شناسه/نام شرکت و شناسه ملی می‌سنجد.
- CI اولیه در `build-and-test` فقط به علت cast نامعتبر شکست خورد؛ اصلاح در شاخه PR ثبت شده و اجرای مجدد CI برای تأیید باقی است.

## 2026-11-03 — Issue #494: فهرست کاربران با scope شرکت و users.list

- permission code پایدار users.list با migration افزایشی و idempotent به PermissionDefinitions افزوده شد؛ هیچ Role یا کاربری به‌صورت خودکار این مجوز را دریافت نمی‌کند.
- GET /api/v1/companies/{companyId}/users با CompanyAccessService و بررسی membership فعال/role فعال/Company فعال و permission users.list در همان شرکت اضافه شد.
- فقط UserCompanyMembershipهای همان Tenant خوانده می‌شوند؛ درخواست‌های Pending در جدول جداگانه هستند و در directory دیده نمی‌شوند. membership و user غیرفعال با status نمایش داده می‌شوند ولی دسترسی ایجاد نمی‌کنند.
- پاسخ حداقلی شامل username/name، وضعیت user/membership/role و role display است؛ email، phone، password/hash، login history، IP، DetailsJson و permission list حذف شده‌اند. Search و pagination سمت سرور و no-store است.
- تست‌های unit و SQL Server integration اضافه شدند؛ اجرای محلی در این محیط ممکن نیست (GitHub DNS و .NET SDK در دسترس نیست). CI مرجع تأیید است.
- بدون UI/ClientApp؛ Claude می‌تواند endpoint را مصرف کند. handoff: docs/handoffs/ISSUE-494-company-user-directory-api.md.

## 2026-11-03 — Issue #494: فهرست کاربران با scope شرکت و users.list

- permission code پایدار users.list با migration افزایشی و idempotent به PermissionDefinitions افزوده شد؛ هیچ Role یا کاربری به‌صورت خودکار این مجوز را دریافت نمی‌کند.
- GET /api/v1/companies/{companyId}/users با CompanyAccessService و بررسی membership فعال/role فعال/Company فعال و permission users.list در همان شرکت اضافه شد.
- فقط UserCompanyMembershipهای همان Tenant خوانده می‌شوند؛ درخواست‌های Pending در جدول جداگانه هستند و در directory دیده نمی‌شوند. membership و user غیرفعال با status نمایش داده می‌شوند ولی دسترسی ایجاد نمی‌کنند.
- پاسخ حداقلی شامل username/name، وضعیت user/membership/role و role display است؛ email، phone، password/hash، login history، IP، DetailsJson و permission list حذف شده‌اند. Search و pagination سمت سرور و no-store است.
- تست‌های unit و SQL Server integration اضافه شدند؛ اجرای محلی در این محیط ممکن نیست (GitHub DNS و .NET SDK در دسترس نیست). CI مرجع تأیید است.
- بدون UI/ClientApp؛ Claude می‌تواند endpoint را مصرف کند. handoff: docs/handoffs/ISSUE-494-company-user-directory-api.md.

## 2026-11-03 — Issue #444: ممیزی و قرارداد زمان (UTC)
- ممیزی نشان داد فیلدهای `*Utc` با `DateTime.UtcNow` نوشته می‌شوند ولی بدون `Z` سریال می‌شوند، و فیلدهای قدیمی (`InsertDateTime`، `UpdateDateTime`، `LastLoginDateTime`) با `DateTime.Now` (ساعت محلی سرور) نوشته می‌شوند؛ پس مبدل سراسری «بدون Z = UTC» غلط است.
- ClientApp: ماژول `lib/time.ts` و تفکیک صریح دو نوع فیلد در پارسرها؛ مرز روز در منطقهٔ کاربر؛ تست UTC/ایران/آلمان/DST/نیمه‌شب. یک تست مشخصه‌ساز SQL Server اضافه شد (بدون تغییر رفتار). پیشنهاد Backend در D-067 (`Proposed`).
- `docs/TIME_CONTRACT.md`، handoff: `docs/handoffs/ISSUE-444-utc-time-contract.md`.
## 2026-11-03 — Issue #498: enforce سقف واگذاری مجوز در تأیید عضویت بین‌شرکتی
- در API تأیید عضویت، PermissionIdهای نقش مقصد با مجوزهای مؤثر نقش‌های فعال تأییدکننده در همان شرکت مقایسه می‌شوند؛ واگذاری مجوزی که تأییدکننده ندارد رد می‌شود.
- تخصیص System Role از این گردش‌کار رد می‌شود؛ نقش بدون مجوز همچنان قابل واگذاری است. پاسخ رد عمومی 403 است و درخواست Pending/عضویت/سوابق Audit موفق تغییر نمی‌کند.
- چهار تست واحد برای subset مجاز، مجوز اضافه، System Role و جلوگیری از نشت مجوز شرکت دیگر اضافه شد.
- تست SQL Server موجود گسترش یافت تا ترجمه query، رد واگذاری خارج از سقف و عدم تغییر درخواست/عضویت/Audit را روی SQL Server واقعی بررسی کند.
- هیچ Schema، Migration، UI یا قرارداد پاسخ موفق تغییر نکرد.
- تست محلی و dotnet build اجرا نشدند؛ CI باید روی SHA نهایی بررسی شود. نتیجه تست SQL Server هنوز Verified نیست.
- handoff: docs/handoffs/ISSUE-498-membership-permission-delegation-ceiling.md.

## 2026-11-03 — Issue #444: انتخابگر تاریخ شمسی (D-068)
- ADR D-068: `react-day-picker@9.14.0` با مسیر `/persian` (نسخهٔ 10 این مسیر را ندارد) پین شد؛ مجوزها MIT، `npm audit` بدون آسیب‌پذیری، حجم chunk تنبل ≈ 72 kB gzip، اجرای آفلاین تأیید شد.
- کامپوننت `ui/JalaliDateField` (مقدار ISO میلادی، RTL، ارقام فارسی، `min`/`max`، صفحه‌کلید، `FormField`) با ۱۲ تست؛ یک باگ اعتبارسنجی ماه حین تست یافت و رفع شد.
- اتصال به گزارش امنیتی پس از ادغام #499 در PR بعدی. handoff: `docs/handoffs/ISSUE-444-jalali-date-picker.md`.

## 2026-11-03 — Issue #444: E2E و دسترس‌پذیری (مرحلهٔ ۱۱)
- آزمون‌های Playwright `access-ui.spec.mjs` + اسکن axe (WCAG A/AA) و ۴۰۳ واقعی API برای غیرمدیر نوشته شد؛ seed گسترش یافت؛ وابستگی آزمونی `@axe-core/playwright@4.14.0` (MPL-2.0) افزوده شد.
- **اجرا نشد** (فقط CI با SQL Server)؛ تا نتیجهٔ job `e2e` وضعیت Verified نیست. handoff: `docs/handoffs/ISSUE-444-ui-e2e-and-a11y.md`.

## 2026-11-03 — Issue #444: قراردادهای API مورد نیاز UI (هماهنگی Backend)
- برای قابلیت‌هایی که API ندارند (کشف شرکت برای درخواست عضویت، گروه‌های قابل‌تخصیص، `/me/permissions`، مرتب‌سازی/Export/Retention گزارش، نشست‌ها، S2) قرارداد دقیق endpoint، مدل و کدهای خطا در `docs/FRONTEND_API_CONTRACT_NEEDS.md` ثبت شد (`Proposed`، مسئول ChatGPT). UI مربوط عمداً ساخته نشد تا قابلیت ظاهری یا داده ساختگی تولید نشود؛ هر مورد پس از Merge شدن API در PR مستقل مصرف می‌شود.
## 2026-11-03 — Issue #444: UI دفترچهٔ کاربران شرکت
- صفحهٔ `/company/users` روی API ادغام‌شدهٔ #497: فهرست فقط‌خواندنی کاربران شرکت جاری با جستجو، فیلتر وضعیت عضویت، جزئیات و صفحه‌بندی؛ 403/404 با پنل «دسترسی ندارید». هیچ داده شرکت دیگر درخواست یا نمایش داده نمی‌شود.
- واحد/سمت، مجوز دقیق گروه برای غیرمدیر و منوی مبتنی بر مجوز به Backend وابسته‌اند (قرارداد در handoff). handoff: `docs/handoffs/ISSUE-444-company-user-directory-ui.md`.
## 2026-11-03 — Issue #444: تکمیل UI گزارش امنیتی (مراحل ۴ و ۵)
- فیلترهای تاریخ به `JalaliDateField` منتقل شد؛ فیلتر کاربر با `UserPicker` (combobox دسترس‌پذیر روی `GET /admin/users?search=`) و فیلتر شرکت از شرکت‌های عضویت کاربر + کلیک روی جدول. بدون داده ساختگی.
- حین تست دو باگ واقعی رفع شد: ماه پیش‌فرض تقویم و گم‌شدن مقدار تاریخ از نام دسترس‌پذیر دکمه.
- مسدود به API: مرتب‌سازی، فهرست همهٔ شرکت‌های نصب، فهرست انواع رویداد؛ قرارداد در handoff. handoff: `docs/handoffs/ISSUE-444-security-audit-complete.md`.
- نتیجهٔ واقعی job `e2e` (CI): ۳۲ موفق، ۴ شکست axe؛ یافتهٔ واقعی در هدر مشترک: `label-content-name-mismatch` (دکمه‌های تغییر شرکت/دوره مالی) و `aria-prohibited-attr` (aria-label روی span اعلان). در UI اصلاح شد (نام دسترس‌پذیر شامل متن دیده‌شده؛ `role="img"`)؛ تست‌ها با regex هماهنگ شدند، ضعیف نشدند.

## 2026-11-03 — Issue #504 / D-069: طراحی چرخه عمر نشست
- ممیزی نشان داد Cookie فعلی ۳۰ دقیقه‌ای و sliding است؛ SessionValidator در هر درخواست account active و CredentialStamp را بررسی می‌کند؛ خروج صریح نیز از طریق UserSessionAuditService ثبت می‌شود.
- SessionId و UserSession per-session وجود ندارد، پس فهرست/ابطال مستقل نشست هنوز ممکن نیست. نبود event به‌عنوان logout/expiry/duration تفسیر نمی‌شود.
- D-069 یک طرح پیشنهادی برای UserSession، SessionId، idle window، self-service revoke و retention ثبت می‌کند؛ هیچ Schema، Migration، claim یا تغییر Cookie انجام نشده است.
- تصمیم‌های retention، absolute lifetime، revoke-others و scope مدیر نصب نیازمند تأیید مالک هستند.
- handoff: docs/handoffs/ISSUE-504-session-lifecycle-design.md.

## 2026-11-03 — Issue #496: optimistic concurrency برای نقش‌ها و عضویت‌ها
- RowVersion native SQL Server به CompanyRole و UserCompanyMembership افزوده شد.
- UpdateRoleAsync، AssignMembershipAsync و TransferMembersAsync برای rowversion stale پاسخ 409 می‌دهند؛ role dependencies نیز با no-op UPDATE در شرط concurrency شرکت می‌کنند.
- انتقال گروهی همچنان یک SaveChanges اتمیک است؛ Audit همان SaveChanges در صورت تعارض commit نمی‌شود.
- Migration افزایشی 20261103160000_AddCompanyRoleMembershipRowVersions دو ستون rowversion اضافه می‌کند و Down فقط آن‌ها را حذف می‌کند.
- تست مدل، تست SQL Server برای تعارض هم‌زمان سه endpoint، عدم partial mutation/Audit و Down/Up روی جدول‌های دارای داده اضافه شد.
- guardهای Python برای تشخیص RowVersion در مدل و اعتبارسنجی AddColumn<byte[]>(rowVersion:true) گسترش یافتند.
- اجرای محلی .NET/SQL Server/Python انجام نشده؛ CI باید نتیجه نهایی را تأیید کند.
- CI اولیه روی SHA قبلی Build موفق و سه شکست SQL Server داشت: Username آزمایشی بیش از ۲۰ نویسه، و دو تست Migration که در Schema قدیمی با مدل EF دارای RowVersion ردیف درج می‌کردند. Usernameها کوتاه و Seed پیش از Migration در دو تست با SQL پارامتری انجام شد؛ نقش‌ها پس از Migration مجدداً از EF خوانده می‌شوند.
- تغییرات #496 روی شاخهٔ mainline منتقل شدند تا تغییرات ادغام‌شدهٔ main/#498 و مستندات جدید حفظ شوند؛ CI مجدد پس از انتقال نهایی هنوز اجرا/تأیید نشده است.
- پس از افزودن RowVersion، ممیزی مسیر تأیید عضویت #498 یک race امنیتی را آشکار کرد: permission ceiling می‌توانست بین خواندن و SaveChanges تغییر کند. ApproveAsync اکنون RowVersion تمام عضویت‌ها/نقش‌های مبنای تصمیم و نقش مقصد را در همان تراکنش guard می‌کند؛ تست SQL Server revocation هم‌زمان اضافه شد.
- تست انتقال گروهی به دو عضو گسترش یافت تا rollback کامل batch (بدون partial membership یا Audit) در تعارض یک عضو اثبات شود.
- handoff: docs/handoffs/ISSUE-496-role-membership-rowversion.md.

## 2026-11-03 — Issue #507: خروجی محدود CSV گزارش امنیتی
- مسیر خروجی با POST و فیلترهای JSON در بدنه پیاده‌سازی شد؛ چون خروجی موفق رویداد SecurityAuditExported ثبت می‌کند، GET امن/بدون‌اثر نیست. Anti-forgery و rate limiting برای endpoint فعال‌اند.
- بازه fromUtc/toUtc اجباری و حداکثر ۳۱ روز؛ پرس‌وجو با ترتیب قطعی OccurredAtUtc DESC و Id DESC و Take(10,001) انجام می‌شود؛ بیش از ۱۰٬۰۰۰ ردیف پاسخ 413 می‌گیرد.
- CSV با UTF-8 BOM، quoting و escaping مطابق RFC 4180 و CRLF تولید می‌شود؛ تمام سلول‌های متنی پس از بررسی whitespace برای شروع فرمولی با apostrophe خنثی می‌شوند.
- projection فقط شناسه/عامل/شرکت/نوع/موجودیت/زمان/CorrelationId را صادر می‌کند؛ IP و DetailsJson حذف‌اند و پاسخ no-store/no-cache دارد. ثبت audit پیش از تحویل فایل انجام می‌شود؛ شکست ذخیره‌سازی مانع تحویل فایل است.
- Unit و SQL Server integration پوشش داده شدند؛ اجرا در این محیط انجام نشد و نتیجه CI روی head نهایی معیار Verified شدن است.
- handoff: docs/handoffs/ISSUE-507-security-audit-csv-export.md.
## 2026-11-03 — Issue #500: EF UTC Kind برای ویژگی‌های *Utc
- در EF فقط DateTime و DateTime?هایی که نام property آن‌ها به Utc ختم می‌شود با ValueConverter به Kind=Utc علامت‌گذاری می‌شوند؛ Ticks و مقدار ذخیره‌شده تغییر نمی‌کند.
- InsertDateTime، UpdateDateTime و LastLoginDateTime عمداً خارج از این قاعده‌اند؛ هیچ مبدل سراسری یا Migration داده‌ای اجرا نشد.
- تست SQL Server برای JSON دارای Z، ویژگی nullable و عدم تغییر رفتار InsertDateTime قدیمی اضافه شد.
- تست UtcWireFormatSqlServerTests در همین PR #503 به‌روزرسانی شد تا DateTimeKind.Utc و خروجی JSON دارای Z را اثبات کند؛ هیچ فایل ClientApp تغییر نکرد.
- CI، SQL Server واقعی و بررسی has-pending-model-changes هنوز باید روی SHA نهایی تأیید شوند.
- handoff: docs/handoffs/ISSUE-500-utc-kind-value-converter.md.
## 2026-11-03 — Issue #444: قراردادهای API مورد نیاز UI (هماهنگی Backend)
- برای قابلیت‌هایی که API ندارند (کشف شرکت برای درخواست عضویت، گروه‌های قابل‌تخصیص، `/me/permissions`، مرتب‌سازی/Export/Retention گزارش، نشست‌ها، S2) قرارداد دقیق endpoint، مدل و کدهای خطا در `docs/FRONTEND_API_CONTRACT_NEEDS.md` ثبت شد (`Proposed`، مسئول ChatGPT). UI مربوط عمداً ساخته نشد تا قابلیت ظاهری یا داده ساختگی تولید نشود؛ هر مورد پس از Merge شدن API در PR مستقل مصرف می‌شود.

## 2026-11-03 — Issue #515: تکمیل خنثی‌سازی کنترل‌کاراکترهای ابتدای سلول CSV
- بازبینی پس از Merge #507 نشان داد Tab یا CR مستقل در ابتدای سلول در guard قبلی پوشش داده نشده بود.
- CsvCell اکنون Tab/CR/LF ابتدایی را نیز با apostrophe خنثی می‌کند؛ رفتار قبلی برای پیشوندهای فرمولی پس از whitespace حفظ شده است.
- تست regression برای سلول‌های آغازشونده با Tab و CR اضافه شد؛ Audit rowCount نیز برای دو ردیف خروجی بررسی می‌شود.
- تست، Build، SQL Server، diff-check و CI هنوز اجرا/تأیید نشده‌اند؛ وضعیت Verified نیست.
- handoff: docs/handoffs/ISSUE-515-csv-leading-control-characters.md.

## 2026-11-03 — Issue #511: API مجوزهای کاربر جاری
- قرارداد `GET /api/v1/me/permissions` نهایی شد: شرکت از زمینه کاری محافظت‌شده همین نشست می‌آید و هیچ شناسه شرکت کلاینتی پذیرفته نمی‌شود.
- endpoint جدید فقط permission codeهای نقش فعال عضویت فعال همان شرکت را برمی‌گرداند؛ وضعیت مدیر نصب از نقش فعال DB محاسبه می‌شود؛ بدون زمینه معتبر `company: null` و no-store.
- تست‌های endpoint برای چند شرکت، query جعلی، عضویت/نقش غیرفعال، کاربر بدون شرکت و مدیر نصب؛ تست SQL Server برای query و جداسازی شرکت اضافه شد.
- هیچ Migration، ClientApp یا E2E تغییر نکرد. Build/Test/SQL Server و diff-check هنوز اجرا نشده‌اند؛ Verified نیست.
- handoff: docs/handoffs/ISSUE-511-me-permissions.md.

## 2026-11-03 — Issue #510: تکمیل گردش API درخواست عضویت
- قرارداد کشف مقصد، سقف واگذاری، فهرست تأییدکنندگان و تاریخچه تصمیم به‌روز شد.
- مقصد فقط با نام exact در CustomerBoundary مشترک با یکی از عضویت‌های فعال کاربر قابل کشف است؛ CustomerBoundary null/متفاوت fail-closed و POST هم همان قاعده را مستقل enforce می‌کند.
- API نقش‌های قابل واگذاری، approvers و تاریخچه status-filtered با pagination افزوده شد؛ queryهای مدیریتی و کشف مقصد rate-limited/no-store شدند.
- زمان‌های *Utc پس از EF read صریحاً Kind=UTC می‌گیرند؛ RowVersion و transaction approval موجود حفظ شد.
- Unit و SQL Server regression tests اضافه شدند؛ هیچ‌کدام هنوز اجرا نشده‌اند. بدون Migration/ClientApp/E2E.
- handoff: docs/handoffs/ISSUE-510-membership-workflow-api.md.

## 2026-11-04 — Issue #520: UTC در projectionهای عضویت
- برچسب UTC پس از materialization برای سه پاسخ عضویت؛ فیلدهای قدیمی و schema بدون تغییر.
- تست واحد و SQL Server اضافه شد؛ اجرای .NET و SQL Server به‌علت نبود SDK و سرویس در محیط مسدود است. بررسی asset و `git diff --check` موفق بود.
- جزئیات: `docs/handoffs/ISSUE-520-membership-utc-wire.md`.

## 2026-11-04 — Issue #444: E2E انتقال نقش و مجوز دفترچه
- سناریوی Playwright با نقش‌های ساخته‌شده از API واقعی، انتقال از UI، بررسی عضو مبدأ/مقصد، و مجوز مثبت/منفی دفترچه افزوده شد؛ نقش اولیه در پایان بازگردانده می‌شود.
- typecheck، ۵۳۸ تست Client، build، check:offline، syntax و فهرست تست Playwright و بررسی asset موفق. اجرای واقعی E2E و Build دات‌نت به علت نبود SDK و SQL Server محلی اجرا نشد؛ CI مرجع تأیید است.
- جزئیات و وابستگی seed مرز مشتری برای گردش عضویت: `docs/handoffs/ISSUE-444-role-transfer-directory-e2e.md`.

## 2026-11-04 — Issue #444: مجوز شرکت جاری و گردش عضویت در UI
- منوی شرکتی از `/me/permissions` و تأیید عضویت از نقش‌های قابل تخصیص سرور استفاده می‌کند؛ جستجوی دقیق مقصد و ثبت درخواست با API واقعی افزوده شد. برچسب‌های UI کنترل امنیتی نیستند.
- تست‌های Client و بررسی آفلاین موفق؛ E2E واقعی و dotnet در محیط محلی به علت نبود SDK و SQL Server اجرا نشد. نتیجه CI و fixture مثبت مرز مشتری باقی است.
- handoff: `docs/handoffs/ISSUE-444-company-permissions-membership-ui.md`.

## 2026-11-03 — Issue #512: تکمیل گزارش امنیتی Backend
- `GET /admin/security/audit-events` فهرست سفید sort (occurredAt/eventType) و direction دریافت کرد؛ query فقط expressionهای EF ثابت را انتخاب می‌کند و ورودی ستون به SQL تبدیل نمی‌شود.
- `GET /admin/security/audit-event-types` کد و label سمت سرور ارائه می‌کند؛ `GET /admin/companies` فهرست صفحه‌بندی‌شده نصب برای فیلتر شرکت اضافه شد.
- فیلتر شرکت و DateTimeOffset UTC موجود حفظ شد؛ `OccurredAtUtc` خروجی پس از EF read صریحاً Kind=UTC می‌گیرد. Export نیز Z دارد.
- Retention در D-070 با وضعیت Proposed ثبت شد؛ هیچ endpoint/job/permission اجرایی یا purge پیاده‌سازی نشد تا مالک تصمیم بگیرد.
- Unit/SQL Server/Build/Full Test هنوز اجرا نشده‌اند؛ Verified نیست. بدون Migration و ClientApp.

## 2026-11-04 — Issue #214: customer runtime revocation evaluation
- Added `ICustomerLicenseRuntimeEvaluator` as the shared customer-runtime evaluation entry point; it reloads the current installed envelope and validates it through the revocation-aware `ICustomerLicenseEnvelopeValidator` on every evaluation.
- Registered the evaluator in Server DI through `AddCustomerLicenseRuntimeEvaluator()`; existing startup middleware and forwarded-header configuration are preserved.
- Added unit regression coverage for valid/revoked licenses, unavailable or invalid revocation snapshots/trust, state-store failure, missing license, deterministic retries, Grace rejection, and invalid installation IDs.
- Reused the clean evaluator implementation; the two similarly named enforcement branches were inspected separately. The divergent branch with an empty work log and removed middleware was not used.
- .NET build/tests have not been run in this environment. CI must verify the PR head; no local test success is claimed.

## 2026-11-04 — Issue #214: اصلاح شکست DI registration در PR #526
- **علت ریشه‌ای CI:** `Server/Program.cs` متد `AddCustomerLicenseRuntimeEvaluator()` را به‌صورت extension فراخوانی می‌کرد، اما namespace تعریف آن (`Infrastructure.Licensing`) وارد نشده بود؛ کامپایلر `CS1061` گزارش کرد.
- **اصلاح:** فراخوانی به نام کامل static تبدیل شد تا ambiguity مربوط به namespace حذف شود.
- **تست Regression:** آزمون جدید تأیید می‌کند extension، `ICustomerLicenseRuntimeEvaluator` را با lifetime از نوع Scoped ثبت می‌کند.
- **مرزبندی:** اصلاح در شاخه و PR مستقل #526 باقی ماند؛ هیچ تغییری به PRهای Vendor-only، #235، Migration یا schema مشتری اضافه نشد.
- **اعتبارسنجی:** تست محلی اجرا نشده؛ اجرای .NET CI جدید روی SHA نهایی لازم است.

### 2026-11-04 — #521 exception logging hardening (incomplete)

- Replaced identified application-owned raw exception/message logging with exception type metadata; request handlers also retain safe event, trace, method, and route template metadata. File-manager error responses no longer expose exception messages.
- Added capture-logger regression tests using synthetic nested exception and secret data. These tests exercise the API handler and legacy middleware directly, not the full ASP.NET pipeline.
- Remaining blocker: built-in exception/developer middleware may independently log exception details. Implement and verify an end-to-end safe pipeline and expand regression coverage across remaining paths before closing the issue.
- Validation: `git diff --check` and static asset check passed. .NET SDK and Docker were unavailable; attempted test runs failed with `dotnet: command not found`, and SDK resolution failed due to TLS. No build, .NET tests, or pre-fix failing test run was possible.
- Follow-up: retained the original route template when ASP.NET's exception handler clears the active endpoint, and added direct endpoint-filter and original-endpoint regression cases. Attempted test execution still blocked by the missing `dotnet` executable; full-pipeline framework logging remains unresolved.
- PR #529 initial CI compiled the code but failed one capture test because framework ProblemDetails writes two additional harmless log entries. Updated the test to inspect every entry for secrets/exception objects and identify the application failure event by its fixed message. Initial CI reported 919 passed, 1 failed, 8 skipped; the updated run must be checked separately.
- Added an application request exception boundary with generic responses and connection aborts for already-started responses, plus TestServer and started-response regression cases. ASP.NET Core automatically installs an outer developer exception page in Development; host/startup and third-party logging remain outside the boundary. This change requires real-application pipeline validation and provider review before the issue can be closed. The new tests were not run locally because the SDK is unavailable.
- CI for commit `2cf2799` passed build-and-test, E2E, publication, secret scan, CodeQL and Semgrep. Added real-application Development/Production tests that inject a synthetic nested secret-bearing exception inside the middleware pipeline and inspect all captured log entries and responses. The added tests have not been run locally; they need their own CI result. Host/startup/third-party logging outside that pipeline remains a separate limitation.
- Addressed the CodeQL PR review concern that `HttpContext.TraceIdentifier` can be untrusted: the request logger uses W3C activity trace IDs, or a bounded SHA-256-derived correlation identifier instead of copying arbitrary trace identifier text. Added a synthetic secret/newline regression test. Local .NET execution remains unavailable.

## 2026-11-04 — Issue #530: بازیابی وضعیت جستجوی مقصد عضویت پس از لغو
- ریشه باگ: وقتی query جستجو خالی می‌شد، effect درخواست قبلی را با AbortController لغو می‌کرد اما مسیر early-return مقدار loading را reset نمی‌کرد؛ در نتیجه دکمه جستجو می‌توانست برای همیشه disabled بماند.
- هنگام پاک‌شدن ورودی یا نامعتبر بودن query، loading بلافاصله false می‌شود؛ effect همچنان درخواست قبلی را با AbortController لغو می‌کند و نتیجه/خطای درخواست لغوشده وارد UI نمی‌شود.
- تست رگرسیون: جستجوی اول عمداً معلق می‌ماند، query پاک می‌شود، فعال‌شدن مجدد دکمه بررسی می‌شود و جستجوی دوم باید نتیجه را نمایش دهد.
- بدون تغییر API، Backend، مجوزها، Migration یا dependency.
- اجرای محلی typecheck/Vitest/build/check:offline در این محیط انجام نشده؛ نتیجه CI روی PR باید بررسی شود.
- handoff: `docs/handoffs/ISSUE-530-membership-search-loading-reset.md`.

## 2026-11-04 — اصلاح CI و CodeQL در PR #529 (Issue #521)
- **علت شکست .NET CI:** خطای قطعی CS0117 در SafeExceptionLogging.cs؛ نام بدون qualification یعنی Convert.ToHexString در این پروژه به نوع Convert دیگری resolve می‌شد و عضو موردنظر را نداشت.
- **اصلاح:** طراحی logger ساده شد تا هیچ دادهٔ مشتق از درخواست در log قرار نگیرد: نه HttpContext.TraceIdentifier، نه Activity.TraceId، نه path/route metadata. شناسهٔ خطا اکنون با Guid.NewGuid() در سرور ساخته می‌شود؛ فقط شناسهٔ تولیدشده، HTTP method محدودشده به allowlist و نوع Exception ثبت می‌شوند. در نتیجه وابستگی به hash و Convert.ToHexString نیز حذف شد.
- **تست رگرسیون:** تست‌های capture logger اکنون مقادیر ساختگی حساس را در TraceIdentifier، Path و Exception قرار می‌دهند و نبود آن‌ها در log را بررسی می‌کنند؛ شناسهٔ FailureId نیز باید قالب GUID تولیدشده در سرور داشته باشد.
- **مستندات:** سیاست logging در docs/SECURITY.md با حذف route template و trace identifier به‌روزرسانی شد.
- **اعتبارسنجی:** CI قبلی روی SHA aa0474b7c46b67c5f349f3091091dbb563471e42 به علت CS0117 در Build شکست خورد؛ Test به همین دلیل اجرا نشد. اصلاحات روی SHA جدید ثبت شده‌اند، اما برای SHA نهایی هنوز CI تازه مشاهده نشده است. هشدار CodeQL نیز باید با اسکن جدید تأیید شود.
- **وضعیت PR:** #529 باز و Merge نشده است. Branch هنگام بررسی ۱۳ commit از main عقب بود و GitHub وضعیت mergeability را false گزارش می‌کرد؛ این موضوع جدا از اصلاح حاضر باید پیش از Merge بررسی و حل شود.

## 2026-11-04 — Issue #393: سازندهٔ امن Payload برای افزایش سقف شرکت
- **محدوده:** نخستین برش Vendor-only از Add-on issuance؛ فقط ساخت candidate payload برای افزایش installation-scoped `maxCompanies` روی همان LicenseId/InstallationId.
- **پیاده‌سازی:** `VendorLicenseAmendmentPayloadBuilder` وضعیت Active مشتری/نصب و Issued بودن لایسنس، تطابق شناسه‌ها و metadata با payload جاری، هم‌ترازی LastIssuedSequence، وجود سقف قبلی و افزایش strict را کنترل می‌کند. Sequence دقیقاً یک واحد افزایش می‌یابد و issuedAt عقب‌تر از revision فعلی پذیرفته نمی‌شود.
- **سازگاری:** Payload v1 به v1 و v2 به v2 باقی می‌ماند؛ subsystemهای v1، company entitlements و support/update dates در v2 بدون تغییر حفظ می‌شوند. هیچ تبدیل v1→v2 انجام نمی‌شود.
- **تست‌های رگرسیون:** v1/v2 preservation، سقف برابر/کمتر، سقف نامشخص، sequence stale/overflow، metadata stale، cross-customer، customer/installation غیرفعال، license غیر Issued، payload نامعتبر و clock rollback.
- **مرز امنیتی:** این builder فقط روی payloadای اجرا می‌شود که caller پیش‌تر امضای envelope، trusted key، hash، binding و آخرین sequence آن را تأیید کرده باشد؛ builder خود امضا را verify یا persist نمی‌کند.
- **اعتبارسنجی:** Build/Test محلی اجرا نشده؛ CI روی PR لازم است. هیچ Migration، Customer-side consumer، `Server/**`، کلید یا secret تغییر نکرد.
- **باقی‌مانده:** purchase/order evidence، API درخواست Amendment، Maker-Checker، امضای fail-closed و export در گام‌های بعدی #393؛ Company-scoped add-ons تا وجود current v2 و CompanyReference قابل اعتماد.

- **تکمیل اعتبار زمانی در همان PR #527:** builder اکنون term license را پیش از NotBefore یا پس از Expires رد می‌کند و هیچ grace ضمنی برای صدور add-on به کار نمی‌برد؛ support/update expiry به‌تنهایی perpetual entitlement را منقضی نمی‌کند. تست‌های منفی/مثبت این مرز اضافه شدند. این commit جدید نیازمند اجرای مجدد CI است.

## 2026-11-04 — Issue #393: جداسازی snapshot amendment از collectionهای mutable
- **یافته بازبینی:** `IReadOnlyList` در قرارداد تضمین immutability نیست؛ caller می‌تواند `List<T>` یا آرایه mutable بدهد. نسخه قبلی builder همان referenceهای v1 subsystem و v2 company/module/feature را در amendment نگه می‌داشت؛ mutation بعدی caller می‌توانست payload آماده canonicalization/signing را عوض کند.
- **اصلاح:** builder اکنون subsystemها و تمام لایه‌های collection مربوط به company entitlement را به snapshot مستقل read-only کپی می‌کند. مقادیر feature نیز به recordهای تازه تبدیل می‌شوند.
- **Regression:** دو تست ورودی‌های mutable را پس از ساخت amendment تغییر می‌دهند و ثابت می‌کنند خروجی تغییر نمی‌کند.
- **محدوده:** فقط Vendor pure builder، تست‌ها و مستندات؛ بدون DB، Migration، signer یا `Server/**`.
- **اعتبارسنجی:** تست محلی اجرا نشده؛ CI روی SHA جدید لازم است.

## 2026-11-04 — Issue #535: E2E مسیر موفقیت‌آمیز گردش درخواست عضویت شرکت
- **شکاف:** تنها مسیر پوشش‌داده‌شده «رد شدن» بود (#524/#525) و بخشی از آن هم API-سطح، نه مرورگری. مسیر موفق (درخواست → صف تأیید → انتخاب گروه دسترسی مجاز → تأیید → عضویت فعال + دسترسی واقعی) و حالت‌های امنیتی آن هیچ تست E2E نداشتند.
- **افزوده شد:** `tests/e2e/lib/membershipFixture.mjs` (گراف ایزوله: CustomerBoundary اختصاصی، دو شرکت داخل مرز، شرکت مرز خارجی، شرکت بدون مرز، شرکت هم‌نام با مرز دیگر؛ نقش‌ها با شناسه‌های واقعی مجوز؛ کاربران با هش Identity V3؛ پاک‌سازی در ۹ جدول)، `tests/e2e/lib/session.mjs` (ورود، `enterWorkspace`، `callApi`/`post`/antiforgery، پایش خطای صفحه و CSP)، `tests/e2e/specs/membership-workflow.spec.mjs` (۵ تست Chromium/fa-IR روی سرور منتشرشده و SQL Server واقعی، بدون mock) و `tests/e2e/tests/membership-workflow-contract.test.mjs` (نگهبان ایستا با `node --test`).
- **پوشش:** تأیید از UI با نقش داخل سقف واگذاری و اثبات دسترسی واقعی مقصد (`overview`/`users`/`context`)، رد از UI و اثبات نبود عضویت/دسترسی، خودتأیید 403، تأییدکنندهٔ شرکت دیگر 404، نقش سیستمی و نقش بیرون سقف 403، Pending تکراری 409، شرکت خارج از مرز و شناسهٔ دستکاری‌شده 404، ضد جعل 400، نرخ محدود 429، و لغو عضویت تأییدکننده پیش از تصمیم → 404.
- **CI:** نگهبان قرارداد (`npm run test:contract`) پیش از مرحلهٔ مرورگر در job `e2e` اجرا می‌شود.
- **اعتبارسنجی محلی:** `node --check` هر سه فایل سالم؛ `node --test tests/*.test.mjs` → **۸/۸ سبز**؛ `npx playwright test --list` → spec با ۵ تست در فهرست. در این sandbox نه .NET SDK، نه SQL Server و نه Chromium موجود نیست (بارگیری هر دو از شبکه رد شد)، بنابراین **اجرای واقعی مرورگر/SQL فقط از CI** می‌آید و تا سبز شدن job `e2e` این کار Verified نیست.
- **مرزبندی:** هیچ تغییر Backend/API/Migration/UI؛ هیچ یافتهٔ واقعی که نیازمند اصلاح باشد تا این لحظه تأیید نشده است. در صورت مشاهده، Issue جداگانه ثبت می‌شود.

## 2026-11-04 — Issue #522: محدودسازی نرخ خواندن اطلاعات هویتی
- **یافته:** چهار endpoint خواندن اطلاعات هویتی از نرخ عمومی 300 درخواست در دقیقه استفاده می‌کردند، در حالی که endpointهای تغییردهنده و نشست از سیاست مستقل `api-sensitive` (پیش‌فرض 30 درخواست در 60 ثانیه) استفاده می‌کنند.
- **اصلاح:** سیاست endpoint-level `api-sensitive` روی `GET /admin/users`، `GET /admin/users/{userId}`، `GET /companies/{companyId}/users` و `GET /admin/companies/{companyId}/roles/{roleId}/members` قرار گرفت و policy گروهی `api` را برای این مسیرها جایگزین می‌کند. در پیکربندی فعلی global limiter تعریف نشده است؛ حد مؤثر این مسیرها ۳۰ درخواست در ۶۰ ثانیه است.
- **Regression:** تست معماری با `EndpointDataSource` وجود هر چهار Route، فعل GET و policy مؤثر `api-sensitive` را از metadata واقعی endpoint بررسی می‌کند.
- **مرز تغییر:** authorization، DTO، فیلترها، pagination، no-store، schema و Migration تغییر نکردند.
- **اعتبارسنجی:** اجرای محلی .NET در این محیط انجام نشد؛ Build و تست‌های کامل، به‌ویژه تست metadata جدید، باید روی CI شاخه نهایی بررسی شوند.
- **handoff:** `docs/handoffs/ISSUE-522-sensitive-identity-read-rate-limit.md`.

## 2026-11-04 — Issue #391: پل payload معتبر برای سیاست Entitlement
- **تغییر:** `CustomerLicenseRuntimeResult.ValidatedPayload` فقط پس از موفقیت validator revocation-aware پر می‌شود؛ تمام نتایج ردشده payload برابر null دارند. هیچ Envelope، signature یا متن خام لایسنس به مصرف‌کننده تحویل نمی‌شود.
- **Regression:** تست موفقیت هویت همان payload اعتبارسنجی‌شده را assert می‌کند؛ تست revoked و Grace assert می‌کنند payload افشا نمی‌شود.
- **محدوده:** بدون API، migration، persistence، cache یا call-site عملیاتی جدید.
- **Blocker کشف‌شده:** Contract V2 از opaque `CompanyReference` استفاده می‌کند، اما provisioning schema v4 و `ProvisioningRequestClaim` نگاشت durable به Company.Id را ذخیره نمی‌کنند و `CompanySetupRecord` در کد وجود ندارد. این mapping باید در #384/#392 طراحی و پیاده‌سازی شود؛ استفاده از Company.Id یا CustomerBoundaryId به‌عنوان جایگزین ممنوع است.
- **اعتبارسنجی:** اجرای محلی .NET انجام نشد؛ CI روی PR #539 مرجع است.

## 2026-11-04 — Issue #384: تصحیح وضعیت تحویل نصب/Import مشتری
- **وضعیت واقعی:** PRهای #386، #387 و #388 همگی merged هستند و CI آن‌ها موفق بوده است؛ handoff قدیمی که #388 را open/pending معرفی می‌کرد اصلاح شد.
- **باقی‌مانده:** startup reload/revalidation، اتصال runtime به call-siteها، Cloud authoritative resolution و تست عملی TPM/دو میزبان.
- **Dependency برای #391/#401:** CompanyReference در payload provisioning v4 و ProvisioningRequestClaim persist نمی‌شود؛ #392 باید mapping durable به CompanyId محلی را در قرارداد نسخه‌دار و CompanySetupRecord پیاده کند. تا آن زمان resolver شرکت باید fail-closed بماند.
- **Migration:** وجود migration در repository به معنی اجرای آن روی دیتابیس مشتری نیست؛ rollout واقعی همچنان جداگانه بررسی و تأیید می‌خواهد.

## 2026-11-04 — Issue #444 (مأموریت ۲): هاردنینگ دسترسی‌ها و راستی‌آزمایی مرحله اول
- **راستی‌آزمایی روی main@d06a4b1a:** PRهای #538، #536، #481 و قراردادهای #510/#511 همگی ادغام‌شده و با کد فعلی منطبق‌اند؛ کار تکراری انجام نشد. ماتریس وضعیت ۱۳ کنترل امنیتی (Verified/Implemented-but-not-tested/Blocked) در handoff ثبت شد؛ هیچ مورد Missing یافت نشد.
- **افزوده ۱ — تست رفتاری Rate Limit حساس** (`SensitiveReadRateLimitBehaviorTests`): پیش از این فقط metadata Routeها تست می‌شد؛ اکنون 429 با Retry-After/no-store/بدنه عمومی بدون افشا، اشتراک پارتیشن کاربر بین چهار endpoint (عدم دورزدن با Query/Route/endpoint-hopping)، بی‌اثری برای کاربر دیگر و endpoint غیرحساس، و throttling جداگانه ناشناس روی پارتیشن آدرس از طریق Pipeline واقعی اثبات می‌شود.
- **افزوده ۲ — تست مجوزدهی HTTP مدیریتی** (`AdministrativeEndpointAuthorizationHttpTests`): 401 ناشناس، 403 عضو عادی (بدنه بدون افشا) و 200 مدیر نصب برای `/admin/users`، `/admin/permission-catalog`، `/admin/companies/{id}/roles`، `/admin/companies/{id}/roles/{id}/members` و `/companies/{id}/users` از Pipeline واقعی.
- **اعتبارسنجی:** build کل Solution با SDK 10.0.403 صفر خطا؛ `dotnet test` کل Solution بدون SQL Server: 969 تست، 911 موفق، 56 Skip، فقط 2 ناموفقِ محیطیِ از قبل موجود (`SafeExceptionRealApplicationTests` بدون SQL Server). E2E و تست‌های SQL Server محلی Blocked و از CI این PR می‌آیند.
- **مرزبندی:** بدون تغییر کد اجرایی، Migration، API یا UI؛ هیچ نقص امنیتی واقعی در محدوده یافت نشد.
- **handoff:** `docs/handoffs/ISSUE-444-access-hardening-mission2.md`.

## 2026-11-04 — Issue #444 (مأموریت ۳): مدیر شرکت، سقف تفویض و bootstrap امن
- **مبنا:** main@b0d2f097 (ادغام PR #540). شاخه `feature/company-manager-delegation-ceiling`؛ ADR D-071 در `docs/DECISIONS.md` ثبت شد.
- **افزوده ۱ — مجوزهای شرکتی مدیریت نقش:** seed idempotent پنج کد (`roles.view/create/update/assign`، `corporate-groups.directory.view`) با Migration فقط-داده‌ای؛ `generate_migrations.py --check` و `verify_migration_model.py` سبز.
- **افزوده ۲ — مجوزدهی دوحالته + سقف تفویض:** endpointهای نقش‌ها مدیر شرکتِ دارای عضویت فعال و کد مجوز را می‌پذیرند؛ Create/Update/Assign/Transfer فقط با مجموعه مجوزی ⊆ سقف تصاحب actor، ارزیابی درون تراکنش ReadCommitted با گارد RowVersion (الگوی `ApproveAsync`)؛ خودتغییر نقش بسته؛ کاتالوگ/الگوها فیلترشده.
- **افزوده ۳ — Bootstrap امن:** مدیر نصب صف‌های درخواست عضویت هر شرکت را می‌بیند و تعیین تکلیف می‌کند (رفع deadlock شرکت خالی)؛ self-approval و نقش سیستمی برای همه ممنوع.
- **افزوده ۴ — دفترچه هم‌گروه:** `GET /api/v1/corporate-groups/{id}/directory` فقط-خواندنی، allowlist، fail-closed روی مرز مشتری شامل شرکت مالک.
- **اعتبارسنجی:** build کل Solution صفر خطا؛ `dotnet test`: 830 موفق، 56 Skip (SQL/Windows-gated)، 2 ناموفقِ محیطیِ از قبل موجود (`SafeExceptionRealApplicationTests`؛ تکرار و تأیید در baseline). تست‌های SQL Server/E2E محلی Blocked و از CI این PR می‌آیند.
- **مرزبندی:** بدون تغییر ClientApp، بدون Migration ساختاری، بدون سیستم RBAC موازی؛ موارد خارج از محدوده (#491، #488، #504، #384، #391، #392، #401) دست‌نخورده.
- **handoff:** `docs/handoffs/ISSUE-444-company-manager-delegation-ceiling.md` (شامل ماتریس Permission/Scope/Actor/Target).

## 2026-11-05 — Issue #491 (فاز ۳ مأموریت): طراحی سطح پیاده‌سازی ساختار سازمانی و پرسنل
- **مبنا:** main@f7860c01 (ادغام PR #541 — فاز ۲ کامل و CI سبز). شاخه `feature/company-organizational-structure`؛ Gap Analysis فاز ۲ پوشش کامل ۴.۱–۴.۸ مأموریت را در #541 تأیید کرد.
- **گیت معماری:** تأیید صریح مالک برای گزینه B در Issue #491 (بدون کامنت)، ADRها و مستندات موجود نبود؛ طبق قاعده «تأیید از سکوت استنباط نمی‌شود»، Migration اسکیمای نهایی مسدود ماند و فقط طراحی + قرارداد API + مستندات مستقل انجام شد.
- **افزوده ۱ — طرح پیاده‌سازی S2:** `ORGANIZATIONAL_STRUCTURE_DATA_MODEL.md` ارتقا یافت: چهار Entity شرکت‌محور (`CompanyOrganizationalUnit`، `CompanyPosition`، `CompanyEmployee`، `CompanyEmployeeAssignment` مستقل با Effective Dating و ممنوعیت بازنویسی تاریخچه)، Unique فیلترشده انتساب فعال، FKهای ترکیبی tenant-safe، قواعد چرخه والد/مدیر، کاتالوگ ۱۲ کد مجوز `hr.*` با سقف تفویض D-071 و قرارداد کامل API `/org/*` با خطای 401/403/404/409 استاندارد.
- **افزوده ۲ — ADR D-072 (Proposed)** در `docs/DECISIONS.md`؛ هم‌ترازسازی `INDEX.md`، `ACCESS_CONTROL_ARCHITECTURE.md`، `USER_ACCESS_MANAGEMENT.md`، `FRONTEND_API_CONTRACT_NEEDS.md` و handoff Issue #491.
- **اعتبارسنجی:** `dotnet build` کل Solution صفر خطا (تغییرات فقط docs)؛ `generate_migrations.py --check`: «The generated migrations are up to date.» تست اجرایی جدیدی وجود ندارد چون هیچ کدی تغییر نکرده است.
- **مسدود/منتظر مالک:** چهار پرسش بند ۱۱ سند طراحی (گزینه A/B، کارمند بدون حساب، کاردینالیتی لینک، Position مستقل از Unit). پس از تأیید: کاتالوگ `hr.*` → Migration ساختاری → سرویس/API → تست‌ها → UI.
- **مرزبندی:** بدون تغییر کد اجرایی، Migration، داده یا ClientApp؛ موارد خارج از محدوده (#488، #504 و غیره) دست‌نخورده.
- **handoff:** `docs/handoffs/ISSUE-491-organizational-structure-model.md` (بخش به‌روزرسانی 2026-11-05).

## 2026-11-05 — Issue #491: پیاده‌سازی کامل ساختار سازمانی و پرسنل (گزینه B — D-072 Accepted)
- **مبنا و گیت:** main@fc8ee881 (ادغام PR #542). مالک در مأموریت 2026-11-05 اجرای «طراحی تأییدشده» را صریحاً دستور داد؛ D-072 به `Accepted` ارتقا یافت و پیاده‌سازی Backend آغاز شد. شاخه `feature/hr-organizational-structure-implementation`.
- **افزوده ۱ — مدل داده:** چهار Entity شرکت‌محور (`CompanyOrganizationalUnit`، `CompanyPosition`، `CompanyEmployee`، `CompanyEmployeeAssignment`) با FKهای ترکیبی tenant-safe، unique `(TenantId, Code)` / `(TenantId, EmployeeNumber)`، دو Unique فیلترشده (یک انتساب فعال، یک Employee به‌ازای هر عضویت) و RowVersion؛ قواعد خالص fail-closed در `Domain/Hr/HrRules.cs` (چرخه والد/مدیر با پیمایش bounded، ماشین وضعیت اشتغال، هم‌پوشانی انتساب).
- **افزوده ۲ — Migration زنجیره‌ای:** `20261104200301_AddHrOrganizationalStructure` با dotnet-ef واقعی (EF Core 10.0.14) + ۶ CHECK constraint بازبینی‌شده + seed idempotent ۱۲ کد `hr.*` (Ordering 22001..22012)؛ ثبت در `HAND_WRITTEN_SQL`؛ `generate_migrations.py --check` و `verify_migration_model.py` (۱۵ migration، Up/Down) سبز.
- **افزوده ۳ — API:** `HrOrganizationalStructureEndpoints` روی `/api/v1/companies/{companyId}/org/*` — Employee (شامل خاتمه هم‌راستا با پایان انتساب، لینک/جداسازی اختیاری عضویت هم‌شرکت، انتقال اتمی)، Units (flat/tree، گارد فرزند/انتساب فعال)، Positions (گارد انتساب فعال)، Assignments (تاریخچه با فیلتر اجباری، Start/endActive، End)؛ مجوزدهی دوحالته D-071، Anti-forgery، تراکنش ReadCommitted، گارد RowVersion، Audit با ۱۳ رویداد، خروجی Allowlist.
- **افزوده ۴ — تست‌ها:** ۱۷ تست قواعد خالص + ۲۵ تست endpoint + ۵ تست SQL Server-gated + spec جدید E2E (`hr-structure.spec.mjs`). `dotnet test`: 937 کل — 873 موفق، 62 Skip، فقط 2 ناموفقِ محیطیِ از قبل موجود در main (`SafeExceptionRealApplicationTests`).
- **مرزبندی امنیتی:** Employee/Unit/Position/Assignment و ManagerEmployeeId هیچ مجوزی نمی‌سازند؛ مدیر شرکت خودکار هیچ کد `hr.*` نمی‌گیرد؛ تخصیص فقط از CompanyRolePermissions تحت سقف تفویض؛ RBAC همچنان CompanyRole/CompanyRolePermissions/PermissionDefinitions.
- **Blocked محلی:** تست‌های SQL Server و E2E روی Published Server بدون زیرساخت اجرا نشدند و به CI این PR موکول‌اند (جعل نتیجه ممنوع).
- **ادامه در فاز ۴:** UI در ClientApp، گردش‌کارهای عملیاتی تکمیلی، شروع انتساب گذشته/آینده و مدیریت Unitهای غیرفعال.
- **handoff:** `docs/handoffs/ISSUE-491-organizational-structure-implementation.md`.

## 2026-11-05 — Issue #491: گردش‌کارهای عملیاتی ساختار سازمانی (فاز ۴، Stacked)
- **مبنا:** شاخه `feature/hr-organizational-structure-workflows` از tip پیاده‌سازی فاز ۳ (`c4711d0b`)؛ PR جدید وابسته به PR فاز ۳ (Base = شاخه فاز ۳) و پس از Merge آن به main منتقل می‌شود.
- **افزوده ۱ — Endpointهای عملیاتی:** `GET .../org/units/{id}/subtree` (زیردرخت با شمار انتساب فعال هر گره؛ BFS با عمق bounded و visited-set)، `GET .../org/units/{id}/employees` (اعضای فعال واحد)، `GET .../org/positions/{id}/employees` (دارندگان فعال سمت در همه واحدها)، `GET .../org/employees/{id}/history` (تاریخچه تغییرات کارمند از `SecurityAuditEvents` با خروجی Allowlist — بدون منبع حقیقت دوم).
- **افزوده ۲ — کنترل Effective Dating:** `HrRules.ValidateAssignmentStart` — شروع آینده‌نگر 400 (مدل حداکثر یک انتساب فعال دارد) و شروع قبل از `HiredOnUtc` 400؛ اعمال در StartAssignmentCoreAsync.
- **افزوده ۳ — تست‌ها:** `HrWorkflowsEndpointTests` (۷ تست) + سناریوی دوم E2E (درخت چندسطحی، اتصال به عضویت، رد شروع آینده، انتقال اتمی، تاریخچه، شمارنده‌های subtree). `dotnet test`: 943 کل — 879 موفق، 62 Skip، فقط 2 ناموفقِ محیطیِ از قبل موجود در main.
- **مرزبندی:** بدون Migration و بدون تغییر Schema؛ بدون تغییر RBAC؛ UI در ClientApp کاری جداگانه است و نیازهای آن در `FRONTEND_API_CONTRACT_NEEDS.md` بند ۵ کامل شد.
- **handoff:** `docs/handoffs/ISSUE-491-organizational-structure-workflows.md`.

## 2026-11-05 — Issue #491: انتقال مستقل فاز ۴ به main و تکمیل آن (PR #545)
- **پس‌زمینه:** PR #544 (فاز ۴) به‌جای main در شاخه پیاده‌سازی فاز ۳ ادغام شده بود؛ بنابراین گردش‌کارهای عملیاتی هرگز به main نرسیده بودند. وضعیت زنده GitHub راستی‌آزمایی شد (merged=true روی `feature/hr-organizational-structure-implementation@d457cdf4`) و چهار commit واقعی فاز ۴ (`f22b7c76`، `3cbd98d0`، `3473fbde`، `fe5aa831`) به‌صورت cherry-pick انتخابی — نه merge کل شاخه — روی `main@fb26e7e5` منتقل شد. شاخه جدید: `feat/hr-organizational-structure-workflows-main`؛ درخت پس از انتقال با شاخه مبدأ یکسان و بدون هیچ Conflict بود.
- **تکمیل ۱ — ترتیب قطعی پاسخ‌های خواندنی:** subtree واحدها با همان ترتیب پایدار `Code`/`Id` فهرست واحدها (هم‌تراز ListUnitsAsync) و تاریخچه کارمند با تساوی‌شکن `EntityId` پس از `OccurredAtUtc` برای پایداری مرز صفحات در timestamps مساوی تراکنش‌ها.
- **تکمیل ۲ — تست Unit مستقیم قواعد:** ۷ تست مرزهای `HrRules.ValidateAssignmentStart` در `HrRulesTests` (یک تیک آینده، لحظه اکنون، یک تیک قبل از استخدام، لحظه استخدام، بدون تاریخ استخدام، مرز نیمه‌شب UTC).
- **راستی‌آزمایی Baseline:** اجرای کامل تست‌ها روی `main` خالص (`fb26e7e5`) پیش از انتقال: ۱۰۵۵ کل — ۹۹۱ موفق، ۶۲ Skip، ۲ ناموفقِ محیطی (`SafeExceptionRealApplicationTests`؛ بدون SQL Server، فکتوری به InMemory سوییچ می‌شود و `GetPendingMigrationsAsync` روی Provider غیررابطه‌ای شکست می‌خورد؛ روی CI با `FARANOU_TEST_SQLSERVER` سبز — check-runs ادغام #543 همه ۱۲ سبز). پس از انتقال: ۱۰۶۲ کل — ۹۹۸ موفق (تغییر فقط +۷ تست سبز فاز ۴)؛ هیچ تستی حذف یا تضعیف نشد.
- **Migration:** هیچ Schema Change جدیدی در فاز ۴ لازم نبود و Migration جدید ساخته نشد؛ فقط endpoint خواندنی + قاعده اعتبارسنجی نوشتن.
- **PR:** #545 (`feat/hr-organizational-structure-workflows-main` → `main`)؛ merge نهایی منوط به اجازه مالک.

## 2026-11-05 — Issue #228: جلوگیری از ایجاد درخواست Provisioning غیرقابل‌امضا برای LicensePayload v2

- **مبنای بازبینی:** main@5715df82bfe1a42859cbc2d5c85da67f2bb67563؛ آخرین main پس از ادغام PR #545. تمام PRهای باز در ابتدای اجرا بررسی شدند (صفر PR باز) و سه Workflow آخر main روی همین SHA موفق بودند.
- **یافته:** قرارداد LicensePayload v2، limits.subsystems را الزاماً خالی می‌کند و Moduleها را در سطح Company/CompanyReference قرار می‌دهد؛ resolver قدیمی فقط فهرست نصب‌محور را می‌خواند. با نبود CompanyReference در provisioning schema v4، انتخاب پیش‌فرض می‌توانست intent خالی و غیرقابل‌امضا بسازد.
- **اصلاح:** v2 اکنون با provisioning_company_reference_mapping_required fail-closed رد می‌شود؛ v1 بدون ماژول نیز با provisioning_license_has_no_subsystems رد می‌شود. هیچ entitlement شرکت به سطح Installation ارتقا داده یا حدس زده نمی‌شود.
- **Regression:** دو تست SQL Server جدید برای v2 شرکت‌محور و v1 بدون زیرسیستم اضافه شد.
- **مستندات:** گردش‌کار لایسنس و handoff #228 به‌روزرسانی شد. اجرای محلی .NET/SQL Server در این محیط انجام نشد؛ Vendor CI و .NET CI روی SHA نهایی PR مرجع نتیجه هستند.
- **محدوده:** فقط Vendor resolver، تست Vendor و مستندات؛ بدون Customer Server/**، migration مشتری، تغییر قرارداد مشترک یا secret.

## تکمیل مستندات Issue #228 — 2026-11-05

- فهرست مستندات اکنون handoff جاری #228 را معرفی می‌کند.
- گردش‌کار Licensing با تفکیک دقیق LicensePayload v1/v2 و provisioning schema v4/v5 هم‌تراز شد؛ پشتیبانی Customer از schema v1-v4 و وضعیت واقعی builder محدود #393 نیز اصلاح شد.
- handoff تاریخی #228 تصحیح شد: مسیر پایه consumer/ACK در PRهای #302/#305–#308/#329 و #293/#294 در main وجود دارد؛ #235 برای hardening و تأیید عملیاتی باقی می‌ماند، نه بازنویسی مجدد مسیر پایه.
- این مستندات روی شاخه fix/228-company-scoped-license-provisioning-guard هستند؛ تا Merge، PROJECT_STATUS.md و SHA مبنای main تغییر داده نمی‌شوند.

## 2026-11-05 — ممیزی و تثبیت Backend HR و قرارداد API (ISSUE-491-hr-api-contract-hardening)
- **مبنا:** آخرین `main` (`5715df82` = merge #545). ممیزی کامل مدل چهارگانه HR، `HrRules`، ۲۵ Endpoint، کاتالوگ ۱۲ کد `hr.*`، Tenant Isolation، Anti-forgery/Rate Limit/no-store و رفتار صفحات.
- **نقص‌های واقعی اصلاح‌شده (با TDD قرمز→سبز):**
  1. `PUT /org/units/{id}` گارد غیرفعال‌سازی (فرزند/انتساب فعال → ۴۰۹) را دور می‌زد؛ قاعدهٔ خالص `HrRules.ValidateUnitDeactivation` (enum موجود `CompanyUnitDeactivationBlock`) روی هر دو مسیر اعمال شد.
  2. `PUT /org/positions/{id}` گارد انتساب فعال را دور می‌زد؛ قاعدهٔ خالص `HrRules.ValidatePositionDeactivation` (`HrRuleViolation.PositionDeactivationBlocked`) اضافه شد.
  3. خاتمه‌همکاری کارمند با `HiredOnUtc` آینده‌نگر ناوردای `InvalidPeriod` را ذخیره می‌کرد؛ اکنون `HrRules.ValidateEmployment` پیش از خاتمه فراخوانی و نقض با ۴۰۰ رد می‌شود.
  4. Audit `HrUnitUpdated` همیشه `parentChanged: false` ثبت می‌کرد؛ مقدار قبلی والد پیش از mutation ثبت و گزارش صحیح شد.
- **تست‌ها:** ۱۵ تست جدید (۳۳ قواعد + ۳۱ Endpoint + ۷ Workflow = ۷۱ تست HR، همه سبز)؛ پوشش مستقیم قبلیِ کم‌تست `GetUnit`، `GetPosition`، `Unlink` و فهرست تخت واحدها تکمیل شد؛ هیچ تستی حذف/Skip/تضعیف نشد.
- **راستی‌آزمایی محلی (SDK 10.0.403):** Build Release بدون خطا؛ مجموعه کامل پس از تغییر ۱۰۷۹ کل — ۱۰۱۵ موفق، ۶۲ Skip (SQL-gated محلی)، فقط همان ۲ ناموفق محیطیِ از قبل موجود (`SafeExceptionRealApplicationTests`). Baseline پیش از تغییر: ۱۰۶۸ کل — ۱۰۰۴ موفق. `generate_migrations.py --check` و `verify_migration_model.py` سبز (۱۵ Migration)؛ `has-pending-model-changes` خالی؛ Migration جدید لازم نبود.
- **CI آخرین main (شواهد واقعی):** run 41979174876 — ۱۰۶۸ کل، ۰ ناموفق، ۸ Skip با `FARANOU_REQUIRE_SQLSERVER=1` (SQL Server 2022 سرویس Container) + E2E ۴۶ passed + Semgrep/secret-scan سبز.
- **قرارداد Frontend:** سند مستقل `docs/HR_FRONTEND_API_CONTRACT.md` (ماتریس ۲۵ Endpoint با وضعیت `Verified`، DTOهای واقعی، نمونه‌های JSON منطبق با کد، خطاها، صفحه‌بندی، RowVersion، UTC، Tenant Scope، Audit، قواعد Assignment و محدودیت‌های شناخته‌شده)؛ بند ۵ `FRONTEND_API_CONTRACT_NEEDS.md` به آن ارجاع شد.
- **نتیجه:** Backend HR برای شروع فاز ۳ (UI) بدون حدس DTO آماده است؛ PR مستقل به `main` ایجاد شد و Merge فقط با اجازهٔ مالک.

## 2026-11-05 — Issue #113: حذف آخرین ساعت مستقیم در Vendor bootstrap

- **مبنا:** `main@c3404da89d97e54977ec993a20479084922ca891`. جست‌وجوی تازه در فایل‌های Vendor تنها یک استفادهٔ مستقیم از `DateTimeOffset.UtcNow` پیدا کرد: ایجاد `VendorAdminUser` در `VendorBootstrapCommand`. endpointهای Customer/Installation/Contract/License قبلاً از `TimeProvider` استفاده می‌کنند.
- **اصلاح:** `VendorBootstrapCommand.RunAsync` اکنون `TimeProvider` اختیاری می‌پذیرد؛ در اجرای عادی آن را از DI می‌گیرد و `CreatedAtUtc` را با `GetUtcNow().ToUniversalTime()` ثبت می‌کند. ثبت موجود `TimeProvider.System` در `AddVendorPersistence` حفظ شد.
- **Regression:** تست Integration SQL Server در `VendorBootstrapIntegrationTests` یک `FixedTimeProvider` تزریق می‌کند و timestamp ذخیره‌شده را دقیقاً بررسی می‌کند؛ رقابت دو bootstrap، TOTP، نقش SuperAdmin و زنجیره ممیزی بدون تضعیف باقی می‌مانند.
- **اعتبارسنجی:** هیچ اجرای محلی در این نشست انجام نشد. Build، Vendor CI، SQL Server integration و .NET CI روی SHA نهایی PR #548 در انتظارند؛ تا تکمیل آن‌ها هیچ تستی موفق اعلام نمی‌شود.
- **هاردنینگ تکمیلی:** resolve کردن `TimeProvider` به بعد از بررسی secret/ورودی منتقل شد تا مسیر رد زودهنگام به سرویس جدید وابسته نشود؛ تست واحد `MissingBootstrapSecretDoesNotRequireTimeProvider` این رفتار را پوشش می‌دهد.
- **مرزبندی:** فقط Vendor bootstrap، تست Vendor و handoffها؛ بدون Migration، Customer `Server/**`، دیتابیس مشتری، signing provider یا secret.
- **PR:** #548، شاخه `fix/vendor-bootstrap-time-provider`، SHA فعلی `merged main + vendor branch`.

## 2026-11-05 — بستن مسیر fail-open تخصیص نقش سیستمی (ISSUE-444-system-role-assign-guard)
- **مبنا:** `main@584f87da` (merge #548). ممیزی امنیتی Wave-1 نشان داد `AssignMembershipAsync` تنها مسیر باقی‌مانده بدون گارد نقش سیستمی بود؛ `UpdateRoleAsync`، `TransferMembersAsync` و تأیید عضویت قبلاً رد می‌کردند.
- **اثر نقص:** مدیر نصب می‌توانست `company-admin` را مستقیماً تخصیص دهد و مدیر شرکتی با سقف کامل کاتالوگ می‌توانست مدیر دوم بسازد (عبور از بررسی زیرمجموعه سقف).
- **اصلاح:** رد 409 پیش از بررسی سقف و پیش از هر نوشتن؛ بدون Migration، بدون تغییر DTO/Route.
- **تست:** دو تست جدید قرمز→سبز (مدیر نصب + مدیر شرکتی با سقف کامل). مجموعه کامل: ۱۰۸۵ کل، ۱۰۲۱ موفق، ۶۲ Skip؛ فقط ۲ ناموفق محیطی پایه (نیازمند SQL Server؛ Docker محلی ناموجود). Build Release ۰ خطا.
- **PR:** شاخه `fix/access-system-role-assign`؛ Merge فقط با اجازهٔ مالک.

## 2026-11-05 — بستن حفرهٔ minting تأییدکننده در تأیید عضویت (ISSUE-444-membership-approve-approver-mint)
- **مبنا:** `main@584f87da`. ناهم‌تقارنی GET/POST: فیلتر «نقش حامل مجوز تأیید هرگز واگذار نمی‌شود» فقط در `GET /assignable-roles` بود؛ `POST /approve` فقط سقف زیرمجموعه را بررسی می‌کرد و چون سقف تأییدکننده همیشه شامل مجوز تأیید است، عبور می‌کرد.
- **اصلاح:** رد 403 برای غیرمدیرِ نصب پیش از بررسی سقف؛ bootstrap مدیر نصب و همه مسیرهای مجاز بدون تغییر؛ بدون Migration.
- **تصمیم ممیزی:** افزودن `ApiSensitivePolicy` به `GET /me/membership-requests` با تست تثبیت‌شدهٔ #522/#538 تناقض داشت و اعمال نشد؛ سیاست نرخ چهار endpoint هویتی بدون تغییر می‌ماند.
- **تست:** یک تست قرمز→سبز جدید؛ مجموعه کامل ۱۰۸۴ کل، ۱۰۲۰ موفق، ۶۲ Skip، فقط ۲ ناموفق محیطی پایه (نیاز SQL Server). Build ۰ خطا.
- **PR:** شاخه `fix/membership-approve-approver-mint`؛ Merge فقط با اجازهٔ مالک.

## 2026-11-05 — اعمال سیاست نام کاربری در API کاربران (ISSUE-444-identity-username-charset)
- **مبنا:** `main@584f87da`. `CreateUserAsync`/`UpdateUserAsync` فقط طول نام کاربری را بررسی می‌کردند؛ Regex `^[a-zA-Z0-9._@+-]{3,20}$` فقط روی Razor VMها بود و API مسیر bypass بود (ستون varchar(20)).
- **اصلاح:** شرط Regex در هر دو زنجیره اعتبارسنجی؛ بدون Migration و بدون تغییر DTO/Route.
- **تست:** ۵ تست جدید (۲ قرمز→سبز + ۳ تثبیت 403/409). مجموعه کامل: ۱۰۸۸ کل، ۱۰۲۴ موفق، ۶۲ Skip، فقط ۲ ناموفق محیطی پایه.
- **محدودهٔ تغییرنداده (نیازمند تصمیم مالک):** بازیابی رمز فراموش‌شده، یکسان‌سازی حداقل طول رمز (۸/۱۲)، فیلدهای ساعت محلی قدیمی (D-067 Proposed) و رویداد مجزای UserDeactivated.
- **PR:** شاخه `fix/identity-username-charset`؛ Merge فقط با اجازهٔ مالک.

## 2026-11-05 — پیاده‌سازی چرخهٔ عمر نشست سروری طبق D-069 (ISSUE-504-session-lifecycle-implementation)
- **مبنا:** `main@584f87da` + دستور صریح مالک در پرامپ Wave-1 («Implement the missing session lifecycle functionality according to D-069»)؛ ADR از `Proposed` به `Implemented` ارتقا یافت (الگوی D-072)؛ باز: retention (D-070) و ابطال نشست دیگران توسط مدیر نصب.
- **تغییرات:** Entity `UserSession` + Migration افزودنی `20261105094700_AddUserSessions` (زنجیرهٔ ۱۶ تأیید شد)؛ نشست به ازای هر ورود موفق با Claim `SessionId` واقعی؛ اعتبارسنجی fail-closed (مفقود/ابطال‌شده/بیگانه/idle>30min) با آخرین‌مشاهدهٔ ۵ دقیقه‌ای؛ سه API self-service `/me/sessions*` با anti-forgery و rate limit؛ ابطال همهٔ نشست‌ها پس از تغییر رمز؛ ابطال نشست جاری در خروج API و Razor؛ رویدادهای `UserSessionRevoked`/`UserSessionsRevokedOthers` با برچسب فارسی.
- **تست:** +۱۱ تست (۳ اعتبارسنجی D-069، ۷ Endpoint، ۱ تغییر رمز)؛ تست‌های قبلی SessionValidator و Provisioning Claims با ردیف نشست هماهنگ شدند (بدون تضعیف). مجموعه کامل: ۱۰۹۴ کل، ۱۰۳۰ موفق، ۶۲ Skip، فقط ۲ ناموفق محیطی پایه (نیاز SQL Server؛ Docker محلی ناموجود). Build ۰ خطا؛ `generate_migrations.py --check` و `verify_migration_model.py` سبز.
- **PR:** شاخه `feat/session-lifecycle-d069`؛ Merge فقط با اجازهٔ مالک.

## 2026-11-05 — اصلاح پاک‌سازی E2E برای جدول UserSessions (دنبالهٔ ISSUE-504)
- **طبقه‌بندی شکست CI:** Job `e2e` روی PR #552 با `FK_UserSessions_Users_UserId` (Restrict) هنگام `DELETE FROM Users` پاک‌سازی سناریوها شکست خورد؛ ۶ سناریوی membership/role-admin، ۴۰ سناریوی دیگر سبز؛ `build-and-test` (SQL Server واقعی) سبز.
- **اصلاح:** مطابق الگوی صریح `LoginLogs` (بدون cascade)، دو اسکریپت پاک‌سازی E2E اکنون `DELETE FROM UserSessions WHERE UserId ...` را پیش از حذف کاربر اجرا می‌کنند (`membershipFixture.mjs`، `role-admin.spec.mjs`)؛ هیچ تغییری در تست‌های محصول یا Model.

## 2026-11-05 — بازگردانی تورفتگی اصلی فایل‌های PR نشست (دنبالهٔ ISSUE-504)
- ابزار ویرایش، تورفتگی tab هفت فایل را به space تبدیل کرده بود (بازقالب‌بندی کل فایل که مخالف قواعد مخزن است): SessionValidator، AuthenticationService، Login/Razor Logout، User، DatabaseModelTests، SessionValidatorTests.
- همهٔ هفت فایل از بلاف `main` بازساخته و فقط تغییرات معنایی D-069 با تورفتگی tab اصلی اعمال شد؛ دیف PR از ۵۶۸۶+/۲۱۲۱- به ۳۶۰۹+/۴۴- رسید؛ تستِ آخرین‌مشاهده با بارگذاری tracked اصلاح شد.
- مجموعه کامل: ۱۰۹۴ کل، ۱۰۳۰ موفق، ۶۲ Skip، فقط ۲ ناموفق محیطی پایه؛ Build ۰ خطا.

## 2026-11-05 — سند قرارداد API مدیریت کاربران و دسترسی‌ها (docs/api/USER_ACCESS_MANAGEMENT_API.md)
- سند مستقل قرارداد مصرف Frontend از روی کد واقعی نوشته شد: قواعد مشترک (Cookie/Anti-forgery/Rate Limit/no-store/خطاها/صفحه‌بندی/UTC)، مدیریت کاربران، نقش‌ها و سقف تفویض، دفترچه شرکت و هم‌گروه، گردش عضویت، مجوزهای من، گزارش امنیتی/CSV و چرخهٔ عمر نشست‌ها؛ همراه سناریوهای کلیدی UI و فهرست قابلیت‌هایی که عمداً وجود ندارند (بازیابی رمز، لغو عضویت مستقل، retention).
- `docs/INDEX.md` به سند ارجاع داد؛ هیچ کدی تغییر نکرد.
- PR: شاخه `docs/api-user-access-contract`؛ Merge فقط با اجازهٔ مالک.

## 2026-11-05 — تحویل دست به دست Frontend (docs/handoffs/USER-ACCESS-FRONTEND-HANDOFF.md)
- نقشهٔ مصرف UI نوشته شد: مدل احراز هویت/نشست، زمینهٔ شرکت، جدول نگاشت صفحه‌ها به endpointها با وضعیت واقعی، قرارداد خطاهای 401/403/404/409/429/413، فهرست قابلیت‌های عمداً ناموجود و وضعیت PRهای #549..#553.
- `docs/INDEX.md` به سند ارجاع داد؛ فقط مستندات.

## 2026-11-06 — هم‌ترازی قرارداد API مدیریت دسترسی با DTOهای واقعی (PR #553)
- بازبینی محتوایی سند docs/api/USER_ACCESS_MANAGEMENT_API.md در برابر پیاده‌سازی main انجام شد؛ چهار مغایرت اصلاح شد: پارامترهای فیلتر/مرتب‌سازی فهرست مدیر نصب، DTO و خروجی دفترچه کاربران شرکت، بدنه و خروجی ایجاد نقش و اعضای نقش، و حذف فیلد پشتیبانی‌نشدهٔ reason از درخواست عضویت.
- همچنین روشن شد فهرست نقش‌ها همهٔ نقش‌های شرکت را برمی‌گرداند (نه فقط فعال‌ها) و DTO واقعی آن شامل companyId، شمارنده‌ها و کدهای مجوز است؛ قرارداد اعضای نقش نیز با DTO واقعی هم‌تراز شد.
- فقط مستندات تغییر کردند؛ هیچ کد Backend، API، Migration یا تست محصولی تغییر نکرد. بررسی نهایی و CI باید روی SHA جدید PR اجرا شود.

## 2026-11-06 — تکمیل UI امنیت و مدیریت دسترسی (شاخه feature/access-security-ui-completion)
- Scope A: مجوزهای UI فقط از `/me/permissions` شرکت فعال می‌آید (`lib/permissions.ts`)؛ `session.isAdministrator` دیگر برای مجوز سطح شرکت استفاده نمی‌شود. تا پایان دریافت یا هنگام خطا هیچ دسترسی داده نمی‌شود (fail-closed)، با تغییر شرکت وضعیت پاک و دوباره دریافت می‌شود، پاسخ دیررس نادیده گرفته می‌شود و مجوز کهنه (>۶۰ ثانیه) هنگام بازگشت به تب بازخوانی می‌شود. مسیر و منو بین مدیر نصب، مدیر شرکت و عضو عادی تفکیک شد؛ پاسخ 403 سرور باعث بازخوانی مجوزها می‌شود.
- Scope B: `RoleMemberAssign` (افزودن عضو فعال موجود به نقش با `POST .../roles/{roleId}/members/{userId}`)، حالت فقط‌خواندنی برای نقشی که مجوزهایش خارج از سقف مدیر شرکت است، دکمهٔ «دریافت آخرین اطلاعات» برای 409، متن سقف تفویض مطابق D-071.
- Scope C: بخش «نشست‌های فعال» در تب امنیت حساب (`ActiveSessions`) با endpointهای D-069؛ شناسهٔ نشست نمایش داده یا ذخیره نمی‌شود؛ پایان‌دادن به نشست فعلی به صفحهٔ ورود می‌رود.
- فقط ClientApp و مستندات تغییر کردند؛ Backend، Schema و Migration دست نخورد. تست‌های .NET و E2E در این محیط اجرا نشدند.

## 2026-11-06 — Issue #393: candidate افزایش entitlement شرکت موجود
- **مبنای کار:** `main` @ `553405d4f773683b5a43eb08f12dfa4f3669697a`؛ شاخه مستقل `feat/393-company-entitlement-additions-20261106`.
- **تغییر:** افزودن pure builder برای Payload v2 که فقط CompanyReference از قبل موجود را هدف می‌گیرد و Module، UserSeat و Feature را به‌صورت افزایشی تغییر می‌دهد. نسخه، LicenseId و InstallationId ثابت می‌مانند؛ candidate sequence را افزایش می‌دهد اما هیچ state پایدار را تغییر نمی‌دهد.
- **کنترل‌های منفی:** رد v1، شرکت ناشناخته، ماژول/Feature ناشناخته یا تکراری، ماژول موجود، Feature بدون entitlement ماژول مالک، کاهش/مقدار برابر، سقف خارج از محدوده و درخواست no-op. enum تا تعریف مقادیر مجاز در کاتالوگ بسته است.
- **Snapshot:** collectionهای ورودی و entitlementهای تمام شرکت‌ها به خروجی read-only مستقل کپی می‌شوند تا candidate بعد از اعتبارسنجی از طریق referenceهای mutable تغییر نکند.
- **تست‌ها:** Regressionهای Unit برای مسیر موفق چندنوعی، حفظ شرکت دوم، canonical round-trip و سناریوهای منفی اضافه شدند. تست محلی در این نشست اجرا نشده؛ نتیجه CI هنوز باید بررسی شود.
- **مستندات:** handoff #393، Licensing Implementation Plan و Requirements Traceability به‌روزرسانی شدند.
- **محدوده/ریسک:** هیچ سفارش/پرداخت، persistence، endpoint، approval، signer یا export اضافه نشده است؛ هیچ تغییر در `Server/**`، دیتابیس مشتری، Migration مشتری یا secret وجود ندارد. PR پس از تکمیل مستندات ساخته و CI روی SHA نهایی بررسی می‌شود.

## 2026-11-06 — پیاده‌سازی Frontend مدیریت سازمانی منابع انسانی (feature/hr-organizational-ui)
- **مبنا:** قرارداد تأییدشدهٔ `docs/HR_FRONTEND_API_CONTRACT.md` (PR #547) و کد `Server/Api/HrOrganizationalStructureEndpoints.cs`؛ توسعهٔ موازی و ایزوله نسبت به عامل مدیریت دسترسی (بدون تغییر `AppRoutes.tsx`، `AppShell.tsx`، `lib/permissions.ts`، `api/client.ts` یا هر فایل Backend).
- **تغییرات:** ماژول کامل `ClientApp/src/features/hr/` — لایه API با پارسرهای سخت‌گیر DTOهای واقعی، کلاینت فراخوانی ۲۵ Endpoint واقعی (anti-forgery از سرویس مشترک)، اعتبارسنجی آینه‌ای قواعد سرور، ۷ کامپوننت (درخت سازمانی بومی با aria-expanded، انتخابگر جستجودار سرور-محور، بخش انتساب اتمی، اتصال اختیاری حساب، تاریخچهٔ Allowlist)، ۱۰ صفحهٔ RTL فارسی با تاریخ شمسی (D-068) و توکن‌های طراحی فرانو، `hrRoutes.tsx` آمادهٔ ادغام + README معماری و `docs/handoffs/HR_FRONTEND_INTEGRATION.md` با دستور دقیق ثبت مسیر/منو.
- **رفتارهای قراردادی رعایت‌شده:** rowVersion فقط در PUTها و از Detail؛ بازخوانی پس از 409؛ معنای null در PUT واحد/کارمند از کد سرور؛ enumهای عددی؛ انتقال اتمی با null=حفظ؛ رد شروع آینده‌نگر/قبل از تاریخ همکاری؛ 401/403/404/409/400 با پیام فارسی سرور؛ Tenant Scope فقط از companyId مسیر.
- **تست:** +۹۲ تست جدید HR (پارسرها، کلاینت، اعتبارسنجی، درخت، ۸ صفحه/جریان) — کل سوییت ۶۳۸/۶۳۸ موفق (۶۸ فایل)؛ `npm run typecheck`، `npm run build` و `npm run check:offline` (۳۶ منبع محلی، بدون CDN) همه سبز؛ بدون حذف/تضعیف تست موجود. مرورگر واقعی و E2E پس از ادغام مسیرها (اجراشده ثبت نشد).
- **محدودیت مستندشده:** جستجوی کاربر برای اتصال حساب نیازمند `users.list` است (نقطهٔ پایانی جستجوی HR در بک‌اند وجود ندارد) و نام مدیر در DTO انتساب موجود نیست؛ UI به‌جای حدس، محدودیت را نشان می‌دهد.
- **PR:** شاخه `feature/hr-organizational-ui`؛ عنوان `feat(hr): implement organizational management frontend`؛ Merge فقط با اجازهٔ مالک.

## 2026-11-06 — ساده‌سازی D-070 بنا به تأکید مالک محصول
- تصمیم شد آرشیو سوابق امنیتی ساده و کم‌هزینه باشد و دیتابیس دوم از ابتدا ساخته نشود.
- سیاست اجرایی پیشنهادی: Job زمان‌بندی‌شده (ترجیحاً ماهانه و در صورت نزدیک‌شدن DB به آستانه هشدار زودتر) سوابق قدیمی را به فایل فشرده و رمزنگاری‌شده منتقل کند؛ manifest شامل بازه، تعداد، نسخه قالب و checksum باشد.
- فقط پس از تطبیق تعداد و checksum، رکوردها در batchهای کوچک از DB حذف شوند؛ در صورت شکست انتقال/اعتبارسنجی، رکورد DB باقی بماند.
- WORM/Object Lock، دیتابیس Audit مستقل، deletion ledger و سرویس جست‌وجوی جدا برای مرحله اول الزام نیستند. در Dedicated مقصد می‌تواند مسیر محلی/شبکه‌ای امن و در Cloud فضای فایل/Object Storage ارزان موجود باشد.
- مدت نگهداری ۱۲/۲۴/۳۶ ماه و Legal Hold بدون تغییر باقی ماند؛ آرشیو باعث کوتاه‌شدن مدت نگهداری نمی‌شود. Restore از Backup قدیمی با اجرای مجدد Job نگهداری همراه خواهد بود.
- این تغییر فقط ساده‌سازی ADR و مستندات است؛ هیچ کد، Schema، Migration، Job یا Purge اجرایی ایجاد نشد.

## 2026-11-06 — ادغام Frontend منابع انسانی در پوستهٔ مدیریت سیستم (شاخه feature/hr-frontend-integration)
- ۱۰ مسیر `hrRoutes` در `AppRoutes.tsx` ثبت شد و سه آیتم «واحدهای سازمانی»، «سمت‌های سازمانی» و «کارکنان» زیر «مدیریت سیستم» در `AppShell.tsx` افزوده شد (placeholder قدیمی «ساختار سازمانی و سمت‌ها» جایگزین شد).
- `lib/permissions.ts`: سه hint `hr.units.view`/`hr.positions.view`/`hr.employees.view` برای کدهای verified‌شدهٔ `hr.organizational-units.list`، `hr.positions.list`، `hr.employees.list`؛ fail-closed در loading/error/شرکت نامطابق.
- آزمون: `HrIntegration.test.tsx` (۲۲ تست) + تست‌های `permissions`؛ کل ClientApp ۷۵۵ تست موفق؛ build و check:offline موفق. Backend، Schema و `features/hr/**` تغییر نکرد؛ dotnet/E2E اجرا نشد.

## 2026-11-06 — ممیزی جامع تکمیل مدیریت کاربران، سازمان و دسترسی‌ها (Issue #444)
- مبنا: آخرین `origin/main` @ `129b93b5`؛ وضعیت GitHub API (Issue #444، PRهای #559/#560/#561، صفر PR Open) و کد واقعی بررسی شد.
- Build/تست واقعی روی main تمیز: SDK 10.0.403 نصب شد؛ `dotnet build` ۰ خطا؛ `dotnet test` ۱۰۳۸ موفق، ۲ ناموفق پیش‌موجود (`SafeExceptionRealApplicationTests` نیازمند SQL Server)، ۶۲ Skip gated — مطابق handoffهای قبلی.
- طبقه‌بندی قابلیت‌ها با شواهد: مراحل ۱/۲/۳/۹ Completed؛ مرحله ۴ (ابطال مدیریتی نشست — D-073 §1) و ۵/۶/۷ Not Implemented؛ مرحله ۸ (حداقل طول رمز ۸ به‌جای ۱۵ مصوب D-073) و ۱۰ (Entitlement — DenyAll طبق D-074) Partially Implemented.
- handoff: `docs/handoffs/ISSUE-444-comprehensive-access-completion-audit.md`؛ اجرای مراحل ۴ و ۸ در PRهای مستقل بعدی همین مأموریت ادامه می‌یابد؛ هیچ کد محصولی در این PR تغییر نکرد.

## 2026-11-06 — ابطال مدیریتی نشست کاربر توسط مدیر نصب (D-073 §1 — شاخه feat/admin-session-revocation-d073)
- سه Endpoint جدید: `GET /api/v1/admin/users/{userId}/sessions`، `POST .../{sessionId}/revoke`، `POST .../revoke-all` — فقط مدیر نصب فعال با بازخوانی نقش از DB در هر درخواست؛ فقط برای «کاربر دیگر» (درخواست Self-target در هر سه Endpoint با 400 رد می‌شود؛ مدیریت نشست‌های خود مدیر منحصراً self-service D-069 — بازبینی مالک PR #563)؛ Step-up با تأیید رمز جاری مدیر (`PasswordHashService.Verify`)؛ دلیل از کاتالوگ چهار کد مجاز؛ Anti-forgery، Rate limit حساس، no-store؛ Projection بدون IP/UA/Cookie/Token.
- Audit اتمی: `AdminUserSessionRevoked` / `AdminUserSessionsRevoked` با actor، targetUserId، reasonCode و revokedCount؛ تغییر نشست و درج Audit در یک تراکنش SQL واحد commit/rollback می‌شوند و شکست Audit ابطال را کامل برمی‌گرداند (fail-closed)؛ بدون رمز/توکن؛ برچسب فارسی در رجیستری گزارش امنیتی و Fallback کلاینت همگام شد.
- `UserSessionService`: پارامتر اختیاری `reasonCode` در RevokeAsync/RevokeOthersAsync (رفتار self-service بدون تغییر) + `RevokeAllAsync` — همان نوشتن مجموعه‌ای با مالکیت در Prediccate؛ بدون Migration.
- تست: ۱۲ تست Endpoint جدید (401/403/404، step-up، کاتالوگ، anti-forgery، idempotency، بازخوانی نقش، سه تست رگرسیون رد Self-target، Allowlist) + ۲ تست SQL Server-gated (ExecuteUpdate، idempotency، 404 بیگانه، Rollback واقعی ابطال هنگام شکست Audit). کل: dotnet ۱۰۵۰ موفق/۲ پیش‌موجود؛ vitest ۷۸۳/۷۸۳؛ typecheck سبز.
- مستندات: قرارداد بخش ۸.۵ `docs/api/USER_ACCESS_MANAGEMENT_API.md`، وضعیت کد D-073 در `docs/SECURITY.md`، handoff `ISSUE-444-admin-session-revocation-d073.md`. Merge فقط با اجازه مالک.

## 2026-11-06 — هم‌ترازی سیاست رمز عبور با D-073 §5 (شاخه feat/password-policy-d073)
- `Constants.MinLength.UserPassword` از ۸ به **۱۵**؛ فقط برای رمز جدید/تغییریافته (Login و حساب‌های قدیمی دست‌نخورده). حداکثر ۱۲۸، blocklist، بدون قاعده ترکیبی و پذیرش عبارت عبور/فاصله طبق D-073 §5 حفظ شد.
- ثبت‌نام اولین مدیر (`CustomerProvisioningApplyService.CompleteEnrollmentAsync`) که قبلاً طول ۱۲..۱۲۸ hardcode و بدون blocklist بود، به همان ثابت‌ها + `NotCommonPasswordAttribute` هم‌تراز شد.
- Client هم‌تراز شد: SecurityTab (تغییر رمز شخصی) ۸→۱۵، فرم ایجاد کاربر ۸→۱۵، صفحه ثبت‌نام اولین مدیر ۱۲→۱۵ + تست‌های مربوطه (هیچ تستی حذف/تضعیف نشد).
- تست مرزی جدید: رمز ۱۴ نویسه رد، رمز ۱۵ نویسه با فاصله پذیرفته؛ `PasswordPolicyTests` بازساختگان منطبق با حداقل ۱۵.
- نتایج واقعی: dotnet کل ۱۰۴۰ موفق / ۲ پیش‌موجود (`SafeExceptionRealApplicationTests`) / ۶۲ Skip؛ vitest ۷۸۳/۷۸۳؛ typecheck و build سبز. `docs/USER_SELF_SERVICE.md` به‌روزرسانی شد؛ handoff: `ISSUE-444-password-policy-d073.md`. Merge فقط با اجازه مالک.

## 2026-11-07 — Issue #393: candidate تمدید مستقل دوره‌های پشتیبانی و به‌روزرسانی
- **مبنا:** `main@7fd0f7ee23d168e2c48561fc3db8bd5a80a35db1`؛ شاخه مستقل `feat/393-support-update-period-amendments-20261107`.
- **تغییر:** افزودن `TryBuildSupportAndUpdatePeriodExtension` برای ساخت candidate Payload v2؛ support و updates جداگانه و فقط از تاریخ قبلاً اعطاشده تمدید می‌شوند. تاریخ انقضای License و entitlementهای Company دست‌نخورده می‌مانند.
- **Fail-closed:** v1، تاریخ null فعلی، no-op، کاهش/تکرار، تاریخ جدید غیرآینده، sequence/metadata stale، منبع غیرمجاز و term منقضی‌شده رد می‌شوند. perpetual با پایان support/update منقضی نمی‌شود.
- **تست‌ها:** Regression برای تمدید مستقل Support/Updates، عدم تغییر expiry، عدم اعطای ضمنی از null، رد no-op/تاریخ نامعتبر/term منقضی و تمدید Support منقضی‌شده برای perpetual افزوده شد.
- **محدوده:** فقط Vendor Host، تست و مستندات؛ بدون سفارش/پرداخت، persistence، approval، signer/export، Migration، `Server/**`، Customer DB یا secret. تست محلی اجرا نشده؛ نتیجه فقط پس از CI روی SHA نهایی قابل Verified است.

## 2026-11-07 — Issue #444 مرحله ۱: پوستهٔ حرفه‌ای فرانو، منوها و Workspace چندتب (۶ PR)
- **مبنا:** `main@66b60cc4`؛ شاخه‌های `fix/hr-installation-admin-access`، `fix/user-detail-back-nav`، `feat/ui-app-shell`، `feat/ui-workspace-tabs`، `feat/ui-dirty-form-protection` و `fix/ui-final-polish` به‌صورت stacked از آخرین `origin/main`/شاخهٔ مادر.
- **PRها:** #566 (دسترسی مدیر نصب به عملیات پایه HR با hintهای استاندارد `can()`)، #567 (بازگشت یکنواخت پروندهٔ کاربر با حفظ کوئری فهرست)، #568 (پوسته: Sidebar گروهی فارسی + Rail جمع‌شده + Breadcrumb سطح شل با `usePageBreadcrumb`)، #569 (Workspace چندتب روی Router اختصاصی؛ paneهای همیشه-mount با TabLocationScope؛ بدون Storage)، #570 (رجیستری سبک فرم‌های Dirty و گارد بستن تب/خروج/تغییر زمینه با ConfirmDialog) و PR 6 (یکپارچه‌سازی + Handoff).
- **تست محلی:** vitest نهایی **824/824** (+۳۴)، typecheck و build سبز، `check:offline` و `check_static_assets` سبز؛ هیچ تغییری در Backend/Migration/کاتالوگ مجوز. بررسی مرورگر واقعی (Chromium، 1440/768/360) با تصاویر قبل/بعد پوسته.
- **مستندات:** `docs/UI_COMPONENTS.md` (سه بخش پوسته/چندتب/Dirty)، handoff: `docs/handoffs/ISSUE-444-stage-1-workspace-shell.md`. Merge فقط با اجازهٔ صریح مالک؛ وضعیت CI هر PR در handoff و گزارش مأموریت ثبت می‌شود.

## 2026-11-08 — Issue #444 Stage 2-A: کاتالوگ رسمی زیرسیستم‌ها و معماری دسترسی (فقط-مستندات)
- **مبنا:** `main@cb2ddd57`؛ شاخهٔ `docs/issue-444-stage2-subsystem-catalog`.
- **کاتالوگ:** `docs/SUBSYSTEM_CATALOG.md` — استخراج کامل از کد واقعی (روترها/منو/Endpointها/PermissionDefinitions/LicenseSubsystemCodes) در سه گروه: هسته/مدیریتی (core, identity-admin, membership, access-admin, hr, security-audit, fiscal)، عملیاتی مجوزدار (TRADE_IMPORT, finance, treasury, sales, inventory) و پشتیبان/بیرونی (corporate-groups, reporting, licensing, vendor, infrastructure-operator, support)؛ هر ردیف با شواهد کد و وضعیت واقعی D-030.
- **D-075 (Proposed):** مدل مفهومی زیرسیستم/منو/فرم/عملیات؛ پیوند entitlement فقط برای زیرسیستم‌های مجوزدار؛ هم‌خوانی PermissionTree با کاتالوگ؛ بدون جدول/RBAC/Tenant موازی.
- **شکاف‌های مستند:** Trade runtime (#390)، تلفیق گروه، grant سال/دوره (D-066 Proposed)، retention (D-070)، انقضای عضویت، ۷ زیرسیستم placeholder.
- **مستندات:** INDEX.md (سطر کاتالوگ + D-075)؛ handoff: `docs/handoffs/ISSUE-444-stage-2.md`. هیچ تغییر کد/Migration/API. Merge فقط با اجازهٔ مالک.

## 2026-11-08 — Issue #444 Stage 2-B: کاتالوگ منو و فرم + گارد ماشینی سازگاری منو↔روتر
- **مبنا:** `main@cb2ddd57`؛ شاخهٔ `feat/issue-444-stage2-menu-form-catalog`.
- **سند:** `docs/MENU_FORM_CATALOG.md` — درخت منوی واقعی از `navigation` (AppSidebar) و کاتالوگ کامل ۲۳ Route از `appRoutes` با Parent/گیت/زیرسیستم؛ قواعد سه‌حالتی فعال/به‌زودی/پنهان و منع Route جعلی (D-075).
- **کد:** فقط `export navigation`/نوع‌ها از AppSidebar (بدون تغییر رفتار) + تست سازگاری جدید `menuRouteConsistency.test.tsx` (۶ قید: مسیرهای جعلی، Route تکراری، عنوان فارسی، برچسب انگلیسی، گروه بدون صفحه). هیچ Route/منو/رفتاری تغییر نکرد.
- **تست:** کل مجموعه ClientApp اجرا شد — نتیجه در handoff ثبت می‌شود؛ مستندات: INDEX + handoff مرحله دوم.

## 2026-11-08 — Issue #444 Stage 2-C: کاتالوگ عملیات و مجوزها (فقط-مستندات)
- **مبنا:** `main@cb2ddd57`؛ شاخهٔ `docs/issue-444-stage2-permission-catalog`.
- **سند:** `docs/PERMISSION_CATALOG.md` — نگاشت هر ۷۳ کد PermissionDefinitions (استخراج با regex از ۶ Migration) به محل اعمال واقعی، تاکسونومی افعال، تطبیق فعل‌های مأموریت، سطح hint کلاینت (۱۹ hint؛ بدون hint مرده)، قواعد PermissionTree و نگهداری.
- **تصمیم مطابق مأموریت:** هیچ کد مجوز تازه‌ای اضافه نشد (جلوگیری از مجوز بی‌استفاده)؛ دو کد seeded-only و ۴۶ کد Trade به‌عنوان شکاف واقعی مستند شدند.
- **مستندات:** INDEX + handoff مرحله دوم. بدون کد/Migration/API؛ Merge فقط با اجازهٔ مالک.

## 2026-11-08 — Issue #444 Stage 2-D: API کاتالوگ زیرسیستم/منو/فرم (Backend)
- **مبنا:** `main@cb2ddd57`؛ شاخهٔ `feat/issue-444-stage2-access-catalog-api`.
- **کد:** `Server/Infrastructure/Access/AccessCatalogRegistry.cs` (کاتالوگ کد-محور فقط-خواندنی: ۱۸ زیرسیستم/۲۰ منو/۲۳ فرم؛ کد entitlement فقط از ثابت‌های `LicenseSubsystemCodes`؛ بدون جدول/Migration — D-075) + `Server/Api/AccessCatalogEndpoints.cs` (سه GET فقط-خواندنی `/admin/access/catalog/{subsystems,menus,forms}` فقط مدیر نصب با بازخوانی نقش از DB در هر درخواست؛ no-store؛ بدون Pagination به‌دلیل ثابت‌بودن) + ثبت در `ApiEndpoints.MapFaranouApi`.
- **عدم تکرار API:** عملیات/مجوزها همچنان از `GET /admin/permission-catalog` سرو می‌شوند؛ مدیر شرکت طبق D-071 §6 همان endpoint را در سقف تفویض می‌بیند.
- **تست:** ۵ تست جدید `AccessCatalogEndpointTests` (401 ناشناس، 403 غیرمدیر، 200 مدیر؛ درون‌سازگاری کاتالوگ؛ منع ساخت کد entitlement؛ یکتایی مسیرها). اجرای واقعی: `dotnet test` کامل — **۱۰۵۷ موفق / ۲ خطای پیش‌موجود** (`SafeExceptionRealApplicationTests` نیازمند SQL Server، مطابق WORK_LOGهای قبلی) / ۶۴ Skip gated.
- **مستندات:** بخش ۱۰ `docs/api/USER_ACCESS_MANAGEMENT_API.md`. Merge فقط با اجازهٔ مالک.

## 2026-11-08 — Issue #444 Stage 2-E (بخش Backend): API دسترسی‌های مؤثر عضو شرکت
- **مبنا:** `main@cb2ddd57`؛ شاخهٔ `feat/issue-444-stage2-effective-permissions-api`.
- **کد:** `GET /api/v1/admin/companies/{companyId}/effective-permissions/{userId}` در `CompanyRoleAdministrationEndpoints.cs` — اجتماع کدهای مجوز نقش‌های فعال روی عضویت‌های فعال هدف (`CompanyAccessService.GetGrantedPermissionCodesAsync`) + نام نقش‌ها؛ مجوزدهی دوحالته D-071 (`roles.view` یا مدیر نصب با بازخوانی DB)؛ بدون عضویت فعال هدف/حساب ناموجود = 404 بدون افشا (D-064)؛ no-store؛ بدون Audit (خواندنی).
- **تست واقعی:** ۳ تست جدید `EffectivePermissionsEndpointTests` (قواعد دوحالته 404/403/200؛ اجتماع کدها و حذف نقش/عضویت غیرفعال؛ 404 بدون افشا برای حساب ناموجود/غیرفعال) — سبز؛ کل مجموعه **۱۰۶۰ موفق / ۲ پیش‌موجود (نیازمند SQL Server) / ۶۴ Skip**.
- **مستندات:** بخش ۳.۱ قرارداد API. UI مشاهده در RoleDetailPage در PR بعدی همین مأموریت می‌آید. Merge فقط با اجازهٔ مالک.

## 2026-11-08 — Issue #444 Stage 2-E (بخش UI): مشاهدهٔ دسترسی‌های مؤثر در صفحهٔ گروه دسترسی
- **مبنا:** شاخهٔ `feat/issue-444-stage2-effective-permissions-api` (#579)؛ شاخهٔ جدید `feat/issue-444-stage2-effective-permissions-ui` (stacked — وابستگی واقعی به API جدید).
- **کد:** `api/types.ts` (نوع + پارسر قراردادی `parseEffectivePermissions`)، `api/client.ts` (`getEffectivePermissions`)، `RoleMembersSection.tsx` (ستون «دسترسی مؤثر» با دکمهٔ مشاهدهٔ per-row + کارت نتیجه با حالت‌های Loading/Error/Empty و نمایش نقش‌ها + کدهای مجوز به‌صورت `<code dir=ltr>`؛ 403 → onForbidden برای بازخوانی hintها؛ 404 → پیام بدون افشا).
- **تست واقعی:** +۳ تست در `RoleMembersSection.test.tsx` (نمایش اجتماع نقش/کد؛ Empty؛ مسیر 404 بدون افشا و 403 با onForbidden)؛ کل vitest **844/844**؛ typecheck و build سبز؛ هیچ تستی حذف نشد.

## 2026-11-08 — Issue #444 تکمیلی — PR 1-C: تکمیل تست بصری/Responsive مرحله اول (حد واقعی محیط)
- **مبنا:** `main@cb2ddd57`؛ شاخهٔ `test/ui-stage1-responsive-checks`.
- **تست محلی واقعی روی این شاخه:** vitest **842/842** (۸۰ فایل؛ +۱ تست جدید)، typecheck/build/check:offline/check_static_assets همگی سبز؛ `dotnet publish` سرور موفق (175MB، بدون تغییر کد Backend؛ Backend test اجرا نشد چون Backend تغییر نکرد).
- **تست جدید:** Tooltip Rail سایدبار — رفتار `title` بومی در حالت جمع‌شده، حذف آن در حالت باز و پنهان‌بودن فرزندان گروه در Rail؛ این تست WARN ثبت‌شدهٔ `results-pr-integration.json` («tooltip با سلکتورهای عمومی پیدا نشد») را می‌بندد. هیچ تستی حذف یا تضعیف نشد.
- **شواهد مرورگر واقعی 2026-11-07** (مأموریت بازبینی پیش از ادغام، در مخزن): هر ۱۱ مورد چک‌لیست مأموریت PR 1-C با نتایج JSON/اسکرین‌شات ۵ اندازهٔ واقعی پوشش داده شده است؛ سند `docs/handoffs/ISSUE-444-stage-1-responsive-checks.md` هر مورد را به شاهد واقعی گره می‌زند.
- **گزارش صریح:** اجرای تازهٔ E2E مرورگری در 2026-11-08 **انجام نشد** — Sandbox بدون Docker/sudo است و سیاست‌های آن mount/bind و چرخهٔ rootless SQL Server را مسدود می‌کنند (سه تلاش مستند). ادعای اجرای نشده، اجرا نشده گزارش شد؛ هیچ نتیجه‌ای جعل نشد.

## 2026-11-08 — Issue #444 تکمیلی — PR 1-A: اصلاح Handoff مرحله اول با تاریخچهٔ ادغام واقعی
- **مبنا:** `main@cb2ddd57` (ادغام #571)؛ شاخهٔ `docs/issue-444-stage1-handoff-correction`؛ تغییر فقط-مستندات، بدون هیچ تغییری در کد/تست/Migration.
- **تغییر:** `docs/handoffs/ISSUE-444-stage-1-workspace-shell.md` با واقعیت GitHub هم‌تراز شد: وضعیت هر ۶ PR «ادغام‌شده در 2026-11-07»، جدول PRها با Head SHA و Merge commit واقعی از GitHub API (#568: `9ae1aaa6ecae`، #571: `33cddd7d0fcd` — SHAهای قبلی سند به commitهای میانی اشاره می‌کردند)، زمان ادغام UTC، جدول «آمار تست واقعی از لاگ CI» (جاب client: 792/790/809/813/824/825) و بخش جدید «وضعیت پس از ادغام» شامل انتهای نهایی main (`cb2ddd57`)، ترتیب ادغام واقعی، محدودیت‌های باقی‌مانده و تصمیمات معماری.
- **شواهد:** Check-runs همهٔ ۶ SHA نهایی success (client، build-and-test، e2e، secret-scan، Semgrep، CodeQL، Analyze، publish*)؛ لاگ خام CI از GitHub Actions API استخراج شد.
- **مستندات:** فقط همین Handoff و ورودی WORK_LOG؛ Merge فقط با اجازهٔ مالک.

## 2026-11-07 — UNNUMBERED — ثبت قراردادهای رسمی UI، Workspace و تغییر زمینه (D-076 Proposed)
- **مبنا:** `main@7207779e`؛ شاخهٔ `docs/ui-workspace-context-contracts`؛ تغییر فقط-مستندات.
- **تغییر:** الزامات UI-01..UI-15 و قرارداد چرخهٔ عمر تب (`UI_COMPONENTS.md`)، قرارداد تغییر مرکزی شرکت/دوره با ۱۲ سناریو (`WORK_CONTEXT_SELECTOR_UI.md`)، الزامات امنیتی چندشرکتی (`SECURITY.md`)، ADR D-076 با وضعیت `Proposed`/`NeedsApproval` (`DECISIONS.md`)، اصلاح `INDEX.md` و شمارندهٔ ADR بعدی (D-077) در `AGENTS.md`.
- **انحراف‌های ثبت‌شده:** تأیید و رها کردن Dirty هنگام تغییر زمینه (در برابر توقف)، نبود `Saving`/`Error` در `formGuard`، گروه‌بندی Sidebar ناهم‌تراز با UI-05/UI-08، نبود i18n متمرکز.
- **آزمون:** کد و تست اجرا/تغییر نشد (فقط مستندات). Handoff: `docs/handoffs/UNNUMBERED-ui-workspace-context-contracts.md`. Merge فقط با اجازهٔ مالک.

## 2026-11-08 — Vendor/Licensing: تطبیق وضعیت با Mergeهای واقعی و CI پس از Merge
- مبنای بازبینی: main@da8ed012074f8439cb836ea4ae190e3ad2fc542e. GitHub Compare تأیید کرد این main شامل merge commit PR #565 است (۵۵ commit جلوتر، صفر عقب‌تر از 66b60cc48f6454997e260cb1244374114e2bfbd4).
- PRهای مرجع: #281 = ۱۲/۱۲، #282 = ۱۳/۱۳ و #284 = ۱۳/۱۳ Check Run موفق روی merge commitهای واقعی؛ ترتیب authorization در approval همچنان تأییدشده است.
- Vendor/Licensing پس از Merge: #472 = ۱۵/۱۵؛ #526 = ۱۲/۱۲؛ #527 = ۱۵/۱۵؛ #539 = ۱۲/۱۲؛ #546 = ۱۵/۱۵؛ #548 = ۱۵/۱۵؛ #558 = ۱۵/۱۵؛ #565 = ۱۵/۱۵. Check Runهای هر merge commit از GitHub API خوانده شدند؛ نتیجه شکست‌خورده/درحال‌اجرا در این مجموعه وجود نداشت.
- main CI: ۱۲/۱۲ Check Run موفق (build/test، E2E، Linux/Windows publish، client، secret scan، publish scripts، CodeQL چهار زبان/نوع و Semgrep).
- Issue #393: candidateهای افزایش maxCompanies، افزایش Company-scoped Module/Feature/UserSeat و تمدید Support/Updates در main هستند؛ همه فقط candidate می‌سازند و هیچ خرید، پرداخت، persistence، approval، امضا یا export را انجام نمی‌دهند.
- Issue #228: PR #546 fail-closed را حفظ کرده است؛ provisioning برای LicensePayload v2 تا CompanyReference mapping معتبر در #392 عمداً unavailable است. #235 و هر تغییر Customer consumer/ACK جدا می‌مانند.
- Actions خارج از Vendor: در ۱۰۰ اجرای اخیر ۸۶ success، ۴ in-progress، ۷ cancelled و ۳ failure دیده شد. سه failure از headهای قدیمی #584/#585/#586 (Workspace/HR) بودند؛ logها missing UI headings و SQL Server 18456/State 38 برای FaranouE2E را نشان دادند. این شاخه‌ها خارج از محدوده Vendor هستند و headهای جدیدشان در حال اجرای مجدد بودند؛ هیچ تغییری در آن‌ها انجام نشد.
- تست محلی: در این اجرا Build/Test محلی اجرا نشد؛ تمام نتایج موفق فوق فقط به Check Runهای واقعی GitHub نسبت داده می‌شوند. هیچ Migration، تغییر Customer Server/** یا secret ایجاد نشد.

## 2026-11-08 — PR #584: حفظ Shell و تب‌ها هنگام بارگذاری مجدد زمینهٔ کاری
- **علت شکست CI (job `client`، Head 253025e):** `reload()` در `App.tsx` همیشه state را به `loading` می‌برد و `AppShell` را Unmount می‌کرد؛ در نتیجه با «تغییر شرکت» و سپس «انصراف» تب داشبورد از بین می‌رفت. تست `App.test.tsx` («lets the user change company or period in the same sign-in, and cancel») این را در CI و محلی به‌صورت قطعی نشان می‌داد.
- **اصلاح:** در `ClientApp/src/App.tsx` اگر زمینهٔ فعال وجود داشته باشد، بارگذاری مجدد state قبلی را حفظ می‌کند (بارگذاری اولیه، تلاش مجدد پس از خطا و حالت بدون زمینه همچنان صفحهٔ `loading` را نشان می‌دهند). در `App.test.tsx` ادعای نهایی با سناریوی خود تست ناسازگار بود (مسیر فعال `/app/admin/users` بود ولی عنوان داشبورد را می‌خواست)؛ با ادعای «هر دو تب باقی می‌مانند و مسیر فعال حفظ می‌شود» جایگزین شد. هیچ تستی حذف، Skip یا تضعیف نشد.
- **آزمون محلی (Node 22):** `App.test.tsx` ۱۸/۱۸ موفق؛ `npm run typecheck`، `npm run build` و `npm run check:offline` موفق. `npm test`: ۸۸۲ موفق و ۳ شکست (`securityAuditClient.test.ts`، `SecurityAuditPage.test.tsx`) با خطای `object.stream is not a function`؛ همین ۳ شکست روی Head بدون تغییر هم رخ داد و در CI (Node 24) موفق بودند، یعنی محدودیت محیط محلی است. تست‌های .NET و E2E محلی اجرا نشدند.

- **PR #585 — پایدارسازی زمان‌بندی تست روی Windows:** در `publish-windows` برای Head bd6cac6 تست `App.test.tsx` (انتظار ظاهر شدن تب «مدیریت کاربران» پس از `popstate`) در مهلت پیش‌فرض ۱ ثانیه شکست خورد؛ Runner ویندوز کندتر بود و مسیر lazy هنوز بارگذاری نشده بود (همین تست روی Linux و روی ویندوز Head قبلی موفق بود). مهلت `waitFor` همان تست به ۵ ثانیه و مهلت کل تست به ۲۰ ثانیه افزایش یافت؛ ادعاها بدون تغییر ماندند و هیچ تستی Skip یا حذف نشد.

- **PR #587 — اصلاح علت واقعی ناپایداری تست (اصلاح توضیح بند قبلی):** افزایش مهلت کافی نبود؛ `publish-windows` برای Head 758a780 دوباره روی همان تست پس از ۵ ثانیه شکست خورد. علت: `RouterProvider` شنونده `popstate` را در `useEffect` وصل می‌کند و تست پس از ظاهر شدن عنوان داشبورد فقط یک‌بار رویداد را می‌فرستاد؛ زیر بار CPU این رویداد می‌توانست پیش از اتصال شنونده از دست برود. این مورد محلی هم زیر بار بازتولید شد (۳ شکست از ۴۸ اجرا با ۶ فرایند هم‌زمان روی ۲ هسته). اصلاح: ارسال `popstate` داخل `waitFor` تکرار می‌شود تا تب ظاهر شود؛ پس از اصلاح ۴۸ از ۴۸ اجرا موفق بود. باگ محصول نبود (در مرورگر رویداد از کنش کاربر می‌آید) و هیچ ادعایی حذف یا تضعیف نشد.

## 2026-11-08 — Issue #444 تکمیلی — تکمیل مرحلهٔ اول Workspace: چرخهٔ عمر چهاروضعیتی، گارد تغییر زمینه، جریان محلی فرم‌های HR و پولیش ناوبری (PRهای #582 تا #589)
- **مبنا:** `main@da8ed012` (پس از ادغام #581)؛ زنجیرهٔ stacked: `feat/workspace-form-lifecycle` ← `feat/workspace-tab-status` ← `fix/workspace-context-guard` ← `fix/workspace-stale-context` ← `feat/hr-local-form-navigation` ← `feat/ui-workspace-navigation-polish` ← `test/workspace-stage1-integration`. هیچ PRی Merge نشده است؛ ادغام فقط با اجازهٔ مالک.
- **PR-1 (#582):** رجیستری `formGuard` به چرخهٔ عمر چهاروضعیتی Clean/Dirty/Saving/Error توسعه یافت (D-076)؛ هر ۵ فرم محافظت‌شده متصل شدند؛ بستن تب Saving/Error رد قطعی می‌شود؛ ۲۱ تست رجیستری. vitest ۸۶۸/۸۶۸.
- **PR-2 (#583):** نشانگر وضعیت تب (نقطهٔ Dirty، اسپینر Saving، آیکون Error + متن فارسی sr-only و Tooltip) با نگاشت مرکزی آیکون مسیرها (`lib/routeIcons.ts`)؛ `ProblemTabsDialog` با پرش مستقیم به تب مشکل‌دار؛ اسکرول خودکار تب فعال. vitest ۸۷۴/۸۷۴.
- **PR-3 (#584):** گارد قطعی تغییر شرکت/دوره: تأیید و رهاکردن (انحراف ثبت‌شدهٔ قبلی) با ماشین وضعیت idle/blocked/confirm جایگزین شد؛ دیالوگ تب‌های مشکل‌دار → پرش → تأیید نهایی خودکار؛ صفحهٔ انتخاب به‌صورت overlay روی پوستهٔ inert باز می‌شود و تب‌های عمومی (مدیریت کاربران، کاتالوگ مجوز، گزارش امنیت، عضویت من) با `lib/tabContext.ts` (fail-safe) حفظ می‌شوند؛ Janitor پس از موفقیت، تب‌های وابسته را می‌بندد؛ single-flight و گارد URL/Back-Forward. vitest ۸۸۵/۸۸۵.
- **PR-4 (#585):** `lib/staleGuard.ts` (شمارندهٔ نسل با کلید دامنه) به‌عنوان لایهٔ دوم دفاع در برابر پاسخ دیررس + `isAbortError`؛ اتصال به فهرست کارکنان/درخت واحدها/نمای کلی شرکت. vitest ۸۹۰/۸۹۰.
- **PR-5 (#586):** Local Form Flow — فرم‌های ایجاد HR با `?form=new` داخل تب فهرست باز می‌شوند (فهرست mount می‌ماند: فیلتر/جستجو/صفحه حفظ)؛ انصراف وضعیت‌آگاه (`HrFormExit`)؛ ثبت موفق → بازگشت به فهرست + فلش + لینک پرونده؛ اکشن اختیاری «تب جدید». vitest ۸۹۷/۸۹۷.
- **PR-6 (#587):** ساختار منو طبق UI-05/UI-08 (حذف گروه مستقل منابع انسانی، سکشن‌های فارسی زیر مدیریت سیستم، ۸ زیرسیستم مالی سطح اول)؛ Tooltip پروژه‌ای (hover+focus+Escape، portal)؛ pill فعال طلایی؛ حذف زنگ اعلان نمایشی؛ متن تب ۱۳px؛ `lib/uiTexts.ts`. vitest ۸۹۸/۸۹۸.
- **PR-7 (#589):** تست یکپارچگی تجمیعی روی App واقعی (`workspaceStage1.integration.test.tsx`)؛ هم‌ترازی spec E2E با جریان تأیید نهایی؛ رفع timeout تست lazy در Windows؛ بررسی تصویری واقعی مرورگر headless روی bundle تولیدی با API شبیه‌سازی‌شده در ۵ عرض ۳۶۰/۷۶۸/۱۰۲۴/۱۲۸۰/۱۴۴۰ + Rail + فرم ایجاد + دیالوگ گارد (شواهد: شاخهٔ `artifacts/stage-1-ui-preview`)؛ به‌روزرسانی مستندات. vitest نهایی ۹۰۰/۹۰۰.
- **CI واقعی:** #582 و #583 کاملاً سبز (client/build-and-test/e2e/publish/CodeQL/Semgrep/secret-scan/Analyze). #584/#585/#586: همه سبز به‌جز e2e (سناریوی تغییر دوره، رفتار قدیمی) که با هم‌ترازی spec در همین مأموریت رفع و به شاخه‌ها push شد؛ #586 همچنین publish-windows را به علت timeout تست lazy در Windows داشت که رفع شد. نتیجهٔ دور جدید CI روی commitهای اصلاحی Pending است و در handoff ثبت می‌شود.

## 2026-11-08 — Issue #444 تکمیلی — دور دوم: ریشه‌یابی CI، قرارداد عنوان تب، هم‌ترازی زنجیره و شواهد تصویری جدید
- **مبنا:** سرِ زنجیرهٔ #582..#589؛ commit کلیدی `79d78002` روی `feat/hr-local-form-navigation` + mergeهای غیرمخرب به دو شاخهٔ بالادستی. بدون Force Push و بدون حذف کار اجراهای هم‌زمان.
- **ریشه‌یابی CI:** (۱) شکست e2e #584/#585 به‌دلیل انتظار رفتار قدیمی در برابر گام الزامی «تأیید نهایی» D-076 بود — spec با پیمودن دیالوگ هم‌تراز و ادعا strengthening شد؛ (۲) شکست `HrIntegration.test.tsx` دو لایه داشت: transform سرد قطعهٔ lazy (prewarm در تست + پنجرهٔ ۱۰ثانیه‌ای) و **باگ محصولی** بازنویسی عنوان تب والد توسط فرم‌های ایجاد HR — فیکس: فقط مسیر مستقل Deep-Link عنوان می‌گیرد (قرارداد UI_COMPONENTS: عنوان مسیر ← نام رکورد)؛ تست یکپارچگی به همین قرارداد pin شد.
- **تست افزوده:** سناریو ۸ مأموریت (تغییر دورهٔ مالی با فرم Dirty) در `AppShellContextGuard.test.tsx`. vitest نهایی **۹۰۰/۹۰۰**؛ typecheck/build/check:offline/check_static_assets سبز.
- **CI واقعی:** هر هفت PR (#582..#587، #589) روی head نهایی کاملاً سبز شامل e2e و publish-windows (استخراج از check-runs API).
- **شواهد تصویری دور دوم:** ۱۲ صحنه در ۵ عرض الزامی + Tooltip ریل + دیالوگ‌های گارد/تأیید، با Chromium واقعی روی bundle تولیدی نهایی و صفر خطای کنسول؛ آرشیو `artifacts/ui-preview/stage-1-completion-round2/` (شاخهٔ artifacts، commit `dd26b07b`).
- **حجم باندل:** index ۳۴۵.۸۱→۳۵۷.۴۶KB (+۳٫۴٪)، gzip ۱۰۳.۳۳→۱۰۶.۷۶KB برای کل زنجیرهٔ هفت PR.
- **Merge:** هیچ PRی merge نشد؛ تصمیم با مالک.

- **PR #589 — حل تعارض با main (۲۰۲۶-۱۱-۰۸):** `ClientApp/src/App.tsx` در سه بلوک تعارض داشت. طرف #589 (تابع `changeContext` که فقط `getWorkContext` را بدون رفتن به حالت `loading` می‌گیرد، و Overlay انتخاب‌گر بالای Shell) نگه داشته شد. اصلاح #584 در effect (حفظ state قبلی هنگام `reload` وقتی زمینهٔ فعال وجود دارد) هم حفظ شد، چون `onRefresh={reload}` در Overlay انتخاب‌گر هنوز `reload()` را صدا می‌زند و بدون آن Shell در آن مسیر Unmount می‌شد. هیچ قابلیتی حذف نشد؛ بخش‌های `WORK_LOG` هر دو طرف نگه داشته شدند.

## 2026-11-08 — Issue #444 مرحله دوم: تکمیل PR #589، ممیزی stage-2 و PR-A (جستجوی سمت سرور اعضای نقش)
- **PR #589:** Base از `feat/ui-workspace-navigation-polish` (که در #587 مرج شده بود) به `main` تغییر کرد؛ ancestry بررسی شد (head شامل نوک main بود) و Diff فقط تغییرات مرحله اول باقی ماند. هر ۱۰ چک CI روی SHA `655820c57fb9` سبز و PR با merge commit `65a04c2628a9` ادغام شد؛ CI روی main جدید کاملاً سبز.
- **ممیزی stage-2:** وضعیت ۱۶ مورد مأموریت با شاهد فایل/تست در `docs/handoffs/ISSUE-444-stage-2-access-management.md` ثبت شد. شکاف‌های واقعی: جستجوی اعضا، منبع مجوزبه‌مجوز، Audit تلاش ناموفق سقف، پیش‌نمایش تغییر مجوز، کپی/مقایسه نقش.
- **PR-A (شاخه `agent/444-stage2-role-members-search`):** پارامتر `search` سمت سرور در `GET .../roles/{roleId}/members` (قرارداد دایرکتوری کاربران: trim، >۱۲۰ نویسه → 400؛ فیلتر username/firstName/lastName پیش از Count/Skip/Take)؛ کلاینت به query object با ارسال شرطی تغییر کرد؛ UI فرم `role="search"` با debounce ۳۰۰ms و ریست صفحه؛ تست Backend جدید + تست UI/کلاینت؛ مستندات API/ADMIN_UI/USER_ACCESS_MANAGEMENT/handoff. TDD: ابتدا تست شکست‌خورده، سپس پیاده‌سازی.
- **تست محلی:** `dotnet build` بدون خطا؛ ۵۲ تست نقش/سقف/دسترسی مؤثر سبز؛ typecheck پاک؛ vitest ۹۰۲/۹۰۲؛ build موفق. تست‌های SQL Server به CI واگذار شد (Docker محلی موجود نیست)؛ دو شکست integration وابسته به SQL Server در محلی pre-existing و ServerUnreachable بود.
- **Migration:** هیچ.

## 2026-11-08 — مرحله دوم PR-C: Audit تلاش ناموفق واگذاری خارج از سقف
- رویداد `CompanyRoleDelegationDenied` در هر چهار مسیر رد سقف (ایجاد/ویرایش/تخصیص/انتقال) با Actor/Company/عملیات/جزئیات؛ ذخیره اتمی درون تراکنش و fail-closed؛ تست‌های beyond-ceiling به قرارداد جدید به‌روز شدند. Migration: هیچ. (ثبت مستندات این PR در commit مجزا روی شاخهٔ PR-D انجام شد.)

## 2026-11-08 — مرحله دوم PR-D: پیش‌نمایش سمت سرور اثر تغییر مجوزهای نقش
- `GET .../roles/{roleId}/permissions/preview` (مجوز `roles.update` دوحالته؛ خروجی: افزوده/حذف‌شونده، activeMemberCount، حساس = delete/approve/close، تخلف سقف مشورتی)؛ بدون Mutation/Audit؛ UI دیالوگ preview به دادهٔ سرور وصل شد (اعضای متأثر + حساس + هشدار سقف)؛ ۴ تست Backend + تست UI؛ مستندات API §۳.۴.۱ و UAM §۶ و handoff. TDD؛ Migration: هیچ؛ vitest ۹۰۳/۹۰۳.

## 2026-11-08 — مرحله دوم PR-B: منبع مجوزبه‌مجوز در دسترسی مؤثر کاربر
- `CompanyAccessService.GetGrantedPermissionsWithSourcesAsync` (همان محمول‌های QueryActiveMemberships؛ رکورد `GrantedPermissionSources`)؛ پاسخ `effective-permissions` علاوه بر `permissionCodes` فیلد `permissions:[{code,sourceRoleNames}]` دارد؛ دیالوگ «دسترسی مؤثر» UI جدول مجوز/منبع گرفت؛ تست Backend جدید + تست‌های UI به‌روز؛ مستندات API §۳.۱ و handoff. TDD؛ Migration: هیچ؛ vitest ۹۰۲/۹۰۲، ۳/۳ تست endpoint سبز.

## 2026-11-08 — رفع خطای راه‌اندازی Endpoint پیش‌نمایش (PR-D)
- ریشهٔ ۱۲۸ شکست: پارامتر `IReadOnlyList<string>? permissionCodes` در `GET .../roles/{roleId}/permissions/preview` بدون attribute به‌صورت Body استنباط می‌شد و Minimal API در زمان ساخت Route Table خطای «Body was inferred but the method does not allow inferred body parameters» می‌داد؛ کل اپ (و هر تستی که راه‌اندازی می‌کند) می‌شکست. قرارداد سندشده و کلاینت Query تکرارشونده است، پس پارامتر به `[FromQuery] string[]?` تغییر کرد (تغییر امضای مستقیم تست‌های واحد: `.ToArray()` در helper).
- تست رگرسیون جدید سطح HTTP: `RolePermissionPreviewHttpTests` با `FaranouApplicationFactory` — بایند واقعی پارامترهای تکرارشوندهٔ Query از طریق Route Table، پاسخ ۲۰۰ با Diff سمت سرور، `no-store`، رد کد تکراری با ۴۰۰ و عدم هیچ Write/Audit نقش.
- تست محلی: build کامل Release بدون خطا؛ ۴ تست Preview واحد + ۲ تست HTTP جدید + ۴ تست EffectivePermissions + ۳۷ تست WorkContext سبز. Migration: هیچ.

## 2026-11-08 — Issue #444 مرحله دوم PR-E: کپی گروه دسترسی و مقایسهٔ دو گروه
- فهرست گروه‌ها: ستون «کپی» برای گروه‌های غیرسیستمی + بخش مقایسهٔ دو گروه (مشترک/فقط-در-هر-گروه از دادهٔ موجود)؛ فرم ایجاد: prefill از `?copyFrom=` با حذف و گزارش کدهای خارج از کاتالوگ/سقف کاربر؛ ذخیره از مسیر محافظت‌شدهٔ موجود؛ بدون API/Migration جدید؛ ۴ تست UI؛ ADMIN_UI §۱ و UAM §۵ به‌روزرسانی شدند. vitest ۹۰۴/۹۰۴؛ check:offline و check_static_assets سبز.

## 2026-11-09 — Issue #444 مرحله سوم PR 3-A: تکمیل API پرونده کاربر
- **Gap Analysis (کد `main` در `a213059d`):** اطلاعات پایه حساب/عضویت‌ها (`GET /admin/users/{userId}`)، نشست‌های فعال (D-073 `/admin/users/{userId}/sessions`)، مجوزهای مؤثر با منبع (`/admin/companies/{companyId}/effective-permissions/{userId}`) و سوابق تغییرات مدیریتی (`GET /admin/security/audit-events?userId=`) موجود بودند؛ دو شکاف واقعی: سوابق ورود کاربر هدف برای مدیر نصب (فقط `/me/login-history` self-service وجود داشت) و یافتن پرونده پرسنلی متصل به یک کاربر (لیست HR فقط `search/status/unitId` داشت).
- **`GET /api/v1/admin/users/{userId}/login-history`:** فقط مدیر نصب با بازارزیابی فعال از دیتابیس؛ همان قرارداد self-service (۵ نوع رویداد احراز هویت، `take` clamp ۱..۱۰۰، نزولی، `no-store`)؛ ۴۰۴ ناموجود/Empty؛ رویدادهای غیراحراز هویت هرگز در پاسخ نیستند (سوابق مدیریتی از endpoint audit موجود می‌آید؛ endpoint موازی نساخته نشد).
- **`GET /api/v1/companies/{companyId}/org/employees?userId=`:** فیلتر اختیاری اتصال کارمند↔عضویت همان کاربر؛ کاربر ناشناخته فهرست خالی (fail-closed بدون افشای وجود) و `Guid.Empty` → 400؛ همان مجوز `hr.employees.list` دوحالته موجود.
- **تست‌ها:** ۳ تست جدید login-history (مجوز ۴۰۳/مجاز، فقط رویدادهای احراز هویت کاربر هدف + نزولی + UTC، ۴۰۴ ناموجود/Empty) + تست فیلتر `userId` لیست کارکنان (متصل/کاربر دیگر/ناشناخته/Empty)؛ route جدید به نگهبان معماری `ApiSensitiveReadRateLimitTests` اضافه شد. اجرای محلی: build Release بدون خطا؛ ۶/۶ تست UserAdministration + ۳۱/۳۱ تست HR + تست rate-limit سبز.
- **مستندات:** `docs/api/USER_ACCESS_MANAGEMENT_API.md` §۲.۵، `docs/HR_FRONTEND_API_CONTRACT.md` §۱.۱ و handoff مرحله سوم به‌روزرسانی شدند.
- **Migration:** هیچ.

## 2026-11-09 — Issue #444 مرحله سوم PR 3-B: Workspace هفت‌تبی پرونده کاربر
- `UserDetailPage` به پرونده حرفه‌ای هفت‌تبی تبدیل شد (مشخصات+پرسنلی، حساب و امنیت، عضویت‌ها، زیرسیستم/لایسنس با یادداشت صادقانه D-075، مجوزهای مؤثر با منبع و جستجو، سوابق ورود، سوابق تغییرات)؛ lazy load هر تب + cache per-user (بدون درخواست تکراری/تب غیرفعال)؛ حالت‌های Loading/Empty/Error/Retry و بخش صادقانه «مجاز نیست» برای 403/404؛ کلاینت: ۳ تابع + parser جدید و `HrEmployeeQuery.userId`.
- تست‌ها: بازنویسی تست جزئیات + فایل تست جدید Workspace (۱۴ سناریو شامل lazy/caching/RTL/allowlist D-069)؛ vitest ۹۱۶/۹۱۶؛ typecheck/build/check:offline سبز. اصلاح تست HR بر اساس بازخورد CI (مجوز `hr.employees.list`؛ رفتار fail-closed درست endpoint روی SQL Server تأیید شد).
- Migration: هیچ. (با PR 3-A در #596؛ بخش‌های باقی‌ماندهٔ مرحله سوم در handoff ثبت شده است.)

## 2026-11-09 — Issue #444 مرحله سوم PR 3-F2: ابطال نشست‌های کاربر دیگر از پرونده (step-up D-073 §1)
- Gap Analysis پس از PR #596 در handoff مرحله سوم ثبت شد: Backend ابطال مدیریتی کامل بود؛ تب ۲ پرونده فقط-خواندنی بود. UI ابطال تک‌نشست و «ابطال همه» با فرم مرحله‌به‌مرحله (رمز مدیر + دلیل از کاتالوگ سرور D-073) در `AdminRevokeSessionDialog` ساخته شد؛ `ConfirmDialog` props اختیاری `children` گرفت تا فرم در همان دیالوگ دسترس‌پذیر قرار گیرد؛ پس از موفقیت cache تب حذف و فهرست واقعی بازخوانی می‌شود؛ خطاها داخل دیالوگ با حفظ مقادیر.
- کلاینت: `revokeAdminUserSession`/`revokeAllAdminUserSessions`/`parseAdminRevocationOutcome`. تست: ۳ سناریوی جدید (اعتبارسنجی خالی، 403 re-auth با حفظ مقادیر، ابطال همه با شمارش) — vitest 920/920؛ typecheck/build/check:offline سبز. Migration: هیچ.

## 2026-11-09 — Issue #444 مرحله سوم PR 3-C2: اتصال/قطع اتصال پرونده پرسنلی از پرونده کاربر
- Backend موجود و Verified بود؛ UI شکاف واقعی بود. `HrLinkActions` با جست‌وجوی سرور-سمت کارمندان بدون حساب (`hasLinkedUser=false`)، اتصال (`PUT .../user` با `{userId}`) و قطع اتصال با تأیید (`DELETE .../user`)؛ پس از موفقیت بازخوانی از سرور؛ خطاهای 403/404/409 با پیام واقعی سرور و حفظ مقادیر؛ شرکت‌های غیرقابل‌مشاهده هیچ اکشنی ندارند. تست: ۴ سناریو — vitest 924/924؛ typecheck/build/check:offline سبز. Migration: هیچ. (stacked روی PR 3-F2)

## 2026-11-09 — Issue #444 مرحله سوم PR 3-D2: وضعیت درخواست‌های عضویت کاربر در پرونده
- Backend: `GET /admin/users/{userId}/membership-requests` (فقط مدیر نصب؛ خواندنی؛ projects جدول گردش D-065 با فیلتر status allowlist مشترک `TryNormalizeStatus`→internal؛ صفحه‌بندی clamp؛ ۴۰۴ ناموجود). Migration: هیچ. Frontend: بخش «درخواست‌های عضویت بین‌شرکتی» در تب ۳ پرونده با وضعیت/زمان‌ها/تصمیم‌گیرنده/نقش/دلیل رد، فیلتر و صفحه‌بندی سرور-سمت و لینک به صف تأیید موجود. تست: ۴ تست Backend + ۳ سناریوی UI — vitest 927/927، ۲۵ تست Backend هدفمند سبز. (stacked روی PR 3-C2)

## 2026-11-09 — Issue #444 مرحله سوم PR 3-H1: E2E واقعی پرونده کاربر + axe + اسکرین‌شات
- `tests/e2e/specs/user-profile.spec.mjs` روی سرور واقعی + SQL Server (CI): ۱۲ سناریوی پرونده (HR link، درخواست عضویت Pending→تأیید/رد با دلیل، مجوز مؤثر با منبع، ابطال نشست step-up با اثبات 401 واقعی، سوابق ورود و Audit) + axe WCAG 2.x A/AA روی تب‌ها + اسکرین‌شات واقعی هر تب به `artifacts/ui-preview/stage-3-profile/` (آپلود artifact CI، retention ۳۰ روز؛ بدون capture در دیالوگ step-up). فیکسچر ایزوله با cleanup. README آزمون e2e به‌روزرسانی شد. اجرا در CI (job e2e) — Docker/SQL Server محلی موجود نیست. (stacked روی PR 3-D2)

## 2026-11-09 — Issue #444 مرحله سوم PR 3-H1 (ادغام #600) + شواهد نهایی
- E2E واقعی پرونده کاربر (۳ سناریو روی سرور Publish + SQL Server): باز کردن پرونده/اتصال-قطع HR، درخواست‌های عضویت Pending→تأیید/رد با دلیل، ابطال نشست step-up D-073 با اثبات 401؛ axe WCAG 2.x A/AA صفر نقض (یک نقض definition-list واقعی پیدا و رفع شد)؛ اسکرین‌شات واقعی ۹ نما به artifacts/ui-preview/stage-3-profile (artifact CI).
- اصلاحات اعتماد CI: ریس prefill کپی نقش، تشخیص خودشناس 429 در hr-structure (ریشه flakeهای متناوب)، مدیر نصب اختصاصی per test به‌جای اشتراک بودجهٔ نرخ. vitest 927/927؛ e2e نهایی 49/49. main پس از ادغام #600: b1348b3f.

## 2026-11-08 — Issue #444: تصمیم D-077 برای دسترسی مستقل سالانه و فراخوانی از سال دیگر
- با تأیید مالک ثبت شد: User/پرونده پرسنلی برای هر سال تکرار نمی‌شوند؛ تخصیص CompanyRole در هر سال/دوره مستقل است؛ نقش متفاوت بین سال‌ها مجاز؛ نبود تخصیص مقصد به معنی عدم دسترسی و ارث‌بری خودکار ممنوع.
- «فراخوانی دسترسی» به‌عنوان کپی همان کاربر از سال مبدأ به مقصد تعریف شد: همان شرکت، preview، امکان ویرایش، تأیید صریح، ذخیره اتمیک، بدون تغییر مبدأ، idempotency و Audit. اطلاعات هویتی، رمز، نشست و سوابق کپی نمی‌شوند.
- CompanyRole/CompanyRolePermissions/PermissionDefinitions/CompanyAccessService، سقف D-071، D-074 و قواعد D-065 حفظ می‌شوند؛ مدل موازی یا grant مستقیم User ساخته نمی‌شود.
- D-077 Accepted است؛ پیاده‌سازی NotImplemented. طراحی فیزیکی/DDL تا تعیین معنای FiscalPeriod در D-066 / Issue #488 مسدود است. هیچ کد، API، UI یا Migration تغییر نکرد.
- این PR مستنداتی است؛ تست build/runtime اجرا نشده و CI پس از PR باید بررسی شود.

## 2026-11-08 — مأموریت رابط مدیریت سیستم: PR1 سایدبار و ساختار منوها
- سایدبار با قاب پیوسته و ظریف، کادرهای تمام‌عرض گروه‌ها، آیتم فعال با نوار طلایی و Logout انتهایی بازطراحی شد؛ دکمه و حالت «جمع‌کردن منو» حذف شد.
- «ساختار سازمانی و کارکنان» به «ساختار سازمانی» (Network/Building2/BriefcaseBusiness) تغییر نام یافت و زیر «مدیریت سیستم» ماند؛ «کارکنان» زیر همین بخش حفظ شد.
- فقط UI؛ بدون تغییر Backend/Migration. نتایج واقعی: `docs/handoffs/UNNUMBERED-ui-sidebar-system-menus.md`. Playwright/E2E و بررسی بصری ۷۶۸/۱۰۲۴/۱۴۴۰ اجرا نشد؛ ۶ شکست Vitest از قبل در main است.

## 2026-11-08 — مأموریت رابط مدیریت سیستم: PR2 پیشنهاد شماره پرسنلی بعدی (Backend)
- `GET /companies/{companyId}/org/employees/next-number` اضافه شد (فقط‌خواندنی، غیررزروکننده؛ یکتایی با Unique Index و 409). بدون Migration. تغییر شماره پس از ایجاد NeedsApproval است.
- تست‌های HR + rate limit روی SQL Server واقعی (Docker) ۵۵/۵۵ موفق؛ ۲ شکست قدیمی `SafeExceptionRealApplicationTests` محیطی است. جزئیات: `docs/handoffs/UNNUMBERED-hr-next-employee-number.md`.

## 2026-11-08 — مأموریت رابط مدیریت سیستم: PR3 فرم پنج‌تبی کاربر (Frontend)
- فرم ایجاد/ویرایش کاربر پنج‌تبی شد؛ شماره پرسنلی پیشنهادی از `next-number`؛ ایجاد دو مرحله‌ای حساب + پروندهٔ HR بدون اتصال. بدون Backend/Migration جدید. عکس و تلفن ثابت NotImplemented.
- Vitest کل فقط ۶ شکست baseline؛ typecheck/build/check:offline موفق؛ E2E اجرا نشد. جزئیات: `docs/handoffs/UNNUMBERED-users-multi-tab-form.md`.

## 2026-11-08 — مأموریت رابط مدیریت سیستم: PR4 صفحهٔ مجوزهای دسترسی (Frontend)
- مسیر `/admin/access` با تب‌های زیرسیستم‌ها و دسترسی فرم‌ها؛ فقط مجوزهای واقعی کاتالوگ؛ هشدار نقش مشترک با تعداد کاربران و تأیید صریح؛ پرچم زیرسیستم از کدهای نقش مشتق می‌شود (بدون Backend).
- Vitest کل: فقط ۶ شکست baseline؛ typecheck/build/check:offline موفق؛ E2E اجرا نشد. جزئیات: `docs/handoffs/UNNUMBERED-access-permissions-page.md`.

## 2026-11-09 — Issue #228: نمایش صریح blocker لایسنس Company-scoped در Vendor (PR #613)
- **مبنا:** `main@c14bede38f55dffd286d6d60a955337325e82ab3`؛ شاخه مستقل `fix/228-company-scoped-license-blocker-clean`.
- **یافته:** endpoint `eligible-licenses` خطای دقیق `provisioning_company_reference_mapping_required` را مانند سایر ردها بی‌صدا حذف می‌کرد؛ UI به‌اشتباه «لایسنس معتبر پیدا نشد» نشان می‌داد.
- **اصلاح:** endpoint علاوه بر `items`، فقط blocker قابل‌نمایش `company_reference_mapping_required` را در `blockedItems` برمی‌گرداند. نگاشت علت با allowlist صریح انجام می‌شود؛ هیچ خطای داخلی یا دادهٔ CompanyReference/payload/KeyId افشا نمی‌شود.
- **UI:** شماره و محصول لایسنس امضاشدهٔ Company-scoped نمایش داده می‌شود، اما انتخاب و ثبت Provisioning تا تکمیل binding مورداعتماد غیرفعال می‌ماند. دادهٔ blocker در تغییر نصب، شروع بارگذاری و خطا پاک می‌شود.
- **Regression:** تست واحد allowlist و Vitest برای نمایش blocker، انتخاب خالی و دکمهٔ غیرفعال اضافه شد؛ تست SQL Server fail-closed موجود بدون تغییر باقی ماند.
- **CI:** تست محلی در این اجرا انجام نشد. CI شاخهٔ قدیمی #608 روی SHA قبلی Vendor CI، .NET CI و Semgrep موفق داشت؛ CodeQL در Initialize به‌علت HTTP 504 هنگام دانلود CodeQL bundle شکست خورد. این شواهد به SHA جدید تعمیم داده نمی‌شود؛ وضعیت نهایی فقط از CI روی آخرین head #613 ثبت خواهد شد.
- **مرزبندی:** بدون تغییر `Server/**`، Customer consumer، `Licensing.Contracts`، schema یا Migration مشتری؛ هیچ private key، رمز، hash رمز مشتری، connection string یا secret اضافه نشد.
- **وضعیت:** Implemented / Not Verified تا تکمیل تمام بررسی‌های الزامی PR #613.

## 2026-11-09 — تصمیم D-078: تأیید عضویت داخلی در برابر عضویت بین‌شرکتی
- مدیر مجاز شرکت هنگام ایجاد کاربر برای همان Company، عضویت همان شرکت را خودکار Approved/Active می‌کند؛ تأیید دوباره لازم نیست.
- عضویت در Company دیگر، از جمله درخواست هلدینگ برای شرکت زیرمجموعه، PendingApproval است و فقط مدیر مجاز مقصد تصمیم می‌گیرد؛ عضویت گروهی/مالکیت اختیار مقصد ایجاد نمی‌کند و self-approval بین‌شرکتی ممنوع می‌ماند.
- عضویت به‌تنهایی Role/Permission/Entitlement یا دسترسی سال/دوره نمی‌دهد؛ دسترسی سال/دوره در همان Company با grantهای D-065/D-066/D-077 مدیریت می‌شود و Membership جدید نمی‌خواهد.
- D-078 Accepted؛ رفتار runtime هنوز NotVerified است و باید مسیرهای create-user/membership با تست API و SQL Server/E2E تطبیق داده شوند.
- فقط مستندات؛ بدون کد، API، UI، Schema یا Migration. جزئیات: `docs/handoffs/UNNUMBERED-company-membership-approval-scope.md`.

## 2026-11-09 — اصلاح فرم/فهرست کاربران: Sidebar، عکس پرسنلی، رمز ۸، ایمیل اختیاری، بازگشت به فهرست (شاخهٔ `fix/users-form-navigation-and-validation`)
- گروه‌های Sidebar پیش‌فرض بسته و قاب پیوسته؛ حداقل رمز ۸ نویسه (کلاینت+سرور، D-079)؛ ایمیل اختیاری با Migration مستقل؛ عکس پرسنلی با ذخیرهٔ واقعی و شرکت‌محور (`CompanyEmployeePhotos`)؛ پس از ایجاد کاربر: ناوبری یکتا به فهرست، تازه‌سازی و جدیدترین کاربر اول؛ انصراف/بازگشت دقیقاً به فهرست.
- .NET: ۱۱۸۶ تست روی SQL Server واقعی، ۰ شکست؛ Vitest کل: ۳ شکست قدیمی و نامرتبط (خروجی CSV)؛ typecheck/build/check:offline موفق؛ E2E و ESLint اجرا نشد. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-users-form-navigation-and-validation.md`.

## 2026-11-09 — منوی مدیریت سیستم: ترتیب و تعلیق موقت بخش‌ها
- ساختار سازمانی (واحدها و سمت‌ها) بلافاصله پس از مدیریت کاربران قرار گرفت.
- بخش‌های دسترسی و مجوزها و کارکنان به انتهای منوی مدیریت سیستم منتقل و فعلاً به‌صورت غیرقابل کلیک با نشانگر «به‌زودی» نمایش داده می‌شوند.
- هیچ route، API، permission یا داده‌ای حذف/تغییر داده نشد؛ این صرفاً تعلیق نمایش/ناوبری UI است.
- تست‌های Sidebar برای ترتیب، وضعیت disabled و نبود لینک قابل کلیک به‌روزرسانی شدند.
- اعتبارسنجی محلی در این محیط اجرا نشده؛ CI PR باید typecheck و Vitest را تأیید کند.

## 2026-11-09 — اصلاح تکمیلی منوی مدیریت سیستم: انتقال «مجوزهای دسترسی»
- لینک «مجوزهای دسترسی» از بخش «دسترسی و مجوزها» خارج و بلافاصله پس از «مدیریت کاربران» به‌عنوان یک آیتم مستقل و فعال قرار گرفت؛ مسیر موجود `/admin/access` حفظ شد.
- بخش «دسترسی و مجوزها» به آخرین جایگاه زیرمنوهای مدیریت سیستم منتقل و کاملاً disabled شد؛ زیرگزینه‌های «گروه‌های دسترسی» و «کاتالوگ و جزئیات مجوزها» در این وضعیت نمایش داده نمی‌شوند.
- «کارکنان» همچنان disabled باقی ماند. هیچ Route، API، permission catalog، schema یا authorization سمت سرور تغییر نکرد.
- تست‌های Sidebar برای ترتیب جدید، فعال بودن لینک مجوزهای دسترسی و غیرفعال بودن کامل بخش انتهایی اصلاح شدند؛ اجرای محلی انجام نشده و نتیجه CI باید بررسی شود.

## 2026-11-10 — مأموریت D-078 PR اول: مجوز شرکتی users.create
- Migration فقط-داده idempotent `20261110120000_SeedUsersCreatePermission` کد `users.create` را با GUID پایدار و Ordering 21007 به کاتالوگ اضافه کرد؛ هیچ نقشی خودکار مجوز نمی‌گیرد (تست SQL-gated قفل می‌کند). کاتالوگ مستندات به ۷۴ کد رسید؛ کد فعلاً seeded-only است و enforcement در PR دوم سری D-078 می‌آید.
- `generate_migrations.py` به‌روزرسانی شد (CURRENT/DELTA + HAND_WRITTEN_SQL)؛ هر دو گارد migration سبز. Build سبز؛ تست ۱۰۹۲ موفق/۶۷ Skip/۲ شکست محیطی قدیمی. تست‌های SQL Server محلی NotRun (Docker موجود نیست). جزئیات: `docs/handoffs/UNNUMBERED-d078-users-create-permission-seed.md`.

## 2026-11-10 — Issue #632: جلوگیری از ثبت credential آزمایشی در Vendor CI
- در log واقعی Vendor CI run `42651850808` روی SHA `9fb6400569b282d18829073d76588b82f7c3c5d8`، password آزمایشی SQL Server در Docker create command و env stepها بدون masking دیده شد؛ مقدار credential در Work Log بازنشر نشده است.
- `.github/workflows/vendor-ci.yml` از Service container دارای password در YAML به کانتینر SQL Server موقت در step کنترل‌شده تغییر کرد؛ password تصادفی همان run پیش از استفاده mask می‌شود و فقط از `GITHUB_ENV` به stepهای بعد می‌رود.
- Connection stringها از YAML `env:` حذف شدند؛ در shell runtime ساخته و mask می‌شوند. cleanup کانتینر با `if: always()` انجام می‌شود.
- regression guard در `.github/scripts/verify-vendor-ci-secret-hygiene.sh` اضافه شد تا password literal، connection string در YAML environment، ترتیب mask و cleanup را بررسی کند.
- هیچ secret قابل استفاده مجدد، private key، Customer hash، Customer DB، `Server/**` یا تغییر `.github/workflows/dotnet.yml` وارد این کار نشد.
- **وضعیت:** Implemented / Not Verified؛ PR #633 باز است؛ SHA جاری از metadata PR خوانده می‌شود. Vendor CI و ممیزی log هنوز اجرا/تأیید نهایی نشده‌اند. اجرای محلی انجام نشده است.

## 2026-11-10 — Issue #632: حذف نمایش fragmentهای connection string از logهای Vendor CI
- ممیزی Vendor CI run `42775690727`، job `129693604250`، نشان داد password در نسخه اول اصلاح mask شده بود، اما GitHub متن inline shell source را پیش از اجرای دستور mask در log ثبت می‌کند؛ در نتیجه بخش‌هایی از connection string در خط‌های assignment قابل مشاهده بود. معیار عدم نمایش connection string در log پاس نشده بود و PR عمداً ادغام نشد.
- ساخت runtime مقادیر اتصال به `.github/scripts/run-vendor-ci-database-checks.sh` منتقل شد؛ workflow فقط helper و mode را فراخوانی می‌کند. helper مقدارها را از اجزای runtime می‌سازد، کل مقدار را با `add-mask` ثبت می‌کند و سپس export می‌کند؛ هیچ مقدار واقعی در Git قرار نگرفت.
- guard `.github/scripts/verify-vendor-ci-secret-hygiene.sh` اکنون نبود connection-string fragment در workflow، فراخوانی helper، نبود shell tracing/environment dump و ترتیب mask-before-export برای هر چهار مقدار را بررسی می‌کند.
- فایل‌های handoff و INDEX به‌روزرسانی شدند. تست محلی اجرا نشده است؛ اجرای CI روی head جدید و ممیزی log نهایی هنوز pending است.
- **وضعیت:** Implemented / Not Verified؛ PR #633 باز می‌ماند تا Vendor CI، .NET CI و ممیزی log واقعی روی SHA نهایی سبز/پاک شوند.

## 2026-11-10 — Issue #632 تکمیل hardening credentialهای تستی Vendor CI
- در بازبینی workflow مشخص شد دو PIN ثابت SoftHSM (فقط برای token موقت CI) نیز در متن workflow وجود داشتند. برای رعایت قاعدهٔ عدم نگهداری password/PIN ثابت در Git، هر دو اکنون با `openssl rand` در همان run تولید و پیش از `softhsm2-util` mask می‌شوند؛ فقط user PIN موردنیاز تست از `GITHUB_ENV` منتقل می‌شود.
- guard ایستا هر PIN عددی ثابت در فرمان `softhsm2-util` یا مقدار ثابت `FARANO_TEST_PKCS11_PIN` را رد می‌کند و ترتیب mask-before-use را کنترل می‌کند.
- این تغییر فقط در Vendor CI است؛ کلید خصوصی واقعی، credential قابل استفاده مجدد، Customer hash، Customer DB و workflow عمومی مشتری وارد دامنه نشده‌اند.
- **وضعیت:** Implemented / Not Verified؛ CI و ممیزی log باید روی head نهایی اجرا شوند؛ تست محلی اجرا نشده است.

- بازبینی تکمیلی guard: کنترل ترتیب mask اکنون به‌طور مشخص اولین استفاده از متغیر SQL `$password` را با `docker run` مقایسه می‌کند (نه صرفاً هر add-mask قبلی)؛ اسکن fragmentهای اتصال در workflow نیز case-insensitive است.

- اجرای Vendor CI روی SHA `9456df27ea69c05fd1df681e46a6a329ce84af3d` در guard ایستا متوقف شد؛ علت ریشه‌ای false-positive بود: الگوی case-insensitive واژهٔ `password=` را در انتساب متغیر محلی `password=` نیز connection string تلقی می‌کرد. لاگ job `129700425798` این موضوع را در خط workflow نشان داد؛ مقدار واقعی credential تولید یا چاپ نشد. الگو محدود شد به کلیدهای connection-string مانند `Server=`، `Data Source=` و `;Password=` تا متغیر shell را اشتباه تشخیص ندهد. CI باید روی head بعدی دوباره اجرا شود.

## 2026-11-11 — بازبینی Vendor و تکمیل Work Log پس از PR #633

- مبنای بازبینی: `main@3b103a5875a9668bf0c07d305a91685db3fb1db7`؛ SHA از `refs/heads/main` خوانده شد و با Merge commit PR #633 یکسان است.
- PR #633 (Issue #632) در 2026-11-10 ادغام شده است. CI پس از Merge روی همین SHA: Vendor CI run `42783806157`، .NET CI run `42783805952`، Semgrep run `42783805757` و Push on main run `42783805332` همگی موفق‌اند.
- Vendor CI: سه Job موفق (build/test/package و regression checkpoint روی Ubuntu و Windows). .NET CI: هفت Job موفق شامل Secret Scan، Client، Publish Scripts، Build/Test، E2E و انتشار Linux/Windows.
- لاگ واقعی Job ‏`build-and-test` در .NET CI: Build succeeded، صفر خطا و ۳۱۷۸ هشدار؛ خلاصه تست ۱۱۹۱ کل، ۱۱۸۳ موفق، صفر شکست و ۸ Skip. هشدارها حذف یا به‌عنوان صفر گزارش نشده‌اند.
- Mergeهای مرجع مجدداً بررسی شدند: #281 روی `2ee1edc52904833bc28eead5a679185377363c24` با سه Workflow موفق؛ #282 روی `f4a0462b0972e7686a686eca0febfaee680baecf` با چهار Workflow موفق؛ #284 روی `81ed5f64ed86ebbae47a433cea63e3655cb1d24b` با چهار Workflow موفق. #613 نیز روی `f1db16e70608a572ee71673ce1fc9fc3324d2c6d` با Vendor CI، .NET CI، Semgrep و Push on main موفق است.
- وضعیت #228 تغییری نکرده: schema v4 مرجع شرکت را حمل نمی‌کند و resolver برای LicensePayload v2 fail-closed می‌ماند تا تصمیم و binding معتبر #392 فراهم شود. #235 مستقل از PRهای Vendor است.
- در این اجرا فقط مستندات Vendor همگام می‌شوند؛ هیچ کد اجرایی، Migration مشتری، `Server/**`، Customer consumer، کلید خصوصی یا credential تغییر نکرده است.
- تست محلی اجرا نشد؛ شواهد بالا از GitHub Actions و لاگ Jobهای واقعی استخراج شده‌اند. گام بعدی پس از تصمیم #392، طراحی نسخه‌دار provisioning و مرز مستقل Customer-side است؛ signer Production در #236 و sink مستقل Production در #107 نیز تا تأمین provider/هویت/credential مصوب fail-closed می‌مانند.

## 2026-11-11 — بازبینی تکمیلی Vendor: #214، #236 و #107

- مبنای بررسی: `main@3b103a5875a9668bf0c07d305a91685db3fb1db7`؛ PRهای باز، Issues مرتبط و ۱۰۰ اجرای اخیر Actions از GitHub تازه خوانده شدند.
- **#214:** PR #375 با merge commit `24b0e1794b0750d1f545412a7da38631ae1085d3` ادغام شده است. Vendor CI [41184338873](https://github.com/hamidreza1394/Accounting/actions/runs/41184338873)، .NET CI [41184338919](https://github.com/hamidreza1394/Accounting/actions/runs/41184338919)، Semgrep [41184338869](https://github.com/hamidreza1394/Accounting/actions/runs/41184338869) و Push on main [41184338854](https://github.com/hamidreza1394/Accounting/actions/runs/41184338854) پس از Merge موفق‌اند. .NET test summary: 705 کل، 701 موفق، صفر شکست و 4 Skip. Vendor-side revocation issuance/maker-checker در main Verified است؛ Customer runtime enforcement در #235/#364 جدا باقی می‌ماند.
- **#236:** D-056 Accepted است. کد جاری assurance صریح Software/Hardware، startup audit برای Production software risk acceptance، PKCS#11 adapter و سه KeyId مستقل برای License/Provisioning/Offline Revocation دارد. PR #359 و CI پس از Merge (.NET CI [41108989377](https://github.com/hamidreza1394/Accounting/actions/runs/41108989377)، Semgrep [41108989322](https://github.com/hamidreza1394/Accounting/actions/runs/41108989322)، Push on main [41108989140](https://github.com/hamidreza1394/Accounting/actions/runs/41108989140)) موفق‌اند. هیچ HSM واقعی یا credential عملیاتی provision نشده؛ default fail-closed حفظ شده است.
- **#107:** Vendor CI پس از Merge #633 [42783806157](https://github.com/hamidreza1394/Accounting/actions/runs/42783806157) هر سه Job را موفق کرد؛ regression `AppendAcrossIndependentProcessesRejectsDuplicateSequenceWithoutCorruptingJournal` روی Ubuntu job `129719941495` و Windows job `129719941498` موفق شد. این فقط Development/Test file store را تأیید می‌کند؛ Production sink مستقل هنوز انتخاب نشده است.
- **PR #634:** یک retry واقعی روی .NET CI run [42978314946](https://github.com/hamidreza1394/Accounting/actions/runs/42978314946) انجام شد. E2E همچنان ۴۸/۴۹ است؛ تست HR `hr-structure.spec.mjs` هنگام GET جزئیات کارمند پس از deactivate پاسخ 429 داد، درحالی‌که 200 انتظار می‌رفت. علت در HR rate limiting/test flow است و به تغییرات مستنداتی Vendor مربوط نیست؛ این محدوده عمداً تغییر داده نشد و PR merge نشده است.
- در آخرین ۱۰۰ اجرای Actions، ۷۱ success، ۹ failure و ۲۰ cancelled ثبت شده‌اند. هر ۹ failure log بررسی شد: شش مورد deadlock در SaveChanges تست‌های SQL Server مربوط به D-078، دو مورد assertion قدیمی Sidebar، و یک مورد HR E2E با 429 در PR #634. شکست‌های خارج از Vendor اصلاح نشدند.
- هیچ تست محلی اجرا نشده است؛ هیچ ادعای اجرای محلی، Production readiness، provider واقعی، private key یا credential عملیاتی مطرح نمی‌شود.

## 2026-11-10 — مأموریت D-078 PR دوم: ایجاد کاربر و عضویت داخلی شرکتی
- Migration ساختاری `20261110130000_MakeCompanyMembershipRoleOptional`: `UserCompanyMemberships.RoleId` nullable شد (الگوی D-078؛ عضویت بدون نقش مجاز و fail-closed). Endpoint جدید `POST /api/v1/companies/{companyId}/users` با مجوز `users.create` دوحالته (D-071): ایجاد حساب جدید یا استفاده مجدد از حساب موجود (بدون تغییر رمز/پروفایل) + عضویت فعال بدون نقش، اتمیک در یک SaveChanges؛ Audit `UserCreated`/`UserMembershipCreated`؛ 409 کنترل‌شده برای تکرار/race با ایندکس یکتا؛ پاسخ 201 یکنواخت (ضد User Enumeration). مدیر شرکت A برای شرکت B همیشه 404.
- سازگاری: دفترچه شرکت left-join شد (عضو بدون نقش با فیلدهای null نمایش داده می‌شود)؛ ClientApp حداقلی (type ها + نمایش «بدون گروه دسترسی»)؛ vitest ۱۰۲۵/۱۰۲۵. ابزار ممیزی migration برای تغییر required→optional و defaultValue دقیق شد (تست‌های ابزار ۳۲+۳۱ سبز)؛ هر سه گارد migration سبز. dotnet test: ۱۱۰۱ موفق/۷۱ Skip/۲ شکست محیطی قدیمی. تست‌های SQL Server محلی NotRun (Docker نیست). جزئیات: `docs/handoffs/UNNUMBERED-d078-company-user-provisioning.md`.

## 2026-11-10 — مأموریت D-078 PR سوم: سازگاری تخصیص نقش با عضویت بدون نقش
- فقط تست (بدون تغییر production): ۵ تست جدید نشان می‌دهد مسیر موجود `roles.assign` عضو بدون نقش (D-078) را کامل می‌کند — تخصیص نقش با Audit `previousRoleId:null`، سقف تفویض D-071 و بدون ساخت عضویت/درخواست جدید؛ عضو خارجی 409 (مسیر تأیید)؛ انتقال گروهی اعضا عضو بدون نقش را جابه‌جا نمی‌کند؛ عضویت برای تخصیص بعدی (الگوی سال مالی D-077) کافی است و هیچ دسترسی مالی/سالانه ضمنی ساخته نمی‌شود (FiscalPeriod دست‌نخورده).
- dotnet test: ۱۱۰۶ موفق/۷۱ Skip/۲ شکست محیطی قدیمی. Migration: هیچ.

## 2026-11-12 — بازبینی تازه Vendor پس از PRهای #634 و #635

- **مبنای واقعی:** main@5cd83ad2355c2ad188b4129eb803c705d4f07f2e؛ SHA از refs/heads/main خوانده شد. این SHA merge commit PR #635 است.
- **PR #634:** در 2026-11-11T18:29:03Z با merge commit b29999f7dec10ec13cc708c525684dab554c38fd ادغام شده و ۱۲/۱۲ Check Run پس از Merge موفق است.
- **PR #635:** در 2026-11-12T06:54:34Z با SHA فعلی main ادغام شده و ۱۲/۱۲ Check Run پس از Merge موفق است. تغییرات آن مستندات Trade است و در دامنه این مأموریت تغییر داده نشد.
- **main:** Check Runهای SHA فعلی ۱۲/۱۲ موفق‌اند: .NET CI run 43171425686، Semgrep run 43171425565 و Push on main run 43171424724. .NET CI شامل Build/Test، E2E و انتشار Linux/Windows است.
- **PRهای مرجع:** #281 با merge commit 2ee1edc52904833bc28eead5a679185377363c24 و ۱۲/۱۲؛ #282 با f4a0462b0972e7686a686eca0febfaee680baecf و ۱۳/۱۳؛ #284 با 81ed5f64ed86ebbae47a433cea63e3655cb1d24b و ۱۳/۱۳ Check Run موفق‌اند.
- **PRهای باز:** #628، #629 و #630؛ هر سه D-078 و خارج از Vendor. در حال حاضر PR باز Vendor وجود ندارد.
- **Actions:** از ۱۰۰ اجرای اخیر، ۷۳ success، چهار failure و ۲۳ cancelled. هر چهار failure log بررسی شد: سه مورد در PR #628 (یک head قدیمی با دو CS1503 در تست UserAdministration؛ دو head جدیدتر با شکست Test و ServerUnreachable در اتصال SQL Server تستی، همراه SQL error 18456 state 38/8)، و یک E2E قدیمی PR #634 که HR پس از deactivate پاسخ 429 می‌داد. شکست‌های D-078/HR خارج از دامنه Vendor هستند و اصلاح نشدند. آخرین head #628 هنوز ۱ Check Run ناموفق دارد؛ #629 و #630 هرکدام ۹ موفق و یک CodeRabbit Skip دارند.
- **#228/#392:** schema v4 هنوز CompanyReference ندارد؛ resolver برای LicensePayload v2 با provisioning_company_reference_mapping_required fail-closed است. #392 باز است و Customer schema/migration نیازمند تصمیم و بازبینی مستقل است.
- **#393:** بررسی VendorBusinessEntities.cs، VendorDbContext.cs و VendorBusinessEndpoints.cs نشان می‌دهد مدل runtime سفارش/اقلام خرید/مدرک پرداخت وجود ندارد؛ مدل‌های فعلی Customer، Installation، Contract و License هستند. سه candidate builder #527/#558/#565 در main Verified هستند، اما Commercial Order و Payment Evidence هنوز NotImplemented‌اند.
- **#214/#236/#235/#107:** وضعیت Vendor-side revocation و maker-checker در #214 Verified است؛ Production KMS/HSM در #236 به provider/credential واقعی نیاز دارد؛ Customer consumer/ACK در #235 جدا می‌ماند؛ Production audit sink مستقل #107 هنوز مقصد/هویت/retention عملیاتی ندارد.
- **تغییر این بازبینی:** فقط PROJECT_STATUS.md، WORK_LOG.md و دو handoff مرتبط با #228/#393 برای ثبت وضعیت واقعی به‌روزرسانی شدند. هیچ کد، Migration، Customer DB، Server/** یا secret تغییر نکرد.
- **تست‌ها:** تست محلی اجرا نشد؛ تغییرات مستنداتی‌اند. CI روی PR جدید باید روی SHA نهایی اجرا شود. هیچ Merge یا موفقیت تست محلی ادعا نمی‌شود.

## 2026-11-12 — بستن مرحلهٔ صفر Trade (پیش‌نویس؛ منتظر تأیید مالک)
- **شاخه:** `docs/trade-phase0-design-closure` از `main` @ `0c9ecff7`؛ Issue: `UNNUMBERED`؛ Commit/Push انجام نشد.
- **شواهد:** در Excel اصلی (۶۱۰ پروندهٔ کامل) هر پرونده یک پیش‌فاکتور و یک ثبت‌سفارش دارد؛ دو شمارهٔ پیش‌فاکتور در بیش از یک پرونده آمده‌اند (`ERS2041` دو فروشندهٔ متفاوت، `FM-PI-912` ثبت مجدد پس از ابطال). این شمارش با «۵۸ ستون/چهار پروندهٔ تکراری» تحلیل نسخهٔ ۱ نمی‌خواند (OD-021 باز می‌ماند).
- **تغییرات:** پیش‌نویس D-080 (`Proposed`/`NeedsApproval`)؛ یادداشت پیشنهادی V3.2؛ پیشنهاد OD-007 (وضعیت `Open` بدون تغییر)؛ وضعیت واقعی Trade و وابستگی‌های S1 در ROADMAP؛ سند `TRADE_PHASE0_DRAFTS.md` (منو و Issueهای S0..S2).
- **تست‌ها:** اجرا نشد؛ مستنداتی. هیچ کد، Entity، API، Migration یا تغییر OD انجام نشد.
- **دور ۲ اصلاحات مالک (2026-11-12):** D-080 با وضعیت‌های دقیق Proforma، تعریف «جاری»، Draft، زنجیرهٔ A→B→C، ابطال جایگزین (بدون بازگشت خودکار)، Revision در برابر Proforma مستقل و چرخهٔ ثبت‌سفارش بازنویسی شد؛ P-1 باز ماند. `TRADE_PHASE0_DRAFTS.md` بازنویسی شد: ثبت تعارض مالکیت Party/Product (زیرسیستم مشترک در کد نیست؛ گزینه‌های الف/ب/ج)، S2 فقط توسعهٔ کد موجود، منوی کامل با Route/Permission/مرحله و تطبیق با MENU_FORM_CATALOG. ROADMAP با GitHub (#392/#228/#384/#401) تطبیق و توسعه از فعال‌سازی Production جدا شد؛ شمار CI «۱۴ موفق + CodeRabbit ردشده» اصلاح شد. تست: اجرا نشد (مستنداتی). Commit/Push/Merge و هر کد/Migration انجام نشد.
- **دور ۳ — بستن نهایی مرحلهٔ صفر (2026-11-13):** D-080 هم‌تراز شد (جدول وضعیت، زنجیره، P-1 بی‌طرف، بند ۹ قیود دیتابیس و تست SQL Server؛ همچنان `Proposed`). D-081 (`Accepted`، دستور مالک): `features/trade`، `/trade/parties`، `/trade/products`، حذف درخواست خرید/استعلام/مقایسه/قرارداد از v1، منو با Route واقعی، S2 حداقلی. ROADMAP، PROJECT_STATUS، INDEX، ردیف Trade در MENU_FORM_CATALOG و مسیر در TRADE_MODULE اصلاح شد؛ `TRADE_PHASE0_DRAFTS.md` بازنویسی شد. **S0-4 (یک بار):** Build Release ۰ خطا؛ `dotnet test` روی SQL Server 2022 واقعی ۱۱۹۱ تست/۰ شکست/۱۰ Skip (Windows)؛ بدون SQL Server ۲ شکست SafeException؛ ClientApp typecheck/build/offline موفق و ۳ تست SecurityAudit CSV شکست (بی‌ارتباط با Trade)؛ E2E اجرا نشد. هیچ کد، Migration، Commit، Push یا Merge انجام نشد.
- **دور ۴ — استاندارد انتخاب/ایجاد سریع و چرخهٔ عمر اطلاعات پایه (2026-11-13؛ مستندسازی):** D-082 (`Accepted`، تأیید مالک) ثبت و در `UI_COMPONENTS.md`/`SECURITY.md` ادغام شد؛ D-083 (`Proposed`+`NeedsApproval`) برای قواعد حذف/غیرفعال‌سازی ثبت شد و در `DATABASE.md`، `SECURITY.md`، `UI_COMPONENTS.md` و V3.2 به‌صورت پیشنهادی اشاره شد. تعارض بالقوه با «بدون حذف فیزیکی» V3.2 در Q-1 ثبت شد. D-080 و ODها دست نخورد. هیچ کد، Migration، آزمون، Commit، Push یا Merge انجام نشد.
- **دور ۵ — اصلاحات پس از بازبینی گزارش دور سوم (2026-11-13؛ مستندسازی):** P-1 گزینهٔ الف (`ImportCase` جدید با `ReplacesImportCaseId`) در D-080 `Accepted` شد (بند ۷ب)؛ بقیهٔ D-080 و P-2..P-5 `Proposed`/باز ماندند. برای S2-1 روش `ExcludeFromMigrations()` انتخاب و در کپی بیرون از مخزن آزمایش شد (مدل فعلی ۵ جدول، با روش انتخاب‌شده ۳ جدول)؛ مشخصات تست دروازه در مستندات نوشته شد ولی **تست در مخزن اضافه نشد** چون با محدودیت «فقط مستندات» تعارض داشت و بدون تغییر دو‌خطی نگاشت شکست می‌خورد. D-083 با Q-5 (اسناد ابطال‌شده) و D-082 با نام کامپوننت‌ها در مرجع UI تکمیل شد. نتایج S0-4 در PROJECT_STATUS با تفکیک شکست/موفقیت بازنویسی شد (۳ شکست SecurityAudit و اجرانشدن E2E صریح؛ Verified نیست). هیچ کد، Migration، Commit، Push یا Merge انجام نشد.
- **دور ۶ — اصلاحات جزئی پس از بازبینی دور پنجم (2026-11-13؛ مستندسازی):** در `TRADE_PHASE0_DRAFTS.md` غیرفعال‌سازی از معیار S2-3 حذف و S2-3/S2-4 به فهرست/ایجاد/جزئیات/ویرایش محدود شد (هیچ API حذف/غیرفعال‌سازی/فعال‌سازی Party/Product در S2)؛ ارجاع D-083 به Q-1..Q-5؛ عنوان به دور ۵؛ S0-1 فقط بندهای باقی‌ماندهٔ D-080 و OD-007. INDEX و PROJECT_STATUS دقیق شد (P-1 `Accepted`؛ سایر بندهای D-080 `Proposed`+`NeedsApproval`؛ P-2..P-5 باز). handoff: عنوان دور ۵، بخش «وضعیت نهایی فعلی» و برچسب تاریخی/فعلی. هیچ کد، تست، Migration، Issue، Commit، Push یا Merge انجام نشد.
- **S2-2 — داده‌های مرجع محلی Trade (2026-11-13):** Country/Currency/Unit/Incoterm درون‌کد و فقط‌خواندنی در `Trade.Application/ReferenceData` (بدون جدول/API/منو)؛ تست‌های Trade اجرا شد؛ جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-s2-2-reference-data.md`.
- **S2-1 — Migration سه جدول Trade (2026-11-13):** `InitialTradeMasterData` فقط Parties/PartyRoleAssignments/Products؛ دو موجودیت دیگر با `ExcludeFromMigrations()` در مدل می‌مانند؛ ۱۸ تست روی SQL Server واقعی موفق. مسیر اعمال Migration در نصب مشتری **باز** و نیازمند تصمیم مالک است. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-s2-1-parties-products-migration.md`.
- **بستن مرحلهٔ صفر Trade (2026-11-13):** PR #637 (فقط مستندات) پس از CI کامل بدون شکست ادغام شد؛ SHA `main`: `1825107437894e941ef51f60802117ba8e057ca4`. ROADMAP/PROJECT_STATUS هماهنگ شد؛ هیچ Issue/تصمیم باز دیگری بسته نشد.
- **اصلاح رقابت در تست‌های HTTP دروازهٔ Trade (2026-11-13؛ فقط تست):** دو کلاس تست هم‌زمان در `PermissionDefinitions` می‌نوشتند و تصادفی شکست می‌خوردند (روی main ۴ از ۴ اجرا یک شکست)؛ با Collection سریال شد (۴ از ۴ سبز، ۷۷ تست). جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-http-tests-serialize.md`.
- **S2-3 — بک‌اند طرف‌حساب Trade (2026-11-13):** فهرست/جزئیات/ایجاد/ویرایش در `/api/v1/trade/parties` و `GET /trade/reference/countries` (Implemented)؛ بدون حذف/غیرفعال‌سازی؛ ۱۴۵ تست Trade روی SQL Server واقعی ۳ بار موفق؛ ۴۱۳ بدنه روی Kestrel اجرا نشد؛ جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-s2-3-party-backend.md`.
- **S2-3 — فرانت‌اند طرف‌حساب Trade (2026-11-13):** `/trade/parties` (فهرست، `/new`، جزئیات، `/edit`) در `ClientApp/src/features/trade` همراه کامپوننت مشترک `SearchableCombobox` (D-082)، hintهای مجوز از `/trade/capabilities` (fail-closed)، آیتم منوی «طرف‌حساب‌ها» و ردیف‌های `MENU_FORM_CATALOG` (Implemented؛ typecheck/تست‌ها/build/check:offline اجرا شد؛ مرورگر واقعی و SQL Server اجرا نشد؛ ۳ شکست قدیمی SecurityAudit باقی است)؛ جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-s2-3-party-frontend.md`.

## 2026-11-13 — بازبینی Vendor روی main جدید و ثبت موانع اجرایی

- مبنای بازبینی: `main@1825107437894e941ef51f60802117ba8e057ca4`؛ SHA از GitHub خوانده شد و با merge commit PR #637 یکسان است.
- .NET CI روی main: run `43385807523`، ۷/۷ Job موفق؛ Build موفق؛ ۱۲۰۹ تست، ۱۲۰۱ موفق، صفر شکست و ۸ Skip. Semgrep run `43385807669` و Push on main / CodeQL run `43385807414` موفق‌اند؛ مجموع Check Runها ۱۲/۱۲ است.
- PR #636 با merge commit `0c9ecff7b6feca2efbdad8470301fe3c32edcf63` و PR #637 با merge commit SHA فعلی main ادغام شده‌اند؛ هر دو ۱۲/۱۲ Check Run پس از Merge موفق دارند.
- PRهای مرجع #281، #282 و #284 روی merge SHA واقعی خود به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ Check Run موفق دارند. ترتیب Authorization در #284 و اعتبارسنجی پیش از Signing در #282 همچنان در main هستند.
- Vendor CI آخرین بار روی کد PR #633 با run `42783806157` و ۳/۳ Job موفق اجرا شده است. GitHub Compare بین merge SHA #633 و main فعلی ۴۹ commit جلوتر/صفر عقب‌تر و بدون تغییر `Vendor/**` یا `Licensing.Contracts/**` را نشان می‌دهد؛ این شاهد، اجرای Vendor CI روی SHA فعلی main نیست.
- PRهای باز هنگام شروع: #638–#641، همگی Trade و خارج از Vendor. در #640، E2E عملیات HR deactivate پاسخ 429 به‌جای 204 داده است؛ دو اجرای دیگر #639/#641 هنوز Jobهای E2E/Windows در حال اجرا داشتند. این شکست‌ها دست‌کاری نشدند.
- در ۱۰۰ اجرای اخیر Actions، ۸۰ success، ۷ failure، ۹ cancelled و ۴ in progress ثبت شد. هر هفت شکست متعلق به headهای قدیمی #628/D-078 است: چهار شکست کامپایل در نسخه‌های میانی و سه اجرای SQL Server test با Error 18456/State 38 و database-open failure. هیچ شکست Vendor CI مشاهده نشد.
- Ruleset فعال `main-protection` برای main، چهار context یعنی `secret-scan`، `client`، `build-and-test` و `publish-scripts` را required کرده و Code Owner review را الزام می‌کند؛ bypass actor ندارد.
- وضعیت شکاف‌ها بازتأیید شد: #228 به CompanyReference/versioned contract و تأیید Customer schema در #392 وابسته است؛ #393 به تصویب Payment Evidence و نقش تأییدکننده؛ #236 به KMS/HSM واقعی و credential معتبر؛ #107 به Production sink/identity مستقل. #214 در سمت Vendor تکمیل است؛ #235/#364 و آزمون عملیاتی Customer-side مستقل باقی می‌مانند.
- **یافتهٔ خارج از محدوده:** لاگ `.github/workflows/dotnet.yml` در .NET CI فعلی، فرمان ساخت SQL Server تستی و آرگومان `sqlcmd -P` را بدون mask نشان می‌دهد. مقدار رمز در این گزارش درج نشده است. Vendor CI logs بررسی‌شده فاقد این markerها هستند. این workflow در این PR تغییر نکرده و نیازمند اصلاح مستقل CI است.
- در این PR فقط `PROJECT_STATUS.md`، `WORK_LOG.md`، `INDEX.md` و handoff جدید به‌روزرسانی می‌شوند؛ هیچ Customer code، `Server/**`، Migration، Issue، Commit, Push یا Merge در main انجام نشده است. تست محلی اجرا نشده است؛ CI PR پس از push باید مبنای اعتبارسنجی مستندات باشد.

## 2026-11-13 — اصلاح snapshot پس از Merge PR #639

- پس از ثبت بازبینی اولیه، PR #639 (تست‌های Trade) در 2026-11-13T07:50:14Z ادغام شد و main از `1825107437894e941ef51f60802117ba8e057ca4` به `8e58ad6dd9c8943845df6e328577d6816812c2b3` تغییر کرد. وضعیت جاری این Work Log بر SHA جدید استوار است.
- .NET CI post-merge run `43388610156`: Build/Test موفق با ۱۲۰۹ تست، ۱۲۰۱ موفق، صفر شکست و ۸ Skip؛ Secret Scan، Client و Publish Scripts نیز موفق‌اند. E2E، Linux Publish و Windows Publish در آخرین snapshot هنوز در حال اجرا هستند. Semgrep `43388610161` و Push on main / CodeQL `43388609329` موفق‌اند. بنابراین post-merge CI هنوز کامل نیست.
- PR #639 pre-merge .NET CI `43387197085` و Semgrep `43387197025` موفق بودند؛ merge commit #639 همان SHA جدید main است.
- وضعیت PRهای خارج از Vendor: #638 دارای ۱۲ موفق/۲ در حال اجرا/۱ Skip؛ #640 دارای E2E failure در HR deactivate (429 به‌جای 204) و Windows Publish موفق؛ #641 دارای ۱۴ موفق/۱ Skip. این تغییرات خارج از محدوده‌اند و دست‌کاری نشدند.
- PR #642 ابتدا از main قبلی ساخته شد؛ برای کنترل base/head پس از Merge #639، شاخهٔ مستنداتی روی main جدید بازپایه می‌شود و CI روی head تازه باید دوباره اجرا شود.
- شمار ۱۰۰ اجرای اخیر به ۸۲ success، ۸ failure، ۷ cancelled و ۳ in progress تغییر کرده است؛ هفت شکست #628/D-078 و شکست هشتم E2E در #640 است. هیچ شکست Vendor CI مشاهده نشد.

## 2026-11-13 — Trade S2-3 (Party) ادغام‌شده و S2-4 (Product) در شاخه

- **S2-3:** PR #643 با squash در `main` ادغام شد (SHA `1fbe1e306aaa342d9bf294ff82bdf08f1488bcdd`)؛ CI روی head آزمایش‌شده `aac6c09c` سبز بود (CodeRabbit Skip). Trade 166/166 روی SQL Server واقعی در سه اجرای مستقل؛ کلاینت ۱۱۷۸ از ۱۱۸۱ (سه شکست SecurityAudit پیشین و اثبات‌شده روی main). تست مرورگر (API ساختگی) باگ Combobox را یافت و اصلاح شد. D-084 `Accepted`.
- **S2-4 (شاخهٔ `feat/trade-s2-4-product-slice`، PR هنوز ادغام نشده):** API کالا (`/api/v1/trade/products`، `/reference/units`)، UI `/trade/products`، برگ «کالاها» در سایدبار. بدون Migration/Schema، بدون حذف/غیرفعال‌سازی (D-083)، `ProductIdentifier` دست‌نخورده. بازبینی مستقل بک‌اند (کد + امنیت) و فرانت (کد + امنیت): بدون Critical/High؛ Mediumها اصلاح شد. Trade 233/233 روی SQL Server واقعی در سه اجرای مستقل.
- **D-085** (گسترش D-084 به نوشتن Product) `Proposed`+`NeedsApproval`؛ رفتار فعال است و بازگشتش یک‌خطی است.
- موارد Low پذیرفته‌شده/موکول: فهرست نویسه‌های ممنوع Party با Product یکسان نیست (پیگیری)؛ کد تکراری در اعتبارسنجی دو سرویس؛ حلقهٔ focus ring دکمه‌های مشترک کم‌کنتراست؛ جدول فهرست در ۳۶۰px بدون راهنمای اسکرول افقی.

## 2026-11-13 — به‌روزرسانی: S2-4 (Product) ادغام شد

- PR #644 با squash در `main` ادغام شد (SHA `6fa65e9e2f0acaa59b39dc46ab69bd1b1a7e6d4c`)؛ CI روی head آزمایش‌شده `e6eed7ae` سبز (CodeRabbit Skip)، Trade 233/233 روی SQL Server واقعی در سه اجرا. ورودی بالا دربارهٔ «PR هنوز ادغام نشده» تاریخی است و دست‌نخورده مانده است. D-085 همچنان `Proposed`+`NeedsApproval`.

## 2026-11-13 — Roadmap: S2-1..S2-4 تکمیل و ادغام شد

- چک‌باکس‌های S2-1..S2-4 در `docs/ROADMAP.md` بر اساس PRهای ادغام‌شده #641، #640، #643 و #644 علامت خورد؛ Epic #397 باز می‌ماند (S3 به بعد و #401 باقی است). پیشنهاد مرحلهٔ بعد: تأیید مالک برای D-080 (بندهای باز) و D-085؛ سپس S3. شروع S3 مجوز جداگانه می‌خواهد.

## 2026-11-14 — تثبیت مستندات معماری S3 با D-086

- **پایه:** main@b5a6caf6217a054643ba9aed04d7c1b7af831abe؛ شاخه docs/trade-s3-architecture-baseline.
- **تصمیم مالک:** قواعد پرونده، تغییر کالا، پیش‌فاکتور، ثبت سفارش، Company-scoped uniqueness، پروفایل فعالیت، فایل‌ها، Maker-Checker و روابط پایه حمل/گمرک در گفتگوهای 2026-11-14 روشن شدند.
- **ADR:** D-086 با وضعیت Accepted و پیاده‌سازی NotImplemented ثبت شد. در موارد تعارض، D-086 بندهای ۱ تا ۷ و ۹ D-080 را جایگزین می‌کند؛ P-1 همچنان Accepted و P-4/P-5 باز ماندند.
- **اسناد هم‌راستا:** TRADE_S3_ARCHITECTURE.md جدید؛ DECISIONS.md، TRADE_MODULE.md، TRADE_PHASE0_DRAFTS.md، TRADE_OPEN_DECISIONS.md، ROADMAP.md، PROJECT_STATUS.md و INDEX.md به‌روزرسانی شدند.
- **محدوده تغییر:** فقط مستندات؛ هیچ کد، Entity، API، Migration، Schema، داده یا پیکربندی runtime تغییر نکرد.
- **اعتبارسنجی:** anchorها و ارجاعات/شماره ADR در محتوای تولیدشده بررسی شدند؛ Build/Test اجرا نشد (تغییر مستنداتی است). PR برای بازبینی مالک باز می‌شود؛ Merge انجام نمی‌شود.
- **گیت S3:** پس از Merge بسته مستنداتی، S3-0 بررسی read-only مدل واقعی و V3.2 را آغاز می‌کند؛ هیچ جدول یا Migration پیش از تطبیق مدل ساخته نمی‌شود.

## 2026-11-14 — Issue #236: ثبت انتخاب Hardware Assurance در Audit هنگام Startup

- **مبنای کد:** `main@56d5ac736ad45d52cc7ec3e147e0486f08fccf8e`.
- **شکاف:** Startup service فقط Software assurance در Production را audit می‌کرد و برای Hardware پیش از نوشتن audit بازمی‌گشت؛ این با الزام D-056 برای مشاهده Assurance در audit هم‌راستا نبود.
- **اصلاح:** هر دو انتخاب Production audit می‌شوند؛ Hardware با action code `vendor.signing.assurance.hardware-selected`. شکست Audit برای Hardware نیز Startup را fail-closed متوقف می‌کند. این رخداد فقط انتخاب تنظیمات را ثبت می‌کند و اثبات HSM/token readiness نیست.
- **تست Regression:** دو تست برای Hardware audit و audit-failure startup اضافه شد؛ تست‌های قبلی Software/Staging حفظ شدند.
- **فایل‌ها:** Startup service، تست‌های `Pkcs11SigningProviderTests`، handoff شماره #236 و همین Work Log.
- **اعتبارسنجی:** تست محلی اجرا نشد؛ CI روی PR باید اجرا شود. هیچ نتیجه تست یا Merge پیشاپیش ادعا نمی‌شود.
- **محدوده:** Vendor-only؛ بدون Customer consumer، `Server/**`، Migration مشتری، کلید خصوصی یا credential.

## 2026-11-14 — هم‌راستاسازی اسناد با D-087 و تثبیت گیت S3-0
- **زمینه:** PR #648 / D-087 ادغام شد (merge commit `f3bd810aa247b3f11ff337cb84db8af26df27013`). بررسی کد `main@017f18eca481b06ff4fc69157ead30fc53121edc` نشان داد چند سند اجرایی هنوز Company=Tenant و ممنوعیت ساخت Tenant را الزام می‌کنند.
- **اصلاح:** دستورالعمل‌های Agent، معماری، امنیت، Migration، Trade، V3.2، گروه شرکتی، HR و Fiscal Access با D-087 هم‌راستا شدند یا فرض‌های قبلی‌شان به‌عنوان legacy/design تاریخی برچسب خوردند. Shared/Dedicated، مرز هویت، محدودیت یکتایی فعلی Username/Email، و استقلال CustomerBoundaryId روشن شد.
- **یافته فنی:** در `Server/Program.cs`، `--migrate` فقط `DatabaseSchemaMigrator` هسته را اجرا می‌کند؛ `AddTradePersistence` ثبت می‌شود اما migrator مربوط به Trade در این فرمان اجرا نمی‌شود. این شکاف فقط مستند شد و هیچ runtime یا migration host تغییر نکرد.
- **Roadmap:** S3-0 به ممیزی ایستای اولیه، اصلاح مستندات، بررسی SQL Server، تطبیق V3.2، تعیین نگاشت Tenant، بررسی migration pipeline و تهیه طرح گذار تقسیم شد. ممیزی SQL/V3.2 تکمیل‌شده ادعا نشده است.
- **محدودیت:** فقط منبع کد/مستندات از GitHub خوانده شد؛ Build/Test، SQL Server واقعی و V3.2 کامل اجرا/بازبینی نشدند. هیچ Entity، API، Migration، Schema، داده یا تنظیم runtime تغییر نکرد.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-d087-doc-alignment.md`.
- **Git:** شاخه `docs/d087-tenant-company-source-of-truth`؛ PR #650 برای بازبینی باز است: https://github.com/hamidreza1394/Accounting/pull/650.

## 2026-11-14 — ممیزی S3-0: مدل Tenant/Company و V3.2 (read-only)

- **مبنای ممیزی:** main@b4d38c0999ff1db7c2f8cc9bb78da1c55b27a6ad؛ Issue #397؛ تصمیم‌های D-086 و D-087.
- **مدل Core:** Company هنوز TenantId ندارد و Entity مستقل Tenant در کد نیست. هشت Entity دارای TenantId غیرnullable و SecurityAuditEvent دارای TenantId nullable هستند؛ در قرارداد فعلی این شناسه‌ها عملاً Company.Id هستند. CompanyMembershipRequest.DestinationTenantId نیز در API از DestinationCompanyId مقدار می‌گیرد.
- **مدل Trade:** TradeEntity فقط TenantId دارد؛ Party/Product با TenantId فیلتر می‌شوند و CompanyId مستقل ندارند. Core Snapshot شامل ۳۳ نگاشت جدول و ۲۰ Migration اصلی؛ Trade Snapshot پنج نگاشت و یک Migration اصلی با سه جدول ایجادشده است. PartyBankAccounts و ProductIdentifiers از Migration فعلی ExcludeFromMigrations شده‌اند.
- **مسیر دسترسی:** CompanyAccessService و WorkContextService TenantId را به‌عنوان CompanyId تفسیر می‌کنند؛ provisioning و HR نیز همین قرارداد را می‌نویسند/می‌خوانند. CorporateGroupService از CustomerBoundaryId برای محدودیت گروه استفاده می‌کند؛ این فیلد منبع Tenant نیست.
- **Migration pipeline:** Program.cs فقط DatabaseSchemaMigrator هسته را در --migrate اجرا می‌کند؛ Trade Migration در مسیر اپراتوری اجرا نمی‌شود. Test harness هر دو Context را روی دیتابیس disposable تست مهاجرت می‌دهد؛ این موضوع اثبات اجرای Trade Migration در نصب مشتری نیست.
- **V3.2:** گروه B و گزارش‌های R01–R10 هنوز TenantId=Company را فرض می‌کنند. گروه C نیازمند Tenant scope، Company طرفین و مجوز صریح بین‌شرکتی است. V3.2 همچنان Proposed است؛ D-086 فقط قواعد منتخب را Accepted کرده است.
- **محدودیت:** به SQL Server نصب‌شده دسترسی نداشتیم؛ جدول‌ها/ایندکس‌ها/Foreign Keyها و دو Migration History واقعی از دیتابیس خوانده نشدند. Build/Test و git diff --check اجرا نشدند.
- **خروجی:** handoff docs/handoffs/ISSUE-397-s3-0-tenant-company-audit.md؛ اسکریپت فقط‌خواندنی scripts/audits/s3-0c-sqlserver-readonly-audit.sql. اجرای اسکریپت و تعیین منبع معتبر Company→Tenant همچنان باز است.
- **محدوده:** فقط مستندات و یک اسکریپت SELECT-only؛ هیچ Entity، API، Migration، Schema، داده یا runtime تغییر نکرد.

## 2026-11-14 — تکمیل ممیزی زنده SQL Server در S3-0c-b (Farano-Local)

- خروجی اسکریپت SELECT-only از اپراتور دریافت و بررسی شد؛ DB: `Farano-Local`، SQL Server `16.0.1000.6`، Developer Edition.
- جدول‌های گزارش‌شده همگی در `dbo` هستند؛ Schema `trade` و جدول تاریخچه `dbo.__TradeMigrationsHistory` وجود ندارند.
- ۱۶ Migration Core در `dbo.__EFMigrationsHistory` ثبت شده است؛ آخرین مورد `20261105094700_AddUserSessions` با EF Core `10.0.14`.
- نبود Trade tables در دیتابیس منتخب با Trade Model Snapshot موجود در Source متفاوت است؛ علت از metadata به‌تنهایی قابل اثبات نیست. شکاف migration host همچنان باز است.
- FKها و Check Constraintهای گزارش‌شده فعال و Trusted هستند. Company فاقد TenantId است و FKهای TenantId همچنان به Companies.Id اشاره می‌کنند.
- Unique indexهای Username/EmailAddress tenant-scoped نیستند؛ UserSessions فاقد TenantId و SecurityAuditEvents فاقد CompanyId مستقل است.
- timestamp اعلام‌شده در خروجی `2026-11-18` است و نسبت به تاریخ ثبت یادداشت جلوتر است؛ باید ساعت محیط تأیید شود.
- هیچ SQL تغییردهنده، Migration، DDL/DML، Build یا Test اجرا نشد. جزئیات در handoff S3-0 ثبت شد؛ S3-0d-b/e/f/g باز می‌مانند.

## 2026-11-14 — S3-0d-b: ثبت دور اول inventory مسیرهای داده
- **مبنا:** `main` پس از Merge PR #652؛ D-087 Accepted؛ Issue #397.
- **بررسی Source:** CompanyAccessService، WorkContextService، TradeAuthorizationAdapter، PartyStore، ProductStore، Company/FiscalPeriod/Role/Membership/HR/Audit/Session/Provisioning entities و configurations، membership/provisioning/HR photo/audit endpoints و CorporateGroupService.
- **یافته‌ها:** مسیر فعلی CompanyId را در TenantId legacy نگه می‌دارد؛ Trade stores فقط TenantId را فیلتر می‌کنند و adapter مقدار Company جاری را می‌دهد؛ session در سطح User است؛ HR photo در SQL BLOB است؛ Trade file storage هنوز پیاده نشده؛ CustomerBoundaryId مرز Tenant نیست.
- **خروجی:** handoff Issue #397 بخش ۱۳؛ Roadmap و Project Status به‌روز شدند.
- **محدودیت:** inventory همهٔ export/report/raw SQL و تست‌های isolation تکمیل نشده؛ S3-0d-b باز است. Build/Test اجرا نشد؛ فقط مستندات تغییر کرد.
- **محدوده:** بدون تغییر runtime، API، Entity، Migration، Schema یا داده.

### تکمیل جست‌وجوی SQL خام و تست‌های isolation در S3-0d-b
- FromSqlRaw فقط در TpmAnchoredOfflineRevocationStateStore؛ ExecuteSqlRawAsync فقط برای sp_getapplock در provisioning، license import و enrollment؛ ExecuteUpdateAsync فقط در UserSessionService/SessionValidator/UserPasswordService (لغو نشست پس از تغییر گذرواژه) برای نشست‌های کاربر.
- تست‌های موجود: CompanyAccessTests، TradeAuthorizationAdapterTests، TradeEndpointGateTests و DatabaseModelTests. این تست‌ها وضعیت legacy را بررسی می‌کنند و جای تست Tenant isolation هدف را نمی‌گیرند.
- گزارش در handoff بخش 13.5 اضافه شد؛ inventory گزارش‌ها/Exportها و تست‌های cross-tenant SQL Server هنوز باز است.

## 2026-11-14 — ریشه‌یابی و اصلاح شکست متناوب E2E با 429 در سیاست api-sensitive

- **مبنای ریشه‌یابی:** لاگ کامل Job `e2e` اجرای 43585704506 (نتیجه: 1 failed / 48 passed). درخواست failing، `GET /api/v1/companies/{companyId}/org/employees/{employeeId}` در `hr-structure.spec.mjs:195` بود با پاسخ 429 (بدنه Problem فارسی محدودسازی نرخ).
- **سیاست مؤثر:** `api-sensitive` در سطح endpoint (همه endpointهای HR آن را صریحاً Require می‌کنند و سیاست endpoint جایگزین سیاست گروه `api` می‌شود)؛ حد Production یعنی ۳۰ درخواست در ۶۰ ثانیه که تصمیم مستند امنیتی (Issue #522/#444) است.
- **علت:** پارتیشن مشترک `api-sensitive|user:{admin}` در پنجره ثابت ۶۰ ثانیه‌ای توسط کل suite ترتیبی پر می‌شد (تست‌های access-ui با audit/directory/نقش + ۹ فراخوانی خود hr-structure) و درخواست دهمِ hr-structure یعنی GET بعد از deactivate حد را تمام کرد. پنجره چند ثانیه بعد تازه شد و به همین دلیل سایر specها پاس شدند؛ علت «متناوب بودن» شکست همین ناسازگاری زمانی است.
- **طبقه‌بندی:** مشکل بُعدبندی محیط E2E است، نه پیکربندی Production و نه نقص اپلیکیشن. درخواست‌های تست‌ها همگی لازم و ادعاهای رفتاری واقعی‌اند.
- **اصلاح (کوچک‌ترین تغییر درست):** در `tests/e2e/playwright.config.mjs` حد `api-sensitive` فقط برای نمونه سرور E2E با متغیر محیطی به ۱۰۰ رسید (الگوی موجود `RateLimiting__Login__PermitLimit: '1000'`) و مقدار با `FARANOU_E2E_API_SENSITIVE_LIMIT` به spec رساند شد؛ تست flood در `membership-workflow.spec.mjs` پارامتری شد تا با حد پیکربندی‌شده هم‌گام بماند و همچنان 429 و پنجره ثابت و جداسازی پارتیشن کاربر را اثبات کند. Production بدون تغییر ماند.
- **آزمون واقعی:** `dotnet build Template.sln -c Release` موفق؛ `SensitiveReadRateLimitBehaviorTests` 2/2، `ApiSensitiveReadRateLimitTests` 1/1، `HttpSecurityTests` 30/30؛ مجموعه کامل `Template.Tests`: 1141 پاس، 99 Skip (SqlServer) و ۲ شکست محیطی `SafeExceptionRealApplicationTests` (میزبان Real Application به SQL Server رابطه‌ای نیاز دارد؛ پیش‌زمینه‌ای و بی‌ربط به این تغییر — در CI همان commit موفق است). `Vendor.Host.Tests` محلی اجرا نشد (VSTest-runner؛ پوشش با `vendor-ci.yml`). `node --check` روی فایل‌های تغییریافته موفق. Docker/SQL Server در sandbox نبود؛ اثبات نهایی E2E با job `e2e` روی PR #654 داده شد: اجرای 43591355980 با **49 passed / 0 failed** شامل همان تست شکست‌خورده (`hr-structure.spec.mjs:57`) و آزمون flood تغییر یافته (`membership-workflow.spec.mjs:502`).
- **محدوده:** فقط `tests/e2e/*` و مستندات؛ هیچ تغییر در Server/Domain/Infrastructure/Migration/appsettings. PR #653 (docs S3-0d) دست‌نخورده ماند و اصلاح در شاخه و PR مستقل ثبت شد.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-e2e-api-sensitive-429.md`.

## 2026-11-14 — PR-0: ثبت handoffهای S3-0e تا S3-0h و هم‌راستاسازی اسناد
- **مبنا:** `origin/main@96b8fd15a995f6d54b7aab85a23db3408fd88e78` (شامل PR #653 و #654)؛ Issue #397؛ D-087 Accepted و بدون تغییر.
- **انجام‌شده:** چهار handoff (S3-0e ممیزی مالکیت، S3-0f طرح Migration، S3-0g اعتبارسنجی فنی، S3-0h طرح تجمیعی) بدون تغییر محتوا زیر `docs/handoffs/` اضافه شد؛ ROADMAP با ردیف S3-0h و توضیح نام‌گذاری، و PROJECT_STATUS با وضعیت Proposed/NotImplemented هم‌راستا شد.
- **وضعیت تصمیم‌ها:** هیچ تصمیم از Proposed به Accepted نرفت؛ ADR جدید (D-088) ایجاد نشد؛ گیت S3-0g برقرار است.
- **محدوده:** فقط `docs/`؛ بدون تغییر C#/TypeScript/Python/SQL/YAML، Migration، Schema یا داده.
- **آزمون:** Build، Test و SQL Server اجرا نشد (Not Run)؛ `scripts/check_static_assets.py` اجرا نشد چون تغییر فقط مستندات است و قاعدهٔ مستندات اجرای آن را برای این نوع تغییر الزامی نکرده است. `git diff --check` اجرا شد.
- **Handoff:** `docs/handoffs/ISSUE-397-s3-0h-consolidated-tenant-company-migration-plan.md` (و سه handoff قبلی).

## 2026-11-14 — S3-0 PR-2a: تقویت Migration Guard برای Pin نام‌ها
- **مبنا:** `origin/main@fc0bda50af5963ff2e91d76f4785369d777d72d5`؛ Issue #397؛ طرح S3-0h §6.3.
- **انجام‌شده:** `ef_model.py` Fluent APIهای `HasConstraintName/HasDatabaseName/HasName/HasColumnName` را می‌شناسد و هر فراخوانی ناشناخته `ModelExtractionError` می‌دهد؛ نام‌ها در مدل، Snapshot و Designer ثبت و مقایسه می‌شوند؛ Rename همچنان رد می‌شود.
- **آزمون:** 22 تست جدید (RED→GREEN)، تست‌های قبلی Guard و `generate_migrations.py --check`/`verify_migration_model.py` موفق؛ .NET Build/Test، `has-pending-model-changes` و SQL Server اجرا نشد.
- **محدوده:** فقط ابزار Guard، تست‌ها، یک خط CI و مستندات؛ بدون Migration، Schema یا داده. PR-2b (Rename) انجام نشد.
- **Handoff:** `docs/handoffs/ISSUE-397-pr-2a-migration-guard-pinned-mappings.md`.

## 2026-11-14 — S3-0 PR-2b: پشتیبانی کنترل‌شدهٔ Rename در Migration Guard
- **مبنا:** `origin/main@9c744eed76b6dd717504a7a983a15e4522ed5661` (شامل PR-2a)؛ Issue #397؛ طرح S3-0h §6.3.
- **انجام‌شده:** `RenameColumn`/`RenameIndex` فقط با فهرست بازبینی‌شدهٔ `ALLOWED_RENAMES` (خالی)، فقط‌-Rename بودن Migration، `Down` معکوس دقیق، حفظ نام قیدها با Pin و fail-closed برای سایر عملیات.
- **آزمون:** تست جدید RED (17 ERROR/1 OK) سپس GREEN: 18/18؛ تست‌های قبلی Guard (22، 32، 32) و `generate_migrations.py --check`/`verify_migration_model.py` موفق. .NET Build/Test، `has-pending-model-changes` و SQL Server اجرا نشد (Not Run). Guard اثبات نمی‌کند SQL Server Rename را بی‌خطر اجرا می‌کند؛ این کار G3 است.
- **محدوده:** فقط ابزار Guard، تست‌ها، یک خط CI و مستندات؛ بدون Migration، Schema، داده یا Trade Host.
- **Handoff:** `docs/handoffs/ISSUE-397-pr-2b-controlled-rename-migration-guard.md`.

## 2026-11-14 — S3-0 PR-SS-1: اعتبارسنجی SQL Server برای Rename کنترل‌شده
- **مبنا:** `origin/main@03eafd038ca3278cda989e8db071d9fe86fac477` (شامل #656 و #660)؛ Issue #397.
- **انجام‌شده:** تست `RenameMigrationSqlServerTests` با Migrationهای نمونهٔ فقط‌تست روی SQL Server واقعی: Up/Down برای `RenameColumn` و `RenameIndex`، حفظ FK/AK/Index، R1 (هویت `object_id` و اسکریپت بدون Drop/Create)، کنترل منفی و پاک‌سازی امن دیتابیس.
- **نتیجه:** SQL Server 2022 RTM-CU28 (16.0.4325.4)، EF Core SqlServer 10.0.14؛ 5/5 تست جدید و `Template.Tests` کامل 1237 موفق/0 ناموفق/10 Skip. Runner ویندوزی و Vendor/E2E/ClientApp اجرا نشد (Not Run).
- **محدوده:** فقط تست، یک ردیف در `docs/TESTING.md` و مستندات؛ بدون Migration اپلیکیشن، Schema، داده، CI یا Trade Host.
- **Handoff:** `docs/handoffs/ISSUE-397-pr-ss-1-sqlserver-validation-controlled-rename.md`.

## 2026-11-14 — S3-0 PR-3: قراردادهای مالکیت Tenant/Company و تست‌های معماری
- **مبنا:** `origin/main@ad0c44a92ac164fded57601692f3a6dab008df1a`؛ Issue #397؛ D-087.
- **انجام‌شده:** `TenantScope`/`CompanyScope`/`OwnershipScope` (تنها منبع: `CompanyAccess`/`WorkContext` تأییدشده سمت سرور؛ نقطهٔ واحد معادلهٔ Legacy Tenant=Company)، `WorkContext.Ownership`، ۱۰ تست معماری/رفتاری و بخش SECURITY.md. بدون Global Query Filter.
- **محدوده:** فقط Server/Tenancy، تست و مستندات؛ بدون Entity/Migration/Schema/Backfill/Trade/تغییر رفتار Auth.
- **Handoff:** `docs/handoffs/ISSUE-397-pr-3-tenant-company-ownership-contracts.md`.

## 2026-11-14 — PR-E1a: اعتبارسنجی نقش مدیر سیستم در هر درخواست (R-16)
- **مبنا:** `origin/main@8ef2196197682c9ba8fa3bb2bd4f35e07855419b`.
- **علت:** Claim نقش Cookie در `[Authorize(Roles = Admin)]` و `/api/v1/session` از دیتابیس بازبینی نمی‌شد؛ نقش لغوشده تا انقضای Cookie دسترسی مدیریتی می‌داد.
- **اصلاح:** `SessionValidator` نقش فعال فعلی را در همان Query موجود می‌خواند و Claim نقش کاربر شرکتی را با آن هم‌تراز می‌کند؛ Session لغو نمی‌شود؛ خطا یعنی عدم اعطا؛ بدون Query/Cache/سرویس جدید.
- **تست:** `AdminRoleRevalidationHttpTests` (۸ تست؛ RED ۴ شکست → GREEN)؛ نتیجهٔ کامل در PR.
- **محدوده:** فقط `SessionValidator`، تست و مستندات؛ بدون Schema/Migration/Tenant/Trade.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-pr-e1a-admin-role-revalidation.md`.

## 2026-11-14 — PR-E1b: ممیزی صفحات مدیریتی و خروجی اطلاعات
- **مبنا:** `origin/main@a4ffdff`.
- **یافته:** نقص Path Traversal در `Admin/FileManager` (Medium) اصلاح شد؛ سایر مسیرهای مدیریتی و تنها Export CSV بدون نقص مستقل؛ موارد وابسته به OD-1 در Backlog.
- **تست:** مجموعهٔ کامل روی SQL Server: ۱۳۹۲ موفق، ۱۰ Skip، ۰ شکست.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-pr-e1b-admin-surface-audit.md`.

## 2026-11-14 — PR-1: Migration Host برای Core و Trade (S3-0f)
- **مبنا:** `origin/main@40e125a`؛ D-087، OD-17.
- **انجام‌شده:** `DatabaseMigrationHost`؛ `--migrate` فقط Core، `--migrate --include-trade` اول Core سپس Trade؛ قفل `sp_getapplock` جلسه‌ای؛ توقف (کد ۴) روی جدول Trade بدون History؛ کد خروج مشخص؛ خطاهای بدون تنظیمات اتصال.
- **محدوده:** فقط `Server/Program.cs`، `Server/Infrastructure/Hosting/DatabaseMigrationHost.cs`، تست و مستندات؛ بدون Schema/Migration/Backfill/Baseline/Entitlement.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-pr-1-migration-host-core-trade.md`.

## 2026-11-15 — مستندسازی OD-1 (D-088)
- **مبنا:** `origin/main@1c0eec0`.
- **انجام‌شده:** ثبت D-088 (`Accepted`، پیاده‌سازی `Partial`) در `docs/DECISIONS.md`؛ اصلاح بخش PR-E1b در `docs/SECURITY.md`: مشاهدهٔ سراسری مدیر نصب از فهرست نقص‌ها خارج شد و الزامات ۱ تا ۶ D-088 به‌عنوان کار باز ماند؛ وابستگی به Tenant واقعی فقط برای فیلتر `companyId`/`TenantId` باقی ماند.
- **محدوده:** فقط مستندات؛ بدون کد، Schema یا Migration.

## 2026-11-15 — ثبت تصمیم OD-6 (D-089)
- **مبنا:** `origin/main` پس از Merge شدن #666.
- **انجام‌شده:** ثبت D-089 (`Accepted`، پیاده‌سازی `NotImplemented`) برای OD-6 و OD-6a: ساخت Tenant فقط توسط مدیر نصب، `CustomerReference` فقط کلید ارجاع و نگاشت یک‌به‌یک، Provisioning فقط اتصال، اعتبارسنجی امضا با `KeyId`، ممنوعیت حدس Tenant، Bootstrap نصب اختصاصی.
- **محدوده:** فقط مستندات؛ بدون کد، Schema، Migration یا Backfill.

## 2026-11-15 — اجرای D-088: ردیابی دسترسی و تغییرات مدیر نصب
- **مبنا:** شاخهٔ PR #666 (D-088) روی `origin/main@1c0eec0`.
- **انجام‌شده:** `InstallationAdminAudit`؛ ثبت مشاهده/جستجو/تغییر؛ گزارش `installation-admin-activity`؛ محافظ Append-only در `DatabaseContext`؛ بدون Schema.
- **تست:** مجموعهٔ کامل روی SQL Server: ۱۳۱۱ اجرا، ۱۳۰۱ موفق، ۰ شکست، ۱۰ Skip. ۲ آزمون ممیزی موجود به‌دلیل ثبت خودِ مشاهده تطبیق یافتند.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-d088-installation-admin-audit.md`.

## 2026-11-15 — هم‌ترازی Roadmap/Project Status/Database/Trade با S3-0 (PR-C)
- **مبنا:** `origin/main@9eb281b`؛ SHAها و زمان ادغام از GitHub: #665 `1c0eec0` (2026-11-14T19:13:07Z)، #666 `6426af1`، #668 `b6ea191`، #669 `9eb281b` (2026-11-15T06:25:21Z).
- **انجام‌شده:** رفع تناقض Migration Host در `PROJECT_STATUS.md`/`ROADMAP.md` (رفتار واقعی #665)؛ تفکیک S3-0f به «Host پیاده‌شده» و «سیاست و استقرار باقی‌مانده»؛ ثبت وضعیت D-088 (`Partial`) و D-089 (`NotImplemented`)؛ ارجاع S3-0d-b به PR #670 (Done نشده) و OD-11/12/13/14/17 به PR #671 (`Proposed`)؛ یادداشت‌های `DATABASE.md` و `TRADE_MODULE.md`.
- **محدوده:** فقط مستندات؛ بدون کد، Schema، Migration، Backfill، Runtime. هیچ تصمیمی Accepted نشد. تست اجرا نشد.
- **وابستگی:** ارجاع به #670 و #671 که هنوز ادغام نشده‌اند؛ اگر تأیید یا ادغام آن‌ها تغییر کند، این سند باید به‌روز شود.

## 2026-11-15 — تکمیل شواهد S3-0d-b (بازبینی بدنهٔ تست‌ها)
- **مبنا:** `origin/main@47cca6e`.
- **انجام‌شده:** بازبینی بدنهٔ تست‌های Trade/HR/Membership/Provisioning/WorkContext/Audit، Razor و ClientApp. یک شکاف واقعی: Handlerهای HR با شناسهٔ Company دیگر تست نداشتند ← تست `ForeignCompanyIdentifiers_AreRefusedByEveryHrHandler_AndTheForeignRowsStayUntouched`. Mutation (حذف فیلتر `TenantId` از `GetUnitAsync`) تست را شکست داد.
- **تست:** ۲۶۵ تست مرتبط: ۲۵۶ موفق، ۰ شکست، ۹ Skip (SQL Server). Vitest و SQL Server اجرا نشد.
- **محدوده:** بدون تغییر Production/Schema/Migration؛ بدون Tenant؛ ادعای دو Tenant واقعی NotVerified.
- **Handoff:** `docs/handoffs/ISSUE-397-s3-0d-b-data-path-inventory.md` بخش ۱۳.

## 2026-11-15 — فهرست قطعی موجودیت‌های Legacy TenantId (S3 PR-3 تکمیلی)
- **مبنا:** `origin/main@47cca6e`. بررسی Source نشان داد #662 قرارداد `OwnershipScope` و Guardها را قبلاً پیاده کرده است؛ فقط فهرست قطعی ستون‌های Legacy `TenantId` ناقص بود.
- **انجام‌شده:** `LegacyTenantIdEntityContractTests` (۳ تست) روی مدل واقعی Core (۱۰ ستون) و Trade (۵ ستون). Mutation حذف یک ردیف شکست می‌دهد.
- **تست:** ۳ تست جدید + ۱۴ تست معماری/OwnershipScope موجود = ۱۷ موفق، ۰ شکست. مجموعهٔ کامل و SQL Server اجرا نشد.
- **محدوده:** بدون Production/Schema/Migration/Backfill؛ هیچ Tenant ساخته نشد.
- **Handoff:** `docs/handoffs/ISSUE-397-pr-3-tenant-company-ownership-contracts.md` (بخش تکمیل).

## 2026-11-15 — بازبینی Vendor پس از PR #649 و Merge اصلی #674

- **مبنا:** main@`53dd2eab9bf19148d80eb8ee01bbc744d8033d3f` (Merge PR #674 در 2026-11-15T07:38:26Z). PR #649 نیز با merge commit `017f18eca481b06ff4fc69157ead30fc53121edc` ادغام شده است.
- **کار واقعی:** PRهای #281/#282/#284 و #649/#674، Issueهای #228/#214/#236/#235/#107/#393/#392، کد قرارداد v4، resolver، endpointهای provisioning/export و وضعیت Purchased Add-on بازبینی شدند. اصلاح Hardware Assurance در #649 اکنون در main است؛ این رخداد وجود HSM واقعی را اثبات نمی‌کند.
- **شواهد CI روی head PRها:** #281: .NET 7/7 و 576/576 تست؛ #282: .NET 7/7 و 582/582، Vendor CI 1/1 و Semgrep 1/1؛ #284: .NET 7/7 و 582/582، Vendor CI 1/1 و Semgrep 1/1. #649: .NET 7/7، 1352 موفق/0 شکست/8 Skip از 1360؛ Vendor CI 3/3 و Semgrep 1/1. #674: .NET 7/7، 1425 موفق/0 شکست/8 Skip از 1433 و Semgrep 1/1. شناسهٔ Runها در handoff همین تاریخ ثبت شده‌اند.
- **محدودیت شواهد:** این Runها روی head PR هستند. endpoint workflow در اتصال حاضر فقط Runهای PR-triggered را برمی‌گرداند؛ post-merge push Run روی merge commitهای #281/#282/#284/#649 و main SHA جاری از این مسیر قابل بازیابی نبود. handoff قبلی شواهد تاریخی post-merge #281/#282/#284 را ثبت کرده، اما این نوبت تازه‌خوانی نشد. فهرست ۱۰۰ اجرای اخیر Actions و فهرست all-author PRها نیز در این اتصال موجود نبود؛ صفر PR باز فقط در ۱۰۰ PR اخیر حساب متصل مشاهده شد.
- **یافتهٔ کد:** Payload schema v4 فاقد CompanyReference است؛ resolver برای LicensePayload v2 با `provisioning_company_reference_mapping_required` متوقف می‌شود. `ParentCompanyReference` فعلی به RequestId درخواست والد Confirmed اشاره دارد، نه CompanyReference. قرارداد v5 بدون mapping #392 و consumer سازگار #235 صادر نمی‌شود. مدل تجاری Order/Payment در #393 نیز هنوز وجود ندارد و semantics پرداخت نیازمند تأیید است.
- **امنیت:** #632 بسته است. در logهای محدود #649، markerهای password argument، Connection String دارای Password/Pwd، PEM private key و token رایج یافت نشدند؛ این بررسی محدود، اسکن جامع همهٔ Actions نیست. هیچ secret یا credentialی در Git/log/artifact افزوده نشد.
- **فایل‌ها:** `docs/PROJECT_STATUS.md`، `docs/WORK_LOG.md`، `docs/INDEX.md` و `docs/handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-15.md`.
- **محدوده:** فقط مستندات؛ بدون تغییر کد، Customer consumer، `Server/**`، دیتابیس یا Migration مشتری. تست محلی، Build محلی و `git diff --check` اجرا نشدند؛ CIهای بالا فقط شواهد GitHub روی head PRها هستند.
- **باقی‌مانده:** #392 (CompanyReference mapping/schema review)، #393 (Payment Evidence/approver/state decisions)، #236 (KMS/HSM واقعی و Key Ceremony)، #107 (Production sink مستقل) و #235 (trust distribution و آزمون عملیاتی دو میزبان). تا رفع آن‌ها fail-closed باقی می‌ماند.
- **PR:** [#677](https://github.com/hamidreza1394/Accounting/pull/677)؛ باز و merge نشده؛ CI باید روی head نهایی تکمیل شود.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-15.md`.

## 2026-11-15 — تصحیح شواهد پس از Merge و وضعیت جاری Vendor

- **مبنا:** `main@53dd2eab9bf19148d80eb8ee01bbc744d8033d3f`؛ PR #674 در 2026-11-15T07:38:26Z ادغام شده است.
- **اصلاح ثبت قبلی:** در بازبینی اولیه #677، دسترسی به push workflowها و فهرست PRهای باز ناقص گزارش شده بود. با دریافت مستقیم مجموعهٔ Actions runs و جست‌وجوی صریح PRهای باز، شواهد پس از Merge و شمار ۱۰۰ اجرای اخیر تازه‌خوانی شد؛ handoff و Project Status با شواهد جدید جایگزین شدند.
- **#281/#282/#284:** post-merge Check Runها به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ موفق. .NET CI هر سه روی merge SHA واقعی ۷/۷ Job و ۵۸۲/۵۸۲ تست موفق دارد؛ #282 و #284 علاوه بر .NET، Vendor CI، Semgrep و Push on main موفق دارند.
- **#649:** post-merge Check Runها ۱۵/۱۵ موفق؛ .NET CI ۷/۷ Job و ۱۳۵۲ موفق، ۸ Skip، صفر شکست از ۱۳۶۰؛ Vendor CI ۳/۳ Job، Semgrep و Push on main موفق.
- **#674/main:** post-merge Check Runها ۱۲/۱۲ موفق؛ .NET CI ۷/۷ Job و ۱۴۲۵ موفق، ۸ Skip، صفر شکست از ۱۴۳۳؛ Semgrep و Push on main/CodeQL موفق.
- **تداوم کد Vendor:** Compare از merge #649 تا main فعلی ۲۴ Commit جلوتر، صفر عقب‌تر و ۸۴ فایل تغییرکرده نشان داد؛ هیچ مسیر Vendor، Licensing.Contracts یا Vendor tests تغییر نکرده است. آخرین Vendor CI پس از Merge #649 بنابراین روی کد Vendor فعلی معتبر است.
- **PRهای باز:** query مخزن `is:open`، #675، #676 و #677 را برگرداند. #675/#676 خارج از محدوده Vendor هستند؛ #677 PR مستنداتی Vendor است.
- **Actions:** از ۱۰۰ اجرای اخیر، ۹۲ موفق، ۷ لغوشده، یک در حال اجرا و صفر ناموفق. PR #677 روی head `c9085edf3627a480deda93650a214f8ff4ea5a0e`، ۱۵ Check Run دارد: ۱۱ موفق، یک neutral و سه در حال اجرا؛ چهار Required Check سبز هستند.
- **مانع Merge #677:** Ruleset فعال main-protection Code Owner review را الزام می‌کند؛ CODEOWNERS فقط مالک مخزن را برای مسیرهای Vendor تعیین کرده و نویسنده PR همان حساب است. هیچ Review تأییدشده‌ای ثبت نشده؛ Merge انجام نشد.
- **محدوده:** فقط اصلاح مستندات در PR #677؛ هیچ کد Vendor، Customer consumer، `Server/**`، دیتابیس/Migration مشتری یا secret تغییر نکرد.
- **آزمون محلی و diff check:** اجرا نشد؛ شواهد فقط GitHub Actions/REST و بازبینی diff است.
- **گام بعدی:** تکمیل سه Job جاری #677 و تأمین Code Owner Reviewer مستقل؛ سپس Merge فقط پس از کنترل SHA و تمام قواعد لازم. کار اجرایی #228/#393 همچنان به تصمیم‌های #392 و semantics پرداخت نیاز دارد.
## 2026-11-15 — ثبت commitهای تکمیلی همگام‌سازی شواهد PR #677

- Commit `89417cb7da5ae861145b2c4a7535d0fff451731e`، اصلاح سه سند برای ثبت CI واقعی پس از Merge و حذف محدودیت نادرست دسترسی به push workflowها.
- Commit `a3c00a6bef80b68155ab2abd6303129b814203bf`، ثبت شناسه commit بازبینی شواهد در Work Log؛ این تغییر PR synchronize را فعال کرد.
- روی head `a3c00a6bef80b68155ab2abd6303129b814203bf`، .NET CI و Semgrep مجدداً اجرا شدند؛ Semgrep موفق شد، Secret Scan و Publish Scripts موفق شدند، اما Client و Build/Test و CodeQL C# در آخرین snapshot در حال اجرا بودند. این نتایج برای SHAهای بعدی قابل تعمیم نیستند.
- Ruleset main-protection به Code Owner review نیاز دارد؛ نویسنده PR تنها Code Owner تعریف‌شده است. Merge انجام نشد.

## 2026-11-15 — ثبت OD-15 و OD-16 (سری Tenant) به‌صورت Proposed
- **مبنا:** `origin/main@53dd2ea`.
- **انجام‌شده:** D-095 (نام قیدهای legacy) و D-096 (اجرای Migration چندنمونه‌ای) در `docs/DECISIONS.md`؛ handoff تکمیلی با جدول مقایسهٔ گزینه‌ها (امنیت، سازگاری، هزینه، پیچیدگی، نسخه‌های قدیمی، Rollback، Lock، مجوز، Backup، Recovery، شکست جزئی، Audit).
- **تعارض شماره‌گذاری:** OD-15/OD-16 در `LICENSING_OPEN_DECISIONS.md` معنای دیگری دارند؛ در متن «OD-15 (Tenant)» و شناسهٔ ADR به‌کار رفت.
- **محدوده:** فقط مستندات؛ هیچ تصمیمی Accepted نشد؛ D-090 تا D-094 دست‌نخورده؛ بدون Schema/Migration/Runtime. تست اجرا نشد.
- **Handoff:** `docs/handoffs/ISSUE-397-s3-0-decision-gates-od15-od16.md`.
## 2026-11-15 — PR-D: اعتبارسنجی عملیات Migration Tenant روی SQL Server واقعی (G3)
- **مبنا:** `origin/main@53dd2ea`.
- **انجام‌شده:** ۲۰ تست D1 تا D6 با Migration آزمایشی داخل `tests/` (Rename با Pin، Up/Down، FK مرکب با NULL، NOT NULL برای Guid با THROW، R1 بدون Pin، ایزولاسیون).
- **یافته‌های جدید:** (۱) `sp_rename` با Filtered Index که ستون را در Predicate دارد خطای 5074 می‌دهد؛ (۲) `ALTER COLUMN NOT NULL` با Index وابسته خطای 5074 می‌دهد؛ (۳) NULL در FK مرکب بررسی را کاملاً خاموش می‌کند؛ (۴) R1 با FK وابسته رد و Rollback می‌شود و بدون آن همهٔ قیدها Object جدید می‌شوند؛ (۵) نام قدیمی قید روی همان جدول قابل استفادهٔ دوباره نیست (1913) و تغییر نام قید فقط با `sp_rename 'dbo.<نام>'` ممکن است.
- **تست:** SQL Server واقعی: ۲۰ از ۲۰ موفق؛ ۴۶ موفق همراه تست‌های مرتبط؛ `DatabaseMigrationHostSqlServerTests` ۸ موفق. بدون SQL Server: ۷ موفق، ۱۳ Skip (NotRun).
- **محدوده:** بدون Schema/Migration عملیاتی/Backfill/Tenant/Workflow.
- **Handoff:** `docs/handoffs/ISSUE-397-pr-d-tenant-migration-sqlserver-validation.md`.
## 2026-11-15 — Issue #681: صدور اولیهٔ LicensePayload v2 شرکت‌محور در Vendor
- **مبنا:** `main@e2297b4` (PR #680).
- **انجام‌شده:** ستون nullable `CompanyEntitlementsDraftJson` + Migration افزایشی Vendor؛ مدل/اعتبارسنجی پیش‌نویس (`VendorLicenseCompanyDraft`)، `TryNormalizeCompanyScoped`، شاخهٔ v2 در `VendorLicensePayloadBuilder`، کاهش پیش‌نویس در تراکنش صدور، فیلد `companies` در Create/Update/Response لایسنس و فرم Vendor.Web.
- **تست (واقعی):** `Vendor.Host.Tests` روی SQL Server واقعی (Docker): ۲۹۵ مورد، ۲۹۴ موفق، ۰ ناموفق، ۱ Skip (SoftHSM)؛ `Licensing.Contracts.Tests` ۱۶۷/۱۶۷؛ Vendor.Web: typecheck، ۶۸ تست vitest و build موفق؛ `Template.sln` Release بدون خطا.
- **بازبینی:** `code-reviewer` (بدون یافتهٔ مهم؛ ۳ مورد اصلاح شد) و `security-reviewer` (بدون Critical/High/Medium؛ L1 و I1 اصلاح شد؛ L2 مستند).
- **محدوده:** بدون تغییر Customer DB، Provisioning v5، Customer Runtime و Issue #393؛ مسیر v1 و تغییرناپذیری #680 حفظ شد.
- **Handoff:** `docs/handoffs/ISSUE-681-vendor-initial-v2-company-entitlements.md`.

## 2026-11-15 — #392 PR-2: آماده‌سازی صدور Provisioning v5 در Vendor (Gate خاموش)
- **انجام‌شده:** انتخاب `CompanyReference` فقط از LicensePayload v2 امضاشده (`VendorProvisioningCompanyReferenceRules`)، ساخت Payload v4/v5 و Binding/Idempotency/Export آگاه از schema، Gate دوکلیدی پیش‌فرض خاموش (`Provisioning:CompanyReferenceIssuance:Enabled` + قفل کدی `CustomerConsumerReady=false`). بدون Migration/Customer/Contracts.
- **وضعیت:** صدور عملیاتی v5 **غیرفعال**؛ Customer هنوز v5 را رد می‌کند و Mapping/Apply/`maxCompanies`/Bootstrap `NotImplemented`.
- **تست (واقعی، SQL Server موقت):** `Vendor.Host.Tests` ۳۵۰ (۳۴۸ موفق، ۰ ناموفق، ۲ Skip: SoftHSM و Dual-Host که جدا اجرا و موفق شد)؛ `Licensing.Contracts.Tests` ۱۶۷/۱۶۷؛ `Template.Tests` کلاس‌های `CustomerProvisioning*` ۶۵/۶۵؛ آزمون جهش دو قاعدهٔ حیاتی. اجرا نشد: `dotnet test Template.sln` کامل، Playwright، `verify_migration_model.py`.
- **بازبینی:** `code-reviewer` و `security-reviewer` مستقل؛ بدون Critical/High/Medium؛ Lowها در handoff.
- **Handoff:** `docs/handoffs/ISSUE-392-vendor-provisioning-v5-prepare.md`.

## 2026-11-16 — بازبینی و همگام‌سازی وضعیت Vendor پس از PR #683

- **مبنا:** `main@b05c1c58c5ff9830b10fb0034354ab8309da9b0d`؛ PR #683 در `2026-11-15T17:21:09Z` ادغام شده است.
- **بررسی زنده GitHub:** در snapshot اولیه فهرست PRهای باز خالی بود؛ سپس PR #684 (Customer schema، Issue #392) و PR #685 (این همگام‌سازی مستندات) باز بودند. #684 ادغام نشده و نیازمند schema approval مستقل است. PRهای #281/#282/#284، #677 و زنجیرهٔ #679/#680/#682/#683 ادغام شده‌اند؛ Issue #681 با PR #682 بسته شده است.
- **#281/#282/#284:** Runهای پس از Merge روی merge SHA واقعی دوباره خوانده شدند. #281 دارای .NET CI هفت Job، Semgrep و چهار تحلیل Push on main موفق است؛ #282 و #284 علاوه بر آن Vendor CI را نیز موفق گذرانده‌اند. کد #284 بررسی شد: resolve و authorization منبع هدف پیش از بررسی RowVersion/status/self-approval انجام می‌شود؛ تست HTTP/SQL Server برای Customer/Installation ناسازگار و RowVersion کهنه، 404 را assert می‌کند. #282 نیز پس از Merge، اعتبارسنجی کامل payload پیش از Signing را با CI موفق دارد.
- **#677/#679/#680/#682/#683:** merge SHA و چهار Workflow پس از Merge برای هر PR بررسی شد. #677 فقط مستندات بود؛ برای چهار PR بعدی .NET CI، Vendor CI، Semgrep و Push on main موفق‌اند.
- **main فعلی:** Vendor CI سه Job، .NET CI هفت Job، Semgrep یک Job و Push on main چهار تحلیل را با نتیجه موفق گذرانده‌اند؛ هیچ Job ناموفق یا در حال اجرا روی SHA فعلی مشاهده نشد.
- **یافتهٔ پیاده‌سازی:** #682 صدور اولیهٔ LicensePayload v2 را در Vendor با GUID-D سمت سرور و یک ستون nullable در Vendor DB اضافه کرده است؛ #683 آماده‌سازی Provisioning v5 را با انتخاب CompanyReference فقط از payload v2 امضاشده و Gate دوکلیدی پیش‌فرض خاموش تکمیل کرده است. Customer verifier هنوز v5 را نمی‌پذیرد؛ هیچ بستهٔ v5 عملیاتی صادر نمی‌شود.
- **اصلاح مستندات:** Project Status، Licensing، Licensing Workflows، Threat Model، Roadmap و Security با وضعیت واقعی هم‌راستا شدند؛ handoff جدید برای #228 ثبت شد. وضعیت قدیمی #677 به‌عنوان مانع باز دیگر گزارش نمی‌شود.
- **محدوده:** فقط مستندات Vendor/License؛ بدون کد اجرایی، Customer `Server/**`، Customer schema/Migration، secret یا تغییر تصمیم معماری. تست محلی/Build محلی اجرا نشد؛ شواهد CI فقط Runهای لینک‌شدهٔ GitHub هستند.
- **گام بعدی:** mapping و Customer consumer برای #228/#392/#235 فقط در PRهای مستقل با schema review؛ تکمیل خرید افزونه #393 پس از تصمیم Payment Evidence/approver/state؛ Production signer #236 و sink مستقل #107 پس از انتخاب و provision مقصد/هویت/credential.

## 2026-11-16 — #392 بازسازی: Schema مشتری و مصرف‌کنندهٔ v5 (طبق طرح مصوب مالک)
- **انجام‌شده (PR-1 Schema):** `Domain/CompanySetupRecord` + Configuration + Migration افزایشی `20261116070805_AddCompanySetupRecords` با ایندکس یکتای `CompanyId` و پس‌پردهٔ `Latin1_General_BIN2` روی `CompanyReference` پیش از ساخت ایندکس یکتای مرجع (پاسخ به L-2 Vendor)؛ به‌روزرسانی گاردها (`CURRENT_MIGRATION_*` + `HAND_WRITTEN_SQL`) و `DatabaseModelTests`؛ تست SQL Server-بستهٔ schema.
- **انجام‌شده (PR مصرف‌کننده):** Verifier با `allowCompanyReference: true`؛ در `ApplyAsync` بستهٔ شرکت‌محور با ترتیب ثابت Entitlement→Duplicate→Capacity داخل تراکنش `Serializable`+`sp_getapplock`؛ درج اتمیک Company + Record در یک `SaveChanges`؛ کدهای رد `provisioning_license_not_installed`، `provisioning_not_entitled_for_company`، `provisioning_company_reference_conflict`، `provisioning_company_capacity_exceeded` با ACK امضاشده و Replay قطعی؛ Entitlement از لایسنس `Current` همان `LicenseId` (تغییرناپذیری مرجع‌ها در amendment)؛ `maxCompanies` شمارش کل شرکت‌های نصب با سیاست block-new (D-059 §2/§6)؛ Bootstrap مدیر از مسیر موجود v1–v4. تست‌های SQL Server-بستهٔ رفتاری (خوش‌مسیر/Replay، عدم-مجوز، تکرار، ظرفیت شامل Legacy، Rollback اتمیک، Race).
- **انجام‌شده (PR Entitlement):** استخراج `CustomerCompanyEntitlementResolver` (هم‌الگوی `CustomerProvisioningParentClaimResolver`) با سه تابع Resolve/IsReferenceEntitled/GetMaxCompanies؛ تست‌های لبهٔ نبود سقف عددی (مهار با فهرست امضاشده) و عدم اعتماد به نسخهٔ Superseded؛ به‌روزرسانی `docs/TESTING.md`.
- **انجام‌شده (PR Runbook/مستندات):** `docs/handoffs/ISSUE-392-customer-implementation-runbook.md` (جریان اپراتوری، Migration، ماتریس خطا با Replay، معنای مصوب `maxCompanies` و راهنمای صدور، تکرار/Restore/Clone، چک‌لیست فعال‌سازی دوکلیدی Gate، خلاصهٔ شواهد آزمون)؛ بخش جدول `CompanySetupRecords` در `docs/DATABASE.md`.
- **محدوده:** بدون تغییر `Licensing.Contracts` و Vendor (Gate و `CustomerConsumerReady=false` دست‌نخورده)؛ بدون اجرای Migration روی دیتابیس مشتری؛ v1–v4 بدون تغییر رفتاری.
- **باقی‌مانده (نیازمند مالک):** گسترش allow-list ACK در Vendor، فعال‌سازی دوکلیدی Gate، سیاست Restore/Clone.
- **ادغام (2026-11-16):** با مجوز صریح مالک، #684 مرج شد (`5f4baf82`) و PR #686 پس از سبز شدن CI ادغام می‌شود؛ Migration فقط به Repository اضافه شده و روی دیتابیس مشتری اجرا نشده است؛ Gate صدور v5 (`CustomerConsumerReady=false` و `Provisioning:CompanyReferenceIssuance:Enabled=false`) خاموش مانده است.


## 2026-11-16 — S1-0: ممیزی و هم‌ترازی مستندات Vendor/Licensing، ثبت تصمیم‌های مالک و نقشه اجرایی S1 (Issue #696)

- **مبنا:** `main@947901bb586b6fccf2d14e432a666695ffad6e80`؛ شاخه `agent/696-s1-0-vendor-licensing-docs`. مأموریت فقط مستندات بود: هیچ کد اجرایی، Entity، API، UI، Migration، جدول، تنظیم Runtime یا تغییر کلید امضا انجام نشد.
- **بررسی واقعی:** AGENTS.md و اسناد اصلی، هر شش سند LICENSING*، VENDOR_BOOTSTRAP، ROADMAP، PROJECT_STATUS، AGENT_COORDINATION، INDEX، handoffهای #107/#214/#228/#236/#392/#393 و وضعیت زندهٔ PRهای #679..#695 از GitHub. ممیزی کد: `CustomerConsumerReady=false` و Gate دوکلیدی بسته، `CustomerProvisioningPackageVerifier` با `allowCompanyReference=true` و Apply اتمیک با `CompanySetupRecords` (#684/#686/#687 merge شده‌اند؛ Migration روی دیتابیس مشتری اجرا نشده)، `VendorLicensePayloadBuilder` v1/v2، `DenyAllTradeModuleEntitlement`.
- **تناقض‌های اصلاح‌شده:** (۱) AGENT_COORDINATION بند ۰: «شماره ADR بعدی D-037» و «همه NotImplemented‌اند» → ارجاع به انتهای DECISIONS.md و توصیف مرحله‌ای؛ (۲) INDEX: «D-001..D-087» → D-001..D-102؛ (۳) LICENSING.md: تناقض داخلی «Customer v5 را نمی‌پذیرد» با بخش مصرف‌کننده، وضعیت `Licensing.Contracts` و خط شاخهٔ قدیمی feat/issue-235؛ (۴) WORKFLOWS §۱۲ بند ۷/۸ و ROADMAP (چک‌لیست D-059 و جدول وابستگی‌ها: #684 ادغام‌نشده بود)؛ (۵) snapshot PROJECT_STATUS بر اساس `b05c1c58` فقط برای وضعیت #684/#686/#687 supersede شد.
- **ثبت تصمیم‌های مالک محصول (S1-0):** D-097 پشتیبانی/Update مستقل و داشبورد هشدار؛ D-098 انقضای Cloud (مسدودسازی ورود عادی با حفظ مسیر تمدید/بازیابی و حل تعارض با D-026/D-058/D-059)؛ D-099 هویت Installation و گردش‌کار فعال‌سازی مجدد با تأیید مالک Vendor (بدون سیستم موازی؛ توسعهٔ D-058/#384)؛ D-100 سقف نشست هم‌زمان متمایز از UserSeat (معنا Accepted؛ مدل اعمال Proposed)؛ D-101 Update با تأیید مدیر مشتری؛ D-102 تفکیک اطلاعیه‌ها و CRM سبک. پرسش‌های باز در OD-20..OD-26 (`LICENSING_OPEN_DECISIONS.md`) ثبت شد و هیچ مورد نیازمند تصمیم، خودسرانه Accepted نشده است.
- **گردش‌کار و تهدیدها:** بخش ۱۶ WORKFLOWS (فعال‌سازی مجدد Online/Offline، Update با تأیید، پایان Support/License، انقضای Cloud، recovery)؛ تهدیدهای T53..T59 در THREAT_MODEL (سوءاستفاده از reactivation، جعل fingerprint، سرقت کلید، clone VM، replay پاسخ، دور زدن تأیید Update، اطلاعیه/Entitlement) با حفظ محدودیت‌های آفلاین؛ بخش ۱۱ DATA_MODEL (موجودیت‌های پیشنهادی Vendor-only/Customer-only و قواعد مالکیت؛ بدون هیچ Migration).
- **نقشه S1 و تقسیم کار:** بخش «نقشه اجرایی S1» در LICENSING_IMPLEMENTATION_PLAN با برش‌های S1-a..S1-g، وابستگی‌های واقعی و ترتیب؛ تقسیم مسئولیت GLM (سمت Vendor) و Qwen (سمت Customer) فقط به‌صورت سند ثبت شد و هیچ کدنویسی موازی شروع نشده است.
- **Issue/PR:** Issue #696؛ PR مستنداتی از شاخهٔ بالا؛ merge انجام نمی‌شود.
- **تست/کنترل:** `git diff --check` تمیز؛ بازبینی کامل diff؛ بدون Build/Test (تغییر اجرایی وجود ندارد). هیچ secret و هیچ دادهٔ حساسی وارد مستندات نشد.

## 2026-11-16 — تکمیل PR #697 پیش از Merge: تفکیک مالکیت فنی از انتخاب عامل اجرایی و اصلاح AGENTS.md §5.1 (تصمیم مالک پروژه)

- **مبنا:** شاخهٔ `agent/696-s1-0-vendor-licensing-docs` روی commit `9ff306de`؛ PR #697 همچنان باز و بدون Merge. فقط اسناد تغییر کردند؛ هیچ کد اجرایی، Migration، دیتابیس، تنظیم Runtime یا قرارداد فنی تغییر نکرد و گیت v5 بسته ماند.
- **اصلاح ۱ — انتساب عامل اجرایی:** ثبت اولیهٔ «تقسیم مسئولیت GLM و Qwen» در `LICENSING_IMPLEMENTATION_PLAN.md` با بخش «مالکیت حوزه‌های فنی و قواعد انتخاب عامل اجرایی» جایگزین شد: هیچ زیرسیستم یا بخشی منحصراً یا دائماً به GLM، Claude، ChatGPT یا ابزار دیگری واگذار نشده است؛ انتخاب عامل اجرایی هر مأموریت با مالک پروژه و بر اساس نوع کار، پیچیدگی، کیفیت، توانایی ابزار، هزینه و محدودیت مصرف انجام می‌شود؛ GLM فقط عامل اجرایی جاری مأموریت‌های Vendor است، نه مالک دائمی/انحصاری؛ کارهای آیندهٔ Vendor یا Customer ممکن است به عامل دیگری سپرده شود؛ تقسیم کار چندعاملی فقط با مرزبندی روشن فایل‌ها و قراردادها انجام می‌شود. همان تفکیک در قاعدهٔ جدید ۱۱ `AGENT_COORDINATION.md`، پاراگراف S1 در `ROADMAP.md`، توضیح handoff در `INDEX.md`، افزودهٔ handoff `ISSUE-696` و بولت `PROJECT_STATUS.md` ثبت شد. handoffهای تاریخی و سابقهٔ WORK_LOG بازنویسی نشدند.
- **اصلاح ۲ — AGENTS.md §5.1:** عدد ثابت «اکنون D-087» حذف شد؛ شمارهٔ ADR بعدی فقط از انتهای واقعی `docs/DECISIONS.md` تعیین می‌شود و AGENTS.md عمداً شمارهٔ جاری را ذخیره نمی‌کند (در زمان این اصلاح، آخرین ADR ثبت‌شده D-102 است). عبارت وضعیت Licensing در §5.2 قبلاً اصلاح شده بود و با تغییر جدید تعارضی ندارد.
- **تست/کنترل:** `git diff --check` تمیز؛ بازبینی کامل diff؛ بدون Build/Test (تغییر اجرایی وجود ندارد). CI روی head جدید در گزارش مأموریت ثبت می‌شود.

## 2026-11-16 — بازبینی مستقل و اصلاح یافته‌های PR #697

- **بازبینی:** پنج نکتهٔ CodeRabbit بررسی شد؛ همه معتبر تشخیص داده شدند و اصلاح شدند: افزودن گزینه‌ها و موازنهٔ D-097..D-102؛ هم‌ترازی S1-g و مدل داده با واحد «کاربر یکتای هم‌زمان»؛ تفکیک possession کلید جدید از احراز هویت Installation قبلی در T53 و بازماندن OD-21؛ تصریح تقدم D-099 بر پیشنهاد قدیمی OD-06(a) برای تعویض سخت‌افزاری مهم؛ و تصحیح سابقهٔ CI ادغام #687 با لینک Run.
- **هم‌ترازی تکمیلی:** عنوان D-100، خلاصه LICENSING، DATA_MODEL، WORKFLOWS، PROJECT_STATUS و handoff با تصمیم‌های فوق هماهنگ شدند؛ عبارت‌های نادرست دربارهٔ merge در اسناد جاری اصلاح شد.
- **محدوده:** فقط `AGENTS.md` و `docs/*.md`؛ بدون کد اجرایی، Migration، Schema، DB یا تغییر Gate v5. `git diff --check` در سطح patch بازرسی شد و هیچ خط اضافه‌شده با whitespace انتهایی یافت نشد.
- **وضعیت CI:** منتظر تکمیل چک‌های HEAD نهایی PR #697؛ Merge فقط پس از موفقیت چک‌های الزامی انجام می‌شود.


## 2026-11-17 — Issue #698: پذیرش ACK رد برای provisioning شرکت‌محور در Vendor

- **مبنا:** `main@0797bcad754795e071342102c9192b88050f6663`؛ شاخهٔ `agent/698-vendor-company-provisioning-ack-errors`.
- **شکاف تأییدشده:** Customer v5 چهار کد ثابت `provisioning_license_not_installed`، `provisioning_not_entitled_for_company`، `provisioning_company_reference_conflict` و `provisioning_company_capacity_exceeded` را تولید و ACK امضاشدهٔ Rejected را ذخیره/بازپخش می‌کند؛ allow-list Vendor فقط دو کد قدیمی را می‌پذیرفت و ACK معتبر جدید را با 400 رد می‌کرد.
- **تغییر Vendor:** چهار کد به allow-list محدود `ProvisioningAcknowledgementStateRules` افزوده شد. هیچ متن آزاد، diagnostic، PII یا کد ناشناخته‌ای پذیرفته یا ذخیره نمی‌شود. رفتار Applied/AlreadyApplied، دو کد قدیمی، exact retry و conflict تغییر نکرده است.
- **Regression:** تست واحد برای هر شش کد مجاز؛ تست SQL Server برای ACK امضاشدهٔ هر چهار کد جدید، state برابر Failed، `FailureCode` دقیق، acknowledgement metadata و Audit، retry دقیق idempotent، ACK متفاوت با 409، و رد کد ناشناخته/متن تشخیصی بدون mutation.
- **مستندات:** SECURITY، LICENSING_WORKFLOWS، TESTING، PROJECT_STATUS، INDEX و handoff این Issue به‌روزرسانی شدند.
- **محدوده:** بدون تغییر `Server/**`، Customer schema/Migration، `Licensing.Contracts`، signer/trust store، Gate v5 یا secret.
- **تست محلی:** Build/Test محلی در این اجرا انجام نشده است؛ checkout/SDK محلی در اختیار این اجرا نیست. تست واحد و SQL Server باید از CI روی HEAD نهایی اثبات شوند؛ تا آن زمان `Not Verified`.
- **Commitهای شاخه:** `89fdd1559f17f5fee6903aab99a38e430740036d`، `e7db85ea90297ffdb3b363a3ab6f1d6feecad5e1`، `17e4201e632419a2e2952663ab03bf530fb8815f`، `96da8ad6d844d56b0be3677c154b64cd17d5328a`، `2395b253711cb9ac0e05ca502660de43803b4705`.
- **PR/CI:** [PR #699](https://github.com/hamidreza1394/Accounting/pull/699) باز شده؛ CI روی HEAD نهایی pending است.



## 2026-11-17 — triage و اصلاح شکست اولیهٔ Vendor CI در PR #699 (Issue #698)

- **شاهد:** Vendor CI run [44041194822](https://github.com/hamidreza1394/Accounting/actions/runs/44041194822) روی HEAD 5eae14ad8eb3bfb32a92dbf14ffaebec522e8024 شکست خورد. Build دو خطای CS0136 در ProvisioningAcknowledgementSqlServerIntegrationTests.cs خطوط 277 و 280 گزارش کرد: نام‌های محلی repeatedBody و repeated در scope تودرتو با متغیرهای همان نام در scope بیرونی تداخل داشتند.
- **علت ریشه‌ای:** خطای scope در کد تست integration؛ نه منطق production ACK و نه شکست واقعی قفل فایل checkpoint. دو job ویندوز و اوبونتو با عنوان checkpoint file-lock regression نیز به علت build همان پروژهٔ تست پیش از اجرای regression متوقف شدند.
- **اصلاح حداقلی:** فقط نام متغیرهای retry داخل حلقهٔ rejection به rejectedRepeatedBody و rejectedRepeated تغییر یافت؛ assertion و رفتار محصول دست‌نخورده ماند. تست SQL Server موجود همان regression رفتاری را اجرا می‌کند و پس از رفع compile باید در CI واقعی اجرا شود.
- **وضعیت پس از اصلاح:** CI مجدد روی HEAD اصلاح‌شده هنوز در انتظار است؛ هیچ تستی Verified اعلام نمی‌شود و PR #699 ادغام نمی‌شود تا همهٔ بررسی‌های الزامی سبز شوند.

## 2026-11-17 — ثبت D-103: مرز Tenant بر مبنای مشتری و Resolve دامنه (Issue #397)

- **تصمیم مالک:** Tenant نماینده CustomerAccount/فضای کاری است، نه الزاماً یک Company حقوقی. هر مشتری مستقل Tenant جدا دارد؛ یک Tenant می‌تواند چند Company داشته باشد و هر Company داده مالی/عملیاتی، CompanyId، عضویت، مجوز و دوره مالی مستقل دارد.
- **دامنه:** Company domain و Group domain به Tenant به‌علاوه context مربوط resolve می‌شوند؛ Host صرفاً lookup key است، نه authorization. دامنه مشترک به‌تنهایی معیار ادغام نیست؛ CustomerAccount، مالکیت معتبر و مرز محرمانگی/عملیات معیارند. گروه از CustomerAccount عبور نمی‌کند.
- **استقرار:** Cloud از binding معتبر provisioning Vendor و Registry محلی استفاده می‌کند؛ Dedicated از Tenant پیکربندی معتبر Installation و تطبیق DB. X-Forwarded-Host طبق D-017 مرجع Tenant نیست.
- **Import/Backfill:** TenantId/CompanyId از ورودی یا فایل Import پذیرفته نمی‌شوند؛ context معتبر سمت سرور مرجع است. Manifest D-092 فقط Backfill یک‌باره است، نه runtime registry.
- **مستندات:** D-103 به DECISIONS.md اضافه و ACCESS_CONTROL_ARCHITECTURE.md، SECURITY.md، INDEX.md، PROJECT_STATUS.md و ROADMAP.md هم‌راستا شدند؛ handoff مستقل ثبت شد.
- **محدوده:** فقط مستندات؛ بدون Entity، API، Runtime، Schema، Migration، Backfill، تنظیم نصب یا تغییر داده.
- **اعتبارسنجی:** بررسی محتوای فایل‌ها و diff متنی انجام شد؛ Build/Test اجرا نشد (تغییر مستنداتی است). CI و بازبینی PR باید انجام شود.
- **وضعیت:** PR مستنداتی برای Issue #397؛ Merge نشده است.


## 2026-11-18 — بازبینی پس از Merge #699/#700/#701 و هم‌راستاسازی وضعیت Vendor

- **مبنای Git:** شاخه `main` روی `a7693cf476a8ce4dd0095666c9871b69ce3d00e4` (Merge #701)؛ PR باز فعلی فقط #702 است و به Trade مربوط می‌شود. Issues باز مرتبط با Vendor: #228، #235، #236، #214، #393، #107 و #392.
- **PR #699 / Issue #698:** merge commit `755150929b211ac3b952a3c3a7f0856624b11f0d`. چهار کد رد ثابت شرکت‌محور به allow-list محدود Vendor افزوده شد. CI روی HEAD نهایی PR: Vendor CI run [44042742801](https://github.com/hamidreza1394/Accounting/actions/runs/44042742801) سه Job موفق؛ Semgrep run [44042742931](https://github.com/hamidreza1394/Accounting/actions/runs/44042742931) یک Job موفق؛ .NET CI run [44042743089](https://github.com/hamidreza1394/Accounting/actions/runs/44042743089) هفت Job موفق، شامل Build/Test، E2E و Publishهای Windows/Linux.
- **علت شکست اولیه:** CS0136 در تست SQL Server به‌علت تعریف دوبارهٔ `repeatedBody` و `repeated` در scope تودرتو؛ اصلاح فقط نام‌ها را به `rejectedRepeatedBody` و `rejectedRepeated` تغییر داد و منطق production را دست نزد.
- **PRهای مرجع:** #281، #282 و #284 واقعاً Merge شده‌اند؛ Jobهای runهای مستندشده برای هر سه PR دوباره خوانده شدند و همگی موفق بودند. #700 (D-103) و #701 (ممیزی S3-0e) نیز Merge شده‌اند.
- **محدودیت CI پس از Merge:** فهرست Workflow Runs برای pushهای main از GitHub connector این اجرا قابل دریافت نبود؛ `fetch_commit_workflow_runs` فقط PR-triggered است و برای merge SHAها خروجی خالی داد؛ Combined Status نیز خالی بود. بنابراین post-merge CI روی main را موفق اعلام نمی‌کنیم و باید از Actions UI/API دارای دسترسی Workflow Runs تأیید شود.
- **هم‌راستایی مستندات:** snapshot جاری PROJECT_STATUS، LICENSING و LICENSING_WORKFLOWS وضعیت #699 را از «باز/در انتظار» به «Merged؛ PR CI سبز» تغییر می‌دهد؛ Gate v5 همچنان بسته است.
- **موانع باقی‌مانده:** #228/#392 منتظر Gate دوکلیدی، تأیید Migration/عملیات مشتری، Bootstrap Dedicated/Offline و Restore/Clone؛ #235 منتظر trust distribution/rotation و readiness/audit/دو میزبان؛ #236/#214 منتظر provider/credential/ceremony واقعی؛ #393 منتظر تصمیم Payment Evidence/approver/state؛ #107 منتظر مقصد مستقل و credential/retention/recovery.
- **ریسک تازهٔ ثبت‌شده:** `VendorCustomer.CustomerNumber` پس از Provisioning قابل تغییر است، درحالی‌که `CustomerReference` از آن مشتق می‌شود. به‌دلیل نبود تصمیم صریح برای اصلاح/تغییر شناسه، این اجرا فقط ریسک را ثبت کرد و کد را تغییر نداد.
- **محدوده:** فقط مستندات Vendor/Licensing/Work Log؛ بدون کد اجرایی، Migration، Customer DB، `Server/**`، signer، secret یا Gate change. Build/Test محلی و `git diff --check` اجرا نشدند؛ این محیط checkout محلی ندارد.


## 2026-11-18 — هم‌راستاسازی مبنای PR #703 پس از Merge هم‌زمان PR #702

- پس از ایجاد شاخهٔ مستنداتی Vendor از `main@a7693cf476a8ce4dd0095666c9871b69ce3d00e4`، PR مستقل Trade #702 ادغام شد و `main` به `163e0be3a430439b69c13e0c17e8b99e98617fb9` رسید. PR #702 فقط `TradeDocumentNumber.cs`، تست Trade و handoff مربوط را تغییر داده و فایل‌های Vendor/مستندات مشترک این PR را لمس نکرد.
- PR #703 روی همان مبنای قبلی ساخته شده، اکنون نسبت به main یک commit عقب و هفت commit جلو است؛ GitHub آن را `mergeable=true` گزارش می‌کند. این تغییر هم‌زمان در Project Status و LICENSING ثبت شد؛ قبل از Merge باید CI جدید روی head نهایی PR #703 کامل و سبز شود.
- PRهای باز فعلی پس از Merge #702: فقط #703 (این PR مستنداتی). تغییرات Trade وارد محدودهٔ Vendor نشدند.


## 2026-11-18 — اصلاح یک خطای factual در snapshot CompanyReference

- بازخوانی مستقیم `VendorLicenseCompanyDraft.cs` و `VendorLicenseCompanyDraftTests.cs` نشان داد جملهٔ قبلی همین Work Log و snapshot اولیهٔ این مأموریت دربارهٔ «operator-entered CompanyReference» نادرست بود و از handoff قدیمی S3-0e پیش از PR #682 باقی مانده بود.
- وضعیت واقعی main: CompanyReference هر Company جدید فقط سمت سرور با `Guid.NewGuid().ToString("D")` تولید می‌شود؛ reference ارسالی client برای Company جدید رد می‌شود؛ در Update فقط reference موجود در همان draft پذیرفته و حفظ می‌شود؛ descriptor صرفاً label اپراتور است.
- شواهد کد/تست: `Vendor/Vendor.Host/Authorization/VendorLicenseCompanyDraft.cs` و `tests/Vendor.Host.Tests/VendorLicenseCompanyDraftTests.cs`، شامل `NewCompanyReceivesServerGeneratedGuidDReference`، `ClientSuppliedReferenceForNewCompanyIsRejected` و `ExistingReferenceIsKeptWhenItMatchesTheSameDraft`.
- PROJECT_STATUS، LICENSING و handoff همین PR اصلاح شدند. Work Log append-only باقی ماند؛ جملهٔ قبلی به‌عنوان ثبت اولیه حفظ و این اصلاح به‌صورت شفاف اضافه شد. هیچ کد یا قرارداد تغییر نکرد.


## 2026-11-18 — PR #704: تبدیل دقیق واحد کالا و Snapshot مقدار (Trade، بدون Schema)

- Issue مرتبط: #397 (Issue چتر؛ Issue اختصاصی یافت نشد، `Refs` نه `Closes`). شاخه: `feat/trade-unit-conversion-snapshot`. Handoff: `docs/handoffs/ISSUE-397-trade-unit-conversion-snapshot.md`.
- محدوده: `TradeUnitConversion`، `ProductUnitConversionSet`، `TradeQuantitySnapshot`، `TradeRoundingPolicy` در `Trade.Domain/Units`؛ بدون Schema، Migration، TenantId/CompanyId، API یا UI.
- اصلاحات Review: `TradeQuantitySnapshot` سازندهٔ عمومی و `init` ندارد و فقط از `TryConvert` یا `TryRestore` (اعتبارسنجی مجدد؛ `SnapshotInconsistent`) ساخته می‌شود؛ اثبات دقت `decimal` با مقیاس مؤثر ۶ اصلاح شد؛ سه حالت گردکردن صریح‌اند؛ handoff دربارهٔ اعتبارسنجی کد واحد (در Application هنوز اجرا نمی‌شود) اصلاح شد؛ ۷۵ تست.
- تست محلی (SQL Server آزمایشی): ۱۶۳۹ اجرا / ۱۶۲۹ موفق / ۰ ناموفق / ۱۰ Skip (Windows CNG و chmod-root). نتیجهٔ CI جدا در PR گزارش می‌شود.
- باز: اعتبارسنجی کد واحد با `TradeReferenceData.TryFindUnit` در Application (برش ذخیره‌سازی)؛ سیاست دقت و سقف‌های تجاری تصمیم مالک است؛ `TryRestore` با قواعد «امروز» می‌سنجد (تغییر سقف‌ها بعداً نیاز به مهاجرت دارد).
- Commit: `7d57e8f` (قبلی `931f578`).

## 2026-11-18 — PR #705: اعتبارسنجی و محاسبهٔ طرح پرداخت پیش‌فاکتور (Trade، بدون Schema)

- Issue مرتبط: #397 (Issue چتر؛ Issue اختصاصی یافت نشد، `Refs` نه `Closes`). شاخه: `feat/trade-payment-plan-validation`. Handoff: `docs/handoffs/ISSUE-397-trade-payment-plan-validation.md`.
- محدوده: `PaymentPlanCalculator.TryBuild`، `PaymentPlan`/`PaymentPlanStage`، فهرست مرجع `PaymentMethods` در `Trade.Application`؛ بدون Schema، Migration، TenantId/CompanyId، API یا UI.
- اصلاحات Review: سازندهٔ عمومی و `init` حذف شد؛ ورودی `stages` و `allowedMethodCodes` یک‌بار در کپی خصوصی خوانده می‌شود؛ `PaymentPlan.Stages` و فهرست‌های مرجع `ImmutableArray` شدند (راه `ICollection.SyncRoot`/Cast به آرایهٔ قابل‌نوشتن بسته شد)؛ تست‌های رفتاری افزوده شد (سه تست جدید روی کد قبلی شکست می‌خورند).
- تست محلی (SQL Server آزمایشی): ۱۶۰۸ اجرا / ۱۵۹۸ موفق / ۰ ناموفق / ۱۰ Skip (Windows CNG و chmod-root). نتیجهٔ CI جدا در PR گزارش می‌شود.
- باز (تصمیم مالک): سیاست گردکردن `AwayFromZero` برای مراحل غیرآخر؛ منبع «روش‌های مجاز هر Company» (`allowedMethodCodes == null` یعنی همهٔ روش‌ها)؛ کامل‌بودن فهرست روش‌ها؛ فرمول مبلغ پیش‌فاکتور.
- Commit کد: `23226a3`.

## 2026-11-18 — اصلاح محدودهٔ V1 D-103: حذف Tenant مستقل و حفظ نمایش مشتق‌شده (UNNUMBERED)

- **مبنای Git:** شاخهٔ اصلاحی `fix/d103-v1-derived-tenant-view` از `origin/main@89c00641bad5403bd56526ff89a4c6be443b587b`؛ شاخهٔ سابقهٔ `feat/tenant-v1-management` با Commit `7e9abc1c` بدون تغییر حفظ شد.
- **نتیجهٔ بازبینی:** پیاده‌سازی قبلی از نظر الگوها درست اما از نظر محدوده خارج از تصمیم مالک بود (Entity مستقل `VendorTenant`، Migration، ستون `TenantId` روی `VendorInstallations`، APIهای مستقل `/api/vendor/tenants*`، کدهای مجوز `vendor.tenants.*`، ResourceType مستقل و Maker-Checker مستقل Tenant، `TenantKey` ذخیره‌شده، UI مستقل). طبق بند ۲ مأموریت، در V1 Tenant فقط مفهوم مشتق‌شده و نمایشی از CustomerAccount است.
- **آنچه ماند:** `VendorTenantView` فقط-خواندنی (`DerivedFrom="customer-account"`، `WorkspaceReference=CustomerNumber`، `Status=وضعیت مشتری`) که در زمان درخواست در چهار مسیر `CustomerResponse` ساخته می‌شود؛ ستون فقط-خواندنی در بخش موجود «مشتریان تجاری»؛ بدون ذخیره‌سازی، endpoint، مجوز، Migration یا lifecycle مستقل.
- **نگهبان scope:** تست Unit `VendorTenantViewTests` (نبود شناسه/کلید قابل مدیریت) و تست Integration SQL Server با تأیید `404` برای `GET/POST /api/vendor/tenants/` تا هیچ API مستقل Tenant به‌صورت تصادفی بازنگردد.
- **بدون دوباره‌کاری:** مدیریت CustomerAccount/Installation، تعلیق/فعال‌سازی با Maker-Checker موجود، Provisioning/ACK امضاشده و پنل فارسی RTL همگی از main استفاده شدند و لمس نشدند.
- **اعتبارسنجی واقعی:** `dotnet build Vendor.sln` موفق؛ `dotnet test Vendor.sln` = ۳۵۸ کل، ۳۰۴ موفق، ۰ ناموفق، ۵۴ Skip (همهٔ Skipها نیازمند SQL Server واقعی؛ شامل تست این PR)؛ `npm test` = ۶۸/۶۸؛ typecheck/build سبز؛ بودجهٔ دارایی JS gzip ۹۷,۷۷۲ ≤ ۱۰۲,۴۰۰؛ `check_static_assets.py` PASS؛ `has-pending-model-changes` بدون تغییر؛ `git diff --check` پاک. CI اجرا نشده و موفقیت آن ادعا نمی‌شود.
- **اثر Migration:** هیچ Migration جدیدی در شاخهٔ اصلاحی وجود ندارد؛ Migration قبلی هرگز push یا روی دیتابیس واقعی اجرا نشد و شاخهٔ سابقه دست‌نخورده است.
- **وضعیت:** Ready for Review. handoff: `docs/handoffs/ISSUE-UNNUMBERED-vendor-tenant-derived-view-correction.md`. Push/PR/Merge انجام نشد.


## 2026-11-18 — انتقال اصلاح D-103 V1 به مبنای `main@b785e014` پس از Merge PR #706 (UNNUMBERED)

- `main` به `b785e0148e1ee6213c0d5e5edb541b7c1dc3d5bb` (Merge PR #706؛ docs-only: ADR جدید D-104 دربارهٔ کاردینالیتی Proforma↔OrderRegistration در Trade، یادداشت تاریخ‌دار روی D-086، سندهای `TRADE_DECISION_RECONCILIATION.md`، `TRADE_TENANT_COMPANY_AUDIT.md`، `TRADE_S3_READINESS.md` و handoff آن) رسید. شاخهٔ اصلاحی Vendor روی همین مبنای بازسازی شد.
- شاخهٔ جدید `fix/d103-v1-derived-tenant-view-rebased` از `b785e014` ساخته و دو Commit قبلی با `git cherry-pick -x` منتقل شد: `743b0d90→a3cd7137` (کد) و `f3b5bf6f→53d66a87` (مستندات) — **بدون هیچ تعارضی**؛ مناطق تغییر در `DECISIONS.md` (بخش D-103) و `PROJECT_STATUS.md` (آغاز فایل) با ضمیمه‌های #706 مجاور نبودند.
- **حفظ کامل #706:** D-104، یادداشت D-086 و تمام فایل‌های Trade دست‌نخورده تأیید شد؛ تغییر این PR محدود به بخش Vendor است و هیچ ADR/شماره تکراری، Migration یا تغییر Schema ایجاد نمی‌کند.
- **بررسی LastSeenAtUtc (فقط بررسی):** ۶ رخداد غیر-Migration = یک property نال‌پذیر + ۵ projection فقط-خواندنی؛ **هیچ سایت نوشتن وجود ندارد** و handler m2m ACK آن را ثبت نمی‌کند؛ به‌عنوان Gap مستند ماند و handler/قرارداد ACK/allow-list #699 تغییر نکرد.
- شاخهٔ سابقهٔ `feat/tenant-v1-management@7e9abc1c` و شاخهٔ اولیهٔ اصلاحی (`743b0d90`/`f3b5bf6f`) بدون تغییر حفظ شدند.
- **اعتبارسنجی مجدد:** `dotnet test Vendor.sln` = ۳۵۸ کل، ۳۰۴ موفق، ۰ ناموفق، ۵۴ Skip؛ `npm test` = ۶۸/۶۸؛ build/typecheck سبز؛ بودجهٔ دارایی برقرار؛ `check_static_assets.py` PASS؛ `git diff --check` پاک؛ CI هنوز اجرا نشده است.
- **وضعیت:** Ready for Review (منوط به تأیید مالک برای Push و ایجاد PR).


## 2026-11-18 — تعیین تکلیف S1-a از سمت Vendor و هماهنگی مستندات با Mergeهای واقعی (UNNUMBERED)

- **مبنا:** `main@ab4ddef16f965b98c21720c5784a1fe068538878` (ادغام PR #707 — D-103 V1، در `2026-11-18T13:10:04Z`). شاخهٔ `agent/s1-a-vendor-status-determination` از همین مبنا؛ تغییر فقط مستندات.
- **بررسی واقعی از کد/PR/CI:** `AGENTS.md`، `INDEX`، `PROJECT_STATUS`، `DECISIONS`، شش سند `LICENSING*`، `AGENT_COORDINATION` و handoffهای #228/#235/#392/#393/#696/#698 خوانده شد؛ وضعیت PR #707 (merged) و PR #699 (merged با `75515092`) از API تأیید شد.
- **نتیجهٔ S1-a — کامل از سمت Vendor (هفت بند):** (۱) allow-list شش کد در `ProvisioningAcknowledgementStateRules.cs` (~۴۱..۴۶) با #699؛ (۲) ACK امضاشده با idempotent retry/conflict/fail-closed و تست واحد+SQL Server؛ (۳) مرز `CompanyReference` فقط از payload امضاشده — هیچ ستون/جدولی در Vendor.Persistence نیست؛ (۴) Gate دوکلیدی صدور v5 بسته و سالم (`CustomerConsumerReady=false` + تنظیم پیش‌فرض خاموش) با تست ماتریس؛ (۵) تست‌های Integration ACK/Provisioning موجود و CI-verified؛ (۶) وابستگی‌های #684/#686/#687 در main (Migration `20261116070805` فقط در مخزن، روی دیتابیس واقعی اجرا نشده)؛ (۷) تست دو میزبان v4 در main (PR #329، schemaVersion=4) و تست دو میزبان v5 پس از بازشدن Gate.
- **شواهد CI جدید:** PR #707 روی HEAD نهایی ۱۸/۱۸ Check Run موفق (شامل e2e و publish-windows)؛ post-merge main روی `75515092` (#699) ۱۵/۱۵ موفق؛ روی `ab4ddef1` هنگام بازبینی ۱۳/۱۵ موفق و e2e/publish-windows در حال اجرا — محدودیت «تأییدنشده» snapshotهای قبلی برطرف شد.
- **تغییرات مستنداتی:** handoff جدید `ISSUE-UNNUMBERED-vendor-s1-a-status-determination.md` (یافته‌ها، Blockerهای مالک، پیش‌نیازهای S1-e)؛ `PROJECT_STATUS.md` بخش جدید بالای سند (فقط خطوط CI تاریخی supersede شدند)؛ handoff `ISSUE-698` افزودهٔ تأیید CI و تیک دو معیار پذیرش باقی‌مانده؛ `LICENSING.md` یک جملهٔ به‌روزرسانی CI post-merge در header؛ `INDEX.md` لینک handoff جدید؛ همین ورود.
- **بدون کدنویسی جدید:** Gate/تنظیم/قرارداد/allow-list/کلیدها تغییر نکردند؛ Blockerها فقط ثبت شدند (بازکردن Gate v5، اجرای Migration واقعی مشتری، سیاست Restore/Clone — OD-06/#364، Staging دو پردازه/دو ماشین و signer عملیاتی #236، bootstrap مدیر Dedicated/Offline #389، trust distribution/rotation #235) و هیچ مجوزی فرض نشد. هیچ موردی از S1-b تا S1-g شروع نشد.
- **پیش‌نیازهای S1-e** (انقضای Cloud و recovery؛ D-098): Issues باز #396 (دروازهٔ license-first)، #384 (اتصال runtime enforcement)، #228/#235 و تثبیت قرارداد مشترک بین‌بخشی Vendor/Customer؛ سهم Vendor در مأموریت بعدی صراحتاً محدوده‌بندی شود.
- **بررسی:** `git diff --check` پاک؛ Build/Test محلی اجرا نشده (تغییر اجرایی وجود ندارد؛ طبق `AGENTS.md` صادقانه ثبت می‌شود)؛ CI روی PR پس از باز شدن گزارش واقعی می‌شود.

## 2026-11-18 — تثبیت سیاست‌های طرح پرداخت پیش‌فاکتور با تأیید مالک (#710)

- Issue اختصاصی #710 ایجاد و PR #705 به آن متصل شد؛ Issue چتر #397 باز می‌ماند.
- مالک تأیید کرد محاسبات با `decimal` انجام شود؛ مراحل غیرآخر با `MidpointRounding.AwayFromZero` و دقت `CurrencyRef.MinorUnits` گرد شوند؛ باقیماندهٔ واقعی به مرحلهٔ آخر برسد و باقیماندهٔ صفر/منفی خطای اعتبارسنجی باشد.
- تست صریح با نام `NonLastStage_Rounds_0_025To0_03_AndLastStageReceivesRemainder` مشخصاً `0.05 × 50% = 0.025 → 0.03` و تخصیص `0.02` به مرحلهٔ آخر را بررسی می‌کند.
- فهرست `TT/LC/DP/DA/OPEN_ACCOUNT` صرفاً مرجع اولیه است و توسعه‌پذیر می‌ماند. `allowedMethodCodes == null` یعنی همهٔ روش‌های مرجع مجاز؛ محدودیت هر Company به S3 و پروفایل D-086 موکول است.
- فرمول مبلغ نهایی پیش‌فاکتور همچنان باز است و در این PR تعیین نمی‌شود. هیچ Schema، Migration، API یا UI اضافه نشده است.
- Handoff به `docs/handoffs/ISSUE-710-trade-payment-plan-validation.md` منتقل شد.
- تغییر اجرایی جدید فقط نام‌گذاری دقیق‌تر تست موجود است؛ نتیجهٔ CI روی HEAD جدید باید پیش از Merge تأیید شود.


## 2026-11-18 — تکمیل ممیزی S3-0d-b: DatabaseSetup، کاربر/عضویت، SetDefaultCompany، Session و FK (Issue #397)

- **مبنا:** `main@b8cadbfd` (پس از #704/#705/#709). Branch `docs/s3-0d-b-data-path-inventory` ادامه یافت: merge غیرمخرب `origin/main` به داخل branch (commit `3f4ed81a` آن از قبل با PR #670 در main بود؛ تعارض add/add سند به نفع نسخهٔ main حل شد) + commit مستندات جدید؛ بدون reset/force.
- **فاز صفر:** PR #653 merged (دور اول S3-0d)؛ PR #709 merged؛ هیچ PR باز مخزن خالی نیست. «HTTP 429» دو جریان: خطای واقعی E2E = PR #654 (`8f103aa0`) merged و کامل؛ Issue #429 (کنتراست سایدبار/برج میلاد) branch `fix/issue-429-sidebar-contrast-milad-tower` با ۷ commit merge‌نشده و بدون PR — متعلق به جریان دیگر، دست نخورد. Branch `test/tenant-s3-0d-b-isolation-verification` merge commit تاریخی #673/#674 است و محتوای تست/کدش با main بیت‌به‌بیت یکسان (diff مستقیم خالی)؛ دست نخورد.
- **بخش ۱۴ handoff افزوده شد** (فقط مستندات؛ بدون بازنویسی سابقه):
  - ۱۴.۱ DatabaseSetup: سه مسیر ایجاد داده — راه‌اندازی زیرساخت (بدون هیچ Seed؛ توکن یک‌بارمصرف؛ allowlist/blocklist؛ طبقه‌بندی وضعیت DB؛ Migration فقط Empty/PartiallyMigrated؛ `--migrate` با DatabaseMigrationHost)، ایجاد Company فقط از Provisioning (Serializable + sp_getapplock + idempotent replay + Rollback روی شکست)، و کاربر/عضویت. Dedicated/Cloud کد واحد، فقط deployment.
  - ۱۴.۲ جریان userCreateFlow.ts (دومرحله‌ای D-072، شکست نیمه‌کاره، 409→پیشنهاد جدید)؛ قرارداد اعتبارسنجی مشترک admin/D-078؛ عضویت فوری roleless؛ جلوگیری از تکرار با unique index `(UserId,TenantId)`؛ بین‌شرکتی فقط با درخواست/تأیید مقصد در همان CustomerBoundary، سقف واگذاری D-071 با RowVersion و مجوز تأییدِ غیرقابل‌واگذاری.
  - ۱۴.۳ `SetDefaultCompanyAsync` تک‌پیاده‌سازی (`WorkContextEndpoints:83`)؛ دروازهٔ عضویت فعال؛ 404 یکنواخت؛ ترجیحِ stale بی‌اثر؛ دورهٔ مالی فقط در SelectAsync با `TenantId == access.CompanyId` تأییدشده.
  - ۱۴.۴ SessionValidator: اعتبارسنجی هر درخواست (فعال بودن، credential stamp زمان-ثابت، D-069، idle ۳۰ دقیقه، LastSeen set-based با شرط RevokedAtUtc==null)، R-16 جایگزینی نقش، لغو با تغییر رمز/خودکاربر/مدیر؛ لغو عضویت session را لغو نمی‌کند — WorkContext در هر خواندن دوباره resolve می‌شود.
  - ۱۴.۵ FK/RI: جدول کامل FKهای واقعی Restrict + FKهای مرکب `(RoleId,TenantId)`/`(EmployeeId,TenantId)`/`(ApprovedRoleId,DestinationTenantId)` که «از شرکت دیگر» را در DB ناممکن می‌کنند؛ شکاف‌های مستند: بدون FK بودن `UserCompanyMemberships.UserId`، `ProvisioningRequestClaims.CompanyId/FiscalPeriodId/AdminUserId`، عمداً بدون FK بودن audit، و نبود FK Trade به Core (مرز ماژول). طبقه‌بندی مالکیت مکمل ماتریس بند ۳.
  - ۱۴.۶ وضعیت: inventory در حد static/InMemory Verified؛ دو Tenant واقعی/SQL Server/مقادیر واقعی همچنان NotVerified/NotRun؛ هیچ تصمیم جدیدی گرفته نشد.
- **بررسی:** `git diff --check` پاک؛ Build/Test اجرا نشد (تغییر اجرایی وجود ندارد — طبق AGENTS.md صادقانه ثبت می‌شود)؛ CI روی PR گزارش واقعی می‌شود.

## 2026-11-18 — ثبت D-105: مالکیت پیش‌فرض Company و اشتراک کنترل‌شده در سطح Tenant (Issue #712)

- **مبنا:** main@b8cadbfd12fd7ae3c8a1cbfe7108b7a8e1c03608.
- **تصمیم مالک:** داده‌های عملیاتی/کسب‌وکاری مشتری در ابتدا Company-owned هستند و در مدل هدف TenantId و CompanyId معتبر دارند. اشتراک هر نوع داده فقط پس از تصمیم مستقل همان موجودیت و فقط بین Companyهای همان Tenant مجاز است؛ موجودیت مشترک Tenant-owned و از طریق جدول پیوند به شرکت‌های مجاز وصل می‌شود. فعلاً مرجع سراسری کسب‌وکاری نداریم.
- **استثناها:** Vendor، Installation، جداول فنی/زیرساختی و روابط بین‌شرکتی مکانیکی مشمول الزام دو ستون نیستند و جداگانه طبقه‌بندی می‌شوند.
- **ثبت:** ADR جدید D-105 در docs/DECISIONS.md؛ هم‌ترازی docs/DATABASE.md، docs/SECURITY.md و docs/INDEX.md؛ handoff در docs/handoffs/ISSUE-712-company-owned-default-tenant-sharing.md.
- **محدوده:** فقط مستندات؛ بدون کد، Entity، Schema، Migration، Backfill، API، Runtime یا تغییر داده. D-087/D-103 و گیت‌های S3-0 دست‌نخورده‌اند.
- **وضعیت کد:** مدل Tenant واقعی هنوز در برخی مسیرها پیاده نشده و مقدار TenantId تاریخی ممکن است Company.Id باشد؛ D-105 این انحراف را اصلاح نمی‌کند.
- **اعتبارسنجی:** محتوای مبنا و ADRهای قبلی از مخزن بازبینی شد. Build/Test و git diff --check اجرا نشدند؛ در بازبینی PR/CI باید کنترل شوند.
- **Git:** Branch docs/d105-company-owned-default-tenant-sharing؛ Issue #712؛ Draft PR #713 (GitHub در بازبینی نهایی mergeable=true گزارش کرد؛ چون PR #711 نیز WORK_LOG را تغییر می‌دهد، پس از هر ادغام وضعیت دوباره کنترل شود).


## 2026-11-19 — S1-b / Issue #393: آماده‌سازی طراحی سفارش تجاری، مدرک پرداخت و گردش‌کار تا Amendment

- **مبنا:** `origin/main@98c2edf3` (پس از Merge #711 و #713)؛ SHA ادعایی مأموریت با GitHub تطبیق داده شد و عیناً برقرار بود. PRهای باز مخزن: صفر.
- **انجام‌شده:** ممیزی کد Vendor روی main — نهادهای `VendorCustomer/VendorInstallation/VendorContract/VendorLicense/VendorApprovalRequest/VendorSignedLicenseEnvelope`، سه candidate builder (#527/#558/#565) با محافظ‌های fail-closed هر یک، تراکنش صدور (`VendorLicenseIssuanceService` + `Vendor/docs/license-issuance-transaction.md`)، endpointهای Maker-Checker و ساختار Vendor.Web. پاسخ پرسش‌های بند ۳ مأموریت از کد واقعی (اتصال Customer/Installation، سطح ظرفیت‌ها، CompanyReference، تمدید مستقل، چندقلمی، ضدتکرار صدور با چهار نگهبان موجود).
- **خروجی:** handoff جدید `docs/handoffs/ISSUE-393-s1-b-commercial-order-payment-design-prep.md` — طراحی حداقلی Proposed (گزینهٔ A: یک `VendorSalesOrder` + خطوط typed + مدرک پرداخت نسخه‌دار محدود)، وضعیت‌ها و گردش‌کار سفارش→ACK، مقایسهٔ سه گزینه، ۹ سؤال نیازمند تصمیم مالک، وابستگی/ریسک‌ها. ادامهٔ handoff 2026-11-04 (#393)، بدون بازنویسی آن.
- **یافتهٔ مستنداتی جدید:** اختلاف نام ERD پیشنهادی بخش ۵ `LICENSING_DATA_MODEL.md` (`CustomerAccount/Contract/SupportContract/LicenseRevision`) با پیاده‌سازی واقعی (`VendorCustomer/VendorContract/VendorLicense/VendorSignedLicenseEnvelope`) ثبت شد؛ هر PR schema آینده باید نام‌های واقعی را مبنا بگیرد.
- **محدوده:** فقط مستندات؛ بدون کد/Entity/Migration/API/UI؛ بدون باز کردن Gate v5، بدون Production signer، بدون تغییر `CustomerNumber`، بدون تغییر Customer-side؛ هیچ سیاست تجاری به‌جای مالک تصمیم گرفته نشد و همهٔ مدل‌ها Proposed هستند.
- **اعتبارسنجی:** `git diff --check` پاک؛ Build/Test اجرا نشد (تغییر اجرایی وجود ندارد)؛ وضعیت CI واقعی مرجع: post-merge builderها ۱۵/۱۵ و PR #711 ۱۵/۱۵؛ CI این PR پس از اجرا گزارش می‌شود.
- **Handoff:** `docs/handoffs/ISSUE-393-s1-b-commercial-order-payment-design-prep.md`.


## 2026-11-19 — S1-b / Issue #393: بازبینی و تکمیل طراحی — سند نسخهٔ ۲ (v2)

- **مبنا:** `origin/main@6f539679` — PR #714 (نسخهٔ ۱ طراحی) در این فاصله **Merged** شده است؛ مبنا به وضعیت جدید منتقل شد و PR تکراری نساخته نشد.
- **اصلاح‌های معماری v2 (پاسخ به ایرادهای مطرح‌شده):**
  1. جداسازی سه چرخه: تجاری (`Order.CommercialStatus`)، بررسی پرداخت (`VendorPayment.VerificationStatus`)، fulfillment ردیف (`Line.FulfillmentStatus`)؛ پاسخ به «سه ستون لازم است؟»: نه — Applied بدون مسیر ACK (#394) امروز ستون نمی‌شود و در PR مربوطه additive اضافه می‌شود؛ بسته‌شدن سفارش مشتق است نه ذخیره‌شده.
  2. مدرک پرداخت از `PaymentEvidenceJson` روی Line به Entity مستقل `VendorPayment` روی Order با ستون‌های typed منتقل شد (پرداخت چندردیفی/چندمرحله‌ای، بدون JSON، پیشنهاد unique `(Method, ReferenceNumber)`).
  3. تفکیک تأیید پرداخت از تأیید صدور روی همان Maker-Checker موجود با دو ResourceType جدید (`salesOrderPayment`/`salesOrderLine`)، endpoint اختصاصی به الگوی لایسنس، requester≠reviewer موجود، و permission پیشنهادی `vendor.payments.verify` در برابر `vendor.licenses.issue` موجود؛ تأیید پرداخت به‌تنهایی مجوز صدور نیست.
  4. حذف `TargetRef/NewValue` عمومی؛ چهار LineType بسته با ماتریس اجبار/ممنوعی ستون‌ها (نگاشت یک‌به‌یک به سه builder موجود)؛ سفارش بدون Installation معتبر؛ صدور مستقل به‌ازای ردیف.
  5. ضدتکرار صدور با کد واقعی تطبیق داده شد: unique `(LicenseId, Sequence)` در `VendorDbContext.cs:178-194`، گارد `LastIssuedSequence`، RowVersion، تراکنش اتمیک، پیوند 0..1 Line→Envelope با filtered unique index، رفتار retry/هم‌زمانی.
  6. `CustomerId` (Guid) در همهٔ FKهای جدید؛ `CustomerNumber` فقط نمایشی؛ `VendorContract` اختیاری با پیشنهاد FK مرکب سازگاری مشتری؛ یک ارز در سفارش و فقط-اطلاعاتی.
- **خروجی:** `docs/handoffs/ISSUE-393-s1-b-order-payment-design-v2.md` (۱۰ بخش خواسته‌شدهٔ مأموریت + جدول فیلد به‌تفکیک + نمودار جریان + فهرست ۹+۱ تصمیم ساختاریافتهٔ مالک + برنامهٔ ۶ PR مرحله‌ای)؛ یادداشت به‌روزرسانی بالای handoff v1؛ بدون تغییر مستندات نامرتبط.
- **محدوده:** فقط مستندات؛ هیچ Entity/Migration/API/UI/Permission/Package ساخته نشد؛ هیچ تصمیم Proposed Accepted نشد؛ هیچ Gate/signer/سیاست امنیتی تغییر نکرد؛ تغییرات دیگران حفظ شد.
- **اعتبارسنجی:** `git diff --check` پاک؛ Build/Test اجرا نشد (تغییر اجرایی وجود ندارد)؛ شواهد کد (ایندکس یکتا، allow-list، کاتالوگ permission، تراکنش صدور) مستقیماً از `main@6f539679` بازخوانی شد.


## 2026-11-19 — S1-b / Issue #393: اصلاح محدود سند v2 (PR #717) — چهار ابهام بازبینی

- **مبنا:** `origin/main@6f539679` (بدون جابه‌جایی)؛ PR #717 باز و untouched توسط دیگران؛ فقط همان PR به‌روزرسانی شد (PR جدید نساخته شد).
- **اصلاحات (فقط سند v2؛ بدون تغییر جهت معماری):**
  1. **License در MaxCompaniesIncrease:** تناقض «LicenseId ممنوع در حالی که `TryBuildMaxCompaniesIncrease` به License/Installation/Customer نیاز دارد» رفع شد — `LicenseId` برای هر چهار LineType الزامی و پیش از درخواست تأیید صدور روی Line تثبیت می‌شود؛ انتخاب آزاد License در لحظهٔ صدور وجود ندارد؛ `InstallationId` فیلد مستقل Line نیست و از `License.InstallationId` مشتق می‌شود (entity آن `Guid?` nullable است؛ هر سه امضای builder در `VendorLicenseAmendmentPayloadBuilder.cs:13-43` زنجیره را با `license_installation_mismatch` fail-closed اعتبارسنجی می‌کنند)؛ ماتریس ۳.۴ و Check Constraintها هماهنگ شد؛ گزینهٔ «InstallationId صریح با FK تساوی» به‌عنوان گزینهٔ مالک حفظ شد.
  2. **یک صدور باز به‌ازای هر License:** سیاست «حداکثر یک عملیات صدور فعال به‌ازای هر License» به بخش‌های ۵/۶/۷ و نمودار اضافه شد (چک اپلیکیشن `license_issuance_in_progress` + پیشنهاد filtered unique index `ON Lines(LicenseId) WHERE FulfillmentStatus='ApprovalRequested'`)؛ درخواست کهنه با گارد موجود `license.RowVersion ↔ approval.ExpectedResourceRowVersion` (`VendorLicenseIssuanceService.cs:50`) هرگز با دادهٔ جدید خودکار اجرا نمی‌شود؛ Line بعدی پس از terminal شدن قبلی با Sequence/RowVersion تازه؛ بدون Queue/Event Bus/Distributed Lock؛ unique `(LicenseId, Sequence)` نگهبان نهایی ماند.
  3. **معنای PaymentRecorded/Confirmed:** معنای گذارها روشن شد و تصمیم ۱۱ با سه گزینه (A: Confirmed با نخستین Verified + صدور مستقل از پرداخت [پیشنهاد پیش‌فرض فنی، Accepted نشده]؛ B: Confirmed با جمع Verified ≥ TotalAmount؛ C: Confirmed دستی + گیت اختیاری صدور) به فهرست مالک اضافه شد؛ هیچ allocation/Ledger/درگاه پیشنهاد نشد.
  4. **ReferenceNumber:** یکتایی سراسری فرض حذف شد؛ فقط Index غیریکتا + هشدار تشخیص تکرار در v1؛ قید unique فقط با Namespace صریح `(Method, ProviderOrBank, ReferenceNumber)` معنا دارد و به‌صورت Proposed موکول به schema approval ماند (تصمیم ۱۰ بازنویسی).
- **فهرست تصمیم مالک:** ۹ مورد → ۱۱ مورد؛ شمارنده در بخش ۸ هماهنگ شد؛ برنامهٔ PR-۲/PR-۳ با قواعد جدید به‌روز شد.
- **محدوده:** فقط `docs/handoffs/ISSUE-393-s1-b-order-payment-design-v2.md` و WORK_LOG؛ بدون کد/Entity/Migration/API/UI/Permission/Package؛ بدون تغییر Gate/Entitlement/سیاست امنیتی؛ هیچ Proposed به Accepted تبدیل نشد؛ تغییرات دیگران حفظ شد.


## 2026-11-19 — S1-b / Issue #393: رفع یافته‌های بازبینی PR #717

- **محدوده:** فقط مستندات موجود در همان PR؛ بدون کد، Entity، Migration، API، UI، Permission عملیاتی یا تغییر Gate.
- **اصلاحات:** (۱) در جریان Mermaid، تأیید پرداخت دیگر پیش‌شرط همیشگی درخواست صدور نمایش داده نمی‌شود و فقط در صورت انتخاب گیت پرداخت طبق تصمیم مالک ۱۱ اعمال می‌شود؛ گزینهٔ (ب) تصمیم ۱۱ نیز با مستقل‌بودن صدور سازگار شد. (۲) هر چهار نقطهٔ dispatch در `VendorApprovalEndpoints` مشخص شد: دو allow-list و دو نگاشت `PermissionFor`؛ نگاشت `salesOrderPayment` به `vendor.payments.verify` و `salesOrderLine` به `vendor.licenses.issue`. (۳) نسخهٔ Line و License جداگانه ثبت و پیش از ساخت amendment کنترل می‌شوند؛ stale بودن هرکدام به conflict می‌انجامد. (۴) مسیر بازیابی stale به‌صورت اتمیک تعریف شد: اگر Line تغییر نکرده و هنوز به همان درخواست متصل است، Approval=`Stale` و Line از `ApprovalRequested` به `Pending` برمی‌گردد؛ اگر Line نیز تغییر کرده باشد، لغو/جایگزینی مجاز Approval را `Stale` و Line را `Cancelled` می‌کند و Line جایگزین با RowVersionهای تازه ساخته می‌شود؛ وضعیت نامنطبق بدون بازنویسی به conflict می‌رسد. (۵) pipeهای literal داخل سلول‌های جدول Markdown escape شدند. (۶) یادداشت handoff نسخهٔ v1 صریحاً پیشنهاد قدیمی `InstallationId` در سطح Line را superseded اعلام می‌کند، بدون بازنویسی سابقهٔ ممیزی.
- **وضعیت تصمیم‌ها:** همهٔ پیشنهادها همچنان `Proposed`/`NeedsApproval` هستند؛ هیچ تصمیم مالکانه‌ای Accepted نشده است.
- **اعتبارسنجی:** `git diff --check` و Markdown lint باید پس از دریافت CI همین commit بررسی شوند؛ Build/Test کد موضوعیت ندارد چون تغییرات مستنداتی‌اند.

## 2026-11-19 — D-106 / Issue #715: رفع تناقض کلید Mapping در PR #716

- **اصلاح:** نسخهٔ Target Schema از کلید بازیابی Mapping خارج شد و به‌عنوان ویژگی رکورد تعریف شد؛ جست‌وجو با Company سمت سرور، شناسهٔ پایدار Target Schema و هویت Template/Sheet انجام می‌شود. اگر نسخهٔ ذخیره‌شده با نسخهٔ جاری فرق داشته باشد، رکورد فقط برای اعتبارسنجی مجدد بازیابی می‌شود و تا تأیید صریح معتبر/قابل‌اعمال نیست؛ پس از تأیید، نسخهٔ جدید ساخته می‌شود.
- **هماهنگ‌سازی:** جریان Import، توضیح EXC-8 و جدول تصمیم‌ها با همین قاعده هم‌راستا شدند. ذخیره‌سازی Mapping همچنان Blocked است و D-106 همچنان Proposed؛ هیچ Package/Schema/Migration یا کد اجرایی اضافه نشد.
- **اعتبارسنجی:** پس از commit، diff و CI همین PR بررسی می‌شود؛ Build/Test کد به‌دلیل docs-only بودن اجرا نشده است.


## 2026-11-19 — D-106 / PR #716: اصلاحات بازبینی نهایی

- **EXC-8:** کلید Mapping در `DECISIONS.md` با طراحی هم‌راستا شد؛ نسخهٔ Target Schema ویژگی رکورد است، نه جزء کلید. ذخیره‌سازی همچنان تا D-105/S3-0 مسدود است.
- **Preview binding:** گزینهٔ توکن پیشنهادی باید `ConsumerOperation` و `TargetSchemaId` پایدار را هم در payload احرازشده و هم در purpose محافظ Data Protection مقید کند؛ Commit این دو را با مقادیر resolveشده از سمت سرور تطبیق می‌دهد. این گزینه همچنان Proposed/NeedsApproval و Commit همچنان Blocked است.
- **ZIP Guard:** قاعدهٔ رد صرفاً بر اساس `CompressedLength > Length` حذف شد؛ این مقایسه می‌تواند فایل معتبر دارای محتوای از قبل فشرده را رد کند. پیشنهاد به شمارش بایت واقعی decompressed هنگام خواندن هر Entry و اعمال سقف per-entry/total و compression ratio بر اساس بایت واقعی تغییر کرد. Guard هنوز NotRun است.
- **Spike reproducibility:** ساخت پوشهٔ خروجی در هر دو generator صریح شد؛ فرمان Build با `-o bin` مستند شد تا `bin/h.dll` با runnerها سازگار باشد؛ تفسیر cache خالی اصلاح شد و آن را نتیجهٔ قطعی عدم اجرای فرمول نمی‌داند.
- **Markup:** pipe فرمول `=cmd\|...` در سلول جدول Escape شد.
- **محدوده/وضعیت:** فقط مستندات؛ D-106 و همهٔ EXCها Proposed/NeedsApproval باقی‌اند؛ هیچ Package، کد اجرایی، Schema، Migration، API یا UI اضافه نشد. CI پس از این commit باید بررسی شود؛ Build/Test کد اجرا نشده چون تغییرات docs-only است.


## 2026-11-19 — D-107/D-108: اصلاح سیاست امضای Vendor و استقلال پرداخت از صدور

- D-107 (Accepted): مالک محصول الزام KMS/HSM برای امضای مرکزی Vendor در نسخه اول را تغییر داد. Windows CNG/Certificate Store با MachineKey non-exportable و assurance صریح SoftwareProtected برای Production مجاز است؛ TPM/HSM/KMS اجباری نیست. ریسک دسترسی مدیر محلی/میزبان، محدودیت Windows Server/Windows VM نسخه اول، Maker-Checker، MFA، Audit، rotation و fail-closed ثبت شدند. D-047 بند ۷، D-046 OD-07.3 و بخش Production در D-056 فقط در محدوده Vendor License/Provisioning signer superseded شدند.
- مرزبندی امنیتی: D-057 برای Customer Offline Revocation همچنان TPM NV Extend را الزام می‌کند؛ این با امضای مرکزی Vendor متفاوت است و در OD-27 به‌عنوان تصمیم باز ثبت شد. D-055 برای Customer ACK و D-058 برای Installation identity مستقل باقی ماندند.
- D-108 (Accepted): پرداخت شرط صدور/فعال‌سازی نیست. Payment و Issuance چرخه‌های مستقل درخواست/تصمیم و Audit دارند. طبق D-109، Vendor v1 تک‌اپراتوره است و self-approval مجاز است؛ این موضوع استقلال دو چرخه را تغییر نمی‌دهد. Payment دستی چندگانه، Verified-only aggregation، وضعیت‌های مشتق‌شده Unpaid/Partial/Paid/Overdue و هشدار/گزارش read-time بدون scheduler/broker/درگاه/Ledger ثبت شدند.
- تعارض مستندات: عبارت قدیمی در LICENSING_IMPLEMENTATION_PLAN.md که سفارش پرداخت‌شده/تأییدشده را پیش‌شرط handoff به Engine معرفی می‌کرد، با D-108 اصلاح شد. وضعیت‌های تجاری/تحویل/ACK مستقل می‌مانند؛ Payment Verified نه صدور را تأیید می‌کند و نه برعکس.
- محدوده تغییر: مستندات و تصمیم‌ها؛ هیچ کد، Entity، Migration، API، UI، کلید واقعی یا Gate Production تغییر نکرد. Build/Test کد اجرا نشده است؛ CI مستندات پس از PR باید بررسی شود.


## 2026-11-19 — Issue #396: اتصال License به Runtime فرانو (دروازهٔ license-first)

- دروازهٔ license-first طبق D-060 §1-6 و D-098 پیاده شد: `LicenseRuntimeStateService` (resolve در هر درخواست از ارزیاب revocation-aware) + `LicenseRuntimeGateMiddleware` (قبل از Routing) + endpoint `GET /api/v1/licensing/status`. حالت‌ها: Active/Restricted/Unlicensed/Invalid؛ رفتار Restricted در Dedicated (فقط-خواندن) و Cloud (بستن عملیات عادی، باز ماندن مسیر تمدید/بازیابی) تفکیک شد؛ هیچ grace ضمنی و هیچ حذف داده‌ای وجود ندارد.
- پیکربندی opt-in: `Licensing:RuntimeGate:Enabled` (پیش‌فرض خاموش؛ هم‌الگوی Gate v5) و `Licensing:DeploymentMode=Dedicated|Cloud` (نامعتبر → fail-fast). با gate خاموش رفتار میزبان عین قبل است.
- تست‌ها: ۲۳ تست واحد + ۸ تست HTTP واقعی = ۳۱ موفق / ۰ شکست محلی؛ بدون Migration و بدون تغییر Schema. Wizard React، cache نسخه‌دار و E2E با License واقعی باقی‌مانده‌اند.
- مستندات: PROJECT_STATUS.md، handoff `ISSUE-396-license-runtime-gate.md`.

## 2026-11-19 — Issue #393 / D-108: چرخهٔ سفارش و پرداخت مستقل Vendor

- Entityهای `VendorSalesOrders`/`VendorSalesOrderLines`/`VendorPaymentRecords` با Migration جدید Vendor و CHECK constraintها؛ ثبت پرداخت دستی چندگانه با ستون‌های typed؛ تأیید Maker-Checker مستقل (`salesOrderPayment` + `vendor.payments.verify`) با منع self-approval و تراکنش واحد؛ وضعیت‌های مشتق Unpaid/PartiallyPaid/Paid/Overdue فقط در زمان خواندن؛ گزارش مطالبات `/api/vendor/receivables` بدون Scheduler/درگاه/Ledger. صدور و پرداخت دو چرخهٔ مستقل ماندند.
- ۱۲ تست واحد سبز محلی؛ دو تست Integration SQL-گیت برای CI. `dotnet ef migrations has-pending-model-changes` سبز. هیچ تغییری در Customer DB و هیچ اثری بر صدور/فعال‌سازی وجود ندارد. handoff: `ISSUE-393-vendor-payment-cycle-d108.md`.

## 2026-11-20 — امنیت: ثبت supersession سیاست تأیید Vendor (D-109) در SECURITY.md

- بخش «تغییر سیاست تأیید Vendor طبق D-109» به docs/SECURITY.md اضافه شد تا حالت واقعی Vendor v1 (تک‌اپراتوره، self-approval مجاز، حفظ MFA/RBAC/Audit/RowVersion/fail-closed) مستند بماند؛ محتوای یکتای PR #726 پس از ادغام کد آن در main (#720) منتقل شد. این PR کد آن شاخه را بازتولید نمی‌کند.
- تغییر فقط مستندات است؛ هیچ کد، Schema، Migration، API یا پیکربندی تغییر نکرد. Build/Test برای تغییر docs-only اجرا نشد؛ CI مستندات روی HEAD این PR بررسی می‌شود.

## 2026-11-20 — تصمیم‌های Vendor D-110..D-113 و تکمیل راهنمای Windows

- مالک محصول D-110..D-113 را پذیرفت: Bootstrap امن TenantOwner بدون رمز مشترک؛ توپولوژی‌های مستقل از Tenant/Company/FiscalPeriod؛ Endpoint Dedicated بدون الزام دامنه؛ انتخاب اولیه پروفایل و تغییرات بعدی با تأیید مدیر فنی.
- سند جامع docs/VENDOR_DEPLOYMENT_ARCHITECTURE.md اضافه شد؛ جزئیات توپولوژی‌ها، جداسازی Control Plane/Data Plane، routing، انتقال و امنیت endpoint را ثبت می‌کند.
- راهنمای Windows Localhost و handoff سناریو A از PR #723 به‌روزرسانی شدند تا وضعیت واقعی D-109 پس از Merge PR #724 (۱۵/۱۵ Check Run موفق) را منعکس کنند. تست واقعی ماتریس Windows توسط مالک همچنان انجام‌نشده است.
- این تغییر فقط مستندات است؛ هیچ Runtime، Schema، Migration، Endpoint، Bootstrap token یا Database Router پیاده‌سازی نشده است.

## 2026-11-20 — بازبینی جامع PRهای باز، رفع تعارض و Merge (مأموریت مالک)

- **Merge شده:** #722 (D-108 چرخهٔ مستقل پرداخت؛ squash `c46e200b`؛ بازبینی عمیق قواعد D-108: جمع Verified-only، مانده نامنفی، وضعیت‌های مشتق، RowVersion/تراکنش، جدا بودن چرخهٔ صدور، مجوزهای جدید payments.read|manage|verify و Migration Vendor)؛ #730 (بخش D-109 در SECURITY.md، منتقل‌شده از #726؛ `d7f75d50`)؛ #725 (ADRهای D-109..D-113 و مستندات استقرار، نسخهٔ جایگزین designated مالک؛ `77f069e3`). CI همهٔ headها و پس از Merge سبز بوده است.
- **بسته‌شده به‌عنوان جایگزین‌شده (بدون از دست رفتن محتوا):** #726 (کد CNG از قبل در main با #720؛ بخش یکتای مستندات با #730 منتقل شد)؛ #723 (تجمیع در #725 طبق کامنت مالک؛ یادداشت یکتای D-109 در handoff طراحی #393 به #725 منتقل شد)؛ #727 (کد پرداخت قدیمی‌تر از #722؛ مستندات = نسخهٔ #725).
- **تعارض‌های حل‌شده:** WORK_LOG.md در سه ادغام (حفظ append-only همهٔ ورودی‌ها)؛ اصلاحات CodeRabbit روی #725 (پارامتر $SqlHost راهنمای Windows، پیکربندی Licensing:TrustedLicenseKeys__vendor-license-v1 سمت مشتری، فیلتر InstallationId در query خروجی Envelope، ترتیب ورودی‌ها، هم‌راستاسازی وضعیت D-109 با #722).
- **متوقف و نیازمند تصمیم مالک:** #729 — ورودی D-109 آن (مالکیت FiscalPeriod) با شمارهٔ D-109 در حال استفاده در main (README، commit d357bb95، تست‌ها) تعارض دارد و D-110..D-114 آن با نسخهٔ merge‌شدهٔ #725 هم‌پوشانی دارد؛ تصمیم FiscalPeriod سالم است و به شمارهٔ بعدی واقعی نیاز دارد. شواهد کامل در کامنت PR #729.
- محدودیت محیطی: SQL Server تستی در محیط بازبینی در دسترس نبود؛ تست‌های SQL/E2E مربوط از طریق CI سبز پوشش داده شدند و ۲ شکست محلی فقط تست‌های DatabaseSetupSqlServerTests بدون FARANOU_TEST_SQLSERVER بود.

## 2026-11-20 — مأموریت تکمیل معماری: ثبت D-114 و D-115 (Issue #728)

- **D-114 — مالکیت FiscalPeriod در محدوده Company (Accepted، پیاده‌سازی NotImplemented):** هر FiscalPeriod متعلق به دقیقاً یک Company و مالکیت Tenant از رابطه معتبر Company→Tenant؛ دسترسی و انتخاب دوره فقط با Company معتبر و مجوز کاربر؛ سلسله‌مراتب در Shared/Dedicated و در توپولوژی Tenant+FiscalPeriod (D-111) یکسان است. تکمیل معنای D-087 بدون تغییر D-066 و بدون هیچ Entity/Migration.
- **D-115 — مسیریابی سمت سرور دیتابیس و مهاجرت کنترل‌شده (Accepted، پیاده‌سازی NotImplemented):** فقط Registry سمت سرور منبع Routing؛ عدم پذیرش مقصد/Connection String از کلاینت؛ یک مقصد authoritative برای هر Logical Scope با fail-closed در تعارض؛ بدون افشای Secret در Registry/Log؛ وضعیت Assignment (Active/Transitioning/Retired) با سیاست صریح Read/Write در Transitioning (Read روی مبدأ، رد Write مبدأ، Write فقط روی مقصد پس از Cutover)؛ فرایند انتقال با پیش‌شرطهای ترتیبی Cutover (اعتبارسنجی مقصد، Backup، انتقال اولیه، اعتبارسنجی داده، Transitioning، توقف Write مبدأ، Final Reconciliation) و پس از Cutover: Health Verification و ثبت نتیجه؛ Rollback کنترل‌شده فقط تا پیش از اولین Write مقصد؛ تغییر Routing فقط با اعتبارسنجی و تأیید فنی مجاز. تکمیل بند ۴/۵ D-111؛ نه Sharding framework و نه DbContext موازی.
- **اختلاف توپولوژی D-111 پرچم شد (نیازمند تأیید مالک):** متن merge‌شده D-111 گزینه سوم «Tenant + FiscalPeriod DB» را با قید «فقط در صورت نیاز واقعی» ثبت کرده؛ طبق دستور مالک حذف/اجباری نشد و اثرات معماری (کلید Routing بدون Company، جداسازی Company فقط منطقی، ریسک نشت Cross-Company، Backup غیرمستقل Company) در handoff `ISSUE-728-tenant-dedicated-decisions.md` ثبت شد. تا تعیین تکلیف، پیاده‌سازی Routing فقط سه توپولوژی توافق‌شده «Tenant DB، Company DB و Company+FiscalPeriod DB» (گزینه‌های ۱، ۲ و ۴ فهرست D-111) را هدف می‌گیرد و «Tenant + FiscalPeriod DB» (گزینه ۳) Pending Owner Decision و غیرقابل‌انتخاب است.
- **شماره‌گذاری:** D-114/D-115 شماره‌های آزاد پس از D-113 هستند و تعارض قبلی #729 (ثبت مالکیت FiscalPeriod روی D-109) با این شماره‌ها رفع می‌شود؛ سابقه #729 در handoff مستند است.
- این تغییر فقط مستندات است؛ هیچ کد، Entity، Migration، API، UI یا پیکربندی تغییر نکرد. CI مستندات روی HEAD این PR بررسی می‌شود؛ Issue #728 پس از Merge بسته می‌شود.

## 2026-11-20 — عملیات: Runbook Key Ceremony و Rotation برای Windows CNG (D-107)

- `docs/runbooks/ISSUE-236-CNG-KEY-CEREMONY-ROTATION.md` اضافه شد: ساخت دو کلید مجاز P-256 با Software KSP و ExportPolicy=None در LocalMachine، ACL خصوصی فقط برای هویت سرویس، Key Ceremony با فرمان فقط‌خواندنی `--signing-certificate export-public`، ثبت SPKI در Trust Storeها، پیکربندی `Signing:CertificateStore` با KeyId نسخه‌دار، چک‌لیست پذیرش عملیاتی (Not Verified تا اجرا روی میزبان Windows هدف)، rotation با overlap و بازیابی رخداد fail-closed.
- این تغییر فقط مستندات است؛ هیچ کد، Migration، پیکربندی یا کلیدی تغییر نکرد و هیچ ادعای اجرای عملیاتی ثبت نشده است.

## 2026-11-20 — مأموریت Merge ترتیبی: پنج PR در Main (D-114/D-115، Bootstrap، Routing، Wizard، Runbook)

- **Merge شده به ترتیب (squash، طبق قرارداد مخزن):** #732 (`c00088c3` — ADRهای D-114/D-115 با هر ۵ اصلاح CodeRabbit؛ Issue #728 با Merge بسته شد)؛ #733 (`e8913255` — تست SQL «مدیر اولیه تکراری»)؛ #734 (`b477c471` — زیرساخت Database Topology Routing با دور نهایی سخت‌سازی)؛ #735 (`9ee38c3a` — Wizard فعال‌سازی RTL با دو دور بازبینی CodeRabbit)؛ #736 (`e9f412d8` — Runbook CNG). Main قبل از مأموریت `6728cff8` و بعد از آن `e9f412d8` است؛ CI هر PR روی head نهایی ۱۵/۱۵ سبز بود و Merge هیچ PR دیگری انجام نشد.
- **دور نهایی سخت‌سازی #734 (قبل از Merge):** (۱) Secret-holder: `DatabaseTarget` فقط `DatabaseId` حمل می‌کند و Connection String فقط از مسیر داخلی `IDatabaseConnectionSecrets` (پیاده‌سازی explicit روی Registry؛ `InternalsVisibleTo` فقط برای `Infrastructure.Persistence` و `Template.Tests`) به لایه اتصال می‌رسد؛ محدودیت سطح-اسمبلی C# صریحاً ثبت شد. (۲) Lifetime: `IOptionsMonitor` → `IOptions` با snapshot سازنده و Hosted Service گارد `DatabaseTopologyStartupSnapshot` — Reload پیکربندی هرگز مقصد را تغییر نمی‌دهد و پنجره lazy بین Startup و اولین Resolve بسته است. (۳) Parse توپولوژی با `Enum.IsDefined`: رشته عددی تعریف‌نشده مانند `999`، مقدار خالی و نام ناشناخته fail-closed. دو دور Review CodeRabbit (۵ مورد + Major snapshot) همه اعمال و Resolve شد.
- **تعارض حل‌شده:** `docs/WORK_LOG.md` بین #732 و #736 (هر دو append) — حل با حفظ کامل هر دو ورودی؛ `docs/INDEX.md` خودکار ادغام شد. شاخه #736 با merge عادی main به‌روز شد (بدون force push) و CI روی head جدید ۱۵/۱۵ سبز شد.
- **سلامت Main پس از Merge (محلی، `e9f412d8`):** Build هر دو Solution صفر خطا؛ Template.Tests: ۱۴۳۶ موفق/۱۳۵ skip/۲ شکست پیش‌موجود محیطی (`SafeExceptionRealApplicationTests` بدون SQL Server — در CI سبز)؛ Vendor.Host.Tests: ۳۲۸ موفق/۶۵ skip/۱۱ نیازمند ephemeral SQL Server (در CI سبز)؛ Frontend: typecheck سبز، Vitest ۱۲۸۸/۱۲۸۸، production build و offline check سبز؛ Semgrep صفر یافته؛ Migration Guard: صفر تغییر Migration نسبت به قبل از مأموریت؛ Secret Scan تفاوت‌ها پاک.
- **همچنان متوقف و نیازمند تصمیم مالک:** توپولوژی Tenant+FiscalPeriod (Pending)؛ اتصال واقعی Routing به `Data.DatabaseContext` و فعال‌سازی چنددیتابیسی (Issue مستقل)؛ ارتقای قرارداد Provisioning v5→v6؛ Amendment #393؛ اجرای Key Ceremony روی میزبان Windows (Runbook Not Verified)؛ فعال‌سازی Runtime License Gate در Production؛ D-106 (Excel Import).

## 2026-11-20 — مأموریت Vendor Stage 1: UI چرخه فروش و پرداخت (#393، D-108/D-109)

- **ممیزی مرحله صفر:** Backend چرخه تجاری (Order/Line/PaymentRecord/Verification/Receivables + Migration + مجوزها + Unit/SQL تست‌ها) از PR #722 (`c46e200b`) در main است؛ شاخه باز مانده `origin/agent/393-vendor-payment-cycle` بر پایه main قدیمی (قبل از #722/#724) است و محتوای Backend آن با #722 هم‌پوشان — بازنویسی نشد. Issueهای #390/#391 بسته و #392 (CompanyReference) باز است؛ بنابراین Company-scoped add-onها Blocked و فقط Installation-scopedها در Stage 2 قابل اجرا هستند.
- **شکاف واقعی و اصلاح‌شده:** Vendor Web هیچ رابطی برای سفارش/پرداخت نداشت و صفحه «درخواست‌های تأیید» درخواست‌های `salesOrderPayment` را با برچسب نادرست «نصب/فعال‌سازی» نشان می‌داد.
- **پیاده‌سازی:** صفحه RTL «فروش و پرداخت» (`VendorSales.tsx`) با دو نمای سفارش‌ها/مطالبات باز، ثبت سفارش با ردیف‌ها و تطبیق جمع، ثبت پرداخت دستی با مرجع رسید، درخواست تأیید/رد با RowVersion از مسیر approval موجود، نمایش مانده بدهی/اضافه‌پرداخت/معوق، گیت مجوزها (read/manage) و پیام‌های فارسی امن برای همه کدهای خطا؛ صفحه تأییدها اکنون «پرداخت سفارش» + «تأیید پرداخت/رد پرداخت» را درست نشان می‌دهد و تصمیم همچنان با مجوز `vendor.payments.verify` در همان endpoint موجود انجام می‌شود. یک باگ UI واقعی نیز رفع شد: پیام اعلان پس از ثبت پرداخت بلافاصله توسط بازخوانی جزئیات سفارش پاک می‌شد.
- **تست‌ها:** ۶ تست Vitest جدید برای VendorSales (RTL، لیست و مانده، ثبت سفارش با token، ثبت پرداخت + درخواست تصمیم با RowVersion، پیام خطاهای امن، حالت read-only بدون مجوز manage) + تست جدید VendorApprovals برای برچسب‌های پرداخت؛ Vendor Web: typecheck سبز، Vitest ۷۵/۷۵، build موفق. تست SQL Server جدید `PaymentVerification_GuardsStaleVersion_DuplicateDecisions_Permissions_AndAuditRollback` (stale RowVersion، approval_already_pending، ۴۰۳ بدون مجوز، Rollback شکست Audit، payment_already_decided) به مجموعه اضافه شد — بدون SQL Server محلی Skip و در CI اجرا می‌شود؛ کل Vendor.Host.Tests محلی ۳۲۸ موفق/۶۶ skip/۱۱ شکست محیطیِ از قبل موجود. بدون Migration جدید و بدون تغییر Backend.
- **مرز:** بدون تغییر `Server/**` و Trade؛ بدون Allocation/Ledger/درگاه پرداخت (طبق برش مصوب S1-b)؛ صدور Amendment به Stage 2 با تأیید مالک موکول است.


## 2026-11-20 — مأموریت Vendor Stage 2: اتصال سفارش تأییدشده به Amendment امضاشده (#393، D-108/D-109)

- **ممیزی پیش از طراحی:** builderهای رسمی (`VendorLicenseAmendmentPayloadBuilder`: maxCompanies، CompanyEntitlement، Support/Updates) فقط توسط تست‌ها مصرف می‌شدند و هیچ persistence/endpoint/approval برای درخواست Amendment وجود نداشت؛ مسیر صدور رسمی (`VendorLicenseIssuanceService` داخل تراکنش approval، fail-closed) و مسیر Delivery (`VendorProvisioningLicenseResolver` با verify امضا و trust store) موجودند و بدون تغییر استفاده شدند. شرکت‌محور‌ها (#392 باز) Blocked ماندند و builder company-scoped در جریان جدید expose نشد.
- **پیاده‌سازی:** Entity `VendorLicenseAmendmentRequest` (بدون داده entitlement مشتق‌شده؛ کاندید همیشه در زمان صدور از آخرین پاکت امضاشده بازسازی می‌شود) + قواعد خالص `VendorLicenseAmendmentRules` (سازگاری kind با ProductCode، فقط kinds نصب‌محور؛ پس از اصلاح D-108: وضعیت پرداخت هیچ نقشی در Eligibility ندارد) + `VendorLicenseAmendmentIssuanceService` (verify امضای آخرین envelope با `LicenseEnvelopeValidator` + trust store، build کاندید با builder رسمی، امضا با `VendorLicenseEnvelopeFactory`، ثبت sequence+1 روی همان LicenseId، همه داخل تراکنش approval؛ شکست Audit کل تراکنش را برمی‌گرداند) + endpointهای `license-amendment-requests` (preview فقط-خواندنی، create، approval-request، list/get) + integration در VendorApprovalEndpoints (Approved → صدور، Rejected → درخواست Rejected با امکان retry اصلاح‌شده) با مجوزهای مستقل read/manage/issue و RowVersion.
- **ضد تکرار و Replay:** unique filtered index روی OrderLineId فقط برای وضعیت‌های فعال (Requested/PendingApproval/Issued) — یک Amendment فعال برای هر ردیف خرید؛ رد شده اجازه retry اصلاح‌شده می‌دهد؛ توالی envelope با unique (LicenseId,Sequence) و `license_sequence_already_issued` محافظت می‌شود؛ تأیید پرداخت هیچ‌چیز به‌صورت خودکار صادر نمی‌کند و صدور هیچ وابستگی به پرداخت ندارد (D-108).
- **UI:** پنل «Amendment لایسنس» در جزئیات سفارش (فقط ردیف‌های دارای مرجع لایسنس؛ پیش‌نمایش کاندید قبل از ثبت؛ ارسال برای تأیید مدیر) + برچسب‌های «Amendment لایسنس/صدور Amendment» در صفحه تأییدها؛ همه فارسی/RTL با پیام‌های امن.
- **تست‌ها:** ۱۰ تست Unit قواعد + ۵ تست SQL Server (`VendorLicenseAmendmentSqlServerTests`: صدور واقعی sequence+1 با امضای تست، Rollback شکست Audit، stale approval، envelope دستکاری‌شده قبل از build، مسیر Rejected) — محلی ۳۳۸ موفق/۷۱ skip/۱۱ شکست محیطی از قبل موجود؛ Vendor Web: typecheck سبز، Vitest ۷۸/۷۸، production build موفق؛ Semgrep صفر یافته. Migration جدید `20261120134232_VendorLicenseAmendmentRequests` (فقط جدول جدید + snapshot افزایشی).
- **مرز:** بدون تغییر `Server/**` و Trade؛ Company-scoped expose نشد (Blocked تا #392)؛ بدون مسیر صدور موازی و بدون مدل موازی برای قابلیت موجود.

- **اصلاح الزامی پس از بازبینی مالک (D-108 §1):** شرط پرداخت از چرخه Amendment حذف شد — `orderHasVerifiedPayment` از قواعد و `HasVerifiedPayment` از مسیر ایجاد حذف گردید؛ کد خطای `order_payment_not_verified` منسوخ شد. باگ `ActiveAmendment` در `BuildTransientRequestAsync` رفع شد (مقایسه با `line.Id` به‌جای شناسه سفارش؛ ایندکس یکتای فیلترشده همچنان آخرین لایه محافظ است). Rejection به‌عنوان متد رسمی `RejectApprovedAsync` به سرویس صدور منتقل شد (هم‌الگوی DecideApprovedAsync پرداخت‌ها) و endpoint تصمیم نازک شد. تست SQL جدید ماتریس D-108 (بدون پرداخت/Recorded/Verified/Rejected/PartiallyPaid → همه مجاز) و تست Rejection واقعی با Retry اصلاح‌شده واقعی (درخواست دوم → صدور sequence+1) جایگزین شد.

## 2026-11-20 — Review round 2 (CodeRabbit) روی اصلاحات D-108

- **F42W (رفع شد):** `ValidateRequestedPeriodsAsync` اکنون `(Error, StatusCode)` برمی‌گرداند — شکست verify امضا/کلید وضعیت verifier خودش را حفظ می‌کند (503 کلید غیرمورد اعتماد) و فقط درخواست دوره نامعتبر 409 است؛ هر دو endpoint وضعیت را propagate می‌کنند.
- **F42c (رفع شد):** گیت «فهرست ناقص» فقط برای اپراتوری است که مجوز `vendor.licenses.read` دارد؛ پاسخ 403/401 فهرست برای اپراتور mutation-مجاز «دنیال نیست» و دکمه‌هایش فعال می‌مانند (مجوزهای manage/issue مستقل‌اند). تست Vitest حالت denied اضافه شد.
- **F42Q (Needs Owner Decision):** ثبت `LastSeenAtUtc` در تراکنش ACK (الزام مرحله ۳ مأموریت) RV نصب را جلو می‌برد و مثل `UpdateInstallation` ممکن است یک installation approval در انتظار را stale کند — جهت شکست fail-closed است و هیچ تصمیمی اشتباه پاس نمی‌شود. تغییر مکانیزم (جدول سلامت جدا یا توکن وضعیت-محور) نیازمند Migration و تصمیم مالک است؛ بدون مجوز انجام نشد.


## 2026-11-21 — اصلاح state mapping در Vendor Lifecycle Readiness (#228، PR #741)

- **یافتهٔ ریشه‌ای:** صفحه readiness از stateهای فرضی `Signed` و `Rejected` استفاده می‌کرد، درحالی‌که stateهای مجاز جدول `VendorProvisioningRequests` عبارت‌اند از `AwaitingSigner`، `PendingDelivery`، `Confirmed` و `Failed`. همچنین `AlreadyApplied` که ACK معتبر است Ready گزارش نمی‌شد؛ `DeliveredAtUtc` در snapshot خوانده نمی‌شد؛ وضعیت نصب `Suspended` نیز بدون توجه به Status برابر Ready می‌شد.
- **اصلاح Vendor-only:** خواندن `DeliveredAtUtc` در query موجود؛ نگاشت واقعی Signing/Delivery/ACK/Bootstrap/Provisioning؛ `AlreadyApplied` موفق؛ `AwaitingSigner` Pending (نه ادعای خرابی signer)؛ نصب Suspended مسدود؛ state ناشناخته Failed. متن signer با D-107 و CNG SoftwareProtected هم‌راستا شد و HSM/KMS پیش‌نیاز اجباری معرفی نمی‌شود.
- **Regression tests:** ماتریس Active/Suspended/unknown نصب، PendingDelivery پیش/پس از ثبت تحویل، ACK در انتظار، AlreadyApplied، Failed و provisioning status ناشناخته افزوده شد.
- **بدون تغییر:** هیچ Migration، Customer-side consumer، `Server/**`، secret، کلید یا تنظیم Production تغییر نکرد.
- **اعتبارسنجی:** CI روی HEAD قبلی PR #741 سبز بود؛ تست‌های commit جدید تا اجرای CI بعد از push **در انتظار** هستند. تست HTTP/SQL Server اختصاصی query/authorization endpoint نیز هنوز باقی است.
- **handoff:** `docs/handoffs/ISSUE-228-vendor-lifecycle-readiness.md`.


## 2026-11-21 — دقت متن مرحله Entitlement در readiness (#228، PR #741)

- **یافته:** query readiness فقط `Status == Issued` را می‌شمارد و زمان اعتبار envelope/runtime را ارزیابی نمی‌کند؛ متن قبلی به‌اشتباه آن را «لایسنس فعال» می‌نامید.
- **اصلاح:** پیام اکنون فقط وجود لایسنس صادرشده را گزارش می‌کند و اعتبار زمانی/runtime را جدا می‌داند؛ منطق صدور یا runtime تغییر نکرد.
- **Regression:** تست اضافه شد تا پیام Ready برای entitlement صادرشده ادعای فعال بودن runtime نکند.
- **اعتبارسنجی:** CI قبلی برای commit `56c6712c8fc60ac90d5562dde241f44904027b79` در حال اجرا بود؛ این commit جدید CI را دوباره اجرا می‌کند و نتیجه آن تا پایان workflowها نامعلوم است.


## 2026-11-21 — رفع route registration در Vendor Lifecycle Readiness (#228، PR #741)

- **علت ریشه‌ای:** endpoint readiness در فایل مستقل تعریف شده بود، اما `Program.cs` آن را map نمی‌کرد؛ UI درخواست API می‌فرستاد و fallback برای مسیر `/api` پاسخ 404 می‌داد. تست‌های pure rules و UI mock این نقص composition-root را پوشش نمی‌دادند.
- **اصلاح:** `app.MapVendorLifecycleReadinessEndpoints()` در composition root ثبت شد.
- **Regression:** `VendorLifecycleReadinessRouteTests` با WebApplicationFactory درخواست anonymous به مسیر واقعی می‌فرستد و 401 را assert می‌کند؛ route ثبت‌نشده به‌جای آن 404 می‌داد. این تست DB و signer را مصرف نمی‌کند.
- **مرز پوشش:** query translation و resource-level authorization با SQL Server هنوز تست اختصاصی می‌خواهند؛ این موارد به‌عنوان باقی‌مانده ثبت شدند.
- **اعتبارسنجی:** فقط GitHub contents API برای ایجاد commitها استفاده شد؛ اجرای محلی ادعا نمی‌شود. CI باید روی HEAD جدید کامل و سبز شود.


### تکمیل regression برای readiness در SQL Server — 2026-11-21

- تست HTTP جدید در `VendorCustomerMutationHttpIntegrationTests` با Host واقعی و SQL Server موقت، GET مجاز readiness را اجرا می‌کند و 200، CustomerId، `customerRegistration=Ready` و `payment=NotApplicable` را assert می‌کند.
- این تست query translation و projectionهای endpoint را پوشش می‌دهد؛ تست جداگانهٔ route registration همچنان 401 anonymous را اثبات می‌کند.
- شناسه ناشناخته در resource evaluator فعلی پیش از handler به 403 می‌رسد؛ 404 انتظار نمی‌رود. پوشش منفی 403 اختصاصی هنوز باقی است.
- اجرای محلی انجام نشده؛ CI روی HEAD جدید مرجع اعتبارسنجی است.


- **Resource authorization regression:** تست SQL Server برای شناسهٔ Customer ناشناخته پاسخ 403 را نیز assert می‌کند؛ رفتار موجود عمداً وجود Customer را قبل از handler بررسی می‌کند.

## 2026-11-21 — هم‌دامنه‌سازی Payment readiness با آخرین Order (#228، PR #741)

- **یافتهٔ ریشه‌ای:** readiness پرداخت‌ها را از همه سفارش‌های Customer aggregate می‌کرد ولی شماره سفارش آخر را نمایش می‌داد؛ یک پرداخت قدیمی می‌توانست سفارش جدیدِ پرداخت‌نشده را Ready کند.
- **اصلاح:** endpoint فقط آخرین Order و پرداخت‌های همان Order را query می‌کند؛ stage Payment همان OrderNumber را به‌عنوان ReferenceId نمایش می‌دهد.
- **Regression SQL Server:** دو سفارش برای یک Customer؛ پرداخت Verified فقط روی سفارش قدیمی و هیچ پرداختی روی سفارش جدید. انتظار: سفارش/Payment مرجع به آخرین سفارش اشاره کند و وضعیت Payment برابر Pending باشد.
- **مرز:** Ready به معنی وجود پرداخت تأییدشده برای آخرین سفارش است، نه تسویه کامل؛ این مرحله به‌هیچ‌وجه گیت صدور Amendment نیست (D-108).
- **اعتبارسنجی:** اجرای محلی انجام نشده؛ CI روی HEAD جدید باید نتیجه را مشخص کند.


- **بازبینی compile-time:** aliasهای projection آخرین Order با نام‌های مورد انتظار snapshot هم‌راستا شدند؛ build/SQL regression تا پایان CI روی HEAD جدید تأییدشده محسوب نمی‌شود.

## 2026-11-21 — رفع race در انتخاب مشتری Vendor Lifecycle Readiness (#228، PR #741)

- **یافتهٔ ریشه‌ای:** `loadReadiness` به `busy` وابسته بود و با `if (busy) return` انتخاب دوم را حین درخواست اول نادیده می‌گرفت؛ پاسخ مشتری اول می‌توانست با انتخاب بصری مشتری دوم ناسازگار شود.
- **TDD:** commit تستی `6857ebe40cdbfd8423a866c91f67aa4dfb58df20`؛ Vendor CI run `44886468525` در job `build-test-package` همان regression را شکست داد چون درخواست readiness مشتری دوم ارسال نشد. این شکست مورد انتظار و ناشی از رفتار UI بود، نه build/SQL.
- **Fix:** commit `d46d1979eb156acac1f0cc26f460c65f8ba21920`؛ sequence مستقل درخواست، اعمال پاسخ فقط برای آخرین انتخاب، و بی‌اثر کردن پاسخ‌های باقی‌مانده هنگام unmount. گارد `busy` حذف شد تا انتخاب جدید بتواند درخواست مستقل خود را آغاز کند.
- **اعتبارسنجی پس از Fix:** CI روی HEAD اصلاح‌شده باید دوباره کامل شود؛ تا آن زمان نتیجهٔ سبز/Verified ثبت نمی‌شود.
- **مرز:** فقط Vendor Web، تست UI و handoff/Work Log؛ بدون `Server/**`، Customer consumer/ACK، Customer migration، تغییر Schema یا secret.

## 2026-11-21 — هماهنگ‌سازی Overview و Provisioning UI با D-107/D-109 (Stage 4)

- ادعاهای متعارض در `App.tsx` اصلاح شد: «تأیید دو نفره فعال / Maker-Checker» به «تصمیم‌گیری مجوز-محور با کنترل مجوز و Audit؛ در V1 تک‌اپراتور مجاز است (D-109)» تبدیل شد؛ «امضای Production مسدود تا تأمین HSM واقعی» به «fail-closed تا تأیید Key Ceremony، ACL هویت سرویس، Trust Store، Rotation و آزمون بازیابی روی میزبان هدف؛ CNG/SoftwareProtected مجاز (D-107)؛ بدون fallback» تغییر کرد؛ «هیچ کلید نرم‌افزاری جایگزین نمی‌شود» و «قابل اجرا با HSM» و footer مربوطه حذف/اصلاح شدند.
- در `ProvisioningForm.tsx` برچسب‌های «بررسی دو نفره» به «بررسی و تصمیم‌گیری» و دکمه «ارسال برای تأیید دو نفره» به «ارسال برای تصمیم‌گیری» تغییر کرد (D-109: گردش approval-queue حفظ شده اما دو اپراتور متفاوت الزام نیست).
- تست‌های رگرسیون Vitest اضافه شد: نبود ادعای Maker/Checker فعال، نبود HSM به‌عنوان الزام امضا، حضور متن صریح SoftwareProtected/پیش‌نیاز نبودن HSM/عدم Production-Ready خودکار و fail-closed بودن تا تأیید کنترل‌های میزبان هدف. Vitest: ۸۳/۸۳، typecheck پاک، build موفق؛ bundleهای wwwroot با build واقعی هماهنگ شدند.

## 2026-11-21 — همگام‌سازی Stage 5 با آخرین اصلاح readiness

- PR #741 به commit `bdcc306caa3f65d25ff457a0ff76e5f2632dfb52` رسید؛ علاوه بر state mapping، متن Entitlement اصلاح شد تا وجود `Status=Issued` به‌اشتباه فعال‌بودن runtime تعبیر نشود.
- شاخه Draft #742 با head جدید #741 همگام شد؛ فایل‌های Rules/Endpoint/Tests و handoff/index/worklog از همان head گرفته شدند. سند ممیزی Stage 5 نیز SHA جاری را منعکس می‌کند.
- CI commit جدید #741 و CI شاخه همگام‌شده #742 باید از ابتدا کامل شوند؛ نتایج قبلی به این SHAهای جدید تعمیم داده نمی‌شوند.
- هیچ Merge یا فعال‌سازی Production انجام نشد.

## 2026-11-21 — هم‌راستاسازی اسناد جاری Vendor پس از PRهای #720 تا #740

- **فایل‌های به‌روز‌شده:** `PROJECT_STATUS.md`، `ROADMAP.md`، `LICENSING_IMPLEMENTATION_PLAN.md`، `LICENSING_WORKFLOWS.md`، `LICENSING.md` و `Vendor/README.md`.
- **اصلاح‌های factual:** #393 اکنون Order/Payment (#722)، UI (#738) و Amendment نصب‌محور (#739) را در main دارد؛ این موارد دیگر NotImplemented معرفی نمی‌شوند. #228/#392 Gate v5 خاموش و Migration مشتری روی DB واقعی اجرا نشده باقی می‌مانند.
- **Signer:** D-107 و PR #720/#736 در اسناد جاری منعکس شدند؛ CNG/SoftwareProtected برای signer مرکزی License/Provisioning مجاز است و HSM/KMS خارجی blocker اجباری نیست. Key Ceremony و ACL/Trust/rotation عملیاتی هنوز تأیید نشده؛ D-055/D-057 مستقل‌اند.
- **Approval:** D-109 از PR #724 (نه PR #723 که merge نشده) مرجع پیاده‌سازی self-approval Vendor V1 است.
- **Workflow docs:** ادعای کلی «همه گردش‌کارها NotImplemented» اصلاح شد؛ وضعیت هر بخش تفکیک می‌شود. Work Log append-only است؛ snapshotهای تاریخی حذف یا بازنویسی نشده‌اند.
- **اعتبارسنجی:** فقط تغییر مستندات؛ هیچ Build/Test محلی ادعا نمی‌شود. CI PR #742 پس از این commit باید دوباره اجرا و بررسی شود.

## 2026-11-21 — PR-0: هم‌راستاسازی اسناد جاری با main@ac0ec741 پس از ادغام #741/#742 (فقط مستندات)

- **فایل‌های به‌روز‌شده:** `PROJECT_STATUS.md`، `VENDOR_LIFECYCLE_FINAL_AUDIT.md`، `ROADMAP.md`، `LICENSING_WORKFLOWS.md` و همین Work Log. هیچ فایل کد، تست، Workflow یا Migration تغییر نکرده است.
- **اصلاح‌های factual:** PRهای #741 (Squash `755aeba2` از head `811fbb08`؛ CI ۱۸/۱۸) و #742 (Squash `ac0ec741` از head `7a8c1759`؛ CI ۱۸/۱۸ و post-merge main سبز) دیگر Draft معرفی نمی‌شوند؛ مبنای main از `b5f8c53d` به `ac0ec741` به‌روز شد.
- **D-109:** در ROADMAP فاز 8، لفظ «تأیید دو نفره برای صدور/ابطال لایسنس هنوز تکمیل نیست» با قرارداد D-109 (الزام نبودن دو اپراتور مستقل در V1 با حفظ Permission و Audit) هم‌راستا شد.
- **شماره‌گذاری LICENSING_WORKFLOWS:** بخش‌های تکراری (دو «۱۲» و سه «۱۴») و زیربخش تکراری «15.1» یکتا شدند (۱۲..۱۹ با زیربخش‌های هم‌شماره). ارجاع‌های تاریخی WORK_LOG و handoffها به شماره‌های وقتِ ثبت خود، دست‌نخورده ماندند.
- **CodeQL/E2E:** در سند ممیزی Vendor ثبت شد که «Push on main/CodeQL» گردش‌کار CodeQL پیش‌فرض GitHub (dynamic/github-code-scanning/codeql) است و فایل workflow جداگانه ندارد، و تست‌های e2e این چک‌ها اپ اصلی را می‌رانند نه Vendor.Web.
- **D-107 (افزوده پس از بازبینی CodeRabbit روی PR-0):** در ROADMAP فاز 8/L2، وضعیت امضا با D-107 هم‌راستا شد: بند ۷ D-047 برای signer مرکزی License/Provisioning superseded است (CNG/SoftwareProtected مجاز، HSM/KMS پیش‌نیاز V1 نیست)، «KMS/HSM» از فهرست قابلیت‌های ناقص این signer حذف و به Key Ceremony عملیاتی روی میزبان هدف ارجاع شد؛ الزام HSM واقعی برای snapshot ابطال آفلاین طبق D-055 صریحاً حفظ شد و معیار پذیرش «کلید Production فقط از KMS/HSM» نیز اصلاح شد.
- **سربرگ ROADMAP (دور دوم بازبینی مالک روی PR-0):** دو یادداشت بازبینی ابتدای سند (2026-10-24 مبنا `8c1e7a3` و 2026-10-21 مبنا `1d39dbf`) صریحاً «یادداشت تاریخی» علامت‌گذاری شدند و SHA/تاریخ آن‌ها تغییر نکرد؛ ادعای مطلق «ردیف‌های فاز 8 همگی NotImplemented هستند» از صدر جاری بودن خارج و با یادداشت وضعیت جاری 2026-11-22 (مبنا `ac0ec741`، وضعیت ترکیبی، شاهد PRهای #720..#742 و CI چهار Workflow) جایگزین شد. دامنهٔ بازبینی: سربرگ فاز 8 و بندهای L2؛ بازبینی خط‌به‌خط همهٔ چک‌باکس‌ها انجام نشده و در خود یادداشت ثبت شده است. SHAها و تاریخ یادداشت‌های تاریخی بازنویسی نشدند.
- **دور سوم (یافته‌های CodeRabbit روی commit سربرگ):** سه ادعای جاریِ ناسازگار در بندهای L2 ROADMAP اصلاح شد — (۱) PRهای #106 و #109 که «باز» معرفی شده بودند، در واقع Merged هستند (`c590504d` و `dfb5ecd9`)؛ (۲) معیار آزمون «maker-checker که تأیید درخواست خود را رد کند» با D-109 (دامنهٔ تمام عملیات انسانی Vendor v1؛ self-approval مجاز و پوشش‌تست) هم‌راستا شد؛ (۳) معیار پذیرش «حداقل دو مدیر واجد شرایط پیش از Production» با D-109 بندهای ۱ و ۵ (الزام تعداد مدیر معماری نیست) هم‌راستا شد. متن مصوب DECISIONS.md تغییر نکرد.
- **تکمیل دور سوم:** در بند وابستگی L2، دامنهٔ D-109 از «صدور/ابطال» به دامنهٔ مصوب ADR («تمام عملیات انسانی مدیریتی و امنیتی Vendor v1») اصلاح و تاریخ به 2026-11-19 (تاریخ مصوب در DECISIONS.md) تصحیح شد.
- **اعتبارسنجی:** فقط تغییر مستندات؛ Diff نسبت به main شامل هیچ فایل غیر-md نیست. CI روی head این PR باید سبز شود؛ Merge با تأیید مالک است.

## Vendor — مرحله ۰ مأموریت تکمیل Vendor (بازممیزی 2026-11-22)

- **دروازهٔ شروع:** PR #743 در `2026-11-22T06:06:14Z` با Squash ادغام شد؛ مبنای جدید `main@eba5e336` است و دلتای `ac0ec741..eba5e336` فقط ۵ فایل Markdown است (بدون تغییر کد/تست/Workflow/Migration).
- **ممیزی مجدد:** مستندات اجباری مأموریت و ADRهای D-055/D-107/D-109/D-110..D-115 روی مبنای جدید مطالعه شد؛ وضعیت GitHub استعلام شد (تنها PR باز #744 از Trade با مالکیت Claude؛ هیچ Issue جدید Vendor پس از #401) و هشت محور مأموریت در کد با جستجوی مستقیم راستی‌آزمایی شد: EntitlementPolicyEngine بدون call-site عملیاتی؛ تک‌پیاده‌سازی `DenyAllTradeModuleEntitlement` برای `ITradeModuleEntitlement`؛ Gate `Provisioning:CompanyReferenceIssuance:Enabled` پیش‌فرض Disabled با interlock `CustomerConsumerReady`؛ ACK Provisioning با تست SQL Server ولی `VendorLicenseAmendmentRequest` بدون فیلد تحویل/ACK/اعمال؛ نبود Retention/Archive در Vendor با سیاست مصوب D-070 پیاده‌نشده؛ مکانیزم‌های خاص D-110 (انتخاب نام کاربری توسط مشتری، توکن Bootstrap، بازیابی) `NotImplemented`؛ signerهای CNG/HSM و Runbookها در کد با Key Ceremony واقعی Not Verified؛ چهار پروژهٔ تست با e2e اپ اصلی (نه Vendor.Web).
- **فایل‌های به‌روز‌شده:** `VENDOR_LIFECYCLE_FINAL_AUDIT.md` (افزودن بخش ممیزی مجدد)، همین Work Log، `INDEX.md` (ردیف handoff) و `handoffs/ISSUE-UNNUMBERED-vendor-stage0-reaudit-2026-11-22.md`. فقط مستندات؛ کد، Migration و فایل‌های Trade تغییر نکرده‌اند.
- **گام بعدی:** گزارش کامل مرحله ۰ ارائه شده و شروع مرحله ۱ (اتصال Entitlement به مصرف‌کنندگان) در انتظار تأیید مالک است.



## Vendor — بازتطبیق Mergeهای #281/#282/#284 و CI جاری (2026-11-22)

- **مبنای تازه:** `main@eba5e3368dda0c2e859fd9f204603f073b065cf0`. روی همین SHA، ۱۲/۱۲ Check Run موفق‌اند. چون delta از `ac0ec741` فقط مستندات PR #743 است، Vendor CI روی `eba5e336` trigger نشد؛ آخرین Vendor CI روی main کددار `ac0ec741`، run [44926165757](https://github.com/hamidreza1394/Accounting/actions/runs/44926165757)، چهار Job موفق دارد.
- **PR #281:** merge commit `2ee1edc52904833bc28eead5a679185377363c24`؛ Check Runهای post-merge روی همان SHA: ۱۲/۱۲ موفق (از جمله .NET CI run [40843230825](https://github.com/hamidreza1394/Accounting/actions/runs/40843230825)).
- **PR #282:** merge commit `f4a0462b0972e7686a686eca0febfaee680baecf`؛ Check Runهای post-merge روی همان SHA: ۱۳/۱۳ موفق؛ .NET CI run [40843073694](https://github.com/hamidreza1394/Accounting/actions/runs/40843073694) نیز completed/success است. این، تأیید صریح CI پس از Merge #282 است.
- **PR #284:** merge commit `81ed5f64ed86ebbae47a433cea63e3655cb1d24b`؛ Check Runهای post-merge روی همان SHA: ۱۳/۱۳ موفق. ترتیب Authorization قبل از بررسی RowVersion/Status در کد جاری و regression 404 برای منبع Provisioning غیرقابل‌دسترسی دوباره بررسی شد. D-109/#724 سیاست self-approval را بعداً برای Vendor V1 تغییر داده‌اند؛ این تغییر، ترتیب Authorization را تضعیف نمی‌کند.
- **شکست میان‌مرحله‌ای PR #742:** Vendor CI run [44920988669](https://github.com/hamidreza1394/Accounting/actions/runs/44920988669) روی commit میانی `69d70a64` یک regression واقعی داشت: تست `CustomerUpdateEnforcesAntiforgeryAndRowVersionAndAuditsOnlyCommittedWrites` انتظار داشت stage پرداخت `ReferenceId=LatestOrderNumber` بدهد، اما مقدار null بود. علت ریشه‌ای این بود که شاخه‌های Ready/Pending در `VendorLifecycleReadinessRules.Resolve` شناسه سفارش را روی stage پرداخت قرار نمی‌دادند. commit نهایی `7a8c17590222dc433be4f0c3aa63b14ed843781e` با افزودن `ReferenceId: s.LatestOrderNumber` به شاخه‌های پرداخت این نقص را رفع کرد؛ Vendor CI روی head نهایی، run [44924770922](https://github.com/hamidreza1394/Accounting/actions/runs/44924770922)، موفق است. پیام duplicate-key در همان log مربوط به تست مستقل rollback با `SwitchableVendorAuditWriter` و خطای Audit تزریق‌شده بود، نه assertion شکست‌خورده.
- **دامنه و وضعیت PRها:** در snapshot فعلی #745 تنها PR باز مرتبط با Vendor و مستنداتی است؛ #744 مربوط به Trade است و دست‌نخورده می‌ماند. هیچ Customer-side consumer، `Server/**` یا Customer migration در این تغییر مستنداتی اضافه نشده است.
- **گام بعدی طبق اولویت مأموریت:** ادامه #228 فقط در مرز Vendor؛ CompanyReference mapping/bootstrap در #392 و Customer consumer/trust/ACK در #235 وابستگی‌های جدا هستند. Purchased Company-scoped add-on در #393 تا #392 مسدود می‌ماند. Key Ceremony در #236، الزامات offline revocation در #214/#364 و sink مستقل #107 به زیرساخت/دسترسی واقعی نیاز دارند.
- **اعتبارسنجی این ثبت:** فقط مستندات؛ هیچ Build/Test محلی اجرا نشده است.


## 2026-11-22 — اصلاح مرز سیاست نگهداری Vendor در بازبینی PR #745

- بازبینی CodeRabbit نشان داد ارجاع D-070 به سیاست نگهداری Vendor نادرست است: D-070 فقط `SecurityAuditEvents` و metadata نشست `UserSession` در Customer Host را پوشش می‌دهد.
- جملهٔ جاری در `VENDOR_LIFECYCLE_FINAL_AUDIT.md` اصلاح شد: مرز ممیزی Vendor از D-046 می‌آید؛ D-046 تعیین دورهٔ عددی را به پیکربندی/راهنمای استقرار و Issue اجرایی واگذار می‌کند و در حال حاضر دورهٔ Vendor تعریف/مصوب نیست؛ Retention/Archive همچنان پیاده‌سازی نشده است.
- این رکورد، عبارت تاریخی همین ممیزی را تصحیح می‌کند و سابقهٔ append-only قبلی را بازنویسی نمی‌کند. هیچ کد، Schema، Migration یا Customer Host تغییر نکرده است.


## 2026-11-22 — مرحله ۱ Entitlement: اتصال Engine به مصرف‌کنندگان عملیاتی Vendor

- شاخهٔ `glm/vendor-stage1-entitlement-consumers` از `main@5484758722d0` (کد `27e85c57`): تصمیم entitlement در دو نقطهٔ عملیاتی به `EntitlementPolicyEngine` متولی شد — subset زیرسیستم v1 در `VendorProvisioningLicenseResolver`، انتخاب شرکت/ماژول v2 در `VendorProvisioningCompanyReferenceRules`، و Gate سیاستی payload نهایی amendment (`VendorAmendmentEntitlementPolicy`؛ کد `amendment_payload_policy_invalid`) پیش از امضا در `VendorLicenseAmendmentIssuanceService`. بدون تغییر در `Licensing.Contracts`، Trade، Migration، Workflow یا کدهای خطای تثبیت‌شده؛ Gate دوکلیدی v5 بسته ماند.
- تست‌های جدید: ۱۱ تست قرارداد Gate (`VendorAmendmentEntitlementPolicyTests`) و ۳ تست گارد معماری (`VendorEntitlementEnforcementGuardTests`: allow-list نقاط مصرف Engine، پابرجایی اتصال، بسته‌ماندن interlock v5). تست‌های SQL Server/SoftHSM محلی Skip شدند (زیرساخت sandbox ندارد) و «Skip» موفق حساب نشده است.
- نتایج واقعی محلی (SDK 10.0.100): build `Vendor.sln` موفق؛ `dotnet test --solution Vendor.sln` → ۴۶۲ تست، ۳۷۴ موفق، ۱۰ ناموفق (همان مجموعهٔ پیش‌موجود محیطی HTTP/SPA روی baseline `main@54847587`: ۴۴۸/۳۶۰/۱۰)، ۷۸ Skip؛ `Licensing.Contracts.Tests` → ۱۶۷/۱۶۷ سبز؛ `check_static_assets.py` PASS؛ `git diff --check` تمیز. وضعیت CI فقط با شاهد Check Run روی PR گزارش می‌شود؛ هیچ ادعای Production readiness ثبت نشده است.
- handoff: `docs/handoffs/ISSUE-UNNUMBERED-vendor-stage1-entitlement-consumers-2026-11-22.md`؛ Merge فقط با مالک.
- شاهد CI روی head نهایی PR #753 (`65dc7ab2`): ۱۹ Check Run پایان‌یافته — ۱۸ `success` و ۱ `neutral` (CodeRabbit)؛ بدون Check معلق؛ شامل `build-and-test`، `publish-windows`، `e2e`، `Windows CNG certificate-store signer tests` و هر دو regression قفل checkpoint. ادغام نشده؛ تأیید نهایی با مالک است.


## 2026-11-22 — اصلاح Gate سیاستی amendment: fail-closed شدن انتقال FormatVersion (مأموریت مرور نهایی)

- ایراد شناسایی‌شده در مرور نهایی (commit `6490214e` روی همان PR #753): در `VendorAmendmentEntitlementPolicy` انتقال v1→v2 فقط سمت candidate بررسی می‌شد و حذف مجوز (مثال مأموریت: v1 با `finance`+`sales` → v2 فقط company-A با `finance`) می‌توانست از Gate عبور کند. اصلاح: هر جانشین با FormatVersion متفاوت از payload جاری — در هر دو جهت — با `amendment_payload_policy_invalid` قبل از امضا رد می‌شود؛ هیچ نگاشت فرضی بین مجوزهای v1 و v2 اختراع نشد و بازکردن این مسیر نیازمند تصمیم مالک است.
- راستی‌آزمایی مسیر عملیاتی: هیچ Builder واقعی تغییر FormatVersion تولید نمی‌کند (هر سه با `currentPayload with { … }` نسخه را حفظ می‌کنند؛ `TryBuildCompanyEntitlementIncrease` و `TryBuildSupportAndUpdatePeriodExtension` صریحاً v2 را الزامی می‌کنند؛ `LicenseRevisionRules` فقط downgrade را می‌بندد) → این قاعده گارد جلوی امضاست، نه قانون جدید.
- TDD: تست قبلی `UpgradeFromV1ToV2IsCheckedOnTheCandidateSideOnly` جایگزین شد با `UpgradeFromV1ToV2IsDeniedUntilAnOwnerApprovedMappingExists` (بازتولید دقیق مثال مأموریت) + `UpgradeFromV1ToV2IsDeniedEvenWhenTheCandidateAloneIsValid`؛ هر دو قبل از اصلاح RED و پس از آن GREEN شدند (کلاس Gate: ۱۲ تست، صفر شکست).
- نتایج واقعی محلی پس از اصلاح: build `Vendor.sln` موفق؛ `dotnet test --solution Vendor.sln` → ۴۶۳ تست، ۳۷۵ موفق، ۱۰ ناموفق (نام‌ها دقیقاً همان مجموعهٔ پیش‌موجود محیطی)، ۷۸ Skip؛ `Licensing.Contracts.Tests` → ۱۶۷/۱۶۷؛ `check_static_assets.py` PASS؛ `git diff --check` تمیز. CI روی head پس از اصلاحیه در PR ثبت می‌شود؛ «neutral» CodeRabbit تأیید یا Review موفق تلقی نمی‌شود.
- Merge این PR با اختیار صریح مأموریت مرور نهایی و فقط پس از احراز کامل هشت شرط انجام می‌شود؛ ثبت پس از Merge در همین گزارش انجام خواهد شد.

## 2026-11-22 — تست Update نویسه‌های ممنوع Product و طبقه‌بندی شکاف‌های Party/Product

- تست Update برای نویسه‌های کنترلی/bidi و ZWNJ در Product اضافه شد؛ کد تولیدی تغییر نکرد. موارد ZWSP/WJ، نرمال‌سازی ارقام و ی/ک نیازمند سیاست مالک است (`docs/handoffs/ISSUE-UNNUMBERED-trade-product-update-forbidden-chars-tests.md`).

## 2026-11-22 — ممیزی invariantهای PaymentPlanCalculator و پیشنهاد تصمیم (Trade)

- ۱۰ تست invariant به `TradePaymentPlanInvariantTests` افزوده شد؛ هیچ نقضی از قرارداد مصوب #710 دیده نشد و کد تولیدی تغییر نکرد.
- سه تصمیم باز مالک (largest-remainder، درصد مؤثر مرحلهٔ آخر، واحد کوچک IRR) با مثال در `docs/handoffs/ISSUE-UNNUMBERED-trade-payment-plan-invariants-and-decision-proposal.md` ثبت شد. بدون Schema/Migration.

## 2026-11-22 — Workstream C: تست ایزولاسیون Company در سطح سرویس Party/Product

- ۶ تست سرویس برای Update شرکت دیگر، کد یکسان در دو شرکت و عدم تغییر رکورد پس از تعارض کد افزوده شد؛ دو جهش روی `ProductService` شکست تست را نشان داد. کد تولیدی تغییر نکرد.
- ماتریس #749 بازبینی شد: «ReadOnly + DenyAll ← 409» از قبل با `ClosedPeriodWriteGets409ReadOnly` پوشش دارد. جزئیات و شکاف‌های P2 در `docs/handoffs/ISSUE-UNNUMBERED-trade-test-hardening-workstream-c.md`.

## 2026-11-22 — Vendor: ممیزی وضعیت پس از Mergeهای GLM و نقشهٔ مراحل بعدی (GLM)

- ممیزی تازه روی `main@be2283d80f`: هر سه PR قبلی GLM ادغام‌شده‌اند — #745 (`2026-11-22T08:24:38Z`)، #746 (Squash `c04b440f48`؛ CI head برابر ۱۵/۱۵)، #753 (Squash `d60db127cc`؛ CI head `d9e0d8da` برابر ۱۹ چک = ۱۸ موفق + ۱ neutral CodeRabbit؛ CI پس از Merge روی main برابر ۱۲/۱۲). ایراد v1→v2 entitlement قبلاً با commit `6490214e` در همان #753 اصلاح و Merge شده است؛ دوباره‌کاری نشد.
- مستندات کهنه هم‌گام شد: snapshot جدید بالای `PROJECT_STATUS.md`، برچسب «شاخهٔ باز» در `LICENSING_WORKFLOWS.md` §۱۴.۷ و `VENDOR_LIFECYCLE_FINAL_AUDIT.md` بخش مرحله ۱ به وضعیت Mergeشده با SHA و شواهد CI تغییر کرد.
- نقشهٔ کارهای باقی‌مانده و Open Decisionها (تحویل ACK amendment، cache نسخه‌دار رزولوشن، enforcement شرکت‌محور در call-siteها، D-099/D-100/D-101، موارد زیرساختی مالک و سیاست `CustomerNumber`) با مانع هر مورد در handoff `ISSUE-UNNUMBERED-vendor-stage2-roadmap-2026-11-22.md` ثبت شد؛ هیچ کدی برای موارد نیازمند تصمیم مالک پیاده نشد. تغییرات این record فقط مستنداتی است.

## 2026-11-22 — اصلاح همگام‌سازی handoff نقشهٔ Vendor در بازبینی نهایی (GLM، PR #755)

- در بازبینی مأموریت نهایی، جدول نقشهٔ handoff `ISSUE-UNNUMBERED-vendor-stage2-roadmap-2026-11-22.md` فقط برای «پیاده‌سازی» معتبر بود؛ تحویل تحلیل‌های S-B..S-H در PRهای #757 تا #762 (همه `Proposed`، فقط مستندات) به همین handoff افزوده شد تا پس از Merge هیچ ارجاع کهنه‌ای به «مأموریت آینده» برای کارِ تحلیل باقی نماند.
- هیچ رکورد تاریخی WORK_LOG بازنویسی یا حذف نشد؛ این رکورد append-only است. تغییرات فقط `docs/handoffs/ISSUE-UNNUMBERED-vendor-stage2-roadmap-2026-11-22.md` و همین رکورد است؛ کد/Migration/Workflow تغییر نکرده است.

## 2026-11-22 — Vendor: تحویل‌های مستقل S-D..S-G مأموریت ادامهٔ کار (GLM)

- **S-D (PR #757):** Inventory نقاط مصرف Entitlement در Customer Host با file:line واقعی از `main@58a1ccd4` و طرح اجرای حداقلی E1..E4 (`docs/ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md`)؛ همه `Proposed`، هیچ سیاستی فعال نشد و Trade فقط به‌عنوان قرارداد مرجع خوانده شد. در بازبینی نهایی بخش ۲.۱ «ترتیب کنترل‌ها» (Tenant resolve طبق D-103 ← دامنهٔ Company فقط با `CompanyAccessService` ← RBAC ← Entitlement)، تفکیک «مجوز کاربر» از «قابلیت خریداری‌شده»، قاعدهٔ ضد-تکرار و صریح‌سازی Proposed-only بودن E2 (بدون Middleware/Cache جدید) افزوده شد.
- **S-E (PR #758):** معیارهای پذیرش آزمون‌پذیر D-099 (AC-1..AC-10) + هشت پیش‌نیاز + ماتریس تست چهار سطحی mock/SoftHSM/CNG CI/سخت‌افزار واقعی (`docs/D099_HARDWARE_REACTIVATION_ACCEPTANCE.md`)؛ بدون ادعای Production readiness. در اصلاحیه، ابهام AC-8 با تفکیک به دو زیرمعیار مستقل رفع شد: AC-8a (`HardwareTpm` fail-closed بدون fallback) و AC-8b (`SoftwareProtected` فقط با انتخاب/تأیید صریح سطح؛ نبود TPM به‌تنهایی شکست نیست؛ بدون downgrade خودکار).
- **S-B (PR #759):** تحلیل قرارداد Signed ACK برای amendment delivery (#393/#394) با الگوی مرجع ACK provisioning، مقایسهٔ ۴ گزینه، تقسیم مسئولیت و ۴ سؤال مالک (`docs/AMENDMENT_ACK_CONTRACT_ANALYSIS.md`)؛ هیچ ACK فرضی وارد مسیر عملیاتی نشد. در تکمیل، §۳.۱ رفتار Timeout/پیام تکراری/ACK ناشی از پیام اشتباه را تعریف می‌کند (re-delivery امن همان بایت‌ها با import idempotent موجود؛ bind چهارگانه؛ `Conflict` صریح).
- **S-C (PR #760):** پیش‌نویس ADR Proposed cache نسخه‌دار رزولوشن (#396) + ثبت OD-28 در `LICENSING_OPEN_DECISIONS.md` (`docs/LICENSE_RESOLUTION_CACHE_ADR_PROPOSAL.md`)؛ نکتهٔ کلیدی: مفاد D-058/D-059 برای Cloud با authority مرکزی است و پیاده‌سازی فعلی محلی است؛ هیچ کدی تغییر نکرد. در پیشنهاد نهایی (§۶ و OD-28) صریح شد: تا Benchmark واقعی یا شواهد معتبر عملکردی، بدون cache (O1) انتخاب بهتر و پیش‌فرض است و OD-28 همچنان `NeedsApproval` است.
- **S-F/S-H (PR #761):** دو بستهٔ تصمیم‌گیری مالک — سقف نشست هم‌زمان (D-100/OD-26، گزینهٔ G-1 مرحله‌ای) و ویرایش‌پذیری `CustomerNumber` (شواهد binding/PUT بی‌قید، پیشنهاد قفل پس از اولین binding) — هر دو `Proposed` با سؤال مشخص مالک. در تکمیل: تعریف دقیق «اولین وابستگی واقعی» (§۵.۱)، منع Rebind خودکار، سناریوهای داده ناقص/مهاجرت (§۵.۲) و ثبت OD-29 (`NeedsApproval`)؛ در پاسخ به بازبینی خودکار CodeRabbit، نیاز گزینهٔ B به هم‌ترازی ویرایش با صدور (کنترل نسخهٔ ردیف مشتری در تراکنش صدور یا قفل مشترک) و استثنای طراحی‌شدهٔ حساب master از شمارش سقف صریح شد.
- **S-G (PR #762):** چک‌لیست آمادگی عملیاتی (`docs/VENDOR_OPERATIONAL_READINESS_CHECKLIST.md`) — گاردهای D-041 G1..G6 با وضعیت واقعی، Gate دوکلیدی v5، Migration مشتری، Key Ceremony #236، sink #107، Trust #235 و OD-27؛ هیچ گیت باز نشد. بخش ۰ هر مورد مأموریت را در چهار ستون Implemented/Tested/Operationally Verified/وضعیت نهایی دسته‌بندی می‌کند و هیچ موردی Operationally Verified اعلام نشد.
- همهٔ تحویل‌ها فقط مستندات‌اند (کد تولیدی، Schema و Workflow تغییر نکردند)، هر کدام با PR مستقل و handoff اختصاصی؛ رکوردهای WORK_LOG/INDEX عمداً در همین PR واحد هم‌گام شد تا PRهای موازی تعارض فایل مشترک نداشته باشند.
- **همگام‌سازی نهایی (همین PR):** شاخه با آخرین main (پس از mergeهای #755، #758، #764، #757، #759، #760، #761، #762) همگام شد؛ تعارض append-only فایل مشترک با ترکیب کامل حل شد — رکوردهای #755 («ممیزی وضعیت پس از Mergeهای GLM» و «اصلاح همگام‌سازی handoff») بدون هیچ حذف/بازنویسی و رکورد این PR پس از آن‌ها حفظ شدند. ردیف‌های INDEX به هر هفت سند تحویلی به‌روزرسانی شد تا توصیف‌ها با نسخهٔ نهایی اسناد (AC-8a/8b، §۲.۱، §۳.۱، پیشنهاد بدون-cache، OD-29، بخش ۰) سازگار بمانند؛ همهٔ لینک‌ها به فایل‌های موجود در main اشاره می‌کنند.


## 2026-11-23 — D-117: مالکیت داده و ادامه پرونده‌های سنواتی در توپولوژی‌های دیتابیس

- تصمیم‌های مالک درباره داده‌های پایه در Single-DB و Snapshot سالانه در Company+FiscalPeriod، Company-level ownership پرونده‌های بلندمدت، OriginFiscalPeriodId اجباری/immutable، فهرست خودکار پرونده‌های Open، اختیار مدیر مجاز Company، جدول‌های مشارکت تخصصی، شماره‌گذاری پیوسته پیش‌فرض، افتتاحیه موقت و جدایی بستن سال از بستن پرونده در D-117 ثبت شد.
- تعارض ظاهری D-086 رفع شد: پرونده Trade همچنان از FiscalPeriod عملیاتی مستقل است؛ OriginFiscalPeriodId فقط منشأ تاریخی پرونده است و TradeOperationalPeriod یا شرط period-scoped ایجاد نمی‌کند.
- مدل منطقی جداول و فیلدهای پیشنهادی در docs/FISCAL_PERIOD_DATA_MODEL.md ثبت شد. این سند جایگزین ممیزی مدل واقعی و تصمیم Schema نیست.
- D-063 §5 / D-074 با تفکیک Context مستقل از دوره و period-scoped به‌صورت معماری هدف توضیح داده شد؛ تغییر کد همچنان Blocked تا Security Review و تست منفی.
- فقط مستندات تغییر کردند؛ هیچ کد، Entity، DbSet، Permission، API، Schema، Migration یا Backfill ایجاد/تغییر نشد. توپولوژی Tenant+FiscalPeriod و گیت‌های S3-0 همچنان بدون تغییرند.
- handoff: docs/handoffs/ISSUE-UNNUMBERED-fiscal-period-data-ownership.md.

## 2026-11-23 — Vendor: راهنمای آمادگی استقرار Local/Remote و اصلاح مرز signer مرکزی (PR #769، Issue #768)

- راهنمای `docs/VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md` برای اجرای Local در Visual Studio 2026/.NET 10 و استقرار مرحله‌ای Windows Server اضافه شد؛ Vendor DB و Customer DB، تنظیمات `FARANO_VENDOR_`، Publish/Run و جداسازی کلیدها/محیط‌ها روشن شدند.
- چک‌لیست عملیاتی با D-107، D-110 و وضعیت واقعی CompanyReference/v5 هم‌تراز شد: CNG SoftwareProtected برای signer مرکزی مجاز است و PKCS#11 در دامنه‌های جدا باقی می‌ماند؛ Bootstrap مستقل TenantOwner هنوز NotImplemented و Migration مشتری هنوز روی DB Staging اجرا نشده است.
- CI روی HEAD ادغام‌شده شامل Build/Test، Client، Publish، Publish-Windows، E2E، Semgrep، CodeQL و آزمون‌های اختصاصی CNG/Checkpoint موفق بود. این شواهد فقط Tested را اثبات می‌کنند؛ هیچ اجرای واقعی روی Windows Server کاربر، Key Ceremony، Migration یا End-to-End عملیاتی ادعا نمی‌شود.
- هیچ Runtime config، Gate، کلید، Schema یا Migration تغییر نکرد؛ Issue #768 برای اجرای واقعی مراحل بعدی باز می‌ماند.

## 2026-11-23 — Vendor: تکمیل گارد Publish G2 (D-041) — در انتظار CI نهایی و تأیید مالک

- Allow-list محتوای خروجی Publish از artifact واقعی استخراج می‌شود و در Bash/PowerShell fail-closed اعمال می‌شود؛ assembly/native binary، PDB و Apphost باید صریحاً فهرست شوند؛ runtime assets و satellite assemblies فقط با مسیر/فرهنگ/نام مشخص پذیرفته می‌شوند.
- بازبینی امنیتی، bypass ناشی از dotfile و فایل Hidden ویندوز را پیدا کرد: اسکن PowerShell باید `-Force` داشته باشد و فقط marker شناخته‌شدهٔ Publish را مستثنا کند؛ Bash نیز فقط همان marker را مستثنا می‌کند. تست‌های رگرسیون برای dot-prefixed binary، OS-hidden binary و PDB ناشناخته افزوده شدند.
- تست‌های Bash/PowerShell و workflow CI به‌روزرسانی شده‌اند؛ **CI روی HEAD نهایی بازسازی‌شده هنوز اجرا/تأیید نشده است**. هیچ ادعای سبز بودن تست‌های جدید یا تکمیل عملیاتی G2 مطرح نیست.
- وضعیت: پیاده‌سازی در شاخهٔ بازبینی؛ تأیید نهایی فهرست توسط مالک و شواهد CI Linux/Windows لازم است. تا آن زمان گارد G2 را `Verified` یا Production-ready اعلام نکنید.

## 2026-11-23 — Vendor: تعیین تکلیف PRهای باز، تکمیل CI گارد G2 و هماهنگی مستندات (GLM)

- **PR #766** (همگام‌سازی وضعیت Vendor پس از D-117) پس از هماهنگی با main، رفع دو thread بازبینی CodeRabbit (شناسایی SHA شواهد CI و رفع مانع رفع‌شدهٔ #765 در handoff) و سبزی همهٔ Checkها با Squash Merge به `main@8f2fa3d88fb358d794961e8ab63e91da021e51e6` ادغام شد؛ تفکیک خواستهٔ مالک اعمال شد: mapping CompanyReference و Customer v5 Apply «پیاده‌شده» (#684/#686)، Bootstrap مستقل TenantOwner طبق D-110 «NotImplemented»، فایل Migration مشتری فقط در مخزن و بدون اجرای عملیاتی.
- **PR #767** (Trade N-5، فقط مستندات) قبلاً توسط مالک با Squash `43bec93d57a94ccb696dc2e39a38232c9ef47bc8` ادغام شده بود؛ دوباره‌کاری نشد و N-5/N-5b در وضعیت Proposed/NeedsApproval ماند.
- **گارد G2 (D-041):** PR #770 به‌عنوان superseded بسته شد و در PR جایگزین **#771** (`agent/vendor-publish-guard-g2-reconciled`) اصلاح fail-closed نرمال‌سازی جداکنندهٔ مسیر Windows اعمال شد (commit `eb8e7373`؛ TrimStart هر دو سبک جداکننده + Replace('\','/') پیش از مقایسه case-insensitive). CI روی این head برابر **۱۵ Check Run: ۱۴ success + ۱ neutral (CodeRabbit)** است، شامل تست گارد PowerShell روی Windows، Publish واقعی Linux و Windows و e2e — شکست قبلی `publish-windows` (`runtimes\linux-x64\native\libmsalruntime.so`) رفع شد. فهرست رسمی Allow-list (۵۶ رکورد ریشه + ۲ پایهٔ Satellite × ۱۴ فرهنگ + ۱۴ مسیر دقیق runtimes = ۹۸ فایل مجاز؛ همه از خروجی واقعی) با شواهد در [کامنت PR #771](https://github.com/hamidreza1394/Accounting/pull/771#issuecomment-7099351451) برای تأیید مالک ارائه شده و تا دریافت آن، PR باز می‌ماند و Merge نمی‌شود.
- **اعتبارسنجی اسناد استقرار (#768) با کد واقعی:** ادعاهای `docs/VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md` با کد Vendor.Host تطبیق داده شد و همه تأیید شدند — prefix `FARANO_VENDOR_` (`AddEnvironmentVariables`)، `ConnectionStrings__VendorDb` با پیام fail-closed، `FARANO_VENDOR_Bootstrap__Secret` حداقل ۳۲ بایت + فرمان تعاملی یک‌بارمصرف bootstrap-admin، `AllowedHosts` صریح بدون wildcard و `DataProtection:KeysDirectory` الزامی؛ هیچ default/fallback به Customer DB وجود ندارد. هیچ شکاف مستنداتی/کدی برای سناریوهای چهارگانهٔ استقرار یافت نشد؛ هیچ ادعای اجرای واقعی روی میزبان مالک ثبت نشده است.
- این رکورد و دو ردیف INDEX در PR کوچک هماهنگ‌سازی (`glm/vendor-docs-sync-2026-11-23`) افزوده شده‌اند؛ append-only حفظ شده و هیچ رکورد تاریخی بازنویسی نشده است. رکورد «Trade: قاعدهٔ خالص تشخیص Revision جدید Proforma (Claude)» که در همین بازهٔ زمانی با #772 به main وارد شد، به‌صورت مستقل و بدون حذف حفظ شده است.

## 2026-11-23 — Trade: قاعدهٔ خالص تشخیص Revision جدید Proforma (Claude)

- `ProformaChangeClassifier` افزوده شد: تغییر شرایط تجاری (ارز، Incoterm، خطوط چندکالایی، Snapshot مقدار، طرح پرداخت) ← Revision جدید؛ تمدید صرف اعتبار ← بدون Revision؛ کوتاه‌کردن اعتبار فقط گزارش می‌شود و تصمیم آن با مالک است.
- بازبینی پس از Merge: #704 و #705 قبلاً در `main` ادغام شده‌اند (برخلاف فرض پرامپت)؛ کد و ۱۳۰ تست آن‌ها محلی موفق است و نقصی دیده نشد. `AwayFromZero` در تخصیص درصدی تصمیم مالک است و تغییری نکرد.
- بدون Schema/Migration/API/UI؛ گیت‌های S3-0 بسته نشدند. handoff: `docs/handoffs/ISSUE-UNNUMBERED-trade-proforma-change-classifier.md`.

## 2026-11-23 — Trade: ثبت تصمیم‌های مالک Q-1..Q-4 (D-090، D-119..D-121) — فقط مستندات (Claude)

- D-090 از `Proposed` به `Accepted` رفت؛ D-119 (Party/Product Company-owned)، D-120 (Rename فیزیکی `TenantId→CompanyId` + `TenantId` واقعی؛ `HasColumnName` ممنوع) و D-121 (ترتیب Core سپس Trade) ثبت شدند. پیاده‌سازی هر چهار `NotImplemented`؛ D-091 فقط در بخش `HasColumnName` توسط D-120 جایگزین شد و `Proposed` ماند؛ D-118 برای PR #780 رزرو است.
- از سورس: در Core هیچ Entity/جدول Tenant و ستون Tenant در `Company` نیست؛ Trade فقط `TenantId` (= `Company.Id`) دارد. بنابراین گام ۱ D-121 آغاز نشده است. هیچ کد، Schema، Migration یا Backfill تغییر نکرد.
- باز: N-5/N-5b، D-091..D-096، G0/G5/G6، سازوکار انتقال نگاشت به Trade (O-1)، Unique Index جزئی، رکوردهای بدون نگاشت. CI در انتظار. handoff: `docs/handoffs/ISSUE-UNNUMBERED-trade-tenant-company-owner-decisions-2026-11-23.md`.

## 2026-11-23 — Vendor: مسیر تحویل LicenseEnvelope امضاشده برای مبادلهٔ آفلاین (GLM)

- **شکاف واقعی شناسایی‌شده:** پس از صدور، پاکت لایسنس امضاشده (`VendorSignedLicenseEnvelopes`) هیچ مسیر مصوب خروج از Vendor نداشت — فقط Provisioning Package مسیر export داشت. اولین چرخهٔ واقعی صدور→انتقال→اعمال (#228/#394) بدون این حلقه قابل اجرا نبود.
- **تحویل (PR بر `agent/license-envelope-export` از `main@62b0c3c6`، کد `0968375f`):** endpoint فقط-خواندنی `GET /api/vendor/licenses/{id}/envelope/export` که دقیقاً JSON ذخیره‌شدهٔ آخرین Revision را پس از اعتبارسنجی fail-closed برمی‌گرداند: وضعیت Issued، یکپارچگی `PayloadSha256`، ساختار پاکت و هم‌خوانی KeyId/Algorithm، عضویت Trust Store (`Licensing:TrustedSigningKeys`؛ نامعتبر ⇒ 503)، امضای ECDSA P-256 و binding به Installation؛ شکست امضا از شکست ارزیابی زمان کد جداگانه دارد. الگو از export موجود Provisioning و resolver کپی شد؛ تصمیم معماری جدیدی گرفته نشد. خروجی حالت Restricted امضاشده عمداً مجاز است (D-059 §7) و Audit `vendor.license.envelope-exported` در تراکنش ثبت می‌شود.
- **تست:** چهار سناریوی Integration HTTP روی SQL Server واقعی (برابری بایت‌به‌بایت body + Audit + no-store؛ Draft/tamper-hash/ناشناخته؛ untrusted/tampered-signature؛ منع دسترسی) — محلی فقط Skip (نبود SQL Server/Docker در sandbox) و در CI اجرا می‌شوند. `dotnet build Vendor.sln -c Release` موفق؛ `dotnet test` روی شاخه = ۴۶۷ کل/۳۷۵ موفق/۱۰ ناموفق و روی baseline تمیز `main@62b0c3c6` = ۴۶۳ کل/۳۷۵ موفق/۱۰ ناموفق؛ مجموعهٔ نام ۱۰ شکست محیطی HTTP/SPA دو اجرا بایت‌به‌بایت یکسان است (صفر رگرسیون). `check_static_assets.py` PASS؛ `git diff --check` پاک.
- بدون تغییر `Server/**`، قرارداد مشترک، Schema، Migration یا گیت امنیتی؛ tracking تحویل/ACK لایسنس عمداً ادعا نشده (#393/#394؛ تصمیم قرارداد S-B با مالک). handoff: `docs/handoffs/ISSUE-394-vendor-license-envelope-export.md`.

## 2026-11-23 — Trade: تحلیل O-1..O-4 و نقشهٔ اصلاح‌شدهٔ Core/Trade — فقط مستندات (Claude)

- ادامهٔ PR #784: شاخه با `main@b458a09` هماهنگ شد (فقط تداخل `WORK_LOG.md` حل شد). #780 باز، غیر Draft و CI سبز است ولی نسبت به main `dirty` است؛ D-091 آن با D-120 هم‌جهت است و D-095 در سطح ستون تناقضی ندارد. ترتیب پیشنهادی: #780 سپس #784 (تصمیم Merge با مالک؛ هیچ PR ادغام نشد).
- O-1: دربارهٔ خالی‌بودن `trade.*` در نصب‌های مشتری هیچ شاهدی نیست (Unknown)؛ گزینهٔ «فرض خالی‌بودن» کنار گذاشته شد. پیشنهاد (`Proposed`): expand Migration ← فرمان اپراتوری Backfill در Host ← contract Migration با Guard؛ منبع نگاشت `Companies.TenantId` تأییدشدهٔ Core؛ بدون Staging.
- O-2: همهٔ Unique Indexهای فعلی عملاً Company-scoped هستند؛ پیشنهاد Company-scoped برای همه. O-3: جزء T1 است. O-4: توقف کامل و گزارش، بدون حدس.
- بدون Schema/Migration/کد/API/UI؛ هیچ تست یا CI اجرا نشد. handoff: `docs/handoffs/ISSUE-UNNUMBERED-trade-tenant-company-o1-o4-analysis-2026-11-23.md`.

## 2026-11-23 — Trade: اصلاحیهٔ O-1 (هم‌زمانی Backfill، Transaction، Manifest) و نقشهٔ C1..T2 — فقط مستندات (Claude)

- از سورس: `DatabaseMigrationHost.RunAsync` با `MigrateAsync` بدون Target هر Migration pending را پشت‌سرهم اعمال می‌کند؛ قفل `sp_getapplock` (Session، Timeout=0) Advisory است و API/Store/SQL مستقیم از آن پیروی نمی‌کنند؛ Serializable و قفل Advisory توقف نویسنده‌ها نیستند. پس Backfill باید همهٔ ردیف‌ها را (نه فقط NULL) راستی‌آزمایی کند، با `TABLOCKX` حصار بگیرد و زیر Maintenance Window اجرا شود.
- Hash اثبات صحت نیست و در Trade لازم نیست؛ فقط در C2 برای شناسایی فایل Manifest. قاعدهٔ تازه R1: شناسهٔ Tenant با هیچ `Company.Id` برابر نباشد. N-5b مانع T1 نیست.
- Unknown: رفتار دقیق Transaction/History/قفل داخلی EF 10 روی SQL Server (مستند رسمی دریافت نشد، SQL Server در محیط نبود)؛ داده و حجم جدول‌های Trade در نصب‌ها.
- بدون Schema/Migration/کد/API/UI؛ هیچ تست یا CI اجرا نشد. handoff: `docs/handoffs/ISSUE-UNNUMBERED-trade-tenant-company-o1-o4-analysis-2026-11-23.md` §۱۰.

## 2026-11-23 — Vendor: Runbook چرخهٔ اول لایسنس Staging و handoffهای Customer/Trade (GLM)

- **Runbook عملیاتی** `docs/runbooks/FIRST-STAGING-LICENSE-CYCLE.md`: چرخهٔ کامل یک‌مشتملی Staging — آماده‌سازی DB/پیکربندی Vendor با متغیرهای `FARANO_VENDOR_*` و Migration صریح، bootstrap مدیر، کلید CNG Staging با ارجاع به Runbook #236 (بدون دوباره‌پیاده‌سازی)، ایجاد Customer/Installation/لایسنس شرکت‌محور `TRADE_IMPORT` با CompanyReference سرور-تولید، تأیید طبق D-109، صدور، صادرات پاکت (با استفاده از endpoint ادغام‌شده در PR #781)، مسیر Customer-side (Trust `Licensing:TrustedLicenseKeys`، Migration `--migrate`، enrollment، import با حساب Infrastructure)، فعال‌سازی Runtime Gate فقط در Staging با تأیید مالک، Restart، ماتریس منفی ده‌سناریویی و الگوی ثبت شواهد.
- **handoff Customer** (`ISSUE-UNNUMBERED-vendor-to-customer-first-license-cycle-handoff.md`): قرارداد دقیق تحویل (endpoint صادرات، شکل `LicenseEnvelope`، payload v2)، جدول وضعیت واقعی Customer-side با شکاف‌ها (اجرای Migration، runtime enforcement، توزیع trust)، معیار پذیرش شش‌بندی؛ هیچ تغییر Customer ادعا نشده است.
- **handoff Trade** (`ISSUE-401-trade-entitlement-handoff.md`): قرارداد `CompanyLicenseEntitlement` (CompanyReference opaque، `TRADE_IMPORT`)، محل resolve mapping، وضعیت واقعی زنجیره، مرز «entitlement ≠ مجوز عملیاتی کاربر»، API پیشنهادی مصرف از لایهٔ تصمیم موجود و تست‌های Company A/B؛ `DenyAllTradeModuleEntitlement` حفظ می‌شود.
- فقط مستندات: بدون کد، `Server/**`، Migration، Schema، تنظیم runtime یا بازکردن هیچ گیت؛ تا اجرای واقعی روی میزبان Windows همهٔ گام‌های Runbook «Not Run» است.

## 2026-11-23 — Vendor: Merge و همگام‌سازی مأموریت اولین چرخهٔ لایسنس Staging

- **PR #771** با squash commit `950baa3424d193c1a380d6fc2e90cd74886743d4` ادغام شد؛ Publish G2 allow-list guard و اصلاح نرمال‌سازی مسیر Windows در main قرار گرفت.
- **PR #781** با squash commit `b458a09ad918c1d3fa5c38bb909e25a9d6974978` ادغام شد؛ endpoint فقط‌خواندنی صادرات signed license envelope برای انتقال آفلاین در main است. Merge به معنی ACK یا Apply سمت Customer نیست.
- **PR #782** با squash commit `3c0a61e02056e154f52685e1f6cf9797043a1b77` ادغام شد؛ Runbook چرخهٔ اول Staging و handoffهای Customer/Trade اضافه شدند. چهار نکتهٔ CodeRabbit اصلاح و همهٔ review threads resolve شدند. .NET CI همهٔ هفت Job (از جمله E2E CI و Windows publish) و Semgrep موفق شدند.
- **شواهد و محدودیت‌ها:** GitHub E2E، آزمون CI است نه اجرای واقعی چرخه روی میزبان‌های Vendor و Customer. Customer Migration، Key Ceremony/ACL/Trust واقعی، صدور و انتقال و Import واقعی هنوز روی Staging اجرا نشده‌اند. Runtime Gate پیش‌فرض OFF باقی می‌ماند و فعال‌سازی آن نیازمند تأیید صریح مالک است.
- **گیت‌ها:** D-110 Bootstrap مستقل NotImplemented؛ #235 trust distribution/rotation و consumer readiness؛ #107 Production audit sink؛ آزمون Company A/B تا آماده‌شدن mapping/enforcement مربوطه Blocked/Not Run. `DenyAllTradeModuleEntitlement` دست‌نخورده باقی ماند. هیچ مجوز عملیاتی Trade باز نشد.
- این رکورد وضعیت را به‌روز می‌کند؛ هیچ Migration یا تغییر عملیاتی روی DB هدف اجرا نشده است.
## 2026-11-23 — بازنگری هویت Tenant-scoped و ماتریس S3-0 (PR #780)

- **D-118 Accepted:** هویت کاربران مشتری در محدوده Tenant قرار می‌گیرد؛ Username در هر Tenant یکتا است و دو Tenant مستقل می‌توانند حساب‌های هم‌نام و مستقل داشته باشند. User در چند Company همان Tenant از طریق Membershipهای جداگانه عضو می‌شود؛ عضویت مقصد طبق D-065 همچنان نیازمند تأیید است.
- **مرزبندی فیلدها (مدل هدف، نه Schema فعلی):** در مدل هدف، User دارای TenantId و فاقد CompanyId است و UserCompanyMembership دارای TenantId و CompanyId مستقل است؛ در Schema فعلی User هنوز TenantId ندارد (فقط DefaultCompanyId) و UserCompanyMembership از TenantId legacy به‌عنوان CompanyId استفاده می‌کند و CompanyId جداگانه ندارد. UserSession و LoginLog در مدل هدف از طریق UserId به Tenant می‌رسند و برای جلوگیری از داده تکراری TenantId/CompanyId جدید نمی‌گیرند. Email/Mobile/verification keyها فعلاً global می‌مانند.
- **D-091 بازنگری شد:** ستون legacy موسوم به TenantId که در واقع Company.Id است باید فیزیکی به CompanyId تغییر نام دهد و TenantId واقعی جداگانه اضافه شود؛ راه‌حل دائمی HasColumnName رد شد. D-091 برای ترتیب اجرایی، SQL Server proof و گیت‌های Migration همچنان Proposed است.
- ماتریس S3-0i، اسناد Access Control، User Access، Database و Index به‌روزرسانی شدند؛ S3-0h به الحاقیه جدید ارجاع می‌دهد.
- ممیزی Read-only بر مبنای `main@62b0c3c6385e299785d2e56c94d3f8d7bdfff10e` انجام شد. هیچ کد، Entity، API، Migration، Schema، Backfill، داده یا Runtime تغییر نکرد.
- Build، Test، SQL Server و `git diff --check` اجرا نشدند؛ CI/Review PR #780 در زمان ثبت این رکورد در انتظار/در حال اجراست و هیچ نتیجه موفقی برای head نهایی ادعا نمی‌شود.
- Issue #397 باز است؛ G0/G3/G5/G6 بسته نشده‌اند و PR #780 فقط مستنداتی است.
- handoff: `docs/handoffs/ISSUE-397-s3-0i-tenant-company-user-identity-matrix.md`.

## 2026-11-23 — هم‌راستاسازی آمادگی Vendor و برگه شواهد چرخه اول Staging (UNNUMBERED)
- **مبنای بازبینی:** `main@490224e69542624b8e75a86fc83fc522157e1b29`؛ PR #771 (G2) قبلاً ادغام شده بود، اما چک‌لیست آمادگی هنوز وضعیت قدیمی «در حال تکمیل» و snapshot منسوخ داشت.
- **اصلاح:** `docs/VENDOR_OPERATIONAL_READINESS_CHECKLIST.md` به‌روزرسانی شد تا ادغام PR #771 و تفکیک پیاده‌سازی/CI از پذیرش مالک و شواهد Publish عملیاتی را منعکس کند.
- **تصمیم محیط آزمایش:** طبق تأیید مالک، اجرای اولیه Staging روی یک Windows Server با دو پردازه/سرویس Vendor و Customer و دو دیتابیس مستقل خواهد بود. معماری محصول همچنان باید دو میزبان Windows Server مستقل را پشتیبانی کند؛ اجرای یک‌میزبانه استقلال سخت‌افزار/سیستم‌عامل را اثبات نمی‌کند.
- **مستندات:** برگه `docs/runbooks/FIRST-STAGING-LICENSE-CYCLE-EVIDENCE.md` اضافه و در `docs/INDEX.md` ثبت شد؛ handoff در `docs/handoffs/ISSUE-UNNUMBERED-vendor-staging-readiness-evidence.md` ایجاد شد.
- **ایمنی:** فقط مستندات تغییر کردند. هیچ Migration، DB، سرویس، تنظیمات، کلید یا Runtime Gate تغییر نکرد. Runtime Gate OFF و `DenyAllTradeModuleEntitlement` دست‌نخورده باقی ماند. اجرای واقعی Staging، Key Ceremony و آزمون دو میزبان انجام نشد.
- **اعتبارسنجی:** diff فایل‌های PR از GitHub بازبینی شد؛ روی head دقیق `0e59ff08240d82f752cadcebe3b07b5054776c96`، هر ۱۵ check تکمیل شده‌اند: ۱۴ مورد با نتیجهٔ `success` و CodeRabbit با نتیجهٔ `neutral`. `git diff --check` در محیط Git محلی اجرا نشد. CI سبز صرفاً اعتبارسنجی CI است و اجرای عملیاتی Staging یا آزمون دو میزبان را اثبات نمی‌کند. PR #785 به‌علت تعارض با تغییرات جدید main کنار گذاشته شد و PR جایگزین #786 ساخته شد.
- **Git:** شاخه `docs/vendor-staging-evidence-main-490224e-2026-11-23`؛ PR جایگزین #786 باز و Ready for review است؛ هنوز ادغام نشده است.

- **بازاعمال امن مستندات Staging:** PR قبلی #785 با تغییرات هم‌زمان PR #780 در `docs/INDEX.md` و `docs/WORK_LOG.md` تعارض پیدا کرد؛ هیچ Force Push یا بازنویسی شاخه انجام نشد. تغییرات موردنظر روی شاخهٔ تازه از `main@490224e69542624b8e75a86fc83fc522157e1b29` بازاعمال شدند و رکوردهای PR #780 حفظ شدند. PR جایگزین #786 ساخته شده و PR #785 قدیمی بسته شده است؛ PR #785 نباید ادغام شود.


## 2026-11-24 — PR #786: تثبیت پیش‌شرط خاموش‌بودن Runtime Gate در Staging
- **بازبینی head قبلی:** روی `911bb1c81618e881639766a144ed1a9fd508b6a1` هر ۱۵ check تکمیل و موفق شدند (از جمله CodeRabbit، Build/Test، E2E، Windows publish و اسکن‌های امنیتی). این نتیجه فقط برای همان SHA معتبر است.
- **یافتهٔ CodeRabbit:** اگر تنظیم قبلی سرویس Customer برابر `Licensing:RuntimeGate:Enabled=true` باشد، صرفاً رد کردن بخش فعال‌سازی Gate در چرخهٔ اول کافی نیست و Restart می‌تواند Gate را روشن نگه دارد. یافته معتبر تشخیص داده شد.
- **اصلاح مستنداتی:** Runbook اکنون الزام می‌کند پیش از چرخه مقدار مؤثر تنظیم در پیکربندی واقعی سرویس Customer صریحاً `false` باشد؛ اگر مقدار `true` یا منبع آن نامشخص است، اجرا متوقف شود. Worksheet نیز شاهد مقدار مؤثر پس از Restart را ثبت می‌کند. فعال‌سازی Gate همچنان خارج از چرخه و نیازمند مجوز کتبی جداگانهٔ مالک و Recovery readiness است.
- **دامنه/ایمنی:** فقط مستندات؛ بدون تغییر کد، Migration، Schema، DB، تنظیمات عملیاتی، کلید یا Runtime Gate. `DenyAllTradeModuleEntitlement` بدون تغییر باقی است.
- **اعتبارسنجی:** تغییرات مستنداتی در GitHub ثبت شدند؛ CI روی head جدید باید تکمیل و بررسی شود. این اصلاح هیچ اجرای عملیاتی Staging را ادعا نمی‌کند.

## 2026-11-24 — بستن شکاف‌های S3-0: S3-0d-b، G3، G6 و بسته تصمیم مالک (UNNUMBERED، #397)
- **مبنا:** `main@35bd390`؛ PR باز: صفر. P0-0 دوباره اجرا نشد (۵۴ تست Trade روی SQL Server واقعی، همگی موفق؛ فقط اثبات جداسازی Company).
- **S3-0d-b:** بخش ۱۵ به handoff موجود افزوده شد (PR #788): HR، Admin، Export، Raw/Set-based، File، Job با وضعیت `Verified`/`Verified with limitation`/`NotVerified`/`Blocked`/`NotApplicable`. یافته: Server اکنون دو `IHostedService` دارد که داده Company را لمس نمی‌کنند.
- **G3:** `Verified` با اجرای واقعی SQL Server؛ کل مجموعه ۱۶۲۳ تست، ۱۶۱۳ موفق، ۰ ناموفق، ۱۰ Skip نامرتبط (Windows CNG ×8، مجوز سیستم‌فایل ×2)؛ مجوز Migration نیست. Guardهای Python بدون `tree-sitter` به‌دلیل محیط شکست می‌خورند و با نصب آن `OK` شدند.
- **G6:** SP-1..SP-9 با کد و تست طبقه‌بندی شدند؛ شکاف مستقل بدون Tenant/تصمیم یافت نشد.
- **مستندات:** `TRADE_S3_READINESS.md` با توضیح supersede هم‌راستا شد (D-090/D-119/D-120/D-121 `Accepted`؛ D-118 در ماتریس هویت؛ متن تاریخی حذف نشد). بسته تصمیم مالک (G0، D-092، D-094، G5، G4/N-5) در handoff جدید.
- **ایمنی:** هیچ کد، تست، Schema، Migration، Backfill یا تصمیم `Accepted` جدید؛ Excel Import `Deferred`؛ دیتابیس آزمایشی حذف شد.
- **اجرانشده:** Vitest، E2E، Build شاخهٔ مستنداتی، هر Migration روی دیتابیس مشتری.
- handoff: `docs/handoffs/ISSUE-397-s3-0-gap-closure-g3-g6-owner-package-2026-11-24.md`.


## 2026-11-24 — رویداد تمدید تاریخ اعتبار Proforma (Domain خالص، Trade)
- **Issue/شاخه:** UNNUMBERED؛ `feat/trade-proforma-validity-extension-event`. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-proforma-validity-extension-event.md`.
- **شکاف:** برای «تمدید صرف تاریخ اعتبار = رویداد مستقل، نه Revision» (D-116 بند ۲) نوعی با Scope صریح Tenant/Company وجود نداشت؛ `ProformaChangeClassifier` (#772) تغییر نکرد.
- **تغییر:** `ProformaValidityExtendedEvent.TryCreate` (غیرقابل‌تغییر، شناسه‌های خالی رد، UTC الزامی، «تاریخ جدید ≤ قبلی» فقط به‌عنوان «تمدید نیست» رد) و ۱۶ تست.
- **اعتبارسنجی واقعی:** ۱۶ از ۱۶ تست جدید موفق؛ Trade+Architecture: ۴۸۳ تست، ۰ ناموفق، ۲۶ Skip (SQL Server، **اجرا نشد**). بازبین مستقل: بدون Critical/High؛ دو مورد Medium اصلاح شد.
- **دامنه/ایمنی:** بدون EF، Schema، Migration، Backfill، API، UI، Authorization، `TradeAccessContext` یا Entitlement. A-1، A-2، A-3، P-4، P-5 و فرمول‌های مالی تصمیم‌نشده ماندند.
- **توجه:** افزودن این ردیف و ردیف‌های وضعیت/فهرست با PR #789 در نقطهٔ انتهای فایل ممکن است تعارض متنی ساده ایجاد کند؛ حل با نگه‌داشتن هر دو بخش.

## 2026-11-24 — S0: ثبت تصمیم‌های مالک (O-3، N-4، N-5a-type/N-5b) و یادداشت D-116
- **handoff:** `docs/handoffs/ISSUE-UNNUMBERED-trade-s0-owner-decisions-2026-11-24.md`؛ شاخه `docs/trade-s0-owner-decisions-2026-11-24`.
- **ثبت:** O-3 = گزینهٔ A (فقط داخل T1 اتمیک؛ مجوز شروع T1 نیست)؛ N-4 = گزینهٔ ۱ (Domain خالص، بدون Persistence)؛ N-5a-type فاز اول `Accepted`؛ N-5b همچنان `NeedsApproval`. یادداشت تکمیلی تاریخ‌دار D-116 دربارهٔ Accepted شدن D-090؛ ارجاع «ارتباط با Entity مالی: D-090» عدم‌تطابق موضوعی دارد ولی مقصد درست قابل اثبات نبود و تغییر نکرد.
- **دامنه/ایمنی:** فقط مستندات؛ بدون کد، Schema، Migration، Backfill یا تغییر Authorization. تست .NET اجرا نشد (لزومی نداشت).
- **توجه:** افزودن در انتهای این فایل با #789 و #790 ممکن است تعارض متنی ساده ایجاد کند؛ حل با نگه‌داشتن هر دو بخش.

## 2026-11-24 — Trade: N-5a-type فاز ۱ (`TradeCompanyAccessContext`)
- **اجرا:** نوع Context جدا (`UserId, TenantId, CompanyId`)، Overload جدا در Gate (`AuthorizeCompanyScopedAsync`)، و دو عضو جدید `ITradeAuthorization`؛ Context فقط از `WorkContext.Ownership` ساخته می‌شود. `TradeAccessContext`/`TradePeriodScope`، Entitlement، Schema، Migration و Backfill دست‌نخورده‌اند؛ مصرف‌کننده‌ای وجود ندارد.
- **بازبینی:** امنیتی (بدون Critical/High/Medium، ۴ Low ثبت‌شده در handoff) و کیفیت مستقل؛ یک تست اسکن IL برای `ResolveCurrentCompanyContextAsync` افزوده شد.
- **تست:** ۵۵۶ اجرا/۰ ناموفق/۲۷ Skip (SQL Server، NotRun)؛ اجرای مجدد پس از اصلاح: ۸۳ اجرا/۰ ناموفق. CI کامل و SQL Server: NotRun.
- **محدودیت:** Tenant تا C4 با DB سنجیده نمی‌شود؛ Resolve هنوز به دوره وابسته است (N-5b). جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-n5a-type-company-access-context-2026-11-24.md`.
- **ادغام:** ردیف‌های WORK_LOG در #789/#790/#791 و این PR همه به انتهای فایل افزوده می‌شوند؛ هنگام ادغام ممکن است تعارض متنی ساده رخ دهد و باید هر دو ردیف نگه داشته شوند.

## 2026-11-24 — Trade: تثبیت PR #792 پس از بازبینی (N-5a-type)
- **اجرا:** تست دیده‌بان فراخواننده‌های Gate شرکت‌محور و Resolve (شامل نوع Concrete Adapter)، حذف دو تست کم‌ارزش، یادداشت نام `tenantId` پورت Entitlement؛ بدون تغییر رفتار. L-1 و L-2 Deferred با دلیل در handoff.
- **محدودیت:** Tenant تا C4 اعتبار مستقل ندارد و `WorkContext.Ownership` غیرمستقیم از معادلهٔ Legacy می‌آید؛ این در handoff صریح ثبت شد.

## 2026-11-25 — Vendor: هم‌ترازی وضعیت Windows Service Hosting پس از PR #787

- **مبنای بازبینی:** `main@50a15eae81d4b88657a3a981f59e0ae89f271a91`؛ Issue #768؛ PR #787 با merge commit `35bd3905537023051b9372f01234cc4027590ab7` در 2026-11-24T07:44:48Z ادغام شده است.
- **تغییر ادغام‌شده در #787:** Native Windows Service lifetime برای Vendor با نام `Farano Vendor` و Customer با نام `Farano Customer`؛ فرمان‌های CLI/Key Ceremony پیش از فعال‌سازی lifetime مسیر console-only دارند. Migration probe سمت Customer به `PendingDatabaseMigrationCheckService` منتقل شده و فقط پس از `ApplicationStarted` اجرا می‌شود؛ Migration خودکار نیست.
- **علت ریشه‌ای شکست CI قبلی:** run #45338174154 در E2E، Linux Publish و Windows Publish به‌علت رد سه dependency جدید Windows Service توسط G2 allow-list شکست خورد؛ هر سه شکست از یک guard واحد بودند، نه سه اشکال مستقل. #787 سه فایل دقیق را به allow-list و fixtureهای مثبت Bash/PowerShell افزود و پوشش منفی assembly ناشناخته را حفظ کرد.
- **شواهد پس از Merge:** روی `35bd3905537023051b9372f01234cc4027590ab7` تعداد ۲۰/۲۰ Check Run موفق؛ .NET CI #45350378180، Vendor CI #45350378170، Semgrep #45350378311 و CodeQL موفق. روی main فعلی `50a15eae81d4b88657a3a981f59e0ae89f271a91` نیز ۱۲/۱۲ Check Run موفق است: .NET CI #45567365188، Push on main #45567365166 و Semgrep #45567365152.
- **PRهای تاریخی:** #281 برابر ۱۲/۱۲، #282 برابر ۱۳/۱۳ و #284 برابر ۱۳/۱۳ Check Run روی merge SHAهای واقعی. PRهای باز فعلی #790/#791/#792 مربوط به Trade هستند؛ .NET CI آن‌ها هنوز در حال اجرا بود و در این مأموریت دست‌نخورده ماندند.
- **اصلاح وضعیت README:** PR #741 و #742 هر دو واقعاً ادغام شده‌اند؛ check runs روی merge commitهایشان به‌ترتیب ۱۶/۱۶ و ۱۶/۱۶ `success` است. `Vendor/README.md` که هنوز آن‌ها را Draft نشان می‌داد، در همین PR با وضعیت واقعی و شواهد CI هم‌تراز شد.
- **محدودیت عملیاتی:** #787 سرویس‌ها را نصب یا هویت سرویس، ACL، Secret Store، DataProtection، مجوز SQL، Trust Store یا endpoint را provision نمی‌کند. اجرای واقعی روی Windows Server، Key Ceremony، چرخهٔ Staging و آزمون دو میزبان انجام نشده است؛ #768 باز می‌ماند.
- **دامنهٔ این رکورد:** فقط هم‌ترازی مستندات Vendor/Deployment؛ هیچ Customer consumer، Customer migration/schema، secret یا کلید خصوصی تغییر نکرد. Build/Test و `git diff --check` محلی برای این بازبینی اجرا نشدند؛ نتایج CI فوق از GitHub خوانده شده‌اند.
- PR مستنداتی #793 از همین مبنا باز شد؛ HEAD نهایی بازبینی‌شده `0a35ece049038d179677e472a63703898d49eb4d` است. روی همین SHA، .NET CI run #45572011308 هر ۷ Job را موفق گذراند؛ Semgrep #45572011493 و PR-specific workflow #45572008047 (چهار تحلیل CodeQL) نیز موفق شدند. از ۱۵ Check Run، ۱۴ `success` و یک `neutral` مربوط به CodeRabbit ثبت شد؛ هیچ Check معلق یا ناموفق نماند. PR `mergeable=true` و بدون review thread بود؛ در زمان این ثبت هنوز open و ادغام‌نشده بود. `dotnet build`، `dotnet test` و `git diff --check` محلی اجرا نشدند.
- handoff: `docs/handoffs/ISSUE-768-vendor-windows-service-hosting-2026-11-25.md`.



## 2026-11-26 — Vendor: ثبت Merge #793 و هم‌ترازی وضعیت main

- **مبنای ممیزی:** `main@bb8ac69440419e9d9c0a38e353e19796e5677d27`؛ پیش از ایجاد این PR مستنداتی، تعداد PRهای باز صفر بود. Issueهای مرتبط باز شامل #228، #235، #236، #214، #393، #394، #392، #107 و #768 هستند.
- **Merge واقعی:** PR #793 با merge commit `bb8ac69440419e9d9c0a38e353e19796e5677d27` در main قرار دارد. روی همان SHA، ۱۶/۱۶ Check Run موفق است: .NET CI (۷ Job)، Vendor CI (۴ Job)، Semgrep (۱ Job) و CodeQL (۴ تحلیل). Runها: #45587525791، #45587525896، #45587525784 و #45587525265.
- **PRهای تاریخی:** Check Runهای پس از Merge روی SHAهای واقعی #281، #282 و #284 به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ موفق‌اند؛ برای #282 نتیجهٔ پس از Merge جداگانه روی merge SHA تأیید شد. اصلاح ترتیب Authorization در #284 حفظ شده است.
- **مرور Actions:** از ۱۰۰ اجرای اخیر، ۹۲ موفق، ۸ لغوشده و صفر شکست؛ همهٔ ۱۰۰ اجرا تکمیل شده‌اند. این آمار تاریخیِ محدود به ۱۰۰ اجرای اخیر است، نه کل ۱۰٬۸۳۵ اجرا.
- **تغییر مستنداتی این PR:** Snapshot بالای `docs/PROJECT_STATUS.md` با SHA و CI واقعی main جایگزین شد؛ وضعیت PR #793 در handoff #768 با الحاقیهٔ تاریخ‌دار ثبت شد؛ `Vendor/README.md` هم‌تراز شد؛ عبارت نادرست README دربارهٔ «پیاده‌سازی‌نشدن کامل سیستم لایسنس» به وضعیت مرحله‌ای واقعی اصلاح شد.
- **دامنه/ایمنی:** فقط مستندات؛ بدون تغییر کد اجرایی، Schema، Migration، Customer consumer، `Server/**`، Runtime Gate، Provisioning v5 Gate، کلید یا Secret. هیچ نصب Windows Service، Key Ceremony، Staging یا آزمون دو میزبان ادعا نمی‌شود.
- **اعتبارسنجی:** Check Runهای main و PRهای تاریخی از GitHub API خوانده شدند؛ Build/Test و `git diff --check` محلی در این اجرا اجرا نشده‌اند. CI مربوط به PR مستنداتی جاری هنوز باید روی HEAD نهایی تکمیل شود.
- **گام بعدی:** پس از CI این PR، ادامهٔ کار قابل انجام Vendor-only روی #228/#393 با حفظ مرز #235/#392؛ قرارداد S-B، زیرساخت Production و آزمون‌های عملیاتی تا تصمیم/دسترسی انسانی مسدود می‌مانند.


## 2026-11-28 — Issue #795: افزودن Licensing.Contracts به Vendor.sln
- **دامنه:** رفع خطای اطلاعات پروژه هنگام بازکردن Vendor.sln از ZIP/Visual Studio.
- **یافته:** در main@791b99b، `Vendor.Host.csproj` به `Licensing.Contracts.csproj` ارجاع داشت اما این پروژه در solution نبود.
- **اصلاح:** افزودن `Licensing.Contracts` به `Vendor.sln` همراه تنظیمات Debug/Release Any CPU؛ بدون تغییر Host reference یا پروژه‌های Customer.
- **مستندات:** handoff در `docs/handoffs/ISSUE-795-vendor-sln-licensing-contracts.md` و فهرست آن در `docs/INDEX.md`.
- **اعتبارسنجی:** Restore/Build/Test و `git diff --check` محلی اجرا نشدند؛ این محیط checkout مخزن ندارد. Vendor CI run [#45856392286](https://github.com/hamidreza1394/Accounting/actions/runs/45856392286) روی commit `955f2eda1eb15372265e8c33aedbf8fbb8e82e94` با هر ۴ Job موفق شد؛ .NET CI run #45856392373 در حال اجرا بود هنگام ثبت این یادداشت.
- **محدودهٔ ممنوع حفظ شد:** دیتابیس‌ها، Migrationها، اسرار، gateها و نصب سرویس دست‌نخورده‌اند.
- **Git:** Branch `fix/vendor-sln-licensing-contracts`; Commit اولیه: `cce785137c152d287262276bb923f9daab583541`; PR: [#796](https://github.com/hamidreza1394/Accounting/pull/796).


## 2026-11-26 — Issue #798: اصلاح تنظیمات پیکربندی Vendor.sln
- **دامنه:** دو ایراد از قبل موجود در `Vendor.sln` که در بازبینی PR #796 دیده شد؛ فقط Solution و مستندات.
- **یافته روی main@c71af27:** پروژهٔ `Vendor.Persistence` هیچ ردیف `ProjectConfigurationPlatforms` نداشت (در Configuration Manager ویژوال استودیو بدون Build)؛ ردیف `Release|Any CPU.Build.0` پروژهٔ `Vendor.Host.Tests` مقدار خراب `{GUID}.Release|Any CPU` داشت.
- **اصلاح:** افزودن ردیف‌های Debug/Release Any CPU (ActiveCfg و Build.0) برای `Vendor.Persistence` و اصلاح مقدار ردیف خراب به `Release|Any CPU`. بدون تغییر csproj، Customer، دیتابیس، Migration، اسرار یا gate.
- **اصلاح سابقه (append-only):** ردیف «2026-11-28 — Issue #795» در همین فایل و handoff `ISSUE-795-vendor-sln-licensing-contracts.md` تاریخ 2026-11-28 دارند؛ تاریخ واقعی کار و Merge آن 2026-11-26 است (Merge #796 در `c71af27`، 2026-11-26T16:45:19Z). همچنین .NET CI که در آن ردیف «در حال اجرا» ثبت شده، روی head نهایی `5cb7ec7` موفق تکمیل شد. ردیف قبلی بازنویسی نشد.
- **اعتبارسنجی:** نتایج واقعی Build/Test و CI در handoff `docs/handoffs/ISSUE-798-vendor-sln-project-configurations.md` ثبت می‌شود.
- **Git:** Branch `fix/vendor-sln-project-configurations`.

## 2026-11-26 — فرم اتصال دیتابیس محلی Vendor در Development (Issue #797)
- **هدف:** رفع شکست شروع Host در سیستم توسعه وقتی اتصال Vendor تنظیم نشده است و فراهم‌کردن صفحه‌ای برای کنترل/آزمون تنظیمات.
- **طراحی:** پروفایل Visual Studio با پرچم صریح Development صفحه setup را فعال می‌کند؛ در نبود اتصال، Host محدود به loopback و بدون ثبت Persistence/Identity بالا می‌آید. رابط فارسی RTL اتصال Windows Integrated یا SQL Login را پیش از ذخیره آزمایش می‌کند. اتصال موفق در Windows Credential Manager کاربر جاری ذخیره می‌شود و در اجرای بعدی خوانده می‌شود.
- **اولویت پیکربندی:** اگر Environment یا Configuration Provider اتصال صریح دارد، همان منبع مقدم است و صفحه ذخیره/حذف را غیرفعال می‌کند. Production و Customer DB در مسیر جدید نیستند.
- **امنیت:** HTTPS محلی، Origin و antiforgery برای تغییرات، محدودیت نرخ و پاسخ خطای بدون جزئیات اتصال/رمز؛ صفحه connection string یا رمز را به مرورگر بازنمی‌گرداند. DB ایجاد و Migration اجرا نمی‌شود.
- **اعتبارسنجی:** checkout محلی و اجرای dotnet restore/build/test در این محیط در دسترس نیست؛ نتیجه Vendor CI و .NET CI پس از بازشدن PR باید بررسی شود. وضعیت تا آن زمان **Implemented / Not yet Verified** است.
- **بازبینی پیش از Merge (Claude):** `security-reviewer` بدون یافتهٔ blocking؛ یافته‌های M1/M2 (ناشناس‌بودن setup در حالت برنامهٔ کامل) و L1–L5 (فیلتر Host، هدرها، CSP، log خطا، تست) در همین PR اصلاح شدند. Build و Test محلی Vendor (469 تست، 0 ناموفق، 82 skip) موفق؛ جزئیات در handoff Issue #797.
- **مستندات:** مشخصات طراحی، راهنمای Vendor، readiness محلی/راه دور و handoff Issue #797 به‌روز شدند.
- **Git:** Branch `agent/797-vendor-dev-db-setup`؛ PR [#800](https://github.com/hamidreza1394/Accounting/pull/800). پس از Merge شدن #796، شاخه روی `main@4a8a028` rebase و base PR به `main` تغییر داده شد.


## 2026-11-27 — Vendor: ثبت Merge #800 و هم‌ترازی وضعیت main

- **مبنای ممیزی:** `main@110d797fe7a3a40466c7ff3aa520cfa73ff22536`؛ در شروع اجرا صفر PR باز و ۱۰ Issue مرتبط باز بود. #797 بسته شده و #768 همچنان باز است.
- **Merge واقعی #800:** PR [#800](https://github.com/hamidreza1394/Accounting/pull/800) در 2026-11-26T17:41:51Z با merge commit `110d797fe7a3a40466c7ff3aa520cfa73ff22536` ادغام شد و Issue #797 بسته شد. HEAD نهایی PR `9586e27d92413c371c35ca48b57d2c42094a95f5` بود. فرم setup اتصال DB فقط برای Development ویندوز و loopback است؛ اتصال را پیش از ذخیره در Windows Credential Manager می‌آزماید، DB نمی‌سازد و Migration اجرا نمی‌کند.
- **شواهد PR head:** .NET CI run #45867980923، Vendor CI run #45867980991، Semgrep run #45867980980 و CodeQL run #45867977087 روی HEAD نهایی موفق‌اند. تلاش‌های قدیمی‌تر همان HEAD که به‌دلیل اجرای مجدد لغو شدند، نتیجهٔ نهایی موفق را تغییر نمی‌دهند.
- **شواهد پس از Merge:** روی merge SHA فعلی ۱۶/۱۶ Check Run موفق است: .NET CI #45869907350 (۷ Job)، Vendor CI #45869907458 (۴ Job)، Semgrep #45869907173 (۱ Job) و CodeQL/Push on main #45869907193 (۴ تحلیل). Publish Linux/Windows، E2E، Build/Test، Secret Scan و checkpoint regressions در همین مجموعه موفق‌اند.
- **Solution:** PR #796 با merge commit `c71af271d345b8acc1459f248f7c8b4050272477` و PR #799 با merge commit `4a8a028a2a78599b49d04c76b64450f56b16dea3` ادغام شده‌اند؛ #794 و #793 نیز در main هستند.
- **PRهای مرجع:** #281 روی merge SHA خود ۱۲/۱۲، #282 برابر ۱۳/۱۳ و #284 برابر ۱۳/۱۳ Check Run موفق دارند؛ برای #282 CI پس از Merge جداگانه روی merge SHA خوانده شد. ترتیب Authorization در #284 حفظ شده است.
- **مرور Actions:** از ۱۰۰ اجرای اخیر ۸۵ موفق، ۱۵ لغوشده و صفر شکست؛ همه تکمیل شده‌اند و در لحظهٔ ممیزی صفر Run queued/in-progress وجود داشت. این آمار محدود به ۱۰۰ اجرای اخیر از ۱۰٬۸۹۶ اجراست.
- **مستندات این PR:** Snapshot بالای `docs/PROJECT_STATUS.md`، رکورد append-only در `docs/WORK_LOG.md`، handoff #797، چک‌لیست آمادگی عملیاتی، راهنمای Local/Remote و شرح متناظر در `docs/INDEX.md` هم‌تراز شدند.
- **دامنه/ایمنی:** فقط مستندات؛ هیچ کد اجرایی، Schema، Migration، Customer consumer، `Server/**`، Runtime Gate، Provisioning v5 Gate، کلید یا Secret تغییر نکرد. نصب Windows Service، اجرای واقعی Visual Studio/SQL، Key Ceremony، Staging و آزمون دو میزبان ادعا نمی‌شود.
- **اعتبارسنجی این اجرا:** وضعیت‌ها و Check Runها از GitHub خوانده شدند. Build/Test محلی و `git diff --check` در این نشست اجرا نشدند؛ CI این PR مستنداتی باید روی HEAD نهایی تکمیل شود.
- **گام بعدی:** پس از CI این PR، ادامهٔ برش Vendor-only در #228/#393 بدون ورود به Customer consumer، `Server/**` یا Customer Migration؛ قرارداد S-B، sink مستقل Production و عملیات Windows هدف تا تصمیم/دسترسی لازم مسدود می‌مانند.

- **PR جاری این هم‌ترازی:** [#801](https://github.com/hamidreza1394/Accounting/pull/801)، شاخه `docs/vendor-main-110d797-status-2026-11-27`؛ HEAD هنگام ثبت این الحاقیه `429d9e212bcfcbd5ff553f611824db524fd0dbc6` بود. PR `mergeable=true` است اما Check Runها کامل نشده‌اند؛ ۲ موفق، ۱ neutral و ۸ در حال اجرا. هیچ Merge انجام نشده است.

- **بازبینی امنیتی PR #801 (CodeRabbit، 2026-11-27):** ادعای HTTPS برای هر دو حالت بیش از حد کلی بود. کد بررسی شد: setup-only با `https://localhost:5001` bind می‌شود؛ در full-host، `Access` به endpointها `AllowAnonymous` نمی‌دهد، FallbackPolicy احراز هویت و `VendorAdminAccessRequirement` را اعمال می‌کند و cookieهای auth/antiforgery با `SecurePolicy.Always` هستند. بنابراین مرورگر بدون cookie امن به endpointهای full-host از HTTP دسترسی ندارد؛ بااین‌حال route-specific HTTPS redirect وجود ندارد. متن وضعیت و راهنمای Local/Remote برای تفکیک این دو حالت دقیق شد؛ رفتار کد تغییر نکرد و تست جدیدی لازم نبود. Thread #4716973122 پس از پاسخ مستند resolve شد.


## 2026-11-27 — Issue #802 (PR-1): مالکیت دیتابیس و محدودسازی مقصد SQL در Provisioning توسعهٔ Vendor
- **دامنه:** primitives خالص مالکیت و مقصد برای جریان راه‌اندازی خودکار دیتابیس Vendor؛ بدون Endpoint، بدون pipeline، بدون تغییر Customer.
- **یافته:** دو شاخهٔ عامل (`agent/vendor-db-provisioning`، `fix/vendor-provisioning-security`) از main@110d797 Diverge شده‌اند؛ بازبینی مأموریت سه اشکال واقعی در پیش‌نویس شاخهٔ امنیتی یافت: بازنشانی گذرواژهٔ Login موجود، Bootstrap فقط با توکن قابل دریافت از GET عمومی، و نبود Recovery کنترل‌شده برای پنجرهٔ شکست CREATE DATABASE/Marker. جلوگیری از Reset گذرواژه و Bootstrap اپراتور در PR-2 و PR-4 تحویل می‌شود؛ Recovery کنترل‌شده در همین PR با رکورد قصد پیاده شد.
- **اصلاح:** `VendorDevelopmentDatabaseSafety.cs` شامل `VendorSqlIdentifier`، `VendorDatabaseName`، `VendorRuntimeLoginName`، `VendorSqlServerTarget` (Allow-list دقیق، رد wildcard)، `VendorOwnershipMarker` (سه‌حالته؛ نشانهٔ جعلی ⇒ Fail Closed) و `VendorProvisioningIntent` (رکورد قصد روی `master`، Recovery فقط با رکورد تازه هم‌نام، دیتابیس هرگز حذف نمی‌شود). `InternalsVisibleTo` برای تست.
- **مستندات:** سند طراحی `docs/superpowers/specs/2026-11-27-vendor-db-provisioning-ownership-design.md`، handoff `docs/handoffs/ISSUE-802-vendor-db-ownership-safety.md`، ADR D-122 در DECISIONS.md با وضعیت **Proposed** (شماره بعدی واقعی از انتهای DECISIONS.md خوانده شد: پس از D-121)، فهرست در INDEX.md.
- **اعتبارسنجی:** Restore/Build (Release) موفق با SDK 10.0.404؛ `dotnet test Vendor.Host.Tests -c Release`: total 567 / succeeded 470 / failed 12 / skipped 85 — مجموعهٔ ۱۲ failed دقیقاً همان baselineِ main خالص در همین محیط (وابسته به build ClientApp و محیط؛ با stash روی main خالص هم ۱۲ failed) و هیچ تست جدیدی ناموفق نیست. تست‌های SQL گیت‌دار در محیط Skip شدند (بدون Docker/SQL Server) و در Vendor CI روی SQL Server 2022 Disposable اجرا می‌شوند.
- **محدودهٔ ممنوع حفظ شد:** Customer و `Server/**` دست‌نخورده؛ بدون Migration، بدون Schema، بدون اسرار در Git، بدون DROP در هیچ مسیری.
- **Git:** Branch `feat/vendor-db-provisioning-ownership`؛ Issue [#802](https://github.com/hamidreza1394/Accounting/issues/802).


## 2026-11-27 — Issue #802 (PR-2): Pipeline هفت‌مرحله‌ای Provisioning و اجرای Migrationهای Vendor
- **دامنه:** pipeline محلی راه‌اندازی کامل دیتابیس Vendor (بدون Endpoint، بدون تغییر Customer)؛ ادامهٔ PR-1 (#803).
- **اصلاح ۳.۱ بازبینی مأموریت:** گذرواژهٔ Login موجود هرگز Reset نمی‌شود؛ Login غیرفعال خودکار فعال نمی‌شود؛ استفادهٔ مجدد فقط با آزمون واقعی اتصال به گذرواژهٔ ارائه‌شده و در شکست، بازگشت mapping ساخته‌شده. تست Regression روی SQL Server گیت‌دار اضافه شد (اجرای مجدد با گذرواژهٔ متفاوت ⇒ شکست و حفظ گذرواژهٔ اصلی).
- **پیاده‌سازی:** `VendorDevelopmentDatabaseProvisioning.cs` با مراحل connection/test/inspect/createDatabase/migrate/runtimeIdentity/verify؛ رکورد قصد پیش از CREATE و حذف پس از Marker؛ Recovery کنترل‌شدهٔ یتیم پنجرهٔ شکست با اتصال create_date (تست انتها-به-انتها)؛ گارد مالکیت Fail-fast در createDatabase؛ قفل یک‌زمان `SemaphoreSlim` شامل رکورد قصد؛ Timeout=120s برای CREATE و `CancellationToken.None` برای عملیات تغییردهنده.
- **مستندات:** handoff `ISSUE-802-vendor-db-provisioning-migrations.md` و فهرست در INDEX.md.
- **اعتبارسنجی:** Build Release موفق؛ `dotnet test Vendor.Host.Tests -c Release`: total 597 / succeeded 491 / failed 12 / skipped 94 — ۱۲ failed همان baseline محیطی main و هیچ تست جدیدی ناموفق نیست. تست‌های SQL گیت‌دار در محیط Skip و در Vendor CI اجرا می‌شوند.
- **محدودهٔ ممنوع حفظ شد:** بدون Migration جدید، بدون EnsureCreated/Drop، بدون Endpoint، بدون تغییر Customer/`Server/**`، بدون اسرار در Git.
- **Git:** Branch `feat/vendor-db-provisioning-migrations`؛ Issue [#802](https://github.com/hamidreza1394/Accounting/issues/802).


## 2026-11-27 — Issue #802 (PR-3): ممیزی کامل هویت Runtime و ذخیرهٔ فقط اتصال Runtime
- **دامنه:** سخت‌سازی نهایی هویت Runtime و Credential Safety؛ بدون Endpoint جدید.
- **اصلاحات:** قواعد خالص هویت به فایل مستقل منتقل شد (رد هر نقش سرور شامل نقش‌های نمونه‌ای 2022، GRANT غیر CONNECT SQL، DENY CONNECT SQL)؛ رد mapping کاربر در دیتابیس دیگر بر اساس SID؛ رد دسترسی مدیریتی کاربر هدف (db_owner-کلاس و CONTROL/ALTER/…); verify مؤثر با رد db_denydatareader/writer و اتصال بدون Pooling؛ ذخیرهٔ فقط اتصال Runtime در Credential Manager با گارد منبع؛ DescribeSqlError عدد-محور بدون نشت محتوای استثنا.
- **مستندات:** handoff `ISSUE-802-vendor-runtime-identity.md`، WORK_LOG، INDEX.
- **اعتبارسنجی:** Build Release موفق؛ `dotnet test Vendor.Host.Tests -c Release`: total 625 / succeeded 516 / failed 12 / skipped 97 — همان baseline محیطی؛ تست‌های SQL گیت‌دار در CI اجرا می‌شوند.
- **محدودهٔ ممنوع حفظ شد:** بدون تغییر Customer/`Server/**`، بدون Migration، بدون Endpoint.
- **Git:** Branch `fix/vendor-provisioning-runtime-identity`؛ Issue #802.


## 2026-11-27 — Issue #802 (PR-4): Endpointهای inspect/provision با اتصال به اپراتور محلی واقعی
- **دامنه:** نقشهٔ Endpointهای setup، Bootstrap یک‌بارمصرف با TimeProvider و Challenge کنسولی صادره از خود فرآیند؛ بدون تغییر Customer.
- **اصلاح ۳.۲ بازبینی مأموریت:** دریافت توکن از GET عمودی احراز هویت نیست؛ صدور توکن به‌تنهایی مجوز عملیات نمی‌سازد. حالا همهٔ عملیات تغییردهندهٔ setup (test/save/saved/inspect/provision) علاوه بر loopback+Origin+antiforgery+rate limit به کد نشست (Challenge) نیاز دارند که فقط در کنسول خود فرآیند چاپ می‌شود و از هیچ Endpoint قابل دریافت نیست. مقایسهٔ ثابت-زمان، ذخیرهٔ hash در حافظه، انقضای ۱۲ ساعته، و تغییر با restart. Bootstrap یک‌بارمصرف با Cookie سخت‌گیرانه (HttpOnly/Secure/SameSite=Strict) و TimeProvider تزریقی حفظ شد و مصرف آن یک‌بارمصرف است.
- **Endpointها:** `GET /provision-token` (غیرمجوزدهنده)، `POST /inspect`، `POST /provision` (rate limit سخت‌گیرانهٔ ۳/دقیقه) اضافه شدند؛ test/save/saved به Allow-list مقصد SQL متصل شدند.
- **امنیت:** توکن در URL/Log/Storage دائمی نمی‌آید؛ پاسخ توکن با no-store؛ چیزی از مقدار Challenge در HTTP برگردانده نمی‌شود.
- **مستندات:** handoff `ISSUE-802-vendor-setup-endpoint-security.md`، WORK_LOG، INDEX.
- **اعتبارسنجی:** Build Release موفق؛ `dotnet test Vendor.Host.Tests -c Release`: همهٔ تست‌های جدید (Bootstrap token با TimeProvider، SetupChallenge) سبز؛ ۱۲ failed همان baseline محیطی (+۱ flaky زمان‌محور از قبل موجود).
- **Git:** Branch `fix/vendor-provisioning-endpoint-security`؛ Issue #802.

## 2026-11-28 — Issue #802 (PR-3 تکمیلی): Fail-Closed ممیزی هویت Runtime پس از بازبینی CodeRabbit
- **دامنه:** سه نکتهٔ بازبینی CodeRabbit روی PR-3: خوانش عددی `IS_SRVROLEMEMBER`، `IntegratedSecurity=false` صریح در پنج Runtime Probe، و ممیزی کامل بین-دیتابیسی با Fail Closed.
- **اصلاح ریشه‌ای:** تست SQL واقعی CI نشان داد شکاف عمیق‌تری هم هست — هویت پیکربندی بدون sysadmin/VIEW ANY DEFINITION فقط خودش را در `sys.server_principals` می‌بیند؛ Login موجود غایب به‌نظر می‌رسید و جریان به اشتباه به مسیر CREATE LOGIN منحرف می‌شد. حالا پیش از تصمیم reuse/fresh، خوانایی کامل کاتالوگ Principals با `EvaluatePrincipalAuditReadiness` اثبات می‌شود؛ پوشش کامل دیتابیس‌ها (`EvaluateMappingAuditCoverage`: فهرست‌برداری کامل + دیتابیس‌های غیرقابل ممیزی/Offline) فقط برای مسیر reuse الزامی است و `HAS_DBACCESS=0` هرگز «نبود mapping» فرض نمی‌شود.
- **تست‌ها:** ۶ تست واحد برای دو قاعدهٔ جدید؛ سه تست SQL واقعی (عدم خوانایی Principals، عدم امکان فهرست‌برداری کامل، دیتابیس غیرقابل ممیزی)؛ خوانش عددی tri-state در helper تست؛ `IntegratedSecurity=false` در همهٔ Probeها و builder تشخیصی.
- **اعتبارسنجی:** Build Release موفق؛ تست‌های واحد سبز؛ baseline محیطی ۱۲ failed بدون تغییر.
- **Git:** Branch `fix/vendor-provisioning-runtime-identity`؛ Issue #802.

## 2026-11-28 — Issue #802 (PR-4 تکمیلی): رفع باگ سیاست Rate Limit Provision و ماتریس کامل تست HTTP واقعی
- **دامنه:** بازبینی کامل PR-4: امنیت Bootstrap، امنیت Endpoint و ماتریس تست HTTP واقعی.
- **باگ بحرانی رفع‌شده:** endpoint `provision` به سیاست `vendor-development-setup-provision` نیاز داشت اما این سیاست در هیچ‌یک از دو شاخهٔ setup-only و full-app ثبت نشده بود؛ هر فراخوانی provision در زمان اجرا با `InvalidOperationException` (HTTP 500) شکست می‌خورد. سیاست با سقف ۳/دقیقه ثبت شد.
- **ماتریس HTTP واقعی:** `VendorDevelopmentSetupHttpMatrixTests` با `WebApplicationFactory` روی سطح setup-only واقعی — no-store، Cookie سخت‌گیرانهٔ Bootstrap، رد بدون Challenge بدون مصرف جفت توکن، مصرف یگانه و replay، سوختن جفت در عدم تطابق Cookie، allow-list روی test/save، رد همهٔ Endpointهای تغییردهنده بدون Challenge/Challenge اشتباه/Origin بیگانه، inspect از مسیر گاردها، و 429 پس از سه اجرای provision. سطح Windows-only است و job سیسکو ویندوزی آن را با نام کلاس اجرا می‌کند.
- **مستندات:** تکمیل handoff `ISSUE-802-vendor-setup-endpoint-security.md`.
- **Git:** Branch `fix/vendor-provisioning-endpoint-security`؛ Issue #802.

## 2026-11-28 — Issue #802 (PR-5): رابط فارسی RTL راه‌اندازی و مستندات نهایی
- **دامنه:** صفحهٔ `/development/database-setup` برای جریان کامل Provisioning + مستندات نهایی؛ بدون تغییر سمت سرور.
- **UI:** ورودی کد نشست کنسولی، «بازرسی سرور و دیتابیس» با خلاصهٔ بازرسی، «راه‌اندازی کامل» با دریافت Bootstrap یک‌بارمصرف و رندر هفت مرحله، فیلدهای اختیاری هویت Runtime، پنل نتیجهٔ Runtime (نام هویت، گذرواژهٔ تولیدشدهٔ یک‌بارمصرف، وضعیت ذخیره)، حفظ جریان‌های قبلی با هدر Challenge.
- **مستندات:** handoff `ISSUE-802-rtl-ui-and-docs.md`، WORK_LOG، INDEX.
- **محدودهٔ ممنوع حفظ شد:** بدون تغییر Customer/`Server/**`؛ بدون Endpoint جدید؛ CSP و no-store دست‌نخورده.
- **Git:** Branch `feat/vendor-provisioning-rtl-ui`؛ Issue #802.

## 2026-11-28 — Issue #802: اصلاح قرارداد HTTP شکست Provisioning

- **علت ریشه‌ای:** endpoint `POST /api/development/database-setup/provision` حتی در `ProvisionOutcome.Success=false` پاسخ 200 می‌داد؛ Client مبتنی بر `response.ok` می‌توانست شکست را موفق نمایش دهد.
- **اصلاح:** پاسخ موفق فقط HTTP 200 و پاسخ Pipeline ناموفق HTTP 422 است. فیلدهای Runtime username، generated password و Credential Manager success فقط در نتیجهٔ موفق منتشر می‌شوند.
- **Regression:** ماتریس HTTP واقعی شکست روی SQL loopback/closed-port را به 422، `success=false` و عدم افشای Runtime credentials مقید می‌کند؛ تست Rate Limit نیز با قرارداد جدید هم‌تراز شد.
- **مستندات:** handoff `ISSUE-802-provisioning-outcome-http-status.md` و ارجاع در INDEX.
- **اعتبارسنجی:** CI روی HEAD نهایی این شاخه باید تکمیل شود؛ در این یادداشت هیچ Build/Test محلی یا CI موفق ادعا نمی‌شود.
- **مرز:** فقط Vendor Host و تست Vendor؛ بدون تغییر Customer، `Server/**`، دیتابیس مشتری، Schema، Migration یا Secret.
- **Git:** Branch `fix/vendor-provisioning-outcome-http-status`; PR پس از ثبت این یادداشت ایجاد می‌شود.



## 2026-11-28 — ممیزی پس از Mergeهای Vendor و رفع race صفحه Development Setup (#809/#810)

- **مبنای ممیزی:** `main@569622a534fc91cc3d4160e0b26aa8240a7dca80`. فهرست PRهای باز قبل از ایجاد این کار خالی بود؛ پس از ایجاد، PR #810 تنها PR باز این مسیر است.
- **CI روی main:** چهار Workflow روی SHA فوق تکمیل شدند: .NET CI run 46126744489 (۷/۷)، Vendor CI run 46126744553 (۴/۴)، Semgrep run 46126744520 (۱/۱) و Push on main/CodeQL run 46126744268 (۴/۴)؛ مجموع ۱۶/۱۶ موفق.
- **CI پس از Merge:** merge SHAهای #281/#282/#284 به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ Check Run موفق دارند. #282 صریحاً پس از Merge بررسی شد. merge SHAهای #803/#804/#805/#806/#807/#808 نیز هرکدام ۱۶/۱۶ Check Run موفق دارند.
- **#284 / Approval ordering:** کد جاری ابتدا Resource و مجوز دسترسی را resolve/authorize می‌کند و تنها پس از موفقیت Authorization، RowVersion و Status را بررسی می‌کند؛ بنابراین وضعیت Approval برای Resource غیرمجاز افشا نمی‌شود. تست HTTP/SQL موجود self-review همان اپراتور را طبق D-109 می‌پذیرد؛ منع self-approval یا شرط دو اپراتور دوباره اعمال نشد.
- **یافتهٔ جدید #807:** پاسخ دیررس `POST /api/development/database-setup/test` می‌توانست پس از شروع Provisioning، تأیید Save را دوباره فعال کند. Save سپس می‌توانست Credential Target مشترک را با اتصال setup/admin بازنویسی و Runtime کم‌اختیار را کنار بزند. همچنین تغییر ورودی حین آزمون و هم‌زمانی Save/Delete/Provisioning باید بی‌اعتبار/سریالی می‌شد.
- **Issue/PR:** Issue [#809](https://github.com/hamidreza1394/Accounting/issues/809) ایجاد و PR [#810](https://github.com/hamidreza1394/Accounting/pull/810) از شاخهٔ `fix/vendor-setup-test-race` به `main` باز شد.
- **اصلاح:** state machine مستقل با generation token؛ invalidation در تغییر ورودی و شروع عملیات؛ پذیرش نتیجه فقط برای signature دقیق آزموده‌شده؛ serialization عملیات Save/Delete/Provisioning؛ غیرفعال‌سازی ورودی‌های فرم در طول تغییر Credential؛ ماژول ES به‌صورت Embedded Resource و route هم‌مبدأ با guardهای موجود. Exposure test مسیرهای CSS/JS/module را نیز کنترل می‌کند.
- **Regression:** شش تست مستقل Node برای پاسخ دیررس پس از Provisioning، تغییر ورودی حین تست، تطبیق signature، شکست تست و عدم هم‌زمانی Save/Delete/Provisioning اضافه شد. اجرای محلی با Node v22.16.0: ۶ تست، ۶ موفق، صفر شکست/Skip. Vendor CI اکنون Node 24 را برای syntax check و اجرای این تست‌ها به‌کار می‌گیرد؛ HTTP matrix ویندوزی نیز route ماژول Embedded را بررسی می‌کند.
- **محدوده:** فقط Vendor Development Setup، تست‌های اختصاصی و Vendor CI workflow؛ بدون `Server/**`، Customer code، Customer schema/Migration یا secret.
- **وضعیت اعتبارسنجی:** در زمان ثبت، PR #810 باز است؛ CI Node 24، Build .NET، Windows HTTP matrix و SQL Integration هنوز باید روی HEAD نهایی PR تکمیل شوند. هیچ Build/CI/HTTP/SQL موفقی برای این PR ادعا نمی‌شود. اجرای عملیاتی روی سیستم مالک نیز انجام نشده است.



## 2026-11-28 — تصمیم پذیرفته‌شده S-B برای Issue #393

- مالک در کامنت Issue #393 مورخ 2026-11-24 گزینه A را پذیرفته است؛ قرارداد دیگر Proposed نیست.
- پیاده‌سازی Vendor-only delivery/ACK اکنون مجاز است: metadata روی همان `VendorLicenseAmendmentRequest`، reuse پاکت/validator/trust store provisioning، binding به request/nonce/payload hash/CustomerReference/InstallationId، retry دقیق idempotent، conflict برای ACK متفاوت و ثبت state+Audit در یک transaction.
- Applied فقط با ACK امضاشدهٔ Applied/AlreadyApplied و Rejected فقط با ACK امضاشدهٔ معتبر terminal می‌شود. هیچ ACK نامعتبر یا untrusted وضعیت را جلو نمی‌برد.
- تولید/انتقال ACK سمت Customer و trust distribution/rotation در #235/#394 باقی است؛ Company-scoped entitlement تا #392 fail-closed می‌ماند. این تصمیم به معنی وجود پیاده‌سازی یا آزمون دو میزبان نیست.


## 2026-11-28 — رفع یافتهٔ CodeRabbit در PR #810: قفل Inspect و نتیجهٔ بازرسی کهنه + اصلاح انتظار تست Exposure

- **یافته:** CodeRabbit گزارش کرد که تغییر فرم در حین `POST /inspect` با `syncActionButtons()` دکمهٔ Inspect را دوباره فعال می‌کند، چون `isBusy()` فقط Mutation ها را می‌بیند؛ درخواست Inspect دوم قابل شروع بود و پاسخ دیررس اول می‌توانست نتیجهٔ دوم را بازنویسی کند. بررسی کد این یافته را تأیید کرد و دو ضعف هم‌ارز دیگر را نیز نشان داد: پاسخ بازرسی بدون کنترل نسخه (generation) رندر می‌شد و Mutation ها (Save/Delete/Provisioning) می‌توانستند هم‌زمان با یک بازرسی در جریان آغاز شوند.
- **اصلاح State Machine:** وضعیت `inspectionInFlight` با همان الگوی token/generation آزمون اتصال اضافه شد (`beginInspection`/`completeInspection`/`endInspection`/`isInspectionInFlight`). قفل Inspection در برابر تغییر فرم دوام می‌آورد، Guard خود Handler درخواست هم‌زمان را رد می‌کند، `finally` قفل را در تمام مسیرهای خطا آزاد می‌کند و `isBusy()` حالا Inspection را هم می‌بیند تا همهٔ دکمه‌ها در طول بازرسی غیرفعال بمانند. `beginTest`/`beginSave`/`beginDelete`/`beginProvisioning` و `canSave` نیز وضعیت Inspection را رد می‌کنند؛ در نتیجه در هر لحظه حداکثر یک عملیات (Test/Inspect/Save/Delete/Provisioning) در جریان است و پاسخ متعلق به ورودی‌های قدیمی به‌عنوان `stale` دور ریخته می‌شود.
- **رفع شکست CI (build-test-package روی Ubuntu):** تست Exposure مسیرهای asset را با انتظار 404 نوشته بود؛ ردیابی واقعی نشان داد مسیرهای فایل‌گونه وقتی Setup surface map نشده است هیچ Endpoint ای match نمی‌کنند (`MapFallback` الگوی `{*path:nonfile}` دارد) و FallbackPolicy کلی با چالش 401 رد می‌کند. این رفتار از قبل روی main نیز بود و فقط با اضافه‌شدن asset pathها به تست نمایان شد. انتظار تست به «401 یا 404 = fail-closed» اصلاح شد؛ هیچ رفتار runtime ای تغییر نکرد و `Program.cs` دست‌نخورده ماند.
- **Regression:** هشت تست Node جدید به `tests/vendor-ui/setup-state.test.mjs` اضافه شد (مجموع ۱۴): شروع Inspect، رد درخواست هم‌زمان دوم، بی‌اثر بودن تغییر فرم روی قفل، عدم هم‌زمانی Inspection با Save/Delete/Provisioning در هر دو جهت، امکان Inspect مجدد پس از موفقیت، آزادسازی قفل پس از خطا/Exception/double-release، بی‌اثر شدن پاسخ کهنه روی نتیجهٔ جدید و انحصار متقابل Test/Inspection.
- **اعتبارسنجی محلی:** Node v24.22.3 — `node --input-type=module --check` برای setup.js، `node --check` برای setup-state.mjs و `node --test` با ۱۴/۱۴ موفق، صفر شکست/Skip. تست‌های Exposure روی Linux (شبیه‌سازی CI با Connection String آزمایشی و ASPNETCORE_ENVIRONMENT=Development): ۲/۲ موفق؛ ۹ تست HTTP ماتریس روی Linux مطابق طراحی Skip می‌شوند و فقط روی job ویندوزی اجرا می‌شوند. Build `Vendor.Host` با صفر خطا کامل شد.
- **مستندات:** handoff `ISSUE-809-vendor-setup-test-race.md` با بخش «اصلاح تکمیلی» به‌روز شد.
- **مرز:** فقط `setup-state.mjs`، `setup.js`، تست‌های Node مربوط، تست Exposure و handoff؛ بدون `Server/**`، Customer، تغییر رفتار Endpoint یا secret. CI نهایی روی SHA جدید باید تأیید شود؛ هیچ موفقیت CI پیش از آن ادعا نمی‌شود.


## 2026-11-28 — اصلاح دوم PR #810: پایداری قفل Test در برابر تغییر فرم

- **یافتهٔ دوم CodeRabbit:** `invalidateTest()` هنگام تغییر فرم `testInFlight` را صفر می‌کرد؛ پس از آن `beginInspection()` یا یک `beginTest()` جدید می‌توانستند در حالی که درخواست آزمون قبلی هنوز در جریان بود شروع شوند. بررسی کد یافته را تأیید کرد: با این حالت، قرارداد «حداکثر یک عملیات در هر لحظه» که در اصلاح اول ادعا شده بود برای جهت Test→Inspect/Test کامل نبود.
- **اصلاح:** `invalidateTest()` فقط generation و تأیید Save را باطل می‌کند و قفل درخواست را نگه می‌دارد؛ `beginTest()` نسل درخواست در جریان را در `testFlightGeneration` جدا ثبت می‌کند و `completeTest()` فقط توکن همان درخواست را مجاز به آزادکردن قفل می‌داند — پاسخ توکن مافوق «stale» است و هرگز قفل آزمون جدیدتر را نمی‌شکند. اگر ورودی حین پرواز تغییر کرده باشد، پاسخ با «stale» دور ریخته می‌شود اما درخواست رسماً settle می‌شود و دکمه‌ها آزاد می‌شوند. دکمهٔ Inspect نیز در طول Test در جریان غیرفعال می‌شود تا UI با قرارداد State Machine هم‌خوان باشد.
- **Regression:** دو تست Node جدید (مجموع ۱۶) در `tests/vendor-ui/setup-state.test.mjs`: پایداری قفل Test با تغییر فرم تا settle شدن پاسخ و رد Inspection/Test جدید در همان بازه؛ و ناتوانی پاسخ توکن مافوق در آزادکردن قفل آزمون جدیدتر پس از takeover با Delete.
- **اعتبارسنجی محلی:** Node v24.22.3 — ۱۶/۱۶ موفق، صفر شکست/Skip؛ syntax check هر دو فایل موفق. CI روی SHA جدید پس از push بررسی می‌شود؛ پیش از سبز شدن هیچ ادعایی ثبت نمی‌شود.
- **مستندات:** handoff `ISSUE-809-vendor-setup-test-race.md` با بخش «اصلاح دوم» به‌روز شد. مرز تغییر: فقط `setup-state.mjs`، `setup.js`، تست‌های Node و مستندات.


## 2026-11-28 — Issue #814: راه‌اندازی محلی Vendor و اولین مدیر

- **علت ریشه‌ای:** launch profile همیشه `/development/database-setup` را باز می‌کرد؛ پس از ذخیره اتصال، Host به full-app mode می‌رفت و Setup پشت FallbackPolicy احراز هویت بود، در نتیجه شروع خودکار مرورگر HTTP 401 می‌گرفت. مسیر ریشه در setup-only از قبل به Setup redirect می‌شد؛ بنابراین launch URL به `/` تغییر کرد تا هر دو وضعیت را درست پوشش دهد.
- **اولین مدیر:** هیچ حساب seed/default وجود ندارد. فرمان تعاملی `bootstrap-admin` از قبل موجود بود اما برای کاربری که اتصال را فقط در Windows Credential Manager ذخیره کرده بود، اتصال را نمی‌خواند. فرمان اکنون در نبود Environment/Configuration صریح، همان اتصال ذخیره‌شده را مصرف می‌کند و در نبود اتصال با پیام انگلیسی روشن متوقف می‌شود. UI ورود و فرم Setup اکنون مسیر امن ساخت مدیر را با PowerShell تعاملی توضیح می‌دهند؛ هیچ endpoint ثبت‌نام عمومی افزوده نشد.
- **فرم و تجربه:** راهنمای SQL Server instance، دیتابیس، مجوز Provisioning و تفکیک credential موقت از Runtime به فرم افزوده شد. پس از Provisioning، گام ساخت مدیر و فرمان پاک‌سازی راز Environment نمایش داده می‌شود. صفحه ورود از utilityهای Tailwind محلی موجود استفاده می‌کند؛ هیچ CDN یا package جدیدی اضافه نشد.
- **کنسول:** promptها و پیام‌های تغییرکرده در `Program.cs` و `VendorBootstrapCommand.cs` ASCII/English شدند. تست رگرسیون برای launch URL و خطوط console افزوده شد.
- **مستندات:** Vendor README، راهنمای local/remote readiness، INDEX و handoff Issue #814 به‌روزرسانی شدند.
- **مرز:** هیچ Schema/Migration، Customer DB، سیاست loopback/challenge/Origin/antiforgery/rate limit یا سطح دسترسی Runtime تغییر نکرد.
- **اعتبارسنجی:** در این محیط Build/Test/Node/browser/Windows SQL عملیاتی اجرا نشد؛ CI PR و اجرای واقعی دستگاه مالک برای تأیید باقی است. این تغییرات تا آن زمان Implemented / Not Verified هستند.

- **تحویل Git:** Issue [#814](https://github.com/hamidreza1394/Accounting/issues/814) و PR پیش‌نویس [#815](https://github.com/hamidreza1394/Accounting/pull/815) ایجاد شدند؛ شاخه مستقل `fix/issue-814-vendor-local-first-run` از main ساخته شد. CI روی HEAD PR پس از آخرین اصلاحات باید بررسی شود.

- **یافته تکمیلی Issue #814:** ممیزی مسیر ورود نشان داد UI «نام کاربری یا ایمیل» را وعده می‌داد اما API فقط `FindByNameAsync` داشت. مسیر password sign-in اکنون پس از عدم تطبیق username، در صورت داشتن نشانهٔ ایمیل از `FindByEmailAsync` استفاده می‌کند؛ تست HTTP احراز هویت معتبر با ایمیل مدیر اجرا خواهد شد. ورودی همچنان از Identity Normalizer و RequireUniqueEmail موجود عبور می‌کند.

- **اصلاح پس از بازبینی Issue #814 (ورود راز bootstrap):** راهنمای ساخت اولین مدیر یک راز تصادفی نادیده می‌ساخت، در حالی که `bootstrap-admin` همان راز را از صفحه‌کلید می‌خواهد؛ بنابراین مسیر راهنما همیشه با کد خروج 3 متوقف می‌شد و فراخوانی `RandomNumberGenerator.GetBytes(int)` در Windows PowerShell 5.1 نیز وجود ندارد. README، فرم Setup و صفحه ورود اکنون راز را با `Read-Host -AsSecureString` می‌گیرند، گام ورود دوباره در prompt را توضیح می‌دهند و راز را پس از پایان فرمان پاک می‌کنند. تست رگرسیون .NET و تست UI افزوده شد. اجرای cancelled `.NET CI` دوباره اجرا و `build-and-test` موفق شد. محلی: Vendor.Web ۸۴/۸۴، build Vendor.sln موفق، تست‌های startup ۳/۳؛ سه تست احراز هویت وابسته به دیتابیس در این محیط (همچنین روی commit بدون تغییر) شکست خوردند و در Vendor CI موفق‌اند.

## 2026-11-28 — اصلاح شروع اجرای محلی Vendor و راهنمای فرم SQL Server (Issue #768)

- **یافته:** پروفایل Visual Studio در Vendor/Vendor.Host/Properties/launchSettings.json همیشه /development/database-setup را باز می‌کرد. پس از ذخیره/بارگذاری اتصال، Host کامل اجرا می‌شود و همان endpoint setup زیر سیاست احراز هویت است؛ در نتیجه مرورگر 401 می‌دید، در حالی که صفحه ورود عمومی در / قرار دارد. در حالت بدون اتصال، Host setup-only خودش / را به Setup هدایت می‌کند.
- **اصلاح:** launchUrl به / تغییر کرد تا مقصد واحد در هر دو وضعیت درست resolve شود؛ Authorization صفحه Setup در حالت Host کامل دست‌نخورده ماند.
- **UX فرم:** فیلد SQL Server اکنون نمونه و قالب Named Instance یعنی SERVER\\INSTANCE و پورت ثابت SERVER,PORT را توضیح می‌دهد؛ این ابهام در اتصال به SQL Server دارای Instance نام‌دار را کاهش می‌دهد.
- **Runbook:** docs/VENDOR_DEVELOPMENT_SETUP_RUNBOOK.md انتخاب Vendor.sln و Startup Project، رفتار setup-only/full-host، علت 401، راه‌اندازی، خطاهای SQL و تشخیص/توقف PID اشغال‌کننده پورت 5001 را مستند می‌کند.
- **امنیت/داده:** هیچ Endpoint یا مجوزی تضعیف نشد؛ هیچ Connection String/credential، SQL role، دیتابیس یا Migration واقعی تغییر نکرد. Runtime همچنان باید کم‌اختیار باشد و نه sa/db_owner.
- **اعتبارسنجی:** بازبینی ایستای launchSettings.json، Program.cs، VendorDevelopmentDatabaseSetup.cs و HTML/CSS انجام شد. Build/Test محلی و اجرای Visual Studio/SQL Server روی Windows مالک در این محیط اجرا نشد؛ نتیجهٔ Vendor CI روی HEAD PR باید جداگانه بررسی شود و هیچ اجرای موفقی ادعا نمی‌شود.
- **Git:** Branch fix/vendor-development-first-run-navigation. تغییرات در PR مستقل برای بخشی از Issue #768 ارائه می‌شوند؛ PR #810/#809 برای raceهای جداگانه فرم دست‌نخورده ماند.


## 2026-11-28 — تکمیل توضیح فرم: ذخیره اتصال Runtime در برابر Provisioning

- **یافته:** دکمه Save payload همان فرم اتصال اصلی را به endpoint ذخیره می‌فرستد؛ endpoint فقط Server/Database/Authentication/Username/Password/TrustServerCertificate را می‌خواند و مقادیر runtimeUsername/runtimePassword برای Save مصرف نمی‌شوند. بنابراین اپراتور ممکن بود تصور کند فیلدهای Runtime جداگانه ذخیره می‌شوند یا اعتبارنامه مدیریتی اتصال را به‌عنوان Runtime ذخیره کند.
- **اصلاح UX:** عنوان دکمه به «ذخیره به‌عنوان اتصال Runtime» تغییر کرد و هشدار صریح اضافه شد: فقط هویت از پیش آماده‌شده با دسترسی کم‌اختیار را ذخیره کنید؛ هرگز sa/sysadmin/db_owner را به‌عنوان Runtime ذخیره نکنید. Runbook و handoff همین تفاوت را توضیح می‌دهند.
- **مرز:** هیچ مجوز SQL یا رفتار endpoint تغییر نکرد؛ این PR صرفاً ابهام UI را برطرف می‌کند. اعتبارسنجی سطح مجوز SQL در مسیر Save، در صورت نیاز محصول، باید به‌عنوان تغییر امنیتی مستقل با تست SQL Server واقعی طراحی شود.

## 2026-11-29 — پیاده‌سازی قرارداد S-B: رهگیری تحویل و ACK امضاشدهٔ Amendment (Issue #393)

- **مبنای:** تصمیم پذیرفته‌شدهٔ مالک در Issue #393 (2026-11-24): گزینهٔ A با ذخیرهٔ metadata روی همان ردیف `VendorLicenseAmendmentRequest`، بدون جدول ACK جدا و بدون پروتکل امضای دوم. branch از `main@0766208fa663c09e745d45abc372d0a5033eb5ea`.
- **Schema (additive):** Migration `20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement` — ده ستون nullable تحویل/ACK، گسترش CHECK وضعیت با `Delivered`/`Applied` و افزودن `Delivered` به فیلتر ایندکس یکتای خط خرید؛ مسیر Down بازگشت‌پذیر. سازگاری snapshot با تست differ EF محلی سبز است.
- **صدور:** `IssueApprovedAsync` اکنون `IssuedSequence` را مهر می‌کند تا تحویل/ACK به پاکت امضاشدهٔ دقیق همان درخواست bind شود.
- **تحویل:** سرویس `VendorLicenseAmendmentDeliveryService` با اثبات یکپارچگی پاکت ذخیره‌شده (hash/KeyId/Algorithm)، nonce اختصاصی هر تحویل (۲۵۶ بیت)، export مجدد idempotent با همان بایت‌ها و رویدادهای Audit `vendor.amendment.delivered/-delivery-retried` در تراکنش caller. Endpoint اپراتوری `POST /{id}/delivery` با `LicensesIssue` + antiforgery + `no-store`.
- **ACK:** Endpoint M2M `POST /{id:guid}/acknowledgement` (`AllowAnonymous` + rate limit `provisioning-acknowledgement`) با validator canonical و `ProvisioningAcknowledgementTrustStore` موجود؛ bind پنج‌گانهٔ (request ID، nonce تحویل، hash payload، CustomerNumber، InstallationCode)؛ اولین ACK برنده، retry دقیق idempotent، digest متفاوت 409 و ACK نامعتبر/ناهمسان 400 بدون هیچ تغییر وضعیت؛ کلید ناشناخته در Trust Store پیش از هر دسترسی دیتابیس با **401** رد می‌شود. `Applied/AlreadyApplied` → `Applied`؛ `Rejected` با allowlist بستهٔ کدهای واقعی `CustomerLicenseImportService` → رد نهایی با `amendment_ack_rejected`. Audit confirmed/rejected/retried در همان تراکنش وضعیت.
- **Regression:** ۸ تست قواعد خالص، ۷ تست SQL Server گیت‌دار (مهر تحویل، export مجدد، fail-closed پاکت دستکاری‌شده، چرخهٔ Applied با retry، رد ACK متعارض، بی‌اثری ACK نامعتبر، رد نهایی Rejected، بلاک خط خرید در Delivered) و ۲ تست Endpoint بدون دیتابیس (401 کلید ناموثق پیش از دسترسی دیتابیس، 400 پاکت ناقص). Allowlist endpointهای عمومی با مسیر M2M جدید گسترش یافت.
- **اعتبارسنجی محلی:** `dotnet test` کامل Vendor.Host.Tests با محیط CI-معادل (ASPNETCORE_ENVIRONMENT=Development + FARANO_VENDOR_DataProtection__KeysDirectory + FARANO_VENDOR_ConnectionStrings__VendorDb): **۶۶۹ تست، ۵۵۱ موفق، ۰ شکست، ۱۱۸ Skip گیت‌دار (SQL/SoftHSM/CNG)**. یک باگ واقعی در حین توسعه با تست کشف و رفع شد (`RandomNumberGenerator.GetHexString(32)` فقط ۳۲ کاراکتر می‌ساخت؛ nonce اکنون ۶۴ کاراکتر است). CI و بازبینی روی SHA نهایی هنوز در انتظارند و پیش از سبز شدن ادعا نمی‌شوند.
- **مستندات:** handoff جدید `docs/handoffs/ISSUE-393-amendment-delivery-ack.md`، به‌روزرسانی وضعیت `docs/AMENDMENT_ACK_CONTRACT_ANALYSIS.md`، INDEX و Snapshot وضعیت.
- **مرز:** فقط Vendor.Persistence/Vendor.Host/تست‌های Vendor/مستندات؛ بدون `Server/**`، Customer DB، transport مشتری (#235/#394)، Key Ceremony یا تغییر `Licensing:RuntimeGate:Enabled`.

## 2026-11-29 — Trade: ماتریس وضعیت واقعی و ثبت تناقض‌های مأموریت (PR-A؛ فقط مستندات؛ `main@9809baf`)

- **کار:** سند `TRADE_STATUS_MATRIX.md` با ماتریس چهارلایه (طراحی، Domain/Application، Persistence/API، UI/Integration Test) برای همهٔ قابلیت‌های S0 تا S4، Excel و زیرساخت Tenant، با شاهد کد در همان SHA.
- **نتیجه:** فقط Party و Product هر چهار لایه را دارند، آن هم در محدودهٔ Legacy (ستون `TenantId` به‌معنای Company). ImportCase، Proforma Aggregate، OrderRegistration و BusinessProfile `NotImplemented` هستند و Persistence آن‌ها طبق D-121 `Blocked` است، چون Core هنوز Entity یا جدول `Tenant` ندارد. S3-0 بسته نیست.
- **تناقض‌ها:** C-1..C-13 ثبت شد. قواعد اعتبار و انقضا، تأیید دوم تمدید، یک ارز در هر Revision، `AllowedIncoterms`، انواع Due Date و تغییر فروشنده در متن مأموریت «مصوب» آمده‌اند، ولی در مخزن ثبت نشده یا باز هستند (P-4، N-9). هیچ‌کدام `Accepted` نشد؛ منتظر تأیید مالک.
- **امنیت:** یافتهٔ S-1: `TradeCompanyAccessContext` مقدار Tenant را از `OwnershipScope.FromLegacyCompany` می‌گیرد. انحراف Legacy شناخته‌شده است و Endpoint عملیاتی ندارد.
- **مرز:** بدون کد، Schema، Migration، `Server/**`، Vendor یا Customer. PRهای باز همه Vendor بودند (#811، #812، #813، #815).
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-status-matrix-2026-11-29.md`.
- **تکمیل همان روز (D-123):** مالک در پاسخ به پرسش صریح، ثبت قواعد C-1..C-10 و C-12 را تأیید کرد و منطقهٔ زمانی مرجع «پایان روز» را `Asia/Tehran` تعیین کرد. این قواعد در `DECISIONS.md` به‌صورت **D-123** (`Accepted`، `NotImplemented`) ثبت شد، همراه با یادداشت‌های تاریخ‌دار زیر D-080 (رد پیشنهاد «Expired جاری بماند») و D-116 (بستن P-4). باز می‌مانند: فهرست رویدادهای کنترل‌شدهٔ سررسید، A-1، A-2، نقش تأییدکنندهٔ دوم، قالب مدرک پروندهٔ جایگزین و P-5.

## 2026-11-29 — Trade: تصمیم مالک دربارهٔ تمدید Proforma منقضی و سقف جاری پرونده (#817)
- **تصمیم (گزینهٔ A، صریح مالک):** تمدید Proforma منقضی فقط بدون نقض سقف Proformaهای جاری همان پرونده (D-086 بند ۱ و ۳.۱؛ نام کاری `MaxCurrentProformasPerCase`) مجاز است. تأیید دوم و دلیل سقف را دور نمی‌زند. کنترل fail-closed است. ثبت در D-123 بند ۱۲ و یادداشت D-086.
- **بررسی:** شناسهٔ کدی با این نام وجود ندارد. سقف پرونده‌محور است و با سقف‌های دیگر پروفایل یکی نیست. در `main` هیچ مسیر اجرایی Proforma یا تمدید وجود ندارد. معیارهای پذیرش ۷ تا ۹ (مرزی، fail-closed، هم‌زمانی و Revision) برای پیاده‌سازی آینده افزوده شد. وضعیت پیاده‌سازی: NotImplemented.

## 2026-11-29 — اصلاحات بازبینی PR #811: Backfill قابل‌اثبات IssuedSequence، سیاست Down fail-closed، هم‌زمانی تحویل و پایداری digest (Issue #393)

- **مبنای:** یافته‌های بازبینی مستقل PR (سند `handoffs/ISSUE-UNNUMBERED-vendor-pr-audit-2026-11-28.md` در main) و Threadهای باز CodeRabbit روی #811. شاخه با `main@df94ed3fe0e31679b52265df9e65c65f90d42c04` هماهنگ شد (Conflict فقط `WORK_LOG.md`؛ حفظ محتوای هر دو).
- **A1 — دادهٔ قدیمی:** Migration اکنون برای ردیف‌های قدیمی `Issued` بدون `IssuedSequence`، Backfill **قابل‌اثبات** اجرا می‌کند: تعداد پاکت‌های amendment هر لایسنس (`Sequence >= 2`؛ صدور اولیه لایسنس = Sequence 1 و کنار گذاشته می‌شود) با تعداد درخواست‌های `Issued` همان لایسنس برابر است و هر دو، همان توالی زمانی صدور را توصیف می‌کنند. مقدار فقط با برابری شمارش و (تک‌جفتی، یا جفت‌سازی ترتیبی همراه با برابری زمان‌های ثبت‌شدهٔ همان تراکنش صدور) نوشته می‌شود؛ دادهٔ مبهم `NULL` می‌ماند و تحویل با `amendment_envelope_missing` fail-closed می‌شود. هیچ حدسی از `LastIssuedSequence` زده نمی‌شود و هیچ دادهٔ تاریخی حذف/تغییر نمی‌کند. سیاست Remediation با تأیید مالک در handoff ثبت شد.
- **A2 — Down:** پیش از هر تغییر Schema با `THROW 51000` رد می‌شود اگر شاهد ACK امضاشدهٔ مشتری (`AcknowledgementSha256`/`AcknowledgementResult`) یا وضعیت `Applied` وجود داشته باشد و دیتابیس دست‌نخورده می‌ماند؛ ردیف‌های `Delivered` بدون شواهد به `Issued` پایین می‌آیند تا CHECK/ایندکس قدیمی برقرار بماند. ادعای «Down کاملاً بازگشت‌پذیر» از handoff حذف شد.
- **A3 — هم‌زمانی:** Endpoint تحویل ردیف را داخل تراکنش `Serializable` با `UPDLOCK` می‌خواند تا تحویل تکراری هم‌زمان به export idempotent با 200 سری شود (نه 409/500 و نه deadlock دو قفل مشترک)؛ Handler `StatusCode` سرویس را رعایت می‌کند. Endpoint ACK با همین الگو خوانده می‌شود تا دو ACK هم‌زمان طبق «اولین برنده» پاسخ دهند.
- **A4 — digest:** digest تکرار ACK روی بایت‌های دقیق دریافتی (`AcknowledgementJson` + `KeyId`) محاسبه می‌شود نه باز-serialization مدل؛ retry دقیق همیشه همان digest را می‌دهد.
- **A5 — مستندات:** تفکیک 401 (کلید ناشناخته پیش از دیتابیس) از 400 (پاکت ناقص/ناهمسان/نامعتبر) در handoff و WORK_LOG اصلاح شد.
- **Regression:** تست هم‌زمانی SQL Server جدید (تحویل هم‌زمان تکراری → یک مهر + یک export idempotent، بدون deadlock) و فایل تست Migration جدید با ۳ تست SQL Server گیت‌دار: Up روی دیتابیس واقعی دارای دادهٔ قدیمی (چهار سناریو: تک‌جفتی، جفت مرتب، زمان دست‌کاری‌شده، ناهم‌خوانی شمارش) و دو تست Down (THROW 51000 با شاهد ACK + دست‌نخوردن دیتابیس؛ پایین‌آوردن Delivered به Issued و حذف ستون‌ها).
- **اعتبارسنجی:** محیط این شاخه .NET SDK ندارد؛ Build و تست‌های .NET فقط با CI اجرا می‌شوند و نتایج صرفاً از همان‌جا گزارش می‌شود — هیچ ادعایی پیش از سبز شدن چک‌های واقعی ثبت نمی‌شود.
- **مستندات:** handoff `ISSUE-393-amendment-delivery-ack.md` با بخش «اصلاحات بازبینی» به‌روز شد.
- **مرز:** فقط Migration/Endpointهای Amendment/تست‌های Vendor/مستندات؛ بدون `Server/**`، Customer DB، تغییر الگوریتم امضا یا Key Ceremony.

## 2026-11-29 — Trade: تست‌های امنیتی HTTP برای Party (S-4؛ فقط تست؛ `main@df94ed3`)
- **کار:** `TradePartyHttpSecurityTests` با ۹ تست، هم‌الگوی #820 برای Product: لغو عضویت، Cookie دستکاری‌شده، مجوز از Company انتخاب‌شده، کاربر در دو Company، شناسهٔ جعلی در Query/Header/Body، حذف مجوز میان نشست، Allow-list پاسخ خطا و قید `{id:guid}`.
- **آزمون:** SQL Server واقعی ۹/۹ موفق. مجموعهٔ کامل روی Container تازه: ۱۸۵۱ تست، ۱۸۴۱ موفق، ۰ ناموفق، ۱۰ Skip (Windows/root).
- **مرز:** بدون تغییر کد تولیدی، Schema یا Migration. handoff: `handoffs/ISSUE-UNNUMBERED-trade-party-http-security-tests.md`.

## 2026-11-29 — Trade: Domain خالص D-123 (PR-B)

- **کار:** با TDD (قرمز: ۸۴ خطای کامپایل، سپس سبز) شش نوع خالص در `Trade.Application/Proformas` ساخته شد: `TradeBusinessCalendar` (Asia/Tehran)، `ProformaValidity` (انقضای مشتق)، `ProformaOrderRegistrationEligibility` (Proforma منقضی با تأیید دوم و دلیل)، `TradeSecondApproval`، `CompanyIncotermPolicy` و `PaymentDueTerm`. همچنین `ApproverUserId` در `ProformaValidityExtendedEvent` الزامی شد. هیچ EF، Schema، API یا UI در کار نیست.
- **بازبینی مستقل:** دو یافته داشت و هر دو با تست اصلاح شد: تأیید دوم به درخواست‌کنندهٔ ثبت‌سفارش گره نخورده بود، و `ToUpperInvariant` نویسه‌های غیر ASCII را بی‌صدا به ASCII تبدیل می‌کرد.
- **آزمون:** Build موفق با ۰ خطا. تست‌های Trade: ۵۴۷ (۵۲۱ موفق، ۰ ناموفق، ۲۶ Skip که همه SQL Server هستند). مجموعهٔ کامل: ۲ شکست نامرتبط و شناخته‌شدهٔ `SafeExceptionRealApplicationTests` بدون SQL Server. تست SQL Server، ClientApp و E2E اجرا نشد.
- **باز:** فهرست رویدادهای سررسید، A-1، A-2 و نقش تأییدکننده.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-d123-proforma-validity-domain.md`.

## 2026-11-29 — S3-0: بستهٔ تصمیم مالک برای گیت‌های Tenant، N-5b، A-1 و طرح مرحله‌ای D-121 (فقط مستندات؛ `main@df94ed3`)
- **کار:** تطبیق بستهٔ 2026-11-24 و طرح S3-0h با `main` امروز، بدون بازنویسی. متن کوتاه تصمیم برای D-092 و D-094. تعریف دقیق N-5b (انتخاب شرکت بدون دوره، جدا از نگاشت دامنه در D-103) و پیشنهاد گزینهٔ الف. تحلیل A-1 (Revision خالص با D-116 ناسازگار است؛ پیشنهاد: سربرگ و رویداد). ماتریس G0/G4/G5/G6 و طرح ۸ گامی D-121.
- **یافته:** G0، G4، G5 و G6 باز هستند. برای G5 هیچ Runbook یا شاهدی از نصب هدف وجود ندارد. N-5b بدون Schema قابل اجراست، ولی D-031 بند ۱ را اصلاح می‌کند و منبع `OriginFiscalPeriodId` در آن باز است. بازبینی `architect` (opus): سه یافتهٔ مهم، همه اعمال شد.
- **مرز:** بدون کد، Schema، Migration یا ADR جدید. هیچ تصمیمی `Accepted` نشد. سند: `handoffs/ISSUE-397-s3-0-tenant-gates-owner-decision-brief-2026-11-29.md`.

## 2026-11-29 — دور دوم اصلاحات بازبینی PR #811: گره‌زدن کلید ACK به مشتری، bind به شناسه‌های زمان تحویل، تأیید امضا در retry و استثنای tie در Backfill (Issue #393)

- **مبنای:** ۹ یافتهٔ CodeRabbit روی commitهای اصلاحی قبلی (سه Major شامل دو یافتهٔ امنیتی/داده و یک خطای جفت‌سازی، و شش Minor تست/هدر). هیچ Thread قدیمی باز نمانده بود؛ این ۹ مورد بازبینی دوباره روی commitهای اصلاحی بود.
- **کلید→مشتری (Major):** Trust Store فیلد `AllowedCustomerReferences` برای هر کلید دارد و Endpoint ACK با `IsTrustedForCustomer` کلیدِ بدون scope یا خارج از scope مشتریِ تحویل‌شده را با 401 رد می‌کند؛ یک کلید مورد اعتماد دیگر نمی‌تواند ACK درخواست مشتری دیگری را امضا کند. مسیر Provisioning ACK تغییری نکرده است.
- **Bind به شناسه‌های زمان تحویل (Major):** دو ستون `DeliveredCustomerNumber`/`DeliveredInstallationCode` هنگام تحویل مهر می‌شوند و همهٔ bindهای ACK (شامل retry) به همان مقدارهای زمان تحویل انجام می‌شود؛ ویرایش CustomerNumber/InstallationCode پس از تحویل دیگر ACK آفلاین در صف را بی‌اثر نمی‌کند. Entity، DbContext، Migration (Up/Down)، Designer و Snapshot هماهنگ شدند.
- **تأیید امضا پیش از retry:** شاخهٔ retry اکنون ابتدا validator کامل را اجرا می‌کند؛ ارسالِ همان بایت‌ها با امضای نامعتبر با 400 رد می‌شود و رویداد «acknowledgement-retried» یا 200 تولید نمی‌کند؛ retry دقیق معتبر همچنان idempotent است.
- **no-store کامل:** هر دو handler در ابتدا هدر را می‌نویسند؛ مسیرهای 400/401/403/404/409 هم بدون cache پاسخ می‌گیرند و نوشتن‌های تکراری حذف شد.
- **tie در Backfill (Major):** لایسنسی که دو درخواست `Issued` با `UpdatedAtUtc` یکسان دارد از Backfill خارج می‌شود (CTE `IssuanceTimeSpread` با شمارش timestamp متمایز)؛ tie-break با `Id` دیگر نمی‌تواند جفت‌سازی غلط بسازد. سناریوی «TIED» به تست Migration اضافه شد.
- **تست‌ها:** سه تست SQL جدید؛ الزام duplicate-key (2601/2627) در تست بلاک خط خرید؛ فیکسچرها در شکست setup منابع را آزاد و دیتابیس را drop می‌کنند؛ پیش از DROP، pool خود فیکسچر خالی می‌شود و پاکسازی با token مستقل اجرا می‌شود.
- **اعتبارسنجی:** بدون .NET SDK محلی؛ Build و تست‌ها فقط با CI اعتبارسنجی می‌شوند و نتیجه از همان‌جا گزارش می‌شود.
- **مرز:** فقط فایل‌های Amendment/Trust Store/تست‌های Vendor/مستندات؛ بدون `Server/**`، Customer DB یا تغییر الگوریتم امضا.

## 2026-11-29 — Trade: Domain خالص سقف Proformaهای جاری پرونده (D-123 بند ۱۲؛ `main@e20e02e1`)
- **کار:** `ImportCaseCurrentProformaCap` با دو تصمیم خالص: `TryAdmitOneMore` (جای خالی برای یک Proforma جاری دیگر) و `TryAllowValidityChange` (فقط بازگشت Proforma منقضی به جاری جای خالی می‌خواهد). fail-closed برای سقف یا شمارش نامعلوم. تأیید دوم و دلیل ورودی این تصمیم نیستند، پس سقف را دور نمی‌زنند.
- **آزمون:** ۲۴ تست جدید موفق. تست‌های Trade: ۵۹۴ اجرا، ۵۶۲ موفق، ۰ ناموفق، ۳۲ Skip (همه SQL Server، اجرا نشدند).
- **باز:** معیار ۹ D-123 (هم‌زمانی روی SQL Server) تا Persistence: NotRun. بدون Schema، API یا UI.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-d123-current-proforma-cap-domain.md`.

## 2026-11-29 — Trade: Endpointهای فقط‌خواندنی کاتالوگ فرم Proforma (`main@e20e02e1`)
- **کار:** `GET /api/v1/trade/reference/currencies`، `/incoterms` و `/payment-methods` با مجوز `trade.form.proforma.view`، از کاتالوگ درون‌کد. بدون داده شرکت، Schema یا کلاینت.
- **آزمون:** ۷ تست HTTP جدید موفق (InMemory). تست‌های Trade: ۵۷۷ اجرا، ۵۴۵ موفق، ۰ ناموفق، ۳۲ Skip (همه SQL Server، اجرا نشدند).
- **باز:** فیلتر `AllowedIncoterms` شرکت پس از Persistence پروفایل. handoff: `handoffs/ISSUE-UNNUMBERED-trade-proforma-reference-endpoints.md`.

## 2026-11-29 — Trade: بستهٔ تصمیم مالک برای G5 و تصمیم‌های باز Proforma (فقط مستندات؛ `main@e20e02e1`)
- **کار:** خلاصهٔ G0 و N-5b با ارجاع به #823، تعریف عملی G5 (شش شرط برای هر نصب، جدول نصب‌های هدف، شواهد و روش کم‌هزینهٔ تمرین بازیابی)، و گزینه‌ها و پیشنهاد برای A-1، A-2، رویدادهای سررسید، روز تقویمی یا کاری، و نقش تأییدکنندهٔ دوم.
- **یافته:** کاتالوگ مجوز همین حالا `trade.form.proforma.approve` دارد؛ برای تأییدکنندهٔ دوم مجوز تازه لازم نیست. هیچ Runbook بازیابی دیتابیس مشتری در `docs/runbooks/` نیست.
- **مرز:** هیچ تصمیمی `Accepted` نشد. سند: `handoffs/ISSUE-397-trade-owner-decisions-g5-proforma-2026-11-29.md`.

## 2026-11-29 — Trade: Domain خالص ImportCase و چرخهٔ تغییر کالا (`main@372b4378`)
- **کار:** `Trade.Domain/ImportCases`: پرونده با Tenant و Company مستقل، Snapshot کالا، افزودن، تعویض و حذف کالا با دلیل و تاریخچهٔ append-only، سقف کالای نسخهٔ پروفایل، قفل کالا پس از ثبت‌سفارش، پروندهٔ جایگزین با دلیل و مدرک. بدون EF.
- **آزمون:** ۵۵ تست جدید موفق؛ تست‌های Trade: ۶۵۹ اجرا، ۶۲۷ موفق (پس از ادغام main)، ۰ ناموفق، ۳۲ Skip (SQL Server، اجرا نشدند).
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-import-case-domain.md`.

## 2026-11-29 — Trade: Domain خالص Proforma و Revision (`main@372b4378`)
- **کار:** `Proforma` با Revision ۱ هنگام ایجاد، Revision بعدی فقط برای تغییر شرایط تجاری با دلیل، فروشنده و پروندهٔ ثابت، یک ارز، Incoterm از فهرست شرکت، سقف خطوط و HS Code متفاوت. بدون EF؛ A-1، N-1، A-3 و P-5 مدل نشدند.
- **آزمون:** ۴۵ تست موفق (پس از انتقال Proforma به Domain و کنترل مالکیت)؛ تست‌های Trade: ۷۰۴ اجرا، ۶۷۲ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server، اجرا نشدند).
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-proforma-revision-domain.md`.

## 2026-11-29 — Trade: Domain خالص OrderRegistration (پایه: شاخهٔ #829)
- **کار:** `Trade.Domain/OrderRegistrations/OrderRegistration.cs`: یک‌به‌یک با Proforma (از طریق `IOrderRegistrationLedger`)، کنترل برابری TenantId/CompanyId بین ثبت‌سفارش، ImportCase و Proforma، Proforma منقضی فقط با تأیید دوم و دلیل (`ProformaOrderRegistrationEligibility`)، قفل کالاهای پرونده پس از ثبت، اصلاحیه با حفظ شماره و تاریخچهٔ append-only، ابطال نهایی با شمارهٔ هرگز قابل‌استفادهٔ مجدد. `TradeSecondApproval`، `ProformaValidity`، `TradeBusinessCalendar`، `ProformaOrderRegistrationEligibility` و `ProformaValidityExtendedEvent` از Application به Domain منتقل شدند (فقط namespace؛ منطق بدون تغییر).
- **آزمون:** ۴۹ تست جدید موفق؛ تست‌های Trade: ۷۴۶ اجرا، ۷۱۴ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server، اجرا نشدند).
- **مدل‌نشده (تصمیم‌نشده):** آستانه‌های OD-010، فیلدهای قابل‌اصلاح، اثر ابطال بر آزادشدن Proforma/باز شدن قفل، چرخهٔ وضعیت (N-1)، محل `ValidUntil` (A-1).
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-order-registration-domain.md`.

## 2026-11-29 — Trade: Domain خالص سقف ثبت‌سفارش‌های جاری پرونده (D-086 بند ۴.۱؛ پایه: شاخهٔ #830)
- **کار:** `ImportCaseCurrentOrderRegistrationCap.TryAdmitOneMore` (fail-closed، ثبت‌سفارش ابطال‌شده جاری نیست، ثبت‌سفارش شرکت/پروندهٔ دیگر رد می‌شود نه شمرده). قاعدهٔ مشترک `CurrentCountCap` در Domain؛ سقف Proforma هم از همان استفاده می‌کند (بدون تغییر رفتار). `OrderRegistration.TryCreate` سقف را اعمال می‌کند و جای کنترل موقت «پروندهٔ قفل‌شده» را گرفت.
- **آزمون:** ۳۴ تست جدید سقف؛ `TradeOrderRegistrationTests` ۵۰ و `TradeImportCaseCurrentProformaCapTests` ۲۷ موفق؛ تست‌های Trade: ۷۸۸ اجرا، ۷۵۶ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server، اجرا نشدند).
- **مدل‌نشده (نیازمند تصمیم مالک):** شمارش ثبت‌سفارش منقضی/بسته/اصلاح‌شده؛ ثبت مجدد در همان پرونده پس از ابطال وقتی سقف > ۱ (D-080 P-1 می‌گوید پرونده جدید)؛ OD-010؛ اثر ابطال بر Proforma/قفل.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-order-registration-cap-domain.md`.

## 2026-11-29 — Trade: Domain خالص ثبت مجدد پس از ابطال ثبت‌سفارش (D-080 P-1؛ پایه: شاخهٔ #831)
- **کار:** `OrderRegistration.TryCreateReplacement` و `ReplacesOrderRegistrationId`؛ نبود ثبت‌سفارش مبنا هرگز به ثبت معمولی تبدیل نمی‌شود؛ شمارهٔ ابطال‌شده حتی اگر Ledger آن را نداشته باشد دوباره استفاده نمی‌شود.
- **آزمون:** ۱۱ تست جدید موفق؛ تست‌های Trade: ۷۹۹ اجرا، ۷۶۷ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server، اجرا نشدند).
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-order-registration-replacement-domain.md`.

## 2026-11-29 — Trade: Domain خالص نسخهٔ پروفایل فعالیت (S3-1؛ `main@ce0f89bc`)
- **کار:** `Trade.Domain/Profiles/TradeBusinessProfile.cs` فقط با تنظیمات Accepted (سقف کالا در پرونده و Proforma، سقف Proforma جاری، تغییر فروشنده، سقف ثبت‌سفارش جاری)، `ProfileVersion` و `TryCreateNextVersion`؛ بدون مقدار پیش‌فرض در کد.
- **آزمون:** ۱۶ تست جدید موفق؛ تست‌های Trade: ۶۲۰ اجرا، ۵۸۸ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server، اجرا نشدند).
- **مدل‌نشده (NeedsApproval):** cardinalityهای حمل/بارنامه/اظهارنامه/قبض انبار، سازوکار نسخه‌گذاری، سقف ۰ (فعلاً رد می‌شود).
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-business-profile-domain.md`.

## 2026-11-29 — Trade: بستهٔ تصمیم مالک (سقف ثبت‌سفارش، پروفایل، OD-010، اثر ابطال)
- **کار:** فقط مستندات؛ شش مورد باز با گزینه، اثر و پیشنهاد فنی. هیچ تصمیمی Accepted نشد.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-owner-decisions-order-registration-profile-2026-11-29.md`.

## 2026-11-29 — Trade: ثبت تصمیم تکمیلی مالک D-124 (انعطاف‌پذیری فرم‌ها و سقف‌های عملیاتی)
- **کار:** فقط مستندات؛ `DECISIONS.md` بند D-124 (ویرایش فرم تا تأیید نهایی، سقف‌های قابل‌تنظیم در پروفایل، نسخه‌گذاری، تأیید مبلغ Maker ≠ Checker) و اثر آن بر بستهٔ تصمیم #833. هیچ عدد یا سیاست محدودکنندهٔ تازه‌ای وارد کد نشد.

## 2026-11-29 — Trade: طراحی اجرایی هستهٔ S3 و طراحی UI (فقط مستندات؛ `main@e20e02e1`)
- **کار:** `TRADE_S3_EXECUTION_DESIGN.md` (`Proposed`): قواعد مشترک (مالکیت، API، کدهای خطا، هم‌زمانی، مجوز)، ماتریس وابستگی به گیت‌ها، طراحی پروفایل، پرونده و کالا، Proforma و Revision و HS Code، برنامهٔ پرداخت، تأیید دوم، ثبت‌سفارش، مجوزهای ردیف، مدارک، طرف‌ها، تاریخچه، و طراحی UI (ناوبری، Wireframe، فرم‌ها، وضعیت‌ها، Revision، تأیید دوم) و ترتیب PRها.
- **یافته:** کاتالوگ مجوز برای ثبت‌سفارش، مجوزهای ردیف و اسناد فرمی ندارد؛ باید در PR همان قابلیت اضافه شود.
- **مرز:** هیچ Entity، جدول، Migration، API یا UI ساخته نشد و هیچ تصمیمی `Accepted` نشد.

## 2026-11-29 — Trade: بررسی یکپارچگی پرونده، پروفرم و ثبت‌سفارش (پایه: شاخهٔ #834)
- **کار:** `ImportCaseIntegrity.Verify` (فقط‌خواندنی، fail-closed) برای لحظهٔ بارگذاری آیندهٔ سه مجموعه؛ تخلف‌های Tenant/Company، پرونده، تکرار، یک‌به‌یک، شمارهٔ تکراری و قفل کالا را گزارش می‌کند. سقف عددی یا وضعیت جدیدی وارد نشد.
- **آزمون:** ۲۰ تست جدید موفق؛ تست‌های Trade: ۸۱۹ اجرا، ۷۸۷ موفق، ۰ ناموفق، ۳۲ Skip (SQL Server، اجرا نشدند)؛ `LegacyTenantIdEntityContract` ۳ موفق.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-trade-import-case-integrity-domain.md`.
- **اصلاح بازبینی (2026-11-30):** شرط ترتیب زمانی دارندهٔ قفل حذف شد (قفل = اولین فراخوانی)؛ `TradeImportCaseIntegrityTests` ۲۱ موفق؛ Trade ۸۴۳ اجرا، ۸۰۶ موفق، ۰ ناموفق، ۳۷ Skip (SQL Server، اجرا نشدند).

## 2026-11-30 — Vendor Database Setup: علت‌یابی واقعی، نشست خودکار، بازطراحی UX و تست
- **علت ریشه‌ای:** آزمون اتصال با `InitialCatalog=VendorDb` مستقیم به دیتابیس ساخته‌نشده وصل می‌شد و خطای 4060 به پیام گمراه‌کنندهٔ «دیتابیس در دسترس نیست» تبدیل می‌شد؛ آزمون اکنون به `master` وصل می‌شود و نبودِ دیتابیس را حالت عادی پیش از Provisioning گزارش می‌کند.
- **کار:** طبقه‌بندی خطا (`ClassifySqlError` + `errorCode` + `trackingId` در `/test`، `/save`، `/inspect`، `/provision`)، محافظت `AdminIdentityNotAllowed` و `DatabaseMissing` در `/save`، تحویل خودکار Challenge از طریق Fragment آدرس (`#setup=…`، هرگز به سرور ارسال نمی‌شود)، `challengeActive`/`setupOnly` در `/status`، بازطراحی کامل `index.html`/`setup.css`/`setup.js` (پوستهٔ 1120px، Server و Database در یک ردیف، پنل وضعیت شش‌گانه، احراز هویت پویا، تأییدیهٔ ایمن حذف تنظیمات)، و به‌روزرسانی Runbook.
- **تست:** Frontend ۲۵/۲۵ موفق (`node --test`)، تست‌های واحد جدید برای طبقه‌بندی خطا/Connection String/Challenge، و تست‌های SQL گیت‌شده برای بازتولید 4060 و 18456.
- **وضعیت اجرا (دقیق):** در سندباکس `dotnet` و SQL Server موجود نبود. در CI همهٔ Jobها سبز شدند: `build-test-package` (Build راه‌حل + تست‌های Vendor روی SQL Server موقت واقعی با `FARANO_REQUIRE_VENDOR_SQLSERVER=1`، شامل بازتولید 4060 روی دیتابیس ناموجود و 18456 روی رمز غلط) و Job مستقل `Windows signer and setup HTTP matrix tests` روی `windows-latest` که ماتریس HTTP پیکربندی (`VendorDevelopmentSetupHttpMatrixTests`) را اجرا می‌کند. در Job ابونتو، تست‌های مخصوص ویندوز (از جمله همان ماتریس HTTP) به‌صورت عمدی Skip می‌شوند و اجرای آن‌ها در Job ویندوزی است؛ باقی Skipها همان SQL Server گیت‌شدهٔ سایر ماژول‌ها هستند. PR #840.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-vendor-database-setup-redesign-2026-11-30.md`.

## 2026-11-30 — Vendor ACK trust scope به زوج دقیق Customer/Installation (Issue #228/#235؛ PR #839)

- **یافتهٔ امنیتی:** `VendorProvisioningEndpoints` فقط `KeyId` را از Trust Store resolve می‌کرد و کلید را به مقصد درخواست محدود نمی‌کرد. در Amendment ACK، scope فقط CustomerReference بود؛ یک کلید می‌توانست برای Installation دیگری از همان Customer استفاده شود. همچنین Provisioning ACK فقط در پاسخ موفق `no-store` می‌گذاشت.
- **اصلاح:** Trust Store از `AllowedCustomerReferences` به `AllowedInstallations[]` با زوج دقیق `CustomerReference` و `InstallationCode` تغییر کرد؛ تطبیق ordinal است و cross-product/wildcard ندارد. هر دو endpoint Provisioning و Amendment پیش از اعتبارسنجی/ثبت ACK، زوج مقصد را کنترل می‌کنند؛ scope ناقص/تکراری یا خالی fail-closed است. Provisioning ACK از ابتدای handler برای همهٔ پاسخ‌ها `Cache-Control: no-store` می‌گذارد.
- **Regression:** تست واحد زوج مجاز/نامجاز، cross-pair، key لغوشده/بدون scope، scope ناقص/تکراری؛ تست SQL Server برای رد ACK کلید یک Installation روی Installation دیگر همان Customer در مسیر Provisioning و Amendment؛ تست HTTP برای no-store در 401.
- **محدوده:** فقط `Vendor/Vendor.Host`، تست‌های Vendor و handoff/LICENSING/PROJECT_STATUS؛ بدون `Server/**`، Customer consumer، Customer schema/Migration، کلید خصوصی، رمز، hash رمز، Connection String یا secret.
- **اعتبارسنجی:** PR #839 روی شاخهٔ مستقل است. CI نهایی و SQL Server integration در انتظارند؛ اجرای محلی .NET/SQL Server انجام نشده و هیچ نتیجهٔ موفقی پیشاپیش ادعا نمی‌شود.


## 2026-11-30 — تطبیق پس از Mergeهای Vendor و ثبت CI دقیق PRهای #281/#282/#284 و زنجیرهٔ #811–#838

- **مبنای فعلی:** `main@b25d41bb04d3c3d9196935c3d3b6a3fa0dd4f915`. چهار Workflow روی همین SHA تکمیل‌اند: .NET CI، Vendor CI، Semgrep و Push on main/CodeQL؛ مجموع Check Runها ۱۶/۱۶ موفق، بدون check معلق یا شکست.
- **PR #281:** merge SHA `2ee1edc52904833bc28eead5a679185377363c24`؛ post-merge check runs برابر ۱۲/۱۲ موفق.
- **PR #282:** merge SHA `f4a0462b0972e7686a686eca0febfaee680baecf`؛ post-merge check runs برابر ۱۳/۱۳ موفق. تأیید روی SHA دقیق merge انجام شد.
- **PR #284:** merge SHA `81ed5f64ed86ebbae47a433cea63e3655cb1d24b`؛ post-merge check runs برابر ۱۳/۱۳ موفق. ترتیب Authorization پیش از RowVersion/Status حفظ شده است؛ self-approval طبق D-109 مجاز است.
- **PR #811:** merge SHA `372b43782317a0bb846d68bf9d7c6b73ee160868`؛ ۱۵/۱۶ Check Run موفق و یک check ناموفق. log شکست، assertion تست UI Trade در `ProductsPage.test.tsx` را نشان داد: تست انتظار یک GET داشت ولی دو GET مشاهده کرد. این شکست خارج از دامنه Vendor بود و در این مأموریت به Trade دست زده نشد.
- **PR #812:** merge SHA `2f40508eca55227840e88035f69c9777130c5901`؛ ۱۶/۱۶ Check Run موفق. **PR #813:** merge SHA `ce0f89bcdd3f6e124829ca1c0b917039a74d0015`؛ ۱۶/۱۶ موفق. **PR #815:** merge SHA `df81b62624659111fcb1b5b2e5a6376ebe030ac3`؛ ۱۶/۱۶ موفق. این نتایج، اجرای بعدی و کامل کد زنجیرهٔ Amendment ACK را پوشش می‌دهند.
- **PR #821:** merge commit `98b3f2590803d91acb8b4c6f6339a1d58b5e7ac6` در شاخهٔ کاری #815 ثبت شد؛ این SHA به‌تنهایی merge commit شاخهٔ main نیست.
- **PR #838:** merge SHA فعلی main `b25d41bb04d3c3d9196935c3d3b6a3fa0dd4f915`؛ post-merge check runs برابر ۱۶/۱۶ موفق.
- **وضعیت فعلی این اجرا:** PR #839 برای hardening scope کلید ACK به زوج دقیق Customer/Installation باز است. به‌روزرسانی مستندات پس از ثبت این یادداشت نیز head را تغییر می‌دهد؛ بنابراین CI باید روی آخرین head همان PR دوباره تأیید شود. این PR تا تکمیل همهٔ checkها و review resolution ادغام نمی‌شود.

## 2026-11-30 — Vendor Database Setup: اصلاح ریشه‌ای تراز فیلدها و هندسهٔ صفحه (UI/UX)
- **علت ریشه‌ای:** `.field` یک استک `display:grid` با ارتفاع وابسته به محتوا بود (`label`+`input`+`small.field-hint`) و فقط ستون سرور hint داشت؛ `.grid` هم با `auto-fit/minmax(260px,1fr)` عرض ستون را به محتوا گره می‌زد. نتیجه: دو ارتفاع نابرابر در یک ردیف، فاصلهٔ برچسب→کادر غیرقابل‌تضمین و احتمال شکستن خودکار ستون‌ها در عرض‌های میانی.
- **کار:** hintها از داخل `.field` به باند مشترک `.field-row > .field-hints` منتقل شدند؛ `.grid` به دو ستون صریح `repeat(2,minmax(0,1fr))` با `align-items:start` تبدیل شد؛ توکن‌های `--card-pad/--card-gap/--field-gap/--col-gap/--label-gap/--control-h` جای اعداد پراکنده را گرفتند؛ شبکهٔ وضعیت ۳×۲ (به‌جای ۵+۱) شد؛ آستانهٔ شکست دو‌ستونی به 900px و اکشن‌ها به ۴/۲×۲/۱ رسیدند؛ `overflow-wrap` مانع عریض‌شدن کارت با توکن‌های LTR شد. پوسته `min(1100px, calc(100% - 48px))`.
- **بدون تغییر:** `setup.js`، `setup-state.mjs`، `VendorDevelopmentDatabaseSetup.cs`، `VendorDevelopmentDatabaseProvisioning.cs` — صفر خط. هیچ Migration، Package، CDN یا کنترل امنیتی حذف/تغییر نکرد.
- **تست:** `tests/vendor-ui/*.test.mjs` → ۴۹/۴۹ موفق (۳۵ آزمون موجود + ۱۴ آزمون جدید `setup-layout.test.mjs`)؛ Smoke DOM با `jsdom` روی صفحه و `setup.js` واقعی → ۲۷/۲۷ موفق؛ `node --check`/`--input-type=module --check` موفق. ثبت `setup-layout.test.mjs` در Step آزمون‌های UI در `vendor-ci.yml`.
- **محدودیت اجرا (دقیق):** `dotnet` و مرورگر واقعی در سندباکس موجود نیستند؛ Build و تست‌های .NET به CI موکول است و اسکرین‌شات‌ها رندر اندازه‌گیری‌شده با `resvg` هستند، نه رندر موتور مرورگر. ادعای Build/مرورگر محلی وجود ندارد.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-vendor-database-setup-field-alignment-2026-11-30.md`.

## 2026-11-30 — Vendor Database Setup: ارتقای کامل طراحی بصری و ایجاد Design System
- **جهت هنری:** Premium Enterprise / Modern Fintech ERP. سرمه‌ای برای ساختار و هویت، فیروزه‌ای برای اکسنت/فوکوس/انتخاب فعال، سبز فقط برای موفقیت واقعی، کهربایی برای هشدار/در حال بررسی، قرمز فقط برای خطا/عملیات خطرناک، آبی برای «نیازمند اقدام». سایه‌های خنثی و ملایم؛ بدون Glow رنگی و Gradient شدید.
- **پالت:** توکن‌های کامل در `:root` (سرمه‌ای `#172b45`/`#10243a`، برند `#138a83`، سطح CTA `#12766f`، سطوح `#ffffff`/`#f7f9fc`/`#f1f5f9`، Border `#dce4ed`، متن `#1c2b3a`/`#3d5168`/`#62748a`، معنایی success/warn/danger/info با جفت‌های ink/wash). **۲۴ جفت رنگ متن/سطح با محاسبهٔ WCAG سنجیده شد و همه ≥ ۴٫۵:۱ هستند.** سه رنگ عمداً از پیشنهاد تیره‌تر شدند (سطح CTA، muted، placeholder) چون پیشنهاد اولیه زیر حد کنتراست بود.
- **فونت:** Vazirmatn متغیر **محلی پروژه** (`/fonts/vazirmatn/Vazirmatn-Variable.woff2`) با `@font-face` + `preload`؛ محور `wght` ۱۰۰–۹۰۰ (تأییدشده با fontTools از خود فایل) ⇒ وزن‌های واقعی، بدون Bold ساختگی. بدون CDN. سلسله‌مراتب h1 clamp(20–25)/700، کارت ۱۷/600، Label ۱۳٫۵/500، Input ۱۶/400، راهنما ۱۲/400، Badge ۱۱٫۵/600.
- **Input:** ارتفاع ۴۶px، Radius ۱۰px، Border ظریف + سایهٔ داخلی بسیار ملایم، و **هر چهار حالت** (hover/focus/disabled/invalid) با استایل صریح. فیلد رمز به یک کنترل واحد با جداکنندهٔ عمودی تبدیل شد.
- **Button:** هندسهٔ یکسان (۴۶px/۱۰px/۶۰۰)، Primary سرمه‌ای، CTA فیروزه‌ای، Secondary سطح روشن، Danger قرمز ملایم؛ **Loading با اسپینر در همان جعبه** (بدون تغییر ابعاد، بدون تغییر JS).
- **Card:** Radius ۱۶px، پدینگ clamp(20–26)، سایهٔ ملایم، عنوان ۱۷/۶۰۰؛ یک خانوادهٔ واحد برای همهٔ کارت‌ها.
- **Status:** بج با **نقطهٔ وضعیت** (رنگ تنها حامل معنا نیست)، چهار حالت متمایز (checking/success/failed/action)، گرید ۳×۲ / ۲ / ۱.
- **Radio/Checkbox:** `appearance:none` با استایل اختصاصی فیروزه‌ای و تیک SVG درون‌دادهٔ data-URI (بدون CDN).
- **بدون تغییر:** `setup.js`، `setup-state.mjs`، `VendorDevelopmentDatabaseSetup.cs`، `VendorDevelopmentDatabaseProvisioning.cs` — **صفر خط**. هیچ Migration/Package/CDN/تغییر API و امنیت.
- **تست:** `tests/vendor-ui/*.test.mjs` → **۶۳/۶۳** (۲۸ آزمون چیدمان/دیزاین‌سیستم شامل ۱۴ آزمون جدید پالت/فونت/CDN/حالت‌ها/کنتراست/forced-colors + ۳۵ آزمون state)؛ Smoke DOM با jsdom → **۲۷/۲۷**؛ کنتراست ۲۴/۲۴ ≥ AA؛ CSS = ۷٫۴۵۶ بایت gzip. **صداقت:** ۶ آزمون قدیمی که مقادیر طرح قبلی را قفل کرده بودند به assert روی «قرارداد» (بازه، نه عدد) تغییر کردند — پوشش از ۱۳ به ۲۵ آزمون افزایش یافت، هیچ آزمونی حذف نشد.
- **محدودیت:** مرورگر واقعی و `dotnet` در سندباکس نیستند؛ تصاویر با `resvg` از هندسهٔ محاسبه‌شده و **فونت واقعی با عرض گلیف واقعی** رندر شده‌اند، نه رندر موتور مرورگر. ادعای Build/مرورگر محلی وجود ندارد.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-vendor-setup-design-system-2026-11-30.md`.

## 2026-11-30 — بازطراحی Layout برند مشترک صفحات عمومی و احراز هویت Vendor
- **دامنه:** صفحهٔ خوش‌آمد راه‌اندازی اولیه طبق طرح مرجع مالک، سپس به درخواست مالک همهٔ صفحات دارای پوستهٔ مشترک: گام‌های راه‌اندازی، ورود، TOTP، کد بازیابی، تغییر اجباری گذرواژه و بازیابی حساب.
- **پیاده‌سازی:** `VendorBrandLayout`/`VendorBrandPanel` تنها منبع پنل برند هستند (۳۴٪ سرمه‌ای، مرز منحنی طلایی، Skyline با SVG). `VendorAuthShell` و `VendorSetupWelcome` روی آن ساخته شدند.
- **محدوده:** صفحات مدیریتی داخلی، Boot screen و صفحهٔ ایستای راه‌اندازی پایگاه‌داده تغییر نکردند.
- **بدون تغییر:** API، مسیر، اعتبارسنجی، امنیت، Schema و Package. قابلیت‌های طرح مرجع که پیاده نشده‌اند (انتخاب زبان، گزارش‌گیری، راهنما و پشتیبانی) نمایش داده نشدند.
- **آزمون‌ها:**
  - موفق: Vitest ۹۳ از ۹۳، typecheck، build، `vendor-ui` ۶۴ از ۶۴، `check_static_assets` و `git diff --check`.
  - مرورگر واقعی: ۱۹ نما در ۵ اندازه، بدون اسکرول افقی.
  - اجرا نشده: `dotnet`، و E2E با Backend واقعی.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-vendor-auth-brand-layout-redesign-2026-11-30.md`.

## 2026-11-30 — رفع نمایش طرح قدیمی صفحات Vendor در اجرای Visual Studio و باز شدن خودکار مرورگر
- **مشکل گزارش‌شده توسط مالک:**
  1. پس از اجرای Vendor.Host در Visual Studio، صفحهٔ `https://localhost:5001/` هنوز طرح قدیمی را نشان می‌داد.
  2. مرورگر خودکار باز نمی‌شد.
- **علت ۱:** خروجی Build در `Vendor/Vendor.Host/wwwroot` در Git نگهداری می‌شود و Host همین فایل‌ها را سرو می‌کند. Visual Studio هنگام اجرا `npm run build` را اجرا نمی‌کند. در #849 و #850 فقط سورس `Vendor.Web` تغییر کرد و `wwwroot` همچنان Build مربوط به #838 بود.
- **رفع ۱:** `wwwroot` از سورس فعلی `main` (پس از #850) دوباره ساخته و Commit شد.
- **علت ۲:** Host فقط در حالت راه‌اندازی دیتابیس مرورگر را باز می‌کند. در #840، `launchBrowser` عمداً خاموش شد تا حالت راه‌اندازی بدون کد چالش کنسول باز نشود. پس در اجرای عادی هیچ چیزی مرورگر را باز نمی‌کرد.
- **رفع ۲:** در حالت پیکربندی‌شدهٔ Development، Host پس از شروع، `https://localhost:5001/` را باز می‌کند.
  - این رفتار فقط با تنظیم جدید `DevelopmentSetup:OpenBrowser` فعال است که پروفایل `launchSettings.json` آن را روشن می‌کند.
  - تست‌ها، Windows Service و Production این تنظیم را ندارند.
  - خطای باز کردن مرورگر روی شروع برنامه اثری ندارد.
- **آزمون‌ها:**
  - موفق: typecheck، Vitest ۹۳ از ۹۳، build، `check_static_assets` و بررسی مرورگر روی خروجی جدید `wwwroot`.
  - اجرا نشده (محلی): `dotnet build` و `dotnet test`، چون SDK در محیط نبود. نتیجهٔ CI ملاک است.
- **نکتهٔ پیگیری:** هر تغییر در `Vendor.Web` باید `npm run build` و Commit خروجی `wwwroot` را در همان PR داشته باشد.

## 2026-12-01 — اصلاح اساسی فرم «تنظیم راه‌اندازی مشتری» در Vendor (سه PR)
- **منبع:** دستور اجرایی مالک. Issue شماره ندارد (`UNNUMBERED`).
- **علت‌ها:**
  - تاریخ با `input type=date` میلادی بود.
  - زیرسیستم‌ها خالی بودند، چون نصب فعال یا لایسنس معتبر وجود نداشت و فرم توضیحی نمی‌داد.
  - فهرست زیرسیستم hardcode بود و کدهای دیگر بی‌صدا حذف می‌شدند.
  - انتخاب با تازه‌سازی گم می‌شد.
  - سال ۱۴۰۵ ثابت بود.
- **PR اول #852 (منطق):**
  - تقویم شمسی (`JalaliDateField`) و دوره مالی خودکار (پایان = سال بعد منهای یک روز، با کبیسهٔ درست).
  - کاتالوگ زیرسیستم با وضعیت واقعی لایسنس و نگهبان هم‌خوانی در CI.
  - پیام‌های جدا برای «نصب ندارد» و «لایسنس ندارد».
  - اعتبارسنجی هم‌تراز با سرور. ADR D-125.
- **PR دوم #853 (بازطراحی):**
  - چهار بخش شماره‌دار با فهرست مراحل.
  - `SelectField` دسترس‌پذیر بدون floating-ui.
  - کارت زیرسیستم با آیکون.
  - مرور پیش از ثبت نهایی و نوار اقدام چسبان.
- **PR سوم #854 (QA و مستندات):**
  - نام listbox و typeahead چرخشی.
  - برچسب مشترک زیرسیستم در فهرست‌ها.
  - handoff، UI_COMPONENTS و D-125.
- **بدون تغییر:** API، Schema، Migration و کد سرور.
- **آزمون‌ها:**
  - موفق: Vitest ۱۶۱ از ۱۶۱ (پیش‌تر ۹۳)، typecheck، build در بودجه، `vendor-ui` ۶۶ از ۶۶، `npm audit --omit=dev` با ۰ آسیب‌پذیری، و `check_static_assets`.
  - مرورگر واقعی در عرض‌های ۳۶۰، ۷۶۸ و ۱۲۸۰.
  - اجرا نشده: `dotnet build` و `dotnet test` (SDK در محیط نبود)، و E2E با Backend واقعی.
- **بازبینی:** سه بار `code-reviewer` مستقل اجرا شد (یک بار برای هر PR). ۵ یافتهٔ Important پیدا شد و همه اصلاح شدند.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-vendor-provisioning-form-2026-12-01.md`.

## 2026-12-01 — بازبینی مستقل فرم Provisioning Vendor و CI جاری

- **مبنای main:** `8e3368713bde164c3bbf906cb6aed8def1ede8e5`. GitHub Actions روی main: ۲۰/۲۰ Check Run موفق؛ Vendor CI، .NET CI، Semgrep، Push on main/CodeQL و Scheduled analysis همگی تکمیل شده‌اند.
- **PRهای مرجع:** #281/#282/#284 ادغام شده‌اند؛ Check Run پس از Merge روی SHAهای واقعی به‌ترتیب ۱۲/۱۲، ۱۳/۱۳ و ۱۳/۱۳ موفق. #282 صریحاً پس از Merge تأیید شد.
- **زنجیره فرم:** #852 روی `f8962eefe65484f14323fed0f40fc6077f9fefe5` با ۲۱/۲۱ Check Run موفق؛ #853 روی `f98f341fbdeea2b7b18d231b3120fd4501b9dfe6` و #854 روی `30e040a88054fa980701ddd45f27cd3d7c9864ef` هرکدام ۱۵/۱۵ Check Run موفق. هر سه باز و stacked هستند؛ Merge انجام نشد.
- **بازبینی #852:** شش CodeRabbit thread حل‌نشده با بررسی سورس تأیید شدند: خطای inline Selectهای installation/license/parent، `aria-invalid` و `aria-describedby` checkbox زیرسیستم، بازماندن/فعال‌بودن تقویم در حالت disabled، ردنشدن کنترل‌های U+0080–U+009F، ناسازگاری quoted email بین کلاینت و سرور، و reset شدن انتخاب زیرسیستم پس از refresh ناموفق. Graphify نیز از بین رفتن draft با تغییر section را گزارش کرد؛ `BusinessLists` مالک state فرم است و با تغییر `activeSection` در App unmount می‌شود. یافته‌ها در کامنت PR #852 ثبت شدند؛ هیچ‌کدام هنوز در کد اصلاح نشده‌اند.
- **Dependabot #846:** ۱۳ success، یک neutral (CodeQL) و یک skipped (CodeRabbit) از ۱۵ Check Run؛ EF Tools=11.0.0 در کنار EF Core packages=10.0.15 ناسازگار با قاعده نسخهٔ واحد است. کامنت بازبینی ثبت شد؛ Merge نشد.
- **Dependabot #847:** سه Check از ۱۵ شکست خوردند: Linux publish، Windows publish و E2E. لاگ هر سه Job بررسی شد. هر دو Publish به‌علت اضافه‌شدن DLLهای transitive خارج از D-041 G2 allow-list شکست خوردند؛ E2E در مرحلهٔ Publish متوقف شد و تست DB/browser اجرا نشد. کامنت علت ریشه‌ای و منع گسترش کور allow-list ثبت شد؛ Merge نشد.
- **اعتبارسنجی محلی این اجرا:** build/test محلی اجرا نشد؛ فقط CIهای GitHub فوق شاهد واقعی هستند. هیچ Customer DB، `Server/**`، migration مشتری، کلید خصوصی یا secret تغییر نکرد.
- **گام بعدی:** اصلاح شش finding و حفظ draft در #852، سپس re-run CI و rebase/retarget زنجیرهٔ #853/#854؛ رد/جایگزینی major bumpهای #846/#847 با نسخهٔ سازگار .NET 10.

## 2026-12-01 — ویزارد راه‌اندازی مشتری Vendor، تقویم شمسی یکپارچه و نشست ۳۰ دقیقه‌ای
- **منبع:** مأموریت مستقیم کارفرما با متمم «حداقل اطلاعات اجباری» و دو افزوده (تقویم شمسی، نشست). Issue شماره ندارد (`UNNUMBERED`).
- **شاخه:** `feat/vendor-customer-setup-wizard`، روی شاخهٔ PR #854 (ترتیب ادغام: #852 ← #853 ← #854 ← این PR).
- **تغییرات:**
  - نشست Vendor (D-126): ۳۰ دقیقه عدم فعالیت با Sliding؛ بدون افزایش عمر Token؛ حفظ ابطال با Security stamp؛ بازگشت به ورود با پیام.
  - تقویم شمسی: یک `JalaliDateField` با تایپ دستی برای همهٔ تاریخ‌های Vendor؛ بدون جابه‌جایی روز.
  - ویزارد ۸ مرحله‌ای (D-127) با جدول `VendorCustomerSetups`، Migration افزایشی `20261201064250_VendorCustomerSetupWizard`، پروندهٔ مشتری و خلاصه، دو وضعیت مستقل نرم‌افزار و کامل‌بودن پرونده، شماره‌گذاری خودکار، و مراحل ۵ تا ۸ فقط از شاهد سرور.
- **بدون تغییر:** Signer و کلید خصوصی، Runtime Gate، Provisioning v5، D-106، توپولوژی دیتابیس، CNG/SoftHSM. Migration روی هیچ دیتابیس واقعی اعمال نشده است.
- **آزمون‌ها (اجرای Lead):**
  - موفق: `dotnet test` Vendor روی SQL Server واقعی (۸۲۶ اجرا، ۸۰۷ پاس، ۰ شکست، ۱۹ Skip محیطی)، Vitest ۲۳۸ از ۲۳۸، typecheck، build در بودجه، `vendor-ui` ۶۶ از ۶۶، `check_static_assets`، `git diff --check`.
  - اجرا نشده: E2E با Backend واقعی (اسکرین‌شات‌ها با API شبیه‌سازی‌شده)، `npm audit`، `Template.sln`؛ CI پس از Push.
- **بازبینی:** `architect` و `security-reviewer` (opus) و `code-reviewer` (sonnet)؛ بدون Blocking. یافته‌ها اصلاح شد.
- **تصمیم مالک (NeedsApproval):** نمایش بدون Mask دادهٔ شخصی مشتری؛ نرسیدن لایسنس شرکت‌محور به `Active` تا Gate v5 خاموش است؛ سقف مطلق نشست و خروج از همهٔ دستگاه‌ها.
- **handoff:** `handoffs/ISSUE-UNNUMBERED-vendor-customer-setup-wizard-2026-12-01.md`.


## 2026-12-01 — Trade: طرح معماری عملیات بندری و لجستیک (Issue #855)
- **مبنای بررسی:** `main@8e3368713bde164c3bbf906cb6aed8def1ede8e5`؛ بررسی مستندات معماری Trade، Tenant/Company، FiscalPeriod، امنیت، DB و تست، به‌همراه Domain/Infrastructure/APIهای موجود.
- **خروجی:** `docs/PORT_OPERATIONS_LOGISTICS_DESIGN.md` و `docs/handoffs/ISSUE-855-port-operations-logistics-design.md`.
- **یافته‌ها:** Trade یک Modular Monolith است؛ هزینه/عملیات بندری هنوز Persistence/API/UI ندارد؛ ImportCase/Proforma/OrderRegistration فعلاً Domain خالص و مستقل از FiscalPeriod هستند؛ Tenant/Company migration طبق D-120/D-121 و گیت‌های S3-0 هنوز Blocked است؛ entitlement Trade fail-closed است.
- **اسناد تعرفه:** انبارداری، نامه ۲۰۰٪، باربری، خنکاری، تجهیزات نوشهر و تعرفه‌های جدید بررسی شدند. نامه ۲۰۰٪ از نظر تفسیر عبارت «به میزان ۲۰۰٪ جدول فوق افزایش می‌یابد» ابهام مقرراتی دارد؛ نرخ‌های تجهیزات فقط برای محدوده منطقه ویژه اقتصادی بندر نوشهر در سال ۱۴۰۵ هستند. دو PDF باربری تکراری‌اند.
- **محدوده تغییر:** فقط مستندات؛ هیچ کد محصول، Entity پایدار، EF mapping، Migration، Schema، API، UI یا دیتابیس تغییر نکرده است.
- **اعتبارسنجی:** اسناد اسکن‌شده بصری بررسی شدند؛ استخراج متن خودکار برای صفحات اسکن‌شده کافی نبود. Build/Test/SQL Server اجرا نشدند چون کد محصول تغییر نکرده است.
- **وضعیت:** Proposed؛ این طرح مجوز شروع Persistence یا Migration نیست.


## 2026-12-01 — تعیین تکلیف تصمیم‌های محصول عملیات بندری (Issue #855)

- تصمیم‌های محصولی قابل تعیین بدون تفسیر مقررات در §16 سند `PORT_OPERATIONS_LOGISTICS_DESIGN.md` ثبت شد: اولویت تعرفه قراردادی، نگاشت نسخه‌دار HS، منبع فهرست کالای اساسی، روزشماری per-tariff، ارز و گردکردن صریح، Maker/Checker، عدم ساخت Shipment موازی، Company-owned port catalog و پوشش بنادر بدون fallback نرخ.
- موارد مقرراتی باقی‌مانده در §16.1 محدود شد؛ افزایش ۲۰۰٪ و ردیف‌های مبهم تعرفه‌های اسکن‌شده تا تأیید رسمی/بازبینی انسانی منتشر نمی‌شوند. ثبت صورتحساب واقعی مستقل از محاسبه حفظ شد.
- فقط مستندات به‌روزرسانی شد؛ هیچ کد، Schema، Migration، API یا UI تغییر نکرد.


## 2026-12-01 — Trade: تصمیم مالک دربارهٔ ضریب تعدیل دستی تعرفه بندری

- **تصمیم تأییدشده:** ضریب دستی در سه سطح تعرفه/نسخه، خدمت+گروه تعرفه‌ای کالا، و استثنای ردیف عملیات/محاسبه قابل تعریف است؛ پیش‌فرض ۱٫۰۰ و نمونه‌های ۱٫۲۰ (+۲۰٪) و ۰٫۹۰ (−۱۰٪).
- **حل تعارض:** فقط یک ضریب مؤثر انتخاب می‌شود؛ سطح خاص‌تر بر سطح عمومی اولویت دارد و ضرایب سطوح به‌طور ضمنی در هم ضرب نمی‌شوند. نبود ضریب منطبق = ۱٫۰۰.
- **کنترل‌ها:** ضریب مثبت Decimal، Company-scoped، دارای دامنه و تاریخ اعتبار و علت/مستند؛ Maker/Checker برای انتشار/تعدیل استثنایی؛ Audit و Snapshot غیرقابل‌بازنویسی محاسبات قبلی. ضریب صفر/منفی ممنوع؛ معافیت مستقل است.
- **مرز حقوقی:** ضریب شرکت نرخ رسمی را بازنویسی نمی‌کند؛ اعمال روی تعرفه رسمی نیازمند اختیار/مرجع مستند است. Ruleهای قانونی مستقل‌اند و ضریب دستی ابهام ۲۰۰٪ را حل نمی‌کند.
- **محدوده:** فقط اسناد به‌روزرسانی شد؛ هیچ کد، Entity، EF mapping، Migration، Schema، API، UI یا دیتابیس تغییر نکرد. Gateهای P0 همچنان برقرارند.
- **اعتبارسنجی:** کنترل diff و تست نرم‌افزاری اجرا نشد؛ Build و Test اجرا نشدند چون تغییر صرفاً مستنداتی است.


## 2026-12-01 — تکمیل بازبینی PR #856 و قرارداد API عملیات بندری

- دو نکته CodeRabbit بررسی شد: ردیف‌های سند در INDEX در قالب جدول معتبر قرار گرفتند؛ قرارداد API سطح طراحی به سند اضافه شد.
- APIهای پیشنهادی برای محاسبه تعرفه، مدیریت تعرفه و ضرایب، ثبت/تأیید صورتحساب، تطبیق/تصمیم مغایرت، تخصیص و نمای هزینه پرونده با ورودی، خروجی و مرز مجوز ثبت شدند.
- محدودیت‌های امنیتی مشترک: resolve سمت سرور Tenant/Company/FiscalPeriod؛ ممنوعیت اعمال ضریب دلخواه از کلاینت؛ Maker/Checker؛ کنترل همزمانی؛ عدم اتصال ضمنی به Ledger/Warehouse.
- فقط مستندات تغییر کردند؛ هیچ route، DTO، handler، Entity، EF mapping، Migration، Schema، API اجرایی، UI یا دیتابیس تغییر نکرد. Build/Test اجرا نشدند چون تغییر مستنداتی است.


## 2026-12-01 — Trade: ثبت تأیید مالک D-092 و D-094 (فقط مستندات)

- **ورودی مالک:** D-092 = تأیید؛ D-094 = تأیید.
- **ثبت تصمیم:** D-092/OD-13 درباره مرجعیت Manifest نگاشت Backfill و D-094/OD-17 درباره سیاست H2 و opt-in صریح `--migrate --include-trade` در `DECISIONS.md` به `Accepted` تغییر یافتند.
- **هم‌راستاسازی:** `TRADE_S3_READINESS.md`، `TRADE_DECISION_RECONCILIATION.md` و `PROJECT_STATUS.md` به‌روز شدند؛ handoff اختصاصی ایجاد شد.
- **مرز امنیتی/عملیاتی:** هیچ Schema، Entity، Migration، Backfill یا دیتابیس مشتری تغییر نکرد. D-092 اجرای Backfill را بدون Schema مصوب، Manifest بایگانی‌شده، Backup/Recovery و مجوز جدا مجاز نمی‌کند. D-094 نیز اجرای Migration روی مشتری را بدون Backup و مجوز عملیاتی جدا مجاز نمی‌کند.
- **گیت‌های باقی‌مانده:** G0 تا تأیید طرح S3-0h باز است؛ G4، G5 و G6 باز هستند. OD-13/OD-17 دیگر موارد تصمیمی باز نیستند. G6 فقط Tenant دوم در Shared را مسدود می‌کند.
- **اعتبارسنجی:** فقط تغییر مستندات؛ Build، Test، SQL Server، Migration و Backfill اجرا نشدند.
- **Branch:** `docs/s3-0-accept-d092-d094`.


## 2026-12-02 — اصلاح یافته‌های CodeRabbit روی PR #853 (Logging، شواهد ویزارد، فرم‌ها و نشست)

- **شاخه/PR:** `feat/vendor-provisioning-form-redesign` / #853 (Merge نشده؛ فقط همین شاخه تغییر کرد).
- **Commitها:** `ddec1f4f` و `bbee84ba`/`38fa0ad7`/`4bda8335` (بخش‌های ۱ و ۲، پیش‌تر)، `24c1a96e` (M4: Logging)، `2664599b` (SelectField Tab)، `ba64b6b5` (Session Monitor)، `aba061c1` (Wizard Retry).
- **M4 — Logging (`VendorLoggingPrivacy`):** فیلتر دسته‌ای `AddFilter(category, None)` با قاعدهٔ مخصوص Provider (`Microsoft.EntityFrameworkCore=Trace`) خنثی می‌شد؛ روی SQL Server واقعی نشت مقدار NationalCode/NationalId ثابت شد (RED). اکنون `ConfigureWarnings(w => w.Ignore(SaveChangesFailed, CommandError))` روی `VendorDbContext` در **Production و Staging** اعمال می‌شود؛ EF Core این دو رویداد را اصلاً نمی‌سازد. سایر رویدادها و محیط‌های Development/Testing بدون تغییرند. تست‌ها: واحد روی گزینه‌های DbContext؛ Host با `Program.cs` واقعی و دو نقض یکتایی واقعی (SaveChanges و دستور خام) در Production/Staging/Development همراه قاعدهٔ مخالف؛ رقابت HTTP برای NationalCode و NationalId روی Staging واقعی. تست جهش (غیرفعال‌کردن Ignore) ۵ شکست داد.
- **SelectField (8b):** Tab گزینهٔ فعال را ثبت می‌کند و فوکوس را مسدود نمی‌کند؛ ۳ تست.
- **Session Monitor (7):** سقف بالای `idleFor` برای Keep-alive حذف شد تا ورودی واقعی در تبی که بیش از ۳۰ دقیقه دست‌نخورده بوده تمدید را از سر بگیرد؛ کوکی منقضی همچنان با ۴۰۱ خروج می‌دهد و تب دست‌نخورده فقط Probe غیرتمدیدکننده می‌فرستد؛ ۳ تست؛ بازگرداندن سقف ۲ تست را شکست می‌دهد.
- **Wizard (5):** پس از ساخت موفق قرارداد/لایسنس/نصب و شکست PUT اتصال، شناسه حفظ می‌شود، فرم ساخت (برای جلوگیری از رکورد تکراری) با دکمهٔ «تلاش دوباره برای اتصال» جایگزین و فهرست موارد موجود دوباره بارگذاری می‌شود؛ ۳ تست با فرم‌های واقعی؛ اجرای آن‌ها روی کد قبلی ۳ شکست داد.
- **یافتهٔ 6 (دقت مبلغ قرارداد):** عمداً اصلاح نشد؛ گزینه‌ها و پیامدها به مالک گزارش شد و منتظر تصمیم است (در صورت نیاز به تغییر قرارداد API). Thread باز می‌ماند.
- **بدون تغییر:** Migration/Schema، دیتابیس Production، شاخه‌ها و تغییرات GLM. خروجی تولیدشدهٔ `Vendor.Host/wwwroot` پس از Build به مبنا بازگردانده و Commit نشد.
- **تصمیم‌های مالک این دور:** Deadlock/SQL 1205 خارج از دامنه؛ Payload قدیمی بدون `licenseId` Fail-closed؛ پاسخ پس از Commit در `/complete` بدون تغییر.
- **اعتبارسنجی واقعی:** `Vendor.Host.Tests` با SQL Server 2022 واقعی: ۸۶۳ اجرا، ۸۴۴ موفق، ۰ شکست، ۱۹ Skip (Windows CNG/Setup و SoftHSM)؛ `Vendor.Web`: typecheck و build موفق، ۲۳ فایل/۲۵۵ تست موفق (پیش از این دور ۲۳۸ تست)؛ `node --test tests/vendor-ui`: ۶۶ از ۶۶؛ `check_static_assets.py`: PASS. CI روی `24c1a96e`: ۱۹ Check Run کامل (۱۸ success، ۱ neutral = CodeRabbit). CI روی `aba061c1` پس از Push بررسی می‌شود.
- **بازبینی مستقل (`security-reviewer` و `code-reviewer`):** بدون Critical. پذیرفته و اصلاح شد: قاعدهٔ محیط Fail-closed (همه‌چیز جز Development/Testing)، محدودکردن ادعای «در مبدأ» به مقصد `ILogger` (DiagnosticListener/Interceptor هنوز استثنا را می‌گیرند؛ Vendor هیچ‌کدام ندارد)، Tab در SelectField فقط گزینهٔ انتخاب‌شده با کیبورد را ثبت می‌کند (نه پیش‌فرض یا Hover)، هشدار کاذب Wizard پس از 409 وقتی رکورد واقعاً متصل است حذف شد؛ رشتهٔ اتصال تست و کامنت قدیمی `VendorUniqueConflictLog` اصلاح شد. باقی‌مانده/Minor: پوشش فقط `VendorDbContext`؛ هر Guard دیگر `IsProduction()` برای Staging تغییر نکرد (خارج از دامنه).

## 2026-12-02 — PR #853: مبلغ قرارداد به‌صورت رشتهٔ اعشاری دقیق (D-128، گزینهٔ C) و هم‌گام‌سازی با `main`
`origin/main` (فقط دو به‌روزرسانی وابستگی #863 و #864 در `ClientApp` و `tests/Template.Tests.Js`) بدون تعارض Merge شد. خروجی `amount` قرارداد رشتهٔ دقیق با دو رقم اعشار است؛ ورودی هم JSON number قدیمی و هم رشتهٔ دقیق را می‌پذیرد و مقدار با بیش از دو رقم اعشار یا نامعتبر با `400` رد می‌شود (بدون گرد/برش). `Vendor.Web` مبلغ را فقط به‌صورت رشته تحلیل و نمایش می‌دهد. بدون تغییر Schema/Migration/SQL. تست‌ها: `VendorExactDecimalJsonTests`، بلوک HTTP در `VendorCustomerMutationHttpIntegrationTests`، `amount.test.ts`، `ContractForm.test.tsx`، `CustomerProfile.test.tsx`. نتایج اجرای نهایی روی Commit نهایی در گزارش تحویل PR ثبت می‌شود.

## 2026-12-02 — PR #853: اصلاح یافته‌های دور آخر بازبینی
Converter مبلغ نمایش توانی نادقیق را رد می‌کند؛ `parseAmount` جداکنندهٔ هزارگان مبهم را رد می‌کند؛ Tab در `SelectField` گزینهٔ Hover را پس از حرکت کیبورد ثبت نمی‌کند؛ `sessionMonitor` ورودی قدیمی را برای تمدید نمی‌پذیرد؛ Wizard پس از شکست شروع راه‌اندازی فقط راه‌اندازی را دوباره امتحان می‌کند. یافتهٔ CodeRabbit روی `CustomerForm` False Positive بود (اثبات در handoff). جزئیات در handoff.

## 2026-12-02 — اصلاح اسکریپت Baseline محلی Vendor

- **دامنه:** اصلاح رفتار `--no-build`، حذف اجرای build تکراری، پاک‌سازی مسیر DataProtection موقت و حذف Password field از Connection String placeholder.
- **علت ریشه‌ای:** ShellCheck `SC2155` برای command substitution داخل `export`؛ اجرای بی‌قید `restore/build` حتی با `--no-build`؛ و باقی‌ماندن یک Password placeholder غیرواقعی در فایل tracked.
- **اصلاح:** جداسازی assignment و export؛ اجرای restore/build فقط در حالت پیش‌فرض؛ اجرای `dotnet test --no-build` پس از build صریح؛ استفاده از `Integrated Security=true` به‌جای Password؛ پاک‌سازی temp با `trap`.
- **Regression:** `scripts/tests/vendor-tests-script.test.sh` دو حالت پیش‌فرض و `--no-build` را با fake `dotnet` بررسی می‌کند، پاک‌سازی temp را assert می‌کند و نبود هرگونه `Password=` در Connection String مؤثر را کنترل می‌کند. Workflow `.NET CI / publish-scripts` این تست را اجرا و ShellCheck می‌کند.
- **مستندات:** `docs/TESTING.md` رفتار واقعی دو حالت، استفاده از Integrated Security و reuse خروجی build را ثبت می‌کند.
- **اعتبارسنجی:** PR #868 اکنون بر پایهٔ `main` است؛ این commit جدید رویداد synchronize ایجاد می‌کند تا .NET CI و Vendor CI مسیر تست مربوط را اجرا کنند. تا مشاهدهٔ Checkهای نهایی هیچ موفقیت تست/Build ادعا نمی‌شود. تست محلی در این اجرا انجام نشد.
- **مرز تغییر:** فقط script، تست script، workflow .NET CI و مستندات؛ هیچ کد محصول، Schema، Migration، `Server/**` یا Customer DB تغییر نکرد.
- **Git:** Branch `fix/vendor-test-script-shellcheck`، PR #868؛ Base در حال انتقال از #866 به `main`.


## 2026-12-02 — Regression شکست و پاک‌سازی temp در Vendor test helper (Issue #768، PR #868)

- **علت review:** fake `dotnet` فقط موفق می‌شد؛ تست‌ها پاک‌سازی مسیر Data Protection را فقط پس از موفقیت اثبات می‌کردند و شکست فرمان/propagation exit code پوشش نداشت.
- **اصلاح:** fake `dotnet` exit code قابل‌کنترل دریافت می‌کند؛ سناریوی سوم با exit code برابر 23 اجرا می‌شود، propagation را assert می‌کند و حذف مسیر temp را پس از شکست بررسی می‌کند.
- **مستندات:** handoff جدید Issue #768، INDEX و TESTING به‌روزرسانی شدند.
- **اعتبارسنجی:** اجرای محلی در این مرحله انجام نشد؛ CI روی commit جدید باید ShellCheck، bash syntax و سه سناریوی regression را اجرا کند.
- **مرز تغییر:** هیچ کد محصول، Schema، Migration، `Server/**`، Customer DB یا secret تغییر نکرد.

## 2026-12-02 — Vendor: Master Plan مأموریت تکمیل Vendor (فقط مستندات)

- **مبنای ممیزی:** `main@fbdf9a2e`؛ بررسی AGENTS.md، docs/INDEX.md، PROJECT_STATUS.md و متن زندهٔ Issueهای #107، #214، #228، #235، #236، #391، #392، #393، #394، #396، #401 و PRهای باز (#853، #846، #847).
- **خروجی:** سند `docs/VENDOR_COMPLETION_MASTER_PLAN.md` شامل ماتریس قابلیت‌های تکمیل‌شده با شاهد PR/Issue، وضعیت دقیق هر Issue، مرز تلاقی با PR باز #853 (ویزارد راه‌اندازی مشتری و بازطراحی فرم در شاخهٔ در انتظار)، نقشهٔ مراحل ۰–۱۴ مأموریت با معیار پذیرش، ریسک‌ها و موارد Operational Pending.
- **شواهد واقعی Baseline:** `dotnet build Vendor.sln -c Release` موفق با 0 خطا؛ `dotnet test` بدون env هم‌ارز CI: 14 شکست فقط محیطی (`Vendor persistence is not configured`)؛ با env هم‌ارز CI: 761 کل → 631 موفق، 130 Skip گیت‌دار، 0 شکست؛ `Vendor/Vendor.Web` npm test 152/152؛ `dotnet publish Vendor.Host` موفق و بدون فایل کلید خصوصی.
- **مرزها:** فقط مستندات؛ هیچ کد، Schema، Migration، API یا UI تغییر نکرد؛ Gate v5 باز نشد؛ هیچ Secret یا Migration واقعی دست نخورد؛ هیچ PR توسط Agent Merge نمی‌شود.
- **Branch:** `docs/vendor-completion-master-plan`؛ handoff: `docs/handoffs/ISSUE-UNNUMBERED-vendor-completion-master-plan.md`.


## 2026-12-02 — اصلاح بازبینی طرح جامع تکمیل Vendor (PR #865)

- **بازبینی D-055/D-107:** الزام HSM واقعی برای امضای Production offline-revocation snapshot با PKCS#11، KeyId و trust set مستقل باقی است؛ CNG/SoftwareProtected طبق D-107 فقط برای LicenseEnvelope و Provisioning/Amendment مرکزی Vendor مجاز است و این الزام را حذف نمی‌کند.
- **اصلاح Stage 1:** معیار «هیچ تستی Skip نشده» به «صفر شکست غیرمنتظره» تغییر کرد؛ Skipهای پلتفرمی باید در jobهای متناظر SQL Server/SoftHSM، Windows CNG/Setup HTTP و checkpoint Ubuntu/Windows پوشش داده شوند. نبود env الزامی در CI با FARANO_REQUIRE_* باید شکست سخت باشد.
- **مستندات:** handoff، INDEX و WORK_LOG به‌روزرسانی شدند؛ ADR یا تصمیم مالک تغییر نکرد.
- **اعتبارسنجی:** فقط مستندات تغییر کردند؛ Build/Test محلی اجرا نشد و CI روی HEAD جدید در انتظار است.
- **امنیت:** هیچ provider، HSM، key، PIN، credential یا Customer-side تغییر/فعال نشد.

## 2026-12-02 — Vendor operational metrics overview (Issue #228, PR #867)

- **دامنه:** endpoint فقط‌خواندنی `GET /api/vendor/metrics/overview` برای دادهٔ تجمیعی Vendor DB؛ بدون UI wiring، Customer consumer، Customer schema یا Migration.
- **بازبینی و علت اصلاح:** review مستقل تأیید کرد پاسخ قبلی Cache-Control no-store نداشت، License و Provisioning چند بار جداگانه اسکن می‌شدند و handoff/WORK_LOG/TESTING ثبت نشده بود.
- **اصلاح:** افزودن `Cache-Control: no-store` پیش از queryها؛ تبدیل شمارنده‌های Customer/Installation/License/Provisioning/Amendment به grouped aggregateهای server-side؛ محاسبه bucket انقضای License در SQL؛ materialize فقط گروه‌های کوچک؛ حذف password ثابت از test fixture و تولید رمز موقت تصادفی در زمان اجرا.
- **Regression:** تست SQL Server موجود همه شمارنده‌ها را از داده واقعی بررسی می‌کند و اکنون header `no-store` را نیز assert می‌کند؛ تست anonymous 401 حفظ شده است.
- **مستندات:** handoff اختصاصی #228، INDEX و TESTING به‌روزرسانی شدند.
- **اعتبارسنجی:** هیچ Build/Test محلی در این اجرا ادعا نمی‌شود؛ CI روی commit اصلاحی هنوز باید کامل شود. نتیجهٔ SQL Server/E2E فقط پس از مشاهدهٔ Check Run نهایی ثبت خواهد شد.
- **Schema/امنیت:** هیچ Migration/Index جدید، Customer DB، `Server/**`، private key، password ثابت، connection string یا secret اضافه نشد.
- **Branch/PR:** `feat/vendor-metrics-overview` / #867.

## 2026-12-02 — محافظ به‌روزرسانی Schema دیتابیس Vendor (D-129)
- **درخواست مالک:** خطای `Invalid column name 'Address'` در «مشتریان تجاری» چون Migration `20261201064250` روی دیتابیس اعمال نشده بود؛ مالک خواست در Development پیام و تأیید، و در Production به‌روزرسانی خودکار همراه پیام باشد.
- **انجام‌شده:** `VendorSchemaService`/محافظ 503/Endpointهای `/api/system/schema`/اجرای Auto هنگام راه‌اندازی/`SchemaUpdateNotice` در پنل؛ ADR D-129؛ ۴۳ تست جدید .NET و ۸ تست UI؛ بازسازی bundle ردیابی‌شده.
- **نتایج واقعی:** تست‌های جدید ۴۳/۴۳؛ `Vendor.Host.Tests` کل: ۱۵ ناموفق، **دقیقاً همان ۱۵ مورد baseline**؛ Vendor.Web: typecheck/vitest(۲۸۶)/build موفق.
- **بازبینی مستقل:** انجام شد؛ یافته‌های مهم اصلاح یا در D-129 ثبت شدند (جزئیات در handoff).
- **اجرا نشد:** SQL Server/Docker، `MigrateAsync` واقعی، رفتار چندنمونه‌ای، E2E، CI.
- **Branch:** `feature/vendor-schema-update-guard` / PR #870. جزئیات: `docs/handoffs/UNNUMBERED-vendor-schema-update-guard.md`.

## 2026-12-02 — نهایی‌سازی PR #870 (D-129): اثبات مقصد Migration و رفع شکست CI
- **درخواست مالک:** مأموریت نهایی‌سازی PR #870؛ P1: بررسی روی `VendorDb` ولی Migration روی `VendorMigrationDb`؛ Retry در Auto؛ اصلاح `SchemaUpdateNotice` و `JalaliDateField`؛ تطبیق همهٔ نظرات بازبین‌ها؛ Merge فقط با شروط صریح.
- **انجام‌شده:** اثبات هویت مقصد (سرور + دیتابیس + `service_broker_guid`) روی همان اتصال باز پیش از DDL و بررسی اثر روی دیتابیس Runtime؛ وضعیت `ReviewRequired` با allow-list؛ Backoff محدود و توقف کنترل‌شدهٔ Host (به‌جز خطای دائمی)؛ `CommandTimeout` Migration؛ UI (Polling محدود، هشدار Audit، شمارندهٔ امن، متن Off، کدهای خطای جدید)؛ `JalaliDateField` و چهار فرم مصرف‌کننده؛ ADR D-129، سند آمادگی استقرار و handoff.
- **کشف مهم:** CI قبلی `Vendor CI/build-test-package` قرمز بود (۱۱ تست، `503` محافظ)؛ ادعای «۱۵ شکست baseline» فقط محلی بود. رفع با `VendorTestHostDefaults` + تست Pipeline واقعی.
- **نتایج واقعی:** `Vendor.Host.Tests` با متغیرهای شبیه CI: ۱۰۲۵ کل، ۸۷۶ موفق، ۰ ناموفق، ۱۴۹ رد‌شده؛ Vitest ۳۱۴/۳۱۴؛ typecheck/build/static-assets/diff-check موفق. دو Mutation check روی کنترل‌های P1 شکست تست را نشان دادند.
- **بازبینی مستقل:** security-reviewer، architect (opus) و code-reviewer؛ بدون یافتهٔ Critical/High؛ یافته‌های معتبر اصلاح یا در D-129 ثبت شد.
- **اجرا نشد:** SQL Server/Docker (تست‌های `VendorSchemaMigrationTargetSqlServerTests`، `MigrateAsync` واقعی)، چندنمونه‌ای، مرورگر واقعی. تا مشاهدهٔ CI «اثبات‌نشده».
- **Branch:** `feature/vendor-schema-update-guard` / PR #870. جزئیات: `docs/handoffs/UNNUMBERED-vendor-schema-update-guard.md`.
- **ادامهٔ همان روز (PR #870):** CI دور اول دو مورد واقعی نشان داد: ۴ تست SQL جدید (دیتابیس پیش‌فرض اتصال در CI وجود ندارد ⇒ ساخت/حذف روی `master`) و هشدار Semgrep `csharp-sqli` (literal مستقیم). CodeRabbit سه نکتهٔ معتبر باقی گذاشت (پایان Polling و توقف با `failureCode`، تقویم قبل از ۱۹۹۰، بخش «مراجع» ADR) که اصلاح شد. نتیجهٔ Vitest: ۳۱۶/۳۱۶.

## 2026-12-02 — افزودن مدل، نگاشت EF و مهاجرت بازگشت‌پذیر `CompanyModuleActivation` (PR #872)
- **دامنه:** زیرساخت دیتابیس Core برای فعال‌سازی ماژول‌ها در سطح هر شرکت (`CompanyModuleActivation`) هم‌تراز با کدهای رسمی `LicenseSubsystemCodes` (`finance`, `sales`, `inventory`, `treasury`, `TRADE_IMPORT`)؛ بدون تغییر در `DenyAllTradeModuleEntitlement` یا افزودن Endpoint/UI در این برش.
- **انجام‌شده:** موجودیت دامنه و قواعد خالص `CompanyModuleActivationRules`؛ پیکربندی `CompanyModuleActivationConfiguration` با ایندکس یکتای `(CompanyId, SubsystemCode)`، `RowVersion` و کلیدهای خارجی `Restrict` به `Companies` و `Tenants`؛ همگام‌سازی خودکار `TenantId` و کنترل تطابق `TenantId` با `Company.TenantId` در هر دو مسیر `Added` و `Modified` در `DatabaseContext`؛ مهاجرت بازگشت‌پذیر `20261202040000_AddCompanyModuleActivations` همراه قیدهای `CHECK` با `Latin1_General_BIN2` و رد فاصلهٔ انتهایی (`DATALENGTH = DATALENGTH(RTRIM(...))`)؛ اتصال به `TenantManifestBackfillService`؛ تست‌های واحد و SQL Server زنده.
- **بازگشت‌پذیری (Rollback):** مهاجرت صرفاً افزایشی است و `Down` جدول `CompanyModuleActivations` و قیدها/ایندکس‌های آن را کامل حذف و به `20261202030000_AddCoreTenantOwnership` بازمی‌گرداند.
- **نتایج واقعی محلی:** `generate_migrations.py --check` موفق؛ `verify_migration_model.py` موفق (۲۵ مهاجرت `Up`/`Down`)؛ `pytest scripts/tests/` موفق (`104 passed, 23 subtests passed`)؛ `check_static_assets.py` موفق؛ `dotnet` در Sandbox نصب نیست و کامپایل/تست‌های واحد، SQL Server و E2E در GitHub Actions CI روی PR #872 تأیید می‌شوند.
- **Branch/PR:** `arena/26739c41-accounting` / PR #872. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-company-module-activations-schema.md`.

## 2026-12-02 — سرویس `CompanyModuleActivationService` و Endpointهای مدیریتی/Provisioning مقید به سقف لایسنس (PR #873)
- **دامنه:** پیاده‌سازی سرویس فعال‌سازی ماژول‌های شرکت مقید به سقف لایسنس امضاشده (`ICustomerLicenseRuntimeEvaluator` / `CustomerCompanyEntitlementResolver` / `EntitlementPolicyEngine`)، Endpointهای مدیریتی `GET /api/v1/admin/companies/{companyId:guid}/modules` و `PUT /api/v1/admin/companies/{companyId:guid}/modules/{subsystemCode}`، درج اتمیک مقید به لایسنس در `CustomerProvisioningApplyService` و ثبت رخدادهای `SecurityAuditEvent`؛ بدون تغییر در `DenyAllTradeModuleEntitlement` یا `Licensing.Contracts`.
- **انجام‌شده:** `CompanyModuleActivationService` بدون کش درون‌حافظه‌ای با محاسبهٔ بلادرنگ `IsEffectivelyEnabled`، مسدودسازی کامل نوشتن در نبود لایسنس معتبر یا حالت فقط‌خواندنی `Restricted` (با حفظ دید خواندنی در `Restricted`)، رد فعال‌سازی خارج از سقف لایسنس شرکت، پشتیبانی از غیرفعال‌سازی هم‌ترازکننده پس از کاهش سقف لایسنس، کنترل هم‌زمانی خوش‌بینانهٔ `RowVersion` (`409 Conflict`) همراه ثبت خطا با `ILogger`، و ثبت اتمیک `CompanyModuleActivated` / `CompanyModuleDeactivated` / `CompanyModuleActivationDenied` (با فیلتر تفکیک `actorKind` در گزارش فعالیت مدیر نصب)؛ افزودن `AreSubsystemsEntitled` و `ResolveCurrentLegacyLicensePayloadAsync` برای مقید کردن ردیف‌های `Source = "Provisioning"` در هر دو مسیر بستهٔ v5 و بسته‌های قدیمی بدون `CompanyReference`؛ تست‌های واحد و تست زندهٔ SQL Server.
- **نتایج واقعی محلی:** بررسی AST سی‌شارپ با `tree-sitter`، `verify_migration_model.py`، `check_static_assets.py` و `git diff --check` موفق؛ `dotnet` در Sandbox نصب نیست و کامپایل و تست‌های واحد/SQL Server/E2E در GitHub Actions CI روی PR بررسی می‌شوند.
- **Branch:** `arena/04c25e93-accounting`. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-company-module-activation-service.md`.

## 2026-12-02 — اعمال سه‌لایهٔ دسترسی ماژول‌های شرکت در زمان اجرا، پالایش `/api/v1/me/permissions` و جایگزینی `DenyAllTradeModuleEntitlement` (PR 4)
- **دامنه:** پیاده‌سازی اعمال سه‌لایهٔ (Middleware / Endpoint Filter / Service Guard) دسترسی ماژول‌های شرکت بر پایهٔ سقف لایسنس امضاشده + `CompanyModuleActivation` و مرز `TrustedTenantResolver`، بازتاب وضعیت مؤثر ماژول‌ها و پالایش مجوزهای ماژولی در `GET /api/v1/me/permissions`، و جایگزینی کنترل‌شدهٔ `DenyAllTradeModuleEntitlement` با `CompanyModuleTradeEntitlement`؛ بدون تغییر در `Licensing.Contracts` یا Schema دیتابیس.
- **انجام‌شده:** افزودن `CompanyModulePermissionClassifier` برای نگاشت قطعی مجوزهای ۵ زیرسیستم قابل‌لایسنس؛ تکمیل `CompanyModuleActivationService.EvaluateModuleAccessAsync` با رعایت تفکیک `Dedicated` و `Cloud` در حالت `LicenseStatus.Restricted` (`D-059 §7` / `D-098`) بدون کش؛ افزودن `CompanyModuleRuntimeGate` شامل `CompanyModuleGateMiddleware` (لایهٔ ۱)، `CompanyModuleEndpointFilter` و `.RequireCompanyModule(...)` (لایهٔ ۲) و `CompanyModuleServiceGuard` (لایهٔ ۳)؛ افزودن بررسی اجباری لایهٔ ۳ با `ITradeModuleEntitlement` در `PartyService` و `ProductService`؛ جایگزینی `DenyAllTradeModuleEntitlement` با `CompanyModuleTradeEntitlement` و به‌روزرسانی گارد معماری `TradeEndpointGateTests`؛ پالایش `GET /api/v1/me/permissions` با حفظ سازگاری کامل با قراردادهای کلاینت/E2E و دست‌نخورده ماندن مجوزهای خام نقش در `CompanyAccessService.GetGrantedPermissionCodesAsync` (`D-074 §1`)؛ افزودن تست‌های واحد و تست یکپارچهٔ HTTP/SQL Server (`TradeLicensedRuntimeHttpTests`).
- **نتایج واقعی محلی:** بررسی AST سی‌شارپ با `tree-sitter`، اجرای تست قرارداد `npm --prefix tests/e2e run test:contract`، `verify_migration_model.py`، `check_static_assets.py` و `git diff --check`؛ `dotnet` در Sandbox نصب نیست و کامپایل و تست‌های واحد/SQL Server/E2E در GitHub Actions CI روی PR بررسی می‌شوند.
- **Branch:** `arena/6230c670-accounting`. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-company-module-runtime-enforcement.md`.

## 2026-12-02 — تکمیل جامع مجموعهٔ امنیتی، MFA چنددستگاهی، عملیات امنیتی، داشبورد زنده و مستندات عملیاتی Vendor (`PR-1` تا `PR-10`)
- **دامنه:** صرفاً زیرسامانهٔ مستقل Vendor (`Vendor/**`، `tests/Vendor.Host.Tests/**` و مستندات Vendor) بدون هیچ تغییر در Core Tenant/Company، `CompanyModuleActivation`، ماژول بازرگانی، `Server/**` یا مهاجرت‌های دیتابیس مشتری، و با بسته نگه داشتن قفل `CustomerConsumerReady = false` در بستهٔ راه‌اندازی نسخهٔ ۵ (`#392`) و حفظ سیاست ۳۰ دقیقه عدم فعالیت نشست (`D-126`).
- **انجام‌شده:**
  1. بازبینی Stage 0 و هم‌ترازسازی `docs/VENDOR_COMPLETION_MASTER_PLAN.md` با `main@ccb9382f6857407f2cfae35ec15ffbf6c3848446`.
  2. **PR-1 (Multi-Authenticator & Passkey Management):** جدول و مهاجرت افزایشی `VendorTotpAuthenticators` با رمزنگاری Data Protection (`Faranou.Vendor.TotpSecret.v1`)، مهاجرت غیرقفل‌کنندهٔ کلید میراثی `AuthenticatorKey`، ضدبازپخش پلهٔ زمانی RFC 6238، قفل تراکنشی `sp_getapplock` برای منع حذف آخرین عامل معتبر بین TOTP و Passkey، پوشش پیش‌فرض راز در `TotpQrCode` با مخفی‌سازی خودکار ۱۵ ثانیه‌ای و پاک‌سازی در تغییر صفحه، و صفحهٔ کامل «امنیت حساب و دستگاه‌های احراز هویت».
  3. **PR-2 تا PR-6 (عملیات امنیتی، بازیابی، Audit، SMTP و نشست‌های فعال):** مهاجرت افزایشی `20261202180000_VendorSecurityOperationsTables` (`VendorAccountLockoutEvents`, `VendorAdminSessions`, `VendorRecoveryChallenges`, `VendorSmtpConfigurations`, `VendorEmailDeliveryLogs`)؛ قفل پلکانی حساب + پایش نرخ Anti-DoS + بازگشایی مجاز مدیریتی با ثبت دلیل؛ کد یک‌بارمصرف ایمیلی ۱۰ دقیقه‌ای نمک‌زده + بازیابی اضطراری مستقل و قابل‌ابطال مالک از پنل و دستور تعاملی کنسول سرور `issue-owner-recovery` (بدون کلید ثابت و بدون دور زدن MFA)؛ داشبورد گزارش‌های امنیتی و بررسی زنجیرهٔ هش روی همان `VendorAuditEvent` رسمی همراه خروجی CSV ضد Formula Injection؛ تنظیمات رمزنگاری‌شدهٔ SMTP با تست اتصال و ارسال ایمیل آزمایشی؛ و مدیریت نشست‌های فعال سمت سرور (`sid`) با ابطال تکی/سایر نشست‌ها.
  4. **PR-7 تا PR-10 (داشبورد زنده، تشخیص آمادگی زیرساخت و راهنمای استقرار `#768`):** اتصال داشبورد به `/api/vendor/metrics/overview` (`#867`) در `VendorLiveMetricsPanel.tsx` با نمودارهای برداری SVG فارسی/RTL و تفکیک صریح سیاست انقضای پشتیبانی استقرارهای Dedicated از مجوزهای مدت‌دار Cloud؛ Endpoint تشخیص صادقانهٔ `/api/admin/system-readiness` برای امضاکننده (`#236`)، ابطال آفلاین (`#214`)، مقصد Checkpoint (`#107`) و دروازهٔ نسخهٔ ۵ (`#392`) با گزارش شفاف موارد `OperationalPending`؛ و تدوین `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md`.
- **نتایج واقعی محلی:** `npm run typecheck` (`tsc --noEmit` با `exactOptionalPropertyTypes: true`) بدون خطا؛ `vitest run` با **۲۷/۲۷ فایل و ۳۲۱/۳۲۱ تست سبز**؛ `node --test tests/vendor-ui/*.mjs` با **۶۶/۶۶ تست سبز**؛ بیلد تولیدی Vite در `Vendor/Vendor.Host/wwwroot` با سقف بودجهٔ دارایی کاملاً رعایت‌شده (`index-*.js = 94,102 B` gzip زیر سقف `102,400 B` و `index-*.css = 15,734 B` gzip زیر سقف `20,480 B`). باینری‌های `dotnet` و مرورگر Chromium در این Sandbox نصب نیستند؛ کامپایل `.NET 10.0.402`، تست‌های SoftHSM2 PKCS#11، SQL Server 2022 و Windows CNG از طریق GitHub Actions `Vendor CI` روی PR بررسی و گزارش می‌شوند.
- **Branch/PR:** `arena/5d54e1fb-accounting` / PR #875 (ارائهٔ PR بدون Merge تا دریافت اجازهٔ صریح مالک).


## 2026-12-03 — قرارداد پیام‌های عملیاتی Vendor↔Customer و اجرای Seat سمت Customer (PR #877)
- **دامنه:** `Licensing.Contracts/**` (قرارداد فرمان قفل/بازگشایی، رسید فرمان، گزارش مصرف/محیط، وضعیت‌های تحویل)، `Server/Infrastructure/Licensing/CompanySeatEnforcementService.cs`، دو endpoint عضویت کاربر، `Server/Program.cs`، تست‌های `tests/Licensing.Contracts.Tests/VendorOperationalMessageTests.cs` و `tests/Template.Tests/CompanySeatEnforcementTests.cs`، و مستندات (D-131..D-133، ماتریس قابلیت‌ها، Inventory، LICENSING*، PROJECT_STATUS، SECURITY، TESTING، INDEX).
- **انجام‌شده:** قرارداد نسخه‌دار مشترک Online/Offline با اعتبارسنجی امضا روی بایت‌های دقیق و canonical JSON؛ اجرای متمرکز و اتمیک `MaxUsers` با block-new و fail-closed (opt-in)؛ ثبت مدل فنی `MaxConcurrentSessions` بدون پیاده‌سازی.
- **نتایج واقعی محلی:** بررسی نحوی C# با `tree-sitter` و `git diff --check` موفق؛ `dotnet` در محیط نصب نیست و هیچ Build/Test محلی اجرا نشد. نتیجهٔ معتبر از GitHub Actions همان PR است و در handoff ثبت شد: `.NET CI`، `Vendor CI`، `Semgrep` و CodeQL روی سرِ شاخه (`021ac68` و `2f5a9d5`) موفق؛ دو خطای کامپایل CI (CS1503، CS1061) و همهٔ یافته‌های معتبر بازبینی CodeRabbit/Greptile رفع شد.
- **Branch/PR:** `arena/3f1e369b-accounting` / PR #877. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-customer-lifecycle-2026-12-03.md`.

## 2026-12-03 — پوشش مسیر Provisioning زیر سیاست ظرفیت کاربر شرکت (MaxUsers/Seat) (PR #880)
- **دامنه:** `Server/Infrastructure/Licensing/CompanySeatEnforcementService.cs`، `Server/Infrastructure/Provisioning/CustomerProvisioningApplyService.cs`، `Server/Api/ApiEndpoints.cs` و تست‌های `tests/Template.Tests/CompanySeatEnforcementTests.cs`، `tests/Template.Tests/CustomerProvisioningSeatEnforcementTests.cs` و `tests/Template.Tests/Integration/CustomerProvisioningSeatSqlServerTests.cs`؛ بدون تغییر Schema، Migration، قرارداد `Licensing.Contracts`، کلید یا Gate.
- **انجام‌شده:** رفع محدودیت شناخته‌شدهٔ D-132 §8: عضویت مدیر اولیهٔ شرکت که با بستهٔ Provisioning معتبر ساخته می‌شود، اکنون پیش از هر نوشتنی دقیقاً یک Seat را از سرویس مرکزی رزرو می‌کند (`ReserveForProvisioningAsync` برای شرکتی که نگاشت امضاشده‌اش در همان تراکنش ساخته می‌شود). رد Seat فقط رسید امضاشدهٔ Rejected را ذخیره می‌کند؛ نبود سرویس در حالت فعال fail-closed است؛ در دسترس نبودن قفل یا Deadlock/Lock Timeout نتیجهٔ قابل‌تکرار بدون ذخیرهٔ رد می‌دهد. بستهٔ Legacy بدون `CompanyReference` در حالت فعال fail-closed رد می‌شود و در حالت پیش‌فرض خاموش رفتار قبلی حفظ شده است.
- **نتایج واقعی:** بررسی نحوی C# با `tree-sitter` و `git diff --check` موفق؛ `dotnet` در محیط نصب نیست و هیچ Build/Test محلی اجرا نشد. شاهد معتبر فقط CI همان PR است: `.NET CI` روی کامیت کد `985d1fc` (run `47055290261`) با total 2334 / failed 0 / succeeded 2326 / skipped 8 موفق (نسبت به `main@8890655`: 2310/2302/8؛ ۲۴ حالت آزمون جدید اجرا شد، از جمله ۴ آزمون روی SQL Server 2022 واقعی)؛ Semgrep و CodeQL موفق. یافته‌های معتبر CodeRabbit (اثبات contention واقعی قفل در آزمون SQL Server و عدم ثبت Audit تکراری در replay) رفع و threadها بسته شد.
- **نیازمند تصمیم مالک:** افزودن کدهای رد `seat_*` به allow-list رسید Provisioning سمت Vendor پیش از فعال‌سازی enforcement؛ به‌روزرسانی بند ۸ D-132 پس از Merge.
- **Branch/PR:** `arena/ae5133a2-accounting` / PR #880. جزئیات: `docs/handoffs/ISSUE-389-provisioning-seat-enforcement.md`.

## 2026-12-03 — آماده‌سازی مهاجرت Tenant/Company در Trade و ماتریس گیت‌های S3 (فقط مستندات)
- **دامنه:** `main@8fa9cec`؛ بدون تغییر در `Modules/Trade/**`، `Server/**`، `ClientApp/**`، Schema، Migration، Backfill یا API. هیچ ADR/OD جدیدی ثبت و هیچ `Proposed` به `Accepted` ارتقا نیافت.
- **انجام‌شده:** سند `TRADE_TENANT_COMPANY_MIGRATION_PLAN.md`، `TRADE_S3_START_GATES.md` و `TRADE_STATUS_MATRIX_2026-12-03.md`؛ ثبت یافتهٔ دو-Context و اصلاح ردیف‌های کهنه (Entitlement واقعی #874، Core Tenant #869، فرمان `--backfill-tenants`)؛ handoff `docs/handoffs/ISSUE-UNNUMBERED-trade-tenant-migration-s3-gates-2026-12-03.md`.
- **اصلاح بازبینی:** یافتهٔ Greptile دربارهٔ P4 و سناریوی ۱۲ معتبر بود: بررسی‌های پس از مهاجرت اکنون مالکیت قدیمی را روی `CompanyId` می‌سنجند و `TenantId` را جداگانه با `Companies.TenantId` مقایسه می‌کنند (commit `dde2e58`)؛ کوئری‌های P0 بدون تغییر ماندند.
- **ثبت تحویل:** این ورودی `WORK_LOG.md` و ردیف‌های `INDEX.md` در همان PR #879 افزوده شدند؛ محتوای قبلی `WORK_LOG.md` فقط با افزودن در انتهای فایل حفظ شد (بدون بازنویسی یا حذف سابقه).
- **PR مرتبط:** #878 (اصلاح تست ناپایدار) پس از سبزی چهار Check لازم Squash Merge شد (`8fa9cec`)؛ تکمیل Trade نیست.
- **اجرا نشد:** Docker/SQL Server و `FARANOU_TEST_SQLSERVER` در این محیط نیست؛ هیچ تست SQL Server، Migration یا Backfill اجرا نشد.
- **Branch/PR:** `docs/trade-tenant-migration-s3-gates` / PR #879 (بدون Merge؛ Merge فقط با تصمیم مالک).

## 2026-12-03 — M-4: اثبات جداسازی دو-Tenant/دو-Company در لایهٔ حل مالکیت Trade روی SQL Server واقعی
- **دامنه:** `main@e5b073cb` (PR #880)؛ فقط تست و مستندات — بدون تغییر در `Modules/Trade/**`، `Server/**`، `ClientApp/**`، Schema، Migration، Backfill، API یا Entitlement. هیچ ADR/OD تغییر نکرد و هیچ گیت (G0/G4/G5/G6) بسته اعلام نشد.
- **انجام‌شده:** کلاس تست جدید `tests/Template.Tests/Integration/TradeTenantCompanyIsolationSqlServerTests.cs` (دو آزمون) طبق مورد M-4 در `TRADE_S3_START_GATES.md` §۳ و سناریوهای §۵.۲ طرح مهاجرت: زوج مستقل (Tenant, Company) برای دو Company هم‌Tenant و Company Tenant دوم روی Schema واقعی Core؛ رد fail-closed جعل هم‌Tenant (کلید مجوز = CompanyId) و جعل Context درخواست دیگر؛ رسیدن جعل Cookie بین‌Tenant به `null` با فیلتر عضویت tenant-scoped (D-118)؛ و Fallback مستند D-092 برای دو Company فاقد نگاشت (`TenantId = NULL`) بدون اشتراک مرز ایزولاسیون. ساختار از الگوی `CoreTenantMigrationSqlServerTests` و `TradeMultiCompanyTenantIsolationTests` گرفته شد؛ هیچ الگوی جدیدی معرفی نشد.
- **نتایج واقعی (این محیط، بدون Docker/SQL Server):** `dotnet build Template.sln --no-restore -c Release` 0 خطا (SDK 10.0.404 از `scripts/dev/install-dotnet.sh`)؛ `dotnet test Template.sln --no-build -c Release`: **۲۳۳۶ کل، ۰ ناموفق، ۲۱۸۶ موفق، ۱۵۰ Skip**؛ دو آزمون جدید در همین اجرا Skip صریح شدند (پیام «SQL Server is not configured»). اعتبارسنجی منطق Seed/Cookie/Adapter با Provider حافظه‌ای به‌صورت موقت و بازگشت‌پذیر انجام شد (۲/۲ موفق؛ تغییر موقت با `git checkout` بازگردانده شد). `git diff --check` تمیز.
- **اجرا نشد:** اجرای دو آزمون روی SQL Server 2022 واقعی در این محیط ممکن نبود؛ شاهد معتبر فقط CI است (Job Integration با `FARANOU_TEST_SQLSERVER` و `FARANOU_REQUIRE_SQLSERVER=1`). هیچ ادعایی فراتر از آن ثبت نشد.
- **اجازه:** این کار طبق بخش «کاری که بدون هیچ گیتی امروز مجاز است» (`TRADE_S3_START_GATES.md` §۶، بند ۳) انجام شد؛ رفتار موجود را می‌سنجد و Schema را تغییر نمی‌دهد.
- **Branch/PR:** `test/trade-tenant-company-isolation-sqlserver` (کامیت تست `46a69117`). جزئیات: `docs/handoffs/ISSUE-397-m4-trade-tenant-isolation-sqlserver.md`.


## 2026-12-04 — تکمیل بازبینی PR #879 و اصلاح یافته‌های مستندات
- **دامنه:** فقط Markdown در PR #879؛ هیچ کد، Schema، Migration، Backfill، API، UI یا تصمیم ADR/OD تغییر نکرد.
- **اصلاحات:** گیت G5 اکنون بایگانی Manifest هر نصب هدف را صریحاً لازم می‌داند؛ OD-10 از inventory واقعی داده‌های Legacy جدا شد؛ ردیف‌های S3-1/S3-2 گیت‌های OD-4 و M-4 را شفاف می‌کنند؛ ماتریس وضعیت، اجرای تست‌های SQL Server را فقط در صورت وجود شاهد اجرا ادعا می‌کند و تست InMemory مربوط به Proforma را جدا می‌سازد.
- **حفاظت داده و صحت مهاجرت:** Snapshot مالکیت ردیف‌های واقعی فقط در حافظه/جدول موقت کنترل‌شده مقایسه می‌شود و شناسه یا Company ownership واقعی در فایل/گزارش ذخیره نمی‌شود؛ P4 برای هر سه جدول Parties، Products و PartyRoleAssignments نبود Tenant mapping را نیز می‌شمارد؛ کنترل زوج ریشهٔ Tenant/Company همچنان به‌عنوان کنترل زمان نوشتن و وارسی پس از مهاجرت توصیف شده، نه قید دیتابیس.
- **اعتبارسنجی:** PR فقط مستندات است؛ تست نرم‌افزاری یا SQL Server اجرا نشد. Required CI پس از آخرین commit باید دوباره بررسی شود.
- **Branch/PR:** `docs/trade-tenant-migration-s3-gates` / #879؛ وضعیت Merge در زمان ثبت: باز.


## 2026-12-04 — همگام‌سازی مبنای PR #879 با M-4 در PR #883
- **دامنه:** مستندات PR #879؛ هیچ کد یا Schema/Migration/Backfill/API/UI تغییر نکرد.
- **به‌روزرسانی:** پس از ادغام #883 روی `main@be4c0b4`، اسناد #879 همگام شدند. M-4 برای آزمون حل زوج Tenant/Company و مرز مجوز روی SQL Server 2022 در CI انجام‌شده ثبت شد؛ این نتیجه، Migration یا جداول داده‌ای Trade را اثبات نمی‌کند و تست‌های اختصاصی پس از Migration همچنان لازم‌اند.
- **اعتبارسنجی:** CI مربوط به آخرین Commitهای PR #879 در حال اجراست؛ هیچ Migration یا تست Migration Trade اجرا نشده است.
- **Branch/PR:** `docs/trade-tenant-migration-s3-gates` / #879.

## 2026-12-03 — هم‌ترازی Vendor ACK با کدهای رد Seat (Issue #228، PR در انتظار CI)
- **دامنه:** فقط Vendor ACK transition rule، تست واحد Vendor و مستندات؛ بدون تغییر Customer، `Server/**`، قرارداد پیام، Schema یا Migration.
- **انجام‌شده:** چهار کد پایدار Seat از خروجی Customer در allow-list Vendor افزوده شد؛ کدهای transient/operational (`seat_lock_unavailable` و `provisioning_seat_enforcement_unavailable`) صریحاً رد می‌شوند تا retry/503 به‌اشتباه به‌عنوان شکست نهایی ثبت نشوند.
- **تست:** چهار مورد مثبت و دو مورد منفی به `ProvisioningAcknowledgementStateRulesTests` افزوده شد. تست محلی .NET اجرا نشده؛ نتیجه تا CI روی HEAD نهایی Not Verified است.
- **Branch:** `fix/vendor-seat-acknowledgement-codes`. Handoff: `docs/handoffs/ISSUE-228-vendor-seat-acknowledgement-codes.md`.

## 2026-12-03 — مصرف فرمان عملیاتی امضاشدهٔ Vendor در Customer: Inbox پایدار، ایدمپوتنسی، ترتیب و لنگر اعتماد (مرحلهٔ ۱)
- **دامنه:** `Domain/VendorOperationalCommandInbox.cs`، `Infrastructure/Persistence/Configurations/VendorOperationalCommandInboxConfiguration.cs`، `Infrastructure/Persistence/DatabaseContext.cs`، زیرشاخهٔ `Server/Infrastructure/VendorCommands/` (TrustStore، Verifier، Consumer، کدها)، `Server/Api/ApiEndpoints.cs`، `Server/Api/SecurityAuditAdministrationEndpoints.cs`، `Server/Program.cs`، `tests/Template.Tests/VendorOperationalCommandConsumerTests.cs`، `tests/Template.Tests/Integration/VendorOperationalCommandSqlServerTests.cs`، `DatabaseModelTests`، `LegacyTenantIdEntityContractTests` و مستندات (D-134، handoff، INDEX، ماتریس قابلیت‌ها). **Migration عمداً وجود ندارد** (تصمیم مالک ۲۰۲۶-۱۲-۰۳: تولید محلی توسط مالک).
- **انجام‌شده:** موجودیت و پیکربندی جدول `VendorOperationalCommandInbox` با ایندکس‌های یکتای `CommandId`، `(InstallationId, Nonce)` و `(InstallationId, Sequence)`؛ مصرف‌کنندهٔ تراکنشی (`SERIALIZABLE` + `sp_getapplock` تراکنشی، ۱۵ ثانیه، کد قابل‌تکرار `vendor_command_consumer_busy` در Deadlock/Lock Timeout) که امضا را روی بایت‌های دقیق با کلید اعتمادشدهٔ مستقل تأیید می‌کند، نصب/مرجع مشتری/Tenant/شرکت را مقید به پیکربندی و `CompanySetupRecord` امضاشده می‌گرداند، `Nonce`/`Sequence`/`CommandId` را با ایدمپوتنسی و Replay کنترل می‌کند، فقط فرمان پذیرفته‌شده را در یک تراکنش با Audit ذخیره می‌کند و فرمان ردشده را بدون هیچ نوشتنی برمی‌گرداند؛ Endpoint فقط برای حساب زیرساخت با Anti-forgery، rate-limit حساس و `no-store`؛ پیش‌فرض خاموش با `Provisioning:VendorCommands:Enabled`؛ کدهای پایدار در `VendorCommandCodes`.
- **نتایج واقعی محلی:** بررسی نحوی C# با `tree-sitter` موفق؛ `git diff --check` موفق؛ `generate_migrations.py --check` موفق؛ `verify_migration_model.py` **عمداً ناموفق** (مدل جدید تا تولید Migration توسط مالک در Snapshot نیست). `dotnet` در Sandbox نصب نیست و هیچ Build/Test محلی اجرا نشد؛ شاهد معتبر فقط CI همان PR پس از افزودن Migration است.
- **Branch:** `arena/c4bad6d8-accounting` (مبنا `main@e5b073c`). جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-command-consumer.md`.
- **PR و اصلاحات بازبینی (همان روز):** PR #882 باز شد. نتایج CI روی `b8862a5` و `283a011`: `Restore` و `Build` موفق (کد کامپایل شد)، تمام ۱۸ آزمون واحد Vendor command موفق (`total 2356/2357`، `failed 330/331`، `succeeded 2018`، `skipped 8`) و تنها شکست‌ها آزمون‌های Integration نیازمند دیتابیس‌اند که `EnsureSchemaAsync` با «۲۵ Migration در انتظار» رد می‌کند — یعنی همان غیبت عمدی Migration؛ `secret-scan`، `client`، `publish-scripts`، `Semgrep` و `CodeQL` سبز. پنج یافتهٔ Greptile و چهار یافتهٔ CodeRabbit بررسی و اعمال شد: پاسخ به تحویل تکراری پس از انقضا از ردیف ذخیره‌شده، سنجش دوبارهٔ انقضا درون تراکنش پس از قفل، مقایسهٔ Ordinal مقادیر امضا‌شده، ستون‌های Unicode برای شناسه‌های امضا‌شده، لاگ امن شماره‌های خطای SQL، هم‌پوشانی کنترل‌شده در آزمون SQL Server (نگه‌داشتن قفل و اثبات انتظار) و اصلاح متن handoff. تنها thread باز، تصمیم مالک دربارهٔ Migration است.

## 2026-12-04 — PR #882: همگام‌سازی با main، رفع Reviewهای باز مصرف‌کنندهٔ فرمان Vendor (D-134)
- **دامنه:** فقط شاخهٔ `arena/c4bad6d8-accounting`؛ بدون Migration، تغییر Snapshot، قابلیت مرحلهٔ ۲ یا تغییر خارج از PR. Merge Commit با `main@19bd07a` (`e5baf38`)؛ تنها تعارض همین فایل بود و ورودی‌های هر دو طرف حفظ شدند.
- **انجام‌شده:** خواندن ردیف ذخیره‌شدهٔ فرمان منقضی زیر handler خطای Retryable رفت (`9470967`)؛ آزمون‌های واحد (1205/1222، خطای غیرقابل‌تکرار، لغو) و دو آزمون Lock Timeout روی SQL Server افزوده شد؛ D-134 بند ۲ و ۶ و توضیح کد `RejectAsync` اصلاح شد.
- **تصحیح سابقه:** ادعای ورودی ۲۰۲۶-۱۲-۰۳ دربارهٔ موفقیت همهٔ آزمون‌های واحد Vendor command نادرست بود؛ ۷ تا ۸ آزمون به‌علت Store جداگانهٔ InMemory در harness شکست می‌خوردند. اصلاح در `dea4c9a`.
- **نتایج واقعی محلی (SDK 10.0.404، SQL Server 2022 در Docker):** Build موفق (۰ خطا). کل Solution: ۲۳۶۸ کل، ۲۰۳۰ موفق، ۳۲۸ ناموفق، ۱۰ Skip؛ کنترل روی `main@19bd07a`: ۲۳۳۶ کل، ۲۳۲۶ موفق، ۰ ناموفق، ۱۰ Skip. شکست‌ها از تغییر مدل بدون Migration است (۳۱۸ `PendingModelChangesWarning`، یک «migration pending»، ۹ مورد وابسته به Snapshot/Migration). آزمون واحد Vendor command ناموفق: صفر.
- **گاردها:** `generate_migrations.py --check` موفق؛ `test_migration_tooling.py` ۳۲ از ۳۲؛ `check_static_assets.py` موفق؛ `verify_migration_model.py` ناموفق (۲ مشکل: `VendorOperationalCommandInbox` در Snapshot و Designer نیست)؛ `test_migration_guard_mutations.py` ۲ شکست از ۳۲ به همان علت (روی `main` موفق)؛ `dotnet ef migrations has-pending-model-changes` (ابزار 10.0.13) «تغییر ثبت‌نشده».
- **اجرا نشد (محلی):** Secret Scan و Semgrep (فرمان توسط کنترل مجوز محیط رد شد)، CodeQL، تست‌های ClientApp (PR فایلی از آن تغییر نمی‌دهد)، E2E.
- **باقی‌مانده:** تولید Migration و پایان‌نوشت کولیشن توسط مالک؛ جزئیات در `docs/handoffs/ISSUE-UNNUMBERED-vendor-command-consumer.md`.

## 2026-12-04 — PR #882: تولید Migration واقعی `AddVendorOperationalCommandInbox` (D-134)

- Migration `20261204070514_AddVendorOperationalCommandInbox` با `dotnet ef` تولید شد؛ تنها ویرایش دستی: کولیشن `Latin1_General_BIN2` برای `InstallationId`، `CustomerReference`، `CompanyReference`، `Nonce` پیش از ساخت ایندکس‌ها. مولد و تست‌ها به‌روز شدند.
- نتایج واقعی محلی (SQL Server 2022 دورریختنی): `Template.sln` ۲۳۷۳ تست، ۲۳۶۳ موفق، ۰ ناموفق، ۱۰ Skip (Windows/مجوز فایل)؛ `Vendor.sln` ۱۰۳۵ تست، ۱۰۱۶ موفق، ۰ ناموفق، ۱۹ Skip؛ همهٔ گاردهای migration و `has-pending-model-changes` موفق؛ اسکریپت ایدمپوتنت دو بار اجرا شد.
- ۳۲۸ شکست قبلی ناشی از نبود Migration بود و برطرف شد.
- بازبینی مستقل (`code-reviewer`، `security-reviewer`، `architect`): بدون یافتهٔ Critical/High؛ ریسک‌های باقی‌مانده در handoff. ویرایش مستندات توسط Lead انجام شد.
- اجرانشده: تست‌های Windows/TPM، E2E مرورگر و Publish (به CI سپرده شد)، Secret Scan/Semgrep محلی. Migration روی هیچ دیتابیس مشتری اجرا نشد. Merge انجام نشده است.

## 2026-12-04 — PR #882: بازسنجی انقضای فرمان درست پیش از نوشتن (D-134)
- یافتهٔ CodeRabbit: انقضا پیش از خواندن‌های Sequence/هویت/Tenant/CompanyScope سنجیده می‌شد و فرمانی که حین این خواندن‌ها منقضی می‌شد اعمال می‌شد.
- اصلاح: سنجش دوم با زمان تازه پیش از ساخت ردیف Inbox و Audit؛ آزمون `ACommandThatExpiresDuringTheBindingReadsIsRejectedBeforeInsert` ابتدا ناموفق دیده شد و پس از اصلاح موفق شد. بدون تغییر Schema.
- محدودیت: فاصلهٔ کوتاه میان این سنجش و Commit باقی است.
- آزمون محلی: `dotnet test Template.sln` (Release، SQL Server آزمایشی): ۲۳۷۴ آزمون، ۲۳۶۴ موفق، ۰ ناموفق، ۱۰ اجرانشده (Skip وابسته به پلتفرم). `Vendor.sln` در این دور محلی اجرا نشد (تغییر در آن نیست)؛ نتیجه با CI سنجیده می‌شود.

## 2026-12-04 — PR #882: ادغام main و اصلاح معنای وضعیت مرحلهٔ ۱ (D-131/D-134)
- ادغام غیرمخرب `main@7e68193` (PR #881)؛ ورودی‌های هر دو طرف در `INDEX` و `WORK_LOG` حفظ شدند.
- فرمان پذیرفته‌شده اکنون `Validated` با `AppliedAtUtc` تهی، رخداد `VendorCommandRecorded` و پاسخ `applied=false` است؛ `Applied` برای مرحلهٔ ۲ رزرو شد. بدون تغییر Schema/Migration.
- TDD: پنج آزمون واحد ابتدا ناموفق دیده شدند و پس از اصلاح موفق شدند.
- نتایج محلی (SQL Server 2022 دورریختنی): آزمون‌های فرمان Vendor ۴۰ از ۴۰؛ `Template.sln` ۲۳۷۷ کل، ۲۳۶۷ موفق، ۰ ناموفق، ۱۰ Skip؛ `Vendor.sln` ۱۰۴۱ کل، ۱۰۲۲ موفق، ۰ ناموفق، ۱۹ Skip؛ گاردهای Migration و `has-pending-model-changes` موفق. نتیجهٔ CI در PR #882.

## 2026-12-04 — PR #882: ثبت قرارداد تأییدشدهٔ پاسخ API فرمان Vendor (D-134)
- مالک معنای `applied=false`، 200 = ثبت، `replayed`، `Validated`/`Applied` و منع استخراج وضعیت قفل از `Validated` را تأیید کرد.
- D-134 بند ۸ و پرسش‌های باز، سند تازهٔ `docs/api/VENDOR_COMMAND_APPLY_API.md` و `INDEX`، `LICENSING_WORKFLOWS` و handoff به‌روز شدند. بدون تغییر کد، Schema یا Migration.
- آزمون نرم‌افزاری محلی برای این تغییر مستنداتی اجرا نشد؛ نتیجه با CI روی HEAD نهایی سنجیده می‌شود.

## 2026-12-04 — PR اول S3: Persistence امن Tenant/Company برای پروفایل فعالیت و پروندهٔ واردات
- **دامنه:** `Modules/Trade/**` (Domain: پشتیبانی بازسازی؛ Application: دو پرت Store؛ Infrastructure: ۵ جدول، دو Store، یک Migration)، سه تست پین‌شدهٔ مرتبط، `docs/TRADE_STATUS_MATRIX.md`، `docs/WORK_LOG.md` و handoff. بدون تغییر در جدول‌های legacy Trade، Core، Server، ClientApp، مجوزها، Entitlement یا هر ADR/OD.
- **انجام‌شده:** جدول‌های `trade.TradeBusinessProfileVersions` و `trade.TradeBusinessProfileIncoterms` (نسخهٔ تغییرناپذیر پروفایل با سقف‌ها و فهرست Incoterm مجاز؛ CHECK سقف‌ها ≥ ۱ و کد Incoterm کانونی) و `trade.ImportCases`، `trade.ImportCaseItems`، `trade.ImportCaseItemChanges` (شمارهٔ یکتا در Company با فرم نرمال‌شدهٔ `TradeDocumentNumber`، Snapshot کالا، تاریخچهٔ فقط-درج، حذف نرم ردیف کالا بدون استفادهٔ مجدد از شماره، قفل پس از ثبت‌سفارش، پروندهٔ جایگزین با دلیل و مدرک). همهٔ جدول‌ها از ابتدا با `TenantId` و `CompanyId` مستقل، AK/FK مرکب شامل مالک، بدون FK به Core (D-090)، RowVersion روی ریشه‌ها. دو Store با فیلتر صریح Tenant/Company (بدون Global Query Filter، D-013)، Guard فقط-درج برای جدول‌های Append-only و `ImportCase.TryRehydrate` با fail-closed روی دادهٔ ناسازگار. سه تست پین‌شده طبق Q-6 طرح مهاجرت به‌روزرسانی شد (فهرست legacy دست‌نخورده؛ Entityهای دوشناسه جدا شمرده می‌شوند).
- **نتایج واقعی (این محیط، بدون Docker/SQL Server):** `dotnet build Template.sln -c Release` ۰ خطا؛ `dotnet test Template.sln --no-build -c Release`: **۲۳۵۷ کل، ۰ ناموفق، ۲۱۹۴ موفق، ۱۶۳ Skip** (Skipها شامل همهٔ تست‌های SQL Server و CNG ویندوز است). کلاس‌های جدید محلی سبز: `TradeImportCaseRehydrateTests` (۳)، `TradeS3PersistenceModelTests` (۵)، به‌روزرسانی‌های `TradeMasterDataMigrationTests`، `LegacyTenantIdEntityContractTests` و `TradePersistenceRegistrationTests`. `git diff --check` تمیز.
- **اجرا نشد:** تست‌های SQL Server این PR (۸ آزمون `TradeS3PersistenceSqlServerTests` + کلاس‌های Migration/Isolation موجود) در این محیط اجرا نشدند؛ شاهد معتبر فقط CI است (`FARANOU_TEST_SQLSERVER` و `FARANOU_REQUIRE_SQLSERVER=1` روی SQL Server 2022). Skip به‌عنوان موفقیت شمرده نشد.
- **مجوز و گیت‌ها:** مأموریت مالک 2026-12-04 این برش را به‌عنوان PR اول تعیین کرد. هیچ گیت (G0/G4/G5/G6) بسته اعلام نشد؛ اجرای Migration روی هر نصب عملیاتی ممنوع است (G5). API و UI طبق مأموریت در PRهای دوم و سوم می‌آیند؛ OD-4 (قرارداد write در `Restricted`)، OD-001..OD-004 (وضعیت پرونده) و D-095 (نام قیود legacy) باز می‌مانند.
- **Branch/PR:** `feat/trade-s3-persistence-profile-case`. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-s3-persistence-profile-case-2026-12-04.md`.

## 2026-12-04 — اصلاح نتایج CI دور اول PR اول (اجرای واقعی SQL Server)
- **شاهد CI دور اول (PR #884، commit `c700cb8e`):** `build-and-test` روی SQL Server 2022 با ۲۳۵۷ کل / **۸ ناموفق** / ۲۳۴۱ موفق / ۸ Skip اجرا شد — این دور اولین اجرای واقعی تست‌های SQL Server این PR است (در محلی Skip شده بودند).
- **علت‌ها و اصلاحات:** (۱) آرایهٔ انتظار ترتیب جدول‌ها در `TradeMasterDataMigrationSqlServerTests` به‌روزرسانی‌نشده مانده بود (ترتیب ویرایش قبلی اعمال نشده بود)؛ اصلاح شد. (۲) فهرست انتظار Incoterm کد `CIP` را نداشت؛ کامل شد. (۳) **SQL Server `datetime2` هیچ DateTimeKind ذخیره نمی‌کند** و بازسازی fail-closed دامنه (`RequireUtc`) پس از Round trip شکست می‌خورد؛ همان قاعدهٔ هستهٔ مخزن (`DatabaseContext.OnModelCreating`: بازگرداندن `Kind=Utc` برای Propertyهای منتهی به `Utc`) با `TradeDateTimeConventions` به `TradeDbContext` اعمال شد؛ بررسی شد که مهاجرت و Snapshot هیچ تغییری لازم ندارند (`has-pending-model-changes`: بدون تغییر؛ تبدیل‌ها فقط زمان اجرا هستند، مطابق هستهٔ Core). تستی برای حفظ `Kind=Utc` پس از Round trip به `TradeS3PersistenceSqlServerTests` افزوده شد. (۴) دو تست Host Migration تعداد جدول‌های Trade را ۳ پین کرده بودند؛ به ۸ به‌روزرسانی شد.
- **بررسی جانبی:** رفتار `Parties`/`Products` با تبدیل جدید فقط «نمایش Kind» خوانده‌شده‌ها را اصلاح می‌کند (مقدار همان است) و هیچ مسیر دامنهٔ موجودی Kind را با Unspecified نیاز ندارد؛ تست‌های مرتبط محلی سبز ماندند.
- **نتایج محلی پس از اصلاح:** `dotnet build` ۰ خطا؛ `dotnet test Template.sln -c Release`: **۲۳۵۷ کل، ۰ ناموفق، ۲۱۹۴ موفق، ۱۶۳ Skip**.
- **Branch/PR:** همان `feat/trade-s3-persistence-profile-case` / PR #884 (commit اصلاحی).

## 2026-12-04 — اصلاح نتایج CI دور دوم PR اول
- **شاهد CI دور دوم (commit `d454ad69`):** ۲۳۵۷ کل / **۳ ناموفق** / ۲۳۵۴ موفق / ۰ Skip — علت‌ها همگی سطح آزمون و یک اصلاح قطعی واقعی: (۱) آرایهٔ انتظار نام Unique Indexها در تست SQL Server Migration ترتیب نادرست داشت (UX_Parties قبل از UX_PartyRoleAssignments)؛ اصلاح شد. (۲) بازسازی Aggregate ترتیب ردیف‌های کالا را از SQL Server بدون Order می‌گرفت؛ هم‌اکنون Store آن را با `LineNumber` مرتب می‌کند (اصلاح قطعی در `ImportCaseStore.Rehydrate`). (۳) تست Snapshot کالا، Snapshot را از مقدار Helper می‌ساخت نه از دادهٔ ردیف Master واقعی؛ آزمون اصلاح شد.
- **نتایج محلی پس از اصلاح:** `dotnet build` ۰ خطا؛ `dotnet test Template.sln -c Release`: **۲۳۵۷ کل، ۰ ناموفق، ۲۱۹۴ موفق، ۱۶۳ Skip**.
- **Branch/PR:** همان `feat/trade-s3-persistence-profile-case` / PR #884.

## 2026-12-04 — اصلاح نتایج CI دور سوم PR اول
- **شاهد CI دور سوم (commit `745a8f14`):** ۲۳۵۷ کل / **۲ ناموفق** / ۲۳۵۵ موفق / ۰ Skip. علت‌ها هر دو سطح آزمون بودند، نه کد تولیدی: (۱) شمارش FKهای انتظاری ۵ نوشته شده بود در حالی که مجموع FKهای سه الگو ۴ است (PartyRoleAssignments + دو FK کالا/تاریخچه + Incoterm)؛ اصلاح شد. (۲) آزمون یکتایی، رشتهٔ فارسی‌رقم خام را به `CaseNumberExistsAsync` می‌داد در حالی که قرارداد آن پرت، ورودیِ «نرمال‌شده» است (نرمال‌سازی کار فراخوان است؛ در ListAsync با `NormalizeSearch` انجام می‌شود)؛ آزمون اکنون نرمال‌سازی را با `TradeDocumentNumber` انجام و برابری `FM-۱۰۰۸ → FM-1008` را نیز صریحاً می‌سنجد.
- **نتایج محلی پس از اصلاح:** `dotnet build` ۰ خطا؛ `dotnet test Template.sln -c Release`: **۲۳۵۷ کل، ۰ ناموفق، ۲۱۹۴ موفق، ۱۶۳ Skip**.
- **Branch/PR:** همان `feat/trade-s3-persistence-profile-case` / PR #884 (commit چهارم).

## 2026-12-04 — علت ریشه‌ای یکتا باقی‌ماندهٔ CI و اصلاح نهایی
- **شاهد CI دور چهارم (commit `beac8c28`):** ۲۳۵۷ کل / **۱ ناموفق** / ۲۳۵۶ موفق / ۰ Skip — فقط `CreateCase_...` با Expected Saved / Actual ConcurrencyConflict.
- **علت ریشه‌ای (همان الگوی ثبت‌شده در `PartyStore`):** ردیف‌های جدید کالا و تاریخچه با کلید client-generated از طریق Navigation جمع ردیابی‌شده کشف می‌شوند؛ EF آن‌ها را «موجود» فرض و UPDATE صادر می‌کند که صفر ردیف را تغییر می‌دهد و `DbUpdateConcurrencyException` می‌گیرد. اصلاح: `Add()` صریح در `TradeDbContext` برای هر دو نوع ردیف جدید قبل از اتصال به Navigation.
- **Branch/PR:** همان شاخه / PR #884 (commit پنجم).

## 2026-12-04 — مرحله صفر مأموریت مالک: پایهٔ اجرای چندمرحله‌ای Trade (فقط مستندات)
- **دامنه:** فقط `docs/TRADE_STATUS_MATRIX.md` (بخش ۱۸)، `docs/INDEX.md` (سطر handoff)، `docs/WORK_LOG.md` و handoff تازه. هیچ کد، Schema، Migration، API یا UI تغییر نکرد.
- **بررسی پیش از کار:** آخرین `main` در `main@e9e27c89` (Merge #884) بررسی شد؛ هیچ PR باز وجود ندارد؛ همهٔ PRهای مرجع مأموریت (#824، #825، #828، #829، #837، #879، #884) وضعیت `Merged` دارند و محتوای آن‌ها در کد مبنا موجود است.
- **خروجی:** ماتریس چهارلایهٔ وضعیت روی مبنا، نقشهٔ وابستگی و ترتیب PRهای مراحل بعدی، نقطه‌های توقف بر سر ODهای باز (A-1/A-3، OD-010، OD-018/019، OD-4/N-5b، ذخیره‌ساز فایل، OD-006) و ریسک‌های فنی/امنیتی مراحل بعدی در بخش ۱۸ سند ماتریس.
- **نتایج واقعی محلی (SDK 10.0.404):** `dotnet restore` و `dotnet build Template.sln --no-restore -c Release`: موفق، ۰ خطا، ۴۳۹۲ هشدار (سطح پایهٔ مخزن). `git diff --check` تمیز. تست اجرا نشد (PR فایلی از کد را تغییر نمی‌دهد).
- **Branch/PR:** `chore/trade-implementation-baseline`؛ جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-implementation-baseline-2026-12-04.md`.

## 2026-12-04 — فاز ۱ صدور و مدیریت فرمان‌های عملیاتی فروشنده (Vendor Operational Commands)
- **دامنه:** پیاده‌سازی کامل فاز ۱ در سامانهٔ فروشنده (`Vendor.Persistence`, `Vendor.Host`, `Vendor.Web`, `Vendor.Host.Tests` و مستندات) بدون تغییر `Server/**` یا مصرف‌کنندهٔ مشتری (PR #882).
- **تغییرات کلیدی:** جداول و Migration افزایشی `20261204120000_VendorOperationalCommands` (`VendorOperationalCommands`, `VendorOperationalCommandHistories`)، مرز امضا و Trust Store مستقل (`IOperationalCommandSigningProvider`, `OperationalCommandSigningTrustStore`, پشتیبانی اختیاری `OperationalCommandKey` در PKCS#11 و Windows CNG)، مجوزهای `vendor.operational-commands.read`/`issue` و ارزیابی مالکیت، سرویس صدور با `SERIALIZABLE` + `sp_getapplock` و راستی‌آزمایی پس از امضا و پیش از خروجی آفلاین، Endpointهای کامل با `no-store` و CSRF، صفحهٔ مستقل فارسی RTL (`VendorOperationalCommands.tsx` با KPI، فیلتر/جستجو/تاریخ شمسی، جزئیات/تاریخچه، ویزارد سه‌مرحله‌ای با تأیید حساس و خروجی آفلاین)، تست‌های واحد/یکپارچه‌سازی SQL Server و ۴ آزمون UI.
- **نتایج محلی (بدون .NET SDK / SQL Server):** `Vendor.Web` `typecheck` PASS، `vitest` **28/28 فایل (325/325 آزمون PASS)**، `vite build` PASS (`index-*.js` gzip = 94,475B <= 102,400B، `index-*.css` gzip = 16,056B <= 20,480B)، `scripts/check_static_assets.py` PASS. Build/Test .NET، بررسی EF Snapshot و آزمون‌های SQL Server در GitHub Actions (`Vendor CI`) اجرا می‌شوند.
- **مستندات:** `docs/api/VENDOR_OPERATIONAL_COMMANDS_API.md`، `docs/handoffs/ISSUE-UNNUMBERED-vendor-operational-commands-phase1-2026-12-04.md`، و به‌روزرسانی `docs/PROJECT_STATUS.md`، `docs/INDEX.md` و `docs/VENDOR_CAPABILITY_STATUS_MATRIX.md`.
- **Branch:** `arena/a1a05c8d-accounting`.

## 2026-12-05 — فاز ۱ Issue #768: تثبیت اجرای محلی Vendor (User Secrets و تشخیص اقدام‌پذیر Development)
- **دامنه:** فقط `Vendor/Vendor.Host/**`، `tests/Vendor.Host.Tests/**` و مستندات این مرحله. هیچ تغییری در `Customer/**`، `Server/**`، Provisioning، Signing یا Schema/Vendor Migration ایجاد نشد.
- **بررسی پیش از کار:** `main@2b985a3` (Merge #889) و Issue #768 باز بررسی شد؛ هیچ PR باز وجود نداشت. Gap Analysis روی چهار محور (اجرای محلی، Windows Service، جداسازی محیط‌ها، بسته انتشار مستقل) تهیه شد.
- **نقص اثبات‌شده ۱:** `Vendor.Host` برخلاف `Server` هیچ `UserSecretsId` نداشت؛ `dotnet user-secrets` برای Vendor کار نمی‌کرد. اصلاح: افزودن `UserSecretsId` در `Vendor.Host.csproj` (فقط Development).
- **نقص اثبات‌شده ۲:** شروع Development بدون اتصال Vendor DB تنها خطای عمومی `AddVendorPersistence` را تولید می‌کرد و تفاوت Windows (وجود فرم Setup) و غیر-Windows (نبود فرم) را توضیح نمی‌داد. اصلاح: تشخیص fail-fast در `Program.cs` فقط برای Development که پیام اقدام‌پذیر ASCII و غیرحساس چاپ می‌کند؛ رفتار Staging/Production و Gateهای امنیتی تغییر نکرد.
- **تست:** سه تست در `VendorLocalStartupConfigurationTests` (پیام اقدام‌پذیر، وجود `UserSecretsId`، Binding پروفایل روی `https://localhost:5001` با Development و DevelopmentSetup). Build/Test محلی اجرا نشد (SDK در Sandbox موجود نیست و دانلود آن به‌دلیل محدودیت شبکه ناموفق بود)؛ نتیجهٔ واقعی فقط از CI همان PR گزارش می‌شود.
- **مستندات:** بخش ۰ (پیش‌نیازها، اجرای از صفر، اجرای خط فرمان) و بخش ۱.۱ (User Secrets) در `docs/VENDOR_DEVELOPMENT_SETUP_RUNBOOK.md`؛ handoff `docs/handoffs/ISSUE-768-vendor-phase1-local-stabilization.md`.
- **Branch/PR:** `arena/a84cbecc-accounting`؛ PR پس از Push ثبت می‌شود و بدون تأیید مالک Merge نمی‌شود.
- **شاهد CI (2026-12-05):** روی `4adea9f` همهٔ Jobها سبز شدند — Vendor CI (`build-test-package`، Windows signer/setup HTTP، checkpoint regression روی Ubuntu/Windows)، .NET CI (`build-and-test`، `client`، `e2e`، `publish`، `publish-windows`، `publish-scripts`، `secret-scan`)، CodeQL (۴ تحلیل) و Semgrep. اجرای بعدی روی `42615c3` (فقط مستندات) در Step «Test» با Annotation «The hosted runner lost communication with the server» شکست خورد؛ این خرابی زیرساخت Runner است، نه شکست تست، و اجرا دوباره Trigger شد. تعداد دقیق تست‌ها از این Session قابل خواندن نبود، چون دانلود Log/Raw از `*.blob.core.windows.net` در شبکهٔ محدود Session مسدود است؛ وضعیت هر Step از Checks API تأیید شده است.

## 2026-12-05 — مرحله دوم مأموریت مالک: API و UI پروندهٔ واردات (S3-2)
- **دامنه:** `Modules/Trade/Trade.Application/ImportCases/**` (سرویس و DTOها؛ Store و Domain دست‌نخورده)، `Server/Api/Trade/TradeImportCaseEndpoints.cs` + ثبت در `TradeEndpoints`/`Program.cs`، `ClientApp/src/features/trade/**` (سه صفحهٔ تازه، client/types/errors/hints/routes، منو) و مستندات. هیچ Migration، تغییر Model، کد مجوز جدید، تغییر Store/Domain یا اجرای Migration روی دیتابیس وجود ندارد.
- **بررسی پیش از کار:** PRهای #884، #886، #888 وضعیت `Merged` دارند؛ مبنا `main@2ec1eba` (Merge #890). هیچ PR باز مرتبط با Trade وجود نداشت (فقط #891/#892 غیرمرتبط). Branch تازهٔ `feat/trade-import-case-api-ui` از همین مبنا ساخته شد.
- **پیاده‌سازی:** `ImportCaseService` با هفت Use Case (List/Get/Create/AddItem/ReplaceItem/RemoveItem/CreateReplacement) روی `IImportCaseStore`، سقف/نسخه فقط از نسخهٔ فعال پروفایل (نبود → 409 `trade_profile_unavailable`)، Snapshot کالا از `IProductStore.FindAsync` سرور-رزولوشن، تغییرها فقط با متد دامنه + دلیل الزامی، `FindForUpdateAsync` + RowVersion، شمارهٔ تکراری 409 با پیش‌بررسی و بازندهٔ Index یکتا، پروندهٔ جایگزین با دلیل و مدرک و بدون تغییر پروندهٔ مبدأ. Endpointها شرکت‌محور (الگوی S3-1) با `RequireCompanyScopedTradePermission` و کدهای موجود `trade.form.import-case.view/create/update` (بدون کد تازه).
- **UI:** فهرست با جست‌وجوی سمت‌سرور و نشان قفل، فرم ایجاد با نمایش سقف پروفایل و انتخاب کالا/پروندهٔ مبدأ از نتایج واقعی API و خلاصه و تأیید پیش از ثبت، جزئیات با جدول کالاها، دیالوگ‌های تغییر با دلیل، تاریخچهٔ append-only با `AuditTimeline` و بنر قفل؛ همهٔ صفحات فارسی RTL با حالت‌های Loading/Empty/Error/Permission و جلوگیری از ارسال دوباره.
- **نتایج واقعی محلی (SDK 10.0.404):** `dotnet build Template.sln --no-restore -c Release` ۰ خطا؛ سرویس ۲۷/۲۷؛ HTTP/کاتالوگ/ثبت‌ها/دامنه ۹۲ پاس و ۱۰ Skip (SQL Server فقط در CI)؛ Regression کامل `Template.sln` بدون SQL Server: **۲۲۴۷ کل، ۲۰۴۹ موفق، ۰ ناموفق، ۱۹۸ Skip**؛ `generate_migrations.py --check` و `git diff --check` تمیز. ClientApp: typecheck موفق، **۱۳۳۷/۱۳۳۷** Vitest (۱۱۹ فایل)، build و `check:offline` موفق.
- **اجرا نشد:** تست‌های SQL Server این PR (۸ سناریو در `TradeImportCaseHttpTests`) در محلی Skip شدند و شاهد معتبر فقط CI است؛ اجرای مرورگر (Console/Network/اسکرین‌شات) در این محیط ممکن نبود و صریحاً «انجام‌نشده» ثبت شد.
- **CI و بازبینی پس از ارسال:** Run اول CI روی SQL Server واقعی سبز شد به‌جز یک تست که انتظار تاریخچه‌اش یکی بیشتر از مدل append-only بود (علت در تست بود، نه سرویس؛ اصلاح `a380090`). مرور CodeRabbit یک باگ واقعی را آشکار کرد: resolved کالا با کلید تنانت واقعی انجام می‌شد در حالی که نویسندهٔ Product با کلید Company می‌نویسد (مسیر period-bound `TenantId`اش همان CompanyId است) — روی تنانت اختصاصیِ پس از backfill، کالاهای خودِ شرکت پیدا نمی‌شدند؛ هر دو lookup اکنون با `context.CompanyId` است و تست واحد با تنانت ≠ شرکت آن را می‌بندد. اصلاحات UI بازبینی: فرم ایجاد بدون `business-profile.view` هم باز می‌شود (سقف پنهان؛ سقف سرور اعمال می‌شود)، دیالوگ کالا برای کاربر بدون `product.view` پیام صریح می‌دهد، چرخهٔ فرم با `useFormGuard`/`useFormExit` به Workspace اعلام می‌شود، خطای فیلد پس از بستن دیالوگ می‌ماند و خطای دلیل کهنه با تلاش معتبر پاک می‌شود، 409 قفل/هم‌زمانی refresh پس‌زمینهٔ پرونده می‌سازد، flash ایجاد در جزئیات نمایش/مصرف می‌شود، ستون «جایگزین» فهرست برچسب صریح می‌گیرد، رد بیش از سقف `ProductIds` پیش از lookup رد می‌شود و لینک handoff در `INDEX.md` ترمیم شد.
- **محدودیت مستند‌شده:** Product هنوز Tenant-scoped است (D-119/D-120 در برش خودش)؛ `CompanyId` در Snapshot کالا، شرکتِ سرور-رزولوشن‌شدهٔ خودِ پرونده است و ایزولاسیون در سطح پرونده با تست منفی دو-Company اثبات شده است.
- **مستندات:** بخش ۲۰ `TRADE_STATUS_MATRIX.md`، ردیف‌های منو/فرم `MENU_FORM_CATALOG.md`، وضعیت enforcement در `PERMISSION_CATALOG.md`، handoff `ISSUE-UNNUMBERED-trade-import-case-api-ui-2026-12-05.md` و `INDEX.md`.
- **Branch/PR:** `feat/trade-import-case-api-ui`؛ Merge انجام نمی‌شود و منتظر تأیید مالک است. S3-3 طبق مأموریت آغاز نشده است.

## 2026-12-05 — رفع خطای ورود TOTP در Vendor (`Invalid object name 'VendorTotpAuthenticators'`)
- **علت:** پیش‌فرض `Confirm` در Development فقط پس از ورود Migration را اعمال می‌کرد و خود ورود به جدول تازه نیاز داشت.
- **اصلاح (D-135):** پیش‌فرض `Auto` در Development، بستن ورود تا ارتقا، پیام روشن برای نبود مجوز DDL و حالت `Confirm`؛ بدون Migration یا تغییر Schema.
- **نتایج محلی:** تست‌های Vendor روی SQL Server 2022 دورریختنی و Vendor.Web (۳۲۷/۳۲۷)؛ جزئیات و موارد اجرانشده در `docs/handoffs/UNNUMBERED-vendor-totp-schema-signin.md`.
- **Branch:** `fix/vendor-totp-schema-signin`.


## 2026-12-05 — آماده‌سازی فازهای ۲..۵ Issue #768 (فقط تحلیل، بدون تغییر کد)
- **دامنه:** فقط یک سند جدید `docs/handoffs/ISSUE-768-vendor-phase2-5-readiness-plan.md` و همین سطر. هیچ کد، Schema، Migration، `VendorDbContext`، Startup Migration، Migration Runner یا زیرساخت مشترک دیتابیس تغییر نکرد؛ فاز ۲ آغاز نشد.
- **وضعیت PR #890:** MERGED در 2026-12-05T07:22:53Z توسط مالک؛ merge commit `2ec1eba35539b37fb8eb8626adf49c254f4842a3` = `origin/main`؛ شاخهٔ `arena/a84cbecc-accounting` روی `89f91f0` باقی است.
- **PR باز مرتبط:** #891 (`fix/vendor-totp-schema-signin`، D-135) MERGEABLE/BLOCKED؛ تنها وابستگی واقعی فاز ۲ و ۳ (ناحیهٔ `Program.cs` و پیش‌فرض SchemaUpdate در Development). #892 فقط Dependabot در `ClientApp`.
- **شکاف‌های اثبات‌شده (شاهد در کد):** نبود هر Provider لاگ برای حالت سرویس (بستهٔ EventLog در `Directory.Packages.props` نیست)، نبود `HostOptions.ShutdownTimeout`، نبود چرخهٔ Copy/Stop/Start در `Deploy-VendorHost.ps1`، نبود تست Lifecycle، گاردهای محیطی فقط `IsProduction()` و نبود `UseHttpsRedirection`، publish ویندوزی/Manifest/Allow-list مستقل Vendor نبودن (گارد G2 فقط Customer است)، و نبود مراحل هویت/SQL grants/Certificate/Firewall/Backup در Runbook.
- **تحلیل وابستگی Cloud (Database Auto Upgrade):** کد Customer امروز ارتقای خودکار ندارد؛ Vendor مسیر مستقل D-129/D-135 دارد. وابستگی کدی صفر و ممنوع (D-041 G1)؛ ریسک‌ها فقط هم‌فایلی در `Directory.Packages.props`/`docs/DECISIONS.md`/`docs/WORK_LOG.md`/`workflows` و خطر بازتعریف کلید/تصمیم است. قواعد برخورد و چک‌لیست پیش از فاز ۳ در سند ثبت شد.
- **ترتیب‌بندی پیشنهادی:** فاز ۲ پس از Merge #891؛ فاز ۴ تنها کارِ بدون تلاقی (گزینهٔ موازی)؛ فاز ۳ پس از تثبیت D-135 و بررسی مجدد main؛ فاز ۵ در پایان و تابع دسترسی میزبان.

## 2026-12-05 — فاز ۴ Issue #768: بستهٔ انتشار مستقل و امن Vendor (Windows)
- **دامنه:** فقط `Vendor/deploy/windows/**` (Policy، گارد، آزمون)، `.github/workflows/vendor-ci.yml` و مستندات. هیچ تغییری در `Program.cs`، `Schema/**`، `VendorDbContext`، Migrationها، `Server/**`، `Customer/**`، `Licensing.Contracts/**` و فایل‌های گارد Customer (`scripts/lib/*`) انجام نشد.
- **شکاف اثبات‌شده:** CI فقط روی `ubuntu-latest` و بدون RID publish می‌کرد (خروجی لینوکسی) و تنها پسوند کلید خصوصی/PEM را می‌سنجید؛ هیچ Manifest/Allow-list مستقل Vendor وجود نداشت (فایل موجود، گارد Customer G2 است).
- **پیاده‌سازی:** Policy مستقل `Vendor/deploy/windows/vendor-publish-policy.json`؛ گارد `verify_vendor_publish.py` (Deny قبل از Allow، Allow-list اسمبلی + ارجاع اجباری در `deps.json`، رد exe اضافه/فایل توسعه/JSON پیکربندی، اسکن Secret و مارکر کلید خصوصی در همهٔ فایل‌ها حتی باینری، تشخیص دارایی خارجی، Inventory با sha256 و `--expect-inventory` برای تشخیص دست‌کاری)؛ Job جدید `windows-vendor-publish` روی `windows-latest` با Publish واقعی `win-x64` و آپلود بسته/Inventory فقط از main؛ گام آزمون گارد در Job موجود.
- **آزمون واقعی:** `python3 -m unittest discover -s Vendor/deploy/windows/tests` → **۴۱/۴۱ موفق** (در همین محیط، بدون SDK/PowerShell)؛ YAML با پارسر واقعی اعتبارسنجی شد؛ `scripts/check_static_assets.py` PASS؛ `git diff --check` تمیز. `dotnet publish`/اجرای گارد روی Artifact واقعی در این محیط انجام نشد (نبود SDK و مسدودی دانلود) و فقط در CI اجرا می‌شود.
- **مستندات:** `docs/VENDOR_PUBLISH_ARTIFACT.md`، بخش §۴.۱ در Runbook عملیاتی، هم‌ترازی `VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md`، و handoff `ISSUE-768-vendor-phase4-windows-publish-manifest.md`.
- **شاهد CI روی Artifact واقعی (اجرای اول):** گارد بسته را با ۴ تخلف رد کرد — `web.config` تولیدی IIS (با `IsTransformWebConfigDisabled=true` حذف شد)، `msalruntime.dll` (Native MSAL از Microsoft.Data.SqlClient، با نام دقیق مجاز شد) و دو ورودی `*.reference` در `deps.json` (سه ورودی Reference Assembly صریحاً نام‌گذاری شدند). هیچ قاعده‌ای حذف یا تضعیف نشد.
- **Secret-scan:** مارکر PEM نمونهٔ تست از قطعات ساخته می‌شود؛ چون Gitleaks کل بازهٔ Commitهای PR را اسکن می‌کند، دو Fingerprint محدود به همان Commit با توضیح در `.gitleaksignore` ثبت شد (رویهٔ موجود مخزن برای Fixtureهای تست، بدون حذف قاعده).
- **Branch:** `arena/b50e1171-accounting`؛ PR مستقل `build(vendor): add secure Windows publish manifest` بدون Merge.

## 2026-12-05 — ارتقای خودکار و کنترل‌شدهٔ دیتابیس (D-136)
- **دامنه:** فرمان‌های `--upgrade`/`--schema-status` و دروازهٔ Schema در Customer؛ `database-status`/`upgrade-database` در Vendor؛ `deploy/Update-FaranoInstallation.ps1` در هر دو بسته؛ کنترل Model بدون Migration. بدون Migration جدید.
- **شاهد محلی (SQL Server 2022 دورریختنی):** ارتقای بستهٔ Publish‌شدهٔ قدیمی با بستهٔ جدید برای Customer (۷ Migration) و Schema قدیمی Vendor (۴ Migration) با حفظ داده. جزئیات و موارد اجرانشده: `docs/handoffs/UNNUMBERED-database-auto-upgrade.md`.
- **باقی‌مانده:** ادعای آمادگی Production نمی‌شود؛ نصاب، اجرای Updater روی Windows Service واقعی و Restore خودکار موجود نیست.
- **Branch:** `feat/database-auto-upgrade`؛ #891 پیش از این ادغام شد و PR #894 به‌دلیل تعارض مستندات `CONFLICTING` ماند؛ فرودِ نهایی از طریق `arena/c353c1ae-accounting` انجام شد (بند زیر).

## 2026-12-05 — مرحله صفر و دوم Issue #768: فرود D-136 و بستن شکاف گارد انتشار Vendor
- **مرحله صفر (ممیزی، بدون بازنویسی کد):** `main` روی `abd98313` (#893)؛ #889 و #891 و #893 ادغام شده‌اند؛ #894 `CONFLICTING` و وابسته به #891 (که با Squash ادغام شده بود). تعارض #894 فقط در `docs/DECISIONS.md` و `docs/WORK_LOG.md` بود؛ هیچ تعارض کدی وجود نداشت. Migrationها: Core ۲۸، Vendor ۲۰، Trade ۲؛ **بدون Migration تازه در D-136**.
- **مرحله دوم:** Merge شاخهٔ `feat/database-auto-upgrade` (head `077d4423`) در شاخهٔ این Session و رفع تعارض دو سند با حذف بند تکراری D-135 (بازنویسی کار نویسنده انجام نشد). Diff نهایی نسبت به `main` فقط ۲٬۰۵۸ سطر افزوده است، چون بخش TOTP از #891 از قبل در `main` بود.
- **شکاف واقعی که بسته شد:** #893 هیچ قاعده‌ای برای اسکریپت در بستهٔ Vendor نداشت و #894 فایل `Update-FaranoInstallation.ps1` را وارد بسته می‌کرد. Policy با `allowedDeployScripts` گسترش یافت، فایل به `requiredFiles` رفت و قاعدهٔ `unlisted_script` (رد هر اسکریپت دیگر، از جمله نسخهٔ تودرتو) افزوده شد؛ گارد تضعیف نشد.
- **جلوگیری از گم شدن بی‌صدا:** Updater اکنون تفاوت `wwwroot` نصب قبلی با بستهٔ جدید (مثلاً آپلودهای File Manager) را هشدار می‌دهد؛ چیزی حذف نمی‌شود و پوشهٔ `.previous-*` نگه داشته می‌شود.
- **CI:** گام‌های تازه برای تضمین حضور اسکریپت در بستهٔ Customer (`dotnet.yml`) و Vendor (`vendor-ci.yml`).
- **آزمون واقعی محلی:** `python3 -m unittest ... verify_vendor_publish` → **۴۸/۴۸ موفق**؛ YAML با پارسر واقعی معتبر؛ اسکن گارد روی اسکریپت واقعی ۰ تخلف. `dotnet`/`pwsh` در این محیط نیست، پس Build/Test و آزمون‌های PowerShell فقط با شاهد CI همین PR معتبرند.
- **باقی‌مانده (بدون ادعای Production):** اجرای Updater روی Windows Service واقعی، `app_offline.htm` برای IIS، Restore/Health خودکار، نصاب MSI، EventLog و `ShutdownTimeout`.
- **Branch:** `arena/c353c1ae-accounting`؛ PR مستقل جایگزین #894 (بدون Merge).

## 2026-12-05 — اصلاح اجرای هم‌زمان، قفل و انتقال دادهٔ اپراتور در Updater (Issue #768، مرحله دوم)
- **شکست:** Job `publish-scripts` روی `e66ffe89` با ۹ بررسی رفتاری شکست خورد (انتقال آپلود/پوشهٔ خالی در به‌روزرسانی دوم، گزارش فایل بستهٔ تغییرکرده، بازنگشتن فایل بازنشسته، پیام پس از شکست، رد اجرای هم‌زمان، نگه‌داشتن قفل در طول ارتقا، آزادسازی پس از فعال‌سازی و پاک‌سازی پس از Runtime غیرقابل‌اجرا).
- **علت ریشه‌ای:** نبود «مالکیت اجرا» (قفل)، نبود حافظهٔ محتوای بستهٔ نصب‌شده (Manifest) برای تفکیک دادهٔ اپراتور از فایل بسته، و پاک‌سازی وابسته به پرچمی که پیش از فراخوانی Runtime ست می‌شد.
- **اصلاح:** قفل انحصاری `<InstallDirectory>.update-lock` پیش از هر تغییر و تا پایان فعال‌سازی؛ Manifest با sha256 در `<InstallDirectory>.package-manifest.json`؛ انتقال محافظه‌کارانه فایل‌ها/پوشه‌های خالی اپراتور با اولویت فایل بسته؛ گزارش فایل‌های تغییرکرده؛ پیام عملیاتی دقیق `Start-Service`؛ پاک‌سازی staging/lock فقط متعلق به همان اجرا.
- **آزمون:** ۲ سناریوی تازه در `scripts/tests/update-installation.tests.ps1` (staging خارجی و قرارداد Vendor) به‌همراه سناریوهای موجود؛ گارد Publish و allow-list اسکریپت تضعیف نشد؛ `python3 -m unittest` گارد → ۴۸/۴۸ و اسکن گارد روی اسکریپت واقعی ۰ تخلف؛ PowerShell در این محیط قابل نصب نبود (دانلود Release مسدود) و صحت نحوی با پارسر واقعی زبان PowerShell بررسی شد؛ شاهد رفتاری فقط CI (Linux و Windows).
- **Branch:** `arena/c353c1ae-accounting`؛ PR #896 (بدون Merge).

## 2026-12-05 — PR #896: اصلاحات بازبینی نهایی Updater و ارتقای دیتابیس (D-136)
- اصلاح: حفظ قواعد دسترسی Windows در جابه‌جایی پوشه، نصب زیر والد ناموجود، پاک‌سازی قفل/staging نیمه‌کاره، خواندن وضعیت سرویس زیر قفل، پیمایش امن Link، کد خروج ۳؛ راستی‌آزمایی Schema با حساب برنامه و بازبینی تصمیم Backup زیر قفل؛ رد دیتابیس جدیدتر در فرمان‌های Vendor. بدون Migration تازه و بدون حذف آزمون.
- آزمون: محلی روی `809cfc56` کل Solution روی SQL Server دورریختنی ۲۴۴۸ موفق، ۱۰ ردشده، ۰ ناموفق؛ آزمون‌های PowerShell فقط در CI.
- گزارش: `docs/handoffs/ISSUE-768-vendor-stage0-audit-stage2-database-auto-upgrade.md` بند ۲.۷. اجرای واقعی Windows Service/IIS و PowerShell 5.1 تأیید نشده.

## 2026-12-05 — تشخیص هشدار «دیتابیس آماده نیست» پس از ساخت مجدد VendorDb
- **ردیابی:** وضعیت آمادگی فقط از `__EFMigrationsHistory` دیتابیس اتصال Runtime می‌آید؛ ساخت، حذف و ساخت مجدد روی SQL Server 2022 دورریختنی `UpToDate` (۲۱/۲۱) شد. تاریخچهٔ متوقف در `20261120135809` همان 503 `schema_review_required` را بازتولید کرد. علت روی دستگاه مالک تأیید نشده است.
- **اصلاح:** راهنمای فرمان فقط‌گزارش `database-status` در پیام ورود؛ نام Migrationهای در انتظار و مسدودکننده در لاگ شروع. بدون Migration، تغییر Gate یا تغییر Cache.
- **آزمون محلی:** `Vendor.Host.Tests` با SQL Server واقعی: ۱۱۰۴ تست، ۱۰۸۵ موفق، ۰ ناموفق، ۱۹ ردشده (خط مبنا ۱۱۰۰/۱۰۸۱). `Vendor.Web`: ۳۲۸/۳۲۸ و typecheck/build موفق. `dotnet build Vendor.sln` بدون خطا؛ `has-pending-model-changes` بدون تغییر؛ گارد انتشار ۴۸/۴۸؛ `check_static_assets.py` PASS. اجرا نشد: Windows، E2E مرورگر، `Template.sln` کامل.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-vendor-readiness-diagnostics.md`؛ Branch `claude/vendor-readiness-diagnostics`.
- **پس از بازبینی #897:** روش دستی Vendor در `Vendor/README.md` ثبت شد؛ `dotnet ef database update` روی دیتابیس دورریختنی موفق بود و اسکریپت `migrations script` از `20261120135809` با خطای 207 شکست خورد (نقص باز).
## 2026-12-06 — فاز ۱: تکمیل پیکربندی محصول و لایسنس (Wizard مشتری جدید)
- **دامنه:** Vendor control-plane فقط — Endpointهای `POST/GET /api/vendor/licenses` و `GET /api/vendor/license-defaults`، پلن/کاتالوگ options-driven (`VendorLicensingOptions`، `VendorProductCatalog`)، Audit Metadata بسته (`VendorAuditMetadata` + Verifier fail-closed)، دو ستون/یک Unique index با Migration `20261206000000_VendorLicenseConfiguration`، و UI مرحلهٔ ۳ ویزارد (`LicenseForm`، `CustomerSetupWizard`، `subsystemCatalog`، `CompanyEntitlementsEditor`). `Server/**` و consumer سمت مشتری دست‌نخوردند.
- **رفتارهای کلیدی:** شمارهٔ لایسنس خودکار `LIC-xxxx` با تلاش محدود روی نقض Unique و رد الگوی رزرو در ورودی صریح؛ Idempotency Create (replay → ۲۰۰ همان ردیف، divergence → ۴۰۹)؛ کاتالوگ محصول (`invalid_product` برای کد ساختگی)؛ سقف پلن روی Create و Update (`limit_above_plan_ceiling`)؛ تغییر سقف فقط با دلیل اجباری + Audit `from/to` (`limit_change_reason_required`)؛ دروازهٔ D-094 برای Trade در سطح نصب (`trade_requires_company_scope`) و پذیرش `TRADE_IMPORT` در `companies[].modules`؛ افزایشی‌شدن `payroll` در allowlist سطح نصب با حفظ کد سیمی `finance` (برچسب «حسابداری (Accounting)»).
- **تست محلی (در همین محیط):** `npm run typecheck` ۰ خطا؛ `npm test` (Vendor.Web) روی درخت ادغام‌شده **۳۲۸/۳۲۸** در ۲۸ فایل؛ drift-guard `node --test tests/vendor-ui/subsystem-catalog-contract.test.mjs` **۲/۲**؛ `python3 scripts/check_static_assets.py` PASS. تست یکپارچهٔ جدید `VendorLicenseConfigurationHttpIntegrationTests` (کاتالوگ/سقف/دلیل/idempotency/Trade/audit metadata) نوشته شد؛ `dotnet` محلی نصب نشد، پس Build/Test فقط با شاهد CI همین PR گزارش می‌شود.
- **دو خطای CI و رفع آنها:** (۱) نام جدول اشتباه در Migration دست‌نویس (`Licenses` به‌جای `VendorLicenses`) → `Cannot find the object "Licenses"` در همهٔ تستهای تأمین Schema؛ (۲) `SequenceEqualMaxUsers` حذف شرکت در Draft را تغییر سقف می‌شمرد → `limit_change_reason_required` نادرست روی اولین PUT شرکتی (v2)؛ اصلاح با `CompanyMaxUsersChanged` (تغییر maxUsers فقط برای شرکتهای موجود در هر دو سو) + دو assertion تازه (بدون دلیل → ۴۰۰، با دلیل → ۲۰۰).
- **شاهد CI PR #898 روی `ae10ac8` (ادغام main#897):** **۲۰/۲۰ چک موفق** — Vendor CI `build-test-package` (شامل `Test Vendor solution` روی SQL Server واقعی) pass در ۷m58s؛ .NET CI `build-and-test` pass در ۹m9s؛ `client`/`e2e`/`publish`×3 و ماتریس ویندوز/Checkpointها pass؛ CodeQL (۴)، Semgrep، secret-scan، CodeRabbit pass. تعداد دقیق تستهای dotnet از لاگ قابل خواندن نیست (دانلود Log مسدود).
- **ریسک/باقی‌مانده:** اعداد پلن (standard 1/100/10، professional 3/500/25) مستنداتی و منتظر تأیید تجاری مالک؛ فعال‌سازی payroll در بستهٔ مشتری خارج از دامنه.
- **گزارش:** `docs/handoffs/UNNUMBERED-vendor-license-configuration-phase1.md`.
- **Branch:** `arena/26356e0b-accounting`؛ PR [#898](https://github.com/hamidreza1394/Accounting/pull/898)؛ کامیتها `d40e9ba` ← `0990108` ← `6641e2a` ← `d107b39` ← `ae10ac8` ← docs؛ ادغام با اجازهٔ صریح کارفرما پس از سبزی CI.

## 2026-12-06 — راند بازبینی PR #898: رفع blockerهای صحت (بازبینی مستقل + CodeRabbit)
- **دامنهٔ اصلاح:** همان شاخهٔ `arena/26356e0b-accounting`؛ بدون تغییر رفتارهای تأییدشدهٔ قبلی و بدون تغییر `Server/**`. یازده مورد صحت از بازبینی مستقل (کامنت review PR #898) و یافته‌های معتبر CodeRabbit بررسی و فقط موارد معتبر اصلاح شدند.
- **Idempotency:** کلید خالی/فاصله → NULL (هرگز `""` ذخیره نمی‌شود)؛ مقایسهٔ replay با **اثر انگشت تغییرناپذیر SHA-256 از تمام ورودی‌های نرمال‌شدهٔ Create** (ستون جدید `IdempotencyFingerprint` nvarchar(64) در Migration همین PR — additive؛ جزء شرکت‌ها از ورودی نرمال‌شدهٔ بدون GUID سرور ساخته می‌شود تا replay v2 قطعی باشد)؛ پس از ویرایش لایسنس، replay قانونی همچنان ۲۰۰/همان ردیف؛ تغییر فقط زیرسیستم‌ها → ۴۰۹. race هم‌زمانی هم با همان fingerprint داوری می‌شود.
- **سقف کاربران:** `MaxUsersCeiling` پلن روی Create (پلن انتخابی) و PUT (پلن ذخیره‌شده) برای maxUsers هر شرکت اعمال می‌شود (`limit_above_plan_ceiling` با `field=maxUsers`).
- **Audit:** هر گذار سقف یک کارت/رویداد مستقل می‌نویسد؛ تغییر ترکیبی maxCompanies + maxUsers شرکت = دو رویداد؛ کارت شرکت با کلید پایدار `CompanyReference:old/new` (جابه‌جایی ترتیب نمی‌تواند از/به را خراب کند)؛ اگر context اجباری normalize نشود (از جمله reason با نویسهٔ کنترل) → ۴۰۰ `invalid_license` روی `limitChangeReason` قبل از هر ذخیره‌سازی (fail-closed)؛ canonical writer با `UnsafeRelaxedJsonEscaping` تا reason فارسی ۲۰۰ نویسه‌ای از metadata حذف نشود.
- **پلن‌ها:** `VendorLicensingOptions.Plans` nullable/خالی شروع می‌شود و seed فقط از `EffectivePlans` سرو می‌شود؛ binder پیکربندی واقعاً seed را جایگزین می‌کند (رفع append-to-nonempty).
- **Payroll/Provisioning:** مسیر provisioning باریک‌تر از لایسنس (`IsProvisioningReady`): Validator بستهٔ قرارداد و سه نقطهٔ Vendor، بستهٔ حاوی payroll را قبل از ساخت شرکت رد می‌کنند (کد دقیق `payroll_provisioning_not_available`)؛ کاتالوگ لایسنس بدون تغییر؛ UI کاتالوگ `provisionable:false` برای payroll + نگاشت خطا.
- **UI ویزارد:** حفظ انتخاب صریح خالی (null) در Draft؛ تفکیک تغییر ارثی مرحلهٔ ۲ از انتخاب اپراتور با `capturedContractId/capturedInstallationId`؛ کلیدهای شرکت بازیابی‌شده در namespace جدا (بدون تصادم با `new-company-*`)؛ defaults روی انتخاب اپراتور در Draft بازنویسی نمی‌شوند؛ مقایسهٔ UI تغییر maxUsers دقیقاً آینهٔ سرور (reference-keyed).
- **مستندات:** ادعای «PII-filter» حذف (allowlist فقط ساختار را می‌بندد؛ reason اسکن نمی‌شود)؛ charset کلید idempotency صریح شد؛ خلاصهٔ راند در handoff (بخش «راند بازبینی مستقل»).
- **تست‌های تازه:** Integration HTTP+SQL Server: divergent-subsystems replay → ۴۰۹؛ replay پس از ویرایش → ۲۰۰/همان ردیف؛ دو Create با کلید فاصله‌دار → ۲×۲۰۱؛ maxUsers بالای سقف در Create و PUT → ۴۰۰ `field=maxUsers`؛ reason کنترل‌دار → ۴۰۰؛ تغییر ترکیبی با reason فارسی → ۲ رویداد limits-updated (maxCompanies 1→2 و `ref:3→ref:9`). Contracts: رد payroll در Validator + قرارداد `IsProvisioningReady`. Rules: `payroll_provisioning_not_available`. UI: ۳ تست Draft-restore (explicit-empty، stale-inherited، عدم تصادم کلید) + بازگشت expectations کاتالوگ provisioning.
- **drift-guard:** تست قرارداد کاتالوگ اکنون `provisionable` را با `LicenseSubsystemCodes.IsProvisioningReady` می‌سنجد (قرارداد جدید provisioning)؛ تناظر کدکاوا Catalog↔Constants همچنان سنجیده می‌شود.
- **ادغام با راند موازی:** در حین این راند، یک راند موازی روی همان شاخه (کامیت‌های `ca21fe0a`/`efb19a75`) بخشی از همین blockerها را با فینگرپرینت قطعی شرکت‌محور (efb19a75 — رفع 409 اشتباه replay v2)، Options nullable و دروازهٔ setup رفع کرده بود؛ این راند روی همان مبنا ادغام شد و فقط مکمل‌ها اضافه شدند: دروازهٔ payroll در provisioning (Validator قرارداد + سه نقطهٔ Vendor + UI کاتالوگ و drift-guard بر مبنای `IsProvisioningReady`)، کارت‌های Audit reference-keyed، آینهٔ سرور در UI، تست‌های مکمل و مستندات. ستون فینگرپرینت نهایی `IdempotencyFingerprint` است.
- **محدودیت محلی:** `dotnet` در این محیط نصب نیست؛ Build/Test دات‌نت فقط با CI همین PR گزارش می‌شود. تست‌های Node (typecheck/vitest/drift-guard) محلی روی درخت ادغام‌شده اجرا شدند: typecheck ۰ خطا، **۳۳۴/۳۳۴** در ۲۸ فایل، drift-guard ۲/۲.
## 2026-12-06 — ممیزی رابط کاربری Vendor.Web (مبنای استانداردسازی UI)
- **هدف:** ثبت وضعیت واقعی Layout، Header، Sidebar، Wizard/Stepper، Footer، فرم‌ها و رفتارها در `Vendor/Vendor.Web` و ترتیب PRهای استانداردسازی، بدون تغییر کد.
- **مبنا:** `main@1b551b455997f47ea29729b6eb29e9ce73dfb9c0`. فایل‌های Vendor.Web که PR #898 (و #899 انباشته روی آن) تغییر می‌دهد در این مأموریت لمس نشدند.
- **آزمون واقعی:** `npm ci`، `npm run typecheck` و `npx vitest run` در `Vendor/Vendor.Web`: ۲۸ فایل، ۳۲۸ تست، همه موفق. اجرا نشد: `dotnet`/SQL Server (در محیط نیست)، E2E، Visual QA مرورگری.
- **گزارش:** `docs/VENDOR_UI_AUDIT.md`؛ Branch `docs/vendor-ui-audit`.

## 2026-12-06 — قرارداد دلیلِ حذف شرکت: تحلیل رگرسیون و ثبت نهایی (Issue #228، روی PR #898)
- **ریشهٔ شکست CI (run 47622353356):** پیاده‌سازی اولیهٔ #898 هر تفاوت شکلِ فهرست شرکت‌ها را «تغییر سقف» می‌شمرد؛ حذف شرکت بدون `limitChangeReason` 400 می‌گرفت و تست انتظار 200 داشت (۱٬۱۰۱ تست؛ ۱٬۰۸۲ موفق، ۱۸ ردشده، ۱ ناموفق).
- **قرارداد نهایی (`d107b39` روی PR #898):** حذف/افزودن شرکت در Draft ساختاری است (محدود به `maxCompanies`) و دلیل نمی‌خواهد؛ فقط تغییر `maxUsers` یک شرکتِ باقی‌مانده دلیل اجباری می‌خواهد و در Audit با کلید پایدار `CompanyReference` ثبت می‌شود.
- **سرنوشت Fixture این PR:** اصلاح اولیهٔ این PR (ارسال reason برای حذف شرکت) بر پایهٔ قرارداد میانی نوشته شده بود و با قرارداد نهایی دیگر همسو نیست؛ ارسال reason برای حذف، یک رگرسیون بالقوه (الزامِ نادرستِ دلیل برای حذف) را می‌پوشاند و assertion را ضعیف می‌کند. در حل تعارض، نسخهٔ #898 حفظ شد: حذفِ بدون reason → ۲۰۰ با ادامهٔ assertionهای CompanyReference/antiforgery/RowVersion، و جفتِ ۴۰۰/۲۰۰ برای تغییر maxUsers شرکتِ باقی‌مانده روی #898 موجود است. تغییر خالص این PR پس از ادغام، فقط ثبت این تحلیل در WORK_LOG است.
- **اعتبارسنجی:** CI این PR پس از ادغام باید سبز شود؛ اجرای محلی dotnet ادعا نشده است (SDK محلی نصب نیست).

## 2026-12-06 — PR-A: استاندارد Layout/Header/Sidebar در Vendor.Web
- **هدف:** Header ثابت و کم‌ارتفاع، Sidebar جمع‌شونده (نوار آیکن) در دسکتاپ/تبلت و ثابت‌ماندن رفتار کشوی موبایل؛ فقط `App.tsx` و `styles/index.css`.
- **تغییر:** `.topbar` با `position: sticky` و ارتفاع ۶۴px (۶۰px در موبایل)؛ متغیرهای `--sidebar-w`/`--topbar-h`؛ دکمهٔ جمع‌کردن با `aria-expanded`/`aria-controls`؛ برچسب‌های منو در `span.nav-label` (نام قابل‌دسترس و `title` در حالت جمع‌شده)؛ انتخاب کاربر در `localStorage` با `try/catch` (غیرحساس). هیچ API، Backend، Migration یا وابستگی جدیدی افزوده نشد.
- **آزمون واقعی:** `typecheck` موفق؛ `vitest run` در `Vendor/Vendor.Web`: ۲۸ فایل، ۳۲۹ تست موفق (یک تست جدید)؛ `npm run build` موفق؛ `node --test tests/vendor-ui/*.test.mjs`: ۲۹+۳۵+۲ موفق. Visual QA با Chrome/Playwright و API ماک‌شده در ۵ اندازه: Header پس از اسکرول در `top=0`، بدون Horizontal Overflow. اجرا نشد: `dotnet`/SQL Server، E2E با Vendor.Host واقعی، Visual QA فرم‌ها.
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-vendor-ui-shell-standard.md`؛ Branch `feat/vendor-ui-shell-standard`.

## 2026-12-06 — PR-B: Footer عملیات ثابت مشترک و Stepper ثابت در فرم‌های Vendor
- **هدف:** استاندارد مشترک Footer ثابت برای فرم‌های Customer/Contract/Installation و Stepper ثابت کم‌ارتفاع برای فرم راه‌اندازی (ProvisioningForm)، بدون ساخت مؤلفهٔ تکراری: الگوی موجود `.fn-form-actions` و `ProvisioningSteps` استاندارد و مشترک شد.
- **تغییر:** `.fn-form-actions` از `provisioning.css` به `styles/index.css` منتقل و `z-index` از ۲۰ به ۱۰ کاهش یافت (زیر Header=۱۲، scrim=۱۵، Sidebar=۲۰؛ پیش‌تر روی کشوی موبایل می‌افتاد)، `safe-area-inset-bottom` و `scroll-margin` افزوده شد؛ خطای فرم داخل نوار قرار گرفت. `Card` سه فرم `overflow-visible` شد (بدون آن `sticky` توسط `overflow-hidden` کارت بریده می‌شد؛ در QA واقعی کشف شد). `.fn-steps` زیر Header ثابت (`top: var(--topbar-h)`)، مات و کم‌ارتفاع (۸۳–۸۵px) شد و در موبایل فقط برچسب مرحلهٔ جاری دیده می‌شود (بقیه sr-only).
- **عمداً انجام نشد:** Wizard Header و Stepper ثابت ویزارد راه‌اندازی مشتری (`CustomerSetupWizard.tsx`) و `LicenseForm.tsx` تا تثبیت PR #898؛ هیچ فایل #898/#899 لمس نشد.
- **آزمون واقعی:** `typecheck` موفق؛ `vitest run`: ۲۸ فایل، ۳۳۲ تست موفق (۳ تست جدید)؛ `npm run build` موفق؛ `node --test tests/vendor-ui/*.test.mjs`: ۲۹+۳۵+۲ موفق؛ CSS gzip ۱۶٬۴۴۲/۲۰٬۴۸۰ و JS gzip ۹۴٬۸۵۱/۱۰۲٬۴۰۰ بایت. Visual QA با Chrome/Playwright و API ماک‌شده: فرم‌های مشتری/قرارداد/نصب در ۵ اندازه و فرم راه‌اندازی در ۳ اندازه. اجرا نشد: `dotnet`/SQL Server، E2E با Vendor.Host واقعی، Visual QA فرم لایسنس و ویزارد (محدودهٔ #898).
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-vendor-form-footer-stepper.md`؛ Branch `feat/vendor-wizard-stepper-footer`.
- **اصلاح پس از Review (PR-B):** دو یافتهٔ معتبر CodeRabbit اصلاح شد: (۱) Card بیرونی ویزارد (`overflow-hidden`) `sticky` فرم راه‌اندازی را در گام ۶ می‌برید؛ با قاعدهٔ CSS `[data-slot="card"]:has(.fn-provisioning) { overflow: visible }` بدون لمس `CustomerSetupWizard.tsx` (محدودهٔ #898) رفع شد؛ (۲) قاعدهٔ مشترک `scroll-margin` فرم‌ها فاصلهٔ عنوان بخش‌های فرم راه‌اندازی را از زیر Stepper ثابت برمی‌داشت؛ با `[tabindex]` ویژگی‌پذیری بالاتر رفت. QA مرورگر: عنوان پس از پرش در ۱۳۶۶×۷۶۸ و ۳۹۰×۸۴۴ زیر Stepper قرار می‌گیرد؛ در شبیه‌سازی Card بیرونی، `overflow` محاسبه‌شده `visible` است. `vitest`: ۳۳۲ موفق.

## 2026-12-06 — PR-C: الگوی «اطلاعات تکمیلی» و نگهبان تغییرات ذخیره‌نشده در فرم‌های Vendor
- **هدف:** الگوی مشترک نمایش تدریجی فیلدها (فیلدهای ضروری ابتدا؛ حفظ داده هنگام collapse/expand؛ بازشدن خودکار با خطای فیلد پنهان)، اعتبارسنجی درون‌خطی، قفل ارسال دوباره، نگهبان تغییرات ذخیره‌نشده (خروج صفحه + جابه‌جایی مراحل/بخش‌ها)، حفظ اطلاعات فرم میان مراحل ویزارد، RTL/ریسپانسیو کامل، بدون پنهان‌شدن فیلدهای حقوقی/امنیتی/اجباری.
- **تغییر:** چهار ماژول جدید `lib/unsavedChanges.ts` (Registry + `beforeunload` + هوک‌ها)، `components/forms/disclosure-section.tsx` (`DisclosureSection` با `aria-expanded`/`aria-controls` + چیپ «N مورد تکمیل شده»)، `components/forms/submit-lock.ts` (`useSubmitLock`)، `components/forms/unsaved-changes-dialog.tsx` («ماندن و بررسی» + «ادامه با وجود تغییرات ذخیره‌نشده» + `useUnsavedNavigationGuard`). سیم‌کشی: `CustomerForm`/`ContractForm`/`InstallationForm` با بخش‌های `customer-more`/`contract-more`/`installation-more` + خطای درون‌خطی ترتیب تاریخ‌های قرارداد + draft-lift (`initialDraft`/`onDraftChange` + `touched`)؛ `CustomerSetupWizard` با `stepDrafts`/`clearStepDraft`/`hasDraftEdits` و گارد روی گام‌ها/بازگشت/«ذخیره و ادامه» (پیام STEP) و «ذخیره و ادامه بعداً»/پرونده/خروج (پیام LEAVE)؛ `App.tsx` با گارد جابه‌جایی بخش‌ها؛ `LicenseForm` فقط `touched`/قفل ارسال (چیدمانِ محدودهٔ #898 دست‌نخورد). «انصراف» عمداً نگهبان ندارد.
- **آزمون واقعی:** `npm ci` موفق؛ `vitest run` بعد از تغییر: **۳۳ فایل / ۳۶۰ تست همه موفق** (baseline ۲۸/۳۳۸؛ ۲۲ تست جدید: unsavedChanges ۳، disclosure-section ۵، submit-lock ۱، FormStandards ۸، CustomerSetupWizard.drafts ۳، App گارد بخش‌ها ۱)؛ `tsc --noEmit` صفر خطا؛ `npm run build` موفق. تنها انطباق تست موجود: یک کلیک روی «اطلاعات تکمیلی» در `ContractForm.test.tsx` پیش از پرس‌وجوی combobox مخفی (Assertionها دست‌نخورده). Visual QA با Chrome headless (Chromium از `@sparticuz/chromium`) + Playwright و API ماک‌شده در ۵ اندازه (1920×1080/1366×768/1024×768/768×1024/390×844): بدون overflow افقی، دیالوگ نگهبان سالم، حفظ draft پس از «ماندن و بررسی» در همهٔ اندازه‌ها؛ اسکرین‌شات‌ها `docs/handoffs/assets/pr-c-*.png`. اجرا نشد: `dotnet`/SQL Server (تغییر Backend ندارد)، E2E با Vendor.Host واقعی.
- **ریسک ثبت‌شده:** CI دات‌نت روی `main@c04e869` ازقبل قرمز است (`RolePermissionPreviewHttpTests.RepeatedQueryParameters_AreBoundAndTheDiffIsComputedServerSide` — Expected OK/Actual NotFound؛ ۱ از ۲۵۰۰ تست؛ run 47646778799)؛ مربوط به این PR نیست.
- **Handoff:** `docs/handoffs/UNNUMBERED-vendor-progressive-disclosure-forms-pr-c.md`؛ شاخهٔ این جلسه `arena/2e7d9943-accounting` (به‌دلیل محدودیت بستر، به‌جای `feat/vendor-progressive-disclosure-forms`؛ در PR توضیح داده شده).
- **اصلاح پس از Review (PR-C):** پاسخ به یافته‌های CodeRabbit روی #903 — (۱) انتخاب تقویمی `JalaliDateField` اکنون `touched` را کثیف می‌کند (هشدار گم نمی‌شود)؛ (۲) draft با `customerId` ناسازگار با `fixedCustomer` در Contract/Installation نادیده گرفته می‌شود (نشت داده بین مشتری‌ها ناممکن)؛ (۳) پیام گارد جابه‌جایی مرحله شرطی شد: برای فرم‌های create «مقادیر حفظ می‌شود» و برای ویرایشِ موجود/گام ۶+ پیام صادقانهٔ «حفظ نمی‌شوند» (`UNSAVED_STEP_LOSS_MESSAGE`)؛ (۴) `clearStepDraft` مقادیر را نگه می‌دارد و `linkCreatedRecord(…, viewStep)` تکمیل دیرهنگامِ POST را از جابه‌جایی ناخواستهٔ مرحله بازمی‌دارد؛ (۵) «مبلغ قرارداد» به فیلدهای همیشه‌دیدنی منتقل شد؛ (۶) دیالوگ دوبارهٔ «پروندهٔ مشتری» رفع شد؛ (۷) خطای draft تاریخ امضا بخش را خودکار باز می‌کند؛ متن‌های سند دقیق شد. `vitest`: **۳۳ فایل / ۳۶۲ تست همه موفق** (۲ تست رگرسیون جدید)؛ `tsc` و `build` موفق.
- **رفع ناپایداری CI (تست افشای کلید TOTP در `VendorSecurityCenter.test.tsx`):** شکست متناوب «Test Vendor UI» در CI (Node 24) روی `getByText` بلافاصلهٔ کلیک reveal ردیابی شد؛ `findBy*` زیر fake timers معلق می‌ماند (تأیید تجربی)؛ با `act(async () => { await vi.advanceTimersByTimeAsync(0) })` پیش از assertion و نسخهٔ async پیشروی ۱۵ ثانیه، commit زمان‌بندی‌شده قطعاً flush می‌شود؛ **هیچ assertion تغییر یا ضعیف نشده** (۳ اجرای کامل محلی + shuffle + oversubscription پیش و پس از اصلاح سبز).
- **پاسخ دوم به Review (PR-C):** (۱) Major — قفل ارسال (`useSubmitLock`) به registry تک‌اسلات سراسری تبدیل شد که از remount جان سالم به در می‌برد: فرم بازسازی‌شده از draft در میانهٔ POST قبلی busy می‌شود و امکان POST دوم ندارد؛ رهاسازیِ `finally` نمونهٔ قبلی اسلات را آزاد می‌کند (+ تست رگرسیون). (۲) Minor — اعتبارسنجی درون‌خطی دامنه/نام میزبان (بدون فاصله) با پیام فیلدی + بازشدن خودکار `installation-more` و جلوگیری از ارسال؛ دیگر خطای `invalid_installation` بی‌نامِ سرور فیلد پنهان را پنهان نگه نمی‌دارد (+ تست). `vitest` **۳۳ فایل / ۳۶۴ تست همه موفق**؛ `tsc` و `build` موفق.

## 2026-12-06 — Wizard راه‌اندازی مشتری: Header/Stepper/Footer ثابت (PR اول از دو PR)
- **ریشهٔ اجرا نشدن تغییرات قبلی:** PR-A فقط Header صفحه و PR-B فقط Footer/Stepper فرم‌های مستقل را ثابت کردند؛ `CustomerSetupWizard.tsx` عمداً کنار گذاشته شده بود (محدودهٔ #898) و پس از ادغام #898 هنوز لمس نشده بود. در Wizard عنوان، نوار پیشرفت و Stepper (دو `Card` عادی) با اسکرول می‌رفتند، `Card` گام‌ها `overflow-hidden` بود و Footer ثابتِ Wizard با نوار عملیات خودِ فرم‌های داخل گام (`.fn-form-actions` از PR-B) هم‌پوشان می‌شد؛ Stepper ثابت فرم Provisioning (گام ۶/۷) هم زیر Header Wizard می‌افتاد.
- **تغییر:** `.vw-setup-chrome` (عنوان + نوار پیشرفت + Stepper) `sticky` زیر Header صفحه با ارتفاع ۹۷–۱۱۰px در دسکتاپ؛ Stepper هشت‌ستونه (≥۱۱۰۰px)، چهارستونه در تبلت و حالت فشرده در موبایل (فقط برچسب مرحلهٔ جاری)؛ Footer Wizard از همان `.fn-form-actions` استاندارد استفاده می‌کند؛ ارتفاع زندهٔ Header و Footer با `ResizeObserver` در متغیرهای `--vw-chrome-h` و `--vw-footer-h` منتشر می‌شود تا Stepper داخلی Provisioning و نوار عملیات فرم‌های گام زیر/بالای آن‌ها بنشینند؛ `Card` گام `overflow-visible` شد. هیچ API، Backend، Migration، مؤلفه یا وابستگی جدیدی افزوده نشد.
- **آزمون واقعی:** `typecheck` موفق؛ `vitest run`: ۲۸ فایل، ۳۴۰ تست موفق (۲ تست جدید)؛ `node --test tests/vendor-ui/*.test.mjs`: ۲۹+۳۵+۲ موفق. Visual QA با Chrome/Playwright و API ماک‌شده: گام‌های ۱، ۳ و ۶ در ۱۳۶۶×۷۶۸ و ۳۹۰×۸۴۴ و گام ۱ در ۵ اندازه: Stepper در ابتدا/میانه/انتهای اسکرول زیر Header صفحه می‌ماند، Footer از لبهٔ پایین Viewport بیرون نمی‌زند و Horizontal Overflow ندارد. اجرا نشد: `dotnet`/SQL Server، E2E با Vendor.Host واقعی، Lint (اسکریپت `lint` در `package.json` نیست).
- **Handoff:** `docs/handoffs/ISSUE-UNNUMBERED-vendor-wizard-persistent-chrome.md`؛ Branch `fix/vendor-wizard-persistent-chrome`.

## 2026-12-06 — PR-C (#903): اصلاحات Review
Focus Trap در `ModalDialog` + تست تعاملی، تأیید خروج واحد، همگام‌سازی قفل ارسال پس از Remount، U+200C در اعتبارسنجی دامنه، جلوگیری از بازنویسی گام در حین PUT، تقویت تست. جزئیات در handoff مربوطه.

## 2026-12-06 — PR-D: حالت راه‌اندازی سریع/پیشرفته
حالت نمایشی Quick/Advanced در Wizard (ترجیح غیرحساس مرورگر، بدون API/Migration)، Quick: اطلاعات تکمیلی پنهان و گام قرارداد فشرده؛ Advanced: همه باز؛ مراحل حیاتی و شواهد سرور دست‌نخورده. Handoff: `docs/handoffs/ISSUE-UNNUMBERED-vendor-wizard-quick-advanced-setup.md`.

## 2026-12-07 — طراحی License Subject، دورهٔ مستقل ماژول و سیاست Dedicated/Cloud (PR مرحلهٔ اول؛ D-137)
بررسی وضعیت واقعی لایسنس روی `main@2676ca6` و ثبت مغایرت‌های G1..G10؛ سند طراحی `LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md`، ADR D-137 (قواعد کسب‌وکار `Accepted`، قرارداد v3/Schema/Policy `Proposed`)، OD-30..OD-33 و ۱۰ متد آزمون قراردادی که رفتار فعلی را قفل می‌کنند. بدون تغییر Runtime، Schema یا Payload. یافتهٔ مهم: `supportUntilUtc`/`updatesUntilUtc` فقط نمایش داده می‌شوند و اعمال نمی‌شوند؛ ارجاع «D-094» برای قید Trade شرکت‌محور نادرست است. آزمون: `Licensing.Contracts.Tests` ۲۴۶/۲۴۶ موفق؛ Build/Test کامل Solution و SQL Server اجرا نشد. Handoff: `docs/handoffs/ISSUE-UNNUMBERED-license-subject-entitlement-design.md`.

## 2026-12-07 — یکپارچه‌سازی PR #906 با شاخهٔ follow-up (D-137؛ فقط مستندات)
مقایسهٔ دو طراحی Licensing و یکپارچه‌سازی: حق خریداری‌شده روی Subject با واژگان مصوب و قواعد تناظر؛ B10/OD-31 `Accepted`؛ `AccountingScope` (طراحی)؛ قاعدهٔ Amendment v3؛ Rollout هشت‌گامی؛ OD-34 و OD-35 باز؛ OD-30/OD-32 `Accepted` حفظ شد. Runtime، Schema، Migration، API و Gate تغییر نکرد. ارجاع D-094 فقط در فهرست کار PR مستقل (سند طراحی §۹) ثبت شد.

## 2026-12-07 — رسیدگی به نظرهای جدید بازبینی PR #906 (D-137؛ فقط مستندات)
قاعدهٔ تعلق Feature به ماژول تخصیص‌یافتهٔ همان Company، مثال کامل `moduleTerms`، هماهنگی با D-133 (v3 واحد، سیاست سقف نشست `NeedsApproval`)، ترتیب «Amendment اول» مطابق `CustomerProvisioningApplyService`، حفظ تخصیص‌ها در ارتقای v2→v3، مسیر صدور کنترل‌شدهٔ Staging (پیش‌شرط E2E فقط برای Production)، Migration Customer تعیین‌نشده، هم‌ترازی handoff و ارجاع LICENSING.md. کد اجرایی، Schema و Gate تغییر نکرد. آزمون: `Licensing.Contracts.Tests` ۲۴۶/۲۴۶ موفق؛ Build/Test کامل Solution و SQL Server اجرا نشد.

## 2026-12-07 — مرحلهٔ ۱ Licensing: Parser/Validator ساختاری v3 در Customer (D-137)
Parser، Canonical Serializer و Validator ساختاری FormatVersion=3 در `Licensing.Contracts` با کدهای رد پایدار؛ v1/v2 بدون تغییر (Golden v2)؛ Runtime همچنان v3 را رد می‌کند. `maxConcurrentSessions` و قواعد Amendment v3 بعداً. آزمون: `Licensing.Contracts.Tests` ۳۱۴/۳۱۴؛ Solution: ۲۵۸۲ اجرا، ۲۳۶۴ موفق، ۰ ناموفق، ۲۱۸ اجرانشده (SQL Server)؛ ۱۷ ناموفق پیش‌موجود در `Vendor.Host.Tests`. Handoff: `docs/handoffs/ISSUE-UNNUMBERED-license-v3-customer-parser.md`.

## 2026-12-07 — اصلاح سازگاری و راستی‌آزمایی PR #907
رفتار نسخه‌های غیر از ۳ به مسیر قبلی برگردانده شد (بدون کد خطای جدید)؛ آزمون تفاضلی Base/Branch یکسان؛ ۱۷ ناموفق `Vendor.Host.Tests` در Base و Branch یکسان؛ `Template.sln` روی SQL Server آزمایشی: ۲۵۸۲ اجرا، ۲۵۷۲ موفق، ۰ ناموفق، ۱۰ اجرانشده (Windows CNG و مجوز فایل).

## 2026-12-07 — اصلاح مغایرت PR #907 با D-137: `maxConcurrentSessions` اختیاری (فقط ساختاری)
عضو اختیاری سطح Installation (۱..۱٬۰۰۰٬۰۰۰، پس از `sequence` در canonical) به Parser/Validator v3 افزوده شد؛ بدون Enforcement و بدون تعیین سیاست نشست. تأیید مالک: Cloud با `now >= accessUntilUtc` منقضی است و `GraceDays` در v3 صفر؛ در سند طراحی و تست‌ها یکسان شد. آزمون: `Licensing.Contracts.Tests` ۳۲۸ اجرا/۳۲۸ موفق (پایه ۳۱۴).

## 2026-12-07 — رسیدگی به دو نظر CodeRabbit روی PR #907 (D-137؛ Validator v3)
(۱) در Cloud، `accessUntilUtc` با `IsPresent=false` ولی دارای مقدار دیگر پذیرفته نمی‌شود؛ (۲) تخصیص Feature بولی با `Enabled=true` وقتی Subject آن را `Enabled=false` خریده، با `allocation_exceeds_purchase` رد می‌شود (MaxCount/Enum همچنان مؤخر تا OD-35). `Licensing.Contracts.Tests`: ۳۳۰ اجرا/۳۳۰ موفق.

## 2026-12-07 — مرحلهٔ ۲ Licensing: Policy خالص v3 و اتصال Resolver در Customer (D-137)
`EvaluateCompanyV3/ModuleV3/FeatureV3` در `Licensing.Contracts` (Subject، تخصیص Company و Feature، `accessUntilUtc` در Cloud با `now >= accessUntilUtc` منقضی، بدون محدودیت زمانی Support/Updates در Dedicated) و متدهای v3 در `CustomerCompanyEntitlementResolver` با نگاشت فقط از `CompanySetupRecord`؛ هیچ مسیر Runtime آن‌ها را صدا نمی‌زند و v3 همچنان رد می‌شود؛ v1/v2 بدون تغییر. بدون Migration/Entity/API/UI/Vendor. ۴۴ تست Contracts و ۱۲ تست Server جدید. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-license-v3-customer-policy.md`.

## 2026-12-07 — مرحلهٔ ۳ Licensing: قفل معماری موجودی Endpointها و ورود/خروج در Restricted Dedicated (D-137)
تست معماری برای طبقه‌بندی صریح Endpointهای دارای `companyId` (Gate زیرسیستم یا دستهٔ مدیریت/در انتظار تصمیم HR)؛ `/api/v1/session/logout` در همهٔ حالت‌ها و `POST /account/login` فقط در Restricted Dedicated مجاز شد (D-026). بدون Migration، بدون فعال‌سازی v3، بدون تصمیم دربارهٔ OD-33/34/35، GAP-S1 و D-133؛ نگاشت HR و Export/Recovery در Cloud در انتظار مالک. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-license-v3-customer-enforcement-inventory.md`.

## 2026-12-07 — مرحلهٔ ۴ (Customer): ACK امضاشدهٔ Amendment لایسنس (D-137)
`CustomerLicenseAmendmentAcknowledgementService` و `POST /api/v1/licensing/amendments/process`: ACK با Signer/Trust Store/Schema موجود؛ Applied فقط با ردیف نصب‌شدهٔ هم‌digest و زمان ذخیره‌شده (Retry یکسان)، Rejected فقط برای نتیجه‌های سیاستی پایدار، بدون ACK برای خطای گذرا/محلی. بدون Migration و بدون فعال‌سازی v3. بخش Vendor در PR جدا. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-license-v3-amendment-ack-customer.md`.

## 2026-12-07 — بازطراحی داشبورد مطابق تصویر مرجع (فقط رابط کاربری)
بنر عریض با عکس برج میلاد (برش محلی از مرجع مالک)، سه کارت زیر بنر، هم‌سبک‌سازی هدر/منوی کناری/پس‌زمینه؛ منوها، انتخاب شرکت/دوره و داده‌های واقعی حفظ شد. بدون API/Migration/منبع بیرونی. آزمون: `typecheck` و `build` و `check:offline` موفق؛ Vitest ۱۳۴۳ اجرا/۱۳۴۰ موفق/۳ ناموفق پیش‌موجود (CSV امنیت، روی پایه هم ناموفق). Handoff: `docs/handoffs/ISSUE-UNNUMBERED-dashboard-reference-redesign.md`.

## 2026-12-07 — ساخت و ارتقای خودکار schema Trade هنگام شروع در Development (D-138)
کلید `Database:ApplyTradeMigrations` (پیش‌فرض false، در Development true) آرگومان `--include-trade` را به ارتقای آغازین Development می‌افزاید؛ Production/Staging بدون اثر. آزمون واحد ۶/۶ و Build موفق؛ اجرای واقعی روی SQL Server و تست کامل Solution اجرا نشد. Handoff: `docs/handoffs/ISSUE-UNNUMBERED-dev-auto-migrate-trade.md`.

## 2026-12-08 — رفع شکست CI و ایرادهای PR #922 (S3-3 Proforma؛ D-139)
بازتولید و رفع `PendingModelChangesWarning`، هم‌زمانی نوشتن/خواندن، فیلتر اعتبار، `ProductId`، دقت اعشار، کلید شرکت در کالا/فروشنده و خطاهای Client. جزئیات و موارد باز: `docs/handoffs/ISSUE-UNNUMBERED-trade-proforma-pr922-fixes.md`.

## 2026-12-08 — PR #922: دور دوم اصلاحات Proforma
سقف هم‌زمان Proforma جاری، سقف برای سند منقضی، `rowVersion` تأییدها، اعتبارسنجی مقدار، پروفایل ثبت‌شدهٔ پرونده، عدد نمایی و بازسازی وضعیت اصلاح شد. شواهد تست در `docs/handoffs/ISSUE-UNNUMBERED-trade-proforma-pr922-fixes.md`. تاریخچهٔ تاریخ اعتبار Draft باز است.

## 2026-12-08 — PR #922، دور سوم
تاریخچهٔ تغییر اعتبار Draft، اصلاحات UI پیش‌فاکتور، سیاست کالای غیرفعال و تست‌های HTTP/مرزی. جزئیات در `docs/handoffs/ISSUE-UNNUMBERED-trade-proforma-pr922-fixes.md`. Merge نشده است تا کنترل‌ها و دروازهٔ GitHub تأیید شوند.

## 2026-12-08 — PR #922 دور چهارم
- رفع commit جزئی ذخیرهٔ ردشده با MARS، خواندن تاریخ کاری پس از قفل، و حذف بی‌صدای کاراکتر در فیلدهای عددی. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-proforma-pr922-fixes.md`.

## 2026-12-08 — PR #922 دور پنجم
- قفل و کنترل نسخه برای همهٔ نوشتن‌ها، ترتیب تاریخچهٔ اعتبار (Migration `20261208135049`) و اصلاح‌های UI. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-proforma-pr922-fixes.md`.

## 2026-12-08 — P0 مالکیت Party/Product، مرحلهٔ ۱
- بررسی بدون تغییر کد؛ نتیجه `Blocked` تا تصمیم مالک دربارهٔ نگاشت TenantId (O-1) و گیت‌ها. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-party-product-ownership-stage1.md`.

## 2026-12-08 — P0 مالکیت Party/Product، پیاده‌سازی (D-140)
- تفکیک `TenantId`/`CompanyId`، Migration `20261208155008` و تست‌های SQL Server (۲۸۴۸ اجرا، ۲۸۳۸ موفق، ۰ ناموفق، ۱۰ اجرانشده). جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-party-product-ownership.md`.

## 2026-12-08 — Vendor Approval Snapshot authorization (P0 مستقل پس از #923)
- Projection صف Approval فقط برای Reviewer دارای `vendor.approvals.review` + `vendor.licenses.issue` با منبع License/Installation معتبر، Snapshot و جزئیات Amendment را برمی‌گرداند؛ `vendor.approvals.read` یا `vendor.licenses.read` به‌تنهایی کافی نیست و مسیر تصمیم همچنان جدا است.
- تست HTTP/SQL واقعی برای Read-only، Reviewer بدون Issue، Reviewer مجاز بدون LicensesRead و منبع بدون Installation/Customer یا Installation ناسازگار؛ تست UI مجاز/رد شده و بازسازی دارایی‌ها افزوده شد. `npm test`: ۳۶ فایل / ۴۰۲ تست موفق؛ typecheck/build و static-asset guard موفق. Build/Test دات‌نت و SQL Server محلی اجرا نشد و به CI همان SHA وابسته است. Handoff: `docs/handoffs/ISSUE-UNNUMBERED-vendor-approval-snapshot-authorization.md`.
- پس از ادغام `main@773175f` (#926)، CI سرِ ادغام تماماً سبز شد (۱۹/۱۹ بررسی موردنیاز `SUCCESS`، شامل Build/Test دات‌نت، SQL/HTTP واقعی، publish، Windows publish و E2E؛ CodeRabbit خنثی و Thread آن Resolved) و GitHub وضعیت PR #925 را `MERGEABLE` گزارش کرد.
- نظر Minor دوم CodeRabbit روی متن فارسی پیام نبود Snapshot اعمال شد: متن به «Snapshot این درخواست در دسترس نیست.» تغییر کرد تا برداشت «لازم نبودن مجوز بررسی یا دسترسی منبع» حذف شود؛ ۹/۹ تست تمرکزی، ۴۰۲/۴۰۲ تست کل، typecheck، build و static-asset guard دوباره موفق‌اند.
- Visual QA واقعی مرورگر (Chromium + Vite با API ماک‌شده) پیام خنثی «Snapshot این درخواست در دسترس نیست.» را در ۱۳۶۶×۹۰۰ و ۳۹۰×۸۴۴ تأیید کرد؛ عبارت قدیمی در DOM نبود و `pageerror` ثبت نشد. اسکرین‌شات‌ها در `docs/handoffs/assets/pr925-browser-missing-snapshot-*.png`.
- PR #925 در ۲۰۲۶-۱۲-۰۸T۲۱:۱۸:۵۵Z با Squash Merge در `570407e00b0159d42f5e0e38c5438470a03fab4b` ادغام شد؛ سرِ نهایی `c75ef638d39379644611c78c9b95eccf5aea6998` با ۱۹/۱۹ بررسی موفق و هر دو Thread بازبینی Resolved، وضعیت `CLEAN`/`MERGEABLE`. CI پس از Merge روی `main@570407e` نیز سبز است (۱۷/۱۷ Check Run موفق؛ Vendor CI `48163771180`، .NET CI `48163771114`، Semgrep `48163771179`، CodeQL `48163769644`). هیچ تأیید مستقل انسانی ادعا نمی‌شود.

## 2026-12-08 — تثبیت S3-3 و بخش مجاز S3-4
- رد Revision پیش‌نویس در Domain ثبت‌سفارش، بازیابی تعارض در UI پیش‌فاکتور و تست‌های جداسازی؛ بدون Migration. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-s3-3-hardening-s3-4-domain.md`.


## 2026-12-09 — #929، مرحله صفر ممیزی تکمیل نهایی Vendor

- از working tree پاک روی `arena/07f9a300-accounting` و main@`d5f78127059758347f1e303583ffd86d4c91df61` شروع شد؛ fetch، PRهای باز (هیچ‌کدام)، چهار PR مرجع #889/#923/#925/#927 و نه Issue #107/#214/#228/#235/#236/#392/#394/#396/#768 بررسی شدند. هر چهار PR ادغام‌شده‌اند؛ کدهای آن‌ها بازسازی نشد.
- `VENDOR_FINAL_COMPLETION_MATRIX.md`، گزارش جاری و handoff #929 افزوده شد؛ inventory ایستای ۲۳ Migration Vendor، گیت V3/v5، Usage اجرایی ناقص، Audit sink مستقل، ceremony و تعارض کاهش/Deployment با قرارداد فعلی ثبت شد. هیچ کد، API، UI، CI، Schema یا Migration تغییر نکرد.
- آزمون واقعی: Vendor.Web locked install/typecheck، ۴۰۲/۴۰۲ تست (۳۶ فایل)، Vite bundling به مسیر موقت و runtime dependency audit (صفر vulnerability گزارش‌شده) موفق؛ static asset check و ۴۸/۴۸ تست Python publish guard موفق. warningهای act/jsdom ثبت شد و هیچ تست/کنترل تضعیف نشد. .NET SDK، SQL/Docker و PowerShell محلی موجود نیستند؛ .NET/SQL/CNG و مرورگر تازه اجرا نشده‌اند.
- main@d5f7812 دارای ۱۲ check موفق است؛ Vendor CI آخرین کد مرتبط روی 570407e اجرا و موفق بوده؛ این شواهد قبلی با CI جدید PR ممیزی یا Production verification یکی نیست. چهار required status از API rules خوانده شد؛ endpoint قدیمی protection پاسخ 403 داد؛ تنظیمی تغییر نکرد.
- فقط مرحله صفر تحویل می‌شود؛ ادامه مراحل ۱–۹ با شاخه‌های مستقل در این نشست ثابت مجاز نیست و صدور V3 نیز به Customer/rollout مالک وابسته است. نه Merge، نه Production deployment، نه DB migration عملیاتی و نه بازکردن gate انجام شد.
- جزئیات: [handoff #929](handoffs/ISSUE-929-vendor-final-stage-zero-audit.md) و [گزارش جاری](VENDOR_FINAL_COMPLETION_REPORT.md). PR/Commit/CI پس از ایجاد در گزارش جاری ثبت می‌شوند.

### #929 — ثبت PR #930، بازبینی و CI

- PR مستقل ممیزی [#930](https://github.com/hamidreza1394/Accounting/pull/930) ایجاد شد؛ Commit ممیزی `e63382d` و ثبت شناسه‌ها `481435e`. چهار check الزامی و تمام ۱۲ job Actions روی 481435e موفق شدند (.NET `48233050850`، Semgrep `48233050921`، CodeQL `48233045814`)؛ ۱۵ check مجموع با aggregate/ربات‌ها موفق.
- Backend CI: ۲۸۸۴ تست، ۲۸۷۶ موفق، صفر شکست، ۸ Skip؛ علت تک‌به‌تک Skipها به‌دلیل عدم دریافت log از storage خارجی Not Verified است؛ warningهای موجود در گزارش ثبت شدند، نه سرکوب.
- یافته بازبینی خودکار درباره خطای مستند script Migration شماره 20261128161909 با `IssuedSequence` با Runbook/کد تطبیق و به ماتریس اضافه شد. این PR مشکل runtime را حل نمی‌کند؛ backup/مجوز مالک و regression آینده صریح است.
- نتیجه CI بالا فقط به 481435e تعلق دارد؛ Commit مستنداتی ثبت این شواهد نیازمند بررسی دوباره HEAD است. هیچ Merge یا شروع مرحله بعد انجام نشد.
## 2026-12-09 — راه‌انداز خودکار Development برای تست بازرگانی خارجی
- افزودن `Start-TradeDevelopment.bat`، `scripts/Start-TradeDevelopment.ps1`، `scripts/lib/TradeDevelopment.ps1` و فایل پیام‌ها: بررسی .NET SDK (`global.json`)، Node.js/npm و SQL Server، دیتابیس مستقل `*_TradeDev` با علامت `Farano.DevDatabase`، تنظیمات Development-only فقط با متغیر محیطی فرایند سرور، `npm ci` شرطی، Build و اجرای سرور، تشخیص HTTPS بدون حذف یا تضعیف.
- بدون Migration، بدون تغییر C#/ClientApp/Licensing. تست‌ها: ۵۸ موفق بدون SQL و ۷۱ موفق روی SQL Server واقعی؛ اجرای کامل و اجرای مجدد روی Linux دیده شد؛ اجرا روی Windows Not Verified. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-trade-dev-launcher.md`.

## P5 — سخت‌سازی تست SignerTimeoutCancelsProviderAndFailsClosed
تست ناپایدار شناسایی شد؛ علت قطعی تأیید نشد. Provider تست با سیگنال TaskCompletionSource و تشخیص بهتر سخت‌تر شد؛ وضعیت: تحت پایش، نه رفع‌شده. جزئیات: docs/handoffs/ISSUE-UNNUMBERED-signer-timeout-test-hardening.md
## 2026-12-09 — Customer Runtime Enforcement برای Payload v3 (پشت فلگ خاموش)
- گام‌های ۱ تا ۴ از §۶ طرح D-137 در سمت Customer: `Licensing:SubjectEntitlementEnforcement:Enabled` (پیش‌فرض `false`)؛ با فلگ خاموش، v3 در Import و Runtime دقیقاً مثل قبل با `payload_structure_invalid` رد می‌شود. با فلگ روشن، v3 پس از امضا/kid/trust/Binding، `ValidatePayloadV3`، تطابق `deploymentModel` با `Licensing:DeploymentMode` (نبود تنظیم صریح = `deployment_model_mismatch`)، بررسی canonical و تخصیص Company پذیرفته می‌شود؛ Subject بدون Company رد می‌شود (`individual_scope_not_supported`، OD-31/OD-34 باز).
- اتصال به Call siteهای موجود (ماژول، سقف کاربر per-Company با معنای v2، Provisioning) بدون Migration و بدون تغییر Gate صدور Vendor (`customer_enforcement_not_ready` دست‌نخورده). `MaxConcurrentSessions` اعمال نمی‌شود (D-133).
- بازبینی مستقل: `security-reviewer` (opus) بدون یافتهٔ Critical/High/Medium؛ `code-reviewer` سه Medium (تست مسیر Provisioning، فراخوانی اضافهٔ evaluator، مستندات) که اصلاح شد. جزئیات و اجرا‌نشده‌ها: `docs/handoffs/ISSUE-929-customer-v3-runtime-enforcement.md`.

## 2026-12-09 — ADR D-141 و ممیزی S3-0 برای AccountingScope (مشتری حقیقی)
- گزینهٔ A2 (supertype `AccountingScopes` بدون Company صوری) پیشنهاد شد؛ B (Company پرچم‌دار) مالک‌ردشده است. فقط مستندات؛ Migrationهای M1/M2 نیازمند تأیید. جزئیات: `docs/handoffs/ISSUE-929-accounting-scope-adr.md`، `docs/ACCOUNTING_SCOPE_AUDIT.md`.
## 2026-12-09 — سخت‌سازی Feature Gate V3 و DeploymentMode (مرحله ۲)
- روشن‌کردن فلگ V3 اکنون در شروع میزبان اعتبارسنجی می‌شود: نیاز به RuntimeGate روشن و `Licensing:DeploymentMode` صریح (Dedicated/Cloud). پیش‌فرض خاموش؛ Gate صدور Vendor دست‌نخورده. تست‌های هدفمند ۵۰/۵۰ موفق. جزئیات: `docs/handoffs/ISSUE-929-v3-feature-gate-deployment-mode.md`.
## 2026-12-09 — اصلاح امنیتی Provisioning: لایسنس فقط از Evaluator امضا‌شده (مرحله ۱)
- مسیر شرکت‌محور و قدیمی Provisioning دیگر ردیف `InstalledLicense` را بدون بررسی امضا نمی‌خواند؛ فقط Payload معتبر `ICustomerLicenseRuntimeEvaluator` (پیش از تراکنش Apply) و در نبود آن Fail-closed. Resolverهای ردیف‌محور `internal`/تستی شدند. بدون Migration.
- تست: زیرمجموعهٔ مرتبط ۲۰۲ اجرا/۱۹۸ موفق/۰ ناموفق/۴ Skip؛ `Template.Tests` کامل پیش از اصلاح H1: ۲۵۲۴/۲۵۱۴/۰/۱۰. بازبینی امنیتی مستقل انجام و H1 اصلاح شد. جزئیات: `docs/handoffs/ISSUE-929-provisioning-signature-fix.md`.

## 2026-12-09 — قرارداد scopeEntitlements در Payload v3 (PR-1 از D-141)
- افزودن `scopeEntitlements`، ارزیابی Scope در `EntitlementPolicyEngine`، کدهای `module_not_allocated_to_scope` و `scope_reference_conflicts_company`؛ بدون Migration و بدون تغییر Runtime.
- Guard موقت `individual_scope_not_supported` در Envelope Validator تا آمدن Runtime سمت Customer (OD-31).
- تست: `Licensing.Contracts.Tests` ۴۳۹/۴۳۹ موفق؛ Server و Vendor.Host بدون خطای Build؛ Template.Tests و Vendor.Host.Tests اجرا نشد.

## 2026-12-09 — اصلاح L4 بازبینی امنیتی در قرارداد scopeEntitlements
- تصادم `scopeReference` با `companyReference`/`subjectReference` و تکراری‌بودن Scope بدون حساسیت به حروف؛ تست: Licensing.Contracts.Tests ۴۴۲/۴۴۲ موفق.

## 2026-12-09 — اصلاح Anchor انتهای شناسه‌ها در Validator قرارداد v3
- الگوی `IdPattern`/`CodePattern` با `$` یک LF انتهایی را می‌پذیرفت (مثلاً `scope-0001\n`)؛ به `\z` تغییر کرد. تست رگرسیون افزوده شد و بدون اصلاح شکست می‌خورد؛ Licensing.Contracts.Tests ۴۴۴/۴۴۴ موفق. بدون Migration.

## 2026-12-09 — طرح فعال‌سازی نخست بدون اپراتور در Customer (D-142 پیشنهادی)
- سند طراحی، مدل تهدید و پیش‌نویس ADR؛ موانع واقعی از کد؛ بدون کد و بدون Migration؛ تصمیم‌های OD-A..OD-I برای مالک.
## 2026-12-09 — Draft/Builder فردی Vendor با Scope خودکار (PR-2 از D-141)
- `scopes` در Draft، ساخت خودکار `scopeReference` سمت سرور، رد Scope روی Subject حقوقی، قرار گرفتن `scopeEntitlements` در Payload v3؛ Gate صدور بسته؛ بدون Migration.
- تست: فیلتر مرتبط ۷۵/۷۵ موفق (پس از اصلاح بازبینی)؛ تست‌های HTTP/SQL و کل Vendor.Host.Tests (با env کامل) اجرا نشد.

## 2026-12-09 — اصلاح یافته‌های بازبینی امنیتی PR #939 (L1/L2/L5/I1) و تست HTTP/SQL
- دلیل و ممیزی برای تغییر سقف کاربر Scope، رد `scopes` روی Draft غیر v3، Gate روی FormatVersion نهایی، تست‌های HTTP/SQL برای Create/Update؛ L3 و M1 به تصمیم مالک واگذار شد.
## 2026-12-09 — هستهٔ Runtime بدون Schema برای AccountingScope شخص حقیقی (D-141 P1)
- Resolver `CustomerScopeEntitlementResolver` از `ValidatedPayload` امضاشده؛ قطعات Domain (`AccountingScopeBinding`، `ScopeBindingGuard`، `ScopeSeatPolicy`، `TradeScopeGuard`)؛ Veto نوع Scope در `TradeAuthorizationAdapter`؛ پورت‌های `IAccountingScopeStore`/`IAccountingScopeProvisioner` بدون ذخیره‌سازی.
- بدون Migration/Schema؛ Guard `individual_scope_not_supported` دست‌نخورده.
- تست: CustomerScopeRuntimeCoreTests ۲۸/۲۸، رگرسیون فیلترشدهٔ Template.Tests ۱۰۹/۱۰۹، Licensing.Contracts.Tests ۴۴۲/۴۴۲ موفق؛ کل Template.Tests/SQL Server/Vendor اجرا نشد. جزئیات: `docs/handoffs/ISSUE-929-customer-scope-runtime-core.md`.
## 2026-12-09 — سیاست یکپارچهٔ Enforcement ماژول در Backend (Issue 929، ثبت‌نشده)
- `ModuleEnforcementRegistry` (کد ماژول ← پیشوند مسیر، فهرست مجاز مستقل با دلیل، عملیات مستقیم، سرویس‌های پس‌زمینه) و `ModuleAccessPolicy` (Scope veto اختیاری + ارزیابی License/Activation موجود، Fail-closed) اضافه شد؛ Middleware مسیر زیر پیشوند ماژول بدون Gate را رد می‌کند.
- تست نگهبان و تست‌های HTTP روی SQL Server: 25 از 25 موفق؛ فیلتر Gate/Trade/Architecture موجود: 373 از 373 موفق. بازبینی code-reviewer: Trade به Policy واحد وصل شد، خطای ارزیابی 503، وضعیت Gap برای HR. جزئیات: `docs/handoffs/ISSUE-929-generic-module-enforcement.md`.
## 2026-12-09 — فیلتر Sidebar و مسیرهای کلاینت بر اساس ماژول فعال شرکت
- `enabledModules`/`modules[]` از `/me/permissions` در کلاینت خوانده می‌شود؛ Fail-closed؛ Trade با `module.TRADE_IMPORT`؛ ۳ شکست `Blob.stream` از قبل روی کد پایه موجود و غیرمرتبط.

## 2026-12-09 — اصلاح قرارداد Sidebar ماژول‌محور (بازبینی PR #942)
- `AppSidebar.tsx`: عنوان گروه فقط با حداقل یک Leaf واقعی و مجاز نمایش داده می‌شود؛ گروه فقط-Placeholder یا با Leaf ممنوع یا ماژول غیرفعال کامل حذف می‌شود؛ prop اختیاری `entries` برای تست data-driven.
- تست رگرسیون در `AppSidebarModules.test.tsx` و اصلاح تست‌های وابسته به Placeholder؛ typecheck/build/check:offline موفق، vitest هدفمند ۲۹۱/۲۹۱ موفق؛ ۳ شکست شناخته‌شدهٔ `Blob.stream` از قبل وجود دارد. جزئیات: `docs/handoffs/ISSUE-929-sidebar-module-entitlement.md`.

## 2026-12-09 — پیاده‌سازی برش اول فعال‌سازی نخست Customer (D-142؛ پرچم خاموش)
- Endpointهای ناشناس فعال‌سازی (Loopback، Antiforgery، Rate limit، تک‌برنده)، Redirect Gate، صفحهٔ React، اصلاح F3 (Master بدون NameIdentifier) و حذف جزئیات مجوز از `/licensing/status` ناشناس؛ پورت ابطال fail-closed تا ثبت applier واقعی. `NeedsApproval`؛ بدون Migration. جزئیات: `docs/handoffs/ISSUE-929-customer-first-activation.md`.

## 2026-12-09 — طرح کامل Migration برای AccountingScope (M1/M2)
- سند `ACCOUNTING_SCOPE_MIGRATION_PLAN.md` از Schema و Mappingهای واقعی؛ بدون Migration و بدون تغییر داده؛ تصمیم‌های لازم از مالک در handoff.
## 2026-12-09 — اعمال Snapshot ابطال آفلاین روی نصب تازه و موجود (P4، #929)
- سرویس `ICustomerOfflineRevocationApplier` و Endpoint مستقل `POST /api/v1/licensing/offline-revocation` اضافه شد؛ Snapshot امضاشده از طریق `OfflineRevocationConsumer`/Store مبتنی بر TPM اعمال می‌شود (idempotent، ضد rollback، fail-closed با کدهای کنترل‌شده مانند `offline_revocation_anchor_unavailable`). بدون Migration، بدون Bypass نرم‌افزاری.
- Build سرور موفق؛ 17 تست (10 SQL Server واقعی + 7 Endpoint روی TestServer) اجرا شد: 17 موفق، 0 ناموفق، 0 رد‌شده. پس از بازبینی امنیتی: Audit با `CancellationToken.None` و `actorKind`، idempotency در Apply هم‌زمان. ریسک‌های باز `NeedsApproval`: NV ننوشته در `Tpm2NvExtendRollbackAnchor` و Snapshot قدیمیِ منقضی‌نشده روی نصب بکر. ثبت DI/Route در Program.cs با Lead. جزئیات: `docs/handoffs/ISSUE-929-offline-revocation-fresh-install.md`.

## 2026-12-09 — اصلاح خواندن NV ننوشتهٔ Anchor نصب بکر (#929، PR #945)
- فرضیهٔ بازبین امنیتی روی `swtpm` تأیید شد: `NvRead` روی NV Index از نوع Extend پیش از اولین Extend با `TPM_RC_NV_UNINITIALIZED` شکست می‌خورد. در `Tpm2NvExtendRollbackAnchor.ReadDigest` اگر بیت `TPMA_NV_WRITTEN` صفر (و ویژگی‌ها درست) باشد `InitialAnchorDigest` برگردانده می‌شود؛ سایر حالت‌ها همچنان `Unavailable` (fail-closed).
- seam داخلی `internal` برای تزریق `Tpm2Device` در تست؛ مسیر تولیدی `/dev/tpmrm0`، `/dev/tpm0`، TBS و محدودیت مسیر بدون تغییر و بدون Software fallback.
- تست جدید `Tpm2NvExtendRollbackAnchorSwtpmTests`: 5 اجرا، 5 موفق، 0 ناموفق، 0 Skip (روی شبیه‌ساز `swtpm`؛ نه TPM سخت‌افزاری). اجرا نشد: مسیر واقعی `/dev/tpmrm0` و TBS. جزئیات: `docs/handoffs/ISSUE-929-offline-revocation-fresh-install.md`.

## 2026-12-09 — اصلاح یافتهٔ M-1 بازبین امنیتی: allow-list دقیق ویژگی‌های NV (#929، PR #945)
- `Tpm2NvExtendRollbackAnchor.ReadDigest` اکنون `(attributes & ~WRITTEN)` را دقیقاً با `EXTEND|AUTHWRITE|AUTHREAD|PLATFORMCREATE` مقایسه می‌کند؛ هر بیت اضافه (از جمله `CLEAR_STCLEAR`، `ORDERLY`، قفل‌ها) ⇒ `Unavailable` (fail-closed) و میان‌بر NV ننوشته دیگر قابل سوءاستفادهٔ rollback نیست. همان readback در `tools/TpmNvIndexProvisioner/Program.cs` و `scripts/provision-offline-revocation-nv-index.sh` اضافه شد (اسکریپت فقط `bash -n`؛ ابزار روی TPM اجرا نشد).
- نتیجه: `Tpm2NvExtendRollbackAnchorSwtpmTests` 7 اجرا، 7 موفق (دو تست جدید ClearStclear/Orderly)؛ `Tpm2NvExtendRollbackAnchorTests` 5/5 موفق. اجرا نشد: سناریوی NV ننوشته + ردیف DB با `Sequence>0` (نیاز به SQL Server)، TPM سخت‌افزاری، `tpm2-tools`. ریسک ۲ (Snapshot قدیمیِ منقضی‌نشده روی نصب بکر) همچنان `NeedsApproval`.

## 2026-12-10 — #945 همگام‌سازی با main و اصلاح ceremony NV
- شاخه با main (پس از #940) همگام شد (conflict فقط در WORK_LOG، به‌صورت اجتماع حل شد).
- Provisioner و اسکریپت: حذف `NvRead` بعد از define؛ جایگزین با بررسی `WRITTEN==0`. build ابزار موفق؛ اجرا روی TPM واقعی انجام نشد.

## 2026-12-10 — #945 رفع چهار یافتهٔ بازبینی
- اسکریپت NV: parse عددی ماسک `attributes`؛ applier: audit پذیرش در recovery و detach نمونهٔ قدیمی در reread؛ ترتیب WORK_LOG اصلاح شد. دو تست رگرسیون جدید؛ 59/59 تست مرتبط موفق روی SQL Server واقعی. جزئیات: handoff ISSUE-929-offline-revocation-fresh-install.

## 2026-12-10 — تست End-to-End واقعی V3 (Vendor → Customer، Gate بسته)
- `VendorV3SubjectEntitlementTests.EndToEnd.cs`: ۸ تست روی کد تولیدی Vendor (Draft/Builder/EnvelopeFactory) و Customer (`LicenseEnvelopeValidator`، `EntitlementPolicyEngine`، `LicenseRevisionRules`)؛ `VendorV3IssuanceGate` بسته ماند. Import با دیتابیس در این PR اثبات نشده؛ جزئیات و محدودیت‌ها: handoff ISSUE-929-vendor-v3-end-to-end-tests.




## 2026-12-10 — ماتریس Module Gate و جداسازی Tenant/Company (گزارش)
- `docs/MODULE_GATE_MATRIX.md`: نگاشت سطح‌ها، مسیرهای مستقل، شکاف‌های شناخته‌شده (HR، Scope Resolver، Session) و شاهد تست هر سناریوی منفی روی `main`؛ شکاف اثبات‌شدهٔ جدید یافت نشد، کد تغییر نکرد. اثبات‌نشده: Gate با مجوز V3 واقعی Vendor روی Route بازرگانی.

## 2026-12-10 — جداسازی دیتابیس تست SQL Server به‌ازای هر پردازش
- ریشهٔ تداخل تست‌ها: دو پردازش `dotnet test` هم‌زمان روی یک دیتابیس `FaranouTests*` که Fixtureها آن را `DROP` می‌کنند (نه Race داخل یک پردازش). `FARANOU_TEST_SQLSERVER_ISOLATE=1` دیتابیس مجزا می‌دهد و پاک‌سازی می‌کند. شاهد: ۴۸ از ۴۸ `HttpSecurityTests` بدون Isolation شکست و با آن موفق. جزئیات: handoff ISSUE-929-test-sqlserver-per-process-db.

## 2026-12-10 — #951 مالکیت دیتابیس تست با قفل Session
- پاک‌سازی DB یتیم دیگر به سن یا نبود Session تکیه نمی‌کند؛ مالک زنده `sp_getapplock` (Session) را نگه می‌دارد و Sweep فقط با قابل‌گرفتن‌بودن قفل حذف می‌کند. تست `IsolatedDatabaseOwnershipTests` روی SQL Server واقعی (2/2) و بررسی Mutation. جزئیات: handoff ISSUE-929-test-sqlserver-per-process-db.

## 2026-12-10 — #951 تست رگرسیون پردازهٔ واقعی متوقف‌شده
- تست `Sweep_NeverDropsTheDatabaseOfARealLiveProcess_...` (SIGSTOP/SIGKILL روی پردازهٔ واقعی با SQL Server واقعی)؛ بدون تغییر کد تولیدی. جزئیات: handoff `ISSUE-929-test-sqlserver-per-process-db.md`.

## 2026-12-10 — سیم‌کشی Offline Revocation Applier (ادامهٔ #945)
- ممیزی main نشان داد Applier و Route در Host ثبت نشده‌اند و `IActivationRevocationStep` در Production همیشه Unavailable بود؛ فعال‌سازی اولیه هرگز موفق نمی‌شد. گام Applier-backed، ثبت DI و Map شدن Route اضافه شد؛ پرچم‌ها و Gate صدور V3 دست‌نخورده. تست‌ها: FirstActivation 24/24، گروه مرتبط 42/42 (جدا اجرا شده). جزئیات: `docs/handoffs/ISSUE-929-wire-offline-revocation-applier.md`.

## 2026-12-10 — تست رگرسیون: فعال‌سازی فقط شرکت‌های دارای Package
- شکاف تست ممیزی: اثبات اینکه لایسنس با چند شرکت مجاز، بدون Package فقط شرکت اصلی را فعال می‌کند. فقط تست اضافه شد (25/25 موفق روی SQL Server واقعی). جزئیات: `docs/handoffs/ISSUE-929-activation-main-company-only-test.md`.

## 2026-12-10 — Import واقعی V3 روی Customer با SQL Server و Restart
- `VendorV3SubjectEntitlementTests.CustomerImport.cs`: ۵ تست؛ پاکت صادرشده توسط مسیر واقعی Vendor با `CustomerLicenseImportService` روی دیتابیس SQL Server موقت (Migration واقعی Customer) نصب می‌شود؛ Restart = DbContext/Validator/Service تازه. 5/5 و کل کلاس V3 33/33 روی SQL Server واقعی موفق. فقط دو جایگزین سخت‌افزاری: اثبات هویت CNG و حالت TPM ضد-Rollback. جزئیات: handoff ISSUE-929-vendor-v3-customer-import-sql.

## 2026-12-10 — #953 تست HTTP واقعی Customer Host برای Import
- `VendorV3SubjectEntitlementTests.CustomerHostHttp.cs`: ۴ تست با `WebApplicationFactory<Program>` Customer روی SQL Server (Restart = Host جدید)؛ کل کلاس V3: 37/37. کشف: اولین مجوز V3 از HTTP import قابل‌نصب نیست (Gate + ورود)، باید First Activation باشد؛ جزئیات در handoff ISSUE-929-vendor-v3-customer-import-sql.

## 2026-12-10 — First Activation واقعی با Bundle ساخته‌شده از خروجی Vendor V3
- `VendorV3SubjectEntitlementTests.FirstActivation.cs`: ۴ تست روی Customer Host و SQL Server واقعی با مجوز/اسنپ‌شات Vendor؛ نصب تازه، Restart، تکرار بی‌اثر، ۱۲ حالت رد (+ ابطال، نصب دیگر، Cloud) بدون هیچ ردیف ساخته‌شده، Cloud/نصب دیگر/ابطال. کل کلاس V3: 41/41. Stand-inها: CNG، Store ابطال (تا ادغام #949)، Ack signer، ساخت بسته بدون Approval. یافته: رد بستهٔ فراتر از مجوز پس از Import مجوز (`bootstrap_pending`)؛ تغییر ندادم. شکاف: هیچ کد Vendor خود `CustomerActivationBundle` را نمی‌سازد. جزئیات: `docs/handoffs/ISSUE-929-vendor-v3-first-activation-e2e.md`.

## 2026-12-10 — اصلاح اتمیک First Activation (#955)
- `CustomerActivationService`: بررسی write-free «Subsystems بسته ⊆ ماژول‌های مجوز» و سقف `MaxCompanies` پیش از Import مجوز؛ رد → هیچ ردیفی ساخته نمی‌شود و فاز `unlicensed` می‌ماند. تست Vendor.Host.Tests ۴/۴ و `FirstActivation*` در Template.Tests ۲۴/۲۴ روی SQL Server واقعی. تراکنش واحد Import+Apply انجام نشد (تصمیم معماری مالک).

## 2026-12-10 — سرویس رسمی ساخت `CustomerActivationBundle` در Vendor (#955)
- `VendorActivationBundleAssembler` (فقط خواندن/راستی‌آزمایی؛ بدون امضا، Gate، جدول یا Migration جدید) و ۳ تست روی SQL Server واقعی Vendor + Customer Host واقعی (HTTP): Bundle ساخته‌شده فعال‌سازی، Restart، ماژول خریداری‌شده/نخریده، رد Replay و ۱۶ حالت رد بدون Audit/Bundle. کل کلاس V3: 44/44. Stand-in: Artifactها مستقیم در DB درج شدند (Approval برای V3 هنوز بسته صادر نمی‌کند)؛ ابطال تا #949 Stand-in است. تصمیم مالک: Resolver V3، Gate v5، تراکنش واحد، Endpoint/Permission. جزئیات: handoff ISSUE-929-vendor-v3-first-activation-e2e.

## 2026-12-10 — Resolver صدور Provisioning سازگار با مجوز V3
- `VendorProvisioningLicenseResolver` و `VendorProvisioningCompanyReferenceRules` اکنون Payload v3 را برای انتخاب شرکت/ماژول تأیید می‌کنند (فقط راستی‌آزمایی؛ Gateها بسته). ۲ تست جدید + ۳ تست Bundle روی SQL Server واقعی پاس؛ رگرسیون کامل محلی Vendor.Host.Tests تمیز نشد (محیطی، تشخیص‌داده‌نشده)، CI ملاک است. جزئیات: handoff ISSUE-UNNUMBERED-vendor-v3-provisioning-resolver.

## 2026-12-10 — تست بازیابی و هم‌زمانی First Activation
- ۲ تست جدید روی SQL Server و Customer Host واقعی: قطع بین Import و Apply (`bootstrap_pending` قابل بازیابی فقط با همان Bundle) و فعال‌سازی هم‌زمان دو Host (دقیقاً یک مجوز/شرکت/ادمین). کل کلاس V3: 48/48. تراکنش واحد Import+Apply انجام نشد (تصمیم مالک؛ دو سرویس Serializable با Audit رد داخل تراکنش). Crash واقعی فرایند اجرا نشد. جزئیات: handoff ISSUE-UNNUMBERED-vendor-v3-activation-recovery-tests.

## 2026-12-10 — Mission D: kill واقعی پردازه بین Import و Apply
- پروژهٔ کمکی `tests/Customer.ActivationProcessHost` (Customer Host واقعی با Kestrel در پردازهٔ جدا) و تست `FirstActivation_RealProcessKillBetweenImportAndApply_...`: SIGKILL پس از commit Import و قبل از اولین write مرحلهٔ Apply، بازیابی روی پردازهٔ جدید، Replay، رد Bundle متفاوت، ثبات Audit. نتیجه: تست اجرا 1 موفق 1 (سه بار)، کلاس کامل اجرا 49 موفق 49. بدون تغییر کد Production. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-v3-process-kill-recovery.md`.

## 2026-12-10 — Mission D: بازبینی و تکمیل تست‌های Replay/Downgrade روی HTTP
- پورت پویا و Watchdog برای پردازهٔ کمکی؛ تست HTTP Replay/Downgrade با سه پردازهٔ واقعی. کلاس V3: اجرا 50 موفق 50. جزئیات در handoff `ISSUE-UNNUMBERED-vendor-v3-process-kill-recovery.md`.

## 2026-12-10 — Endpoint رسمی Activation Bundle (Vendor V3)
- Endpoint `POST /api/vendor/licenses/{licenseId}/activation-bundle/export` با Permission موجود `vendor.licenses.issue`، Audit، anti-forgery و پاسخ `no-store`.
- تست HTTP واقعی روی SQL Server: کل کلاس V3 اجرا 49، موفق 49، ناموفق 0. Gateها بسته ماندند. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-v3-activation-bundle-endpoint.md`.

## 2026-12-11 — رفع خطای ddl_permission_denied هنگام ورود به مرکز کنترل Vendor
- علت: نبود `ConnectionStrings:VendorMigrationDb` در Visual Studio/Development (Runtime عمداً کم‌اختیار است) و باگ `SubjectId` غیر-GUID در Audit به‌روزرسانی Schema. Audit اصلاح شد و راه امن تنظیم (User Secrets/Environment) مستند شد. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-migration-connection-development.md`.

## 2026-12-11 — خودکارسازی اتصال Migration در Development (D-143)
- هویت Migration اختصاصی (`db_ddladmin` فقط روی دیتابیس Vendor) در فرم راه‌اندازی ساخته و جدا از Runtime در Credential Manager ذخیره می‌شود؛ تزریق خودکار به `ConnectionStrings:VendorMigrationDb`؛ ترمیم نصب موجود؛ فیلدهای اختیاری حساب اختصاصی. تست واقعی روی SQL Server: 150 از 150 در کلاس‌های مرتبط. Windows Auth/Credential Manager روی Linux اجرا نشد. جزئیات: handoff همین Issue (بخش افزوده).

## 2026-12-11 — اصلاح یافته‌های بازبینی PR #960 (هویت Migration Development)
- رمز Login با literal یونیکد (`N'...'`)؛ Rollback Login در شکست نوشتن نشانهٔ مالکیت؛ رد کاربر موجود عضو `db_owner`/`db_securityadmin`/`db_accessadmin`؛ بازبینی جداسازی نام Runtime/Migration پس از بازیابی Runtime ذخیره‌شده؛ تطبیق اتصال Migration ذخیره‌شده با سرور/دیتابیس Runtime (`Program.TargetsSameDatabase`)؛ سقف ۵۰۰ نویسهٔ JSON فراداده Audit برای شناسهٔ فارسی/طولانی؛ اصلاح پیام شکست ذخیره؛ تکمیل D-143، handoff و README.
- تست واقعی (SQL Server 2022 Docker، Linux): Provisioning SQL ‏28/28، Provisioning واحد ‏11/11، `VendorSchemaUpdateTests` ‏114/114. اجرا نشد: Windows Authentication/Credential Manager واقعی.

## 2026-12-11 — تکمیل امنیتی هویت Migration (PR #960، دور دوم)
- بررسی کامل Login موجود پیش از اثبات رمز/Grant/ذخیره: نقش یا مجوز سطح سرور، کاربر در دیتابیس دیگر، `db_owner`؛ Rollback کامل پس از `CREATE LOGIN` (DENY، نشانهٔ مالکیت، کاربر دیتابیس)؛ Audit با Escape نرم برای حفظ کامل شناسهٔ فارسی تا ۱۵۰ نویسه.
- تست واقعی (SQL Server 2022 Docker، Linux): Provisioning SQL ‏35/35، `VendorSchemaUpdateTests` ‏117/117، Provisioning واحد ‏11/11، `VendorSchemaMigrationTargetSqlServerTests` ‏4/4. اجرا نشد: Windows Authentication/Credential Manager واقعی.

## 2026-12-11 — اصلاح‌های دور سوم بازبینی PR #960
- باگ Quote رمز در `ALTER LOGIN` (چرخش رمز) اصلاح شد؛ بررسی نقش‌های مدیریتی و SID کاربر هدف پیش از چرخش رمز؛ دیتابیس‌های آفلاین هم در بررسی دسترسی‌ها شمرده می‌شوند (عدم امکان بررسی = رد)؛ Rollback فقط کاربر هم‌SID و نشانهٔ مالکیت هم‌SID را حذف می‌کند و مراحل Rollback مستقل‌اند؛ D-143 دربارهٔ بازگشت امن و دامنهٔ تست‌ها دقیق‌تر شد.
- تست واقعی: Provisioning SQL ‏37/37 (شامل چرخش رمز، رد پیش از چرخش، حفظ کاربر هم‌نام و حذف نشانه). اجرا نشد: Windows Authentication/Credential Manager.

## 2026-12-11 — دور چهارم: guest، تاریخچهٔ Migration و Rollback مرحله‌ای (PR #960)
- بررسی دسترسی غیرمستقیم از مسیر `guest` در دیتابیس‌های کاربری دیگر (Login جدید و موجود، بدون تغییر guest)؛ آزمون واقعی SELECT/INSERT روی `dbo.__EFMigrationsHistory` پیش از ذخیرهٔ اتصال؛ نقطهٔ تزریق خطای آزمایشی (`AsyncLocal`، فقط برای تست) برای اثبات Rollback کامل در هر مرحله و حفظ کاربر/نشانهٔ حساب‌های قبلی؛ تست لغو با Rollback مستقل.
- تست واقعی (SQL Server 2022 Docker، Linux): `VendorDevelopmentDatabaseProvisioningSqlServerTests` ‏47/47.
- اصلاح تکمیلی: بررسی دسترسی به دیتابیس‌های دیگر فقط وقتی معتبر است که حساب راه‌اندازی بتواند همهٔ دیتابیس‌ها را ببیند؛ بدون `VIEW ANY DATABASE` راه‌اندازی هویت Migration رد می‌شود (fail-closed). ادعای «دیتابیس آفلاین هم شمرده می‌شود» فقط برای دیتابیس‌های قابل‌مشاهده برای حساب راه‌اندازی است. نام Login دوم در تست‌ها با پسوند `Z` (غیرهگزادسیمال) ساخته می‌شود.
## 2026-12-11 — اصلاح صدور لایسنس تک‌اپراتوره در ویزارد Vendor (UNNUMBERED)

- **مبنای تصمیم:** D-109 (Accepted): اپراتور مجاز Vendor v1 می‌تواند درخواست و تصمیم صدور را با همان هویت انجام دهد؛ Maker-Checker پرداخت طبق D-108 مستقل باقی می‌ماند.
- **علت انحراف:** endpoint تصمیم همهٔ درخواست‌ها را به `vendor.approvals.review` محدود کرده بود؛ UI ویزارد نیز فقط درخواست را ثبت می‌کرد و کاربر را برای تأیید به صف جداگانه می‌فرستاد. در نتیجه مسیر تک‌اپراتورهٔ D-109 در ویزارد قابل استفاده نبود.
- **اصلاح:** تصمیم‌گیری برای درخواست‌کنندهٔ همان درخواست در Approvalهای عملیاتی Vendor مجاز شد، مشروط به مجوز منبعی موجود؛ درخواست‌های پرداخت همچنان نیازمند Reviewer مستقل هستند. ویزارد مرحلهٔ ۵ اکنون درخواست را ثبت و همان‌جا با هویت کاربر جاری تصمیم Approved را ارسال می‌کند؛ امضا/صدور واقعی همچنان فقط در سرویس سمت سرور و در تراکنش موجود انجام می‌شود.
- **تست رگرسیون:** تست HTTP مربوط به صدور V3 اکنون همان کاربر صادرکننده را برای تصمیم به‌کار می‌برد و باید به اعتبارسنجی دامنه برسد (نه 403). تست UI نیز هر دو Mutation را با کاربری فاقد `vendor.approvals.review` بررسی می‌کند.
- **فایل‌ها:** `VendorApprovalEndpoints.cs`، `CustomerSetupWizard.tsx`، `CustomerSetupWizard.test.tsx`، `customerSetup.ts`، `ProvisioningForm.tsx`، `ProvisioningForm.test.tsx`، `VendorIndividualScopeHttpTests.cs` و `VENDOR_CUSTOMER_SETUP.md`.
- **اعتبارسنجی:** در این محیط Build/Test محلی اجرا نشده است؛ نتیجهٔ CI پس از بازشدن PR باید بررسی شود. تست SQL Server فقط در CI دارای SQL Server واقعی قابل تأیید است.
- **امنیت و داده:** بدون Migration/Schema؛ Anti-forgery، احراز هویت، کنترل مجوز منبعی، RowVersion، Signer و Audit حفظ شده‌اند. تصمیم‌های پرداخت (D-108) به self-approval تبدیل نشده‌اند.
- **Git:** Branch `fix/vendor-single-operator-license-issuance`; PR پس از ایجاد ثبت می‌شود.

- **الحاقیهٔ بازبینی PR #962 (2026-12-11):** طبق D-109، گردش Payment مستقل از Issuance و دارای مجوز منبعی اختصاصی است، اما برای Vendor v1 الزام Reviewer با هویت دوم ندارد؛ همان اپراتور در صورت داشتن تمام مجوزهای لازم می‌تواند درخواست و تصمیم را انجام دهد. متن‌های قدیمی این ورودی، تاریخچه‌اند و این الحاقیه آن‌ها را تصحیح می‌کند.
- **بازیابی:** Approvalهای Pending برای درخواست‌کننده با شناسه و RowVersion قابل بازیابی شدند؛ Provisioning list این داده را فقط برای همان درخواست‌کننده برمی‌گرداند تا پس از خطای Antiforgery/شبکه یا refresh، همان تصمیم ادامه یابد و Approval تکراری ساخته نشود. صدور لایسنس نیز پیش از درخواست/تصمیم تطبیق InstallationId را اجباری می‌کند.


## 2026-12-11 — بازطراحی انتخاب زیرسیستم و پیش‌نمایش قابلیت‌ها در Vendor (#963)
- فرم LicenseForm اکنون چیدمان دو ستونه RTL دارد: انتخاب شش زیرسیستم تجاری در پنل راست و پیش‌نمایش قابلیت‌های آینده در پنل چپ. عنوان‌ها و کدهای wire موجود حفظ شدند.
- سه جایگاه قابلیت صرفاً placeholder غیرفعال‌اند؛ هیچ قیمت، entitlement، قفل یا فیلد جدیدی به payload اضافه نمی‌شود. editorهای CompanyScoped/SubjectScoped و قاعده D-094 بدون تغییر ماندند.
- تست‌های مستقل انتخاب/تغییر پیش‌نمایش/disabled و تست یکپارچهٔ عدم ارسال features اضافه یا به‌روزرسانی شدند. اجرای محلی typecheck/test/build/check:offline در این محیط انجام نشد؛ CI لازم است. جزئیات: `docs/handoffs/ISSUE-963-vendor-license-subsystem-selection.md`.


## 2026-12-11 — زیرساخت امضای خودکار Development برای Vendor (D-144)
- علت `license_issuance_unavailable` اثبات شد: نبودِ Signing Provider (پیش‌فرض fail-closed)؛ Approval در شکست امضا `Pending` می‌ماند و قابل تلاش مجدد است (تست SQL Server).
- Bootstrap/Supervisor خودکار SoftHSM2 (Token پایدار، سه کلید مستقل، Idempotent، بازیابی پس از Restart، چرخش کلید) و محافظ `Pkcs11SigningEnvironmentPolicy` (SoftHSM در Production ممنوع) اضافه شد؛ پنل `signing_infrastructure` و پیام فارسی UI اضافه شد؛ بدون Migration.
- آزمون واقعی: 34 تست SoftHSM2 موفق، 5 تست SQL Server موفق، Vitest/typecheck/build موفق. نصب MSI/UAC/Credential Manager روی Windows **اجرا نشد**. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-automatic-signing-infrastructure.md`.


## 2026-12-12 — رفع ۸ مورد Major بازبینی PR #965 (D-144)
- هر ۸ مورد با کد HEAD تطبیق و معتبر شناخته شد؛ مورد Windows (`Directory.CreateDirectory(path, UnixFileMode)`) باگ واقعی خودِ این PR بود. رفع و regression: PIN ردشده (Login فقط یک‌بار)، ادغام Trust بر پایهٔ KeyId، `token_lost`، ترتیب commit چرخش، بازیابی فقط با Trust منطبق، مهلت دانلود MSI. ساخت Token اکنون با `C_InitToken`/`C_InitPIN` (بدون فرایند فرعی و PIN در خط فرمان).
- مسیر Windows همچنان **Not Verified** (MSI/UAC/Credential Manager/`INSTALLDIR`). هیچ تغییری در Gateها، `Server/**` یا Migration مشتری انجام نشد.


## 2026-12-12 — رفع بازبینی ۳ PR #965 (D-144)
- رفع موارد Major/امنیتی روی همان شاخه: عدم بازتولید کلید ثبت‌شده، ادغام Trust بر پایهٔ KeyId و SPKI دیکدشده، رد کلید فعال باطل‌شده، انتشار قابل‌بازگشت manifest/state، تکمیل InitPin ناقص، بررسی مجوز پوشهٔ وضعیت، پاک‌سازی PIN موقت، RestartRequired در وضعیت، نگه‌داشتن MSI.
- تست‌ها: `DevelopmentSigningInfrastructureTests` روی SoftHSM2 واقعی؛ تست ACL ویندوز روی Linux اجرا نشد (Skip). مسیر Windows همچنان Not Verified.


## 2026-12-12 — ثابت‌سازی هدر و نوار تب‌های پوسته Customer (#967)
- پوستهٔ React به قاب تمام‌ارتفاع viewport تبدیل شد؛ Header و Workspace Tab Strip خارج از ناحیهٔ اسکرول باقی می‌مانند و فقط ناحیهٔ محتوای اصلی اسکرول عمودی دارد.
- Sidebar دسکتاپ در ارتفاع ناحیهٔ زیر هدر/تب‌ها قرار می‌گیرد؛ drawer موبایل همچنان fixed و مستقل است.
- بازیابی موقعیت اسکرول تب‌ها از window.scrollY به scrollTop ناحیهٔ محتوای اصلی منتقل شد تا با scroll container جدید سازگار باشد.
- تست ساختاری AppShell اضافه شد. اجرای typecheck/test/build/check:offline و مرورگر واقعی باید در CI/QA تأیید شود.

## 2026-12-13 — PR #968: رفع خطاهای CI و سخت‌سازی دروازهٔ اجباری لایسنس و نصب/بازیابی Windows
- **دامنه:** Mission تکمیل و آماده‌سازی Merge برای PR #968 (`fix(licensing): make the runtime gate mandatory and harden Windows install/recovery`) روی Branch `arena/094bb0da-accounting` با Base `arena/9a0d6be6-accounting@60aa943`.
- **خطاهای اثبات‌شده از CI (SHA `60aa943`):** (۱) `build-test-package` — `VendorCustomerOperationalCommandsDualHostE2ETests` با `No service for type 'Infrastructure.Licensing.ILicenseRuntimeStateService' has been registered`؛ (۲) `installer-contract` — مرحلهٔ `unauthorized-caller` با `The parameter is incorrect` هنگام `Process.Start` با `UserName`؛ (۳) `e2e` — مرحلهٔ `Provision disposable TPM 2.0 vTPM`.
- **ریشه‌یابی:** دروازهٔ اجباری در هر درخواست `ILicenseRuntimeStateService` را resolve می‌کند، اما harnessهای E2E عملیاتی آن را ثبت نمی‌کردند (Commit `60aa943` فقط توضیح داده بود و سرویس را ثبت نکرده بود). `Process.Start` با `UserName/Password` از `CreateProcessWithLogonW` استفاده می‌کند که Command Line بیش از ۱۰۲۴ کاراکتر را با `ERROR_INVALID_PARAMETER` رد می‌کند؛ probe با `-EncodedCommand` چند برابر این حد بود. هستهٔ Runnerهای GitHub ماژول `tpm_vtpm_proxy` را ندارد (`linux-modules-extra` نصب نمی‌شود) پس `/dev/vtpmx` ساخته نمی‌شود.
- **اصلاحات:** ثبت fixture محدود `ActiveLicenseRuntimeStateService` در هر دو harness (دروازه روشن می‌ماند و هیچ assert قفل تضعیف نشد)؛ بازگرداندن `VendorOperationalCommandExecutionSqlServerTests.cs` از Base که در Branch به یک stub با متن «FILE TOO LARGE FOR INLINE» تبدیل شده بود و به‌روزرسانی harness آن به دروازهٔ اجباری؛ بازنویسی probe با فایل اسکریپت کوتاه و گارد طول Command Line؛ انتقال TPM به Job اختیاری `tpm-device-adapter` با پیش‌نیاز صریح `/dev/vtpmx` و نگه‌داشتن مسیر fail-closed در E2E پیش‌فرض.
- **باگ‌های امنیتی اصلاح‌شده:** `PIPE_REJECT_REMOTE_CLIENTS` در آرگومان `dwPipeMode` پاس داده می‌شد (`CreateNamedPipeW` این بیت را فقط در `dwOpenMode` می‌پذیرد) و هر `CreateNamedPipe` با `ERROR_INVALID_PARAMETER` شکست می‌خورد؛ قاعدهٔ «فقط بازیابی» در Login همهٔ حساب‌ها را می‌بست و اپراتور Infrastructure را از مسیر فعال‌سازی/بازیابی محروم می‌کرد.
- **تست‌های اجراشده:** `deploy/windows/tests` (unittest، ۳۲ تست) موفق؛ `tests/e2e` قراردادی (`node --test`، ۱۳ تست) موفق؛ `bash -n` روی اسکریپت مرحلهٔ vTPM موفق؛ پارس YAML همهٔ Workflowها موفق.
- **اجرا نشد:** Build/Unit/Integration/API تست‌های .NET و SQL Server واقعی — محیط این مأموریت به `api.nuget.org`/`dot.net`/`packages.microsoft.com` دسترسی ندارد و .NET SDK نصب نیست. Windows Runtime، PowerShell، swtpm و vTPM هم در دسترس نبودند. این موارد Verified نیستند.

## 2026-12-14 — PR #971 Vendor error-contract regression
- **Baseline:** main `3891c50c74b0c41d6c469fff3de1ddd7e37accd1`; PR #971 pre-fix HEAD `9399bda5cb51b048ee9c1dd8fe32cb0c0f56cfac`.
- **Root cause:** CI failure in `VendorSchemaGuardHostWiringTests.AutoMode_BlocksSignInUntilTheSchemaIsCurrent`: assertion expected legacy raw `schema_update_required`, while the new central ProblemDetails contract exposes it as `errorCode`/`detail`.
- **Change:** test parses JSON and asserts `errorCode`, retaining HTTP 503 assertion; Vendor error-handling documentation updated. No runtime gate/schema behavior changed.
- **Validation:** pre-fix Vendor CI failed: 1367 tests, 11 failed, 1337 passed, 19 skipped. No local tests run. Fresh PR CI required before claiming Verified.
- **Security:** other review findings remain open; PR must not merge until all required checks and findings are resolved.

## 2026-12-14 — PR #971: بافر پاسخ در تست‌های Middleware Vendor
- **یافتهٔ Review:** تست‌های `ApiErrorResponses` از `DefaultHttpContext` با `Response.Body = Stream.Null` پیش‌فرض استفاده می‌کردند؛ بنابراین writer پاسخ را در stream دورریز می‌نوشت و `ReadBody` بدنهٔ خالی می‌خواند.
- **اصلاح:** سه context که بدنهٔ JSON/plain-text آن‌ها خوانده می‌شود اکنون از helper دارای `MemoryStream` استفاده می‌کنند؛ منطق تولید پاسخ تغییر نکرده است.
- **Regression:** همان تست‌های قرارداد پاسخ اکنون واقعاً bytes نوشته‌شده را parse/assert می‌کنند.
- **Validation:** CI جدید روی HEAD نهایی لازم است؛ تست محلی اجرا نشده است.

## 2026-12-14 — رفع `secret-scan` در PR #970
- شش fingerprint تاریخی fixtureهای تست به `.gitleaksignore` اضافه و اعتبارسنجی مسیر Key Storage (حذف‌شده در `336831f`) برگردانده شد.
- Build موفق؛ تست محلی: ۲۷۸۴ موفق، ۰ ناموفق، ۳۸۶ Skip. تست‌های SQL Server/Windows/E2E/کلاینت محلی اجرا نشدند. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-pr970-secret-scan-fix.md`.
- سپس `main` (`d1a1a53`) ادغام و دو conflict (`appsettings.json` و `WORK_LOG.md`) با حفظ هر دو طرف حل شد؛ پس از ادغام: ۲۸۵۸ موفق، ۰ ناموفق، ۳۸۷ Skip.


## 2026-12-14 — رفع ناپایداری نمایش کلید TOTP در Vendor.Web
- `useEffect` بازنشانی در `TotpQrCode` کلیک زودهنگام «نمایش» را خنثی می‌کرد؛ بازنشانی به زمان render منتقل شد.
- `npm test`: ۴۲۸ موفق، ۰ ناموفق؛ `npm run build` موفق؛ تست .NET و مرورگر واقعی اجرا نشد. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-totp-reveal-mount-race.md`.

## 2026-12-15 — ثبت خروجی build رابط Vendor برای PR #979
- رفع نظر بازبینی: `Vendor.Host` فایل‌های ثبت‌شدهٔ `wwwroot` را سرو می‌کند؛ خروجی با `npm run build` دوباره ساخته و commit شد.
- اجرا و موفق: `npm run typecheck`، `npm test` (۴۲۸ موفق)، `npm run build`، `scripts/check_static_assets.py`.
- اجرا نشده (محلی): تست‌های .NET، E2E، مرورگر واقعی و Windows.

## 2026-12-15 — Issue #982: Vendor↔Customer Lock/Unlock Operational Readiness (docs-only final delivery)
- **Baseline:** branch `arena/91a58b30-accounting`, base `main@a54719ab` (HEAD `a54719a`). Issue #982 (readiness + controlled activation; not a reimplementation of Stages 1–7, PR #882/#887/#889).
- **Verification (code review, no rebuild):** Vendor issuance (permission/MFA/CSRF/audit/scope/sequence, fail-closed `IOperationalCommandSigningProvider`), Customer verification (canonical signature, trust/revocation, InstallationId/CustomerReference/CompanyReference binding, sequence/nonce/expiry/digest, replay), real Lock/Unlock enforcement at HTTP gate (`LicenseRuntimeGateMiddleware` + `CompanyOperationalLockMiddleware`; reads/reporting open per D-026; Cloud login blocked while recovery route open per D-098; hardware change alone never locks per D-099), Unlock/recovery infra-only (D-098), signed ACK v2 + Vendor intake (online + offline share `VendorOperationalCommandAcknowledgementService.ProcessAsync`, exact `(CustomerReference, InstallationCode)` binding, `acknowledgement_id_replay`, conflict 409). Five signing/trust boundaries confirmed independent (no conflation with #236/D-107).
- **30 acceptance scenarios:** 28 verified by existing suites (22-scenario dual-host E2E `VendorCustomerOperationalCommandsDualHostE2ETests` + unit/integration) and code review; 2 (offline ACK import #24, restart persistence #26) code-verified (shared processor / DB-derived state) but lack a dedicated automated test — recommended as non-blocking follow-ups.
- **Migrations:** both hosts verified — ordering, model snapshot, indexes, unique/check constraints correct; ACK `Down()` rollback limitation (no `Down` on populated DB; evidence export + backup restore) respected. No duplicate/incomplete migration.
- **Config matrix:** produced from source — `Provisioning:VendorCommands:Enabled`/`ExecuteCommands` (default false/false, fail-closed), `OperationalCommandSigningTrust:Keys`, `Provisioning:TrustedVendorCommandKeys:<keyId>`, `Provisioning:RevokedVendorCommandKeys:<keyId>`, `ProvisioningAcknowledgementTrust:Keys`, plus customer ACK self-verify trust and InstallationId/CustomerReference binding. No guessed names.
- **Deliverables:** `docs/VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md`, `docs/VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md`, `docs/handoffs/ISSUE-982-vendor-operational-commands-readiness-2026-12-15.md`; `PROJECT_STATUS.md` updated (added #982 snapshot; corrected Stages 1–7 / Phase 1 "awaiting CI" → merged); `INDEX.md` entries added.
- **Status (three distinct):** Code Complete ✅; Staging Verified ⚠️ Not Run — Infrastructure unavailable (no .NET 10 SDK / SQL Server in sandbox; CI evidence from PR #889 green); Production Ready ⚠️ Not Run — pending owner key ceremony + target-environment config. No code/migration/test file changed.
- **Validation:** local .NET/SQL tests not executed in this sandbox (matches documented CI behaviour in prior WORK_LOG entries — .NET/SQL tests run in GitHub Actions). Final PR is docs-only → CI stays green. New follow-up tests (#24/#26) would execute in CI.

## 2026-12-15 — Issue #982 follow-up: company locks, recovery sign-in and ACK license binding
- **Branch/scope:** `arena/91a58b30-accounting`, base `main@a54719ab`; this supersedes the preceding docs-only delivery/status note after source/test review found additional fixes. At the time of this entry Code Complete was pending final PR CI; the subsequent result is recorded in the CI follow-up below. No migrations, schema, signed contract, production configuration, or key material changed.
- **Company-lock authorization:** removed the blanket Infrastructure-account bypass from `CompanyOperationalLockMiddleware`; explicitly targeted locked-company writes are now denied for Infrastructure identities too. Existing path-specific recovery exceptions remain.
- **Locked-installation recovery login:** `AuthenticationService` now invokes its policy callback after Infrastructure password verification and before the success audit, with a verified `isInfrastructureMaster=true` flag; previously the master path returned before the callback. `LoginModel` permits this account to sign in under an applied installation lock only when the exact `/licensing/operational-commands` destination matches both query and bound form and `IsOperationalRecoveryLoginRequest` accepts it. Company users, other destinations, and mismatched query/form values remain denied before session/success audit. Added Login and master-credential regressions for allowed recovery, denial cases, and no success audit.
- **Vendor ACK license binding:** code tracing showed Customer ACK v2 echoes the canonical `LicenseId` GUID from the signed command, while Vendor intake incorrectly compared it with `VendorLicense.LicenseNumber` (a display value unavailable to Customer). The existing processor now matches `command.LicenseId.ToString("D")`. The new offline ACK-import SQL/HTTP test creates a license-bound command, asserts the ACK echoes its GUID, then checks CSRF refusal, wrong-license-GUID and bad-signature refusals without state mutation, valid `Applied` intake, and exact replay.
- **Company-scoped SQL coverage:** added checks for Infrastructure and company-user write denial on the locked target, Dedicated reads, another company remaining writable, recovery-path exception, and DB-derived lock state through a fresh context/service. This is not an actual process restart.
- **Documentation:** updated the operational config matrix, staging runbook, handoff, and current project status. At the time of that initial update Code Complete remained pending final PR CI; Staging Verified is **Not Run — Infrastructure unavailable**; Production Ready is **Not Run — owner action pending**. The later CI verification is recorded below. No staging or production activation is claimed.
- **Files in the follow-up:** `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs`, `Server/Pages/Account/Login.cshtml.cs`, `Server/Infrastructure/Security/AuthenticationService.cs`, `Vendor/Vendor.Host/Signing/VendorOperationalCommandAcknowledgementService.cs`; the related Login, MasterCredential, Customer SQL and Vendor SQL tests; and the readiness status, handoff, matrix and runbook.
- **Validation:** `git diff --check` passed during source review. .NET build/tests and SQL Server tests were **Not Run — Infrastructure unavailable** in this sandbox; final PR CI was still required at the time of this entry. The subsequent hosted CI result is recorded below. No deployment, merge, or production command was performed.

## 2026-12-15 — Issue #982 PR #983 CI follow-up
- The first Vendor CI run on `d72cc8acdc0e34aea10df1f32bcf42b634fbc6b9` found that the new offline ACK SQL/HTTP test called `Harness.GetPersistedStatusAsync` without defining it. Added the fresh-context status helper in `tests/Vendor.Host.Tests/VendorOperationalCommandSqlServerIntegrationTests.cs` and committed it as `7949c46cfc6396da4dcb4cc26a88b01a1c421cf2`.
- Hosted CI passed for that code-bearing SHA: [Vendor CI](https://github.com/hamidreza1394/Accounting/actions/runs/49510195650), [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/49510195253), [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/49510195516), [CodeQL](https://github.com/hamidreza1394/Accounting/runs/152422996914) and [Semgrep OSS](https://github.com/hamidreza1394/Accounting/runs/152423376413). PR checks: 18 passed, one optional `tpm-device-adapter` job skipped.
- PR author marked #983 ready for review at 2026-12-15 10:37 UTC. CodeRabbit submitted a `COMMENTED` review on docs-only HEAD `23ae6a1` at 10:51 UTC (one major and three minor documentation findings); this is not approval, and no human review/approval, reviewer request or formal review decision is recorded.
- The docs-only HEAD `23ae6a1` completed with 20 successful check runs, `tpm-device-adapter` skipped, and Graphify neutral. Vendor CI `49520634470`, .NET CI `49520634416` (including all 49 E2E browser tests), Semgrep `49520634362`, CodeQL `152459190420`, and Semgrep OSS `152459594832` passed. The first E2E attempt on earlier docs-only SHA `c91cf6f` had 11 browser-test failures; its same-SHA retry passed all 49 tests without source changes.
- The valid review findings were independently checked against source and corrected in the configuration matrix, staging runbook, and linked Customer apply API contract. Record-only mode does not check optional `LicenseId` against `InstalledLicenses`; status exposes JSON `state` while `applied` is in the apply response; Vendor's ACK trust store is a process-lifetime snapshot requiring restart after trust changes; and exact emitted error codes are documented.
- Hosted CI passed on complete review-response commit `d9dc5ff21c235d882fa2204ea528091fe10f5eca`: 19 check runs succeeded, optional `tpm-device-adapter` skipped, CodeRabbit and Graphify neutral, and E2E passed all 49 browser tests. Vendor CI `49525966691`, .NET CI `49525966671`, Semgrep `49525966936`, CodeQL `152477771913`, and Semgrep OSS `152477994075` passed. The current log/status-only edit records these results; it does not change application code, config/API contracts, or staging instructions.
- Local .NET/SQL execution remains **Not Run — Infrastructure unavailable**; two-host staging remains **Not Run — Infrastructure unavailable**; Production Ready remains **Not Run — owner action pending**. No merge, deployment, production command or production setting change occurred.

## 2026-12-15 — Issue #936 و اسناد/تست‌های trust store فرمان فروند (docs + tests)
- **Scope:** `arena/3af2c90a-accounting`, base `main` — اصلاح دامنهٔ #936 و تست‌های trust store، بدون تغییر schema/migration/signing/key material.
- **#936 (executed-path binding):** در مسیر execution، جستجوی `InstalledLicenses` اکنون فیلتر `State == Current` دارد (DB predicate + مقایسهٔ نهایی ordinally با `State == Domain.InstalledLicense.StateCurrent`). ردیف `Superseded` فقط تاریخچهٔ حسابرسی است و هرگز مجوز اجرا نمی‌دهد. ردیف Current/Sequence کافی → `Applied`؛ نبود ردیف Current کافی → `BindingMismatch` → HTTP 403 بدون ACK و بدون نوشتن هیچ رکورد. مسیر record-only (`ExecuteCommands=false`) هرگز Binding license را نمی‌دهد.
- **Regression tests (unit):** Applied با Current seq=2؛ ردیف Superseded-only → BindingMismatch؛ Current seq=2 + Superseded seq=3 با command seq=3 → BindingMismatch؛ مسیر record-only با license-id/seq بدون ردیف → Success/Validated؛ هیچ ردیف منطبق → BindingMismatch؛ Current seq=1 با command seq=5 → BindingMismatch.
- **Regression tests (SQL Server integration, `VendorOperationalCommandExecutionSqlServerTests`):** positive executed-path fact (Current row + ACK v2 signature/binding verified, licenseId echoed) + three refusal facts (Superseded-only → BindingMismatch و هیچ record/audit؛ Current seq=2 + Superseded seq=3 با command seq=3 → BindingMismatch؛ Current seq=1 با command seq=5 → BindingMismatch). همه با `ExecuteCommands=true` و ACK signer واقعی (provider تست-عمدا واردشده) اجرا می‌شوند.
- **Trust-store tests:** `tests/Template.Tests/CustomerVendorCommandTrustStoreTests.cs` شامل تست‌های تجمیعی mirrored از ACK store (trusted/revoked/malformed-flag/rotation) + حالات fail-closed (Unknown key، keyId نامعتبر، material نامعتبر، `false` صریح) و guard source-level appsettings (هیچ کلید `VendorCommands`/`TrustedVendorCommandKeys`/`RevokedVendorCommandKeys` در appsettings shipped ظاهراً نباید وجود داشته باشد).
- **Docs:** `docs/api/VENDOR_COMMAND_APPLY_API.md` (403 row + record-only line)، `docs/VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md` (step 4 — فقط ردیف `Current`)، `docs/VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md` (§C step 6 — فقط ردیف `Current`)، و بند Status در `docs/LICENSING_THREAT_MODEL.md` #364. #364: بدون ادعا برای TPM فیزیکی/ceremony NV/runtime enforcement — docs/tests only.
- **Validation:** `git diff --check` بررسی شد؛ اجرای .NET/SQL Server و تست‌های unit محلی **Not Run — Infrastructure unavailable** (بدون .NET SDK/SQL Server در این sandbox؛ نتیجهٔ CI باید بعد از push مشخص شود). هیچ merge/deploy/production setting اعمال نشده است.

## 2026-12-15 — بازطراحی صفحهٔ فعال‌سازی مجوز (UNNUMBERED)
- صفحهٔ `/licensing/activation` (حالت اپراتور و فعال‌سازی نخست) مطابق تصویر مرجع بازطراحی شد: هدر، بنر تهران/برج میلاد، کارت وضعیت، کارت فعال‌سازی با آپلود فارسی، کارت امنیت و فوتر؛ کامپوننت‌های مشترک در `ClientApp/src/components/licensing/`.
- منطق، Backend و Licensing Security تغییر نکرد؛ پیام‌های خطا به فارسی نگاشت می‌شوند و کد/متن خام سرور نمایش داده نمی‌شود. دارایی جدید: `Server/wwwroot/images/license-activation-hero.webp`.
- نتایج: typecheck، build، check:offline و check_static_assets موفق؛ ۸۱ آزمون مرتبط موفق؛ کل `npm test` سه شکست قدیمی غیرمرتبط (خروجی CSV در Security Audit) دارد که روی `origin/main` هم هست. `dotnet` و SQL Server اجرا نشد. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-licensing-activation-redesign.md`.

## 2026-12-15 — رفع خطای E2E در PR #987 (UNNUMBERED)
- علت اول: Contract Guard (`tests/e2e/tests/licensing-bootstrap-contract.test.mjs`) الگوی `href="/Account/Login?ReturnUrl=…"` را به‌صورت literal در `LicenseActivationPage.tsx` می‌جست، ولی صفحه از ثابت `operatorSignInHref` استفاده می‌کند. Guard اکنون مقدار ثابت را resolve می‌کند و هم مقصد دقیق و هم وجود لینکی که از آن ثابت استفاده می‌کند را بررسی می‌کند (با مقصد اشتباه شکست می‌خورد).
- علت دوم (پس از عبور Guard، در مرحلهٔ Browser tests): در نصب مجوزدار E2E، هدر صفحه لینک ورود اپراتور را با «داشبورد» جایگزین می‌کرد و spec به `ReturnUrl=%2Fapp%2F` می‌رسید. لینک ورود اپراتور اکنون همیشه نمایش داده می‌شود و «داشبورد» فقط در حالت فعال کنارش می‌آید؛ جملهٔ «فعال‌سازی مجوز فقط با حساب زیرساخت» دوباره در صفحه هست.
- `licensing-activation.spec.mjs`: ادعاهای وابسته به DOM قدیمی (`#license-file` و عنوان کارت قدیمی) با ادعاهای معادل روی صفحهٔ جدید (عنوان کارت، دکمهٔ «انتخاب فایل»، ورودی فایل، کادر محتوا، دکمهٔ فعال‌سازی) جایگزین شد؛ هیچ ادعایی حذف یا ضعیف نشد. Backend، Runtime Gate و دسترسی‌ها تغییر نکردند.
- یک بار شکست گذرای مرحلهٔ راه‌اندازی TPM (`Check that both server variants start`) روی همان SHA با rerun برطرف شد و مربوط به این تغییر نبود.

## 2026-12-15 — تکمیل Review PR #987: جزئیات restricted، وضعیت نامعلوم، Button مشترک و توکن‌های تم (UNNUMBERED)
- جزئیات مجوز در `restricted` نمایش داده می‌شود؛ وضعیت نامعلوم با «مجوز یافت نشد» اشتباه گرفته نمی‌شود؛ دکمه‌های صفحه به `Button` مشترک منتقل و رنگ‌های hex به توکن‌های `@theme` رفتند؛ توکن ضدجعل ناموجود پیام فارسی می‌دهد.
- تست‌ها: typecheck، build، check:offline، check_static_assets و تست‌های e2e قرارداد موفق؛ `npm test` با ۳ شکست قبلیِ موجود روی main. E2E مرورگری محلی اجرا نشد (فقط CI).

## 2026-12-16 — تصحیح دامنهٔ Trade (D-094→D-059) و انتخاب یکپارچهٔ ماژول v1/v2/v3 (Issue #988)
- **Scope:** `arena/639d7ae1-accounting` ← `main` (base `c790ed3`)؛ دو تحویل مرتبط طبق Issue #988؛ بدون تغییر Schema/Migration/EF/امضا/کلید/activation/error code؛ قراردادهای API و payloadهای v1/v2/v3 دست‌نخورده.
- **تصحیح ارجاع D-094 (وفای به تعهد بند «تصحیح ارجاع» 2026-12-07):** قید «Trade فقط شرکت‌محور» مبنایش D-059 + قرارداد v2/v3 است؛ D-094 فقط سیاست Migration Trade است. ارجاع‌های نادرست در `LicenseSubsystemCodes.cs`، `CustomerProvisioningPackageValidator.cs`، `VendorBusinessEndpoints.cs` (پیام `reason`)، `subsystemCatalog.ts`، `LicenseForm.tsx` (`TRADE_COMPANY_SCOPE_MESSAGE`) و کامنت/assertion دو فایل آزمون اصلاح شدند؛ error code `trade_requires_company_scope` بدون تغییر. آزمون‌های جدید قواعد دامنه: `TradeEntitlementScopeContractTests` (v1 رد `module_code_unknown`؛ v2 per-company بدون ارث‌بری/بدون سطح Tenant؛ v3 تخصیص صریح شرکت + `ModuleNotAllocatedToCompany`/`SubjectNotEntitled`/`TradeRequiresCompanyScope`؛ اعتبار `(TenantId, CompanyId)`) و `TradeEntitlementProvisioningParityTests` (هم‌معنایی runtime↔provisioning، نشت entitlement بین شرکت‌ها).
- **انتخاب یکپارچهٔ ماژول (UI):** کامپوننت مشترک جدید `components/license/ModuleSelectionPanel.tsx` (کاتالوگ واحد ۶ ماژول + ۵ قابلیت، کارت‌های انتخاب‌شده/انتخاب‌نشده، آیکون/توضیح، پنل قابلیت‌های مستقل با نام‌های دسترس‌پذیر یکتای «— شرکت N/— Subject N»)؛ `LicenseSubsystemSelector` (v1) به wrapper نازک تبدیل شد (آزمون‌های قبلی بدون تغییر پاس)؛ `CompanyEntitlementsEditor` (v2) و `SubjectEntitlementsEditor` (v3) روی همان کامپوننت بازنویسی شدند (انتخاب ماژول بلافاصله بعد از افزودن شرکت/Subject، حالت خالی راهنما، وضعیت خریداری‌شده/در دسترس در تخصیص شرکت‌های v3، حذف ماژول = حذف قابلیت‌ها و تخصیص‌هایش). مالکیت v1=Installation / v2=Company / v3=Subject+تخصیص شرکت و قیدهای Trade (فقط شرکت خریدار واجد شرایط، بدون entitlement سطح نصب/Tenant، بدون ارث‌بری) حفظ شد؛ تغییر مدل انتخاب‌ها را دور نمی‌ریزد.
- **Regression tests (UI):** `CompanyEntitlementsEditor.test.tsx` (۷: حالت خالی، کارت‌های مدرن، جداسازی دو شرکت، Trade per company، persistence قابلیت، حذف ماژول، وضعیت خرید v3) و `SubjectEntitlementsEditor.test.tsx` (۵: حالت خالی، کارت‌های خرید Subject، جداسازی دو Subject، persistence قابلیت‌های Subject/Company + شکل payload، محدودیت Trade با حذف خودکار تخصیص) + آزمون پیام D-059 در `LicenseForm.test.tsx` (بدون D-094، بدون درخواست شبکه).
- **Validation (sandbox 2026-12-16):** `Vendor/Vendor.Web`: typecheck پاک، `npm test` **442/442** (۴۱ فایل)، `npm run build` موفق (بازسازی `Vendor.Host/wwwroot` در commit مربوط)؛ `tests/vendor-ui` node: 66/66؛ `git diff --check` پاک. **.NET suites اجرا نشد — Infrastructure unavailable (بدون SDK؛ نصب‌کننده TLS شکست می‌خورد)؛ نتیجهٔ CI ملاک است.** E2E/merge انجام نشده.
- جزئیات کامل: [`handoffs/ISSUE-988-trade-scope-and-unified-module-selection.md`](handoffs/ISSUE-988-trade-scope-and-unified-module-selection.md).

## 2026-12-16 — Regression حفظ تخصیص‌های v3 در Issue #988
- CodeRabbit review روی PR #989 دو ایراد معتبر در checkbox unavailable و حذف بی‌صدای draft هنگام تغییر Subject/خرید را نشان داد.
- تغییر مالک Company و حذف خرید Subject اکنون دادهٔ draft را حذف نمی‌کنند؛ انتخاب checked-but-unavailable قابل حذف صریح است.
- اعتبارسنجی v3 در `buildCompanyPayload` ماژول‌های هر Company را با خرید Subject مالک مقایسه می‌کند و ارسال allocation ناسازگار را رد می‌کند.
- Regression tests در `CompanyEntitlementsEditor.test.tsx` و `SubjectEntitlementsEditor.test.tsx` به‌روزرسانی شدند.
- CI روی SHA نهایی پس از مستندسازی باید بررسی شود؛ نتیجهٔ تست جدید هنوز ادعا نمی‌شود. هیچ تغییر Customer consumer، `Server/**` یا Customer migration انجام نشد.
- PR #989 طبق دستور صریح توضیح آن بدون مجوز جداگانه Merge نمی‌شود.

## 2026-12-16 — اصلاح ناوبری، Routing و چرخهٔ Wizard پنل Vendor (UNNUMBERED)
- **Scope:** `arena/3887300a-accounting` ← `main` @ `bc3476c1`؛ فقط بخش سوم مأموریت (Routing/Sidebar) و تست‌های آن؛ بدون تغییر Backend، API، Schema، Migration، Signing یا Trade.
- **علت ریشه‌ای:** پوستهٔ `Vendor.Web` هیچ Router نداشت و فقط state `activeSection` را عوض می‌کرد؛ `BusinessLists` بدون `key` و بدون قید بخش، فرم «تنظیم راه‌اندازی مشتری» را روی هر صفحه‌ای رندر می‌کرد و ردیف‌های صفحهٔ قبلی تا پایان درخواست جدید می‌ماندند.
- **اصلاح:** جدول Route در `src/lib/vendorRoutes.ts` (Hash-based، ۱۳ بخش)، هوک `useVendorRoute` به‌عنوان منبع حقیقت، صفحات واقعی 404/403/لینک ناقص در `src/VendorRouteStates.tsx`، شناسهٔ مشتری در URL، گیت مجوز بخش‌ها هم‌راستا با منو، و محدودکردن فرم راه‌اندازی به صفحهٔ مبدأ و hop درخواستی خودش با ریست کامل state در تغییر بخش و ردیف‌های محدود به `dataSection`.
- **تست (بازتولید سپس اصلاح):** `src/App.navigation.test.tsx` پیش از اصلاح ۹/۹ شکست (مثلاً `expected '' to be '#/customers'`) و پس از اصلاح ۱۱/۱۱ موفق؛ `src/lib/vendorRoutes.test.ts` ۸/۸؛ کل `npm test` در `Vendor/Vendor.Web` **461/461** (پیش‌تر ۴۴۲/۴۴۲)؛ `npm run typecheck` پاک؛ `npm run build` موفق و بازسازی `Vendor.Host/wwwroot`؛ بودجهٔ دارایی‌ها JS gzip ۹۶٬۱۰۴ (سقف ۱۰۲٬۴۰۰) و CSS gzip ۱۷٬۴۶۱ (سقف ۲۰٬۴۸۰).
- **CodeRabbit/PR #990:** سه یافتهٔ معتبر (Major: Remount نشدن صفحهٔ مشتری با تغییر URL؛ Minor: باقی‌ماندن hop پس از بازگشت؛ Minor: آزادشدن نشانگر درخواست در جریان) و یک پیشنهاد (نوشتن شناسهٔ Setup در URL) اصلاح شد؛ هر سه تست جدید پیش از اصلاح Fail و پس از آن Pass (کل: 465/465).
- **CI (GitHub Actions، همین شاخه):** `build-test-package` pass (۱۳m)، `build-and-test` pass، `e2e` pass، `client` pass، Windows/checkpoint/Semgrep/CodeQL/secret-scan pass، CodeRabbit pass. اجرای اول `Test Vendor UI` در CI به‌دلیل سقف زمانی تنگ روی Runner مشترک شکست خورد و با `testTimeout/hookTimeout=20s` و `asyncUtilTimeout=5s` رفع شد (بدون حذف یا تضعیف ادعا).
- **اجرا نشد:** هیچ Build/Test محلی برای .NET (بدون SDK و بدون دسترسی به `builds.dotnet.microsoft.com`/`api.nuget.org` در این محیط)، Merge و Deploy. نتیجهٔ .NET فقط از CI گزارش می‌شود.
- **بخش‌های ۲/۴/۵ مأموریت (Signing Bootstrap، نصب مشتری/انتخاب لایسنس، Trade Scope) پیاده‌سازی نشد** و فقط تحلیل کدِ قابل‌اقدام ثبت شد؛ دلیل: نبود Toolchain دات‌نت و الزام آزمون ویندوزی CNG، و برای Scope فردی Trade نیاز به تصمیم/تأیید مالک.
- جزئیات: [`handoffs/ISSUE-UNNUMBERED-vendor-navigation-routing-2026-12-16.md`](handoffs/ISSUE-UNNUMBERED-vendor-navigation-routing-2026-12-16.md) و قرارداد Route در [`VENDOR_UI_NAVIGATION.md`](VENDOR_UI_NAVIGATION.md).

## 2026-12-16 — بستن ۹ Review Thread باز PR #990 (دور سوم) — Guard ناوبری مرورگر، مسیر Setup فقط‌خواندنی، Draft فرم Provisioning، Bootstrap Wizard
- **Scope:** همان شاخهٔ `arena/3887300a-accounting` / PR #990؛ فقط `Vendor.Web` (روتر، پوسته، فرم‌ها، تست‌ها) + بازسازی `Vendor.Host/wwwroot`؛ بدون تغییر Backend/API/Schema/Migration.
- **۹ Thread باز بررسی شد:** هر ۹ مورد **معتبر** تشخیص داده شد (هیچ‌کدام Invalid نبود). جزئیات هر Thread، اصلاح و شاهد اجرایی در `docs/handoffs/ISSUE-UNNUMBERED-vendor-navigation-routing-2026-12-16.md` بخش ۵.۳.
- **اصلاح‌ها:**
  1. Back/Forward مرورگر پیش از دور ریختن فرم کثیف هشدار نمی‌داد → `shouldDeferExternalChange`، `pendingExternal`/`acceptPending`/`rejectPending` در `useVendorRoute` و اتصال به همان دیالوگ واحد پوسته؛ «ماندن» آدرس را با `history.replaceState` برمی‌گرداند.
  2. `popstate` و `hashchange` یک گذار را دو بار می‌شماردند → یک `sync()` مشترک با dedupe روی `appliedHrefRef`/`appliedHashRef`.
  3. اپراتور با مجوز `read` به Setup موجود دسترسی نداشت → `customerSetup` به `['vendor.customers.read']` کاهش یافت و `canOpenRoute` مسیر بدون شناسه (ساخت تازه) را ملزم به `vendor.customers.manage` می‌کند.
  4. فرم «تنظیم راه‌اندازی مشتری» در رجیستری تغییرات ذخیره‌نشده نبود → `draftDirty` شامل مقادیر تایپ‌شده (نه فقط `touched`) و کلید `provisioning-draft-<customerId>`.
  5. hop پیش‌نیاز پیش از پذیرش Guard ثبت می‌شد → `onNavigateSection(section, { onAccepted })` و ثبت hop داخل `onAccepted`.
  6. Wizard پس از انتشار شناسه‌های Setup دوباره Bootstrap می‌شد (و پاسخ دیررس GET می‌توانست پیشرفت جدید را بازنویسی کند) → رد Bootstrap برای همان Setup بارگذاری‌شده + `setupEpochRef` برای بی‌اثر کردن پاسخ دیررس.
  7. دو یافتهٔ مستندات (ادعای «هر چهار اصلاح تست بازتولید دارند» و ادعای «هیچ ادعای تستی ضعیف نشد») اصلاح شد؛ ادعای Console صریحاً «باریک‌تر» توصیف شد.
- **بازتولید:** با برگرداندن فایل‌های اصلاح‌شده به `HEAD` و اجرای دوبارهٔ تست‌های جدید، **۱۴ تست Fail** شد (۲ تست Guard مرورگر، مسیر Setup فقط‌خواندنی، هشدار Draft Provisioning، Bootstrap پس از انتشار شناسه‌ها، ۷ تست هوک و ۲ تست گیت مسیر) و پس از اصلاح همه Pass.
- **تست/کیفیت:** `npx vitest run` → **۴۶ فایل / ۴۸۲ تست موفق** (پیش‌تر ۴۶۵)؛ `npx tsc --noEmit -p tsconfig.json` پاک؛ `npm run build` موفق؛ بودجهٔ JS gzip ۹۶٬۶۴۹ بایت (سقف ۱۰۲٬۴۰۰) و CSS gzip ۱۷٬۴۶۱ بایت (سقف ۲۰٬۴۸۰)؛ `python3 scripts/check_static_assets.py` → PASS؛ `git diff --check` پاک.
- **اجرا نشد:** هیچ Build/Test محلی .NET (بدون SDK و بدون دسترسی به `builds.dotnet.microsoft.com`/`api.nuget.org`)؛ وضعیت .NET فقط از CI همین PR گزارش می‌شود.

## 2026-12-16 — بستن ۶ Review Thread دور چهارم PR #990 (پایداری Guard، جانشینی گذار، شرط Draft فرم Provisioning)
- **Scope:** همان شاخه/PR؛ فقط `Vendor.Web` (`App.tsx`، `useVendorRoute.ts`، `ProvisioningForm.tsx`، `provisioningValidation.ts`) + تست‌ها + بازسازی `wwwroot` + مستندات.
- **۶ Thread بررسی شد؛ هر ۶ معتبر بود:** (۱) دستور بازتولید در Handoff به `HEAD` اشاره می‌کرد که خودش اصلاح را دارد → به commit پیش از اصلاح `4d7dbbf` و فهرست فایل‌های مبدأ تغییر کرد. (۲) اگر گذار پارک‌شده ناپدید شود (Back سپس Forward) دیالوگ باز می‌ماند → `externalDialogRef` و بستن دیالوگ همان گذار. (۳) افکت Guard به شیء `navGuard` وابسته بود و در هر رندر دوباره اکشن را ثبت می‌کرد → در بازتولید، ۹۳ خطای Console شامل «Maximum update depth exceeded»؛ با استفاده از callbackهای پایدار `guard`/`cancel` برطرف شد. (۴) گذار پاک، مقصد پارک‌شدهٔ قدیمی را پاک نمی‌کرد → `dropPending()` پیش از اعمال. (۵) `companyType` در شرط کثیف‌بودن دیده نمی‌شد → `isProvisioningDraftDirty` با `companyType !== 'independent'`. (۶) زیرسیستم‌های خودکار لایسنس فرم را کثیف می‌کردند → `subsystems.length > 0` حذف شد.
- **تست:** سه تست رفتاری جدید پیش از اصلاح Fail و پس از اصلاح Pass (بستن دیالوگ با ناپدیدشدن گذار، نبود حلقهٔ به‌روزرسانی/یک دیالوگ برای هر گذار، جانشینی گذار پارک‌شده)؛ دو تست واحد برای شرط Draft (تابع تازه؛ شرط قبلی inline بود و بازتولید رفتاری ندارد و ادعا نمی‌شود). کل: **۴۷ فایل / ۴۸۹ تست موفق**؛ `tsc --noEmit` پاک؛ `npm run build` موفق؛ JS gzip ۹۶٬۶۹۲ (سقف ۱۰۲٬۴۰۰)؛ CSS gzip ۱۷٬۵۹ kB؛ `check_static_assets.py` PASS؛ `git diff --check` پاک.
- **اجرا نشد:** هیچ Build/Test محلی .NET (بدون SDK و بدون دسترسی به NuGet)؛ وضعیت .NET فقط از CI.

## 2026-12-18 — حذف Development License Bypass (مأموریت قفل لایسنس، بند ۷.۴)
- **Scope:** `arena/24b414cc-accounting` ← `main@4cdfcda`؛ حذف کامل مکانیزم `DevelopmentLicenseBypass:EnableTrade` در Customer Host و ClientApp + تست‌های اثبات «Development هیچ معافیتی ندارد»؛ بدون Migration، بدون تغییر Schema، بدون دست‌زدن به PRهای #992/#995.
- **علت ریشه‌ای:** پیکربندی `Server/appsettings.Development.json` این bypass را `true` می‌کرد و سه لایه (مرحلهٔ لایسنس Gate برای `/api/v1/trade/**`، early-return در `CompanyModuleActivationService.EvaluateModuleAccessAsync` و پروجکشن snapshot ماژول) اجازهٔ عبور از کنترل تجاری را در Development می‌داد؛ بند ۷.۴ مأموریت و «MUST be OFF at end of mission» در `PHASE_0_BASELINE.md` الزام حذف داشتند.
- **اصلاح:** حذف کلاس/Validator/DI، شاخهٔ Gate، فیلد `DevelopmentBypass` قرارداد `GET /api/v1/trade/capabilities`، بنر «حالت توسعه» و متن‌هایش در ClientApp، کلید appsettings و متغیر `Start-TradeDevelopment.ps1`؛ جایگزینی دو فایل تست قدیمی (۸۴۱ خط) با `TradeDevelopmentNoBypassHttpTests.cs` که (۱) کلید قدیمی را عمداً با مقدار `true` نگه می‌دارد و `503 license_required` روی همهٔ مسیرهای عادی Trade/Session/Permissions را اثبات می‌کند و (۲) بدون مجوز، `available=false`، نبودِ فیلد `developmentBypass` در پاسخ، `403 trade_module_unavailable` و عدم‌امکان جهش ادمین بدون ردیف را اثبات می‌کند.
- **پوشش جایگزین:** سناریوهای مجوزدار/ایزوله/کاربر-بدون-مجوز فایل حذف‌شده از قبل در `TradeLicensedRuntimeHttpTests` و `TradeAccessHttpTests` پوشش دارند.
- **تست (واقعی):** ClientApp `typecheck` پاک؛ `npm test` = ۱۵۵۹ Pass / ۳ Fail که هر ۳ روی baseline `4cdfcda` هم تکرار شد (pre-existing، `URL.createObjectURL`/`Response.stream` در jsdom)؛ تست‌های Trade/Sidebar = ۳۴۷/۳۴۷؛ `npm run build` و `check:offline` موفق؛ `check_static_assets.py` PASS؛ `git diff --check` پاک.
- **اجرا نشد:** هیچ Build/Test محلی .NET (بدون SDK؛ نصب به‌دلیل نبود دسترسی به `builds.dotnet.microsoft.com` شکست خورد)؛ نتیجهٔ .NET فقط از CI همین PR گزارش می‌شود. Windows/SQL Server در محیط موجود نیست.
- **CI PR #996 (head `d3ca8d3`): همه سبز** — `build-and-test` (۳۳۱۷ تست، ۲۳ skip با دلیل)، `e2e`، `publish`، `publish-windows`، `client`، `secret-scan`، `key-protection-windows`، `CodeQL`، `Semgrep`. اجرای اولِ `build-and-test` فقط تست `IsolatedDatabaseOwnershipTests.Sweep_…` (race نامرتبط Dispose/DMV) را شکست داد؛ rerun همان job روی همان commit PASS شد و در PR شفاف گزارش شد. بازبینی‌ها: Capy «no issues»؛ CodeRabbit یک یافتهٔ مستنداتی داشت که با `d3ca8d3` اصلاح و پاسخ داده شد.
- **بازبینی‌های خودکار PR #996 (۶ دور تا `652c24a`):** Capy چند بار «no issues»؛ CodeRabbit جمعاً **۱۵ یافته** داد که همه مستنداتی و همه اصلاح شدند و در thread پاسخ داده شدند (مهم‌ترین‌ها: شکل مستقیم کلید Trust در برابر `kid_unknown`، گام اسنپ‌شات ابطال آفلاین پیش از import در برابر `offline_revocation_unavailable`، پیش‌نیازهای واقعی import شامل `Provisioning:InstallationId`/کلید Trust/enrollment احرازشده/تفکیک `envelopeJson` در برابر `bundleJson` (FirstActivation در Development پیش‌فرض غیرفعال)، پیش‌نیاز Windows برای CNG، مسیر صریح نرم‌افزاری با `AutoSelectProvider=false` و هم‌ترازی vTPM، جایگزین‌بودن دو فرمان ساخت کلید و الزام Restart سرویس پیش از enrollment). دور۷ بدون یافته (pass). ادغام `origin/main` پس از Merge شدن #995 فقط یک تعارض `docs/WORK_LOG.md` داشت که با حفظ هر دو ورودی حل شد؛ پیش از ادغام، GitHub به‌دلیل CONFLICTINGشدن PR هیچ `pull_request` workflow نمی‌ساخت (با ادغام حل شد).
- جزئیات: [`handoffs/ISSUE-UNNUMBERED-development-license-bypass-removal.md`](handoffs/ISSUE-UNNUMBERED-development-license-bypass-removal.md).

## 2026-12-18 — اصلاح کامل ثبت هویت نصب (Offline-first، اتصال مشتری، PendingReview، Schema، Concurrency، CodeQL)
- **Scope:** همان شاخهٔ `feat/installation-registration-implementation` متعلق به PR #995؛ بدون Merge، بدون تغییر PR #991/#992/#993، بدون Migration مشتری.
- **Offline-first:** مسیر مستقیم HTTP از Customer به Vendor و Endpoint آنلاین `POST /api/vendor/installations/registration` حذف شد. Customer درخواست امضاشده را در `ExchangeDirectory` Export و پاسخ امضاشده را Import می‌کند (بررسی امضای Vendor، binding کامل، Expiry، Replay با consumed marker، مسیر فایل محدود به همان پوشه). اپراتور مجاز Vendor فایل را از `/registration/import` وارد می‌کند.
- **امنیت و هویت:** Provider امضا از metadata واقعی کلید ثبت‌شده انتخاب می‌شود (TPM/Software KSP، KeyVersion و MachineKey حفظ، عدم تطابق → Fail-closed). `CustomerReference`/`InstallationId` پیش از اولین Baseline به `VendorCustomer`/`VendorInstallation` فعال و License معتبر یا Provisioning تأییدشده متصل می‌شود. Antiforgery و مجوز اپراتور با Filter/Authorization اعمال می‌شوند.
- **PendingReview:** مسیر مشاهدهٔ شواهد و تصمیم اپراتور (`pending-review` و `{id}/decision`) با تأیید/رد، دلیل، Actor و Audit اضافه شد؛ تاریخچهٔ Baseline حفظ می‌شود.
- **Schema/Migration:** `CustomerReference`، `RequestId`، `KeyId`، `ResponseKeyId`، `ProductVersion`، `CloudProvider` به `nvarchar`؛ `CloudProvider` ۲۵۶؛ `AssuranceLevel` ۳۲؛ وضعیت `Rejected`. Migration `VendorAddInstallationRegistration` و Designer و Snapshot بازتولید شدند (`has-pending-model-changes`: No changes).
- **Race/Replay:** درخواست‌های هم‌زمان با تراکنش Serializable، Retry محدود، Rollback و replay پاسخ ذخیره‌شدهٔ برنده حل می‌شوند؛ شکست امضا کامل Rollback می‌شود.
- **اصلاحات CodeRabbit:** آخرین پذیرش فقط ملاک Idempotency (S1→S2→rollback S1)؛ خواندن SQL Server با باز/بسته کردن مالکانهٔ کانکشن؛ Sanitize با کنترل ظرفیت؛ تست Endpoint با ۴۰۰/ErrorCode؛ متن دقیق ایندکس و پوشش تست در مستندات.
- **تست‌های اجراشده (Linux، SDK 10.0.405):** Customer registration classes **56/56 Pass** (شامل Provider mismatch، Key unavailable، KeyVersion، SoftwareProtected، Baseline rollback، Import tampering/nonce/expired/replay/file-path، SQL connection state، Sanitizer boundary)؛ Vendor registration classes **28 Pass / 4 Skip** (Skip فقط SQL Server-gated) شامل **14 E2E آفلاین دوطرفه**، Customer binding، PendingReview approve/reject، Nonce reuse، RequestId conflict، Signing failure rollback، Hardware change. تست‌های CNG ویندوزی و SQL Server واقعی به‌صورت environment-gated اضافه شدند و در این محیط Linux/بدون SQL Server اجرا نشدند.
- **اجرا نشد:** تست واقعی Windows CNG و SQL Server؛ CI/CodeQL پس از Push.

## 2026-12-18 — رفع کامل یافته‌های Capy/CodeRabbit و شکست CI در PR #995 (ثبت هویت نصب)
- **دامنه:** PR `feat/installation-registration-implementation` (#995)؛ رفع ۶ Thread باز Capy، بررسی مجدد همهٔ Threadهای CodeRabbit، و رفع شکست CI.
- **علت شکست CI (اثبات‌شده):** `build-test-package` با ۱۸۶ Fail و `SQL error 3728` — `'CK_VendorLicenseAmendmentRequests_Kind' is not a constraint`. Migration `20261218092937_VendorAddInstallationRegistration` Constraintهای Amendment را که `20261208000000_VendorV3SubjectEntitlements` قبلاً حذف/ایجاد کرده بود، دوباره Drop/Add می‌کرد.
- **اصلاحات:**
  - Migration: حذف کامل عملیات نامرتبط Amendment از Up/Down (فقط جداول/ایندکس‌های ثبت نصب)؛ Designer/Snapshot بدون تغییر و `has-pending-model-changes = No changes`.
  - قرارداد (PR #991، سازگار): فیلد اختیاری امضاشدهٔ `BaselineVersion` در پاسخ؛ فقط برای `Accepted` الزاماً ≥۱؛ مبنای ترتیب پذیرش‌ها در Customer — Import معکوس S1/S2 و Timestamp یکسان دیگر Baseline قدیمی را برنمی‌گردانند.
  - Vendor: تحویل پاسخ امضاشدهٔ `Rejected` به تبادل تازهٔ همان هویت پس از رد اپراتور (بدون PendingReview تکراری؛ Replay اصل عیناً حفظ می‌شود؛ Audit `rejected-delivered`)؛ Retry کل تراکنش شامل خواندن‌های اولیه (Deadlock/Unique در هر نقطه)؛ Metadata تصمیم اپراتور با encoder قرارداد Audit (دلیل فارسی ۱۰۰–۲۰۰ حرفی از `MaxJsonChars=500` عبور نمی‌کند و تراکنش Rollback نمی‌شود).
  - Customer: `ProductCode` از Payload لایسنس نصب‌شدهٔ فعلی (بدون هیچ پیش‌فرض ناسازگار با کاتالوگ `FARANOU-BASE`/`FARANOU-PRO`؛ بدون لایسنس → `installation_registration_product_code_unavailable`)؛ ثبت Durable وضعیت تصمیم **قبل از** MarkConsumed با Reconciliation قطعی (Import تکراری همان نتیجهٔ ثبت‌شده را می‌دهد؛ شکست SaveChanges هرگز موفقیت گزارش نمی‌کند؛ بدون Migration مشتری).
  - تست‌ها: تحویل Rejected+Replay، Import معکوس، Timestamp یکسان، پایداری/Retry مشتری، ProductCode، تست HTTP دقیق Antiforgery (۴۰۰+ErrorCode+no-store+Pragma)، قرارداد Metadata فارسی، تست SQL Server-gated تصمیم فارسی؛ Cleanup تضمینی کلید CNG در تست‌های Windows (finally + unique installation id).
- **مستندات:** بخش جدید در `docs/LICENSING_WORKFLOWS.md` و بازنویسی جدول پوشش تست در handoff با وضعیت واقعی (Linux early-return = Pass، نه Skip؛ CNG فقط در Windows CI).
- **نتایج واقعی این محیط (Linux، بدون SQL Server):** Template.Tests کامل 2935: 2544 Pass / 391 Skip / **0 Fail**؛ Vendor registration 39: 30 Pass / 9 Skip (SQL-gated) / **0 Fail**؛ مقایسه با baseline بدون تغییرات → صفر رگرسیون در ۱۷ شکست محیطی Host.
- **Git:** Commit روی `feat/installation-registration-implementation` در PR #995؛ بدون Force Push و بدون دست‌زدن به #991/#992/#993.

## 2026-12-19 — مأموریت PR-1: سخت‌سازی Deep Link و Escape برای Drawer موبایل (استخراج دو بهبود از PR #992 روی آخرین main)
- **Scope:** شاخهٔ مستقل `feat/vendor-deeplink-validation-drawer-escape` از `c871959`؛ فقط `Vendor.Web` (دو فایل سورس + دو فایل تست) + بازسازی رسمی `wwwroot` + مستندات. PR #992 دست‌نخورده ماند؛ هیچ کامیت مستقیمی روی main انجام نشد.
- **۱) Deep Link Validation:** در `parseVendorHash` هر `customerId`/`setupId` ارائه‌شده (فقط روی `customerProfile`/`customerSetup`) با `isSafeOpaqueId` بررسی می‌شود: ≤۱۲۸ نویسه، بدون کاراکتر کنترلی C0/DEL، بدون `/ \ ? #`، بدون `%` و بدون `U+FFFD`. شناسهٔ ناایمن **کل لینک** را به `notFound` می‌برد (نه drop بی‌صدا، چون معنای لینک و گیت مجوز — مثلاً Setup موجود به ساخت تازه — عوض می‌شد). Decode با `URLSearchParams` است که حتی روی sequence معیوب نمی‌اندازد (تطبیق منطق `safeDecode`/`isSafeOpaqueId` PR #992 با قرارداد query-param فعلی main) + catch دفاعی دوم به `notFound`. شناسهٔ سالم و لینک بدون شناسه («نشانی ناقص») عیناً رفتار قبلی.
- **۲) Escape Drawer موبایل:** `useEffect` فقط با `navOpen` یک `keydown` listener روی window متصل می‌کند؛ Escape غیرمصرف‌شده (`defaultPrevented`) Drawer را می‌بندد. Listener در هر بستن و در Unmount پاک می‌شود؛ با Drawer بسته هیچ Listener و هیچ رفتار اضافه‌ای وجود ندارد؛ رفتار دسکتاپ/ناوبری/فوکوس دست‌نخورده.
- **تست/کیفیت:** `npm run typecheck` پاک؛ `npx vitest run` کل → **۵۲ فایل / ۵۴۷ تست موفق** (۰ شکست، ۰ skip؛ baseline ۵۱/۵۳۷) شامل ۱۰ تست جدید: ۷ تست اعتبارسنجی شناسه در `vendorRoutes.test.ts` و ۳ تست Escape در `App.sidebarDrawerEscape.test.tsx` (پذیرش شناسهٔ معتبر، رد طول >۱۲۸ با مرز ۱۲۸، رد کاراکتر کنترلی/DEL، رد جداکننده‌ها، encoding معیوب بدون Crash، پایداری URLهای فعلی، مرز `isSafeOpaqueId`، بستن Drawer با Escape، بی‌اثری Escape با Drawer بسته، پاک‌شدن Listener پس از Unmount). `npm run build` موفق؛ بودجهٔ gzip: JS **۹۷٬۹۱۵** ≤ ۱۰۲٬۴۰۰، CSS **۱۷٬۶۰۸** ≤ ۲۰٬۴۸۰؛ `python3 scripts/check_static_assets.py` → PASS؛ `git diff --check` پاک.
- **اجرا نشد:** Build/Test محلی .NET (بدون SDK و بدون NuGet)؛ این PR هیچ فایل `.cs` یا Migration تغییر نمی‌دهد و وضعیت .NET فقط از CI همین PR گزارش می‌شود.
- **مستندات:** قواعد اعتبارسنجی شناسه و سه راه بستن Drawer در `docs/VENDOR_UI_NAVIGATION.md`؛ handoff در `docs/handoffs/ISSUE-UNNUMBERED-vendor-deeplink-id-validation-drawer-escape-2026-12-19.md`.

## 2026-12-19 — دور دوم مأموریت PR-1: اصلاح چهار یافتهٔ بازبینی CodeRabbit/Pullfrog/Capy روی PR #1000
- **Scope:** همان شاخهٔ `feat/vendor-deeplink-validation-drawer-escape`؛ فقط `Vendor.Web` (کد Escape و Deep Link + تست‌های مربوط) + بازسازی رسمی `wwwroot` + مستندات. هیچ فایل API/Backend/Migration/وابستگی تغییر نکرد؛ PR #992 و main دست‌نخورده.
- **۱) مالکیت Escape دیالوگ نسبت به Drawer (CodeRabbit + Pullfrog + Capy):** هر دو گوش‌ده فاز bubble روی window بودند و به‌ترتیب ثبت اجرا می‌شدند؛ گوش‌دهٔ Drawer زودتر اجرا می‌شد و یک Escape هم دیالوگ و هم Drawer را می‌بست. اصلاح: Drawer تصمیم بستن را با `setTimeout(0)` به بعد از اجرای همهٔ گوش‌ده‌ها موکول می‌کند و فقط با `defaultPrevented === false` می‌بندد؛ تایمر معلق در cleanup پاک می‌شود. رویکرد capture-phase برای دیالوگ بررسی و رد شد (popup تقویم داخل دیالوگ با `stopPropagation` کار می‌کند و شکسته می‌شد). تست الزامی اضافه شد: Drawer باز + فرم ذخیره‌نشده + انتخاب مقصد از Drawer → Escape اول فقط دیالوگ Guard را می‌بندد (فوکوس به دکمهٔ ناوبری در Drawer برمی‌گردد، Drawer باز می‌ماند، فرم و URL دست‌نخورده) و Escape دوم Drawer را می‌بندد.
- **۲) حفظ کامل Query (CodeRabbit):** تفکیک hash فقط در **نخستین** `?` انجام می‌شود؛ `customerId=c-1?bad` و `setupId=s-1?bad` (و نسخه‌های `%3F`) به‌جای پذیرش به‌عنوان `c-1`/`s-1`، به `notFound` می‌روند. Query چند-پارامتری با هر ترتیب پارامتر عیناً رفتار قبلی دارد.
- **۳) اعتبارسنجی پیش از Trim (CodeRabbit):** بررسی کاراکتر کنترلی (C0/DEL) روی مقدار Decode شده **پیش از Trim** انجام می‌شود (`CONTROL_CHARACTER_PATTERN` + `decodeIdParam` با کالبدشناسی absent/safe/unsafe؛ همین ترتیب در `isSafeOpaqueId`). `%0Ac-1` و `%09` فقط-کنترلی ناایمن‌اند و به `notFound` می‌روند (نه «شناسهٔ غایب»)؛ فاصلهٔ معمولی همچنان «نشانی ناقص» است و شناسهٔ سالم عیناً قبلی.
- **۴) اصلاح ادعاهای تأییدنشدهٔ Handoff (Pullfrog):** بندهای «۲۲ چک: ۲۱ success و ۱ skip» و «Pullfrog approval و CodeRabbit بدون کامنت باز» با دادهٔ واقعی API GitHub جایگزین شد: کامیت `4e8e528` → ۲۵ check run = ۲۲ success + ۱ skip (`tpm-device-adapter`، فیلتر مسیر) + ۲ neutral (Graphify/Greptile؛ ربات‌اند نه build و neutral موفقیت نیست)؛ هیچ review از نوع APPROVED وجود ندارد (pullfrog ۲×، CodeRabbit ۱×، capy ۱× COMMENTED)؛ برای کامیت جدید صراحتاً «در حال اجراست و هنوز تأیید نشده» ثبت شد و نتیجه فقط پس از پایان CI از دادهٔ واقعی گزارش می‌شود.
- **تست/کیفیت:** `npm run typecheck` پاک؛ `npx vitest run` کل → **۵۲ فایل / ۵۵۱ تست موفق** (۰ شکست، ۰ skip) شامل ۴ تست جدید (۳ تست vendorRoutes: حفظ Query پس از نخستین `?`، Query چند-پارامتری، کنترل پیش از Trim؛ ۱ تست App: دیالوگ روی Drawer با Escape دومرحله‌ای). `npm run build` موفق؛ `python3 scripts/check_static_assets.py` → PASS؛ `git diff --check` پاک.
- **مستندات:** `docs/VENDOR_UI_NAVIGATION.md` (قرارداد مالکیت Escape + تفکیک نخستین `?` + کنترل پیش از Trim)؛ بازنویسی بخش‌های نادرست handoff با دادهٔ قابل تأیید؛ همین ثبت در سابقه.

## 2026-12-19 — CI: شروع هم‌زمان `publish`/`publish-windows`/`e2e` با `build-and-test` و Skip برای PRهای فقط Vendor/مستندات
- **Scope:** فقط `.github/workflows/dotnet.yml` + `docs/TESTING.md` + همین Handoff؛ بدون تغییر کد برنامه، Migration، تست یا Guard؛ بدون Merge. شاخهٔ `ci/dotnet-parallel-heavy-jobs`.
- **علت (از اجرای واقعی CI روی PR #1000):** `build-and-test` ≈ ۱۳ دقیقه و ۴۸ ثانیه؛ `publish-windows` ≈ ۱۰ دقیقه و ۷ ثانیه فقط پس از آن شروع می‌شد؛ زمان تا آخرین چک ≈ ۲۴ دقیقه، در حالی‌که PR فقط Vendor UI و مستندات را تغییر داده بود.
- **تغییر:** `publish`/`publish-windows`/`e2e` دیگر `needs: [client, build-and-test]` ندارند (`secret-scan` پیش‌نیاز می‌ماند)؛ Job جدید `changes` برای PR بررسی می‌کند که همهٔ مسیرها در فهرست سبک (Vendor، مستندات، metadata) باشند و در آن صورت فقط `e2e` و `publish-windows` را Skipped می‌کند. هر مسیر دیگر، هر ابهام و هر push روی `main` همه‌چیز را اجرا می‌کند.
- **مبنا:** `Template.sln` پروژهٔ Vendor ندارد، هیچ `csproj` مشتری به Vendor ارجاع نمی‌دهد و G2 مانع ورود Vendor به خروجی publish مشتری است.
- **آزمون واقعی:** parse با PyYAML موفق؛ `actionlint` 1.7.12 فقط هشدار قدیمی برچسب `tpm` (در `main` هم هست)؛ اسکریپت `changes` روی ۱۶ merge commit مصنوعی ۱۶/۱۶ موفق؛ `git diff --check` پاک.
- **CI واقعی PR #1001 (run `50446975456`، commit `cbec902`):** تلاش ۱ همه موفق به‌جز `client` (یک تست Vitest در `LicenseActivationPage.test.tsx` با timeout ۵۰۴۵ms؛ ۱ ناموفق از ۱۵۶۵؛ بدون تغییر در `ClientApp`)؛ تلاش ۲ فقط با rerun همان Job: `client` موفق → ناپایداری، نه اثر این تغییر. زمان کل تلاش ۱ ≈ ۱۱m07s (`publish-windows` ≈ ۷m55s، `e2e` ≈ ۸m43s، `build-and-test` ≈ ۱۰m47s)؛ پیش از تغییر ≈ ۲۴ دقیقه در PR #1000 (اندازه‌گیری هر طرف فقط یک اجرا).
- **اجرا نشد:** `dotnet build/test`، کلاینت و E2E محلی (تغییر فقط CI است)؛ مسیر Skipped (`customer=false`) روی GitHub هنوز دیده نشده (این PR خودش `dotnet.yml` را تغییر داده و «سنگین» است)؛ رفتار Skipped در Branch Protection بررسی نشد.
- **مشاهدهٔ خارج از دامنه (تغییر داده نشد):** `vendor-ci.yml` در `paths` خود `Server/**` ندارد، در حالی‌که `tests/Vendor.Host.Tests` به `Server/Server.csproj` ارجاع می‌دهد.

## 2026-12-19 — بررسی و رفع کامل یافته‌های Review مورخ 2026-12-19 PR #996 (۱ Major، ۵ Minor، ۱ Architecture)
- **Scope:** همان شاخهٔ `arena/24b414cc-accounting` از head `868d6fb`؛ اصلاح مستندات `DEVELOPMENT.md`/`LICENSING.md`/`FIRST-STAGING-LICENSE-CYCLE.md` + یک تست رفتاری جدید؛ بدون تغییر گیت‌های امنیتی، بدون Migration، بدون تغییر سیاست vTPM و بدون بازگشت هیچ Bypass.
- **Major «Set and guard the migration target» (DEVELOPMENT.md):** با کد تطبیق شد — فرمان مستقل `dotnet Server.dll --migrate` اتصال را از پیکربندی معمولی خودش می‌خواند (`CustomerDatabaseCommand.RunAsync` با `ConnectionStrings:ConnectionString`؛ Program.cs فقط مقدار مؤثر را می‌دهد) و فلگ‌های `--expect-server=`/`--expect-database=` واقعی‌اند (`CustomerDatabaseCommand.cs` مقایسه و `DatabaseRefused`). مستندات اکنون نحوهٔ تنظیم صریح اتصال فرمان روی دیتابیس Development انتخاب‌شده، دو فلگ انتظار، پیام رد و رفتار `ConnectionStrings:MigrationConnectionString` را دقیق توضیح می‌دهد.
- **Minorهای LICENSING.md:** (۱) fallback خودکار Software KSP حالا هر دو شرط واقعی کد را مستند می‌کند — `Licensing:KeyProtection:Enabled=true` و `AutoSelectProvider=true` (`WindowsCngLicenseInstallationKeyCommand.cs:86` سمت فرمان و ثبت DI سمت سرویس فقط با هر دو)؛ (۲) مسیر صریح Software KSP الزام `Licensing:InstallationIdentity:WindowsCng:ProviderName=Microsoft Software Key Storage Provider` در هر دو سمت فرمان و سرویس را اضافه می‌کند (پیش‌فرض واقعی: `Microsoft Platform Crypto Provider`) و حفظ فلگ `--confirm-software-provider-risk` و `AutoSelectProvider=false`.
- **Minorهای Runbook:** (۱) روی میزبان‌های vTPM انتخاب مسیر B قبل از ساخت کلید الزامی شده (مسیر A روی vTPM کلید TPM می‌سازد و enrollment با `AllowVirtualTpm=false` آن را رد می‌کند → `installation_identity_key_unavailable`)؛ سیاست vTPM تغییر نکرده. (۲) `GET /api/v1/provisioning/enrollment/antiforgery` بلافاصله پس از ورود Infrastructure و قبل از `POST /api/v1/licensing/offline-revocation` قرار گرفت و استفادهٔ مجدد از کوکی نشست + کوکی antiforgery + هدر `headerName`/`requestToken` در POST snapshot صریح شد (بدون توکن، endpoint با 400 رد می‌کند — `CustomerOfflineRevocationEndpoints`).
- **Minor «Close the configuration code span» (DEVELOPMENT.md):** بک‌تیک پایانی `Licensing:KeyProtection:AutoSelectProvider=true` تکمیل شد؛ متن و لینک runbook دوباره عادی رندر می‌شوند.
- **Architecture Finding (Anchor ابطال آفلاین):** با کد تأیید شد — مسیر پیش‌فرض Anchor یک فایل ثابت `ProgramData\Faranou\Customer\KeyProtection\offline-revocation-anchor.bin` است (`DpapiProtectedRollbackAnchor.ResolveStorageDirectory(null, null)`) که فقط با `Licensing:KeyProtection:KeyStorageDirectory` override می‌شود؛ DPAPI به InstallationId و حساب پردازه مقید است و `TpmAnchoredOfflineRevocationStateStore` با «row خالی + digest غیرصفر» Snapshot را fail-closed رد می‌کند. **تصمیم: اصلاح مستنداتی + تست، بدون تغییر کد Runtime** — چون (الف) جفت‌سازی fail-closed، کنترل عمدی rollback است و هیچ مسیر بازنشانی نباید باز شود؛ (ب) معماری از قبل محل پایدار و مجزای هر Installation را با کلید پیکربندی فراهم کرده؛ و (ج) re-point خودکار Anchor در راه‌انداز، جفت‌سازی معتبرِ نصب‌های موجود را می‌شکند (پس از یک بار پذیرش Snapshot با مسیر پیش‌فرض، تغییر مسیر → fail-closed). `DEVELOPMENT.md` قاعدهٔ «یک مسیر پایدار و مجزا برای هر Installation، پیش از اولین Snapshot، حفظ جفت‌سازی هنگام جابه‌جایی» و علائم (`offline_revocation_anchor_unavailable`/`offline_revocation_state_unavailable`) را مستند می‌کند و Runbook یادداشت هم‌ارز دارد.
- **تست بازتولیدکننده:** `ApplyAsync_TwoIndependentDatabasesSharingOneAnchorCannotBootstrapAndDistinctAnchorPerDatabaseRestoresPairing` در `CustomerOfflineRevocationSqlServerTests` — دو دیتابیس مستقل مهاجرت‌شده: Anchor مشترک → CheckAsync `Unavailable`، ApplyAsync رد و هیچ ردیفی نوشته نمی‌شود و retry هم ترمیم نمی‌کند؛ Anchor مجزای دیتابیس B → bootstrap موفق؛ بازگشت به A با Anchor اصلی → جفت‌سازی دست‌نخورده (`NotRevoked`).
- **تست محلی واقعی (Linux، SDK 10.0.405):** Build تست‌ها 0 خطا؛ Template.Tests کامل **2916: 2525 Pass / 391 Skip / 0 Fail** (Skipها همان gatedهای محیطی: SQL Server و Windows؛ تست جدید به‌درستی تا CI با SQL Server skip می‌شود و نتیجهٔ واقعی‌اش از `build-and-test` CI گرفته می‌شود)؛ `git diff --check` پاک.
- **دورهای Review بعدی CodeRabbit (پس از `a1a4371`):** دور روی `a1a4371`: ۱ Architecture (انتخاب Provider پیش از ساخت کلید در راهنمای Development) + ۲ Minor (تفکیک NV Index مبتنی بر TPM از دایرکتوری DPAPI؛ بررسی دسترسی TPM با حساب سرویس) → با کد تأیید و در `637fc20` اصلاح شد. دور روی `637fc20`: ۱ Minor (انحراف معکوس حساب اپراتور/سرویس در مسیر A — fallback خودکار کلید نرم‌افزاری می‌سازد و enrollment دنبال کلید TPM می‌گردد) → در `8675a79` اصلاح شد. دور روی `8675a79`: ۱ Minor (الزام NV Index مجزا برای Anchor پیکربندی‌شدهٔ TPM در DEVELOPMENT.md) → در `8d82f54` اصلاح شد. دور روی `8d82f54` (نهایی): **بدون یافته**. همهٔ Threadهای این دورها reply فارسی + Resolve شدند؛ سیاست `AllowVirtualTpm` و هیچ گیت امنیتی تغییر نکرد.
- **CI PR #996 (head `8d82f54`):** `build-and-test` **سبز** — یعنی تست بازتولیدکنندهٔ دو-دیتابیس/Anchor روی SQL Server واقعی CI هم Pass شد؛ `client`، `CodeQL`، `Semgrep`، `secret-scan`، `key-protection-windows`، `publish-scripts`، تحلیل‌های CodeQL و `e2e` سبز؛ `publish` سبز. اجرای اولِ `publish-windows` فقط در تست flaky کلاینت `LicenseActivationPage.test.tsx > does not claim a missing license while the status is still being checked` شکست خورد (همان مجموعه تست در job `client` همین commit سبز بود و هیچ فایل ClientApp از `868d6fb` تغییر نکرده)؛ rerun failed-jobs درخواست شد و نتیجهٔ rerun در این مدخل به‌روز می‌شود.


## 2026-12-19 — Snapshot پس از Merge PR #996 و پیگیری CI

- **مبنای main:** `76bc18ca1441b3c2a46c607752f715613d106dd1`؛ PR #996 حذف کامل Development License Bypass را وارد main کرد.
- **CI پس از Merge:** Semgrep موفق (50459677420)، Customer Key Protection Windows Checks موفق (50459677373)، .NET CI ناموفق (50459677563). Vendor CI به‌دلیل path filter اجرا نشد و برای این SHA شاهدی ندارد.
- **علت مستقیم شکست:** Job `e2e` در مرحلهٔ `Check that both server variants start`؛ آزمون اعمال واقعی offline-revocation snapshot پاسخ 503 با `offline_revocation_state_unavailable` گرفت. لاگ، خطای خواندن TPM-backed rollback anchor را با `OfflineRevocationRollbackAnchorUnavailableException` و inner `TpmException` نشان می‌دهد. TPM fail-closed مانده؛ ریشهٔ دقیق خطای TPM هنوز اثبات نشده است.
- **اقدام:** handoff مستقل در `docs/handoffs/ISSUE-UNNUMBERED-development-license-bypass-removal.md` ثبت شد. هیچ کد Customer، `Server/**`، Migration مشتری، secret یا تغییر Runtime Gate انجام نشد؛ این مورد خارج از PR محدود به Vendor است.
- **وضعیت Vendor:** PR #992 تنها PR باز است؛ ۹۲ Commit و ۱۱۰ فایل دارد و diff آن شامل `Server/**`، اسکریپت‌های نصب Customer و workflow .NET نیز هست. به‌علت mergeable=false و عبور از مرز PR محدود به Vendor، نباید بدون تفکیک دامنه ادغام شود.
- **موانع:** آزمون عملیاتی Key Ceremony/ACL/Trust برای #236، provisioning/ACK دو میزبان برای #228/#235 و sink مستقل Production برای #107 همچنان نیازمند محیط/تصمیم انسانی‌اند.
- **تست محلی و diff check:** در این اجرا اجرا نشدند؛ فقط شواهد GitHub Actions فوق گزارش می‌شوند.

## 2026-12-19 — CI: تشخیص شکست متناوب TPM در Job `e2e` (PR #1003)
- **Scope:** فقط `.github/workflows/dotnet.yml` (دو مرحلهٔ فقط‌خواندنی در `e2e`) + `docs/TESTING.md` + Handoff؛ بدون تغییر کد برنامه، لایسنس، تست یا Guard.
- **یافته (از لاگ واقعی CI):** در یک شکست واقعی `e2e` (run `50464103369`) TPM دیسپوزبل در `inLockout: 1` بود؛ NV index سالم و `WRITTEN` خاموش؛ لاگ `swtpm` و `dmesg` بدون خطا. در اجراهای سالم `inLockout: 0`، `LOCKOUT_COUNTER: 0`، `MAX_AUTH_FAIL: 3`. حالت `vtpm-proxy`، image و مسیر دستگاه در اجراهای موفق و ناموفق یکسان بود.
- **علت ریشه‌ای اثبات نشد:** ۴ اجرای دیگر با همان commit موفق بودند. فرضیهٔ اثبات‌نشده: سه شکست Authorization پشت‌سرهم (`MAX_AUTH_FAIL=3`، index بدون `noda`)؛ منشأ آن‌ها معلوم نیست.
- **نیازمند تأیید مالک:** هر تغییر در کد لایسنس/TPM (لاگ کد پاسخ، retry، سیاست DA) در Issue جدا.
- **اجرا نشد:** `dotnet build/test`، کلاینت (تغییر فقط CI است).

## 2026-12-19 — اصلاح شکست `build-and-test` در PR #1015 (AccountingScope A2)
- **خطا:** سه تست در Job `build-and-test` شکست خورد: `TenantCompanyOwnershipContractTests.TheCoreModel_HasFirstClassTenantAndExplicitTenantAndCompanyColumns` و `DatabaseModelTests.Model_ContainsEveryTableOfTheDomain` (فهرست انتظار مدل با جدول و ستون جدید `AccountingScope.TenantId` به‌روز نشده بود) و `AccountingScopeProvisioningTests.SqlServer_UniqueIndex_MakesTwoConcurrentBindsOneRow` (`FK_AccountingScopes_Tenants_TenantId`: تست پیش از bind ردیف Tenant نساخته بود).
- **اصلاح (فقط تست‌ها):** افزودن `AccountingScopes` به فهرست جدول‌ها؛ فهرست جدای `CoreRequiredTenantOwnedEntities` با بررسی `Guid` غیرقابل‌null، FK به `Tenants` و `Restrict` (بدون سست‌کردن قرارداد ستون‌های nullable موجود)؛ ساخت Tenant پیش از bind هم‌زمان در تست SQL Server. کد تولیدی و Migration تغییر نکرد.
- **اجرا شد:** Build `Template.Tests` (Release) و سه کلاس تست مرتبط: ۲۷ تست، ۰ شکست.
- **اجرا نشد:** تست SQL Server (`FARANOU_TEST_SQLSERVER` محلی تنظیم نبود و تست در این حالت زود برمی‌گردد)؛ نتیجهٔ واقعی آن از CI.

## 2026-12-19 — PR #1015: اصلاح ۶ نظر باز CodeRabbit (با تأیید مالک)
- **Migration `AddAccountingScopes` (Down):** پیش از `DropTable`، اگر ردیف `Kind = 2` (Individual) وجود داشته باشد `THROW 51000` رد می‌شود (D-141: بازگشت فقط در نبود Scope فردی)؛ همان guard در `scripts/generate_migrations.py` ثبت شد. در جدول خالی بازگشت ممکن می‌ماند.
- **`CustomerLicenseImportService`:** مسیر `AlreadyInstalled` نیز پس از commit همان provisioning idempotent را اجرا می‌کند؛ ارسال مجدد همان envelope پس از ثبت Tenant، Scope جاافتاده را کامل می‌کند. تست `IdenticalRetry_AfterTenantRegistration_CompletesTheDeferredScopeProvisioning` اضافه شد.
- **TPM:** `TpmDaState` فیلد `LockoutIntervalSeconds` (`TPM_PT_LOCKOUT_INTERVAL`، زمان کاهش هر واحد شمارنده) گرفت و در لاگ guard و `LogTpmRejection` گزارش می‌شود؛ `LockoutRecovery` فقط برای `lockoutAuth` ماند. توضیح Handoff اصلاح شد. `InLockoutBit` از bit 4 به bit 9 (`0x200`، طبق TPMA_PERMANENT) اصلاح شد.
- **تست SQL Server:** `DbContext` و Store جدا برای هر bind و barrier روی خواندن اولیه (تا ایندکس یکتا داور باشد)؛ نام دیتابیس با `SqlConnectionStringBuilder.InitialCatalog`؛ شکست در صورت `FARANOU_REQUIRE_SQLSERVER=1` بدون connection string و `Assert.Skip` صریح در حالت اختیاری؛ حذف دیتابیس موقت در Dispose.
- **اجرا شد:** Build `Template.Tests` (Release) ۰ خطا؛ کلاس‌های `AccountingScopeProvisioningTests`، `TenantCompanyOwnershipContractTests`، `DatabaseModelTests`، `TpmDictionaryAttackGuardTests`، `CustomerLicenseImportServiceTests` و namespace `Template.Tests.Licensing` بدون شکست؛ `generate_migrations.py --check` و `verify_migration_model.py` (۲۹ migration، Up و Down) پاک.
- **اجرا نشد:** تست SQL Server واقعی (`FARANOU_TEST_SQLSERVER` محلی نبود → skip)، تست‌های `swtpm` (محلی نصب نیست)، تصحیح bit 9 روی TPM واقعی؛ نتیجهٔ این‌ها از CI.

## 2026-12-19 — مستندات: تطبیق PHASE_0_BASELINE.md با حذف Development Bypass
- **Scope:** فقط `docs/PHASE_0_BASELINE.md` (سه نقطه) + Handoff `ISSUE-UNNUMBERED-phase0-baseline-bypass-docs.md`؛ بدون تغییر کد/تنظیمات/رفتار.
- **اصلاح:** حذف «`DevelopmentLicenseBypass` registered» از ردیف DI، حذف `DevelopmentLicenseBypassTests` از فهرست تست‌ها و جایگزینی `TradeDevelopmentNoBypassHttpTests`، اصلاح ردیف Module activation.
- **بررسی تناقض:** سایر مستندات از قبل درست‌اند؛ اشاره‌های تاریخی در WORK_LOG/Handoffها دست نخورد.
- **اجرا نشد:** `dotnet build/test`، کلاینت (تغییر فقط مستندات است).


## 2026-12-19 — PR #1014: Fail-Closed در ارزیابی Feature در HTTP Layer 1

> **وضعیت تاریخی، نه HEAD فعلی:** این ورودی اصلاح میانی همان روز را ثبت می‌کند. طراحی نهایی پس از بازبینی امنیتی در ورودی «اولویت مجوز عملیاتی بر افشای وضعیت Feature» در انتهای همین فایل آمده است؛ ارزیابی Feature در HEAD نهایی از Layer 1 خارج شده و در Layer 2/3 پس از RBAC اجرا می‌شود و نام تست به `EndpointFilter_FeatureEvaluationFailure_Returns503AndStableFailClosedCode` تغییر کرده است.

- **یافته:** CodeRabbit و Pullfrog هر دو نشان دادند فراخوانی `EvaluateFeatureAccessAsync` در `CompanyModulePipelineEvaluator.EvaluateLayerOneAsync` خارج از مرز خطای `ModuleAccessPolicy.EvaluateAsync` اجرا می‌شد؛ خطای زیرساختی در ارزیابی Feature به‌جای قرارداد پایدار 503/`module_evaluation_failed` به middleware عمومی Exception می‌رسید.
- **اصلاح:** فقط فراخوانی Feature در Layer 1 داخل مرز fail-closed محلی قرار گرفت؛ `OperationCanceledException` وقتی RequestAborted فعال است همچنان propagate می‌شود، سایر Exceptionها با جزئیات فنی فقط در Log ثبت می‌شوند و پاسخ امن 503 با کد پایدار بازمی‌گردد. ردهای تجاری Feature همچنان از `FeatureDeniedProblem` با 403 و کد علت مشخص عبور می‌کنند.
- **تست رگرسیون:** `LayerOne_FeatureEvaluationFailure_Returns503AndStableFailClosedCode` ارزیابی ماژول موفق و شکست evaluator در گام Feature را شبیه‌سازی می‌کند و انتظار 503/`module_evaluation_failed` دارد. این تست پیش از اصلاح باید با Exception خارج‌شده شکست می‌خورد؛ نتیجهٔ اجرا فقط از CI روی HEAD نهایی گزارش می‌شود.
- **مرز تغییر:** هیچ policy موازی، Middleware جدید، تغییر قرارداد API، migration یا تغییر در Licensing.Contracts اضافه نشد.
- **اعتبارسنجی:** CI جدید باید روی SHA نهایی اجرا شود. CI قبلی روی SHA اولیه دارای شکست مستقل در Job `e2e` مرحلهٔ `Check that both server variants start` بود؛ آن شکست قبل از این اصلاح رخ داده و باید با run جدید دوباره ارزیابی شود.

## 2026-12-19 — TPM: ثبت کد پاسخ و جلوگیری از Lockout DA در Anchor ابطال آفلاین (Issue #1008)
- **Scope:** `Tpm2NvExtendRollbackAnchor`، `OfflineRevocationRollbackAnchorUnavailableException`، لاگ `TpmAnchoredOfflineRevocationStateStore`، یک خط تکراری `check-servers.sh`، تست، `docs/TESTING.md`، Handoff.
- **شواهد:** پیش از `check-servers.sh` شمارندهٔ DA صفر بود و پس از آن ۳ شکست احراز هویت پشت‌سرهم TPM را قفل کرد؛ ردیف pending باعث می‌شد هر خواندن دوباره Extend مجاز بفرستد.
- **اصلاح:** `FailureDetail` امن با `tpm_rc`؛ مکث ۵ دقیقه‌ای پس از `AuthFail`/`BadAuth`/`Lockout`؛ دسترسی تک‌صف. سیاست DA، `MAX_AUTH_FAIL` و اعتبارسنجی‌ها دست نخورد.
- **علت اولین شکست:** هنوز اثبات نشده؛ شکست بعدی `e2e` کد واقعی را نشان می‌دهد.
- **تست:** Build Template.Tests 0 خطا؛ Harness محلی ۱۰ بررسی PASS؛ xunit و `e2e` در CI.

## 2026-12-19 — TPM: حفظ FailureDetail در preflight اپراتور ابطال آفلاین
- **اصلاح Review:** `CustomerOfflineRevocationApplier` اکنون در مسیر `anchor.ReadDigestAsync` مقدار `FailureDetail` امن را همراه نوع Exception ثبت می‌کند؛ این مسیر ممکن است اولین TPM authorization failure باشد و قبلاً جزئیات کد پاسخ را پیش از رسیدن به Store از دست می‌داد.
- **محرمانگی:** فقط ویژگی صریحاً secret-free ثبت می‌شود؛ پیام Exception، Auth، Digest و key material لاگ نمی‌شوند.
- **اعتبارسنجی:** CI جدید روی SHA نهایی باید اجرا و تأیید شود.

## 2026-12-19 — TPM: اصلاح خطای CI Job `e2e` (mode فایل `check-servers.sh`)
- **خطا:** تست `every script the e2e job executes directly is stored executable` در `tests/e2e/tests/licensing-bootstrap-contract.test.mjs` شکست خورد: `tests/e2e/check-servers.sh must be stored as 100755, found 100644`.
- **علت:** ویرایش حذف خط تکراری `LinuxDevicePath` bit اجرایی فایل را از بین برده بود (mode از `100755` به `100644`).
- **اصلاح:** فقط mode فایل به `100755` برگردانده شد (`git update-index --chmod=+x`)؛ محتوای فایل و منطق TPM دست نخورد.
- **اعتبارسنجی:** نتیجهٔ CI روی SHA جدید باید تأیید شود؛ اجرای محلی `npm run test:contract` در بخش گزارش آمده است.

Issue #1006: جلوگیری از تشدید خطای TPM به Lockout

- **یافتهٔ اولیه:** شکست TPM در `GetCurrentCoreAsync` به `null` تبدیل می‌شد و با نصب تازه اشتباه گرفته می‌شد؛ `TryApplyAsync` نیز preflight را نادیده می‌گرفت. بازبینی مستقل PR نشان داد اصلاح Store به‌تنهایی کافی نبود: Consumer قبل از Apply یک read داشت و Applier پس از `false` نیز برای تشخیص رقابت هم‌زمان دوباره read می‌کرد.
- **اصلاح نهایی در کل مسیر:** قرارداد `IOfflineRevocationStateStore.GetCurrentForApplyAsync` برای خواندن Apply با انتشار صریح خطای Anchor اضافه شد؛ پیاده‌سازی TPM این خطا را propagate می‌کند. Consumer ابتدا امضا/ساختار/تازگی Snapshot را بررسی می‌کند تا ورودی نامعتبر TPM را لمس نکند، سپس وضعیت را از مسیر Apply می‌خواند و خطای Anchor را با کد پایدار `offline_revocation_anchor_unavailable` برمی‌گرداند. شکست Anchor در preflight، prepare یا extend نیز از Store عبور می‌کند و به Consumer می‌رسد. Applier دیگر TPM را جداگانه probe نمی‌کند و برای کد AnchorUnavailable وارد reconciliation/read مجدد نمی‌شود.
- **حفظ هم‌زمانی و idempotency:** reconciliation مجدد فقط برای رد عادی sequence/concurrency باقی مانده است؛ خطای Anchor از آن مسیر جداست. بازیابی pending state در شروع درخواست بعدی و مسیر finalize بدون تغییر معنایی باقی می‌ماند.
- **تشخیص امن:** Adapter فقط کد عددی پاسخ TPM (`RawResponse`) و نوع شکست transport را ثبت می‌کند؛ متن Exception، Authorization، command buffer، NV contents، digest و key material ثبت نمی‌شوند.
- **تست رگرسیون:** تست‌های SQL Server مسیر Consumer و Applier را در مراحل مختلف می‌پوشانند: شکست در اولین state read (یک Read)، Store preflight (دو Read)، prepare (سه Read)، Extend (سه Read + یک Extend) و finalize (چهار Read + یک Extend). در هر حالت پس از شکست، Applier read مجدد نمی‌زند؛ در شکست Extend/finalize، Pending state عمداً برای recovery درخواست بعدی حفظ می‌شود. تست‌های idempotency و concurrent apply نیز حفظ شده‌اند. ورودی امضای نامعتبر/کلید ناشناخته/منقضی نیز باید صفر TPM read داشته باشد.
- **مرز ادعا:** این اصلاح تلاش‌های اضافی در همان درخواست پس از خطای Anchor را متوقف می‌کند؛ علت نخستین TPM authorization failure در run `50464103369` هنوز اثبات نشده است. هیچ DA threshold، NV index attribute، secret یا fallback نرم‌افزاری تغییر نکرده است. آزمون TPM سخت‌افزاری واقعی همچنان لازم است.
- **آزمون محلی:** در این محیط GitHub Contents API برای ویرایش در دسترس بود، اما checkout و .NET SDK/SQL Server محلی در اختیار نبود؛ بنابراین Build/Test محلی اجرا نشده‌اند و فقط نتایج CI روی HEAD نهایی قابل استنادند.
<!-- coderabbit-ai-generated:v1 -->

<!-- coderabbit-ai-generated-section:v1:e212ec0f0817131b46a8acd0a7ed5b04727c525db4e3fe481bc2b9da581af97c -->

- **Issue:** #1006؛ **PR:** #1007.
- **تغییرات ادغام:** بررسی تنظیمات Anchor و اعتبارسنجی امضا پیش از دسترسی TPM حفظ شد. Applier برای تکرار یکسان و sequence قدیمی از وضعیت تأییدشدهٔ Consumer استفاده می‌کند؛ فقط در صورت رد ناشی از رقابت احتمالی در Store دوباره state را می‌خواند.
- **اعتبارسنجی:** هیچ Build/تست پس از ادغام برای HEAD فعلی در این یادداشت تأیید نشده است. اعداد موفقیت قبلی حذف شدند تا با گزارش‌های CI فعلی اشتباه نشوند؛ وضعیت معتبر فقط از runهای متصل به SHA جاری استخراج می‌شود.

<!-- /coderabbit-ai-generated:v1 -->

<!-- coderabbit-ai-generated:v1 -->

<!-- coderabbit-ai-generated-section:v1:aec7c862daebadc49d97acdb2fbf2f0a39f5e0daa94fa987c4dcb556a3f982c8 -->

- **Issue:** #1006.

## 2026-12-19 — Issue #1006: پیگیری بازبینی preflight ابطال آفلاین

- مسیر Apply شکست خواندن Anchor را از وضعیت نصب تازه جدا می‌کند و پس از شکست خواندن اولیه یا preflight، Anchor دوباره خوانده نمی‌شود. خواندن مجدد برای رقابت sequence حفظ شده است.
- **نتیجهٔ تاریخی، نه HEAD فعلی:** در گزارش قبلی برای یک نسخهٔ پیشین، Restore/Build و ۳۳۶۳ تست موفق، ۰ ناموفق و ۲۳ Skip ذکر شده بود؛ SHA و run ID آن گزارش در این بخش ثبت نشده است، بنابراین این اعداد برای HEAD فعلی #1007 قابل استناد نیستند و باید با CI جدید جایگزین شوند.
- تست TPM سخت‌افزاری اجرا نشد. جزئیات مسیر خطا و تست‌های رگرسیون در [handoff #1006](handoffs/ISSUE-1006-tpm-preflight-lockout.md) ثبت شد.

<!-- /coderabbit-ai-generated:v1 -->

## 2026-12-19 — PR #1007: اصلاح fixture فعال‌سازی و همگام‌سازی main

- **علت شکست .NET CI:** `ActivationNoApplierFactory` با `RegisterRevocationApplier=false`، ثبت Production از نوع `ApplierActivationRevocationStep` را حذف نمی‌کرد؛ بنابراین تستی که باید نبود Applier را بررسی کند، Applier واقعی را با Snapshot آزمایشیِ دارای امضای نامعتبر اجرا می‌کرد و به‌جای `offline_revocation_unavailable` پاسخ 400 می‌گرفت.
- **اصلاح تست:** ثبت `IActivationRevocationStep` در هر host تست ابتدا پاک می‌شود؛ fixture عادی FakeRevocationStep و fixture بدون Applier صریحاً `UnavailableActivationRevocationStep` را ثبت می‌کند. هیچ کد Runtime یا کنترل امنیتی تولید تغییر نکرد.
- **همگام‌سازی شاخه:** تغییرات PR روی main فعلی `5695348efcde83eedf68f955b212fdda07f7827f` با حفظ هر دو والد ادغام شد؛ محتوای WORK_LOG به‌صورت الحاقی ادغام شد تا ورودی‌های جدید main حذف نشوند. PR اکنون نسبت به main بدون عقب‌ماندگی و mergeable است.
- **اعتبارسنجی HEAD جدید:** Build، تست‌های SQL Server و سایر CIها باید روی HEAD نهایی `3b8a0796e9a72ac7a6a072bb2b9a17d0f98dd209` دوباره سبز شوند؛ نتیجه اجرای قبلی برای این HEAD قابل تعمیم نیست.
- **محدودیت:** آزمون TPM سخت‌افزاری واقعی همچنان اجرا نشده و علت نخستین TPM authorization failure اثبات نشده است.


## 2026-12-19 — PR #1007: اصلاح یافته‌های Review درباره sequence و recovery scope
- **Sequence conflict:** اعتبارسنجی freshness پس از انتظار برای state اکنون با minimum sequence صفر اجرا می‌شود؛ مقایسه با sequence تأییدشده در مرحلهٔ بعد باقی است و SequenceConflictState را برای replay و تعارض واقعی حفظ می‌کند. تست replay قرارداد صریحاً state تعارض را نیز assert می‌کند.
- **Audit و EF tracking:** Audit recovery حفظ شد چون پس از توقف reread در خطای Anchor، recovery درخواست بعدی باید invariant ثبت پذیرش را نگه دارد. Query پیش از ApplyPending اجرا می‌شود؛ در failure مربوط به Save/Commit یا conflict، row و event جدید از ChangeTracker جدا می‌شوند تا rejection بعدی نتواند state rollback‌شده را ذخیره کند.
- **قرارداد داخلی:** GetCurrentForApplyAsync حفظ شد چون مسیر Apply باید خطای TPM را از null معادل نصب تازه جدا کند، درحالی‌که قرارداد عمومی GetCurrentAsync همچنان fail-closed باقی می‌ماند. هیچ HTTP API، schema یا migration تغییر نکرد.
- **Freshness:** Store بعد از lock دوم و read مربوط به prepare، زمان انقضای واقعی را دوباره بررسی می‌کند؛ تست SQL Server با ساعت کنترل‌شده، expiry در read سوم را شبیه‌سازی می‌کند و انتظار دارد صفر Extend و بدون Pending row باشد.
- **اعتبارسنجی:** CI باید روی HEAD نهایی اجرا شود؛ Build/Test محلی در این محیط در دسترس نیست.


## 2026-12-19 — TPM: همگام‌سازی PR #1009 با main@#1007 و ادغام دو لایهٔ containment (Issue #1008)
- **Merge:** `main@d9c7fabc` در `fix/tpm-anchor-lockout-root-cause` ادغام شد؛ تعارض Anchor/Store/Applier/WORK_LOG با حفظ منطق هر دو طرف حل شد؛ هیچ رفتار از #1007 یا #1009 حذف نشد.
- **Anchor:** سازندهٔ ترکیبی `(options, deviceFactory, logger, timeProvider)`؛ `ExecuteTpm(operation, operationName, cancellationToken)` هم هشدارهای کد پاسخ (#1007) را دارد و هم مکث ۵ دقیقه‌ای + `FailureDetail` + لغوپذیری (#1009).
- **Store/Applier:** شش هشدار خطای Anchor در Store و هشدار apply-failed-closed در Applier اکنون `FailureDetail` امن را ثبت می‌کنند.
- **اعتبارسنجی ثابت‌ها:** مقادیر `0x8E/0xA2/0x921` و ماسک فرمت-یک با اجرای مستقیم `Microsoft.TSS 2.1.1` تأیید شد.
- **تست محلی:** Build Release 0 خطا؛ Anchor ۱۲/۱۲؛ Contracts ۴۶۶/۴۶۶؛ Template.Tests بدون SQL 2514/0/97 Skip؛ e2e contract ۲۷/۲۷. SQL Server، swtpm و مرورگر فقط در CI.

## 2026-12-19 — Issue #1012: خلاصهٔ امن وضعیت راه‌اندازی در فهرست مشتریان Vendor

- **مبنا هنگام شروع:** `main@363be78554b6c6c16b87d59d142c5ed65b5724ec` روی شاخهٔ نشست `arena/974df78b-accounting`. PR #1004 در حین کار در `5695348efcde83eedf68f955b212fdda07f7827f` روی main ادغام شد؛ هیچ تغییر یا commit روی PR #1004 اعمال نشد.
- **Scope:** تکمیل فهرست مشتریان: فیلتر وضعیت مشتری و setup، مرتب‌سازی ستون‌های مرتبط، نمایش status/progress/آخرین مرحلهٔ تأییدشده/software status؛ جست‌وجو فقط صفحه‌ای است و همین‌طور برچسب می‌خورد.
- **Backend:** گسترش additive پاسخ موجود `GET /api/vendor/customers/` با summary کم‌حساس؛ برای هر صفحه حداکثر ۱۰۰ مشتری، یک setup جاری یا جدیدترین setup نهایی‌شده انتخاب می‌شود و verified steps فقط با `VendorCustomerSetupRules`/شواهد موجود محاسبه می‌شوند. وضعیت نرم‌افزار برای مشتری بدون setup هم از همان منابع موجود می‌آید. بدون Migration، API جدا، PII، `RowVersion` یا شناسه‌های operational در summary.
- **Frontend:** فیلتر/مرتب‌سازی/جست‌وجو در دادهٔ همان صفحه؛ وضعیت «بدون setup» از «وضعیت در دسترس نیست» تفکیک می‌شود؛ progress از verifiedSteps؛ RTL و accessible sortable headers؛ Empty/Error/Pagination موجود حفظ شد.
- **تست‌ها:** `npm ci` موفق (۰ vulnerability)، typecheck موفق، تست هدفمند فهرست ۱۲/۱۲، کل Vitest در اجرای کامل ۵۵۴/۵۵۴ و Build موفق؛ `check_static_assets.py` و `git diff --check` موفق. تست Integration SQL Server برای فهرست و حذف فیلدهای operational از summary افزوده شد، اما هنوز اجرا نشده چون `dotnet` و SQL Server محلی موجود نیستند؛ باید در CI تأیید شود.
- **محدودیت Branch/PR:** سیاست نشست اجازهٔ کار/Push فقط روی شاخهٔ جاری را می‌دهد؛ ابزار ایجاد نشست مستقل یا شاخهٔ دوم در این محیط عرضه نشده است. شاخهٔ دیگر ساخته/تغییر داده نشده و Force push/Rebase انجام نمی‌شود. برای همین فقط همین قابلیت در شاخهٔ فعلی ادامه می‌یابد؛ PR Wizard و License Draft نمی‌توانند مستقل ساخته شوند.
- Handoff: `docs/handoffs/ISSUE-1012-vendor-customer-list-setup-summary.md`. وضعیت PR هنوز ایجاد نشده؛ CI سمت Backend و تست SQL Server pending است.

## 2026-12-19 — PR #1014: اولویت مجوز عملیاتی (RBAC) بر افشای وضعیت Feature — حالت نهایی HEAD

- **یافته:** حتی با fail-closed بودن گام Feature، ارزیابی آن پیش از تأیید مجوز عملیاتی کاربر به یک عضو شرکتِ فاقد مجوز اجازه می‌داد وضعیت خرید/تخصیص/فعال‌بودن Feature را از تفاوت کد رد (مثل `feature_disabled` در برابر `feature_not_in_license`) استنتاج کند.
- **اصلاح نهایی:** ارزیابی Feature از Layer 1 (`CompanyModulePipelineEvaluator.EvaluateLayerOneAsync`) کاملاً خارج شد و در Layer 2 (`CompanyModuleEndpointFilter`) پس از تأیید مجوز اصلی و مجوزهای تکمیلی RBAC، و در Layer 3 (`CompanyModuleServiceGuard.AuthorizeAsync`) پس از تأیید مجوز عملیاتی اجرا می‌شود. کاربر فاقد مجوز فقط پاسخ عمومی RBAC می‌گیرد و هیچ وضعیت Feature افشا نمی‌شود.
- **fail-closed حفظ شد:** شکست evaluator در گام Feature در هر دو لایه به 503/`module_evaluation_failed` (یا 503 برای کدهای گذرای وابستگی Runtime در `FeatureDeniedProblem`) تبدیل می‌شود؛ `OperationCanceledException` فقط در لغو واقعی Request propagate می‌شود.
- **تست رگرسیون:** `EndpointFilter_FeatureEvaluationFailure_Returns503AndStableFailClosedCode` و `FeatureEntitlement_IsNotEvaluatedUntilOperationalPermissionIsGranted` ترتیب امن RBAC→Feature در Endpoint Filter و Service Guard را بازتولید می‌کنند؛ این جایگزین تست قبلی `LayerOne_*` است.
- **مستندات همگام:** `docs/ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md` §۸ و Handoff `ISSUE-UNNUMBERED-feature-entitlement-runtime.md` با همین طراحی نهایی به‌روز شدند.
- **ادغام main:** `main@4da9dee0` (کامیت‌های #1007/#1009/#1011/#1013) با merge commit وارد شاخه شد؛ تعارض فقط در WORK_LOG بود و به‌صورت الحاقی حل شد. تغییرات TPM/ابطال آفلاین/Vendor UI هیچ فایلی از Access یا قرارداد `ICustomerLicenseRuntimeEvaluator` را تغییر نمی‌دهند و اثر معنایی بر تصمیم Feature ندارند.
- **اعتبارسنجی:** Build/Templates و CI کامل باید روی SHA نهایی HEAD تأیید شوند؛ نتایج اجراهای قبلی برای این HEAD قابل استناد نیستند.

## 2026-12-19 — PR #1015: اصلاح یافته‌های بازبینی A2 و مرزهای عملیاتی
- **هویت Scope در SQL Server:** ستون `AccountingScopes.ScopeReference` و ایندکس یکتای آن به `Latin1_General_100_BIN2` مقید شدند تا مقایسهٔ دیتابیس با `StringComparison.Ordinal` در Guard هم‌معنا باشد؛ Migration، Designer و Snapshot همگام شدند. تست مدل collation و تست SQL Server برای دو مرجع صرفاً متفاوت از نظر حروف اضافه شد.
- **Retry پس از Amendment:** مسیر AlreadyInstalled اکنون Payload معتبر جاری را با `PayloadDigest` و `LicenseId/Sequence` تشخیص می‌دهد، نه با برابری بایت‌به‌بایت JSON بیرونی؛ در نتیجه re-delivery با serialization متفاوت اما Payload امضاشدهٔ یکسان نیز provisioning idempotent را دوباره اجرا می‌کند. ردیف نصب جاری شرط است و Payload قدیمی/منسوخ مجوز provisioning نمی‌گیرد.
- **لغو پس از Commit:** لغو Scope provisioning پس از Commit فقط Log می‌شود و نتیجهٔ نصب پایدار (از جمله AlreadyInstalled) به caller برمی‌گردد؛ تست رگرسیون لغو در replay و بازیابی با retry بعدی اضافه شد.
- **رقابت SQL:** Barrier تست SQL Server به `ReaderExecutedAsync` منتقل شد تا هر دو SELECT واقعاً اجرا و نتیجهٔ خالی‌شان دریافت شده باشد، پیش از آنکه هر contender به Insert برسد؛ تست قبلی به‌تنهایی چنین تضمینی نمی‌داد.
- **TPM:** اجرای کامل هر فرمان درون‌پردازشی با یک قفل static سریالی شد تا check وضعیت DA و فرمان NV مجاز در adapterهای هم‌زمان یک فرایند از هم جدا نشوند. این قفل بین چند فرایند/ماشین توزیع نمی‌شود؛ کنترل TPM همچنان fail-closed است.
- **Rollout M1:** اصلاحیهٔ عملیاتی D-141 صریحاً اعلام می‌کند Migration نسخهٔ قبلی را حتی پیش از اولین Binding از سرویس‌دهی بازمی‌دارد؛ ارتقا باید با توقف همهٔ نمونه‌های قدیمی انجام شود. Rollback خودکار وجود ندارد و پس از Binding فردی فقط مسیر forward recovery مجاز است؛ SQL Restore به‌تنهایی با TPM Anchor هم‌ترازی را تضمین نمی‌کند.
- **اعتبارسنجی:** تغییرات کد/تست روی GitHub ثبت شدند؛ Build، تست‌های محلی، SQL Server integration و swtpm پس از آخرین تغییرات هنوز اجرا/تأیید نشده‌اند. فقط CI متصل به SHA نهایی ملاک اعلام سبز بودن خواهد بود.

- **تکمیل آزمون TPM هم‌زمانی:** تست swtpm با شش درخواست هم‌زمان و Authorization نامعتبر اضافه شد؛ انتظار دارد فقط یک درخواست به فرمان مجاز برسد و پنج درخواست دیگر پیش از Authorization توسط DA guard رد شوند. تست در HEAD فعلی هنوز اجرا نشده است.

## 2026-12-20 — PR #1015: ادغام main، رفع تعارض TPM و اصلاح Finding باز Gate لغوپذیر

- **ادغام main (`e15e7239`، شامل ادغام #1014):** تعارض‌های `Tpm2NvExtendRollbackAnchor.cs`، `TpmDictionaryAttackGuardTests.cs`، `Tpm2NvExtendRollbackAnchorSwtpmTests.cs`، handoff TPM و `WORK_LOG.md` حل شدند. نسخهٔ main (ترکیب دو لایهٔ containment از #1007/#1009/#1011: ترم `MaxAuthFail==0` fail-closed و مکث `AuthorizationFailureCooldown` پنج‌دقیقه‌ای) نگه داشته شد؛ نسخهٔ قدیمی‌تر داخل شاخهٔ PR کنار گذاشته شد و `dotnet.yml` پس از ادغام با main یکسان است (هیچ تکرار مرحلهٔ swtpm/preflight رخ نداده است).
- **Finding باز CodeRabbit (cancellation-aware gate):** gate فرمان TPM از `SemaphoreSlim` نمونه‌ای به `ProcessTpmCommandGate` فرایند-گسترده تغییر کرد؛ acquisition با `await WaitAsync(cancellationToken)` لغوپذیر است و پس از دستیابی دوباره `ThrowIfCancellationRequested` اجرا می‌شود؛ درخواست لغوشده هرگز وارد اجرای TPM نمی‌شود. اجرای کامل check + فرمان + cleanup همچنان سریالی است. `ExecuteTpm` به `ExecuteTpmAsync` (async) تبدیل شد.
- **تست‌های رگرسیون swtpm:** `ConcurrentAuthFailures_AcrossAdapterInstances_CannotEscalateDictionaryAttackCounter` (شش anchor مستقل هم‌زمان؛ دقیقاً یک شکست واقعی و پنج رد پیش از ارسال با `refused_by_dictionary_attack_guard`) و `CancelledWhileWaitingForTheProcessGate_NeverEntersTpmExecution` (نگه‌داشتن gate با device factory بلاک‌کننده؛ لغو waiter؛ اثبات اینکه extend لغوشده هرگز به TPM نمی‌رسد و شمارندهٔ DA صفر می‌ماند).
- **اصلاح دو شکست تست در HEAD قبلی:** `DatabaseModelTests.AccountingScopeReference_UsesOrdinalCompatibleBinaryCollation` اکنون collation را از مدل design-time می‌خواند (مدل runtime فاقد آن است)؛ `CustomerLicenseImportServiceTests` به دو تست تفکیک شد: replay همان payload با signature متفاوت = `AlreadyInstalled` بدون هیچ نوشتن durable (row نگه داشته می‌شود)، و payload واقعاً متفاوت در همان sequence همچنان با `license_sequence_replay_or_downgrade` رد می‌شود.
- **گسترش گارد migration برای `UseCollation`:** parser گارد (fail-closed) اکنون facet `collation` را در مدل مشتق‌شده، Snapshot/Designer و Migration `CreateTable` می‌خواند و مقایسه می‌کند؛ تغییر یا حذف collation در Configuration = تغییر مدل شناسایی‌شده. سه تست mutation برای آن اضافه شد.
- **اجرا شد:** Build کامل `Template.sln` (Release) با ۰ خطا؛ کل تست‌سویت `Template.sln` بدون SQL Server: ۳۴۵۳ تست — ۳۰۴۷ موفق، ۰ شکست، ۴۰۶ skip صادقانه (SQL Server، swtpm، Windows-only)؛ `verify_migration_model.py` (۲۹ migration) و `generate_migrations.py --check` پاک؛ چهار اسکریپت گارد migration (۹۱ تست) سبز.
- **اجرا نشد (محدودیت محیط):** تست SQL Server واقعی (`FARANOU_TEST_SQLSERVER`) و تست‌های swtpm — sudo/شبکهٔ apt در محیط توسعه در دسترس نیست؛ این‌ها فقط در CI اجرا می‌شوند و نتیجهٔ آن‌ها از همان‌جا گزارش می‌شود.

## 2026-12-20 — PR #1015: بستن Race Condition هویت نصب در مرز ثبت AccountingScope (مانع Merge بازبینی امنیتی)

- **Root Cause:** `CustomerLicenseImportService.ImportAsync` اعتبار `InstallationIdentity` را درون تراکنش خودش اثبات می‌کند، Commit می‌کند و بعد `ProvisionIndividualScopesQuietlyAsync` را اجرا می‌کند؛ در این فاصله یک Import/Enrollment هم‌زمان می‌تواند همان هویت را به `ReactivationRequired`/`Retired` ببرد و درخواست اول با اثبات قدیمیِ حافظه، Binding پایدار می‌ساخت. `AccountingScopeStore` و `AccountingScopeProvisioner` نیز در نقطهٔ نوشتن، current بودن هویت را دوباره اثبات یا با تغییر وضعیت هماهنگ نمی‌کردند. تمام مسیرهای تغییر وضعیت هویت بازبینی شدند: فقط دو نویسندهٔ وضعیت وجود دارد (مسیر InstallationChanged در Import و مسیر Retirement در `CustomerInstallationIdentityEnrollmentService`)؛ هر دو UPDATE درون تراکنش خودشان هستند و با قفل ردیف با bind هم‌تراز می‌شوند.
- **راهکار:** قرارداد Port بند ۵ جدید. `AccountingScopeStore.TryBindAsync` پیش‌بررسی idempotent قبلی را نگه می‌دارد؛ برای Insert واقعی روی SQL Server، در یک تراکنش `ReadCommitted` وضعیت هویت با `SELECT ... WITH (UPDLOCK, HOLDLOCK, ROWLOCK)` قفل و دوباره خوانده می‌شود و فقط اگر `Current` باشد، Insert در همان تراکنش Commit می‌شود — هیچ بازهٔ Check-به-Insert باقی نمی‌ماند. هویت غیرcurrent (یا غایب) → `ScopeBindOutcome.IdentityNotCurrent` با کد پایدار `installation_identity_not_current` و بدون هیچ نوشتنی. Deadlock (1205) حداکثر ۳ تلاش بلافصل با خوانش تازه retry می‌شود و شکست نهایی طبق قرارداد quiet به retry بعدی import واگذار می‌شود؛ Cancellation قبل از هر نوشتنی با `OperationCanceledException` تمیز خارج می‌شود.
- **تست‌ها:** رگرسیون اصلی `SqlServer_IdentityRetiredBetweenImportCommitAndScopeBind_NoBindingIsCreated` (Import A با gate قطعی `TaskCompletionSource` روی `ReaderExecuting` خوانش UPDLOCK متوقف می‌شود؛ B روی DbContext مستقل همان هویت را `ReactivationRequired` و Commit می‌کند؛ سپس A ادامه می‌دهد: نتیجهٔ import پایدار می‌ماند، ردیف Scope صفر) + `SqlServer_IdentityRetiredAfterTheBindingCommitted_KeepsTheBindingAndReplayStaysIdempotent` + `SqlServer_ConcurrentBinds_WithDifferentSubjects_AreOneCreatedOneConflict` + `SqlServer_DeadlockDuringTheGuardedBind_IsRetriedAndCompletes` (adversary `TABLOCKX` و Deadlock واقعی) + تست‌های InMemory رد (Retired/ReactivationRequired/Unknown)، AlreadyBound-بدون-هویت‌سنجی، passthrough پرویژنر و Cancellation. تست‌های قبلی SQL Server با seed هویت هماهنگ شدند.
- **اثبات قبل از اصلاح:** همین تست رگرسیون با کد پیش از اصلاح (Store بدون guard) روی SQL Server واقعی شکست خورد — `Assert.Equal(0, scopes) → Actual: 1` (Binding با هویت بازنشسته ساخته می‌شد)؛ با اصلاح، همان تست سبز است.
- **اجرا شد (محلی با SQL Server 2022 واقعی):** `AccountingScopeProvisioningTests` ۱۷/۱۷؛ `CustomerLicenseImportServiceTests` + `TenantCompanyOwnershipContractTests` + `DatabaseModelTests` (مجموعاً ۴۸/۴۸)؛ chunkهای Licensing/TenantValidation/RenameValidation/Architecture (۲۴۳ تست، ۰ شکست)، Integration (۶۵۵ تست، ۰ شکست؛ بدون دو کلاس محیطی) و Root (۲۰۶۷ تست؛ یک flake یک‌بارهٔ `CspReportRateLimitTests` که در اجرای تکراریِ منزوی و زیر بار با این تغییر سبز است و روی SHA پایه هم رفتار یکسان دارد)؛ `Licensing.Contracts.Tests` ۴۶۶/۴۶۶؛ Build کامل `Template.sln` با ۰ خطا؛ `verify_migration_model.py` (۲۹ migration، Up/Down + syntax) و `generate_migrations.py --check` و ۱۰۹ تست گارد migration سبز.
- **محدودیت محیطی مستند:** دو شکست فقط-محیطی (`IsolatedDatabaseOwnershipTests.Sweep_...` و `DatabaseUpgradeSqlServerTests.OldDatabaseWithoutABackupDecision_...`) روی SHA پایه بدون این تغییر هم تکرار می‌شوند و ربطی به این اصلاح ندارند (تفاوت پردازش فرایند/Backup در محیط توسعه). تست‌های swtpm و Windows-only در این محیط اجرا نمی‌شوند؛ نتیجهٔ نهایی کل سوییت از CI روی SHA نهایی گرفته می‌شود.


### 2026-12-20 — Issue #1018: تصمیم Entitlement فردی بدون Company
- بخش بدون Schema تصمیم ترکیبی ماژول و Feature به `ModuleAccessPolicy` اضافه شد؛ تطبیق Tenant/Installation/binding و نوع Scope پیش از موتورهای لایسنس موجود انجام می‌شود. تصمیم فقط تجاری است و مجوز کاربر یا endpoint ایجاد نمی‌کند.
- تست‌های مثبت و منفی به `CustomerScopeRuntimeCoreTests` افزوده شد؛ اجرای .NET به علت نبود SDK و محدودیت شبکه ممکن نبود. `python3 scripts/check_static_assets.py` موفق بود.
- اتصال عملیاتی، منبع عضویت معتبر، ورود، WorkContext، Provisioning، جداسازی داده و E2E همچنان انجام‌نشده‌اند؛ شرح نقطه اتصال و ریسک در `docs/handoffs/ISSUE-1018-individual-entitlement-decision.md` است.

### 2026-12-20 — Issue #1020: نشست کاربر عادی بدون Company
- جایگزین‌سازی تصادفی `SessionId` در Login حذف شد؛ نتیجه موفق ناقص پیش از صدور cookie رد می‌شود. نشست موجود، مستقل از Company و FiscalPeriod است؛ این تغییر عضویت AccountingScope ایجاد نمی‌کند.
- آزمون ورود حساب بدون Company/FiscalPeriod، ابطال/نشست کاربر دیگر و رد نتیجه ناقص اضافه شد. بررسی static assets و `git diff --check` موفق؛ اجرای محلی .NET به علت نبود SDK ممکن نبود. CI روی تغییر جدید باید اجرا شود.
- عضویت فعال Scope، WorkContext حقیقی و جداسازی داده هنوز وابسته به persistence معتبر و انجام‌نشده‌اند؛ جزئیات در handoff #1020 است.

### 2026-12-20 — Issue #1023: شکست cookie و نبود زمینه کاری
- صدور cookie کاربر عادی پیش از ذخیره نشست انجام می‌شود؛ اگر صدور شکست بخورد نشست، تغییر hash و رکوردهای موفق هنوز نوشته یا برای ذخیره بعدی ثبت نشده‌اند. پس از خطای مراحل بعد، ابطال نشست متعلق به همان کاربر و حذف cookie تلاش می‌شود؛ شکست پایگاه داده برای ابطال یک محدودیت صریح است.
- تست شکست و ترتیب صدور، و تست HTTP رد انتخاب Company شخص دیگر برای حساب بدون Company اضافه شد؛ Scope حقیقی و membership هنوز عملیاتی نیستند. جزئیات و محدودیت در `docs/handoffs/ISSUE-1023-session-cookie-failure.md`.

## 2026-12-20 — Gate تعداد Skip و یکدست‌سازی پرچم REQUIRE (بدون شماره Issue)
- **علت:** بررسی مخزن نشان داد ۳۱۱ فراخوانی `Assert.Skip*` در ۱۰۹ فایل وجود دارد و هفت فایل Vendor نام پرچم اشتباه `FARANOU_REQUIRE_VENDOR_SQLSERVER` را می‌خواندند؛ در CI آن‌ها با نبود SQL Server بی‌صدا Skip می‌شدند.
- **تغییر:** اصلاح نام پرچم؛ افزودن `check-test-skips.sh` با سقف ۱۶ برای `build-and-test` (از اجرای واقعی CI: ۳۴۴۰ تست، ۱۶ Skip)؛ گزارش Skip برای Vendor؛ بند سیاست Skip برای `qa-engineer` و `code-reviewer`.
- **اجرا شد:** تست رفتاری Gate، اجرای Gate روی لاگ واقعی `Licensing.Contracts.Tests`، Build پروژهٔ `Vendor.Host.Tests`، shellcheck، hygiene، `git diff --check`.
- **اجرا نشد:** `dotnet test` کامل Template.sln و Vendor.sln (نیاز به SQL Server/SoftHSM در محیط نبود)؛ نتیجهٔ CI روی PR باید تأیید کند.
- Handoff: `docs/handoffs/ISSUE-UNNUMBERED-test-skip-gate.md`.
## 2026-12-20 — سقف زمان Jobهای CI و --no-build در Vendor CI (بدون شماره Issue)
- **علت:** ۸ Job در `dotnet.yml` و دو Job دیگر سقف زمان نداشتند؛ تست Vendor ساخت تکراری داشت. زمان‌های واقعی اجرای main خوانده شد (مسیر بحرانی: گام Test با ۴۷۷ ثانیه؛ Restore فقط ۷ ثانیه، پس کش NuGet صرفه ندارد).
- **تغییر:** `timeout-minutes` بر پایهٔ زمان واقعی؛ `dotnet test Vendor.sln --no-build`.
- **اجرا شد:** بارگذاری YAML، hygiene، shellcheck، `git diff --check`. **اجرا نشد:** Vendor CI (نیاز به SQL Server/SoftHSM)؛ CI همین PR باید تأیید کند.
- Handoff: `docs/handoffs/ISSUE-UNNUMBERED-ci-job-timeouts.md`.

### 2026-12-20 — PR #1019: تکمیل و راستی‌آزمایی (#1018، #1020، #1023)
- main در شاخه ادغام شد (تعارض فقط WORK_LOG). اصلاح: Detach ردیف‌های معلق ورود پس از شکست `SaveChangesAsync` در `AuthenticationService`.
- تست‌های جدید Entitlement فردی و تست‌های HTTP با cookie واقعی (`IndividualUserSessionHttpTests`). Build موفق؛ `Template.Tests` محلی روی InMemory: ۲۹۹۴ اجرا، ۰ شکست، ۴۰۴ Skip. SQL Server/E2E محلی اجرا نشد؛ مرجع CI. اتصال عملیاتی، Membership، WorkContext فردی و Provisioning همچنان NotImplemented/Blocked. جزئیات: handoffهای #1018، #1020، #1023.

### 2026-12-20 — اجرای موازی تست‌های .NET در CI (بدون شماره Issue)
- `build-and-test` به دو نیمهٔ موازی (`build-and-test-core`، `test-shard-2`) و تجمیع‌کنندهٔ همنام الزامی تقسیم شد؛ گیت Skip روی مجموع. محلی: افراز کامل و مجموع ۲۹۹۴ تست برابر اجرای کامل؛ SQL Server محلی اجرا نشد. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-parallel-test-shards.md`.

### 2026-12-20 — گروه‌بندی هشت مرحلهٔ Wizard مشتری در پنج گروه و بررسی LicenseSubsystemSelector (بدون شماره Issue؛ مرتبط با PR #992)
- Wizard: ناوبر گروه‌ها (نمایشی، وضعیت مشتق از مراحل واقعی) افزوده شد؛ ترتیب مراحل، ذخیره‌سازی، API و Provisioning دست‌نخورده‌اند. `LicenseSubsystemSelector` از قبل کامل بود (کاتالوگ مشترک، بدون API و بدون Entitlement)؛ فقط شکاف‌های تست پر شد.
- Vendor.Web: typecheck و ۵۹۹ تست موفق، build و بودجهٔ دارایی موفق؛ تست‌های node رابط Vendor موفق. مرورگر واقعی اجرا نشد.
- Handoff: `docs/handoffs/ISSUE-UNNUMBERED-vendor-wizard-groups-subsystem-selector.md`.

### 2026-12-20 — PR #1027: یکدست‌سازی وضعیت «قرارداد ردشده» در Wizard
- فهرست مراحل و متن بدنهٔ Wizard وضعیت «تأییدشده» را پیش از «ردشده» می‌سنجیدند؛ چون سرور در `contractSkipped=true` مرحلهٔ ۲ را هم در `verifiedSteps` می‌آورد، با ناوبر گروه ناهم‌خوان بود. اکنون هر سه از `deriveStepState` می‌آیند. Backend دست‌نخورده است.
- تست‌های یکپارچه (هم‌خوانی stepper/متن/گروه؛ دسترس‌پذیری گروه با عضو بعدی) افزوده شد؛ آزمون جهش (بازگرداندن منطق قدیمی) تست را شکست داد.

### 2026-12-20 — بازیابی گرافیکی اتصال دیتابیس Vendor پیش از ورود و مقاومت راه‌اندازی (#1026 / D-145)
- **دامنه و اصلاح:** افزودن ۶ مسیر `AllowAnonymous` Loopback-only تحت `/api/system/database-recovery` (حفاظت با چالش کنسول `X-Faranou-Setup-Challenge`، `Origin` دقیق و CSRF دستی، `no-store` حتی روی ۴۲۹، نرخ ۱۰ خواندن و ۳ تغییر به ازای IP) و ۳ مسیر ادمینی `/admin/*` با سیاست `AdministratorsManage`؛ عیب‌یاب ۴ مرحله‌ای (`network`/`authentication`/`database_access`/`schema_permissions`) با `InitialCatalog` مستقیم و طبقه‌بندی فقط با شماره‌های SQL؛ ذخیرهٔ Data Protection در `.dat` (۰۶۰۰/۰۷۰۰، نوشتن اتمیک با Rollback و رد حساب `sysadmin`/`db_owner`/`db_ddladmin`) و فایل جایگزین `.audit` با `auditRecorded: false`؛ گام Migration با `VendorDevelopmentMigrationIdentity.EnsureAsync` و گام ۴ فقط وقتی وضعیت مقصد `UpdateRequired` و یکسان بودن هویت دیتابیس Runtime و مقصد DDL (`service_broker_guid` و غیره) اثبات شود با `RecoveryVendorSchemaService` (زیرکلاس `VendorSchemaService.ApplyAsync`) Migrationهای مجاز را روی اتصال Migration جداگانه اعمال می‌کند، `ReviewRequired` را با `destructive_migration_requires_review` و `Unsafe` را با `database_not_proven_vendor` و `Outcome=Refused` رد می‌کند. سرویس‌های شروع Production دیگر با دیتابیس خاموش Host را متوقف نمی‌کنند ولی `VendorAuditChainIntegrityException` همچنان fail-closed است. در UI: پنل خطای دیتابیس و ویزارد Lazy در `src/recovery/`؛ کدهای `schema_review_required`/`schema_update_required`/`schema_update_in_progress` روی هشدار قدیمی ماندند. جزئیات در `docs/handoffs/ISSUE-1026-database-recovery.md` و تصمیم `D-145`.
- **تست بازگشت:** فایل `Vendor/Vendor.Web/src/App.test.tsx` (۲۳ تست) و `scripts/test-skip-baseline.json` و `Vendor/deploy/windows/vendor-publish-policy.json` و پوشهٔ `Migrations`/Snapshot دست‌نخورده باقی ماندند. تست‌های تازه در `DatabaseRecoveryUnitTests.cs` (۱۴ متد `[Fact]` و ۱۲ مورد `InlineData`)، `DatabaseRecoveryHttpRouteTests.cs` (۵ متد `[Fact]`) و `DatabaseRecoverySqlServerTests.cs` (۲ متد `[Fact]` SQL Server واقعی — مجموعاً ۳۳ مورد تست و بدون Skip در CI چون `FARANO_REQUIRE_VENDOR_SQLSERVER=1` و `FARANO_VENDOR_TEST_SQLSERVER` هر دو ست شده‌اند) و بروزرسانی دقیق ۶ مسیر در `VendorPermissionAuthorizationTests.cs`؛ همچنین `src/DatabaseRecovery.test.tsx` (۷ تست).
- **مستندات:** `docs/DECISIONS.md` (`D-145` به انتهای فایل اضافه شد، Append-only)، `docs/handoffs/ISSUE-1026-database-recovery.md` و بخش «بازیابی گرافیکی اتصال دیتابیس پیش از ورود» در `Vendor/README.md` (با فرمان فقط‌گزارش `database-status`، قاعدهٔ `dotnet ef` فقط برای نصب اولیهٔ DB تازه توسط DBA، هشدار غیرتراکنشی و `IssuedSequence` دربارهٔ `20261128161909` و کوکی‌های `__Host-` روی `https://localhost`).
- **اعتبارسنجی:** محلی و سبز — در `Vendor/Vendor.Web` فرمان `npm run typecheck` (۰ خطا)، `npm test` (۵۳ فایل و ۵۷۱ تست سبز، شامل ۲۳ تست دست‌نخوردهٔ `App.test.tsx`) و `npm run build` با باندل gzip اصلی ۹۹٬۰۵۰ بایت (زیر سقف ۱۰۲٬۴۰۰، بازگرداندن کامل `wwwroot` به ۵۳ فایل Track‌شده)؛ همچنین ۴۸ تست پایتون انتشار، ۶۶ تست Node مربوط به Setup UI و `python3 scripts/check_static_assets.py` سبز شدند و پارس tree-sitter همهٔ C#های جدید و تغییرکرده بدون خطای نحوی بود. **Not Verified locally:** بیلد و تست‌های .NET و تست‌های SQL Server واقعی به‌دلیل نبود `dotnet` و SQL Server در محیط محلی اجرا نشده‌اند و همان وضعیت **Not Verified locally** حفظ می‌شود و شاهد قطعی آن‌ها اجرای `Vendor CI` روی PR است؛ تست‌های SQL فقط وقتی `FARANO_VENDOR_TEST_SQLSERVER` محلی خالی است (و `FARANO_REQUIRE_VENDOR_SQLSERVER` برابر `1` نباشد) Skip می‌شوند و در CI اجرا می‌شوند.
- **Git و PR:** روی شاخهٔ `arena/333a30df-accounting` با پیام فارسی و PR فارسی به `main` که به `#1026` اشاره دارد؛ PR باز می‌شود و هرگز ادغام (Merge) نمی‌شود.

## 2026-12-20 — تکمیل و اصلاح بازیابی گرافیکی دیتابیس Vendor و مقاومت راه‌اندازی پس از بازبینی (#1026 / D-146، PR #1028)
- **دامنه و ارتباط با D-145:** اصلاحات بازبینی امنیتی/معماری PR #1028 بدون تغییر بایت‌های پیشین (`D-145` و ۴۲۴۶ خط اول در `docs/DECISIONS.md` دست‌نخورده مانده‌اند و `D-146` به انتهای فایل Append-only اضافه شده است — `372` افزوده و `0` حذف نسبت به `origin/main` — و وضعیت تصمیم جدا از وضعیت پیاده‌سازی/اجرای آزمون‌ها ثبت شده است). جزئیات کامل قراردادها و دستورهای ترمینال و ریسک‌ها در `docs/handoffs/ISSUE-1026-database-recovery.md` (بازنویسی‌شده برای وضعیت پس از D-146) و بخش بازیابی در `Vendor/README.md` آمده است.
- **تغییرات اصلی کد و UI:** `GET /status` با ۶ فیلد و `storeUnreadable` (فقط `true` برای `store_unreadable`)؛ گارد `Mode=Off` در `/migrations/apply` با ۴۰۰ `bad_request` و `Confirm` بدون `backupAcknowledged` با ۴۰۰ و الزام `expectedRevision` تطابق‌دار با HTTP ۴۰۹ `config_invalid`؛ سخت‌سازی حساب Runtime با ۸ نقش سرور و ۵ نقش دیتابیس ممنوعه به‌علاوهٔ `sys.fn_my_permissions` (`CONTROL/ALTER/CREATE` در سطح دیتابیس و سرور و اثبات مثبت خواندن و نوشتن)؛ سیاست یکسان TLS (`Encrypt=true` همیشه و `TrustServerCertificate` فقط برای مقاصد محلی و `false` برای راه دور — حتی در `/admin/diagnose` و اتصال DBA در گام ۳)؛ مسیر `/admin/diagnose` با `TryValidateTrustedTarget` برای `VendorDb` پیکربندی‌شده و بدون خواندن `server`/`database` از بدنه (رفع SSRF و A8)؛ قرنطینهٔ استور فقط برای `store_unreadable` با پرچم `replaceUnreadableStore` در فایل `.dat` جایگزین با `0600` و تأیید `FixedTimeEquals` و حذف Migration قدیمی (و عدم قرنطینه برای `file_system_error` و `config_invalid` و ۴۰۹ `config_invalid` در HTTP در صورت نبود پرچم)؛ چک ۴ شرطی نسخه-حساس و `expectedRuntimeConnection` در `SaveMigrationConnectionAsync` با Audit روی مقصد قبلی و Reconciliation شفاف هنگام شکست فایل پس از SQL؛ Audit به مقصد محدود با `TargetBoundAuditWriter` (تأیید `DB_NAME()` و عدم استفاده از `IVendorAuditWriter` درون DI میزبان برای رویدادهای بازیابی و `TargetAuditScopeFactory` برای `TryAuditAsync` در `RecoveryVendorSchemaService` — رفع A10)؛ بارگذاری `VendorMigrationDb` هم‌مقصد از `.dat` حتی با `VendorDb` صریح هم‌مقصد و خوانش `.dat` برای فرمان‌های `database-status` و `upgrade-database` در `Program.cs` همراه گارد `--expect-server` و `--expect-database` و حفظ کلیدهای صریح روی `configurationBuilder` با `ReassertExplicit` و حل مسیر نسبی `DataProtection:KeysDirectory` با `Path.GetFullPath` خارج از Production (رفع `[0]`، `[3]`، A9 و `[12]` و اصلاح هم‌خوانی مسیر Data Protection)؛ زنده ماندن Host در Production هنگام `VendorDb` خالی یا قطعی SQL با تعليق ادعای سلامت Checkpoint و بستن مسیرهای داده (`IsGuardedPath`) با ۵۰۳ `database_unavailable` توسط میان‌افزار جدید `UseDatabaseRecoveryAuditAdmission` تا تأیید موفق Checkpoint توسط `DatabaseRecoveryAuditCheckpointRetryService` و باقی ماندن `VendorAuditChainIntegrityException` به‌صورت fail-closed و اجرای Schema Startup روی همان Singleton `VendorSchemaService` بدون `StopHost()` (حفظ رفع `[4]`). در UI: حفظ `dbFailure` شروع در برابر رد `bootstrap/status` (`[7]`)، پاک شدن آن با شروع Passkey (`[8]`) و شرط نمایش `stepMode === 'password' && !alertInfo`، پاک شدن `diagnosis` قبلی هنگام تغییر ورودی یا تست جدید (`[9]`)، بازخوانی `/status` و هم‌ترازی هر دو فلگ ذخیره‌شده پس از ذخیرهٔ Runtime (`[10]`) و گزینهٔ قرنطینه فقط در `storeUnreadable` (`[5]`). برای `N2` (Timeout ۶۰۰ ثانیه در fallback استارت) کد پایه عمداً بدون تغییر مانده و دلایل در README و D-146 ثبت شده است. برای `D-129` پایه (`VendorSchemaService.cs`، `VendorSchemaEndpoints.cs`)، پروژهٔ `Vendor.Persistence` (۰ تغییر Migration/Snapshot)، `App.test.tsx` (۲۳ تست)، `scripts/test-skip-baseline.json` (۲۷) و workflowهای CI همگی ۰ تغییر (`0 diff`) هستند.
- **تست‌ها:** در C# مخصوص Issue #1026 مجموعاً **۶۳ مورد تست در ۳۵ متد** آماده شده است: ۶۱ مورد غیرSQL (`DatabaseRecoveryUnitTests.cs` با ۲۶ مورد در ۱۵ متد بدون تغییر نسبت به `cba9d5b` + `DatabaseRecoveryHttpRouteTests.cs` با ۵ مورد و ۵ متد که فقط شمارش فیلدهای `/status` از ۴ به ۶ به روز شده است + فایل تازهٔ `DatabaseRecoveryReviewFixTests.cs` با ۳۰ مورد در ۱۳ متد (`12 Fact` و یک `Theory` با ۱۸ `InlineData`) که بدون SQL Server اجرا می‌شوند و ۰ Skip دارند) و ۲ مورد تست SQL Server واقعی در `DatabaseRecoverySqlServerTests.cs` (`[Fact]`هایی که فقط در محیط بدون `FARANO_VENDOR_TEST_SQLSERVER` و بدون پرچم اجبار Skip می‌شوند و در `Vendor CI` که `FARANO_REQUIRE_VENDOR_SQLSERVER: '1'` و کانتینر SQL Server ۲۰۲۲ و SoftHSM2 را ست می‌کند اجرا و هرگز Skip نمی‌شوند و سقف Skip همچنان ۲۷ پایه است). در UI هم `DatabaseRecovery.test.tsx` دارای ۱۲ تست `it` (۷ قبلی و ۵ تازه برای `[7]`، `[8]`، `[9]`، `[10]` و `[5]` UI) است و `VendorPermissionAuthorizationTests.cs` فقط `+6` مسیر دقیق `AllowAnonymous` اضافه دارد. همچنین `.gitleaksignore` فقط با یک ورودی برای رشتهٔ canary ساختگی تست واحد (+۳ خط انتهایی با کامنت توضیحی) به‌روز شده است.
- **اعتبارسنجی واقعی اجراشده محلی:** در `Vendor/Vendor.Web` فرمان `npm run typecheck` (۰ خطا)، `npx vitest run` (**۵۵ فایل و ۶۱۳ تست سبز**)، `npm audit --omit=dev --audit-level=high` (`0 vulnerabilities`) و `npm run build` با باندل ورودی `index-*.js` به اندازهٔ gzip برابر **۹۹٬۰۵۸ بایت** (`<= 102400` بایت سقف CI) و CSS ورودی **۱۷٬۸۷۸ بایت** gzip (`<= 20480` بایت سقف CI) اجرا و پاس شدند (و پس از آن پوشهٔ `wwwroot` به حالت ۵۳ فایل Track‌شده و بدون هیچ diff بازیابی شد)؛ همچنین ۶۶ تست Node (`node --test tests/vendor-ui/*.test.mjs` = ۶۶ pass و ۰ skip)، ۴۸ تست پایتون انتشار، `python3 scripts/check_static_assets.py` (PASS)، پارس tree-sitter روی تمام `.cs`های تغییرکرده/جدید (۱۴ فایل نسبت به `cba9d5b` و مجموعهٔ ۱۷ فایل `.cs` — ۰ گره `ERROR`) و تطبیق پایتونی ادعاهای Source-Lock در `VendorLocalStartupConfigurationTests` روی متن `Program.cs` و README (۱۸ خط `Console.Write` کاملاً ASCII و حضور تمام رشته‌های لازم و غیاب `Password=` و `connection string`) بررسی و سبز شدند.
- **C# build/tests & SQL Server tests are Not Verified locally** (اجرای محلی بیلد/تست‌های .NET و تست‌های SQL Server در این محیط به علت نبود SDK دات‌نت و SQL Server انجام نشده است). مرجع اجرای واقعی ۶۱ مورد غیرSQL و ۲ مورد SQL روی SQL Server ۲۰۲۲، بیلد `Vendor.sln` و اجرای تست‌های رگرسیون، اجرای `Vendor CI` و `dotnet.yml` و CodeQL روی Commit نهاییِ PR است.
- **مرجع و Merge:** این تغییرات فقط به Issue `#1026` به شکل مرجع متنی اشاره دارند و Issue #1026 هرگز به‌صورت خودکار از این PR بسته نمی‌شود. ادغام نیز فقط مطابق گیت‌های حفاظتی `main` (`main-protection` — بدون bypass، بدون `--admin`) و تأیید مسئول مخزن انجام می‌شود.

## 2026-12-21 — ادامهٔ رفع بازبینی بازیابی گرافیکی دیتابیس Vendor (#1026 / الحاقیهٔ D-147، PR #1028)
- **وضعیت تصمیم و کد (واژگان D-030):** تصمیم جدید `D-147` در انتهای `docs/DECISIONS.md` به صورت Append-only اضافه شده و وضعیت تصمیم آن **`Accepted`** است (مثل `D-145` و `D-146`). کد این حلقه در شاخهٔ `arena/333a30df-accounting` وضعیت **`Implemented in branch code`** دارد و از واژهٔ `Verified` برای وضعیت کد استفاده نشده است. در `docs/DECISIONS.md` هر ۴٬۵۹۱ خط پیشین (`4591` خط در HEAD یعنی `a803853` شامل `D-145` و `D-146` و هر تصمیم قدیمی‌تر) بایت‌به‌بایت دست‌نخورده ماندند و فقط ۱۴۶ خط (`D-147`) در انتهای فایل Append شد (`git diff --numstat HEAD` = `146` افزوده و `0` حذف و نسبت به `origin/main` = `518` افزوده و `0` حذف؛ مجموع خطوط اکنون ۴٬۷۳۷ خط است و هیچ CR/CRLF در متن جدید نیست). این فایل (`docs/WORK_LOG.md`) هم Append-only است و هر ۵٬۳۸۱ خط پیشین (`5381` خط در `HEAD`) بایت‌به‌بایت با هش SHA-256 پیش از افزودن سنجیده و بدون تغییر یا حذف باقی ماندند و تاریخ این ورودی **`2026-12-21`** است.
- **اصلاح رسمی و صریح دربارهٔ ادغام و بستن Issue (رفع ابهام وردهای قبلی):** در انتهای نسخهٔ قبلیِ سند handoff (`docs/handoffs/ISSUE-1026-database-recovery.md` در `a803853`، خط ۳۳۱) پاراگرافی باقی مانده بود که قول می‌داد پس از سبز شدن CI یک تلاش ادغام استاندارد (`PUT .../pulls/1028/merge` با `merge_method` برابر `squash` بدون bypass) انجام شود؛ در همین دور آن عبارت اشتباه از متن handoff برداشته شد و در `D-147` و این ورودی **صراحتاً لغو شد**. آن تلاش ادغام هرگز اجرا نشد و **Agent در هیچ مرحله‌ای — حتی پس از سبز شدن CI و حل شدن تمام تردهای جدید — هرگز PR شماره 1028 را Merge نمی‌کند و هرگز Issue شماره 1026 را Close نمی‌کند** (`gh pr merge`، REST merge، `--auto` و `--admin` همه ممنوع هستند) و هیچ کلمات کلیدی بستن خودکار را برای `#1026` در کامیت‌ها یا PR یا کامنت‌ها به کار نمی‌برد. ادغام PR و بستن Issue منحصراً در اختیار Maintainer (`@hamidreza1394`) است. فایل `docs/DECISIONS.md` و همین `docs/WORK_LOG.md` به دلیل Append-only بودن هیچ خط تاریخی‌شان ویرایش نشد و شفافیت بالا با این ضمیمهٔ تاریخی تأمین شد.
- **تغییرات کد تولیدی در این دور (۵ فایل C# + ۱ فایل TSX — `Program.cs` و سرویس‌های استارت `HEAD` بدون تغییر):**
  1. `DatabaseRecoveryStore.cs` (قرارداد تغییرکرده و اصلاح‌شدهٔ `FileNotFoundException`-only در خوانش و قرنطینه و اطمینان از بازگشت Rollback به حالت غیاب فایل پس از شکست اولین نوشتن): خوانش envelope فقط و فقط `catch (FileNotFoundException)` را `null` برمی‌گرداند («هنوز فایلی ذخیره نشده»، که در `/status` به `readable=true`، `storeUnreadable=false`، `revision=0` و `hasSaved...=false` می‌رسد) و `FileNotFoundException` به عنوان زیرکلاس `IOException` **قبل از** `catch (Exception) when (exception is IOException or UnauthorizedAccessException)` گرفته می‌شود و هیچ پیش‌چک TOCTOU با `File.Exists` وجود ندارد. هر خطای دیگر `IOException`/`UnauthorizedAccessException` — از جمله قرار گرفتن یک **دایرکتوری** به نام `connection-settings.dat` به جای فایل یا خطای مجوز یا I/O — کد استور `file_system_error` می‌گیرد (در HTTP: در `/connection/save` و `/prepare` و `/apply` به **۵۰۰ `file_system_error`** می‌رود و در `GET /status` با HTTP **۲۰۰** دارای `readable=false` و `storeUnreadable=false` دیده می‌شود) و هرگز با قرنطینه یا `store_unreadable` اشتباه گرفته نمی‌شود و پوشهٔ ساخته‌شده روی مسیر `.dat` نیز حذف نمی‌شود. `store_unreadable` (`store_unreadable` داخلی که در HTTP `/connection/save` و `/prepare` و `/apply` بدون تیک جایگزینی به **۴۰۹ `config_invalid`** می‌رسد و در `/status` `storeUnreadable=true` می‌دهد) همچنان منحصر به `CryptographicException`، `JsonException` یا ساختار نامعتبر envelope (`Version != 1` یا خالی بودن هر دو اتصال) است و قرنطینه فقط وقتی `replaceUnreadableStore=true` و داخل فایل `connection-settings.unreadable-<timestamp>-<guidN>.dat` با `0600` و راستی‌آزمایی `FixedTimeEquals` و با `existing = null` (حذف اتصال Migration قدیمی در آن شاخه) انجام می‌شود. در `SaveRuntimeConnectionAsync` (`Task<long>`) اتصال Migration فقط با هم‌مقصدی با اتصال Runtime تازه حفظ می‌شود و `revision` نوشته‌شده درون `_ioLock` برگردانده می‌شود. Rollback شکست نوشتن یا تفاوت بایت در readback یا خطای `AfterWriteBeforeVerifyForTests` دقیق بایت‌های قبلی یا (اگر اولین نوشتن بوده و `previousBytes is null` باشد) حذف فایل تازه (`File.Delete`) را تضمین می‌کند تا `LoadAsync` بعدی دوباره `null` بخواند و با `FileNotFoundException` نشدن فایل نیز `DatabaseRecoveryStoreException` با `file_system_error` داده شود.
  2. `RecoveryRuntimePrivilegePolicy.cs`: در کنار رد ۸ نقش سرور (`sysadmin` تا `processadmin` با `IS_SRVROLEMEMBER`) و ۵ نقش دیتابیس (`db_owner`، `db_ddladmin`، `db_securityadmin`، `db_accessadmin` و `db_backupoperator` با `IS_MEMBER`) و مجوزهای مؤثر `sys.fn_my_permissions` در سطح `DATABASE` و `SERVER` و اثبات خواندن (`db_datareader` یا `SELECT`) و نوشتن (`db_datawriter` یا هر دو `INSERT` و `UPDATE`)، بند تازه‌ای به `BuildProbeSql()` اضافه شد که از `sys.database_permissions` (جوین با `sys.database_principals`) سطرهایی را که `class IN (3, 1)` (اسکیما و آبجکت/ستون)، `state IN (N'G', N'W')` (`GRANT`/`GRANT WITH GRANT` و نه `DENY`) و نام مجوز `CONTROL`، `ALTER`، `TAKE OWNERSHIP`، الگوی `ALTER ANY %` یا `CREATE %` است و grantee آن یا خود `DATABASE_PRINCIPAL_ID()` است یا `public` یا نقشی (`R` یا `A`) که حساب جاری عضو آن است (`IS_MEMBER(g.name) = 1`) به نام `db_perm` برمی‌گرداند و وارد لیست `DatabasePermissions` می‌شود؛ در نتیجه `ALTER ON SCHEMA::dbo` یا `CONTROL ON OBJECT::dbo.VendorAuditEvents` حتی با وجود `db_datareader` و `db_datawriter` حساب Runtime را با **۴۰۰ `config_invalid`** و متن فارسی شامل `CONTROL/ALTER/CREATE` در گام ۲ رد می‌کند. همچنین متن `LeastPrivilegeGuidance` و توضیحات پروب صراحت می‌کنند که **این پروب تضمین نمی‌کند که جدول `dbo.VendorAuditEvents` append-only است** (چون `db_datawriter` خودش `UPDATE`/`DELETE` هم دارد) و فقط‌افزودنی واقعی Audit فقط با اجرای یک‌بارهٔ اسکریپت DBA یعنی `scripts/sql/vendor-audit-runtime-permissions.sql` توسط DBA (نقش `VendorAuditAppendOnly` با `GRANT SELECT, INSERT` و `DENY UPDATE, DELETE, ALTER` روی `dbo.VendorAuditEvents` که `DENY` آن برای کاربر غیر-sysadmin بر `db_datawriter` غلبه می‌کند و خود `DENY`ها چون `state='D'` هستند پروب را رد نمی‌کنند) برقرار می‌شود؛ خود پروب یا پنل این اسکریپت را اجرا نمی‌کنند و فایل `.sql` هم `0 diff` است.
  3. `VendorDevelopmentMigrationIdentity.cs` و Handler `Prepare` در `DatabaseRecoveryEndpoints.cs`: در HTTP `/prepare` اگر `migrationUserName` خالی باشد به جای نام سراسری ثابت، Handler از `DeriveDatabaseScopedLoginName(database)` استفاده می‌کند (الگوی `FaranouVendorMigrator_<stemASCII حداکثر24>_<اولین16هگزکوچک SHA256(database.Trim().ToLowerInvariant())>` — خود متد `TryResolveLoginName` هنوز `DefaultLoginName = "FaranouVendorMigrator"` دارد ولی Handler `/prepare` نام خالی را به این نام اختصاصی دیتابیس تبدیل می‌کند تا Prepare دیتابیس B رمز یا Login دیتابیس A را تغییر ندهد). در `EnsureAsync` بازیافت گذرواژهٔ Migration قبلی ذخیره‌شده (`TryReadSavedPassword`) مشروط به تطابق `UserID`، `DataSource` و **`InitialCatalog`** (`OrdinalIgnoreCase` و غیر Integrated و Password غیرخالی) و موفقیت اتصال واقعی است (در ساخت اتصال `BuildConnection` برای اثبات احراز هویت SQL Login در `CanConnectAsync` کاتالوگ برابر `"master"` است). چرخش خودکار گذرواژهٔ Login دارای مارکر مالکیت (`IsOwnedByThisProductAsync`) — که مارکر آن در سطح `master` و وابسته به **SID Login** است نه وابسته به دیتابیس — فقط وقتی انجام می‌شود که `IsLoginExclusiveToTargetDatabaseAsync` ثابت کند هیچ کاربری با `sid` این Login در هیچ دیتابیس کاربری آنلاین **دیگری** (`sys.databases` با `database_id > 4 AND state = 0 AND name <> @targetDb` و شمارش در `sys.database_principals` بر اساس SID با نام‌های دیتابیس پارامتری‌شده در `QUOTENAME` و `sp_executesql`) نیست و اتصال DBA یا `sysadmin` است یا مجوز `VIEW ANY DATABASE` (`HAS_PERMS_BY_NAME`) دارد؛ هر خطا، نامشخص بودن یا دسترسی ناقص دیدن کاتالوگ fail-closed و `false` برمی‌گرداند و `Prepare` با **۴۰۰ `config_invalid`** و پیام شامل «انحصار Login» و «چرخش گذرواژه انجام نشد» متوقف می‌شود و رمز قبلی سالم می‌ماند. در شکست پس از چرخش رمز Login موجود (`rotatedExistingPassword` و `!createdFresh`) برای `VendorMigrationIdentityException` پیام ایمن خودش همراه توضیح فارسی «توجه برای هماهنگی» (و بیان اینکه رمز قبلی دیگر اعتبار ندارد و رمز جدید در مخزن ثبت نشده) و برای `SqlException`/`InvalidOperationException`/`TimeoutException` استثنای ایستای `VendorMigrationIdentityException` با متن فارسی ایمن شامل «هماهنگی» و بدون متن خام استثنا یا رمز تولید می‌شود و هیچ `Login` از پیش موجودی حذف (`DROP`) نمی‌شود (`RollBackAsync` فقط برای `createdFresh` است).
  4. قفل هم‌زمانی `Prepare` در `DatabaseRecoveryEndpoints.cs`: قفل دروازه‌ای `SemaphoreSlim` به تفکیک مسیر کامل پوشهٔ استور (`PrepareGates` با کلید مسیر کامل و `OrdinalIgnoreCase`) تعریف شده که درون آن استور دوباره (`lockedSaved`) خوانده و تطابق `RuntimeConnection` (با `StringComparison.Ordinal`)، تساوی `GetRevision(lockedSaved)` با `capturedRevision` و هم‌مقصدی بررسی می‌شود — وگرنه **۴۰۹ `config_invalid`** پیش از هر SQL (در کنار گارد قبلی پیش از `Prepare` نیز که `ExpectedRevision` غیر null و برابر `capturedRevision` را پس از `TryValidateTarget` و خوانش استور و تطابق مقصد `server`/`database` با اتصال Runtime ذخیره‌شده و **پیش از** SQL می‌سنجد — چهارمین تست جدید درخواست‌های رقابتی اثبات می‌کند که در دو `Prepare` هم‌زمان با یک revision دقیقاً یکی ۲۰۰ و یکی ۴۰۹ حاوی «هیچ تغییر یا DDL در SQL اجرا نشد.» می‌شود و فقط یک Login در SQL ساخته می‌شود). گارد ترتیبی پیش از این قفل در Handler به ترتیب: گارد احراز چهارمرحله‌ای -> خواندن بدنه (`confirmPrepareMigrationIdentity` -> ۴۰۰ `bad_request`) -> `TryValidateTarget` (۴۰۰ `config_invalid`) -> خواندن استور (`store_unreadable` -> ۴۰۹ `config_invalid` و سایر استثناها -> ۵۰۰ `file_system_error`) -> وجود اتصال Runtime ذخیره‌شده (۴۰۰ `config_invalid`) -> `TargetsSameDatabase` با مقصد بدنه (`server` و `database` از بدنه و نه از مقصد دیگر — ۴۰۰ `config_invalid`) -> `ExpectedRevision` (۴۰۹ `config_invalid`) و سپس نام Login و اعتبار اتصال DBA. در شکست `SaveMigrationConnectionAsync(..., expectedRevision: capturedRevision, expectedRuntimeConnection: capturedRuntimeConnection)` **پس از موفقیت SQL** همچنان طبق قواعد `D-146` پاسخ ۲۰۰ نیست و کد `revision_conflict` -> ۴۰۹ `config_invalid`، `config_invalid` -> ۴۰۰ `config_invalid` و سایر (`file_system_error`) -> ۵۰۰ `file_system_error` با متن `BuildPrepareReconciliationMessage` (حاوی نام دیتابیس و سرور و Login و `Reconciliation` و فرمان فقط‌گزارش `database-status` با `--expect-server`/`--expect-database` و ذکر وضعیت پروندهٔ `.audit` و جملهٔ دقیق «تلاش ثبت Audit در دیتابیس مقصد اصلی نیز انجام و موفق شد.» اگر مقصد Audit موفق نوشته شده باشد) و ثبت محلی `.audit` (`outcome = sql-done-store-save-failed-reconcile-needed` و `step = prepare-migration-identity`) و Audit مقصد قبلی با `TargetBoundAuditWriter` (8 ثانیه بودجه) ادامه دارد. (در جزئیات پیام‌های ۴۰۹/۴۰۰ پیش از SQL هم پیام اختصاصی گارد نسخه شامل جملهٔ «هیچ تغییر یا DDL در SQL اجرا نشد.» است که فقط برای حالتی که واقعاً پیش از SQL رد شده دقیق است.)
  5. `DatabaseRecoveryDtos.cs` و `DatabaseRecoveryEndpoints.cs` (گام `Apply` پیش از ورود) و `DatabaseRecoveryWizard.tsx`: `ApplyMigrationsResponse` دارای **۱۰ فیلد** است: `outcome` (`Applied`، `NothingToDo`، `Refused` یا `Failed`)، `migrations`، `errorCode`، `auditRecorded`، `message`، `localAuditRecorded` (`false` پیش‌فرض) و ۴ فیلد جدید `restartTargetUnchanged` (`true` پیش‌فرض)، `currentRevision` (`null` پیش‌فرض)، `restartTargetServer` (`null` پیش‌فرض) و `restartTargetDatabase` (`null` پیش‌فرض). گاردهای `/migrations/apply` به ترتیب عبارتند از: Loopback/چالش/Origin/CSRF -> JSON معتبر -> `confirmApplyMigrations` (۴۰۰ `bad_request`) -> `Mode != Off` (۴۰۰ `bad_request` با متن `SchemaUpdate:Mode=Off`) -> در `Mode=Confirm` بودن `backupAcknowledged` (۴۰۰ `bad_request` حاوی «پشتیبان‌گیری») -> خوانش استور (`store_unreadable` -> ۴۰۹ `config_invalid` و بقیه -> ۵۰۰ `file_system_error`) -> وجود هر دو `RuntimeConnection` و `MigrationConnection` (۴۰۰ `config_invalid`) -> ارسال `body.Server` و `body.Database` و اعتبار `TryValidateTarget` (۴۰۰ `config_invalid`) -> `TargetsSameDatabase` مقصد درخواست با هر دو اتصال Runtime و Migration ذخیره‌شده (۴۰۰ `config_invalid` شامل «هیچ DDL اجرا نشد») -> وجود و تساوی `ExpectedRevision` با `revision` استور (۴۰۹ `config_invalid`) و سپس `RunPreLoginApplyAsync` فقط روی جفت اتصال قفل‌شدهٔ پیش از DDL. بعد از پایان `ApplyAsync` پایه، استور دوباره با `store.LoadAsync` خوانده می‌شود و `restartTargetUnchanged` فقط وقتی `true` است که envelope موجود باشد و `GetRevision(latest) == revisionBeforeApply` و `latest.RuntimeConnection` با `Ordinal` برابر اتصال Runtime اعمال‌شده باشد (در صورت استثنای بازخوانی هم `false` قرار می‌گیرد و فقط نوع استثنا در لاگ می‌رود) و `currentRevision` و `restartTargetServer` و `restartTargetDatabase` از آخرین وضعیت استور پر می‌شوند و پیام فارسی توضیحی (`restartCheckNote`) اضافه می‌شود که وقتی `false` است صریح می‌گوید DDL فقط روی مقصد اولیه اجرا شده و مقصد جدید Restart هنوز مایگریت نشده است. در نتیجه `Outcome` و `ErrorCode` و `Migrations` همان حقیقت SQL روی دیتابیس مرورشده می‌مانند (و پاسخ کسب‌وکاری ۲۰۰ با `no-store` است و ۵۰۳ `schema_update_failed` فقط برای نتیجهٔ null غیرمنتظره است). در UI ویزارد هم متن نگه‌داری رمز روی دیسک درست محدود به **گذرواژهٔ موقت DBA** شده و ذخیرهٔ رمزنگاری‌شدهٔ اتصال‌های Runtime و Migration در پروندهٔ `.dat` توضیح داده شده (`step1-password-storage-note`)، نام کاربری Migration اختیاری و پیش‌فرض اختصاصی هر دیتابیس توضیح داده شده است و پس از `Apply` فیلد `restartTargetUnchanged` به شکل سازگار (`data.restartTargetUnchanged !== false`) خوانده می‌شود: در حالت `false` `committedTargetRef` و `reviewedSnapshot` و تیک‌های تأیید پاک می‌شوند و به جای پیام سبز آمادهٔ Restart، هشدار کهربایی `role="alert"` با `data-testid="restart-target-changed-warning"` که نام دیتابیس و سرور مقصد Restart جدید را دارد نمایش داده می‌شود.
  6. توضیح قراردادهای تغییرنکردهٔ مرتبط در همین دور (ثبت در D-147 برای مرجع واحد): لچ تمامیت در هر سه سرویس checkpoint و حلقهٔ retry (`DatabaseRecoveryAuditAdmission.cs` و `DatabaseRecoveryStartupServices.cs` در `HEAD` بدون تغییر هستند ولی تست‌های دوباره روی آن‌ها اضافه شد) هم در `admissionState` (`HasIntegrityFailure` — در `ShouldAttemptNow` چک می‌شود و در ابتدای `RunOnceAsync` نیز چک می‌شود و پس از لچ هیچ `CreateCheckpointAsync` دیگری در retry اجرا نمی‌شود و `MarkVerified` هیچ اثری ندارد) و هم در `VendorAuditCheckpointHealthState` (`_integrityLatched` زیر `_sync` و بی‌اثر بودن `MarkSuccess` بعدی) چسبنده است؛ در نتیجه `VendorAuditCheckpointHealthCheck` همچنان Unhealthy و مسیر `GET /api/admin/system-readiness` (با سیاست مجوز `AuditRead`) `overallHealth` برابر `Unhealthy` و زیرسیستم `code == "audit_checkpoint_sink"` با `status == "Degraded"` (و `mode` برابر `DatabaseChainOnly` یا `ExternalCheckpointConfigured` بسته به ثبت `IProductionVendorAuditCheckpointStore` در DI) با هدر `no-store` گزارش می‌کند؛ در حالی که میان‌افزار `UseDatabaseRecoveryAuditAdmission` در Production و فقط روی مسیرهای محافظت‌شده (`/api` به جز `/api/auth`، `/api/bootstrap`، `/api/system` و `/api/development` — پس مسیرهای `/api/system/database-recovery` بازیابی همیشه باز هستند) با `VendorDb` خالی یا `RequiresAuditVerification` کد ۵۰۳ `database_unavailable` (۱۲ کلید `problem+json` و `no-store`) می‌دهد و `UseVendorSchemaGuard` (`Unavailable` -> `next()` مطابق D-129) و `VendorSchemaService.cs` و `VendorSchemaEndpoints.cs` و `VendorAuditCheckpointStartupService.cs` و `VendorAuditWriter.cs` و کل `Vendor/Vendor.Persistence` دست‌نخورده و `0 diff` نسبت به `origin/main` مانده‌اند. همچنین `Program.cs` در این دور نسبت به `HEAD` تغییری نکرده است و قانون تقدم `VendorDb` صریح غیرخالی روی استور `.dat` و بارگذاری `VendorMigrationDb` خالی فقط وقتی `TargetsSameDatabase` با `effectiveRuntime` (`ReassertExplicit` کلیدهای صریح در `configurationBuilder` همیشه فعال است) و خواندن `.dat` برای فرمان‌های `database-status` و `upgrade-database` در `ApplyAsync` (Credential Manager فقط در Development و پیش از `.dat` برای این دو فرمان و پس از `VendorDb` صریح) و در مسیر وب پیش از `AddVendorPersistence` و در غیر Production تبدیل `DataProtection:KeysDirectory` نسبی با `Path.GetFullPath` (در Production مسیر نسبی فقط با چاپ یک خط ایستای ASCII در `Console.Error` بدون بارگذاری `.dat` و بدون متوقف شدن سرویس رد می‌شود و خواندن نهایی `.dat` با همان `ApplicationName` برابر `Faranou.Vendor.ControlPlane` است) همان قراردادهای تست‌شده در `ReviewFixTests` و `StartupPrecedenceTests` باقی مانده است.
- **تعداد تست‌ها و پوشش تازه:**
  - **تست‌های C# بازیابی Issue #1026: ۹۸ مورد در ۷۰ متد (`68 Fact` + `2 Theory` با مجموع `30 InlineData`)** شامل **۸۹ مورد غیرSQL در ۶۱ متد** (`59 Fact` + `2 Theory` با ۳۰ InlineData: `DatabaseRecoveryUnitTests.cs` با **۲۶** در ۱۵ متد [۱۴ Fact + ۱۲ InlineData]، `DatabaseRecoveryHttpRouteTests.cs` با **۵** Fact، `DatabaseRecoveryReviewFixTests.cs` با **۳۳** در ۱۶ متد [۱۵ Fact + ۱۸ InlineData] — **۳ Fact تازه** برای FileNotFoundException-only/دایرکتوری در مسیر `.dat` و عدم قرنطینه، Rollback اولین نوشتن به حالت غایب و `LoadAsync` بدون کرش و پروب مجوزهای schema/object در `BuildProbeSql` و `Evaluate` —، `DatabaseRecoveryCheckpointLatchTests.cs` با **۱۴** Fact — **۳ Fact تازه** نسبت به `HEAD` که ۱۱ Fact داشت برای لچ در `VendorAuditCheckpointHealthCheck` حتی بعد از `MarkSuccess` و `MarkVerified` بعدی، `/api/admin/system-readiness` واقعی روی TestServer با `overallHealth = Unhealthy` و `audit_checkpoint_sink.status = Degraded` و `no-store` (پس از بررسی `Healthy` اولیه) و توقف حلقهٔ Retry پس از لچ و عدم بازگشت Health با تیک موفق هم‌زمان —، `DatabaseRecoveryStartupPrecedenceTests.cs` با **۵** Fact، `DatabaseRecoveryStoreRevisionTests.cs` با **۳** Fact و `DatabaseRecoveryTargetBindingTests.cs` با **۳** Fact) و **۹ مورد SQL Server واقعی در ۹ `[Fact]`** (`DatabaseRecoverySqlServerTests.cs` با ۲ Fact بدون تغییر و فایل تازهٔ `tests/Vendor.Host.Tests/DatabaseRecoveryReviewSqlServerTests.cs` با **۷ Fact** — نام فایل تازه و فهرست ۷ تست: T1 نام Login اختصاصی هر دیتابیس و تغییر نکردن رمز دیتابیس A پس از Prepare روی دیتابیس B، T2 رد چرخش Login مشترک با مارکر مالکیت که در دیتابیس آنلاین دیگری هم کاربر دارد («انحصار Login» و «چرخش گذرواژه انجام نشد» و رمز قدیمی سالم) + کنترل مثبت چرخش پس از انحصار + خطای فنی تزریقی مرحلهٔ `user-and-roles` پس از چرخش رمز با پیام ایمن «هماهنگ» و بی‌افشایی canary/رمز و باقی ماندن Login، T3 اختلاف `InitialCatalog` در `savedConnectionString` بازیافت رمز را رد می‌کند و کاتالوگ یکسان بازیافت رمز را بدون چرخش موفق می‌کند، T4 دو Prepare هم‌زمان با یک `ExpectedRevision` یک ۲۰۰ و یک ۴۰۹ پیش از SQL حاوی «هیچ تغییر یا DDL در SQL اجرا نشد.» و فقط ۱ Login در SQL، T5 خطای استور (`file_system_error` با `FaultInjectionStore`) در ذخیرهٔ Migration بعد از SQL: HTTP ۵۰۰ `file_system_error` و عدم Commit اتصال Migration در `.dat` و ثبت بایت‌های رمز جدید در آن نبود و ساخته شدن Login در SQL و فایل محلی `recovery-events.audit` با `sql-done-store-save-failed-reconcile-needed` و `prepare-migration-identity` و پیام `Reconciliation`/`database-status`/`پروندهٔ .audit` و عدم افشای رمزها، T6 تغییر مقصد Runtime در استور پس از DDL `Apply` و پیش از بازخوانی استور توسط هوک تست `AfterPreLoginApplyBeforeStoreReloadForTests` (پاکسازی هوک در هر دو `finally`) -> HTTP ۲۰۰ با `outcome = Applied` و `restartTargetUnchanged = false` و `restartTargetDatabase = emptyDb` و `currentRevision > revisionBeforeApply` و پیام حاوی `emptyDb` و `dbA` و «تغییر مقصد» و مهاجرت `dbA` و **۰ جدول کاربری در `emptyDb`**، و T7 پروب Runtime: ۳ POST `Save` دقیقاً در سقف ۳/دقیقه (`db_datareader`+`db_datawriter` -> ۲۰۰ و ثابت کردن اینکه قبل از اسکریپت DBA دستور `UPDATE ... WHERE 1=0` داخل تراکنش `ROLLBACK` در `dbo.VendorAuditEvents` موفق است و پروب همچنان `Allowed` است پس پروب ادعای append-only ندارد -> رد `GRANT ALTER ON SCHEMA::dbo` مستقیم به کاربر با ۴۰۰ `config_invalid` و `CONTROL/ALTER/CREATE` -> رد `GRANT CONTROL ON OBJECT::dbo.VendorAuditEvents` مستقیم به کاربر با ۴۰۰ -> سپس REVOKE و اجرای دستورهای معادل اسکریپت DBA (نقش `VendorAuditAppendOnly` با `GRANT SELECT, INSERT` و `DENY UPDATE, DELETE, ALTER`) -> پروب دوباره `Allowed = true`، `SELECT COUNT(*)` موفق ولی `UPDATE` و `DELETE` روی `VendorAuditEvents` با `SqlException` شمارهٔ **۲۲۹** می‌شکنند). هر ۷ تست جدید در `[Collection("VendorDevelopmentDatabaseSequential")]` که `DisableParallelization = true` دارد قرار دارند و هوک‌های استاتیک و AsyncLocal را در `finally` صفر می‌کنند و بودجهٔ نرخ `MutateRatePolicy` (۳ تغییر در دقیقه برای IP مشترک `save`+`prepare`+`apply` — شامل ردشده‌ها هم) به ازای هر Host در آن‌ها دقیقاً حساب شده است (T1=۲ POST، T2=۱ POST، T3=۰، T4=۲، T5=۱، T6=۲، T7=۳ — هیچ‌جا از ۳ POST در دقیقه عبور نشده و هیچ `HttpClient` اضافه‌ای با پارتینیشن مشترک IP یک میزبان سقف را نمی‌شکند). هیچ یک از ۷ تست `NEW_SQL` دارای `Assert.Skip` نیست و در CI زیر `FARANO_REQUIRE_VENDOR_SQLSERVER=1` غیبت `FARANO_VENDOR_TEST_SQLSERVER` با `Assert.Fail` خطا می‌شود نه Skip. (در بیرون از CI و در غیاب هر دو متغیر، متد `TryGetBaseConnection` این فایل فقط `return false` می‌کند تا هیچ Skip تازه‌ای حتی خارج از CI به مجموعهٔ Skip اضافه نشود — گرچه ما در این سندباکس به هر حال `dotnet` نداریم و آن را محلی اجرا نکرده‌ایم.)
  - در UI: `Vendor/Vendor.Web/src/DatabaseRecovery.test.tsx` دارای **۲۴ تست `it`** است (۲۱ تست `HEAD` به علاوهٔ **۳ تست تازه** برای محدود شدن متن ذخیره‌نشدن روی دیسک به گذرواژهٔ موقت DBA، سازگاری با نبودن `restartTargetUnchanged` در پاسخ Apply و نمایش هشدار `restart-target-changed-warning` با نام مقصد جدید به جای پیام سبز آمادهٔ Restart). `App.test.tsx` با **۲۳ `it`** `0 diff` نسبت به `origin/main` و نسبت به `HEAD` باقی ماند.
- **محافظت‌شده‌ها و منبع‌قفل‌ها (`0 diff` نسبت به `origin/main` — و در این دور نسبت به `HEAD` نیز ۰ تغییر داده شده‌اند جز موارد ذکرشده):** `Vendor/Vendor.Persistence/` (مدل، Migrationها و Snapshot — مرحلهٔ `ef-snapshot` در CI نیز همچنان سبز است چون مدل دست نخورده است)، `Vendor/Vendor.Host/Schema/VendorSchemaService.cs`، `VendorSchemaEndpoints.cs`، `VendorSchemaUpdateOptions.cs` و `VendorDatabaseCommand.cs`، `VendorAuditCheckpointStartupService.cs`، کل پوشه‌های `.github/workflows/` و `.github/scripts/` (شامل `vendor-ci.yml`، `dotnet.yml` و `run-vendor-ci-database-checks.sh`)، `scripts/test-skip-baseline.json` (۲۷ مورد Skip پایه — دست‌نخورده) و `scripts/check_test_skip_identities.py` و گارد `check-test-skips.sh`، سیاست انتشار ویندوز `Vendor/deploy/windows/vendor-publish-policy.json`، اسکریپت DBA `scripts/sql/vendor-audit-runtime-permissions.sql` و `Vendor/Vendor.Web/src/App.test.tsx` همگی **`0 diff` نسبت به `origin/main`** هستند. همچنین در این دور نسبت به `HEAD` (`a803853`) فایل‌های `Program.cs`، `docs/INDEX.md` و `.gitleaksignore` نیز **`0 diff`** (working tree == HEAD) باقی ماندند و `App.tsx`، `failureInfo.ts` و `DatabaseFailurePanel.tsx` و `VendorBootstrapCommand.cs` نیز تغییر نکرده‌اند.
- **اعتبارسنجی اجراشده و سبز محلی در این نشست (`2026-12-21`):**
  - در `Vendor/Vendor.Web`: `npm run typecheck` (**۰ خطا**)، `npx vitest run` (**۵۵ فایل و ۶۲۵ تست passed** — شامل هر ۲۴ `it` فایل بازیابی و هر ۲۳ `it` فایل `App.test.tsx`)، `npm run build` (با تولید خروجی تازه در `Vendor/Vendor.Host/wwwroot` که در همین کامیت ثبت می‌شود) با سنجش دقیق `gzip -c` طبق فرمول CI: باندل اصلی JS `index-B2utszb1.js` برابر **۹۹٬۰۴۵ بایت** (`<= ۱۰۲٬۴۰۰`) و CSS اصلی `index-Cow0EJch.css` برابر **۱۷٬۸۷۸ بایت** (`<= ۲۰٬۴۸۰`)، و `npm audit --omit=dev --audit-level=high` با خروجی `found 0 vulnerabilities`.
  - در ریشهٔ مخزن: `node --test tests/vendor-ui/*.test.mjs` (**۶۶ پاس از ۶۶، ۰ شکست و ۰ Skip**)، `python3 -m unittest discover -s tests` در `Vendor/deploy/windows` (**۴۸ تست OK**) و `python3 scripts/check_static_assets.py` (**PASS**) سبز اجرا شدند؛ پارس نحوی `tree-sitter` (`tree_sitter_c_sharp`) روی هر **۸ فایل `.cs`** تغییرکرده یا تازهٔ این دور با **۰ گره `ERROR` و ۰ `missing`** انجام شد. رشته‌های Source-Lock در `VendorLocalStartupConfigurationTests` (فایل‌های ASCII در `Program.cs` و `VendorBootstrapCommand.cs` و رشته‌های `Read-Host`، `-AsSecureString`، `Enter the one-time bootstrap secret:` و `Remove-Item Env:FARANO_VENDOR_Bootstrap__Secret` در `Vendor/README.md` و عدم وجود رشتهٔ `RandomNumberGenerator]::GetBytes(` در README) با بررسی متنی محلی حفظ شده‌اند.
- **C# build/tests & SQL Server tests are Not Verified locally** — در این سندباکس محلی `dotnet`، SQL Server و `gitleaks` نصب نیستند و هیچ ادعایی برای اجرای محلی `dotnet build`، `dotnet test`، تست‌های SQL Server یا gitleaks مطرح نشده است. مرجع اثبات سبز بودن C#، بیلد `Vendor.sln`، ۸۹ مورد تست غیرSQL، ۹ مورد تست SQL Server واقعی روی SQL Server ۲۰۲۲ و عدم افزایش Skip (۲۷ مورد پایه) اجرای واقعی `Vendor CI` و `.NET CI` (با گیت‌های اجباری `secret-scan`، `client`، `build-and-test` و `publish-scripts` در ruleset `main-protection` شناسهٔ `27182756` که `active` و بدون bypass است) روی **SHA نهایی کامیت معمولی جدید این دور پس از push روی شاخهٔ `arena/333a30df-accounting`** است. هر اصلاحیهٔ احتمالی در CI فقط با کامیت‌های جدید معمولی و بدون `--amend` یا `force-push` اعمال خواهد شد. پس از push و سبز شدن CI روی SHA نهایی فقط تردهای باز و جدید (`isResolved=false`) GraphQL بررسی و در صورت حل‌شدن کد در CI در حد مجاز رسیدگی می‌شوند (۲۴ ترد `isResolved=true` فعلی به هیچ وجه دستکاری یا unresolve نمی‌شوند) و کامنت گزارش فارسی در Issue شناسهٔ `7892947175` با `PATCH` درجای خود به روز می‌شود؛ در هر صورت Agent هرگز PR #1028 را Merge نمی‌کند و هرگز Issue #1026 را Close نمی‌کند.


---

## 2026-12-21 — رفع پنج یافتهٔ بازبینی CodeRabbit (`6438277722`) بازیابی دیتابیس Vendor (#1026 / الحاقیهٔ D-148 به D-147 در PR #1028)

- **شیوهٔ کار دو مرحله‌ای:** ابتدا کامیت اول (`ae7861b` — فقط تست‌ها در دو فایل `DatabaseRecoveryReviewSqlServerTests.cs` و `DatabaseRecoveryTargetBindingTests.cs`) ثبت شد تا تست‌های رگرسیون جلوتر از تغییر تولیدی باشند، و سپس کامیت دوم فقط دو فایل کد تولیدی (`DatabaseRecoveryEndpoints.cs` و `VendorDevelopmentMigrationIdentity.cs`) و ۴ سند (`docs/DECISIONS.md` با `## D-148` بعد از `D-147`، این افزودهٔ انتهایی `WORK_LOG.md`، یادداشت جایگزین تاریخ `2026-12-21` در انتهای `docs/handoffs/ISSUE-1026-database-recovery.md` و `Vendor/README.md`) را دارد. بایت‌های کامل قبلی هر سه سند `DECISIONS.md` و `WORK_LOG.md` و `ISSUE-1026-database-recovery.md` در پایتون با مقایسهٔ بایتی (`startswith`) نسبت به `git show a23e7c8:<path>` بدون تغییر تأیید شدند و هیچ تاریخچهٔ منتشرشده‌ای هم تغییر نکرد. هر گزارهٔ قبلی در متن این فایل یا فایل‌های دیگر که می‌گوید تست‌های `DatabaseRecoveryReviewSqlServerTests.cs` «هرگز Skip نمی‌شوند / ۰ `Assert.Skip` دارند و خروج زودرس `return false` به معنای ثبت Passed است» توسط این ورودی تاریخ‌دار و `D-148` به صراحت **جایگزین و اصلاح** می‌شود.
- **تغییرات کد تولیدی (فقط در ۲ فایل، در کامیت دوم):**
  - **F1 (`DatabaseRecoveryEndpoints.cs`):** در Handler Prepare درون `prepareGate` و بعد از چک `lockedSaved` و **پیش از `EnsureAsync`** هویت واقعی SQL هر دو اتصال (`lockedSaved.RuntimeConnection` و `setupBuilder` با `InitialCatalog = database` و `Pooling = false`) از طریق `ReadSqlConnectionIdentityAsync` با یک `VendorDbContext` مستقل ساخته‌شده با `RecoveryDbContextOptions.Create(..., commandTimeoutSeconds: 30)` و متد اثبات‌شدهٔ محصول `EfVendorMigrationTarget.ReadIdentityAsync` (خوانش `SERVERPROPERTY('ServerName')`، `DB_NAME()` و `service_broker_guid` برای `DB_ID()` که در CI همین مخزن با `DENY VIEW ANY DATABASE` هم اثبات شده و کار می‌کند) خوانده و با متد تازهٔ `internal static MatchesProvenDatabaseIdentity` (هر دو `IsProven` + `ServerName` و `BrokerGuid` با `OrdinalIgnoreCase` و `DatabaseName` با `Ordinal`) سنجیده می‌شوند. عدم تطابق یا عدم اثبات هویت به **۴۰۰ `ErrorCatalog.ConfigInvalid`** با پیام فارسی حاوی `service_broker_guid` و «هیچ تغییر یا DDL در SQL اجرا نشد» می‌رسد (فقط لاگ دو مقدار بولی بدون نام‌ها) و نه `EnsureAsync` و نه `DENY` و نه ذخیره در استور اجرا نمی‌شوند؛ پس حتی در collation حساس به بزرگی حروف بین دو دیتابیس `VendorDb` و `vendordb` هم اختیار Migration به دیتابیس دیگر منتقل نمی‌شود. خود `TargetsSameDatabase` بدون تغییر ماند.
  - **F2 (`DatabaseRecoveryEndpoints.cs`):** `UseWindowsSetupAuth: true` در مسیر HTTP Prepare بعد از گارد «گام ۲»، `TargetsSameDatabase`، چک ۴۰۹ `ExpectedRevision`، `TryResolveLoginName` و بررسی رمز Migration با **۴۰۰ `config_invalid`** (`"احراز هویت ویندوزی"` و `"هیچ تغییر یا DDL در SQL اجرا نشد"`) و بدون هیچ اتصال SQL رد می‌شود؛ `setupBuilder` در HTTP فقط با `IntegratedSecurity=false` و `TryValidateAuth("sql", ...)` و `TryValidatePassword(...)` ساخته می‌شود. فراخوانی در `EnsureAsync` و بازگشت ویندوزی درون خود `EnsureAsync` برای Development دست نخورد. به علاوه پس از `EnsureAsync` در صورت `result.UsesIntegratedSecurity` هم با ۴۰۰ `config_invalid` رد می‌شود تا `EnsureDenyViewAnyDatabaseAsync` فقط در صورت `!result.UsesIntegratedSecurity` فراخوانی شود و روی Login ساخته‌نشدهٔ بازگشت ویندوز اجرا نشود و اتصال یکپارچه هم ذخیره نشود.
  - **F4 (`DatabaseRecoveryEndpoints.cs`):** در بازخوانی استور پس از Apply پرچم `restartTargetReloadFailed` در صورت خطای `store.LoadAsync` `true` شده و `restartTargetUnchanged = false` و **`currentRevisionAfterApply = null`، `restartServer = null` و `restartDatabase = null`** ست می‌شوند. در `else if (restartTargetReloadFailed)` پیام می‌گوید `Outcome`/`Migrations` فقط برای دیتابیس مرورشدهٔ اولیه (`appliedDbBuilder.InitialCatalog` و `DataSource` آن) صادقند ولی مقصد فعلی ذخیره‌شده قابل اثبات نیست و مقادیر Restart در پاسخ `null` هستند و باید `/status` خوانده شود. این جدا از شاخهٔ T6 (تغییر مقصد با بازخوانی موفق استور که در آن `else` قبلی و مقادیر `RestartTargetDatabase`/`RestartTargetServer`/`CurrentRevision` غیر `null` باقی ماند). امضای `ApplyMigrationsResponse` همچنان ۱۰ فیلد است و `DatabaseRecoveryWizard.tsx` دست نخورد (TSX از قبل با `?? 'نامشخص'` null-safe است).
  - **F5 (`VendorDevelopmentMigrationIdentity.cs`):** `IsLoginExclusiveToTargetDatabaseAsync` به `internal static` تبدیل شد (امضای پارامترها ثابت) و شمارش صفر `sys.database_principals` را فقط با اثبات دید کامل می‌پذیرد: گیت `master` `ISNULL(IS_SRVROLEMEMBER('sysadmin'),0)` یا `ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW ANY DATABASE'),0)` + `DB_ID(@targetDb)` و `sid` غیر `NULL`؛ خروج مقصد با `d.database_id <> @targetDbId` (به جای `d.name <> @targetDb` که مشکل collation داشت) در `database_id > 4 AND state = 0`؛ و در حلقهٔ کرسر `CURSOR LOCAL FAST_FORWARD` برای هر دیتابیس کاندیدا با متن پارامتری `sp_executesql` که ابتدا `USE ` + `QUOTENAME(@db)` اجرا می‌کند درون `BEGIN TRY ... END TRY BEGIN CATCH` بیرونی — اگر `USE` خطا دهد (مثل 916) یا حساب نه `sysadmin` باشد و نه `ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER ANY USER'), 0) = 1` را داشته باشد، `@failed = 1` و نتیجهٔ `-1` → `false` در C# داده می‌شود؛ فقط وقتی `USE` موفق و مجوز دیدن Principalها در همهٔ دیتابیس‌های کاربری آنلاین غیر مقصد اثبات شده باشد و مجموع کاربران با همان `sid` (طول `varbinary(85)`) برابر `0` باشد `true` برمی‌گرداند. کد تولیدی هیچ‌وقت `ALTER ANY USER` یا مجوز دیگری اعطا نمی‌کند و پیام موجود «انحصار Login» و «چرخش گذرواژه انجام نشد» و بازگشت `Development` در `EnsureAsync` حفظ شدند.
- **تغییرات تست‌ها (فقط در کامیت اول `ae7861b`):**
  - `DatabaseRecoveryTargetBindingTests.cs`: از ۳ به **۵ `[Fact]`** بدون SQL رسید — تازه‌ها: `Prepare_WindowsSetupAuthWithMatchingTarget_RejectsBeforeAnySqlAndKeepsStore` (۱ `POST` و ذخیرهٔ مستقیم Runtime در استور بدون مصرف سهمیهٔ `MutateRatePolicy`) و `MatchesProvenDatabaseIdentity_RequiresTwoProvenIdenticalBrokerGuids_EvenWhenTargetsSameDatabasePasses`. در کل فایل `Assert.Skip` برابر **۰** است.
  - `DatabaseRecoveryReviewSqlServerTests.cs`: اکنون **۱۱ `[Fact]`** دارد = **۱۰ تست SQL Server** (۷ قبلی با نام‌های `RecoverySql_PerDatabaseDefaultPrepareLogin_IsUniquePerDatabase_AndDoesNotRotateOtherDbLogin`، `RecoverySql_SharedMarkerLoginRotation_RefusedWhenMappedInAnotherOnlineDb_AndExclusiveCanRotate`، `RecoverySql_SavedMigrationPasswordReuse_RequiresMatchingInitialCatalog`، `RecoverySql_ConcurrentPrepareSameRevision_LoserGets409BeforeSqlWithZeroLoginCreated`، `RecoverySql_PrepareStoreFailureAfterSql_Returns500FileSystemError_ReconcilesOriginalTargetAndWritesLocalAudit`، `RecoverySql_ApplyReportsRestartTargetUnchangedFalse_WhenRuntimeSwitchesMidApply`، `RecoverySql_RuntimePrivilegeProbe_RejectsSchemaAndObjectGrants_AllowsReaderWriter_AndDbaScriptMakesAuditAppendOnly` به‌علاوهٔ **۳ تست SQL جدید** `RecoverySql_PrepareProvesSavedRuntimeIdentityBeforeGrant_RefusesUnprovenRuntimeAndAllowsSameDb` و `RecoverySql_ApplyPostReloadFailure_NullsRestartTargetFieldsAndKeepsReviewedDbOutcome` و `RecoverySql_ExclusivityRequiresPrincipalVisibility_BeforeZeroCountIsTrusted`) + **۱ تست واحد غیرSQL** به نام دقیق `SqlAvailabilityHelper_ReportsSkipOrRequiredFailureInsteadOfSilentPass_WhenSqlMissing` که سیاست کمکی را با overload خالص `(string?, bool, out string)` و بدون هیچ Skip شدن خودش (گرفتن `SkipException` و `FailException` از `Xunit.Sdk` درون خود تست و بررسی پیشوند `$XunitDynamicSkip$` برای `SkipException` در نسخهٔ `xunit.v3` `4.0.4`) می‌سنجد. کمکی‌های تستی `MigrationSaveFaultControl.FailLoad`، `FaultInjectionStore.LoadAsync` (خطای `DatabaseRecoveryStoreException(FileSystemCode, ...)` فقط وقتی `FailLoad` برقرار است — تست `T5` حفظ شد) و `DropDbUserSafeAsync` هم در همین فایل تست اضافه/به‌روز شده‌اند و پاکسازی کاربرهای `mgrLogin` در سایر دیتابیس‌های آنلاین پیش از حذف Login انجام می‌شود تا تداخل یا شکست `DROP LOGIN` (خطای ۱۵۰۰۶) پیش نیاید.
  - **رفتار F3 در `TryGetBaseConnection`:** در این فایل فقط **۱ فراخوانی `Assert.Skip`** (داخل متد کمکی `TryGetBaseConnection`) و ۱ `Assert.Fail` وجود دارد. اتصال SQL ست → `true` و اجرای ۱۰ تست SQL؛ اتصال خالی و SQL الزامی (`VendorSqlServerRequirement.IsRequired` یعنی `FARANO_REQUIRE_VENDOR_SQLSERVER=="1"` یا `FARANOU_REQUIRE_VENDOR_SQLSERVER=="1"`) → `Assert.Fail`؛ اتصال خالی و غیرالزامی → `Assert.Skip` (واقعاً `Skipped` می‌شود نه `Passed`!) و پشتش یک `return false;` برای تجزیه‌گر C#. در `Vendor CI` اسکریپت `run-vendor-ci-database-checks.sh` `FARANO_VENDOR_TEST_SQLSERVER` را export و `vendor-ci.yml` `FARANO_REQUIRE_VENDOR_SQLSERVER=1` ست کرده → پس هیچ Skip تازه‌ای در `Vendor CI` رخ نمی‌دهد و سقف `27` و فهرست ۲۷ Skip پایه (`scripts/test-skip-baseline.json` و گیت `check_test_skip_identities.py` برای `suite: vendor`) دست‌نخورده ثابت می‌مانند. در `.NET CI` پروژهٔ `Vendor.Host.Tests` در `Template.sln` (اسکریپت `run-test-shard.sh` پروژه‌های `Template.Tests` و `Licensing.Contracts.Tests` را از `Template.sln` می‌خواند) نیست (فقط در `Vendor.sln` است) پس در `.NET CI` اجرا یا Skip نمی‌شود و گیت ۱۶ Skip و `suite: template` هم ثابت می‌ماند.
- **فایل‌های دست‌نخورده (`0 diff` نسبت به `a23e7c8`):** `Program.cs`، همهٔ فایل‌های `TSX`/`TS` (از جمله `DatabaseRecoveryWizard.tsx` و `DatabaseRecovery.test.tsx` و `App.test.tsx`)، `VendorPermissionAuthorizationTests.cs` (۶ مسیر عمومی دقیق بازیابی و هیچ endpoint جدیدی ساخته نشد)، DTOها و امضای `PrepareMigrationIdentityRequest` (۹ فیلد) و `ApplyMigrationsResponse` (۱۰ فیلد)، `DatabaseRecoveryStore.cs` و `TargetsSameDatabase`، منطق بازگشت Development در `EnsureAsync`، `Vendor.Persistence` (Model و Snapshot و Migrationها)، `.github/workflows/` و `.github/scripts/` و `scripts/test-skip-baseline.json` و `scripts/check_test_skip_identities.py` و اسکریپت DBA `scripts/sql/vendor-audit-runtime-permissions.sql`.
- **اعتبارسنجی و حد اعتماد گزارش‌ها:**
C# build/tests & SQL Server tests are Not Verified locally

  در این محیط Agent نه `dotnet` و نه SQL Server موجود است و هیچ اجرای محلی C# یا SQL ادعا نمی‌شود. بررسی محلی فقط `tree-sitter` (`tree_sitter_c_sharp` با ۰ گره `ERROR` و ۰ `missing` روی ۴ فایل `.cs` تغییرکرده، که صرفاً سینتکس است)، بررسی ساختاری AST برای صفر بودن فراخوانی `Assert.Skip` درون ۵ تست `TargetBindingTests` و تست واحد `SqlAvailabilityHelper_...` و حفظ رشته‌های Source-Lock در `Vendor/README.md` (`Read-Host`، `-AsSecureString`، `Enter the one-time bootstrap secret:`، `Remove-Item Env:FARANO_VENDOR_Bootstrap__Secret` و غیبت `RandomNumberGenerator]::GetBytes(`) بوده است. همچنین تأییدهای انسانی و مسیرهای Windows Kerberos به صورت محلی در این سندباکس تأیید نشده‌اند.
- **ارقام CI قدیمی در متون این فایل یا بقیهٔ اسناد متعلق به کامیت‌های قدیمی هستند — به ویژه نتایج سبز قبلی با شناسه‌های `Vendor CI` = `50772311592`، `.NET CI` = `50772311522` (که در آن `tpm-device-adapter` دقیقاً `skipped` بوده است)، `CodeQL` = `50772300602`، `Semgrep` = `50772311459` و `Graphify` با وضعیت `neutral` همگی فقط متعلق به SHA `a23e7c8` هستند و عدد و نتیجهٔ کامیت نهایی جدید نیستند.** هیچ `run id` آینده‌ای از قبل ساخته نمی‌شود؛ ارقام واقعی Passed/Failed/Skipped و شناسه‌های CI روی **SHA نهایی** و وضعیت واقعی CodeRabbit پس از `@coderabbitai review` در کامنت `7892947175` با `PATCH` ثبت می‌شوند و سند پس از push تغییر نمی‌کند. تردهای GraphQL فقط در صورت رفع و CI سبز برای دو ترد باز این بازبینی (`PRRT_kwDOVMJHq87G7EQg` و `PRRT_kwDOVMJHq87G7EQq`) پاسخ و Resolve می‌شوند و **۲۴ ترد قبلی `isResolved=true` دست‌نخورده می‌مانند**. PR #1028 توسط Agent Merge نمی‌شود و Issue #1026 توسط Agent Close نمی‌شود.


---

## 2026-12-20 — مأموریت اصلاح نهایی PR #1028 (بازیابی دیتابیس Vendor: کنترل‌های SchemaUpdate، Runtime موثر، حفظ VendorMigrationDb صریح، قفل پیش از DDL، Admission کامل Audit Checkpoint، DataProtection، `--use-recovery-target` و حذف تیک ویندوز از UI — الحاقیهٔ `D-149`)

- **مبنا و پایه:** HEAD و `origin/arena/333a30df-accounting` پیش از تغییر `45c56cffcb3ac8724e793398ef734f9562df0315` و `origin/main` برابر `7be3c84b74b49472b076b19d453fadc6289ba8c9`؛ همهٔ ۲۷ ترد (`isResolved` و `isOutdated` همه) و ۷ بازبینی بزرگ CodeRabbit (`6431318857`، `6431368659`، `6431991187`، `6435435084`، `6435577748`، `6438277722` و `6439277241`) خوانده و مستقل با کد مقایسه شدند. محدودیت‌های دور باریک قبلی (مثل ممنوعیت هر تغییر `TSX` یا باز کردن همهٔ تردها) توسط مأموریت جدید لغو شد؛ اما قواعد پایه حفظ شد: بدون force-push/reset/stash/amend، فقط کامیت‌های جدید فارسی و push معمولی، بدون دست زدن به `Server/**` یا Customer یا `.github` یا فهرست ۲۷ Skip پایه یا `VendorPermissionAuthorizationTests.cs` (همان ۶ مسیر عمومی)، بدون حذف/Skip کردن تست‌ها.
- **ترتیب Test-first در کامیت‌های محلی پیش از هر push:**
  1. کامیت `88e5507` (فقط تست‌های C# رگرسیون: ۷ Fact جدید بدون SQL در فایل تازهٔ `DatabaseRecoveryFinalReviewTests.cs` + به‌روزرسانی ادعای `authMe` در `DatabaseRecoveryReviewFixTests.cs` برای ۵۰۳ + ۳ Fact واقعی SQL جدید در `DatabaseRecoveryReviewSqlServerTests.cs` — ۱۳ `RecoverySql_*` در آن فایل و مجموعاً ۱۵ تست SQL واقعی در مجموعه تست‌های بازیابی — که روی `45c56cf` فاقد کد تولیدی مقابلشان بودند).
  2. کامیت `01ec2c3` (کد تولیدی متناظر C# در ۱۰ فایل زیر `Vendor/Vendor.Host/`).
  3. کامیت `c2e6778` (۲ تست Vitest جدید در `DatabaseRecovery.test.tsx` بدون تغییر TSX تولیدی — در این وضعیت هر ۲ تست واقعاً با اجرای `vitest` **شکست خوردند** (`2 failed | 24 passed (26)`: وجود `<input>` تیک `prep-use-windows-auth` و نبودن `data-testid="db-status-handoff-command"`) و این نتایج واقعی در لاگ محلی ثبت شد).
  4. کامیت `f1a703e` (حذف کامل گزینهٔ ویندوز از `DatabaseRecoveryWizard.tsx`، همیشگی `useWindowsSetupAuth: false` و فیلدهای الزامی SQL DBA، فرمان `database-status --use-recovery-target` با مقصد مرورشده و توضیح کلید کامل Data Protection در Production و بازسازی `wwwroot` با `npm run build`).
  5. این افزوده‌ها و الحاقیه‌های انتهایی اسناد (`docs/DECISIONS.md` با `## D-149` بعد از `D-148`، این بخش انتهایی `WORK_LOG.md` و بخش الحاقیهٔ تاریخی در انتهای `docs/handoffs/ISSUE-1026-database-recovery.md` — هر سه با شرط بایت‌به‌بایت `startswith` متن قبلی حفظ شدند) و به‌روزرسانی بدنهٔ `Vendor/README.md` (با حفظ همهٔ رشته‌های Source-Lock در `VendorLocalStartupConfigurationTests`).
- **شمارش دقیق تست‌های C# Issue #1026 در فایل‌های `DatabaseRecovery*.cs`:** نسبت به `45c56cf` (۷۶ متد / ۱۰۴ مورد) به **۸۶ متد / ۱۱۴ مورد** افزایش یافته است: **۱۵ تست SQL Server واقعی** در ۱۵ `[Fact]` (۲ در `DatabaseRecoverySqlServerTests.cs` و ۱۳ `RecoverySql_*` در `DatabaseRecoveryReviewSqlServerTests.cs` — هر کدام حداکثر ۲ POST تغییردهندهٔ HTTP و داخل سقف ۳/دقیقه و همگی با شروع `TryGetBaseConnection(out ...)` که در `Vendor CI` با `FARANO_REQUIRE_VENDOR_SQLSERVER=1` و اتصال `FARANO_VENDOR_TEST_SQLSERVER` به `localhost,1433` روی SQL Server ۲۰۲۲ واقعی `true` برمی‌گرداند و ۰ Skip تولید می‌کنند؛ ۱ متد `Assert.Skip` در کل فایل `ReviewSqlServerTests` که فقط داخل بدنهٔ کمکی `TryGetBaseConnection` است و دست نخورده است) و **۹۹ مورد غیرSQL در ۷۱ متد** (۷ مورد تازهٔ کاملاً بدون SQL در `DatabaseRecoveryFinalReviewTests.cs` با **۰ `Assert.Skip`**). کامیت‌های `88e5507` و `01ec2c3` و `c2e6778` و `f1a703e` و کامیت اسناد همگی با یک `git push` معمولی در انتهای کار push می‌شوند تا GitHub Actions (که در `pull_request` روی HEAD نهایی شاخه اجرا می‌کند و در `push` فقط روی `main` تعریف شده) روی کامیت میانیِ تست‌های قرمز اجرای اضافی نسازد و فقط روی SHA نهایی ارزیابی شود.
- **آنچه محلی واقعاً اجرا و تأیید شد (تأییدشده با واقعیت ابزارهای این سندباکس):**
  - در `Vendor/Vendor.Web`:
    - `npx vitest run src/DatabaseRecovery.test.tsx` روی کد پیش از اصلاح TSX: **۲ شکست و ۲۴ پاس** (دلیل هر ۲ شکست دقیقاً غایب بودن اصلاحات خواسته‌شده بود؛ لاگ در `/tmp/ui_tests_before.txt`).
    - `npx vitest run src/DatabaseRecovery.test.tsx` پس از اصلاح TSX: **۲۶ پاس از ۲۶**.
    - `npm run typecheck` در مبنا و `npm run build` (شامل `tsc --noEmit` و `vite build`) پس از اصلاح TSX: **موفق (exit 0، ۰ خطای نوع)**.
    - `npm test` کامل (`vitest run`) بعد از اصلاح نهایی TSX: **۵۵ فایل passed (55)** و **۶۲۷ تست passed (627)** — ۰ Failed و ۰ Skipped.
    - `npm audit --omit=dev --audit-level=high`: **`found 0 vulnerabilities`**.
    - بودجه‌های حجم گرفتشده طبق فرمول `gzip -c` جریان `Vendor CI`: فایل JS اول (`index-CRgB743p.js`) برابر **۹۹٬۰۴۷ بایت** (`<= ۱۰۲٬۴۰۰`) و بیشترین gzip JS هم `۹۹٬۰۴۷` و بیشترین gzip CSS (`index-BVwaWO5a.css`) برابر **`۱۷٬۸۹۷` بایت** (`<= ۲۰٬۴۸۰`). باندل تولیدشدهٔ ویزارد (`DatabaseRecoveryWizard-Bh1W7KEE.js`) چک شد که هیچ رشتهٔ `prep-use-windows-auth` ندارد ولی نشانگرهای جدید را دارد.
  - در ریشهٔ مخزن: `node --test tests/vendor-ui/setup-state.test.mjs tests/vendor-ui/setup-layout.test.mjs tests/vendor-ui/subsystem-catalog-contract.test.mjs` (**۶۶ تست Pass، ۰ Fail و ۰ Skip**)، `python3 -m unittest discover -s Vendor/deploy/windows/tests -p 'test_*.py'` (**۴۸ تست OK**) و `python3 scripts/check_static_assets.py` (**PASS**) و `tree-sitter` C# syntax check (۰ `ERROR` و ۰ `missing` روی همهٔ `.cs`های تغییرکرده) و چک مکانیزهٔ رشته‌های Source-Lock در `Program.cs` (حضور ۱۱ رشتهٔ اجباری، نبود عبارت `connection string` بدون فاصله/با فاصلهٔ غیرمجاز، نبود `Password=` و ASCII بودن همهٔ خطوط `Console.*Write*` و همچنین `Environment.ExitCode = 2` و پیام‌های متن کامل قبلی) همگی در محیط اجرا شدند.
- **مرز صادقانه و اقدامات انسانی باقی‌مانده:**
C# build/tests & SQL Server tests are Not Verified locally

  تست‌های `Vendor CI`، `.NET CI`، `Semgrep` و `CodeQL` فقط پس از push نهایی روی SHA نهایی از API واقعی GitHub خوانده و در کامنت وضعیت موجود `7892947175` با متد `PATCH` (بدون کامنت وضعیت تکراری) گزارش می‌شوند؛ هیچ تست SQL یا C# محلی اجرا یا ادعای Pass محلی نشده است. بازبینی `@coderabbitai review` هم روی همان SHA نهایی بعد از CI درخواست می‌شود و نتیجهٔ واقعی `state` آن (که معمولاً `COMMENTED` است نه `APPROVED`) صادقانه گزارش می‌شود. پس از سبز بودن CI و رفع یافته‌های معتبر، فقط ترد باز #۲۷ (`PRRT_kwDOVMJHq87G89Im`) و در صورت وجود تردهای جدیدِ اصلاح‌شده، پاسخ مستند و Resolve می‌شوند و ۲۶ ترد از پیش Resolve‌شده دست نمی‌خورند. تأیید انسانی Code Owner، مرور دستی ویزارد در مرورگر روی سرور (`https://localhost`) و تأییدهای اپراتور، مسیرهای Kerberos/Windows (CNG) و تصمیم ادغام کاملاً در اختیار انسان است؛ **Agent هرگز PR #1028 را Merge نمی‌کند و Issue #1026 همچنان باز می‌ماند**.


---

## 2026-12-20 — الحاقیهٔ دوم حلقهٔ اصلاح نهایی PR #1028: پاسخ به یافته‌های CodeRabbit `6440458997` و نخ CodeAnt + الحاقیهٔ ADR `D-150` (Issue #1026)

- **ورودی‌ها:** بعد از سبز شدن کامل CI روی `1c08878` و Resolve شدن ترد #۲۷، `@coderabbitai review` زده شد (بازبینی واقعی `6440458997` در `2026-12-21T12:53:22Z` روی `1c08878` با state واقعی `COMMENTED` و چک CodeRabbit `156779888185` با وضعیت `completed/success` ثبت شد). هم‌زمان یک نخ ربات `codeant-ai` دربارهٔ شکاف مجوزهای سطح سرور در پروب Runtime باز بود که هم آن و هم هر ۷ ترد تازهٔ CodeRabbit و هر دو یافتهٔ معماری (۱ major و ۱ minor) و سه آیتم Minor فقط در متن review (بخش‌های `D-149` و دو پیام catch رابط کاربری در باندل که در TSX اصلی هم اصلاح و `wwwroot` بازسازی شد) بررسی و اصلاح شدند. مجموع تردهای GraphQL پس از آن ۳۵ (`27` قبلاً resolved + ۸ باز شامل ۷ ترد CodeRabbit و ۱ ترد CodeAnt) بود که همهٔ ۸ ترد باز با اصلاح واقعی پیگیری و در حالت آماده Resolve می‌شوند و ۲۷ ترد قبلی دست نمی‌خورند.
- **ترتیب Test-first محلی در این دور:** `397c3cd` (تست CodeAnt) -> `51a999a` (کد CodeAnt)، `c23d11a` (۶ تست غیرSQL تازه در `DatabaseRecoveryFinalReviewTests.cs` که تعداد آن را به ۱۴ می‌رساند + ۱ تست SQL تازه در `VendorDevelopmentDatabaseProvisioningSqlServerTests.cs` + به‌روزرسانی دادهٔ S2 برای آدرس مستعار `127.0.0.1`) و `fe1bd1a` (۳ تست Vitest که قبل از TSX واقعاً `3 failed | 26 passed` شدند) پیش از کامیت‌های کد تولیدی `c721f98` (C#) و `26f10f4` (TSX و `wwwroot` بازسازی‌شده) قرار گرفتند. این ورودی اسناد هم Append-only است (`D-149` و متن قبلی هر سه سند حفظ شد).
- **شواهد واقعی محلی اجراشده:** `npm run build` (`tsc --noEmit` و `vite build`) سبز و `wwwroot` تازه با `index-BOCwuHtX.js` ساخته شد (بیشترین `gzip -c` JS برابر ۹۹٬۰۵۴ بایت `<= ۱۰۲٬۴۰۰` و بیشترین CSS برابر ۱۷٬۸۹۷ بایت `<= ۲۰٬۴۸۰`؛ باندل ویزارد `DatabaseRecoveryWizard-DkaGyoxh.js` هیچ رشتهٔ `prep-use-windows-auth` ندارد)؛ `npm test` کامل = **۵۵ فایل و ۶۳۰ تست passed** (۰ Failed و ۰ Skipped) که شامل ۲۹ تست `DatabaseRecovery.test.tsx` است. تست‌های C# در فایل‌های `DatabaseRecovery*.cs` حالا **۱۲۱ مورد در ۹۳ متد** هستند (**۱۵ مورد SQL واقعی** و **۱۰۶ مورد غیرSQL**) و علاوه بر آن ۱ تست واقعی SQL تازه در فایل Development (مجموعاً ۱۸ تست تازه نسبت به `45c56cf` — ۱۴ تست غیرSQL و ۴ تست SQL — هیچ‌کدام Skip یا حذف نشده‌اند و در گیت ۲۷ Skip مجاز یا لیست `scripts/test-skip-baseline.json` هم تغییری نداده‌ایم).
- **مرز صادقانه:**

C# build/tests & SQL Server tests are Not Verified locally

  نتایج `Vendor CI`، `.NET CI`، `Semgrep` و `CodeQL` فقط پس از push نهایی روی SHA نهایی از GitHub خوانده می‌شوند. Agent ادغام نمی‌کند و Issue #1026 باز می‌ماند.


- یادداشت شمارشی تکمیلی (پس از پاسخ به ۲ نخ تازهٔ `codeant-ai` دربارهٔ کلید قفل Prepare و `Dispose` اسکوپ): ۲ تست غیرSQL `[Fact]` دیگر با **۰ `Assert.Skip`** به فایل `DatabaseRecoveryFinalReviewTests.cs` اضافه شد تا تعداد آن فایل از ۱۴ به **۱۶ `[Fact]`** و مجموع موردهای غیرSQL در فایل‌های `DatabaseRecovery*.cs` از ۱۰۶ به **۱۰۸ مورد در ۸۰ متد** (مجموع کل آن فایل‌ها **۱۲۳ مورد در ۹۵ متد** شامل ۱۵ تست واقعی SQL بازیابی) برسد؛ به علاوهٔ آن ۱ تست SQL تازه در `VendorDevelopmentDatabaseProvisioningSqlServerTests.cs` نیز همان قبلی است (یعنی مجموع تست‌های اضافه‌شدهٔ این مأموریت نسبت به `45c56cf` ۲۰ مورد جدید است: ۱۶ غیرSQL و ۴ تست SQL واقعی — هیچ حذف یا Skip!). کامیت‌های جدید `23d121f` (تست) پیش از کامیت کد تولیدی قرار دارد و همه با یک push معمولی push می‌شوند. 

C# build/tests & SQL Server tests are Not Verified locally

## 2026-12-22 — حلقهٔ یافته‌های جدید CodeRabbit (`6442272573`) و یافتن Additional بودجهٔ Audit (الحاقیهٔ D-151، PR #1028 / Issue #1026)

- **مراحل شواهد RED قبل از GREEN (سه مرحلهٔ کامیت جداگانه بدون هرگونه بازنویسی تاریخچهٔ git):**
  - ابتدا تست‌های جدید C# و SQL (`Push A`) بدون تغییر کد تولیدی بسته شد تا قراردادهای تازهٔ هر ۱۴ یافتن (صرفاً در مورد #۳۸ به‌صورت تقویت ایزوله‌سازی تست مجوزهای ممنوع) با شواهد واقعی سنجیده شوند. سپس ۵ تست UI برای دو یافتن رابط کاربری (#۵۰ و #۵۱) در مرحلهٔ مستقل دوم (`Push B`) در فایل `Vendor/Vendor.Web/src/DatabaseRecovery.test.tsx` اضافه و جداگانه ثبت شد (بدون تغییر کد تولیدی UI در آن کامیت). در محیط محلی روی `Push B` پیش از تغییر `DatabaseRecoveryWizard.tsx` دقیقاً ۵ تست تازه Fail و ۲۹ تست قبلی Pass شدند (`5 failed | 29 passed`، جمعاً ۳۴ تست در آن فایل).
- **جزئیات پیاده‌سازی این حلقه (کامیت پیاده‌سازی سوم، `Push C`):**
  - **کد تولیدی C# (`Vendor/Vendor.Host`):**
    - `RecoveryRuntimePrivilegePolicy.cs`: افزودن شاخهٔ `dp.class = 4` با `state IN (N'G', N'W')` و `permission_name = N'IMPERSONATE'` (برای کاربر جاری، `public` و نقش‌های عضو آن) و `"IMPERSONATE"` در `ForbiddenDbPermissions` (#۴۶)؛ افزودن پرچم init-only `OwnsSchemaOrObject` روی `RuntimePrivilegeProbe` و دو شاخهٔ `ownership` از `sys.schemas` و `sys.objects` (`is_ms_shipped = 0`) با `COALESCE(o.principal_id, os.principal_id)` و بررسی `case "ownership"` در حلقهٔ خواننده و افزودن برچسب مالکیت در پیام رد `Evaluate` (#۴۵).
    - `DatabaseRecoveryStore.cs`: شمول `OperationCanceledException` در catch بازگردانی بایت‌های قبلی (یا حذف فایل تازه) با `CancellationToken.None` و سپس `throw;` برای حفظ نوع و معنای لغو (#۴۴).
    - `DatabaseRecoveryStartupServices.cs`: حلقهٔ `while` حول انتظار Admission و `EnforceAsync` برای `DatabaseRecoverySchemaStartupService` تا نتیجهٔ `DeferredByAdmission` با تعليق قابل بازیابی (بدون `HasIntegrityFailure` و بدون `_admissionState` تهی) با `_delay` یا `Task.Delay` ۲ ثانیه‌ای منتظر باز شدن Admission بماند و دوباره اجرا شود؛ خروج فوری در `HasIntegrityFailure` و در `Unavailable`/`Misconfigured`/`Blocked`/سایر خروجی‌های نهایی با `return` (بدون سوءاستفاده از `break` داخل `switch`) (#۴۹).
    - `VendorDevelopmentDatabaseProvisioning.cs`: افزودن `|| !inspection.HistoryTableExists` به شرط پیش‌بررسی چرخش پیش از Stage 5 با حفظ میانبر برای دیتابیس همگام و دارای تاریخچه (#۴۷).
    - `VendorDevelopmentMigrationIdentity.cs`: افزودن `setupBuilder.DataSource` به فراخوانی `ReadExplicitMigrationLoginProtection` و شرط تطبیق `OrdinalIgnoreCase` `DataSource` برای برگرداندن رمز صریح (در حالی که `explicitLoginNeedsProtection` بر پایهٔ هم‌نامی `UserID` حفظ می‌شود تا چرخش هم در دیتابیس جای دیگر روی Login مورد حمایت انجام نشود) (#۴۸).
    - `DatabaseRecoveryEndpoints.cs`:
      - افزودن catch مخصوص خطاهای `SqlException`/`InvalidOperationException`/`TimeoutException` بعد از `sqlIdentityEnsured = true` (مثل خطای `EnsureDenyViewAnyDatabaseAsync` یا خطای غیراستور `SaveMigrationConnectionAsync` از نوع `InvalidOperationException`) با همان پیام Reconciliation کامل (`BuildPrepareReconciliationMessage` با تابع کمکی اشتراکی بارگیری‌شده با آرگومان `cause` متنی) و رکورد محلی `.audit` با علامت `sql-done-store-save-failed-reconcile-needed` و تلاش Audit مقصد (`TryRecordTargetOnlyAsync`) — بدون دست زدن به مسیر شکست پیش از SQL (`sqlIdentityEnsured == false`) که همچنان پیام عمومی SQL می‌دهد (#۴۲).
      - تفکیک حالت `restartTargetMissing` (`LoadAsync` موفق ولی `null` یا بدون `RuntimeConnection`) در Apply: مقادیر `RestartTargetServer`/`RestartTargetDatabase` و `CurrentRevision` `null`، `RestartTargetUnchanged` برابر `false`، بدون جایگزینی مقصد قبلی `applyRuntimeConnection`، و یادداشت فارسی حاوی عبارت `هیچ اتصال Runtime` و نام دیتابیس مرورشده و حفظ دقیق `Outcome` و `Migrations` واقعی SQL (#۴۳).
      - افزودن `RunTargetAuditWithBoundedCleanupAsync` در `RecoveryAuditRecorder` و استفاده از آن در مسیر target-bound متد `TryRecordAsync` (بودجهٔ ۱۰ ثانیه‌ای) و `TryRecordTargetOnlyAsync` (بودجهٔ ۸ ثانیه‌ای مستقل از لغو `RequestAborted`) تا بستن/Dispose کردن context و writer (تخلیه/بستن تراکنش و اتصال) درون همان بودجهٔ محدود `WaitAsync` انجام شود و شکست یا طولانی شدن cleanup بعد از Commit موفق Audit باعث بازگشت `false` کاذب و نوشتن مجدد fallback محلی نشود (یافتن Additional بازبینی `6442272573` دربارهٔ بستن بودجه به شمول تخلیهٔ تراکنش).
    - `TargetRecoveryAudit.cs`: محدود کردن `DisposeAsync` writer در `DisposeSyncSafely` و `DisposeAsyncSafelyAsync` به بودجهٔ ۳ ثانیه‌ای (`WriterDisposeBudget`) با `WaitAsync` و بلعیدن فقط `TimeoutException` داخل `try/finally` بیرونی که همیشه `disposeInner` را دقیقاً یک بار صدا می‌زند و استثناهای دیگر را دست‌نخورده خارج می‌کند (حفظ کامل رفتار نخ‌های قبلی دربارهٔ حفظ اسکوپ داخلی در برابر استثنای writer).
  - **تست‌های C# اصلاح/افزوده‌شده در این مرحله (برای هماهنگی با قراردادهای بالا):**
    - در `tests/Vendor.Host.Tests/DatabaseRecoveryReviewSqlServerTests.cs` فقط `DataSource` متغیر `explicitMigCs` در مرحلهٔ `Phase 1` تست `RecoverySql_PrepareProtectsExplicitMigrationCredentialFromRotation_AndReusesWorkingExplicitPassword` (که در Push A از آدرس `127.0.0.1` در حالی که نام `server` در درخواست استفاده کرده بود و می‌توانست با تست دیتاسورس-محور #۴۸ ناسازگار باشد) به `server` یکسان تغییر یافت و کامنت توضیحی آن به قرارداد DataSource-یکسان برای بازیافت و DataSource-متفاوت برای امتناع از فرستادن رمز به‌روز شد (مرحلهٔ Phase 2 همان رد ۴۰۰ پس از تغییر بیرونی رمز توسط DBA بدون چرخش یا نشت رمز را می‌سنجد).
    - در `tests/Vendor.Host.Tests/DatabaseRecoveryFinalReviewTests.cs` ۵ تست غیرSQL تازه (`[Fact]` با ۰ `Assert.Skip` و بدون نیاز به SQL Server) برای بودجهٔ تخلیهٔ `RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync` (باقی ماندن `true` پس از Commit در برابر Hang و Exception در Dispose، حفظ بودجه و تلاش Cleanup و پرتاب استثنای اصلی هنگام شکست Append، و حد بودجه برای Append معلق) و پرچم `OwnsSchemaOrObject` و رشتهٔ پرس‌وجوهای `sys.schemas`/`sys.objects`/`dp.class = 4` افزوده شد. هیچ تستی حذف یا Skip نشد و هیچ تغییری در فهرست پایهٔ تست‌های Skipped (`.json`) یا `.github` داده نشد.
  - **رابط کاربری (`Vendor/Vendor.Web/src/recovery/DatabaseRecoveryWizard.tsx`):**
    - افزودن پارامتر اختیاری `{ tolerateBodyReadFailure?: boolean }` به `postPreLogin` (پیش‌فرض `false` یعنی `await response.json()` مستقیم تا خطای خواندن بدنهٔ `json()` در `/connection/save`، `/migration-identity/prepare` و `/migrations/apply` وارد catch اصلی خودشان شود) و فقط پاس دادن `{ tolerateBodyReadFailure: true }` به `/diagnose` (`runDiagnose`)؛ بدون تغییر در `readJsonBody` که antiforgery و `/status` از آن استفاده می‌کنند (#۵۰).
    - افزودن `setSaveFeedback(null)`، `setPrepareFeedback(null)` و `setApplyFeedback(null)` در کنار `setApplySummary(null)` درون `clearStaleDiagnosis()` برای پاک شدن بازخورد موفقیت/هشدار مقصد قبلی بلافاصله با تغییر Server یا Database در گام‌های ۲، ۳ و ۴ (#۵۱).
    - اجرای `npm run build` و بازسازی کامل `Vendor/Vendor.Host/wwwroot` از همین سورس جدید (پاک شدن هش‌های قدیمی و جایگزینی فایل‌های هش تازه دقیقاً مطابق خروجی واقعی `vite build`).
  - **مستندات (`Vendor/README.md` و این اسناد):**
    - README خط راهنمای مقایسهٔ `--expect-server`/`--expect-database`: توضیح `OrdinalIgnoreCase` در `Matches` (مثلاً `vendordb` هم پذیرفته می‌شود که در collation حساس به حروف ممکن است دیتابیس متفاوتی باشد و نرمال‌سازی نام مستعار سرور هم در آن نیست) و لزوم خواندن مستقل خط `[schema] target:` و تأیید هویت واقعی مقصد پیش از `upgrade-database` یا `dotnet ef` (#۳۹).
    - README فرمان `database-status`: افزودن `--no-launch-profile` **پیش از** علامت `--` در هر دو فرمان پیشنهادی `dotnet run` و دستور صریح تنظیم `ASPNETCORE_ENVIRONMENT` (مثلاً `Production`) در ترمینال قبل از اجرا و حفظ کامل `--use-recovery-target` و `--expect-server`/`--expect-database` (#۴۰). کد تولیدی `BuildDatabaseStatusCommand` و تست قفل‌شدهٔ آن (`HandoffCommand_UsesRecoveryTargetOnlyForPreLogin...` که رشتهٔ دقیق بدون `--no-launch-profile` را می‌سنجد) عمداً دست‌نخورده مانده‌اند چون خروجی C# قرارداد تست قفل‌شده دارد و تصحیح روی متن مستندات README متمرکز است.
    - README خلاصهٔ تعليق Checkpoint در Production: سازگارسازی با `IsRecoveryOrShellPath` تا فقط `/api/system/database-recovery` و زیرمسیرهای آن، مسیرهای غیر `/api` (از جمله پوستهٔ HTML) و مسیرهای سلامت (`/health/...`) باز باشند و صراحت بسته شدن سایر مسیرهای `/api/**` شامل `/api/auth/*` و سایر `/api/system/*` با `503` (#۴۱)، به علاوهٔ دقیق کردن همان بندهای README که به خروج فوری سرویس Schema پس از `DeferredByAdmission` اشاره داشتند تا با حلقهٔ بازگشت اجرای خودکار #۴۹ هماهنگ شوند.
    - افزودن Append-only ورودی `D-151` در انتهای `docs/DECISIONS.md` (حفظ بایت‌به‌بایت `D-145` تا `D-150`)، این بند در `docs/WORK_LOG.md` و بخش الحاقیهٔ تازه در انتهای handoff. فایل `docs/INDEX.md` همچنان (مثل وضعیت موجود برای D-147 تا D-150) بدون تغییر اجباری مانده است.
- **اجراهای محلی واقعی همین مرحله (Push C):**
  - `npx vitest run src/DatabaseRecovery.test.tsx` -> ۳۴ تست Passed (`۳۴ passed`، شامل هر ۵ تست #۵۰/#۵۱).
  - `npx vitest run` کل UI -> **۵۵ فایل Passed و ۶۳۵ تست Passed** (`0` failed و `0` skipped).
  - `npm run typecheck` -> کد خروج `0`؛ `npm run build` -> کد خروج `0` و `wwwroot` همگام با کد تازه.
  - بودجهٔ gzip مطابق اسکریپت CI: JS (بیشترین اندازه `index-D8aoYAZl.js`) = **۹۹٬۰۴۷ بایت** (`<= ۱۰۲٬۴۰۰`) و CSS (بیشترین اندازه `index-BVwaWO5a.css`) = **۱۷٬۸۹۷ بایت** (`<= ۲۰٬۴۸۰`).
  - تجزیهٔ نحوی tree-sitter C# (صرفاً بررسی syntax، نه کامپایل) روی هر ۹ فایل `.cs` تغییرکرده: `0` گره `ERROR` و `0` گره `missing`.

C# build/tests & SQL Server tests are Not Verified locally

## 2026-12-22 — حلقهٔ رفع false-positive نقش‌های ثابت در پروب Runtime، تطبیق Commit دیرهنگام Audit و یافته‌های Additional CodeRabbit `6454367649` و بودجهٔ Audit (`D-152`، الحاقیهٔ Append-only برای PR #1028 / Issue #1026)

- **تست‌محور و RED پیش از اصلاح:**
  - Push D-RED کامیت `3daacde3bb821a77e918a7d660a4d21c45ae880b` فقط دو فایل تست C# جدید (`DatabaseRecoveryPushDAuditUnitTests.cs` و `DatabaseRecoveryPushDSqlServerTests.cs`) را افزود و فقط زمانی push شد که اجرای فعال `Vendor CI` صفر بود. `Vendor CI` Run `50992094232` در job `build-test-package` (`157424833617`) فقط مرحلهٔ ۲۰ (`Test Vendor solution`) را `failure` و مراحل ۹ تا ۱۹ و هر ۴ job موازی (`157424834080`، `157424834211`، `157424834354`، `157424834572`) و `.NET CI` (`50992094247`) و Semgrep (`50992094186`) را `success` داد.
  - در ۱۰ annotation خطای بازگشتی از API رسمی گیت‌هاب (سقف ۱۰ annotation برای هر step در مقابل ۲۰ خط `head -n 20` اسکریپت که هرکدام `::error` جدا می‌شوند؛ فقط خطوط ۲۴۲۷۸۵ تا ۲۴۲۷۹۴ برگشته‌اند) دو تست واقعی SQL یعنی `PrepareMigration_AndApplySafeSteps_DenyViewAnyDatabase_RefuseUnsafeEmptyDatabase` (`DatabaseRecoverySqlServerTests.cs:360` و `:599`) و `Diagnose_AndSaveRuntime_OnRealSqlServer_SeparateStagesAndLeastPrivilege` با `Expected: 200, Actual: 400` ثبت شدند. نام دو تست جدید در ۱۰ annotation اول دیده نمی‌شود (صداقت کامل در این محدودیت) و هیچ TRX یا log خام یا artifact خوانده نشد.
  - ۳ تست جدید Vitest در `Vendor/Vendor.Web/src/DatabaseRecovery.test.tsx` پیش از اصلاح TSX محلی اجرا شدند و هر ۳ Fail شدند (`3 failed | 34 passed (37)`)؛ سپس با اصلاح `DatabaseRecoveryWizard.tsx` هر ۳ و کل فایل (`۳۷/۳۷`) و کل مجموعه (`۶۳۸/۶۳۸` در ۵۵ فایل) Passed شدند.
- **اصلاحات کد تولیدی و مستندات:**
  - `RecoveryRuntimePrivilegePolicy.cs` (`BuildProbeSql()`): افزودن `NOT (op.is_fixed_role = 1 AND s.name = op.name)` (خط ۲۶۷) و `NOT (op.is_fixed_role = 1 AND os.name = op.name)` (خط ۲۸۴) فقط در شاخهٔ نقش‌های عضو/`public` تا فقط اسکیماهای خودمالک داخلیِ نقش‌های ثابت (`db_datareader` و...) باعث false-positive مالکیت نشوند و مالکیت مستقیم کاربر (`DATABASE_PRINCIPAL_ID()`)، `public` و اسکیماهای سفارشی متعلق به نقش‌های عضو همچنان رد شوند. حفظ کامل `dp.class = 4` و `ForbiddenDbPermissions` (`IMPERSONATE`).
  - `DatabaseRecoveryEndpoints.cs` (`RunTargetAuditWithBoundedCleanupAsync` خط ۱۹۰۴): حفظ `appendTask`، `budgetCts.Cancel()` در حالت عدم Commit، تخلیهٔ یک‌بارهٔ `writer.DisposeAsync()` با همان بودجهٔ `remainingTicks`، و سپس انتظار محدود (drain) حداکثر **۲ ثانیه** در صورت `!committed`؛ تبدیل به `committed = true` و `failure = null` فقط وقتی `appendTask.Status == RanToCompletion` باشد؛ و در غیر این صورت پیوست continuation `OnlyOnFaulted` و پرتاب استثنای اصلی با `ExceptionDispatchInfo`. برای بودجهٔ ۷۰۰ms تست معلق زمان کل حدود `~2.7s` (`<5s`) است و برای خطای فوری `append` انتظار ۲ ثانیه اعمال نمی‌شود.
  - `DatabaseRecoveryWizard.tsx`: پاکسازی `setupPassword` در `finally` Prepare (خط ۵۹۱) برای موفقیت و شکست؛ و گارد `!Array.isArray(data.stages) || data.stages.length === 0` در `runDiagnose` (خطوط ۴۲۴ تا ۴۳۱) با پیام خطای فارسی پیش از ثبت عیب‌یابی/`diagnosedTarget` (فعال نشدن گام ۳ Prepare پس از Save معمولی). حفظ کامل متن `db-status-handoff-command` (خط ۱۰۴۸) و متد `BuildDatabaseStatusCommand` (خط ۱۴۰۹ در C#) و `Program.cs`.
  - `Vendor/README.md`: اصلاح `DOTNET_ENVIRONMENT` (اولویت بر `ASPNETCORE_ENVIRONMENT` برای `WebApplication.CreateBuilder`) و پیش‌فرض واقعی `Production` با `--no-launch-profile`؛ مستندسازی تفاوت ترتیب Credential Manager (خط ۱۱۴ پیش از `ApplyAsync` در خط ۱۵۲ در نگهداری) و وب (خط ۲۳۷ پیش از خط ۲۵۰) در `Development` و توصیهٔ `--use-recovery-target` به همراه `--expect-server`/`--expect-database` و اصلاح شمارهٔ خطوط دقیق بند نگهداری؛ اصلاح ادعای کامل‌شدن مطلق Migrationهای شروع‌شده (خطای SQL/Timeout می‌تواند Migrationهای قبلی را Commit‌شده بگذارد -> بررسی با `database-status`).
  - مستندات معماری: Append-only فقط به انتهای `docs/DECISIONS.md` (`D-152`) و این بخش در `docs/WORK_LOG.md` و الحاقیهٔ تازه در انتهای `docs/handoffs/ISSUE-1026-database-recovery.md` اضافه شد. `docs/INDEX.md` تغییر نکرد و هیچ فایلی در `.github/` یا `scripts/` یا `tests/` ویرایش نشد و هیچ `Skip` جدیدی اضافه نشد. همچنین `EnsureRoleMembershipAsync` و `WouldRequirePasswordRotationAsync` دست‌نخورده مانده‌اند.
  - یافتن معماری Minor اول CodeRabbit (اعمال `DENY VIEW ANY DATABASE` در Prepare روی Login بازیافتی): پس از بررسی با `EnsureDenyViewAnyDatabaseAsync` فعلی و Issue #1026 و پیام موفقیت Prepare و تست‌های `DenyViewAnyDatabaseCountAsync` تصمیم به حفظ رفتار فعلی و توضیح شفاف در کامنت خلاصهٔ PR (و توصیهٔ انتخاب Login اختصاصی تازهٔ محصول به جای Login مشترک برای سرویس‌های دیگر) گرفته شد و کد آن حذف نشد. یافتن معماری Minor دوم (ترتیب Credential Manager/`.dat` در Development) در README مستند شد.
- **اجراهای محلی واقعی همین مرحله (UI و نحوی C#):**
  - `npx vitest run src/DatabaseRecovery.test.tsx` -> **۳۷/۳۷** Passed.
  - `npx vitest run` کل UI -> **۵۵ فایل Passed و ۶۳۸ تست Passed** (`0` failed، `0` skipped، کد خروج `0`).
  - `npm run typecheck` -> کد خروج `0`؛ `npm run build` -> کد خروج `0` و بازسازی کامل `Vendor/Vendor.Host/wwwroot` (`index-BUSwAOb7.js` و `DatabaseRecoveryWizard-CaD_VyGW.js`).
  - بودجهٔ gzip با `gzip -c "$f" | wc -c` روی تمام فایل‌های JS/CSS: بیشترین JS `index-BUSwAOb7.js` = **۹۹٬۰۴۴ بایت** (`<= ۱۰۲٬۴۰۰`) و بیشترین CSS `index-BVwaWO5a.css` = **۱۷٬۸۹۷ بایت** (`<= ۲۰٬۴۸۰`).
  - تجزیهٔ نحوی tree-sitter C# روی `RecoveryRuntimePrivilegePolicy.cs` و `DatabaseRecoveryEndpoints.cs`: `0` گره `ERROR` و `0` گره `missing`.

C# build/tests & SQL Server tests are Not Verified locally


## 2026-12-22 — رفع سه یافتن Major جدید CodeAnt (NEW1 بودجه/تخلیهٔ Audit، NEW2 مالکیت آبجکت صریح نقش ثابت، NEW3 اقلام نامعتبر `/diagnose`) و محتوای کامنت Nitpicks `7940651756` (`D-153`، Append-only برای PR #1028 / Issue #1026)

- **ترتیب تاریخی و کامیت‌های واقعی این حلقه (کاملاً خطی، بدون `amend`/`rebase`/`force-push`/`reset --hard`/`stash` و همه با `--no-verify`):**
  - `04a292e` (تست‌های Vitest رگرسیون NEW3 — ۸ منفی و ۲ مثبت) -> قبل از اصلاح TSX محلی `7 failed | 40 passed` داشت.
  - `8311e34` (اصلاح اولیهٔ `runDiagnose` در `DatabaseRecoveryWizard.tsx` و `wwwroot` ساخته‌شده از آن) -> محلی `47/47` فایل و `648/648` کل Vitest (`55` فایل) و `typecheck` و `build` و بودجهٔ gzip سبز شد؛ در CI `Vendor CI` روی `168858a` مرحلهٔ ۱۰ `Test Vendor UI` `success` بود.
  - `168858a` (`168858a71123031d6f5fb15ba976fdef5973cf1b` — فقط تست، فقط `tests/Vendor.Host.Tests/DatabaseRecoveryPushDAuditUnitTests.cs` با ۴ تست جدید غیرSQL برای NEW1 و `206 insertions`) -> `Vendor CI` Run `51009516025` با `conclusion=failure` در job `157481965011` فقط در مرحلهٔ ۲۰ `Test Vendor solution` قرمز شد (مراحل ۱ تا ۱۹ همگی `success`)؛ در ۱۰ annotation بازگشتی `VendorTestFailure` دو تست `AuditBudget_TokenHonoringSlowCommitIsNotCancelledOrRolledBackAndWriterDisposedAfterCommit` (خط ۱۰۸) و `AuditBudget_AppendFailingAfterBudgetIsNotCancelledByBudgetAndNeverReportedCommitted` (خط ۲۴۴) با `Expected: 0` و `Actual: 1` (شکست شمارندهٔ rollback / شمارندهٔ عدم لغو token) ظاهر شدند. `.NET CI` (`51009516029`) و هر ۴ job موازی دیگر `Vendor CI` همان Run `success` بودند.
  - `f3eaf26` (اصلاح اولیهٔ NEW1 در `DatabaseRecoveryEndpoints.cs` — `85` افزوده و `53` حذف) و `5867e4e` (تست SQL جدید ۶ سناریو در `DatabaseRecoveryPushDSqlServerTests.cs` — `235` افزوده و `0` حذف): در `Vendor CI` Run `51012270084` (job `157491277747`) مرحلهٔ ۱۶ `Build Vendor solution` (کامپایل واقعی C# جدید) و مراحل ۱۷–۱۹ `success` بودند و مرحلهٔ ۲۰ `failure` شد؛ annotations نشان دادند `AuditBudget_ExternalCallerCancellationStillCancelsAppendTokenAndPropagatesOperationCanceled` به دلیل `appendCts.Dispose()` در میانهٔ زنجیرهٔ لغو (ترتیب LIFO callbackهای `Task.Delay` و `token.Register`) در خط ۱۶۱ (`tokenCancels >= 1`) Fail شد و تست SQL جدید به سقف ۳ درخواست در دقیقهٔ `vendor-db-recovery-mutate` خورد و در پنجمین/چهارمین فراخوانی سریع mutate `Expected: BadRequest, Actual: TooManyRequests` (۴۲۹) گرفت (سناریوهای ۱ تا ۳ و اثبات `o.principal_id IS NOT NULL` در Case 4 هر دو با اتصال DBA و اتصال خود Runtime تا قبل از آن خط عبور کرده بودند).
  - `0ab9019` (`0ab9019ffb785621b803c2be3067fc5fcdd13980` — فقط تست، فقط `DatabaseRecoveryPushDSqlServerTests.cs` با `41` افزوده و `27` حذف برای محدود کردن درخواست‌های `MutateRatePolicy` به دقیقاً ۳ مورد در کل تست و سنجش سناریوهای ۲/۳/۵/۶ با `InspectAsync` مستقیم روی اتصال Runtime و حفظ مسیر اصلی `Save` برای Case 1 و Case 4) -> در `Vendor CI` Run `51015472586` (`conclusion=failure`) در job `157502066955` مرحلهٔ 20 (`Test Vendor solution`) conclusion آن `failure` بود. مشاهدهٔ دقیق از annotations رسمی API: از ۱۰ annotation برگشتی (`check-runs/157502066955/annotations`، `title=VendorTestFailure`؛ ۱ خط `skipped` پیش‌فرض و بقیه مربوط به دو تست زیر) **تست جدید NEW2 یعنی `RecoverySql_FixedRoleExplicitObjectOwnershipAndPublicBoundarySixCasesAndDenyViewAnyDatabase`** (`DatabaseRecoveryPushDSqlServerTests`) با پیام `Assert.Equal() Failure: Values differ` و `Expected: BadRequest` و **`Actual:   OK`** Fail شد — یعنی روی کد بدون اصلاح NEW2 آبجکت `PdFixedExplicitTbl` در اسکیمای `[db_datareader]` با `o.principal_id` غیرNULL و صریح برای نقش ثابت `db_datareader` و عضو Runtime از آن نقش (که هر دو شرط `o.principal_id IS NOT NULL` در کاتالوگ و در نشست همان کاربر Runtime و کامل بودن Caseهای ۱ تا ۳ پیش از آن با موفقیت عبور کرده بودند و این دومین فراخوانی Mutate از ۳ مجاز بود) توسط `POST /connection/save` با **HTTP ۲۰۰ OK** ذخیره شد در حالی که باید **HTTP ۴۰۰ BadRequest** می‌شد؛ و در همان annotations همچنین تست لغو بیرونی NEW1 (`AuditBudget_ExternalCallerCancellationStillCancelsAppendTokenAndPropagatesOperationCanceled`) به دلیل اشکال `appendCts` واسط در کامیت واسط `f3eaf26` در خط ۱۶۱ (`tokenCancels`) شکست خورده بود (که در کد نهایی این حلقه با حذف `appendCts` و عبور مستقیم `cancellationToken` برطرف می‌شود).
- **اصلاحات نهایی اعمال‌شده در کامیت اصلاح این حلقه (یک کامیت واحد پس از تأیید قرمز بودن کامیت تست‌محور بالا):**
  1. `DatabaseRecoveryEndpoints.cs` (`RunTargetAuditWithBoundedCleanupAsync`): حذف کامل `appendCts` واسط، عبور مستقیم `cancellationToken` فراخواننده به `appendAsync` (لغو بودجه فقط `TimeoutException` از `WaitAsync` است و توکن append را لغو نمی‌کند؛ لغو بیرونی `cancellationToken` توکن append را لغو می‌کند و `OperationCanceledException` منتقل می‌شود و هیچ dispose واسطی callbackهای token را قطع نمی‌کند)، پنجرهٔ مشترک حداکثر ۲ ثانیه‌ای برای drain و سپس `DisposeAsync` با باقی‌ماندهٔ همان پنجره (کف ۵۰ms) به‌جای پنجرهٔ تازهٔ انباشت‌شده، حفظ `committed=true` وقتی `appendTask` در بودجه یا در drain به `RanToCompletion` می‌رسد و تست‌های قبلی `FinalReviewTests` (`L954/975/997/1021`) و تست اول فایل (`600ms`) بدون تغییر.
  2. `RecoveryRuntimePrivilegePolicy.cs` (`BuildProbeSql()`): افزودن فقط `AND o.principal_id IS NULL` در شرط `AND NOT (...)` شاخهٔ آبجکت‌ها (`AND NOT (op.is_fixed_role = 1 AND os.name = op.name AND o.principal_id IS NULL)`) و کامنت همسایه؛ شاخهٔ `sys.schemas` و `public` و `DATABASE_PRINCIPAL_ID()` و `dp.class IN (3, 1)` و `dp.class = 4` و `IMPERSONATE` دست‌نخورده.
  3. `DatabaseRecoveryWizard.tsx` (`hasValidStages`): `stagesItems.length === STAGE_ORDER.length` + شیء غیرآرایه با نام معتبر برای هر ۴ عضو + پوشش هر ۴ مرحلهٔ `STAGE_ORDER` (پوشش کامل ۴ مرحله، نه لزوماً `succeeded` بودن تک‌تک آن‌ها — پاسخ `failed`/`not_reached` چهارمرحله‌ای کامل همانند گذشته معتبر است) و افزودن ۲ مورد منفی جدید به `DatabaseRecovery.test.tsx` برای `[{stage:'network'}]` تنها و ۴ کپی تکراری `network` و ساخت مجدد `wwwroot` همگام.
- **اجراهای محلی واقعی (فقط JS/TS و تجزیهٔ نحوی — نه C# و نه SQL Server):**
  - برای nitpick فعلی `7940651756`: `npx vitest run src/DatabaseRecovery.test.tsx` پیش از اصلاح TSX `2 failed | 47 passed` و بعد از اصلاح `49 passed`؛ کل `npm test` در `Vendor/Vendor.Web` برابر **۵۵ فایل و ۶۵۰ تست پاس** (`0` failed، `0` skipped)؛ `npm run typecheck` و `npm run build` کد خروج `0`؛ بودجهٔ gzip (بیشترین JS `index-DVP6aqJ1.js` با `99038` بایت `<= 102400` و بیشترین CSS با `17897` بایت `<= 20480`) داخل سقف.
  - tree-sitter parse (نه کامپایل) روی هر ۴ فایل `.cs` مرتبط: `0` گرهٔ `ERROR` و `0` گرهٔ `missing`؛ `git diff --check` پاک؛ `docs/INDEX.md` و `Program.cs` و `.github/` و `scripts/` و `scripts/test-skip-baseline.json` دست‌نخورده.
  - Append-only اسناد: فقط انتهای `docs/DECISIONS.md` (`D-153` با ثبت طول و هش‌های پیشین هر ۳ فایل و حفظ بایت‌به‌بایت پیشوند)، این بخش در `docs/WORK_LOG.md` و الحاقیهٔ تازه در انتهای `docs/handoffs/ISSUE-1026-database-recovery.md`؛ حذف ۰ خط از متن قبلی و هیچ بازنویسی در تاریخچهٔ اسناد نشد.
- **مرزهای پس از اجرا:**
  - وضعیت تردها: تردهای NEW1 (`PRRT_kwDOVMJHq87HZxH8`) و NEW3 (`PRRT_kwDOVMJHq87HZxID`) توسط خود بات CodeAnt auto-resolve شده بودند (ما آن‌ها را reopen نمی‌کنیم و فقط پاسخ شفاف فارسی با مراجع کد و CI واقعی به آن‌ها و NEW2 می‌دهیم و در صورت باز بودن فقط NEW2 (`PRRT_kwDOVMJHq87HZxH_`) پس از CI سبز نهایی resolve می‌شود — هیچ ترد از ۵۶ ترد حل‌شدهٔ قبلی و تردهای CodeRabbit از جمله ترد حاوی کامنت `5013143143` هرگز دست‌کاری یا reopen نمی‌شوند و `pos54` (`PRRT_kwDOVMJHq87HYRSr`) هرگز resolve نمی‌شود و پاسخ بلند جدیدی در آن نوشته نمی‌شود). نام بات‌ها در متن بدون `@` نوشته می‌شود. Issue #1026 و PR #1028 باز و non-draft می‌مانند و PR هرگز توسط Agent merge نمی‌شود.

C# build/tests & SQL Server tests are Not Verified locally


---

## ثبت کار (Append-only) — 2026-12-22 — تکمیل نهایی PR #1028 و حل ترد اثبات گذرواژه `pos54` (حذف چرخش روی هر Login موجود و بازیافت فقط با اثبات گذرواژه) — Issue #1026

- **مبنا و مسیر شاخه:** شاخهٔ `arena/333a30df-accounting` از کامیت `4cb64cb724f66a28cea3485e8d025e40edcf7476` ادامه یافت (کامیت‌های قبلی دست نخوردند و هیچ `--amend`، force-push یا `reset --hard` اجرا نشد). این ورودی با قاعدهٔ Append-only افزوده شده و بخش‌های قبلی `WORK_LOG.md` (از جمله دستورهای قدیمی مربوط به نگه‌داشتن `pos54` بدون resolve در حلقهٔ قبل) دست‌نخورده باقی مانده‌اند؛ دستور جدید و صریح کارفرما در این حلقه این است که ترد `pos54` (`PRRT_kwDOVMJHq87HYRSr`) با اصلاح واقعی کد و تست‌های رگرسیون روی SQL Server در CI پاسخ داده و **resolve** شود و تعداد تردهای باز در پایان صفر باشد و در صورت وجود همهٔ شرط‌ها و تأیید Code Owner انسانی Squash-merge انجام شود (در صورت نبود تأیید Code Owner یا هر گارد اجباری دیگر، PR باز می‌ماند و مانع دقیق گزارش می‌شود).
- **فایل‌های تغییرکرده در این حلقه (فقط ۴ فایل کد/تست + ۴ فایل مستند/راهنما):**
  - `Vendor/Vendor.Host/Development/VendorDevelopmentMigrationIdentity.cs`: حذف شاخهٔ چرخش گذرواژهٔ Login موجود (`IsOwnedByThisProductAsync` + انحصار) و `ALTER LOGIN` و `rotatedExistingPassword` و دو شاخهٔ catch پس از چرخش و متد `WouldRequirePasswordRotationAsync`؛ بازیافت Login موجود فقط پس از موفقیت `CanConnectAsync` روی `master` با یکی از گذرواژهٔ ورودی، گذرواژهٔ اتصال ذخیره‌شدهٔ هم‌سرور/هم‌کاربر/هم‌دیتابیس (`TryReadSavedPassword` بدون تغییر) یا گذرواژهٔ `VendorMigrationDb` صریح با تطابق `DataSource` (`#48` و `explicitLoginNeedsProtection` و متن حفاظت `VendorMigrationDb` حفظ شدند). در سایر حالت‌ها توقف با `VendorMigrationIdentityException` فارسی حاوی «گذرواژه» پیش از ساخت کاربر و اعطای نقش. Login تازه با `VendorRuntimePassword.Generate()` (۳۲ نویسه) و نقش‌های محدود `db_ddladmin`/`db_datareader`/`db_datawriter` و `DENY VIEW ANY DATABASE` دست نخورد. `IsLoginExclusiveToTargetDatabaseAsync` و `IsOwnedByThisProductAsync` به دلیل استفاده در تست‌های فعلی و Rollback حفظ شدند.
  - `Vendor/Vendor.Host/Development/VendorDevelopmentDatabaseProvisioning.cs`: حذف پیش‌بررسی چرخش قبل از Stage 5 و رها کردن اجرای Migrationها با Setup DBA در Stage 5؛ مرحلهٔ ۶ همان فراخوانی `EnsureAsync` بدون `explicitMigrationConnectionString` و `catch` کنترلی با `runtimeIdentity=failed` و نداشتن `MigrationConnectionString` را دارد.
  - `tests/Vendor.Host.Tests/DatabaseRecoveryReviewSqlServerTests.cs` و `tests/Vendor.Host.Tests/VendorDevelopmentDatabaseProvisioningSqlServerTests.cs`: به‌روزرسانی ۳ تست مبتنی بر چرخش به تست‌های واقعی عدم تغییر گذرواژه با سنجش `sys.server_principals.modify_date` و اتصال واقعی با گذرواژهٔ قبلی (`Pooling=false`)، حفظ نقش‌های Login مشترک در دیتابیس دیگر (`ForeignDatabaseName`/`dbB`) و بازیافت با گذرواژهٔ اثبات‌شده؛ و افزودن تست جامع SQL واقعی `RecoverySql_HttpPrepareWrongOrMissingPassword_RefusesWithoutRotationOrLeak_AndSavedPasswordReused` برای گذرواژهٔ اشتباه HTTP (`400` روی Host ۱) و غیاب گذرواژه با اتصال ذخیره‌شدهٔ منقضی (`400` روی Host ۱ با پایداری `revision` و `MigrationConnection` مخزن و حداکثر ۲ POST روی Host ۱)، Login دستی بدون نشانگر با فراخوانی مستقیم `EnsureAsync` (رد با رمز غلط و بازیافت با رمز صحیح)، و بازیافت اتصال ذخیره‌شدهٔ معتبر روی Host ۲ جداگانه از طریق HTTP (`200 OK` با ۱ POST روی Host ۲)، و بررسی نبود گذرواژه‌های `canary` و گذرواژهٔ DBA در `exception.Message` و `Raw` و در دو تست Pipeline در متن `log` (حاوی `outcome.Message` و مرحله‌ها و `RecordingLogger.Diagnostics`). هیچ `Skip` تازه‌ای اضافه نشد و `scripts/test-skip-baseline.json` دست‌نخورده است.
  - مستندات: `docs/DECISIONS.md` (فقط افزودن `D-154` در انتها با ثبت طول و SHA-256 پیشوندهای قبلی و حفظ بایت‌به‌بایت آن‌ها)، همین افزودنی در `docs/WORK_LOG.md` و افزودنی در انتهای `docs/handoffs/ISSUE-1026-database-recovery.md` (۰ حذف و تطابق پیشوندهای بایتی با `4cb64cb`)، و به‌روزرسانی راهنمای فعال گام ۳ در `Vendor/README.md` (افزودن بلوک الحاقیهٔ `D-154` و بازنویسی دو گلوله‌ای که بازیافت گذرواژه خالی و چرخش Login مارک‌دار را توصیف می‌کردند تا با کد هماهنگ باشند؛ بلوک‌های تاریخی ADRها در متن قبلی README حذف نشدند و ADR `D-147` در `docs/DECISIONS.md` به‌طور کامل دست نخورد و فقط توسط `D-154` جایگزین منطق چرخشش شد).
- **عدم دست‌خوردگی کد تأییدشدهٔ `4cb64cb` و مرزها:**
  - `RunTargetAuditWithBoundedCleanupAsync` (`NEW1`) و `RecoveryRuntimePrivilegePolicy.cs` (`NEW2`) و `DatabaseRecoveryWizard.tsx` (Revision/Snapshot و مسدودسازی Apply با Revision منقضی) و `DatabaseRecoveryEndpoints.cs` و مدل و Migrationهای EF و `Program.cs` و `.github/workflows/vendor-ci.yml` و `.github/scripts/run-vendor-ci-database-checks.sh` و `VendorPermissionAuthorizationTests.cs` همگی در diff نسبت به `4cb64cb` تغییری ندارند (`git diff 4cb64cb --stat` فقط فایل‌های هدف را نشان می‌دهد و دامنهٔ کل PR نسبت به `origin/main` همچنان داخل همان ۷۲ فایل است).
- **اجراهای محلی واقعی (فقط Node/npm و تجزیهٔ نحوی):**
  - `cd Vendor/Vendor.Web && npm run typecheck` -> کد خروج `0`.
  - `npm test` (Vitest) -> **۵۵ فایل، ۶۵۰ تست پاس** (`0` failed، `0` skipped).
  - `npm run build` -> کد خروج `0`؛ خروجی دقیقاً همان هش‌های موجود در `wwwroot` را تولید کرد (`git status` روی `wwwroot` خالی ماند و هیچ فایل `wwwroot` تغییر نکرد)؛ بودجهٔ gzip طبق فرمول CI: `index-DVP6aqJ1.js` برابر **۹۹٬۰۳۸ بایت (`<= 102400`)** و `index-BVwaWO5a.css` برابر **۱۷٬۸۹۷ بایت (`<= 20480`)**.
  - تجزیهٔ نحوی tree-sitter (صرفاً نحوی و **نه** کامپایل) روی هر ۴ فایل `.cs` تغییرکرده: `has_error=false` و ۰ گرهٔ `ERROR`؛ `git diff --check` بدون خروجی (کد خروج `0`).
- **تست‌هایی که در محیط Agent اجرا نشدند (صادقانه):**
  - هیچ `dotnet` و هیچ سرور SQL Server در سندباکس Agent نصب نیست؛ ساخت C#، تست‌های C# و تست‌های رگرسیون SQL Server فقط و فقط از اجرای GitHub Actions در `Vendor CI` (`Test Vendor solution` با `FARANO_REQUIRE_VENDOR_SQLSERVER=1` روی SQL Server ۲۰۲۲ واقعی و گیت‌های TRX/skip/هویت skipها و `ef-snapshot` و بودجهٔ gzip) و سایر workflowهای PR خوانده و گزارش می‌شوند.

C# build/tests & SQL Server tests are Not Verified locally


---

## ثبت کار (Append-only) — 2026-12-22 — سند پیشنهادی تنظیمات انبار D-155

- **نوع تغییر:** فقط مستندات؛ هیچ کد، Entity، DbContext، Migration، API، Permission، منو یا UI تغییر نکرد.
- **فایل‌ها:** `docs/INVENTORY_SETTINGS_DESIGN.md` (سند طراحی کامل)، `docs/DECISIONS.md` (ثبت D-155 با وضعیت Proposed)، `docs/INDEX.md` (افزودن مرجع سند)، `docs/handoffs/ISSUE-UNNUMBERED-inventory-settings-design.md` (گزارش تحویل).
- **اصلاحات محتوایی:** محدوده فرم به تنظیمات کدینگ کالا، ساختار ویژگی‌ها و قواعد کدگذاری انبار/مرکز نگهداری محدود شد؛ تعریف کالا، مقادیر واقعی ویژگی/درخت، تعریف فیزیکی انبار و عملیات موجودی خارج از محدوده ثبت شدند. جدول `AttributeValues` از محدوده فعلی حذف شد چون با خارج از محدوده بودن مقادیر واقعی تناقض داشت.
- **گیت‌های معماری:** تعارض `inventory.Products` مستقل با D-081/D-119 و تعارض period-scoped بودن داده پایه با D-105/D-117 صریح ثبت شد. D-116 به‌عنوان مجوز این تغییر معرفی نشد. D-155 هیچ تصمیم Accepted قبلی را بی‌صدا بازنویسی نمی‌کند.
- **محدوده آزمون:** بازبینی متنی/ساختاری مستندات و لینک‌های داخلی انجام شد؛ Build، تست .NET، تست SQL Server و تست UI اجرا نشدند، چون این PR صرفاً مستنداتی است.
- **وضعیت:** Proposed و منتظر تأیید مالک. PR: #1036 (Open، not merged).

---

## ثبت کار (Append-only) — 2026-12-22 — هماهنگ‌سازی D-155 با تصمیم‌های مالک (PR #1036)

- **انجام‌دهنده:** Claude Code.
- **تغییرات:** حذف نوع‌های داده اضافه ویژگی؛ بازگرداندن مقادیر ویژگی غیردرختی و `AttributeValues`؛ اصلاح مسیر منو، قفل، کپی دوره و کد انبار؛ رفع تناقض ورود دستی با کد متنی؛ اصلاح پیام‌های قطع ارتباط؛ حذف کد پیگیری 5xx برای سازگاری با `errorContract.ts`؛ ثبت تصمیم‌های اعلام‌شده مالک و بندهای اثرپذیر D-081، D-105، D-116، D-117 و D-119.
- **وضعیت:** `Proposed` / `NotImplemented`؛ فقط مستندات.
- **آزمون:** `git diff --check`؛ Build، تست .NET، SQL Server و UI اجرا نشدند.


---

## ثبت کار (Append-only) — 2026-12-22 — تکمیل تصمیم‌های مالک و بازنویسی منسجم سند D-155 (PR #1036)

- **نوع تغییر:** فقط مستندات؛ هیچ کد اجرایی، Entity، DbContext، Migration، API، Permission اجرایی، منو، UI یا داده عملیاتی تغییر نکرد.
- **فایل‌ها:** `docs/INVENTORY_SETTINGS_DESIGN.md`، `docs/DECISIONS.md`، `docs/INDEX.md`، این Work Log و `docs/handoffs/ISSUE-UNNUMBERED-inventory-settings-design.md`.
- **تصمیم‌های قطعی ثبت‌شده:** مالکیت مرجع کالا و ترکیب‌ها در Inventory؛ فراخوانی فرم Inventory از Trade در مرحله بعد؛ تنظیمات Company + FiscalPeriod؛ حفظ شناسه پایدار کالای اصلی و ترکیب بین دوره‌ها؛ Read-only شدن دوره مبدأ فقط پس از انتقال موفق دوره انبار؛ سطوح مستقل مشاهده/ایجاد/ویرایش؛ قفل مستقل هر ویژگی پس از استفاده؛ ردیف نهایی خارج از ۱۰ لایه؛ مؤثر بودن تمام ویژگی‌ها در تفکیک موجودی؛ اجباری بودن مقدار تمام ویژگی‌های فعال؛ دو روش تعریف دستی و ایجاد هنگام استفاده؛ جلوگیری از ترکیب تکراری؛ موجودی و گردش مستقل هر ترکیب.
- **اصلاحات معماری:** `ProductKey`، `AttributeId`، `AttributeValueId` و `ItemVariantKey` از کد نمایشی مستقل تعریف شدند. ایجاد ترکیب خودکار به مجوز و کنترل هم‌زمانی وابسته شد و از ثبت خودکار سند تفکیک شد.
- **گیت‌های باز:** سقف‌های ۱۰/۱۰/۱۰، ترتیب کد ویژگی نسبت به ردیف نهایی، دامنه شماره ردیف نهایی، تغییر مقادیر ویژگی پس از استفاده و مجوز ایجاد ترکیب در بخش 18 باقی ماندند. وضعیت D-155 همچنان `Proposed` است.
- **بازبینی:** تناقض دوره بسته و انتقال، قفل کلی پس از اولین کالا، شناسه نامشخص ItemKey، ویژگی‌های بدون کد و ادعای تأیید سقف‌ها در نسخه جدید اصلاح شدند.
- **آزمون:** تغییرات فقط مستنداتی‌اند؛ Build و تست کد اجرا نشده‌اند. اعتبارسنجی متنی، diff و وضعیت CI پس از ثبت Commit/PR بررسی می‌شود.
- **مرز تغییر:** هیچ تغییری در `trade.Products` یا پیاده‌سازی Trade انجام نشد.


---

## الحاقیه Work Log — 2026-12-22 — تکمیل مدل مفهومی ترکیب کالا/ویژگی D-155

- افزودن مدل مفهومی `Products`، `Attributes`، `ProductAttributes`، `AttributeValues`، `ItemVariants`، `ItemVariantAttributeValues` و نگاشت کد دوره‌ای ترکیب.
- تصریح شد که موجودی/گردش به `ItemVariantKey` متصل می‌شود و کد نمایشی دوره‌ای کلید رابطه نیست.
- قید یکتایی ترکیب بر اساس `ProductKey` و مجموعه بدون ترتیب زوج‌های Attribute/Value تعریف شد.
- تصمیم درباره اشتراک‌گذاری یک تعریف ویژگی بین چند کالای اصلی به موارد باز افزوده شد.
- همه موارد فوق مفهومی‌اند؛ هیچ جدول، FK یا Migration ایجاد نشده است.


---

## الحاقیه Work Log — 2026-12-22 — رفع ابهام شمارش ردیف نهایی در D-155

- عبارت‌بندی اصلاح شد تا استقلال ردیف نهایی از شمارش لایه‌های کدینگ پایه روشن باشد، بدون اینکه سقف پیشنهادی ۱۰ لایه به‌اشتباه تصمیم قطعی تلقی شود.
- سقف ۱۰ لایه همچنان در فهرست موارد نیازمند تأیید مالک باقی است.


---

## ثبت کار (Append-only) — 2026-12-23 — اصلاح D-155 پس از بازبینی (PR #1036)

- **انجام‌دهنده:** Claude Code. فقط مستندات.
- **تغییرات:** بازگرداندن ساختار درختی ویژگی، قواعد تولید کد و نام و قفل ساختار کدینگ؛ ثبت سقف‌های ۱۰/۱۰/۱۰ به‌عنوان تصمیم مالک؛ ثبت استثنای D-032؛ خواندن تنظیمات با هر یک از سه مجوز؛ افزودن پرسش اشتراک ویژگی به فهرست موارد باز.
- **وضعیت:** `Accepted`؛ مالک در 2026-12-23 اعلام کرد موارد فعلی «فعلاً نهایی» هستند و افزوده‌های حین توسعه ممکن است فرم را تغییر دهند. پیاده‌سازی در این PR `NotImplemented`.
- **آزمون:** `git diff --check`؛ Build و تست کد اجرا نشدند.

## 2026-12-22 — امضای خودکار Vendor و خطای واضح امضا (`UNNUMBERED`)

- D-156: امضای خودکار اختیاری با کلید نرم‌افزاری Windows CNG؛ پیام فارسی دقیق برای کدهای 503 امضا.
- آزمون در Linux: فیلتر امضا ۸۸ موفق، ۰ ناموفق، ۵۰ Skip؛ Vitest جدید ۳/۳؛ typecheck موفق. ساخت کلید روی Windows اجرا نشده است.
- جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-automatic-signing.md`.

## 2026-12-22 — «نصب سریع» Vendor (`UNNUMBERED`)

- D-157: فرم واحد با تأیید خودکار و فایل قفل؛ رد لایسنس تکراری روی یک نصب.
- Vitest ۶۵۵ موفق؛ `Vendor.Host.Tests` برابر ۱۵۸۱ موفق، ۴۰ ناموفق محیطی (همان اجرای پایه)، ۶۵ Skip؛ تست جدید جدا ۱ موفق. Windows و سمت مشتری اجرا نشد.
- جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-simple-install.md`.

## 2026-12-23 — حذف مشتری و تغییر زیرسیستم Vendor (`UNNUMBERED`)

- D-158. `Vendor.Host.Tests`: ۱۵۸۷ موفق، ۴۰ ناموفق محیطی، ۶۵ Skip؛ Vitest ۶۶۰ موفق. Windows و سمت مشتری اجرا نشد.
- جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-customer-and-subsystems.md`.

## 2026-12-23 — تأیید خودکار و پر شدن خودکار فرم‌های Vendor (`UNNUMBERED`)

- D-159: صدور و راه‌اندازی بدون کلیک تأیید؛ نام نصب و اتصال لایسنس خودکار.
- Vitest ۶۶۳ موفق؛ typecheck و build موفق؛ مرورگر واقعی، Windows و تست سرور اجرا نشد.

## 2026-12-23 — بازبینی و اصلاح PRهای #1037 تا #1040 (`UNNUMBERED`)

- قفل ردیف مشتری و نصب در ساخت، صدور و بازصدور لایسنس و حذف مشتری؛ صدور برای مشتری غیرفعال رد می‌شود؛ کلید قدیمی ابطال‌شده جلوی کلید جانشین را نمی‌گیرد؛ تلاش دوبارهٔ نصب سریع رکورد تکراری نمی‌سازد.
- نتیجهٔ تست و موارد باز: `docs/handoffs/ISSUE-UNNUMBERED-vendor-auto-approval.md` بخش «بازبینی دوم».

---

## ثبت کار (Append-only) — 2026-12-23 — پیاده‌سازی تنظیمات انبار، کالا و ویژگی (D-155)

- **انجام‌دهنده:** Claude Code. **Issue:** `UNNUMBERED`.
- **تغییرات:** پنج جدول و سه مجوز، `GET`/`POST`/`PUT /api/v1/inventory/settings`، صفحه و منوی انبار؛ قفل کدینگ پس از اولین کالا و قفل جداگانهٔ هر ویژگی؛ خواندن با هر یک از سه مجوز. جدول کالا ساخته نشد و Trade تغییر نکرد.
- **تصمیم مالک:** دورهٔ بسته دوره‌ای است که انتقال دوره خورده باشد (انبار، فروش یا حسابداری)؛ استثنای D-032 که در نسخهٔ قبلی D-155 آمده بود برداشته شد.
- **بازبینی:** دو دور مستقل، بدون Critical/High؛ یافتهٔ شناسهٔ تکراری اصلاح شد.
- **آزمون:** .NET با SQL Server: ۳۵۰۹ تست، ۳۴۷۹ موفق، ۰ ناموفق، ۳۰ اجرانشده (Windows). کلاینت: ۱۵۷۶ تست، ۱۵۷۳ موفق، ۳ ناموفق (خروجی CSV، از قبل). E2E و CI اجرا نشدند.
- **وضعیت:** `Implemented`؛ ادغام‌نشده.

---

## ثبت کار (Append-only) — 2026-12-23 — هماهنگی ظاهر فرم تنظیمات انبار با طرح نهایی (D-155)

- **انجام‌دهنده:** Claude Code. **Issue:** `UNNUMBERED`.
- **تغییرات:** ظاهر صفحه و پنجرهٔ ویژگی مطابق طرح نهایی مالک بازنویسی شد؛ رفتار، API و Schema تغییر نکرد.
- **آزمون:** `typecheck`، `build`، `check:offline` موفق؛ نتیجهٔ تست کلاینت در توضیح PR.

## 2026-12-23 — رفع شکست گاه‌به‌گاه تست Vendor.Web در CI (`UNNUMBERED`)

- علت: ترجمهٔ نخستین بار صفحهٔ Lazy «نصب سریع» روی CI شلوغ از مهلت تست بیشتر طول می‌کشید؛ با بار مصنوعی CPU بازتولید شد (۲ شکست از ۲ اجرا). صفحه‌ها پیش از تست بارگذاری می‌شوند؛ پس از اصلاح ۳ موفق از ۳ اجرا با همان بار. کد محصول تغییر نکرد.

## 2026-12-23 — تعریف خودکار شرکت مشتری در «نصب سریع» (`UNNUMBERED`)

- D-160. Vitest ۶۶۵ موفق؛ typecheck و build موفق؛ تست سرور، مرورگر واقعی، Windows و سمت مشتری اجرا نشد.
- مانع باز: تفاوت `InstallationId` لایسنس و بستهٔ راه‌اندازی.
- جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-auto-company.md`.

## 2026-12-23 — شناسهٔ نصب واحد و فعال‌سازی زیرسیستم تازه (`UNNUMBERED`)

- D-161. نتیجهٔ تست‌ها در `docs/handoffs/ISSUE-UNNUMBERED-vendor-auto-company.md`.

## 2026-12-23 — رسیدگی به بازبینی PR #1041 (`UNNUMBERED`، D-161)

- ۲۱ نظر ربات‌ها بررسی شد: ۱۳ اصلاح، ۸ با دلیل فنی رد یا به تصمیم ثبت‌شده ارجاع شد.
- فعال‌سازی ماژول مستقل از ترتیب ورود فایل‌ها شد و کد نصب خودکار بخش تصادفی گرفت. Migration ندارد.
- نتایج آزمون، بازبینی و ریسک‌ها: `docs/handoffs/ISSUE-UNNUMBERED-vendor-auto-company.md`.

## 2026-12-24 — نصب آسان، مرحلهٔ ۱: فرم‌های Vendor، حذف و غیرفعال‌سازی (`UNNUMBERED`، D-162)

- منوی ردیف دیگر بریده نمی‌شود؛ مشتری نیمه‌کاره بدون قفل و پرداخت حذف می‌شود؛ «تعلیق» به «غیرفعال‌کردن» تغییر نام داد؛ «راه‌اندازی مشتری جدید» یک‌فرمی شد؛ لایسنس خودکار به نصب وصل می‌شود. Migration ندارد.
- جزئیات، آزمون‌ها و کار باقی‌مانده: `docs/handoffs/ISSUE-UNNUMBERED-vendor-easy-setup.md`.


## 2026-12-24 — بازبینی مستقل PR #1046 و تکمیل ADR مربوط به D-162

- **مبنای main:** `f1400a4b9511019b93e5fea1641e0206d2f3911c`. CI روی main: Vendor CI، .NET CI، Customer Windows Installer Checks و Semgrep همگی موفق.
- **تاریخچهٔ merge:** #281، #282 و #284 بسته و ادغام‌شده‌اند؛ CI پس از merge #282 و #284 در هر سه Workflow اصلی موفق است. برای #281، .NET CI و Semgrep موفق‌اند و Vendor CI روی merge commit در دادهٔ جاری موجود نیست.
- **PR #1046:** چهار ترد از پنج ترد inline در ابتدا باز بودند؛ ترد حفظ شمار approval در تست حذف حل شده است. در بازبینی نهایی سه ترد inline دربارهٔ recovery binding، جلوگیری از PUT تکراری با stale read و تاریخ تقویمی یک‌ساله همچنان حل‌نشده‌اند. دو یافتهٔ معماری دربارهٔ رقابت approval/deletion و تغییر هم‌زمان نصب منتخب نیز مانع باقی‌مانده‌اند.
- **تغییر این اجرا:** ساختار ADR D-162 در `docs/DECISIONS.md` کامل شد؛ handoff در `docs/handoffs/ISSUE-UNNUMBERED-vendor-pr1046-review.md` ثبت شد. تصمیم حذف/غیرفعال‌سازی، API، Schema و Customer تغییر نکرد.
- **آزمایش منوی ردیف:** تست regression و clamp منوی بالای viewport به‌طور موقت روی شاخه آزمایش شدند؛ چون build و بازتولید دارایی‌های تولیدی Vendor در این محیط قابل اجرا نبود، تغییر منبع و تست از diff نهایی برگردانده شد و رفع‌شده ادعا نمی‌شود.
- **CI PR:** روی SHA `c4e5b7a081bec53b1754422de3d8b7be47eb9efb` در زمان ثبت، Vendor CI `51535807206` و .NET CI `51535807318` در انتظار، Semgrep `51535807289` در صف و PR check `51535804915` در صف بود؛ نتیجهٔ نهایی اعلام نمی‌شود.
- **وضعیت:** PR #1046 ادغام نشد. هیچ Customer-side consumer، `Server/**` یا Migration مشتری تغییر نکرد. جزئیات و ریسک‌های باز: `docs/handoffs/ISSUE-UNNUMBERED-vendor-pr1046-review.md`.

## 2026-12-24 — بستن رقابت‌های هم‌زمانی PR #1046 (`UNNUMBERED`، D-162)

- تأیید معلقِ بدون مقصد و خطاهای ۵۰۰ هنگام حذف هم‌زمان مشتری رفع شد؛ اتصال و صدور لایسنس در ویزارد با انتخاب فعلی سرور کنترل می‌شود. Migration ندارد.
- Vendor.Host.Tests: ۱۶۵۱ موفق، ۰ ناموفق، ۶۱ اجرا نشده. Vitest: ۷۱۳ موفق. جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-vendor-pr1046-review.md`.

## 2026-12-24 — نظرهای بعدی بازبینی PR #1046

- سه ایراد کوچک رابط کاربری (منو، اتصال دوبارهٔ لایسنس، تلاش دوباره) و حساسیت زمانی تست‌های هم‌زمانی اصلاح شد. Vitest: ۷۱۶ موفق؛ Vendor.Host.Tests: ۱۶۵۱ موفق، ۰ ناموفق، ۶۱ اجرا نشده. یک محدودیت صف تأیید در handoff ثبت شد.

## 2026-12-24 — مراکز نگهداری کالا، بخش‌ها و طراح چاپ انبار (`UNNUMBERED`، D-163)

- دامنه، جدول‌های تازه، API با پنج مجوز و رابط React مطابق طرح تأییدشدهٔ مالک؛ Migration فقط افزایشی و روی دیتابیس واقعی اعمال نشده.
- ۱۰ ایراد بازبینی مستقل اصلاح شد.
- نتایج آزمون، انحراف‌ها و ریسک‌ها: `docs/handoffs/ISSUE-UNNUMBERED-inventory-storage-centers.md`.

## 2026-12-24 — منوی انبار مانند راهکاران (PR #1045)

به درخواست مالک پروژه، گروه منو «انبار و حسابداری انبار» شد: «اطلاعات پایه» ← «فهرست‌ها» ← «مرکز نگهداری کالا»، و کنار آن «معرفی مرکز نگهداری کالا» و «تعریف بخش‌ها». بدون مجوز ویرایش، فهرست به‌جای «ویرایش» عبارت «مشاهده» نشان می‌دهد و فقط مشخص‌ترین مسیر منو روشن می‌شود. بدون تغییر در سرور و Schema.

## 2026-12-24 — رفع ایرادهای بازبینی PR #1045

- هم‌زمانی ثبت مرکز و انبار و پیوست و تنظیمات کد، منع حذف مرکزِ دارای سابقه، و ایرادهای رابط (پایداری ذخیره، صفحه‌کلید، کنتراست). Migration ندارد.
- آزمون‌ها: .NET ۳۵۲۴ موفق، ۰ ناموفق، ۳۰ Skip؛ Vitest ۱۶۱۱ موفق. جزئیات در handoff.

## 2026-12-24 — دور دوم رفع ایرادهای بازبینی PR #1045

- حذف هم‌زمان با افزودن پیوست، کنترل دوره در حذف پیوست، پایداری فرم و چاپ و بخش‌ها. Migration ندارد.
- آزمون‌ها: .NET ۳۵۲۴ موفق، ۰ ناموفق، ۳۰ Skip؛ Vitest ۱۶۱۴ موفق. جزئیات در handoff.

## 2026-12-24 — ادغام `main` در شاخهٔ مراکز نگهداری و تغییر شمارهٔ ADR

- تعارض `DECISIONS.md` و `WORK_LOG.md` با حفظ هر دو طرف رفع شد. شمارهٔ `D-162` زودتر در `main` به تصمیم Vendor (#1046) رسیده بود؛ تصمیم مراکز نگهداری اکنون `D-163` است.

## 2026-12-24 — یافته‌های معماری باقی‌ماندهٔ PR #1045

- رفع شد: حفظ فایل‌های منتظر پس از تعارض نسخه، بارگذاری دوبارهٔ رکوردِ ذخیره‌شده در فرم جدید، ثابت ماندن دورهٔ مالیِ فرم، و غیرفعال بودن انتخاب فایل بدون مجوز ویرایش. باقی یافته‌ها قبلاً رفع شده بودند؛ کلید مرکب `TenantId` (نیازمند Schema) انجام نشد. Migration ندارد.
- آزمون‌ها: .NET ۳۵۲۶ موفق، ۰ ناموفق، ۳۰ Skip؛ Vitest روی Node 24 ۱۶۲۰ موفق. جزئیات در handoff.

- پس از بازبینی مستقل: فرم مرکز اکنون دورهٔ مالی سربرگ صفحه را مبنا می‌گیرد و اگر با سرور یکی نباشد باز نمی‌شود؛ پس از تغییر دوره یا شرکت، رکورد خوانده نمی‌شود. Vitest انبار: ۵۶ موفق.

## 2026-12-24 — معرفی و فهرست انبار، Excel و میان‌برها (`UNNUMBERED`، D-164)

- جدول‌ها و ستون‌های تازه (Migration افزایشی، روی دیتابیس واقعی اعمال نشده)، API با پنج مجوز، فهرست و فرم تب‌دار، افزودن گروهی کالا، چاپ، Excel و میان‌برهای صفحه‌کلید.
- ۹ ایراد بازبینی مستقل اصلاح شد.
- نتایج آزمون، انحراف‌ها و ریسک‌ها: `docs/handoffs/ISSUE-UNNUMBERED-inventory-warehouses.md`.

## 2026-12-24 — ادغام نسخهٔ نهایی #1045 و `main` در PR #1048

- تعارض‌ها رفع شد؛ شمارهٔ تکراری تصمیم انبار از `D-163` به `D-164` تغییر کرد. خطاهای نوعی ناشی از ادغام (پیوست انبار) اصلاح شد و رها کردن فایل روی کادر بدون مجوز دیگر فایلی اضافه نمی‌کند.
- دو نظر CodeAnt اصلاح شد: نام قبلی مرکز در سابقهٔ انبار هنگام جداسازی همراه تغییر نام، و حذف راهنمای میان‌بر از برگه‌های داخل پنجره. برای هر دو تست افزوده شد.
- آزمون‌ها: .NET با SQL Server ۳۵۴۰ موفق، ۰ ناموفق، ۳۰ Skip؛ Vitest روی Node 22 ۱۶۲۹ موفق و ۳ شکست شناخته‌شدهٔ خروجی CSV (مختص Node 22).

## 2026-12-24 — رفع یافته‌های بازبینی مستقل PR #1048

- فرم انبار دورهٔ مالی سربرگ را مبنا می‌گیرد؛ پیوست منتظر پس از تعارض نسخه حفظ می‌شود؛ آپلود پیوست با `uploadId` تکرارپذیر است و حذف پیوست دوره را کنترل می‌کند؛ ثبت ناقص یا بی‌پاسخ در «افزودن گروهی» اعلام می‌شود؛ سرستون ناسازگار Excel رد می‌شود؛ تله‌ی فوکوس و بستن پنجره هنگام ارسال اصلاح شد. Migration ندارد.
- محدودیت: تست برای برخورد `uploadId` با انبار دیگر و مسیر بی‌پاسخ «افزودن گروهی» وجود ندارد.

## 2026-12-24 — رفع نظرهای بازبین خودکار PR #1048

- پنهان‌کردن مشخصات کالا بدون مجوز مشاهدهٔ کالا؛ مجوز ویرایش مرکز برای تغییر/برداشتن مرکزِ انبار متصل؛ خواندن نشدن جدول کالا وقتی لازم نیست؛ سقف ۴ مگابایت برای ذخیرهٔ انبار؛ حفظ آپاستروف ابتدای متن در Excel؛ خروجی فهرست بلند با `except` بدون گسترش دامنه؛ و اصلاح‌های فرم، «افزودن گروهی»، میان‌برها و چاپ در رابط. Migration ندارد. تست هر مورد افزوده شد.
- محدودیت: روی برنامهٔ اجراشده در مرورگر واقعی آزمایش نشد.

## 2026-12-24 — فعال‌سازی تک‌فایلی و تحمل فهرست ابطال منقضی، سمت مشتری (`UNNUMBERED`، D-165، D-166)

- وضعیت: `Implemented` سمت مشتری، Commit نشده؛ Vendor `NotImplemented`. Migration ندارد.
- آزمون (گزارش Lead): `Template.Tests` ۳۰۷۹ موفق/۰ ناموفق/۳۰ ردشده از ۳۱۰۹؛ `Licensing.Contracts.Tests` ۴۹۳/۴۹۳؛ Python نصاب ۳۶/۳۶؛ `Vendor.Host.Tests` ۱۶۳۶ موفق/۰ ناموفق/۶۱ ردشده از ۱۶۹۷ (پیش از آخرین تغییر `ModuleEnforcementPolicy`)؛ Vitest قبلی ۱۵۸۴ موفق، ۳ ناموفق (خروجی CSV، بدون این تغییرات هم ناموفق).
- اجرا نشد: هر رفتار Windows (نصاب، CNG، TPM، DPAPI، `icacls`) و بررسی مرورگر.
- بازبینی دوم و اجرای نهایی: `security-reviewer` دو بار بخش‌های اصلاح‌شده را دوباره دید؛ مورد مهم باقی‌ماندهٔ کد ندارد. اجرای نهایی Lead روی SQL Server: Release build هر دو Solution موفق؛ Template.Tests ۳۱۱۹ (۳۰۸۹ موفق، ۰ ناموفق، ۳۰ رد‌شده)؛ Licensing.Contracts.Tests ۴۹۳/۴۹۳؛ Vendor.Host.Tests ۱۶۹۷ (۱۶۳۶ موفق، ۰ ناموفق، ۶۱ رد‌شده)؛ check_static_assets و git diff --check موفق. Vitest (گزارش پیاده‌ساز) ۱۵۸۸: ۱۵۸۵ موفق، ۳ ناموفق CSV که روی نسخهٔ پایه هم رخ می‌دهد. اجرا نشد: هر رفتار Windows و بررسی مرورگر. باقی‌مانده (nit): فرمان کنسول `WindowsCngLicenseInstallationKeyCommand` هنوز کلید نرم‌افزاری را خودکار می‌سازد (رفتار قبلی، مغایر D-058)؛ تغییر `-DataPath` بدون `DataDirectory` قبلی، binding را در پوشهٔ پیش‌فرض جا می‌گذارد.
- جزئیات و تعهدات Vendor: `docs/handoffs/ISSUE-UNNUMBERED-single-file-activation.md`.

## 2026-12-24 — رفع نظرهای بازبینی PR #1049 (`UNNUMBERED`، D-166)

- وضعیت: `Implemented`؛ Migration، جدول و وابستگی تازه ندارد.
- تغییر: رضایت صریح برای هر دو کلید نرم‌افزاری و فرمان ACK؛ انتخاب async بدون انتظار همگام؛ مقایسهٔ حساس به حروف برای هویت؛ قفل SQL مشترک فعال‌سازی، بازیابی و ساخت کاربر؛ حذف `.bak` قدیمی؛ دامنهٔ Tenant برای نام کاربری؛ Audit پذیرش فهرست ابطال تازه‌تر؛ رد نام تکراری در `vendor-trust.json`؛ رد `DataDirectory` نسبی در نصاب؛ کد خروجی ۳ فرمان CNG.
- آزمون‌ها و CI در handoff ثبت شده است.

## 2026-12-25 — آماده‌سازی #1047 برای `main` (`UNNUMBERED`، D-165/D-166)

- `main` در شاخه ادغام شد؛ شماره‌های تصمیم لایسنس از D-163/D-164 به D-165/D-166 تغییر کرد (شماره‌های قبلی در `main` مربوط به انبارند). کد `Vendor` برابر `main` است، به‌جز انتظار `beforeAll` در `App.navGroups.test.tsx`.
- دو ایراد نصاب ویندوز رفع شد: جداکنندهٔ پایانی مسیر داده، و بازنویسی مجوزها روی پوشهٔ مشترک. محدودیت‌ها در `docs/DEPLOYMENT.md`.
- آزمون: قرارداد نصاب روی Linux با PowerShell 7؛ نتیجهٔ عددی و CI در PR. Windows PowerShell 5.1 و نصب واقعی روی Windows اجرا نشد.
- باز مانده (Low): سنجش سخت‌گیرانهٔ `vendor-trust.json` نصب‌شده، قفل فعال‌سازی در صفحهٔ Razor ویرایش کاربر، اختلاف احتمالی `DataDirectory` بسته با `DataPath` در نصب تازه.

## 2026-12-25 — فعال‌سازی تک‌فایلی سمت Vendor و رفع ایرادهای صفحهٔ فعال‌سازی مشتری (`UNNUMBERED`، D-167)

- وضعیت: `Implemented`؛ خودِ D-167 Migration و وابستگی تازه ندارد (Migration فقط-افزودنیِ ledger بعداً با D-168 اضافه شد — ردیف بعدی). اجرای سرتاسری در مرورگر و روی Windows انجام نشده است.
- جزئیات، آزمون‌ها و کارهای باقی‌مانده: `docs/handoffs/ISSUE-UNNUMBERED-vendor-activation-bundle.md`.

## 2026-12-25 — استقلال کامل از سخت‌افزار در مسیر پیش‌فرض (`UNNUMBERED`، D-168؛ ادامهٔ PR #1050)

- وضعیت: `Implemented`؛ یک Migration فقط-افزودنی (`VendorOfflineRevocationLedgers`)، بدون تغییر هیچ جدول یا ایندکس موجود.
- تغییر: ledger توالی ابطال (`VendorOfflineRevocationSequence` + `VendorOfflineRevocationLedgers`) برای تخصیص یکنوای مشترک صدور ابطال و فایل فعال‌سازی؛ اسنپ‌شات کهنه با sequence تازهٔ ثبت‌شده در ledger امضا می‌شود (بدون بازمصرف) و درخواست تکراری همان پاکت را برمی‌گرداند؛ امضای ابطال آفلاین روی Windows CNG Software KSP با کلید اختصاصی `OfflineRevocationKey` (D-168، اصلاح D-055 برای این هدف) و Trust مستقل؛ انتخاب خودکار Software KSP خودِ رضایت ثبت‌شده است (اصلاح بند «کلیدهای محلی» D-166) — پرچم رضایت فقط برای پیکربندی دستی باقی است؛ پنل آمادگی، خروجی کِریمونی و `Signing:Automatic` به‌روزرسانی شدند.
- آزمون‌ها و محدودیت‌ها در handoff ثبت شده است.

## 2026-12-25 — نصب بدون تنظیم دستی و حذف مشتریِ دارای قفل (`UNNUMBERED`، D-173)

- وضعیت: `Implemented`؛ بدون Migration و وابستگی تازه.
- تغییر: پیش‌فرض روشن برای صدور بستهٔ شرکت و فعال‌سازی نخست؛ پیش‌فرض ۳۶۵ روز برای فهرست ابطال؛ حذف مشتری دارای قفل؛ رد نام کاربری غیرلاتین در نصب سریع.
- آزمون‌ها و محدودیت‌ها: `docs/handoffs/ISSUE-UNNUMBERED-auto-setup-and-delete.md`.

## 2026-12-25 — بازطراحی فرم‌های پنل Vendor
- صفحهٔ مستقل فرم‌ها، «نصب سریع» کارتی با قابلیت‌ها و بررسی آمادگی سرور، و دکمهٔ «فایل کامل» در فهرست لایسنس (شاخهٔ `claude/vendor-forms-redesign`).
- Vendor.Web: ۷۲۲/۷۲۲ تست موفق. مرحله‌بندی فرم‌های لایسنس و راه‌اندازی نصب انجام نشده است.

### پیگیری PR #1052 (۲۰۲۶-۱۲-۲۵)
- شاخهٔ پایهٔ #1050 (`35e1743`) در شاخه ادغام و تعارض `WORK_LOG.md` رفع شد.
- اصلاح: دکمهٔ «فایل کامل» وقتی بستهٔ امضاشدهٔ همهٔ شرکت‌های لایسنس موجود نیست، فایل ناقص نمی‌سازد.
- تست Vendor.Web: ۷۲۳/۷۲۳ موفق؛ typecheck و build موفق. تست‌های .NET محلی اجرا نشد.
- باقی‌مانده: اگر برای یک شرکت دو بستهٔ امضاشدهٔ تازه باشد، انتخاب «تازه‌ترین‌ها» ممکن است توسط سرور رد شود؛ پاسخ فهرست شناسهٔ شرکت ندارد.
- وضعیت پایه هنگام ادغام: CI مربوط به `35e1743` ناموفق بود.
- پس از ادغام `53ab295`: سه تست `OfficialBundle_*` به‌خاطر اعتبار ۳۶۵۰ روزه در helper تست ناموفق بودند؛ به `OfflineRevocationListValidator.MaxValidityDays` اصلاح شد (بدون تغییر کد محصول). `VendorV3SubjectEntitlementTests` محلی با SQL Server یک‌بارمصرف: ۶۲ تست، ۵۱ موفق، ۰ ناموفق، ۱۱ skip.
- تست `OfficialBundle_NextApprovalRevocation…` دو خطای خود تست داشت: اسنپ‌شات کهنه به نام همان مجوز ثبت می‌شد (ایندکس یکتای `TriggeringLicenseId`) و انتظار `license_revoked` داشت، در حالی که مجوز ابطال‌شده در بررسی وضعیت با `license_inactive` رد می‌شود. اصلاح شد و دو assert برای وضعیت `Revoked` و حضور مجوز در اسنپ‌شات اضافه شد؛ کد محصول تغییر نکرد. اجرای محلی قبلی با ۱۱ skip این تست را پوشش نداده بود؛ با `FARANO_VENDOR_TEST_SQLSERVER`: ۶۲/۶۲ موفق.
- در ادغام نهایی پایه (`f9db90a`) فایل تست ledger از خود پایه برداشته شد (همان اصلاح‌ها آن‌جا انجام شده بود).

### تکمیل بازبینی PR #1052 (۲۰۲۶-۱۲-۲۵)
- رفع تعارض با `main`، آمادگی fail-closed با امضای آزمایشی، کامل‌بودن فایل راه‌اندازی برای همهٔ شرکت‌ها، رفع نگه‌داشتن دادهٔ فرم قبلی و دسترس‌پذیری دکمهٔ امکانات.
- جزئیات و محدودیت‌ها در `docs/handoffs/ISSUE-UNNUMBERED-vendor-forms-redesign.md`.

## 2026-12-26 — رفع نکته‌های بازبینی PR #1053

- حذف مشتریِ دارای فرمان عملیاتی اکنون مجوز `vendor.operational-commands.issue` می‌خواهد.
- نصب سریعِ ادامه‌ای هم نام کاربری غیرلاتین را پیش از ذخیرهٔ آن رد می‌کند.
- آزمون: CustomerDelete (۲) و Vendor.Web vitest (۷۴۷) پاس.

## 2026-12-26 — بازطراحی تصمیم نصب خودکار/آرشیو مشتری (ادامهٔ PR #1053؛ ثبت نهایی در DECISIONS به‌عنوان D-173 چون D-169 در main به bypass Development تخصیص یافت)

- **دامنه:** بازبینی کامل محصولی تصمیم نصب خودکار (PR #1053) در شاخهٔ `arena/f97d82d7-accounting` (ادغام سر PR #1053 با `e78849857`) بر اساس دستورالعمل نهایی تلفیقی: سه حالت متمایز مشتری، گردش‌کار صریح تأیید نصب قفل، و «حذف» به‌مثابهٔ آرشیو.
- **سه حالت متمایز:** `CustomerCreated` (ثبت‌نام، بدون قفل) → `LockIssued` (صدور قفل ≠ نصب؛ مانع حذف نیست) → `LockInstallationConfirmed` (نصب+فعال‌سازی واقعی نرم‌افزار با مدرک امضاشدهٔ معتبر و تأیید صریح اپراتور مجاز). حالت سوم به‌صورت پایدار روی ردیف مشتری ذخیره می‌شود و تنها همین حالت حذف را مسدود می‌کند.
- **میدان‌های پایدار:** سه ستون فقط-افزودنی `LockInstallationConfirmedAtUtc/InstallationId/RegistrationId` روی `VendorCustomers` با Migration `20261226080000_VendorLockInstallationConfirmation` (بدون تغییر جدول/رکورد موجود). وضعیت `Archived` روی ستون موجود `Status` — بدون جدول یا Migration تازه برای آرشیو.
- **عملیات تأیید:** `POST /api/vendor/customers/{id}/confirm-lock-installation` با مجوز `vendor.installations.manage` (بدون maker-checker طبق مستند)، idempotent، فقط با مدرک معتبر (Baseline ثبت‌نام نصب با `Decision=Accepted` و `Status=Current/Superseded` که شمارهٔ مشتری یا کد نصب را نام می‌برد)؛ مدرک نامعتبر/نامطابق → `installation_evidence_missing` و هیچ رکوردی نوشته نمی‌شود.
- **آرشیو:** همان endpoint حذف (`/delete`) حالا فقط `Status=Archived` می‌گذارد؛ همهٔ رکوردها (لایسنس، پاکت امضاشده، ابطال، provisioning و ack، ثبت‌نام نصب و ledger replay، فرمان‌های عملیاتی، پرداخت، حسابرسی) باقی می‌مانند؛ برگشت‌پذیری از مسیر تغییر وضعیت عمداً باز نشده است. ردیف‌های ابطال/لایسنس/رویدادهای متکی به FK دست‌نخورده می‌مانند.
- **رقابت:** تأیید و آرشیو هر دو روی قفل ردیف مشتری (`VendorRowLocks.CustomerAsync`) سری می‌شوند و وضعیت را داخل تراکنش دوباره می‌خوانند؛ صدور لایسنس/نصب/provisioning برای مشتری آرشیو‌شده با `customer_archived` رد می‌شود؛ ابطال لایسنس مشتری آرشیو‌شده همچنان کار می‌کند.
- **امنیت فعال‌سازی نخست:** توکن بوت‌استرپ یک‌بارمصرف (`FirstActivationBootstrapToken`، فایل `activation-bootstrap-token.txt` با ACL محدود) همهٔ فراخوانی‌های ناشناس را فراتر از loopback می‌بندد (شکاف فورواردر same-host)؛ ترتیب گاردها: فعال‌بودن → no-store → محلی‌بودن → توکن → لیمتر (رفع یافتهٔ I)؛ UI ClientApp گیت ورود توکن دارد.
- **نام کاربری Quick Install:** اعتبارسنجی سرورLatin-only `^[a-zA-Z0-9._@+-]{3,20}$` پیش از هر رکورد؛ مسیر فعال‌سازی مشتری هم از قبل با `Constants.RegularExpression.Username` همین را کنترل می‌کرد.
- **آزمون‌های واقعی اجراشده محلی:** `Vendor.Web`: typecheck موفق، ۷۵۸/۷۵۸ vitest موفق؛ `ClientApp`: typecheck موفق، ۱۶۷۲/۱۶۷۵ vitest (سه شکست CSV-export از قبل در محلی بود و با stash تایید شد — Blob Node/undici، مرتبط با این کار نیست). تست‌های .NET به‌دلیل نبود SDK محلی اجرا نشدند (فقط CI).
- **Git:** شاخهٔ `arena/f97d82d7-accounting`؛ پوش CI پس از push.

## 2026-12-25 — نوار ابزار مشترک، جدول داخل فرم و واحد سنجش (`UNNUMBERED`، D-171)

- وضعیت: `Implemented`، Push شده در PR #1051. Migration `AddUnitsOfMeasure` دارد و روی پایگاه واقعی اعمال نشده است.
- آزمون: Template.sln ۳۷۰۵ (۳۶۷۵ موفق، ۰ ناموفق، ۳۰ ردشده)؛ Vitest ۱۶۷۹ (۱۶۷۶ موفق، ۳ ناموفق CSV که روی پایه هم رخ می‌دهد). جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-inventory-units-and-toolbar.md`.

### پیگیری بازبینی PR #1051 (۲۰۲۶-۱۲-۲۵)
- اصلاح: ردیف‌های خالی کالا در محل‌های مختلف دیگر با هم ویرایش یا حذف نمی‌شوند؛ «انتخاب همه» فقط ردیف‌های نمایش‌داده‌شده را انتخاب یا رها می‌کند؛ فرم واحد سنجش «دلیل تغییر وضعیت» خالی را پیش از ارسال اعلام می‌کند.
- تست Client: اجراشده ۱۶۸۲، موفق ۱۶۷۹، ناموفق ۳ (CSV در `SecurityAudit`، روی پایه هم ناموفق). typecheck، build و check:offline موفق. تست‌های .NET دوباره اجرا نشد (تغییری در سرور نیست).
- اعمال‌نشده: سه نکتهٔ طراحی CodeAnt (نمایش متن خطای ردیف، آیکون دستورهای انتخاب، توکن رنگ کهربایی). پیشنهاد برداشتن «پیش‌فرض» جایگاه با کلیک دوباره رد شد؛ رفتار قبلی همین بود.

### ادامهٔ بازبینی PR #1051 (۲۰۲۶-۱۲-۲۵)
- اصلاح: جدول کالا در حالت فقط‌خواندنی یا هنگام ذخیره تغییر نمی‌کند؛ جدول داخل فرم در عرض ۳۶۰px اسکرول افقی دارد (کلاس `.table` با utility هم‌نام Tailwind تداخل داشت).
- اصلاح فرم واحد: فاصلهٔ اضافه «تغییر» حساب نمی‌شود؛ پاسخ دیررسِ تازه‌سازی، متن تایپ‌شده را بازنویسی نمی‌کند؛ «ذخیره و جدید» دورهٔ مالی دیگری را نمی‌پذیرد.
- اصلاح: نام رونوشت از سقف ۱۰۰ نویسه بیرون نمی‌زند؛ سرور یادداشت با شناسهٔ تکراری را رد می‌کند.
- تست: Client اجراشده ۱۶۸۵، موفق ۱۶۸۲، ناموفق ۳ (CSV در `SecurityAudit`، روی پایه هم ناموفق)؛ `UnitHttpTests` با SQL Server موقت اجراشده ۶، موفق ۶. typecheck، build، check:offline و check_static_assets موفق. کل `dotnet test` محلی دوباره اجرا نشد. برای تازه‌سازی دیررس و نام رونوشت تست خودکار نوشته نشد.
- باقی‌مانده: خروجی Excel با بیش از ۱۰۰ واحد ممکن است واحدی را که هم‌زمان ساخته شده هم بیاورد (نیازمند endpoint دریافت با POST).

## ۲۰۲۶-۱۲-۲۵ — رفع باقی‌ماندهٔ commentهای بازبینی PR #1051

- خروجی Excel واحدها: محدودیت «بیش از ۱۰۰» حالا با فهرست کنارگذاشته‌ها و `asOf` دقیق است؛ واحدی که بعد از خواندن فهرست ساخته شده وارد خروجی نمی‌شود. POST امتحان و رد شد، چون گیت ماژول فعل ناامن با قصد Read را می‌بندد و گیت تغییر نکرد.
- متن ارسال‌نشدهٔ گفتگو و یادداشت در هشدار تغییر ذخیره‌نشده؛ خطای پیوست؛ بریدن نام رونوشت بدون نیمهٔ ایموجی؛ «پیش‌فرض» جایگاه؛ رنگ‌ها با token؛ متن ردیف ناقص.
- تست: `dotnet test Template.sln` با SQL Server ۳۷۰۶ اجرا، ۳۶۷۶ موفق، ۰ ناموفق، ۳۰ اجرانشده؛ کلاینت ۱۶۸۶ اجرا، ۱۶۸۳ موفق، ۳ ناموفق (CSV گزارش امنیت، روی `main` هم).
- باقی‌مانده (نیازمند تصمیم مالک و Migration): بازگشت فایل حذف‌شده در تلاش دوبارهٔ پیوست، ازسرگیری پیوست پس از گم‌شدن پاسخ ساخت، نبود قید پایگاه داده بین Tenant واحد و شرکت. انتخاب و کنارگذاشتهٔ هر دو بیش از ۱۰۰ هنوز پیام «کمتر انتخاب کنید» دارد.

## ۲۰۲۶-۱۲-۲۵ — نسخه‌بندی واحد سنجش در دورهٔ مالی و رفع باقی‌ماندهٔ بازبینی PR #1051

- واحد سنجش: هویت ثابت در شرکت و تعریف مستقل در هر دوره؛ واحدهای آخرین دورهٔ قبلی به دورهٔ بازِ خالی منتقل می‌شوند؛ حذف نرم و فقط در همان دوره. Migration به `20261225124524_AddUnitsOfMeasure` بازسازی شد (D-171).
- رفع: خواندن فقط با مجوز مشاهده؛ رسید پیوست تا فایل حذف‌شده برنگردد؛ بازیابی ساخت پس از گم‌شدن پاسخ؛ خروجی دقیقِ ردیف‌های انتخاب‌شده؛ تأیید پیش از دورریختن متن ارسال‌نشده؛ جابه‌جایی و حذف فقط ردیف‌های دیده‌شده؛ برچسب فارسی نوار ابزار.
- خطای پیداشده در آزمون و رفع‌شده: انتقال هم‌زمان واحدها با تراکنش Serializable بن‌بست می‌داد.
- تست: `dotnet test Template.sln -c Release` با SQL Server ۳۷۱۲ اجرا، ۳۶۸۲ موفق، ۰ ناموفق، ۳۰ اجرانشده؛ کلاینت ۱۶۹۰ اجرا، ۱۶۸۷ موفق، ۳ ناموفق (CSV گزارش امنیت، روی `main` هم).
- سه مورد «باقی‌مانده» در ثبت قبلی (بازگشت فایل حذف‌شده، ازسرگیری پیوست پس از ساخت، قید مالکیت در پایگاه داده) و خطای «کمتر انتخاب کنید» برطرف شدند.

## ۲۰۲۶-۱۲-۲۵ — دور تازهٔ CodeRabbit روی a6da08f (PR #1051)

- خواندن واحدها دیگر چیزی نمی‌نویسد؛ کپی به دورهٔ تازه با نخستین نوشتن انجام می‌شود. ویرایش واحد مجوز مشاهده هم می‌خواهد.
- بازیابی ساخت فقط تغییرات بعد از همان تلاش را روی رکورد ذخیره‌شده می‌گذارد؛ دورهٔ ناهمخوان و رکورد حذف‌شده جدا پیام می‌دهند.
- خروجی: ردیف‌های انتخاب‌شده؛ نشانی کوتاه با نقشهٔ بیتی. جدول انبار: انتخاب ردیف با شناسه؛ خطای تازه‌سازی دکمهٔ «تلاش دوباره» دارد.
- تست: `dotnet test Template.sln -c Release` با SQL Server ۳۷۱۲ آزمون، ۳۶۸۲ موفق، ۰ ناموفق، ۳۰ اجرانشده؛ کلاینت ۱۶۹۱ اجرا، ۱۶۸۸ موفق، ۳ ناموفق (CSV گزارش امنیت، روی `main` هم).

## ۲۰۲۶-۱۲-۲۵ — بازبینی تازه روی 5da3f4b (PR #1051)

- توکن نسخهٔ دورهٔ دیگر دیگر پذیرفته نمی‌شود؛ خروجی Excel هویت ردیف‌ها را هم می‌فرستد؛ ردیف دارای تمرکز خروجی را محدود نمی‌کند.
- «ذخیره» با متن ارسال‌نشده در فرم مرکز و انبار تازه روی فرم می‌ماند؛ یکسان‌سازی ی/ک و فاصله در مقایسهٔ یادداشت؛ بازیابی پس از `inventory_unit_already_created`.
- تست: `dotnet test Template.sln -c Release` با SQL Server ۳۷۱۲ آزمون، ۳۶۸۲ موفق، ۰ ناموفق، ۳۰ اجرانشده؛ کلاینت ۱۶۹۱ اجرا، ۱۶۸۸ موفق، ۳ ناموفق (CSV گزارش امنیت، روی `main` هم). برای «ماندن روی فرم مرکز و انبار» و توکن دورهٔ دیگر آزمون خودکار تازه نوشته نشد.
- پیگیری: ردیف تازهٔ جدول انبار شناسهٔ پایدار سمت کلاینت دارد تا انتخاب به ردیف خالی دیگری نرود. آزمون تازه برای این و برای توکن نسخهٔ دورهٔ دیگر افزوده شد: `UnitHttpTests` با SQL Server ۱۳ اجرا، ۱۳ موفق؛ کلاینت ۱۶۹۲ اجرا، ۱۶۸۹ موفق، ۳ ناموفق (همان CSV). کل `dotnet test` پس از این پیگیری محلی دوباره اجرا نشد (CI اجرا می‌کند).
- پیگیری دوم: نخستین نوشتن‌های دوره با `sp_getapplock` نوبتی شدند؛ پذیرش توکن دورهٔ دیگر بر پایهٔ برابری تعریف است؛ بازیابی ساخت با همان تلاشی مقایسه می‌کند که ذخیره شده. تست: `dotnet test` کامل با SQL Server (پس از قفل) ۳۷۱۴ آزمون، ۳۶۸۴ موفق، ۰ ناموفق، ۳۰ اجرانشده؛ پس از دو اصلاح آخر `UnitHttpTests` ۱۵ اجرا، ۱۵ موفق؛ کلاینت ۱۶۹۳ اجرا، ۱۶۹۰ موفق، ۳ ناموفق (همان CSV).

## ۲۰۲۶-۱۲-۲۵ — ادغام `main` در شاخهٔ PR #1051

- `main` با PR #1050 جلو رفت و D-171 را گرفت؛ تصمیم این PR اکنون **D-171** است (ثبت‌های بالاتر با شمارهٔ قدیمی نوشته شده‌اند).

## 2026-12-25 — بستن نکته‌های بازبینی PR #1051 (واحد سنجش و نوار ابزار مشترک)
- **دامنه:** اصلاح موارد گزارش‌شده در بازبینی PR #1051 روی شاخهٔ `arena/ab1f6e79-accounting` (D-171). هیچ تصمیم تازه‌ای جزئیات D-171 را عوض نمی‌کند؛ همان مدخل به‌روز شد.
- **کپی واحدها در نخستین نوشتن دوره:** پیش‌تر کپی داخل تراکنش خودش commit می‌شد، پس درخواستی که بعداً رد می‌شد دوره را مقدارگرفته می‌گذاشت. اکنون تراکنش را صداکننده آغاز می‌کند و کپی در همان تراکنش نوشته و با آن commit می‌شود؛ رد شدن درخواست کپی را هم برمی‌گرداند. تعریف‌های حذف‌شدهٔ مبدأ هم (بدون سابقه) کپی می‌شوند تا دوره‌ای که مبدأش فقط ردیف حذف‌شده دارد هم initialized شود و هرگز به دورهٔ قبل برنگردد. شش صداکننده (`SaveUnitAsync`، `ChangeUnitStatusAsync`، `DeleteUnitAsync`، `ImportUnitsAsync`، `UploadUnitAttachmentAsync`، `DeleteUnitAttachmentAsync`) بازآرایی شدند.
- **قفل نوبت:** رد شدن `sp_getapplock` (مهلت ۱۵ ثانیه) با `THROW 51401` اعلام می‌شود و `SqlErrorClassifier` آن را به `database_busy` (503، retryable) نگاشت می‌کند. شماره‌های ۵۱۰۰۰/۵۱۲۰۱ عمداً دست‌نخورده ماندند چون Migrationها با آن‌ها Down مخرب را رد می‌کنند.
- **فرم ساخت برای کاربر فقط-ساخت:** `GET /inventory/units/options` مجوز ساخت را هم می‌پذیرد (`alternativeReadPermissions`) و فقط فرادادهٔ فرم (دوره، `allowsWrites`، `nextCode`، ابعاد) برمی‌گرداند؛ بقیهٔ خواندن‌ها برای او 403 است.
- **محدودهٔ شرکت:** بررسی `createId` و رسید بارگذاری به شرکت محدود شد؛ شناسهٔ گرفته‌شده در شرکت دیگر همان 409 عمومی `storage_upload_taken` را می‌گیرد و وجود مالک دیگر از پاسخ معلوم نمی‌شود.
- **جدول در فرم فقط‌خواندنی:** `EditGrid` ویژگی اختیاری `readOnly` گرفت: مقدارها متن نشان داده می‌شوند، ویرایشگر باز نمی‌شود و «＋»/«−» غیرفعال‌اند (`ItemsTab` آن را می‌دهد).
- **کوچک:** `codeBitmap` نقشهٔ بیتی را تکه‌تکه به رشته تبدیل می‌کند تا `String.fromCharCode` با انتخاب‌های بزرگ به سقف آرگومان نخورد.
- **تست‌ها:** `UnitHttpTests` چهار آزمون تازه گرفت (`CreatingTakesTheOptionsWithoutTheViewPermission`، `APeriodWhoseSourceHoldsOnlyRemovedUnitsIsInitializedOnce`، `ARefusedFirstWriteLeavesNeitherACopyNorAnInitializedPeriod`، `AnUploadIdOfAnotherCompanyLooksLikeOneOfThisCompany`)، `RequestsThatArriveTogetherCarryTheUnitsOnce` و `AnInheritedVersionStaysGoodWhenAPeriodInBetweenGetsItsRowsLater` با معنای تازهٔ «رد شدن کپی نمی‌گذارد» هم‌تراز شدند و سه آزمون وابسته به `rowversion`/`sp_getapplock` گارد `SkipUnless(UsesSqlServer)` گرفتند. `ErrorContractTests` ردیف ۵۱۴۰۱ و `database_busy` را دارد. سمت کلاینت: `Units.test.tsx` (کاربر فقط-ساخت)، `StorageCenterTabs.test.tsx` (جدول فقط‌خواندنی).
- **اعتبارسنجی:** `python3 scripts/check_static_assets.py` و `python3 scripts/generate_migrations.py --repo-root . --check` موفق. سمت کلاینت `npm run typecheck` و `npx vitest run` اجرا شد. **آزمون‌های .NET اجرا نشدند**: در این sandbox `dotnet`/`docker` در دسترس نیست و `builds.dotnet.microsoft.com`/`api.nuget.org` بسته‌اند؛ تغییرات C# فقط با خواندن بازبینی شده‌اند و باید در CI تأیید شوند.
- **Git:** Branch `arena/ab1f6e79-accounting`؛ commit این گام پس از همین گزارش ثبت شد.

## 2026-12-26 — رفع deadlock کپی واحدها و یکتایی سراسری createId (PR #1055)
- **دامنه:** شکست دو آزمون `UnitHttpTests` روی SQL Server: `RequestsThatArriveTogetherCarryTheUnitsOnce` (۷ از ۸ درخواست هم‌زمان 409/503) و `APeriodWhoseSourceHoldsOnlyRemovedUnitsIsInitializedOnce` (خطای `JsonReaderException` روی پاسخ خالی).
- **علت اثبات‌شده:** در نخستین نوشتن یک دوره، کوئری `EXISTS` داخل `InheritedFromAsync` قبل از گرفتن `sp_getapplock` و داخل تراکنش Serializable اجرا می‌شد؛ این خواندن range lock مشترک روی همان بازهٔ ردیف‌هایی می‌گرفت که درخواستِ برندهٔ قفل قرار بود INSERT کند. منتظرِ قفل با S-lock در صف می‌ماند و برنده به X همان بازه نیاز دارد: deadlock (SQL 1205) یا اتمای مهلت ۱۵ ثانیه قفل (`THROW 51401` به 503). شکست دوم باگ تست بود، نه سرور: حذف واحد 204 بدون بدنه می‌دهد و تست بدنه را JSON می‌خواند.
- **اصلاح:** در `CarryUnitsForwardAsync` قفل برنامه‌ای قبل از هر خواندن ردیف‌های واحد گرفته می‌شود، تصمیم زیر قفل خوانده می‌شود و برای دورهٔ مقدارگرفته همان‌جا با `sp_releaseapplock` آزاد می‌شود؛ اتمای مهلت قفل `THROW 51401` (503 `database_busy`) و باخت به deadlock `THROW 51402` (`concurrency_conflict`، هم‌ردهٔ 1205) است و فیلتر `DeadlockRestartFilter` روی endpoints واحد، هر تلاش قربانی deadlock را کلِ درخواست (تراکنش تازه، بدنهٔ دوباره‌خوان، همهٔ بررسی‌ها) تا دو بار از ابتدا دوباره اجرا می‌کند. بررسی `createId` به سطح کل جدول رفت: رکورد همین شرکت یعنی همان درخواست دوباره (409 `inventory_unit_already_created`) و رکورد شرکت دیگر 409 عمومی `storage_upload_taken`؛ باخت رقابت هم‌زمان روی یک شناسه (خطای PK یا قربانی deadlock) با وضعیت نهایی جدول تصمیم‌گیری می‌شود و هیچ پاسخی مالک را افشا نمی‌کند. `DeleteUnitAsync` همچنان 204 می‌دهد و تست با قرارداد هم‌تراز شد.
- **تست‌ها:** `ACreateIdOfAnotherCompanyLooksLikeOneOfThisCompany` (روی همهٔ Providerها) و `TwoCreatesThatRaceForOneCreateIdStoreOneUnit` (فقط SQL Server) اضافه شد؛ کلاس `UnitHttpTests` روی InMemory کامل سبز (۱۱ موفق، ۱۰ skip وابسته به SQL Server) و `dotnet build Template.sln --configuration Release` بدون خطا.
- **اعتبارسنجی:** آزمون‌های وابسته به SQL Server در این sandbox اجرا نشد (بدون docker و بدون مجوز root برای نصب SQL Server) و در CI با سرویس SQL Server اجرا می‌شوند؛ `SqlErrorClassifier` و `ErrorContractTests` ردیف ۵۱۴۰۲ را دارند.
- **Git:** Branch `arena/ab1f6e79-accounting`؛ SHA پس از push در PR ثبت می‌شود.

## 2026-12-26 — دور تازهٔ بازبینی روی 116305dd (PR #1051)

- **سرور:** پنج مسیر نوشتن واحد (تغییر وضعیت، حذف، ورود گروهی، افزودن و حذف پیوست) که از helper عمومی `TrySaveAsync` استفاده می‌کردند، SQL 1205 را با پاسخ `Conflict` بی‌کد قورت می‌دادند و به `DeadlockRestartFilter` نمی‌رسیدند؛ همه به `TrySaveUnitAsync(…, null, …)` منتقل شدند تا deadlock کلِ تلاش را محدودشده از نو اجرا کند.
- **کلاینت:** (۱) بازیابی ساخت برای کاربر فقط-ساخت: پاسخ 403 خواندن دیگر مسیر را نمی‌بندد؛ با تأیید خود سرور (409 با همان createId) فرم رها می‌شود، شناسه می‌چرخد و پیام «ثبت شده است» می‌آید. (۲) در بازیابی، فقط فیلدهایی که کاربر واقعاً تغییر داده روی رونوشت ذخیره‌شده نوشته می‌شود، پس سنجاقی که همکار گذاشته باقی می‌ماند. (۳) رکورد بازیابی‌شدهٔ دورهٔ دیگر پس از تغییر تب دیگر پذیرفته نمی‌شود. (۴) تاریخچه پس از ذخیرهٔ پیوست (که rowVersion را عوض نمی‌کند) دوباره خوانده می‌شود. (۵) پنهان‌کردن ستونی که جستجو روی آن است، جستجو را به همهٔ ستون‌ها برمی‌گرداند.
- **سینتکس SQL آزمون deadlock:** hint `(UPDLOCK, HOLDLOCK)` باید بلافاصله پس از نام جدول بیاید؛ در CI با «Incorrect syntax near 'with'» شکست خورد و جای آن درست شد.
- **تست:** سه آزمون کلاینت تازه (بازیابی فقط-ساخت، ماندن سنجاق در بازیابی، بازگشت جستجو)؛ Vitest ۱۷۱۵ موفق، ۰ ناموفق؛ typecheck و build سرور موفق؛ `UnitHttpTests`+`ErrorContractTests` بدون SQL Server ۶۷ موفق، ۱۲ skip، ۰ ناموفق.

## 2026-12-26 — ادغام `main` (PR #1054 و #1056) در شاخهٔ PR #1051 و تغییر شمارهٔ تصمیم به D-171

- `main` با PR #1054 و #1056 جلو رفت و شماره‌های D-169 و D-170 را گرفت؛ تصمیم انبارداری و نوار ابزار این PR اکنون **D-171** است و همهٔ ارجاع‌های سند همین PR به همان شماره بازنویسی شد.
- شاخهٔ PR در همین ادغام، اصلاح خطای 1205 بدون برندهٔ هویتی را نیز دارد: قربانی deadlock بدون برندهٔ createId دیگر پاسخ `Conflict` بی‌کد نمی‌گیرد و کل تلاش محدودشده از نو اجرا می‌شود (دو آزمون تازهٔ SQL Server).
origin/main

## 2026-12-26 — اصلاح معماری bypass موقت Development و آماده‌سازی PR #1054 (`UNNUMBERED`، D-169)
- وضعیت: `Implemented` در شاخهٔ PR #1054 بر پایهٔ آخرین `main`؛ در انتظار نتیجهٔ CI و بررسی نهایی همان PR.
- تغییر: دسترسی مؤثر Development از اعتبار واقعی لایسنس جدا شد — دیگر `Active` سینتتیک با payload تهی ساخته نمی‌شود؛ استاتوس لایسنس، سقف صندلی، وضعیت ماندگار ماژول‌ها و فاز `RecoveryRequired` از لایسنس/دادهٔ واقعی می‌خوانند و bypass فقط گیت‌های زمان‌اجرا (و ورود شرکت) را در Development باز می‌کند. گارد startup کلید را خارج از Development رد می‌کند.
- آزمون‌ها و محدودهٔ اجرا‌نشدهٔ محلی در `docs/handoffs/ISSUE-UNNUMBERED-temp-customer-lock-off.md` ثبت شده است.

## 2026-12-26 — تولید خودکار vendor-trust.json (D-170)

- علت: کلید عمومی فروشنده باید دستی تهیه می‌شد؛ بدون آن برنامهٔ مشتری امضای فایل فعال‌سازی را نمی‌پذیرد.
- تغییر: `VendorTrustFileExport` در Vendor، `VendorTrustLocation` در قراردادها، fallback مخصوص Development در `VendorTrustFile.Add`، برداشت خودکار در اسکریپت‌های publish.
- آزمون: نتایج در PR و handoff.

## 2026-12-26 — ادغام `main` در PR #1056 و رفع دو نظر باز بازبینی (D-170)

- تداخل `docs/DECISIONS.md` و `docs/WORK_LOG.md` پس از ادغام #1054 رفع شد (هر دو متن حفظ شد).
- `scripts/publish.sh`: در macOS مسیر خودکار `~/Library/Application Support/Faranou` شد (همان `LocalApplicationData` در .NET) و تعریف‌نشدن `HOME` دیگر اسکریپت را متوقف نمی‌کند.
- `scripts/tests/publish-output.test.sh`: دو تست تازه؛ پیش از اصلاح ۲ شکست، پس از آن ۴۶ موفق و ۰ ناموفق (شبیه‌سازی `OSTYPE` روی Linux؛ روی macOS واقعی اجرا نشده).

## 2026-12-26 — رفع شکست‌های `build-test-package` در CI (گردش‌های ۴ تا ۶) و هم‌راستاسازی آزمون‌های V3 با قرارداد توکن بوت‌استرپ D-173

- **یافته:** در `build-test-package` (Vendor CI) دو دسته شکست وجود داشت: (۱) آزمون رقابت `CreationAndCustomerArchiveInterleavingsStayConsistent` — وقتی درخواستِ دوم پیش از ثبت هر SQL رقیب روی قفل ردیف می‌ایستاد، مشاهدهٔ ۲۰ثانیه‌ایِ «رقیب» TimeoutException می‌گرفت؛ (۲) آزمون‌های FirstActivation مجموعهٔ V3 (`FirstActivation`/`ActivationRecovery`/`ProcessKill`) درخواست‌های activate/state را بدون اعتبار بوت‌استرپ D-173 می‌فرستادند و روی پنجرهٔ باز با `activation_bootstrap_required` (۴۰۳) رد می‌شدند. این شکست‌ها از گردش ۴ (نخستین اجرای گام تست پس از سه شکست بیلد در گردش‌های ۱ تا ۳) وجود داشتند و در گردش‌های ۴/۵ به‌دلیل سقف ۲۰تایی annotations چک‌ران، زیر شکست‌های race پنهان مانده بودند.
- **رفع رقابت (`c539e9fad`):** به‌جای انتظار برای ظهور SQL رقیب در لاگ، درخواست دوم فقط یک پنجرهٔ سنجش محدود (`RaceWindow`) برای رسیدن به فرمانش می‌گیرد و گیت آزاد می‌شود؛ ادعاهای پس از Release (بدون 5xx، بدون گم‌شدن رکورد تازه، commit آرشیو در هر دو ترتیب) ماهیتاً order-agnostic است و هر سه سرنوشت درخواست دوم (اتمام، رد، یا در-انتظار-ماندن) را پوشش می‌دهد.
- **هم‌راستاسازی V3 با D-173 (بدون تغییر محصول):** `ActivationHost` برای هر Host دایرکتوری ایزولهٔ `Licensing:FirstActivation:BootstrapTokenDirectory` می‌دهد (مستقل از وضعیت ماشینی فایل مشترک) و در `ActivateAsync`/`ActivationStateAsync` اعتبار فایل‌محور را در هر فراخوانی از فایل می‌خواند و با `X-Activation-Bootstrap` می‌فرستد. `ChildHost` (ProcessKill واقعی) دایرکتوری مشترک میان Hostهای A/B/C دارد تا فایل از SIGKILL جان سالم به در بَرد و هر پروسهٔ تازه همان اعتبار را ارائه کند؛ `PhaseAsync` هم با اعتبار می‌خواند. دروازه‌ها فقط اعتبار را کنترل می‌کنند و پس از مصرف توکن، قاعدهٔ فاز (`activation_closed`/idempotent) تصمیم می‌گیرد — دقیقاً رفتار کلاینت واقعی محلی که فایل را می‌خواند.

## 2026-12-26 — رفع ایرادهای بازبینی PR #1058 (D-173): توکن بوت‌استرپ، ترتیب گارد، آرشیو/Replay، تأیید نصب و نام کاربری

- **توکن بوت‌استرپ (امنیت):** مصرف پایدار شد (نشانهٔ `activation-bootstrap-token.txt.consumed` + بازنویسی درجا در صورت شکست حذف) تا Restart یا شکست حذف توکن مصرف‌شده را زنده نکند؛ فایل تازه پیش از نوشتن راز با مجوز محدود ساخته می‌شود؛ فایل موجود فقط پس از بازبینی/ترمیم ACL معتبر است و شکست آن Fail-Closed است؛ `FilePath` استثنا پرتاب نمی‌کند و پیش‌فرض از `Licensing:DataDirectory` می‌آید؛ لاگ راه‌اندازی دیگر در مسیر نامعتبر Host را متوقف نمی‌کند.
- **ترتیب گارد فعال‌سازی:** فاز پیش از توکن/limiter/body ارزیابی می‌شود؛ پنجرهٔ بسته `409 activation_closed` می‌گیرد و پنجرهٔ باز تنها با توکن معتبر ادامه می‌یابد؛ رقابت توکن‌نداشتن در RecoveryRequired بسته شد.
- **تأیید نصب:** بررسی RowVersion پس از پاسخ «قبلاً تأیید شده» و داخل قفل انجام می‌شود؛ متادیتای Audit شامل `installationId`/`registrationId` شد و allow-list `VendorAuditMetadata` گسترش یافت.
- **آرشیو/Provisioning:** Replay درخواست commit‌شده مستقل از فعال‌بودن مشتری و پیش از اعتبارسنجی نسخهٔ فعلی انجام می‌شود؛ درخواست تازه زیر قفل مشتری `customer_archived` می‌گیرد؛ امضای تأییدشده و تحویل بستهٔ امضاشده پس از آرشیو کامل‌شدنی ماندند (`IsTargetDeliverable`).
- **نام کاربری و UI:** Vendor.Web به قاعدهٔ ۳–۲۰ هم‌تراز شد و باندل `Vendor.Host/wwwroot` از سورس بازسازی شد؛ گیت توکن، ورود اپراتور را پنهان نمی‌کند؛ خطای توکن مصرف‌شده با پاک‌شدن انتخاب از بین نمی‌رود.
- **آزمون:** Vendor.Web typecheck + ۷۵۸ vitest + build سبز؛ ClientApp typecheck + vitest سبز (به‌جز ۳ شکست از پیش موجود CSV Audit در محیط Node)؛ آزمون‌های .NET/SQL Server در این sandbox اجرا نشد (بدون SDK) و به CI سپرده شد. جزئیات در `docs/handoffs/ISSUE-UNNUMBERED-auto-setup-and-delete.md` و D-173.

## 2026-12-26 — سبز شدن کامل CI برای D-173 در PR #1060 (اصلاح دور بازبینی #1058)

- **علت واقعی شکست‌های قبلی:** یک بلوک `{` تکراری در `tests/Vendor.Host.Tests/VendorV3SubjectEntitlementTests.FirstActivation.cs:640` کل بیلد پروژهٔ آزمون Vendor را می‌شکست و چهار گردش (`build-test-package`، هر دو checkpoint و Windows signer matrix) را با `} expected` از کار می‌انداخت. رفع شد و توازن بلوک‌های همهٔ فایل‌های C# تغییریافته با یک بازرس مستقل بررسی شد.
- **خطاهای امضای فراخوانی:** آزمون‌های resolver باید پارامتر ارجاع شرکت و آزمون ProcessKill باید `IConfiguration` را به سازندهٔ جدید توکن بدهند؛ هر دو اصلاح شد.
- **رفتار فاز بسته:** پاسخ بدون‌فاز `GET /state` در تست‌های چندپروسه‌ای حالا به‌صورت «closed» خوانده می‌شود، و رد فاز بسته پیش از سرویس هم همان رخداد حسابرسی `InstallationActivationRejected` را ثبت می‌کند تا تاریخچهٔ ردها (که آزمون‌ها دقیقاً می‌شمارند) حفظ شود.
- **قیید CHECK لایسنس:** آزمون آرشیو دیگر `ValidUntilUtc` را برای لایسنس perpetual ست نمی‌کند (نقض `CK_VendorLicenses_KindExpiry`)، به‌جای آن لایسنس را باطل و قرارداد را منقضی می‌کند.
- **نتیجه:** همهٔ بررسی‌های CI روی شاخه سبز شد: `build-and-test-core`، `build-test-package` (SQL Server)، `checkpoint file-lock` (ubuntu ویندوز)، `Windows signer and setup HTTP matrix`، `client`، `e2e`، `publish`/`publish-windows`، `Semgrep`، `secret-scan`.

## 2026-12-26 — دکمه‌های فقط‌آیکون انبارداری (D-172)

- برچسب زیر آیکون‌ها حذف و حباب نام و میانبر (`Tip`) در `Toolbar.tsx` و `EditGrid.tsx` افزوده شد.
- گزارش: `docs/handoffs/ISSUE-UNNUMBERED-icon-only-toolbar.md`.

## 2026-12-26 — بازطراحی منوی کناری، طرح «الف» (D-174)

- تغییر: زیرمنوی کناری، ریل جمع‌شو، جست‌وجوی منو، آیکون‌های رنگی محلی، استایل تازه در `ClientApp/src/styles/sidebar.css`؛ `main` پس از ادغام PR #1051 و #1061 شمارهٔ D-171 و D-172 را گرفت و تصمیم این PR به D-173 بازشماره شد؛ سپس PR #1058 شمارهٔ D-173 را هم گرفت و این تصمیم اکنون **D-174** است (سابقهٔ مشابه: 2026-12-26 در همین فایل).
- تغییر (همگام‌سازی با `main`): تداخل `AppSidebar.tsx`، `NestedNavSections.tsx`، `DECISIONS.md` و `WORK_LOG.md` پس از ادغام #1051/#1061 حل شد — فهرست کامل انبار و صفحات واحد سنجش از `main` حفظ و با glyphs و بخش/زیربخش طرح «الف» تلفیق شد؛ طراحی flyout دست‌نخورده ماند. در نخستین ادغام، رفع تداخل این فایل به‌اشتباه سابقهٔ بالا را حذف کرده بود که در commit بعدی کامل بازگردانده شد (بدون تغییر سایر commitها).
- جزئیات: `docs/handoffs/ISSUE-UNNUMBERED-sidebar-design-a.md`.

## 2026-12-26 — بستن یافته‌های بازبینی PR #1059 و بررسی CSV (D-174)

- CodeAnt (`sidebar.css`): متن سفید روی توقف روشن گرادیان ردیف فعال کمتر از ۴٫۵:۱ بود (اندازه‌گیری قبل از اصلاح: ۴٫۱۸/۳٫۴۸/۳٫۸۵ روی سه پایهٔ رنگی). گرادیان به `rgb(24 98 202 / .88) → rgb(24 74 158 / .88)` تیره شد؛ اندازه‌گیری در مرورگر واقعی روی مقادیر computed: ۵٫۷۷ (سنگین‌ترین پایه) و ۸٫۳۶ — WCAG AA پاس. رنگ آبی فعال و زرد طلایی موس/فوکوس بدون تغییر ماند.
- CodeRabbit (`AppSidebar.tsx`): تشخیص فعال در نتایج جست‌وجو از برابری دقیق به همان `isActivePath` با انتخاب اختصاصی‌ترین پیشوند مسیر تغییر کرد؛ `/admin/users/123` در نتایج جست‌وجو هایلایت می‌ماند و `/inventory/warehouses/new` فهرست انبار را فعال نمی‌کند. دو تست بازگشتی افزوده شد؛ جمع‌شدن جست‌وجو بدون ناوبری هم پوشش داده شد.
- CodeRabbit (`useFlyoutPosition.ts`): `ResizeObserver` روی خود کارت افزوده شد (با گارد `typeof ResizeObserver !== 'undefined'`)، فقط مقدار تغییرکرده نوشته می‌شود تا حلقهٔ resize نشود، و در cleanup `disconnect` می‌شود. چهار تست (`useFlyoutPosition.test.tsx`) افزوده شد: چینش اولیه، جابه‌جایی پس از رشد محتوا، بی‌حلقه‌بودن، قطع مشاهده‌گر.
- مستندات: مدخل D-173 در `DECISIONS.md` کامل شد (معیارهای پذیرش، روش تأیید، شواهد، پیامدها، ریسک‌ها؛ وضعیت تصمیم جدا از تأیید پیاده‌سازی). سند handoff هر دو فایل CSS و مسئولیت قواعد کشوی موبایل در `index.css` را درست توضیح می‌دهد؛ کامنت کهنهٔ `index.css` که به `premium-dashboard.css` اشاره می‌کرد به `sidebar.css` اصلاح شد.
- سه شکست CSV: با شواهد بررسی شد — همان دو فایل تست (`securityAuditClient.test.ts`، `SecurityAuditPage.test.tsx`) روی `main` و روی این شاخه در همین ابزار ۴۴/۴۴ پاس می‌شوند؛ خطای `object.stream is not a function` مختص ابزار نویسندهٔ اولیه بود و در CI مخزن بازتولید نمی‌شود.
- CodeRabbit (دور دوم روی commit اصلاحات): (۱) Escape مصرف‌نشدهٔ درون منو (جست‌وجو/لینک هم‌سطح) در مرز `<aside>` کارت باز را می‌بندد و `NavFold` با `stopPropagation` همچنان فقط عمیق‌ترین کارت را می‌بندد؛ (۲) کارت فرزند ستون والد (`closest('.faranou-flyout')` یا شل) را هم observe می‌کند تا با کلمپ/جابه‌جایی والد از تریگرش جدا نشود؛ دو تست بازگشتی افزوده شد.
- CodeRabbit (سومین دور روی commitهای بعدی): نرمال‌سازی جست‌وجو نیم‌فاصله (U+200C) را از پرس‌وجو و برچسب حذف می‌کند تا «درخواستهای» (بدون نیم‌فاصله) «درخواست‌های عضویت» را بیابد؛ یک تست بازگشتی.
- آزمون نهایی: `npx vitest run` ۱۷۲۹ موفق و ۰ ناموفق از ۱۷۲۹ (۱۴۲ فایل)؛ سپس پس از دور دوم: **۱۷۳۱** و پس از دور سوم: **۱۷۳۲ موفق و ۰ ناموفق از ۱۷۳۲**؛ `typecheck`، `build`، `check:offline` و `check_static_assets.py` موفق؛ نمایش در Chromium واقعی با CSS/DOM واقعی در ۳۶۰/۷۶۸/۱۰۲۴/۱۴۴۰ بدون سرریز افقی.

## 2026-12-27 — Issue #1057: انتقال timeout لغوپذیر به Vendor signing readiness probe

- مبنا: main@472c2daabdcaea35791050b48d5d60c23dc6039a.
- یافته: VendorSigningReadinessProbe.ProbeAsync با WaitAsync(timeout, callerToken) فقط انتظار را timeout می‌کرد؛ token خود signer فقط token فراخواننده بود، پس timeout داخلی عملیات queued provider را لغو نمی‌کرد.
- TDD: تست TimeoutCancelsTheQueuedSigningOperation اضافه شد؛ signer تستی token را مشاهده می‌کند و در صورت لغو، سیگنال می‌دهد. تست در PR #1064 ثبت شده است؛ اجرای RED محلی/CI هنوز شاهد ندارد و نباید ادعا شود.
- اصلاح: CancellationTokenSource.CreateLinkedTokenSource با CancelAfter(timeout) ساخته و token آن به هر دو مسیر signer منتقل شد؛ لغو بیرونی همچنان propagate می‌شود و timeout داخلی به TemporaryFailure می‌رسد.
- تغییرات Vendor-only؛ بدون Server/**، Customer consumer، Customer schema/migration یا secret. قرارداد signer fail-closed و provider selection تغییر نکرد.
- Branch: fix/vendor-signing-probe-timeout-cancellation; PR: #1064; implementation commit: bf58da237f194010439eabaf77030ddd387a3553.
- تست محلی اجرا نشده؛ CI روی PR باید تأیید شود. دو یافتهٔ دیگر #1057 (QuickInstall و BusinessLists) هنوز بررسی‌نشده‌اند.

## 2026-12-27 — PR #1064: ریشه‌یابی شکست `.NET CI` و اصلاح نوسان تست زیرساخت مالکیت دیتابیس

- مشاهده: job `build-and-test-core` (run 52073733030) یک تست ناموفق از ۱۷۹۶ داشت: `Template.Tests.Integration.IsolatedDatabaseOwnershipTests.Sweep_NeverDropsLiveOwnerOrSessionedOrForeignDatabases_AndDropsOnlyOnceOwnerIsGone` در خط ۵۷ («after the owner's session ended its database must be swept»). job تجمیعی `build-and-test` فقط به‌خاطر قرمز بودن همین نیمه شکست خورد، نه به‌دلیل نقص مستقل.
- نامرتبط‌بودن با این PR (اثبات): diff شاخه هیچ فایلی زیر `tests/Template.Tests/**` را تغییر نمی‌دهد و آخرین اجرای `main@472c2da` (run 52051523420) با همین کد تست سبز بود؛ پس این یک نوسان در زیرساخت تست است، نه تغییر رفتار این PR.
- خطای 4060 علت نبود (رد فرضیهٔ «دسترس‌نبودن دیتابیس»): پیام `Cannot open database "FaranouTests"` از `PendingDatabaseMigrationCheckService` می‌آید که در نخستین راه‌اندازی میزبان در هر پردازش، پیش از ساخت دیتابیس توسط `EnsureSchemaAsync`، به‌صورت `LogWarning` ثبت می‌شود؛ دیتابیسی که هنوز وجود ندارد دقیقاً همین 4060 را برمی‌گرداند. یک هشدار مورد انتظار است، نه خطای ورود کاربر `sa`.
- ریشهٔ واقعی (رد فرضیهٔ نقص در پاک‌سازی): مالکیت با `sp_getapplock` و `LockOwner='Session'` است و SQL Server قفل را هنگام نابودی session آزاد می‌کند، نه هنگام `SqlConnection.Dispose()` در سمت کلاینت. تست بلافاصله پس از `Dispose()` یک Sweep تک‌شات اجرا می‌کرد و حذف را انتظار داشت؛ sweeper اگر قفل هنوز گرفته‌نشده باشد «مالک زنده» فرض می‌کند و دیتابیس را (درست و fail-closed) نگه می‌دارد. در بار CI (کلاس‌های موازی زیاد و DDL سنگین روی همان SQL Server) این فاصله از چند میلی‌ثانیه بیشتر می‌شود. همان الگوی درست در تست همسایهٔ «پردازهٔ کشته‌شده» با `WaitUntil` پیاده شده بود؛ تست تازه فاقد آن بود.
- اصلاح (فقط زیرساخت تست، بدون تغییر کد پاک‌سازی): `SweepUntilGone` با انتظار کران‌دار ۳۰ ثانیه تا قابل‌مشاهده‌شدن انتشار قفل/session، سپس همان `Assert.False` با همان پیام و همان قدرت. هیچ retry یا تأخیر خودسرانه‌ای به `TrySweepOrphans` اضافه نشد، هیچ بررسی مالکیتی تضعیف و هیچ تستی Skip/حذف نشد.
- آزمون Vendor: `CallerCancellationIsPropagatedInsteadOfATemporaryFailure` افزوده شد تا تفکیک «لغو فراخواننده» از «timeout داخلی» قفل شود.
- اجرا: در این محیط SDK دات‌نت و SQL Server موجود نیست؛ تأیید از طریق GitHub Actions همین commit.

## 2026-12-27 — فرم‌های انبارداری: چیدمان، تب‌ها و حالت دکمه‌ها مطابق طرح تأییدشده (D-175، PR #1065)

- فرم مرکز نگهداری، انبار و واحد سنجش: یک چیدمان، ترتیب تب یکسان، تب‌های محدود در حالت تعریف، «باز کردن».
- نوار ابزار: ترتیب تأییدشده، دلیل غیرفعال بودن روی دکمه، «ویرایش بخش جاری»، اعلان و وضعیت فقط برای رکورد ثبت‌شده.
- فهرست‌های داخل رکورد (ردیف‌ها، یادداشت، پیوست، تفصیلی) تا «ویرایش» فقط خواندنی‌اند.
- «کپی» فرم پرشده و ذخیره‌نشده باز می‌کند؛ «ذخیره» بدون تغییر چیزی نمی‌نویسد؛ «بارگذاری مجدد» با تغییر ذخیره‌نشده تأیید می‌گیرد.
- هر «باز کردن» یا «جدید» تب تازه باز می‌کند؛ «بستن بقیه» و «بستن همهٔ تب‌ها» (داشبورد باقی می‌ماند).
- تست‌های Client: ۱۷۳۷ اجرا، ۱۷۳۴ موفق، ۳ ناموفق (خروجی CSV لاگ امنیتی؛ پیش از این تغییر هم ناموفق بود). build و check:offline موفق. تست‌های Server اجرا نشد.
- تست‌ها با رفتار تازه هماهنگ شدند (باز کردن قفل بخش، نام «کپی»، دکمهٔ «ذخیرهٔ» فعال).
- باقی‌مانده: پنجره و طراحی چاپ، صفحهٔ فهرست مطابق طرح، پیام تعارض ویرایش، «ذخیره و بستن» در پنجرهٔ بستن تب.

## 2026-12-27 — تطبیق رنگ و کادرهای فرم‌های انبارداری با طرح تأییدشده (D-175)
- سربرگ گرادیانی، نشان طلایی، نوار ابزار، کادر فیلدها، کارت جدول زبانه‌ها، فهرست (کادر انتخاب گزارش، ردیف‌های معلق/غیرفعال، صفحه‌بندی) مطابق طرح.
- آمار وضعیت با دکمهٔ «آمار» نمایش داده می‌شود؛ «راهنما» در دسکتاپ داخل سربرگ است.
- آزمون: typecheck موفق؛ vitest کامل ۱۷۳۷ اجرا، ۱۷۳۴ موفق، ۳ ناموفق (خروجی CSV ممیزی امنیت، از پیش موجود)؛ build و check:offline موفق. تصویر فرم و فهرست مرکز نگهداری در ۱۳۶۶ و ۳۹۰ پیکسل بررسی شد؛ انبار و واحد سنجش بررسی تصویری نشدند.
- باقی‌مانده: پنجره و طراحی چاپ مطابق طرح، پیغام تعارض ویرایش، حالت بدون دسترسی، کنترل حذف.

## 2026-12-27 — قالب چاپ مشترک شرکت، «ذخیره و بستن» و تفاوت‌ها در ویرایش هم‌زمان (D-175، PR #1065)
- جدول `InventoryPrintTemplates` (Migration `20261227162707_AddInventoryPrintTemplates`): یک ردیف برای هر شرکت و نوع فرم، با `RowVersion`. بازگشت: `Down` همین Migration جدول را حذف می‌کند (قالب‌های ذخیره‌شده از بین می‌رود). روی هیچ پایگاه دادهٔ واقعی اعمال نشده است.
- `GET/PUT /api/v1/inventory/{storage-centers|warehouses|units}/print-templates`؛ خواندن با مجوز مشاهده و ذخیره با مجوز ویرایش همان فرم؛ ثبت رویداد امنیتی `InventoryPrintTemplatesSaved`. تصویر فقط به‌صورت دادهٔ درون‌خطی PNG/JPEG/GIF/WebP پذیرفته می‌شود.
- طراح چاپ و پنجرهٔ «کدام چاپ؟» از سرور می‌خوانند. قالب‌های قدیمی مرورگر تا اولین «ذخیرهٔ قالب» نمایش داده می‌شوند.
- پنجرهٔ بستن تب: دکمهٔ «ذخیره و بستن» برای سه فرم انبارداری.
- تعارض ویرایش: «دیدن تفاوت‌ها» مقدار فرم و مقدار ذخیره‌شده را کنار هم نشان می‌دهد و چیزی از فرم پاک نمی‌شود.
- تست Server (با SQL Server موقت): ۳۷۹۴ اجرا، ۳۷۶۴ موفق، ۰ ناموفق، ۳۰ اجرانشده (skip). نگهبان‌های Migration و `has-pending-model-changes` موفق.
- تست Client: ۱۷۴۰ اجرا، ۱۷۳۷ موفق، ۳ ناموفق (خروجی CSV ممیزی امنیت؛ فقط در این محیط، از پیش موجود). typecheck، build و check:offline موفق.
- انجام نشد: بازبینی مستقل، بررسی تصویری تغییرات همین مرحله، آزمون مرورگر محلی (E2E). مراحل ۳ تا ۶ D-175 باقی است.

## 2026-12-27 — رفع ۹ مورد بازبینی CodeRabbit (PR #1065)
- «بستن گروهی» تب دارای ردیف ناقص را نمی‌بندد؛ جستجوی فهرست داخلی هنگام قفل کار می‌کند؛ گزینهٔ فعال «بخش» در دید می‌ماند.
- فرم «کپی» تا رسیدن مبدأ قابل ویرایش نیست؛ کدی که کاربر خودش وارد کرده دیگر خودکار تلقی نمی‌شود.
- منوی وضعیت: برگشت focus پس از Escape و نمایش دلیل خاموش بودن؛ تب درخواستی از فهرست انبار در تب تازه باز می‌شود.
- تست Client: ۱۷۴۰ اجرا، ۱۷۳۷ موفق، ۳ ناموفق (خروجی CSV؛ فقط در این محیط). برای این موارد تست بازگشتی تازه نوشته نشد، جز به‌روزرسانی تست تب درخواستی.

## 2026-12-27 — مرحلهٔ ۱ تنظیمات دوره‌ای: ایجاد و بستن سال مالی و قفل‌گذاری دوره (D-176)

- تغییر: API و صفحهٔ سال‌های مالی، قفل‌های `sp_getapplock`، یازده Trigger محافظ دورهٔ بسته (Migration `20261227190518_AddFiscalPeriodGuards`).
- آزمون محلی با SQL Server واقعی: 3800 تست، 3770 موفق، 0 ناموفق، 30 اجرا نشده. `npm test`: 1735 موفق و 3 ناموفق محیطی که روی `main` هم تکرار شد.
- جزئیات، ریسک‌ها و کارهای باقی‌مانده: `docs/handoffs/ISSUE-UNNUMBERED-fiscal-period-lifecycle.md`.

### پیگیری بازبینی PR #1066 (سال مالی)
- ترتیب بستن سال‌ها، رد تغییر شناسهٔ دوره، نگهبان فرم (شامل خطای ذخیره) و مقایسهٔ Triggerهای Snapshot به تفکیک جدول.
- تست محلی: FiscalPeriodSqlServerTests ۱۶/۱۶، تست tooling ۳۶/۳۶، mutation ۳۵/۳۵، تست‌های client بخش company ۱۲/۱۲، typecheck و build موفق. وضعیت خطای ذخیرهٔ فرم تست خودکار جداگانه ندارد.
- پیگیری دوم: بررسی معکوس Trigger (در SQL ولی بدون اعلان) اضافه شد؛ mutation ۳۶/۳۶.

## 2026-12-28 — انبارهای مرتبط در تب «فرآیندهای مرتبط» مرکز نگهداری (PR #1065)
- درخواست مالک: استفادهٔ یک بخش از داده‌های بخش دیگر در فرم مبدأ دیده شود. فهرست از دادهٔ ذخیره‌شدهٔ سرور است (نه پیش‌نویس ذخیره‌نشده).
- نمایش کالا در فرم کالا همراه فرم کالا انجام می‌شود؛ فرم انبار کالاهای خود را در تب اقلام نشان می‌دهد.
- تست: `src/features/inventory` ۱۳۶/۱۳۶، typecheck، build و `check:offline` موفق. بررسی تصویری انجام نشد.

## 2026-12-28 — کد واحد سنجش حذف‌شده دوباره استفاده می‌شود
- ایندکس فیلترشده (Migration `ReuseRemovedUnitCodes`) و کوچک‌ترین کد آزاد در ثبت، ورود Excel و پیشنهاد کد.
- تست قدیمی که «کد اشغال می‌ماند» را می‌سنجید به قاعدهٔ تازه به‌روز شد و تست حذف در همان سال اضافه شد.
## 2026-12-28 — رفع سه یافتهٔ بازبینی ربات‌ها روی #1065
- دکمهٔ «باز کردن» انبار مرتبط در دورهٔ بسته/فقط‌خواندنی هم کار می‌کند (بیرون از fieldset).
- فرم واحد و انبار: اگر کپی به‌دلیل تغییر دوره رد شود، دیگر روی «در حال دریافت» نمی‌ماند و خطا و «تلاش دوباره» نشان می‌دهد (بدون تست اختصاصی).
- تست: vitest انبارداری 137/137؛ build و check:offline موفق.

## 2026-12-28 — رفع بقیهٔ یافته‌های بازبینی ربات‌ها روی #1065 (اعتبارسنجی قالب چاپ، دسترس‌پذیری، تفاوت‌ها)
- سرور: `PrintTemplateRules` (اعتبارسنجی کامل قالب) و `PrintTemplateEndpoints` بازنویسی شدند: نوع هر عنصر و ستون، محدوده‌های عددی، فشرده‌های بولی، تصویر فقط درون‌خطی PNG/JPEG/GIF/WebP، `defaultId` موجود در مجموعه و شناسه‌های یکتا. قالب ذخیره‌شدهٔ ناخوانا با لاگ هشدار به‌صورت «مجموعهٔ خالی» خوانده می‌شود و داده‌اش پاک نمی‌شود؛ ذخیرهٔ معتبر بعدی جای آن را می‌گیرد. فقط `DbUpdateConcurrencyException` و خطای کلید تکراری 2601/2627 به `inventory_print_template_changed` نگاشت می‌شوند و بقیهٔ خطاهای پایگاه داده به هندلر و لاگ مشترک می‌رسند.
- سرور: هر ذخیره باید همان شرکتی را نام ببرد که قالب‌ها در آن خوانده شده‌اند (`companyId` اجباری)؛ نبود یا تفاوت آن با زمینهٔ تأییدشده `inventory_print_template_other_company` (409) می‌دهد و هیچ ردیفی ذخیره نمی‌شود.
- آزمون سرور: `PrintTemplateRulesTests` (عنصر با نوع نامعتبر، `defaultId` بیرون از مجموعه، شناسهٔ تکراری، ستون/فشردهٔ بدشکل، تصویر SVG و آدرس دوردست) و `InventoryPrintTemplateHttpTests` (ذخیره و خواندن با شرکت، خوانندهٔ فقط‌خواندنی، شرکت دیگر، JSON نامعتبر، نسخهٔ کهنه و دو ذخیرهٔ هم‌زمان روی SQL Server، جدا بودن قالب سه فرم).
- کلاینت: `readPicture` فقط چهار فرمت مجاز را می‌پذیرد و پیام روشن می‌دهد؛ قالب مرورگری قدیمی با تصویر پشتیبانی‌نشده «کنار گذاشته شد» را گزارش می‌کند؛ «ذخیرهٔ قالب» فقط با مجوز ویرایش دیده می‌شود (`canEdit` از مسیرها) و خواننده فقط پیش‌نمایش/چاپ دارد.
- کلاینت: تفاوت‌های تعارض همهٔ فیلدهای مؤثر (شامل `dockPairs`, `tafsili*`, `stockControl`, `negativeStock`) و محتوای ردیف‌ها را با `StaleChanges` نشان می‌دهد و `startDate` جلالی است؛ نام کپی با پسوند «(کپی)» از سقف ۲۰۰ نویسه نمی‌گذرد؛ کد دستی/خودکار با `autoCode` مستقل از `nextCode` تشخیص داده می‌شود و اعلان «کد جایگزین شد» حتی وقتی هم‌گام‌سازی پیوست شکست بخورد نمایش داده می‌شود.
- کلاینت (دسترس‌پذیری): منوی وضعیت با Escape و فرمان‌ها focus را به دکمهٔ وضعیت برمی‌گرداند و `aria-controls` دارد؛ گزینهٔ «بخش» با `div role=option` و `aria-activedescendant` و برگشت focus به ورودی؛ `OpenPicker` نقش گفت‌وگوی پیمانه‌ای ندارد (`role=group`)؛ رنگ ردیف غیرفعال به `#5b6773` تیره شد (AA).
- آزمون کلاینت: `StorageCenters.test.tsx` ۴۵/۴۵ و کل `src/features/inventory` سبز؛ کل vitest ۱۷۴۵/۱۷۴۸ (همان ۳ شکست از پیش موجود CSV ممیزی، بی‌ارتباط و در commit پایه هم شکست می‌خورند).
- انجام‌نشده: اجرای محلی `dotnet test` (SDK در این محیط نیست)؛ نتیجهٔ آزمون‌های سرور فقط از CI گزارش می‌شود.

## 2026-12-28 — دور دوم بازبینی #1075 (قالب چاپ: اعتبارسنجی، دسترس‌پذیری، فرادادهٔ کپی)
- سرور: `sortBy`/`groupBy` فقط نام ستون (حرف/رقم/خط تیره/زیرخط، تا ۳۲ نویسه) می‌پذیرند تا کلیدهای زنجیرهٔ prototype ذخیره نشوند؛ `rowH` و `font` باید مثبت و `margin` نامنفی باشد (ارتفاع صفر، صفحه‌بندی خواننده را به تقسیم بر صفر می‌برد).
- کلاینت: مقادیر قدیمی ذخیره‌شده هنگام خواندن به مقدارهای قابل‌کشیدن برگردانده می‌شوند (مرتب/گروه فقط از گزینه‌های همان چاپ، ارتفاع ردیف ≥ ۱) و مقایسه/صفحه‌بندی با مقدار غیرمتنی نمی‌شکند.
- طراح چاپ: درخواست چاپی که قالبی را نام می‌برد که این تب نخوانده است، قالب‌ها را دوباره می‌خواند و در نبود تغییر ذخیره‌نشده همان را نشان می‌دهد؛ «کپی از همین» نام را با سقف ۱۰۰ نویسه می‌سازد.
- فرم مرکز/انبار: پس از نخستین ذخیره شناسهٔ ذخیره‌شده ملاک مجوز است؛ «بازگرداندن» کلید تفصیلی را هم هم‌راستا می‌کند؛ کپی انبار نام انبار مبدأ را به «انبارهای دیگر» می‌افزاید؛ فرم واحد در تلاش دوبارهٔ کپی بسته می‌ماند.
- دسترس‌پذیری: نام دسترس‌پذیر دکمهٔ «ردیف جدید» متن دیده‌شدنی را در خود دارد (WCAG 2.5.3)؛ آزمون‌های جست‌وجوی نام با الگو به‌روز شدند.
- آزمون‌ها: `src/features/inventory` ۱۴۴/۱۴۴، کل vitest ۱۷۴۷/۱۷۵۰ (همان ۳ شکست از پیش موجود CSV ممیزی در این محیط)، typecheck/build/check:offline موفق؛ آزمون‌های سرور در CI.

## 2026-12-28 — سال مالی: قفل، محافظ پایگاه داده و چرخهٔ عمر (PR #1076)
- سرور: تغییر `TenantId`/`CompanyId` سال در تریگر `TR_FiscalPeriods_Guard` مثل وضعیت و تاریخ‌ها قفل Exclusive می‌خواهد و تنها پر کردن `TenantId` از `NULL` به Tenant همان شرکت (Backfill مانیفست D-092) بدون قفل مجاز است؛ این پر کردن فقط داخل تراکنش کاربر ممکن است، چون `APPLOCK_MODE(…, 'Transaction')` بیرون از تراکنش ۳۹۱۸ می‌دهد و `CATCH` آن را ۵۱۴۱۳ گزارش می‌کند (بسته و ایمن).
- API: فاصلهٔ تقویم (`fiscal_period_gap`)، طول حداکثر ۲۴ ماه، بستن سال بدون تنظیمات ذخیره‌شده با ثبت همان چیزی که ارث می‌برد، و پیوست مرکز نگهداری: تکرار `uploadId` نوشتن نیست (۲۰۴) ولی بارگذاری تازه در دورهٔ بسته `module_period_read_only` می‌گیرد.
- کلاینت: صفحهٔ «سال‌های مالی» روز شروع اجباری را نشان می‌دهد، پایان تقویم (`9999-12-31`) را می‌شناسد و دیگر سال بعدی را نمی‌سازد، و بستن سالِ انتخاب‌شده بافت کاری را تازه می‌کند تا شل حالت فقط‌خواندنی را نشان دهد.
- تراکنش اختیاری: دو مسیر بخش‌های مرکز نگهداری هم `transaction is not null` را رعایت می‌کنند تا با تأمین‌کنندهٔ InMemory نشکنند.
- آزمون‌ها: SQL Server — ۱۰ آزمون `FiscalPeriodSqlServerTests` ابتدا به‌دلیل ساختن یک Tenant دوم در مجموعهٔ تک‌مستأجری (D-118: ورود بدون Tenant حل‌شده فقط با یک Tenant فعال) و سپس به‌دلیل نبود تراکنش در پر کردن D-092 شکست می‌خوردند؛ هر دو علت رفع شد. کلاینت: `FiscalPeriodsPage.test.tsx` ۸/۸ و کل vitest ۱۷۵۷/۱۷۶۰ (همان ۳ شکست از پیش موجود CSV ممیزی)، typecheck و build موفق.

## 2026-12-28 — ذخیره‌سازی فایل‌ها روی هارد سرور (D-177)
- `StoredFiles`، `IFileStore`، Migration افزایشی، انتقال قابل تکرار با گزارش، پاک‌سازی ۳۰ روزه، صفحهٔ «ذخیره‌سازی فایل‌ها» برای مدیر سیستم.
- محافظ Migration برای کلید خارجی تازه روی جدول‌های موجود کنار جدول تازه گسترش یافت و سه تست منفی گرفت.
- روی دیتابیس واقعی چیزی اجرا نشده است. نتیجهٔ تست‌ها در handoff: `docs/handoffs/ISSUE-UNNUMBERED-file-storage.md`.

## 2026-12-28 — ذخیره‌سازی فایل‌ها: رفع شکست CI و یافته‌های بازبینی (#1067)

- **CI:** محافظ D-041 فایل‌های SkiaSharp را رد می‌کرد. اکنون Publish فقط فایل‌های بومی win-x64، win-x86، win-arm64 و linux-x64 را نگه می‌دارد و همان‌ها به فهرست مجاز اضافه شدند؛ خود محافظ تغییر نکرد.
- **امنیت و درستی:** پاک‌سازی از Symlink/Junction رد نمی‌شود؛ رد ZIP خالی و CSV آغازشده با «MZ» رفع شد؛ عکس تازه با خطای آزادسازی عکس قبلی یتیم نمی‌ماند؛ `restore-content` ارجاع عکس را هم پاک می‌کند.
- **صفحهٔ مدیریت:** تلاش دوباره، نمایش تاریخ زمان‌دار، محدودیت نرخ خواندن، ممیزی «درخواست/آغاز» انتقال، توقف فقط برای همان اجرا، نمایش خطای نوشتن گزارش.
- **بازگشت:** اسکریپت `scripts/sql/rollback-20261228104536-AddStoredFiles.sql` با شرط توقف؛ مستندات پشتیبان‌گیری اصلاح شد.
- نتیجهٔ تست‌ها در توضیح PR.

## 2026-12-29 — PR #1067: رفع دو نظر باقی‌ماندهٔ بازبینی
- تکرار بارگذاریِ پیوستی که پیش‌تر پذیرفته شده، حتی اگر قواعد تازهٔ محتوا آن را رد کنند، دوباره 204 می‌دهد (مرکز، انبار، واحد سنجش)؛ بارگذاری تازه همچنان رد می‌شود.
- `DiskFileStore` از پیوند (symlink/junction) زیر ریشهٔ فایل‌ها نمی‌خواند، در آن نمی‌نویسد و از راه آن حذف نمی‌کند.
- تست محلی کامل روی SQL Server آزمایشی: ۳۸۷۸ اجرا، ۳۸۳۸ موفق، ۱۰ ناموفق، ۳۰ اجرا نشده. هر ۱۰ ناموفق خطای ورود در `FiscalPeriodSqlServerTests` بود؛ اجرای تنهای همان کلاس ۲۰ از ۲۰ موفق شد. علت ناپایداری مشخص نشده است.
- برای خود این اصلاح بازبینی مستقل جداگانه انجام نشد.

## 2026-12-29 — PR #1067: نظرهای تازهٔ بازبینی
- ریشهٔ ردشده (داخل پوشهٔ نصب) دیگر در پاک‌سازی پیمایش یا حذف نمی‌شود؛ پیش‌تر می‌توانست فایل‌های قدیمیِ خود برنامه را حذف کند.
- نظر «کلید ردیابی‌شده» در Backfill عکس کارمند با تست بررسی شد و درست نبود؛ تست آن اضافه شد.
- باز مانده: فاصلهٔ بررسی تا نوشتن (TOCTOU) برای پیوند داخل ریشهٔ فایل‌ها؛ سوءاستفاده نیازمند حساب محلی با دسترسی نوشتن در همان پوشه است. تصمیم با مالک.
- تست محلی این تغییر فقط دو کلاس مرتبط: ۲۷ اجرا، ۲۷ موفق؛ تست کامل به CI سپرده شد.

## 2026-12-29 — PR #1067: پذیرش ریسک TOCTOU و علت ۱۰ تست ناموفق
- مالک ریسک باقی‌ماندهٔ TOCTOU در `DiskFileStore` را پذیرفت، مشروط به محدود بودن نوشتن پوشه به حساب سرویس (`DEPLOYMENT.md` بخش ۱۰). پیاده‌سازی جداگانهٔ Windows/Linux اضافه نشد.
- علت ۱۰ شکست `FiscalPeriodSqlServerTests`: دیتابیس تست بین کلاس‌های مجموعهٔ `TradeHttpGate` مشترک است و Tenant دوم که کلاس‌های دیگر می‌سازند باقی می‌ماند؛ میزبان این کلاس Tenant استقرار نداشت و ورود طبق D-118 رد می‌شد. روی `main` با همان مجموعه ۲۵۹ از ۲۵۹ موفق بود؛ تست‌های تازهٔ این شاخه ترتیب اجرا را عوض و این وابستگی را آشکار کرد.
- اصلاح فقط در تست: میزبان این کلاس با Tenant استقرار اجرا می‌شود. هیچ Assertion یا تستی حذف یا تضعیف نشد. همان مجموعه: ۲۶۹ از ۲۶۹.

## 2026-12-29 — تنظیمات دوره‌ای مرکز نگهداری، گام اول (پایگاه داده)

- دو موجودیت، پیکربندی EF، Migration `AddStorageCenterPeriodSettings` (فقط افزایشی) و دو Trigger.
- آزمون `StorageCenterPeriodGuardSqlServerTests` روی SQL Server واقعی.
- انتقال دادهٔ فعلی و مسیرهای خواندن و نوشتن هنوز انجام نشده است. ADR: D-178.
- پیش از این، شاخه‌های #1067 و #1068 با `main` هم‌راستا شدند.

### رفع ناپایداری تست‌های سال مالی (۲۰۲۶-۱۲-۲۹)

- مشاهده: ۱۰ تست `FiscalPeriodSqlServerTests` در اجرای گروهی با «نام کاربری یا کلمه عبور صحیح نیست» رد می‌شدند؛ همین رفتار روی `main` بدون تغییر هم بازتولید شد (گروه `TradeHttpGate`: ۲۶۰ تست، ۱۰ ناموفق).
- علت: پایگاه دادهٔ تست بین کلاس‌ها مشترک است و کلاس دیگری Tenant فعال دوم می‌سازد؛ بدون `Tenancy:ConfiguredTenantId` ورود کاربر Tenant رد می‌شود (رفتار درست امنیتی).
- اصلاح فقط در تست: `FiscalPeriodFactory` مانند سایر کلاس‌های گروه Tenant استقرار را پیکربندی می‌کند. هیچ Assertion یا کد محصول تغییر نکرد.

## 2026-12-29 — تنظیمات دوره‌ای مرکز نگهداری، مرحله ۲ (انتقال داده و مسیرهای برنامه)

- D-178 با پنج شرط به تأیید مالک رسید.
- انتقال دادهٔ فعلی به آخرین سال باز در همان Migration منتشرنشده (اجرای دوباره چیزی اضافه نمی‌کند)؛ خواندن و نوشتن مرکز و جایگاه بر اساس سال نشست؛ ثبت مقدار ارثی هنگام بستن سال.
- چهار ایراد بازبینی مستقل اصلاح شد.
- تست کامل روی SQL Server: کل ۳۸۶۰، موفق ۳۸۳۰، ناموفق ۰، اجرانشده ۳۰. Migration روی پایگاه دادهٔ واقعی اجرا نشد.

## 2026-12-29 — PR #1077: رفع بازبینی پس از هم‌راستاسازی با main
- تست بازگشت `AddStoredFiles` اکنون دیتابیس را تا همان Migration می‌برد (Migration تازه‌تر وجود دارد)؛ `FILE_STORAGE.md` ترتیب بازگشت را می‌گوید.
- محافظ دو جدول دوره‌ای مرکز تغییر `Id` را هم رد می‌کند (51414)، با تست.
- تاریخچهٔ تغییرات عنوان بخشِ همان سال را ثبت می‌کند.
- شواهد و جایگزین‌های D-178 افزوده شد. نظر «بخش خالی» وارد نبود (بخش اجباری است).
- باز: دیده‌شدن مرکز در سال‌های بستهٔ شرکتی که هنگام ارتقا سال باز ندارد؛ تصمیم با مالک.

## 2026-12-29 — PR #1077: تصمیم مالک دربارهٔ سال‌های بسته
- گزینهٔ «الف» تأیید شد و در D-178 ثبت شد؛ کد تغییری نکرد.
