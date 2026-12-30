# تحویل وظیفه — ISSUE-1084-universal-ai-phase1

- **Issue:** [#1084](https://github.com/hamidreza1394/Accounting/issues/1084)
- **Agent/مسئول:** Arena.ai Agent Mode
- **تاریخ:** 2026-12-30
- **وضعیت:** ناقص — کد فاز ۱ نوشته شده؛ Build/Test به‌دلیل نبود .NET SDK مسدود است.

## هدف و معیارهای پذیرش
- [x] محل Core و جهت وابستگی با شواهد پروژهٔ مخزن انتخاب شده است.
- [x] قراردادهای Provider، Host، Tool، External API، Form Context، structured response و typed errors تعریف شده‌اند.
- [x] API عمومی External API انتخاب URL دلخواه یا HTTP آزاد را ممکن نمی‌کند.
- [x] Form Context ساختار/version/read-only و metadata نوع‌دار را provider-neutral توصیف می‌کند.
- [x] Fake Provider/Host/Tool/API Adapter و قراردادهای منفی برای تست بدون شبکه/Key/DB نوشته شده‌اند.
- [ ] Build و تست‌های مربوطه با خروجی واقعی اجرا و سبز شوند — مسدود: SDK در دسترس نیست.
- [x] Migration، package یا endpoint غیرضروری اضافه نشده است.
- [x] handoff، WORK_LOG و سند معماری/پیاده‌سازی به‌روز شده‌اند.

## خلاصه تغییرات
- افزودن `Modules/AI/AI.Core` با قراردادهای provider-neutral، registry/resolution، engine، host connector، tool catalog/executor، external API boundary و form metadata.
- افزودن Options/validation، credential reference، timeout/cancellation و error normalization بدون نشت secret/endpoint/provider internals.
- افزودن Fakeها و تست‌های قرارداد در `tests/Template.Tests/AI/` و گاردهای معماری/publish allow-list.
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
| `dotnet restore Template.sln` | اجرا نشده | .NET SDK موجود نیست؛ Microsoft/NuGet hosts در sandbox مسدود هستند. |
| `dotnet build Template.sln --no-restore -c Release` | اجرا نشده | وابسته به restore/SDK. |
| `dotnet test Template.sln --no-build -c Release` | اجرا نشده | هیچ شمارش تست موفق ادعا نمی‌شود. |
| C# syntax parse با tree-sitter | موفق — ۶۷ فایل، ۰ خطای syntax | جایگزین Build semantic/type-check نیست. |
| `python3` XML/project checks | موفق | csprojها قابل پارس و project entries موجودند. |
| `git diff --check` | موفق | در پایان دوباره اجرا می‌شود. |
| `python3 scripts/check_static_assets.py` | موفق — PASS | هیچ reference خارجی CDN در assets application-owned یافت نشد. |

## امنیت، داده و سازگاری
- هیچ Migration، table، DB write، UI، endpoint، background job یا real external call افزوده نشده است.
- Tenant/Company/Period/User/permissions فقط از Host معتبر resolve می‌شوند و از model arguments حذف شده‌اند.
- هیچ secret واقعی در Git وجود ندارد؛ credential reference به User Secrets/Secret Store/Environment ارجاع می‌دهد.
- External API واقعی و DNS/redirect enforcement برای adapter آینده باقی است.

## ریسک‌ها و کارهای باقی‌مانده
- Build/test/CI و static checks رسمی باید روی runner .NET 10 اجرا شوند.
- production Host Connector، provider adapter، tool executor و external HTTP adapter هنوز پیاده نشده‌اند.
- DNS/redirect checks در external adapter واقعی و جریان confirmation مالی در فازهای بعد باقی است.

## شناسه‌های Git
- Branch: `arena/12653b05-accounting` (شاخهٔ ثابت جلسه؛ branch اختصاصی جدید ساخته نشد).
- Commit: شناسه implementation commit در description همین PR ثبت شده است.
- Pull Request: [#1086](https://github.com/hamidreza1394/Accounting/pull/1086)؛ merge نشده است.
