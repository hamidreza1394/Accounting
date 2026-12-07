# تحویل وظیفه — ISSUE-UNNUMBERED-license-v3-customer-policy

- **Issue:** UNNUMBERED (مرحلهٔ ۲ ترتیب هشت‌گامی Rollout در D-137)
- **Agent/مسئول:** Claude (Lead) با `code-reviewer` و `security-reviewer`
- **تاریخ:** 2026-12-07
- **وضعیت:** پیاده‌سازی‌شده برای محدودهٔ این PR (Policy خالص و Resolver)؛ v3 در Runtime فعال نیست (عمدی). `Verified` فقط پس از CI سبز.
- **وابستگی:** این PR روی شاخهٔ PR #907 (Parser/Validator v3؛ هنوز Merge نشده) ساخته شده و فایل‌های #907 را تکرار نمی‌کند. تا Merge شدن #907 باید با base همان شاخه بماند.

## هدف و معیارهای پذیرش
- [x] Policy خالص v3: Subject، تخصیص Company به Subject، تخصیص Feature به Company، entitlement ماژول و `accessUntilUtc`، تفکیک Dedicated/Cloud
- [x] رد تخصیص نامعتبر با کد پایدار و fail-closed (کدهای رزروشدهٔ `LicensePayloadV3ErrorCodes` به‌کار رفتند)
- [x] Resolver: نگاشت Company فقط از `CompanySetupRecord`؛ بدون شناسهٔ کلاینت؛ بدون انتقال/ارث‌بری Subject
- [x] v1/v2 بدون تغییر رفتار؛ v3 همچنان در Runtime/Envelope/Import/Resolver قدیمی رد می‌شود

## خلاصه تغییرات
- `Licensing.Contracts/EntitlementPolicyEngine.cs`: متدهای `EvaluateCompanyV3`، `EvaluateModuleV3`، `EvaluateFeatureV3` (فقط FormatVersion=3). بخش «مقدار Feature» از `EvaluateFeature` به `EvaluateFeatureValue` استخراج شد و v2 همان را فرا می‌خواند (رفتار v2 بدون تغییر).
- `Server/.../CustomerCompanyEntitlementResolver.cs`: `ResolveCurrentSubjectEntitlementPayloadAsync` (فقط v3 معتبر و Bound)، `ResolveBoundCompanyReferenceAsync` (فقط `CompanySetupRecord` و همان Installation)، `EvaluateCompanyModuleV3Async`، `EvaluateCompanyFeatureV3Async`. **هیچ مسیر Runtime آن‌ها را صدا نمی‌زند.**
- تست: `tests/Licensing.Contracts.Tests/EntitlementPolicyV3Tests.cs` و `tests/Template.Tests/CustomerV3EntitlementResolverTests.cs`.

## تصمیم‌های فنی (تفسیرهای Lead؛ نیازمند تأیید مالک)
- مرز انقضای Cloud: `now >= accessUntilUtc` یعنی منقضی (`module_subscription_expired`)؛ قرارداد/طراحی مرز را مشخص نکرده است.
- Dedicated: تاریخ Support/Updates هرگز دسترسی را نمی‌بندد؛ وجود `accessUntilUtc` در Dedicated و نبودنش در Cloud هر دو رد می‌شود.
- Seat (`maxUsers`) در v3 ارزیابی نمی‌شود چون استخر سهمیه OD-35 است؛ متد Seat قدیمی همچنان v3 را رد می‌کند.
- Policy خودش پیوندهای تخصیص را دوباره بررسی می‌کند (ماژول/Feature خارج از خرید Subject رد می‌شود) و فرض اعتبارسنجی ساختاری را کافی نمی‌داند؛ Resolver افزون بر آن `ValidatePayloadV3` را اجرا می‌کند.
- تصمیم‌های باز OD-33، OD-34، OD-35، GAP-S1 و D-133 تعیین نشدند؛ AccountingScope و Subject شخص حقیقی خارج از این PR است.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق، 0 Error | |
| `dotnet test tests/Licensing.Contracts.Tests` | اجرا 358، موفق 358، ناموفق 0، skip 0 | پایه PR #907: 314 (۴۴ تست جدید) |
| `dotnet test Template.sln` با SQL Server آزمایشی (Docker محلی) | اجرا 2638، موفق 2628، ناموفق 0، **اجرانشده 10** | ۱۰ skip محیطی (۸ Windows CNG، ۲ تست وابسته به مجوز root) مثل مرحلهٔ ۱ |
| جهش عمدی (`<`→`<=` مرز انقضا؛ حذف بررسی تخصیص ماژول) | ۶ تست قرمز | سپس برگردانده شد؛ ثابت می‌کند تست‌ها رفتار را می‌سنجند |
| `python3 scripts/check_static_assets.py` | موفق | |
| `git diff --check` | تمیز | |
| `tests/Vendor.Host.Tests` | **اجرا نشد** | خارج از `Template.sln`، Vendor تغییر نکرده؛ ۱۷ شکست قبلی (مرحلهٔ ۱) پیش‌موجود بود |

