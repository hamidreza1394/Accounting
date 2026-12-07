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
- **اصلاح مغایرت با D-137 (دستور مالک، 2026-12-07):** `maxConcurrentSessions` (D-133) اکنون عضو شناخته‌شدهٔ **اختیاری** سطح Installation است (عدد صحیح ۱..۱٬۰۰۰٬۰۰۰؛ در canonical پس از `sequence` و پیش از `limits`؛ نبودن معتبر؛ مقدار نامعتبر `max_concurrent_sessions_invalid`). پذیرش فقط ساختاری است؛ هیچ Enforcement یا سیاست سقف نشست تعیین/اعمال نشد (`NeedsApproval`).
- `GraceDays` در v3 باید ۰ باشد (تأیید مالک، 2026-12-07)؛ کد `grace_days_not_allowed`. مرز Cloud: `now >= accessUntilUtc` یعنی منقضی (تأیید مالک؛ در PR مرحلهٔ ۲ پیاده شده).
- Cloud: `supportUntilUtc`/`updatesUntilUtc` اختیاری و در صورت حضور برابر `accessUntilUtc`؛ canonical حضور را حفظ می‌کند.
- مقایسهٔ مقدار سقف‌ها (OD-35) پیاده نشد.
- **اصلاح سازگاری (بازبینی مالک):** نسخه‌های غیر از ۳ دقیقاً مسیر قبلی را می‌روند (≤۱ → DTO نسخهٔ ۱؛ ≥۲ و ≠۳ → DTO سخت‌گیر نسخهٔ ۲) و `payload_structure_invalid` را از `StructuralValidation` می‌گیرند؛ کد جدید برای نسخه‌های ۰ و ≥۴ ساخته نمی‌شود. اثبات: آزمون تفاضلی Base (`73c2c95`) در برابر Branch روی هش Canonical v1/v2، Parse نسخه‌های ‎-1،0،1،2،4،5،99 و ورودی‌های مخرب: خروجی ۳۹ خط **یکسان**.
- Vendor Issuer باید ترتیب canonical v3 را رعایت کند (PR صدور).

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق، 0 Error | Warningهای جدید فقط CA1707 در نام آزمون‌ها (قرارداد مخزن) |
| `dotnet test tests/Licensing.Contracts.Tests` | اجرا 314، موفق 314، ناموفق 0، skip 0 | پایه ۲۴۶ |
| `dotnet test Template.sln` با SQL Server آزمایشی (Docker محلی) | اجرا 2582، موفق 2572، ناموفق 0، **اجرانشده 10** | ۱۰ مورد: ۸ تست Windows CNG (پلتفرم) و ۲ تست مجوز فایل (اجرا با root)؛ سرور آزمایشی پس از اجرا حذف شد |
| `dotnet test Template.sln` (بدون SQL Server) | اجرا 2582، موفق 2364، ناموفق 0، اجرانشده 218 | ۲۱۸ تست وابسته به SQL Server در این اجرا skip بود؛ در اجرای بعدی روی SQL Server واقعی اجرا شد |
| `tests/Vendor.Host.Tests` (خارج از Template.sln) | Base `73c2c95`: اجرا 1107، موفق 908، ناموفق 17، skip 182؛ Branch: همان اعداد | **مجموعهٔ ۱۷ ناموفق در Base و Branch یکسان است** (diff نام تست‌ها خالی)؛ علت: پاسخ HTTP 500 هنگام راه‌اندازی Host در این محیط؛ ریشه بررسی نشد |
| `python3 scripts/check_static_assets.py` | موفق | |
| `git diff --check` | تمیز | |

## بازبینی
- `code-reviewer`: بدون باگ منطقی؛ یافته‌های Medium (تغییر کد خطای نسخه‌های غیرمعمول، `maxConcurrentSessions`) در این سند ثبت شد؛ literal کد رد به ثابت تبدیل شد.
- `security-reviewer` (opus): یافتهٔ Low/Medium استثنای Try و Low دفاع در عمق Resolver؛ هر دو اصلاح و آزموده شد. بدون دورزدن امضا/Canonical و بدون مسیر پذیرش v3 در Runtime.

## امنیت، داده و سازگاری
بدون Migration، Schema، API و Gate. Runtime v3 را نمی‌پذیرد؛ هیچ حقی از v3 صادر نمی‌شود.

## ریسک‌ها و کارهای باقی‌مانده
- گام ۲ تا ۸ Rollout (Resolver، Enforcement، آزمون‌های Dedicated/Cloud، readiness، Vendor v3، Staging E2E، باز شدن Gate).
- قواعد Amendment v3 (§۵.۱)، سیاست اجرایی سقف نشست D-133 (`NeedsApproval`)، OD-33/34/35، GAP-S1.
- پیش‌موجود (Base هم دارد، تغییر نکرد): `TryParsePayload` برای `{"formatVersion":"x"}` استثنا (`InvalidOperationException`) می‌دهد؛ جدا از این PR باید برطرف شود.
- در مسیر `TryParsePayload` غیرcanonical، مقادیر غایب پیش‌فرض می‌گیرند؛ فقط مسیر canonical قابل اعتماد است (بررسی Envelope آن را اعمال می‌کند).

## شناسه‌های Git
- Branch: `arena/license-v3-customer-parser-pr2` (پایه: شاخهٔ PR #906)
- Commit / Pull Request: در گزارش پایانی
