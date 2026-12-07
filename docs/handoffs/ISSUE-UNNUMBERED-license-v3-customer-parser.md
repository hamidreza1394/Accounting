# تحویل وظیفه — ISSUE-UNNUMBERED-license-v3-customer-parser

- **Issue:** UNNUMBERED (مرحلهٔ ۱ ترتیب هشت‌گامی Rollout در D-137)
- **Agent/مسئول:** Claude (Lead) با `architect`، `backend-developer`، `code-reviewer`، `security-reviewer`
- **تاریخ:** 2026-12-07
- **وضعیت:** انجام‌شده برای محدودهٔ این PR؛ v3 در Runtime فعال نیست (عمدی)

## هدف و معیارهای پذیرش
- [x] Parser و Canonical Serializer نسخهٔ ۳ (`Licensing.Contracts`)
- [x] Validator ساختاری v3 با کدهای رد پایدار (`LicensePayloadV3Validation`، `ValidatePayloadV3` فقط با فراخوانی صریح)
- [x] v1/v2 بدون تغییر بایت‌به‌بایت (Golden Vector v2 جدید پیش از Refactor)
- [x] Runtime همچنان v3 را رد می‌کند: `IsSupportedFormatVersion(3)=false`
- [x] Fail-closed برای عضو ناشناخته، کلید تکراری، ترتیب غیر canonical، Offset غیر UTC

## خلاصه تغییرات
- `CurrentFormatVersion` برابر ۲ ماند؛ ثابت جدید `SubjectEntitlementFormatVersion=3`.
- `CanonicalJson`: انشعاب صریح نسخه به‌جای `>=`؛ Serializer/Parser جدای v3 (`CanonicalJsonV3`) با تمایز «property نیامده» و «null صریح».
- مدل `subjects[]` / `moduleTerms` و `SubjectReference` (init) روی `CompanyLicenseEntitlement`.
- guard صریح در `LicenseRevisionRules` برای جانشین v3 (`payload_format_v3_successor_not_supported`).
- دفاع در عمق: `CustomerCompanyEntitlementResolver` نسخهٔ پشتیبانی‌نشده را رد می‌کند؛ `TryParse` v3 استثنا بیرون نمی‌دهد (یافتهٔ بازبینی امنیتی).

## تصمیم‌های فنی (تفسیرهای Lead برای موارد تعریف‌نشده؛ نیازمند تأیید مالک)
- `maxConcurrentSessions` (D-133) **پارس نمی‌شود** و عضو ناشناخته رد می‌شود: شکل آن (محل، نوع، بازه) در D-133 تعریف نشده. باید در PR بعدی با تعریف قطعی اختیاری پذیرفته شود (انحراف از «اولین PR v3 هر دو را بپذیرد»، ثبت‌شده).
- `GraceDays` در v3 باید ۰ باشد (جدول §۴ طراحی)؛ کد `grace_days_not_allowed`.
- Cloud: `supportUntilUtc`/`updatesUntilUtc` اختیاری و در صورت حضور برابر `accessUntilUtc`؛ canonical حضور را حفظ می‌کند.
- مقایسهٔ مقدار سقف‌ها (OD-35) پیاده نشد.
- Parse نسخه‌های ۰ و ۴ به بالا اکنون `payload_format_version_unsupported` است (قبلاً `payload_structure_invalid` پس از Parse)؛ همچنان رد (fail-closed) و آزموده‌شده.
- Vendor Issuer باید ترتیب canonical v3 را رعایت کند (PR صدور).

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق، 0 Error | Warningهای جدید فقط CA1707 در نام آزمون‌ها (قرارداد مخزن) |
| `dotnet test tests/Licensing.Contracts.Tests` | اجرا 314، موفق 314، ناموفق 0، skip 0 | پایه ۲۴۶ |
| `dotnet test Template.sln` | اجرا 2582، موفق 2364، ناموفق 0، **اجرانشده 218** | ۲۱۸ تست SQL Server/Serializable (`FARANOU_TEST_SQLSERVER` تنظیم نبود) |
| `tests/Vendor.Host.Tests` (خارج از Template.sln) | 17 ناموفق پیش‌موجود | طبق گزارش agent روی کد بدون تغییر هم همین ۱۷ بود؛ ریشه بررسی نشد و جداگانه راستی‌آزمایی نشد |
| `python3 scripts/check_static_assets.py` | موفق | |
| `git diff --check` | تمیز | |

## بازبینی
- `code-reviewer`: بدون باگ منطقی؛ یافته‌های Medium (تغییر کد خطای نسخه‌های غیرمعمول، `maxConcurrentSessions`) در این سند ثبت شد؛ literal کد رد به ثابت تبدیل شد.
- `security-reviewer` (opus): یافتهٔ Low/Medium استثنای Try و Low دفاع در عمق Resolver؛ هر دو اصلاح و آزموده شد. بدون دورزدن امضا/Canonical و بدون مسیر پذیرش v3 در Runtime.

## امنیت، داده و سازگاری
بدون Migration، Schema، API و Gate. Runtime v3 را نمی‌پذیرد؛ هیچ حقی از v3 صادر نمی‌شود.

## ریسک‌ها و کارهای باقی‌مانده
- گام ۲ تا ۸ Rollout (Resolver، Enforcement، آزمون‌های Dedicated/Cloud، readiness، Vendor v3، Staging E2E، باز شدن Gate).
- قواعد Amendment v3 (§۵.۱)، تعریف `maxConcurrentSessions`، OD-33/34/35، GAP-S1.
- در مسیر `TryParsePayload` غیرcanonical، مقادیر غایب پیش‌فرض می‌گیرند؛ فقط مسیر canonical قابل اعتماد است (بررسی Envelope آن را اعمال می‌کند).

## شناسه‌های Git
- Branch: `arena/license-v3-customer-parser-pr2` (پایه: شاخهٔ PR #906)
- Commit / Pull Request: در گزارش پایانی