## بازبینی
- `code-reviewer`: بدون یافتهٔ Critical/High؛ رگرسیون v1/v2 دیده نشد. یافته‌های Medium/Low: مستندات (انجام شد)، ثبت مرز انقضا و کار مرحلهٔ Enforcement (در همین سند)، ارجاع تکراری در Policy (اصلاح: رد با `company_reference_duplicate`/`subject_reference_duplicate` + تست)، پوشش تست Resolver (چهار تست/اصلاح افزوده شد)، تکرار حلقه‌های جست‌وجو (نپذیرفته‌شد؛ Nit).
- `security-reviewer`: بدون Critical/High/Medium. Low ۱: مقدار Feature فقط از سهم Company ارزیابی می‌شد؛ اصلاح شد (مقدار خرید Subject هم باید همان درخواست را مجاز کند، وگرنه `allocation_exceeds_purchase`) + تست. Low ۲: Resolver امضا/ابطال/NotBefore/انقضای قرارداد را نمی‌سنجد؛ پیش‌شرط مرحلهٔ Enforcement در این سند ثبت شد. شرط مرحلهٔ بعد: `companyId` باید از Context سروری بیاید که `CompanyAccessService` تأیید کرده است.

## امنیت، داده و سازگاری
بدون Migration، Entity، جدول، ستون، API، UI، Vendor یا Middleware. IsSupportedFormatVersion دست‌نخورده است؛ Runtime همچنان v3 را رد می‌کند و Enforcement/گیت سراسری تغییر نکرد.

## ریسک‌ها و کارهای باقی‌مانده
- **مرحلهٔ Enforcement (۳):** متدهای Resolver و Policy فقط ساختار، Installation/LicenseId و `accessUntilUtc` ماژول را می‌سنجند؛ `NotBefore`، `ExpiresAtUtc`/`Kind` قرارداد و ابطال (Revocation) در آن‌ها نیست و باید پیش از اتصال به Runtime از `ICustomerLicenseRuntimeEvaluator` بیاید. نتیجهٔ این متدها «تصمیم نهایی دسترسی» نیست.
- کدهای رد ساختاری برای تصمیم Runtime بازاستفاده شده‌اند؛ `subject_not_entitled` هم برای نبود Subject و هم برای خریدنشدن ماژول/Feature می‌آید (عیب‌یابی مبهم؛ در صورت نیاز در مرحلهٔ ۳ تفکیک شود).
- اتصال Policy به `CompanyModuleActivationService`/گیت‌ها و منبع DeploymentMode امضاشده: مرحلهٔ ۳.
- ACK اصلاحیه، Vendor v3 و Gate: مرحلهٔ ۴؛ E2E: مرحلهٔ ۵.
- OD-33/34/35، GAP-S1، D-133 و تأیید `GraceDays=0` و مرز انقضا نیازمند مالک است.

## شناسه‌های Git
- Branch: `arena/license-v3-customer-policy-pr3` (پایه: شاخهٔ PR #907)
- Commit / Pull Request: در گزارش پایانی
