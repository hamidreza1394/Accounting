# تحویل وظیفه — ISSUE-1084-universal-ai-phase1

- **Issue:** [#1084](https://github.com/hamidreza1394/Accounting/issues/1084)
- **Agent/مسئول:** Arena.ai Agent Mode
- **تاریخ:** 2026-12-30
- **وضعیت:** کد فاز ۱ پیاده شده و `.NET CI` روی commit `c2d00c1` موفق است؛ adapterهای واقعی و جریان‌های مالی همچنان خارج از فاز ۱ هستند.

## هدف و معیارهای پذیرش
- [x] محل Core و جهت وابستگی با شواهد پروژهٔ مخزن انتخاب شده است.
- [x] قراردادهای Provider، Host، Tool، External API، Form Context، structured response و typed errors تعریف شده‌اند.
- [x] API عمومی External API انتخاب URL دلخواه یا HTTP آزاد را ممکن نمی‌کند.
- [x] Form Context ساختار/version/read-only و metadata نوع‌دار را provider-neutral توصیف می‌کند.
- [x] Fake Provider/Host/Tool/API Adapter و قراردادهای منفی برای تست بدون شبکه/Key/DB نوشته شده‌اند.
- [x] Build و تست‌های مربوطه با خروجی واقعی روی runner .NET 10 اجرا و سبز شدند — [run `52714752474`](https://github.com/hamidreza1394/Accounting/actions/runs/52714752474).
- [x] Migration، package یا endpoint غیرضروری اضافه نشده است.
- [x] handoff، WORK_LOG و سند معماری/پیاده‌سازی به‌روز شده‌اند.

## خلاصه تغییرات
- افزودن `Modules/AI/AI.Core` با قراردادهای provider-neutral، registry/resolution، engine، host connector، tool catalog/executor، external API boundary و form metadata.
- افزودن Options/validation، credential reference، timeout/cancellation و error normalization بدون نشت secret/endpoint/provider internals.
- افزودن Fakeها و تست‌های قرارداد در `tests/Template.Tests/AI/` و گاردهای معماری/publish allow-list.
- سخت‌گیری بازبینی: زوج provider/model و default pair، اجبار FiscalPeriod scope، snapshotهای read-only و immune به mutation برای registrationها، validation دقیق field/schema و bounded wait برای adapterهایی که cancellation را نادیده می‌گیرند.
- ثبت حداقل DI options/registry در `Server`؛ بدون ثبت Provider یا Host واقعی.

## فایل‌های مهم تغییرکرده
- `Modules/AI/AI.Core/` — هسته مستقل و بدون ProjectReference/PackageReference.
- `tests/Template.Tests/AI/` — Fakeها و contract/negative/security tests.
- `Server/Infrastructure/AI/AiCoreServiceCollectionExtensions.cs` و `Server/Program.cs` — Options و حداقل DI.
- `Server/Server.csproj`، `tests/Template.Tests/Template.Tests.csproj`، `Template.sln` — wiring پروژهٔ جدید.
- `scripts/lib/publish-assembly-allowlist.txt` — allow-list مشترک Bash/PowerShell برای `AI.Core.dll` و PDB.
- `docs/AI_INTEGRATION_ENGINE.md`، `docs/ARCHITECTURE.md`، `docs/INDEX.md`، `docs/PROJECT_STATUS.md`، `docs/WORK_LOG.md` — مستندات و وضعیت واقعی.

## تصمیم‌های فنی
- تست‌ها در پروژهٔ موجود `Template.Tests` نگه داشته شدند تا پروژهٔ test و تغییر shard/baseline غیرضروری نشود.
- فقط Read tool در فاز ۱ قابل اجرا است؛ Draft/Write/External و R4 fail-closed remain.
- هیچ HTTP client یا provider SDK اضافه نشد؛ External API فقط contract/registry/validation با Fake test دارد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet restore/build/test` در sandbox | اجرا نشده | .NET SDK موجود نیست؛ Microsoft/NuGet hosts در sandbox مسدود هستند. |
| `.NET CI` روی `c2d00c1` | موفق — [run `52714752474`](https://github.com/hamidreza1394/Accounting/actions/runs/52714752474) | Restore، Build، هر دو Test shard، Publish، Windows Publish، E2E، Client، Scripts، Secret Scan و skipped-test identity gate موفق بودند. |
| C# syntax parse با tree-sitter | موفق — ۶۹ فایل، ۰ خطای syntax | جایگزین Build semantic/type-check نیست؛ Build واقعی توسط CI تأیید شد. |
| `python3` XML/project checks | موفق | csprojها قابل پارس و project entries موجودند. |
| `git diff --check` | موفق | در بررسی نهایی این revision اجرا شد. |
| `python3 scripts/check_static_assets.py` | موفق — PASS | هیچ reference خارجی CDN در assets application-owned یافت نشد. |

## امنیت، داده و سازگاری
- هیچ Migration، table، DB write، UI، endpoint، background job یا real external call افزوده نشده است.
- Tenant/Company/Period/User/permissions فقط از Host معتبر resolve می‌شوند و از model arguments حذف شده‌اند.
- هیچ secret واقعی در Git وجود ندارد؛ credential reference به User Secrets/Secret Store/Environment ارجاع می‌دهد.
- External API واقعی و DNS/redirect enforcement برای adapter آینده باقی است.

## ریسک‌ها و کارهای باقی‌مانده
- شواهد Build/test/CI بالا مربوط به کد `c2d00c1` است؛ هر تغییر کد بعدی باید جداگانه راستی‌آزمایی شود.
- production Host Connector، provider adapter، tool executor و external HTTP adapter هنوز پیاده نشده‌اند.
- DNS/redirect checks در external adapter واقعی و جریان confirmation مالی در فازهای بعد باقی است.

## شناسه‌های Git
- Branch: `arena/12653b05-accounting` (شاخهٔ ثابت جلسه؛ branch اختصاصی جدید ساخته نشد).
- Commit کد و آزمون: `c2d00c10b3f15bbb04a90dd4737e0973b846dc5f`.
- Pull Request: [#1086](https://github.com/hamidreza1394/Accounting/pull/1086)؛ merge نشده است.

## پیگیری بازبینی PR #1086 — provider ناهمکار (2026-12-30)

- یافته CodeRabbit روی `AiEngine.cs:67`: هر دو تست پیشین timeout/cancellation از `Task.Delay(..., cancellationToken)` استفاده می‌کردند و اگر bounded wait حذف می‌شد باز هم سبز می‌ماندند.
- رفع: دو تست رگرسیون در `tests/Template.Tests/AI/AiEngineTests.cs` افزوده شد. هر دو provider، توکن لغو را discard می‌کنند و `TaskCompletionSource<AiProviderResponse>` معلق (`RunContinuationsAsynchronously`) برمی‌گردانند؛ تست timeout با `AiCoreOptions.DefaultProviderTimeout = 50ms` انتظار `AiProviderTimeoutException` دارد، تست cancellation پس از تأیید invocation با سیگنال جداگانه توکن caller را لغو می‌کند و انتظار `OperationCanceledException` دارد. هر دو با deadline مستقل ۵ ثانیه‌ای (`WaitAsync`) از hang شدن runner جلوگیری می‌کنند و ناتمام ماندن task provider را assert می‌کنند. تغییر production لازم نبود.
- threadهای بازبینی: چهار thread outdated (CodeAnt روی `IsDateTime`، CodeRabbit روی زوج provider/model، default pair و دقت کران صحیح) در `c2d00c1` با کد و تست متناظر درست شده‌اند؛ thread سورسی درباره exception آداپتور نیز با تست‌های `Adapter_exception_is_normalized_to_a_typed_failure` و `Provider_exception_is_normalized_to_a_typed_failure` پوشش دارد.
- عدم تطابق شاخه‌ها: head قبلی PR برابر `987d291400e3febe22ffcb7590b47d3f582a3bca` روی `arena/12653b05-accounting` بود و با `main` در `docs/WORK_LOG.md` تضاد داشت. ادغام `main` و این تست‌ها روی شاخه جلسه فعلی انجام شد تا commit نهایی descendant مستقیم head PR باشد و بدون force-push قابل انتقال به شاخه مبدأ PR باشد؛ PR #1086 merge نشده است.
- آزمون محلی: `bash scripts/dev/install-dotnet.sh` به‌علت خطای TLS هنگام خواندن `https://builds.dotnet.microsoft.com/.../releases.json` متوقف شد. نتیجه Build/Test فقط از CI روی head نهایی معتبر است.
