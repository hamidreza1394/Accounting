# تحویل وظیفه — ISSUE-UNNUMBERED-inventory-settings-implementation

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude Code
- **تاریخ:** 2026-12-23
- **وضعیت:** انجام‌شده و بازبینی‌شده؛ CI در انتظار

## هدف و معیارهای پذیرش
- [x] فرم «تنظیمات انبار، کالا و ویژگی» (D-155) در منوی انبار، وابسته به شرکت و دوره مالی
- [x] مجوز جدا برای مشاهده، ایجاد و ویرایش؛ خواندن با هر یک از سه مجوز
- [x] قفل کدینگ پس از اولین کالا و قفل جداگانهٔ هر ویژگی پس از استفاده در ترکیب
- [x] تنظیمات دورهٔ بسته (دوره‌ای که انتقال خورده) فقط خواندنی
- [x] پیام‌های خطای فارسی و مشخص
- [ ] بررسی روی سرور واقعی در مرورگر توسط مالک

## خلاصه تغییرات
- پنج جدول و سه مجوز؛ `GET`/`POST`/`PUT /api/v1/inventory/settings`؛ صفحهٔ `/app/inventory/settings` و منو.
- جدول کالا ساخته نشد و Trade تغییر نکرد.

## فایل‌های مهم تغییرکرده
- `Domain/Inventory/`، `Server/Api/Inventory/`، `Server/Infrastructure/Inventory/`، `ClientApp/src/features/inventory/`
- `Infrastructure/Persistence/Migrations/20261222170452_AddInventoryCodingSettings.cs`
- `Server/Infrastructure/Access/CompanyModuleRuntimeGate.cs`: پارامتر اختیاری `alternativeReadPermissions`، فقط برای endpointهای خواندنی.
- `scripts/ef_model.py`: قاعدهٔ ایندکس کلید خارجی با رفتار EF هماهنگ شد (همراه تست).

## تصمیم‌های فنی
- ظاهر صفحه مطابق طرح نهایی مالک بازنویسی شد (`ClientApp/src/styles/inventory-settings.css`).
- D-155 بخش 19. نخستین ثبت دوره با POST و تغییرات بعدی با PUT است تا هر عملیات مجوز خودش را داشته باشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build -c Release` | موفق | ۰ خطا |
| `dotnet test -c Release` با SQL Server | موفق | ۳۵۰۹ تست: ۳۴۷۹ موفق، ۰ ناموفق، ۳۰ اجرانشده (مخصوص Windows) |
| `has-pending-model-changes` | موفق | تغییری نیست |
| گاردهای Migration و تست‌های آن‌ها | موفق | ۱۱۰ تست |
| `npm run typecheck`، `build`، `check:offline` | موفق | |
| `npm test` | ناموفق (۳ از ۱۵۷۶) | ۱۵۷۳ موفق؛ هر سه تست خروجی CSV که پیش از این تغییر هم روی HEAD شکست می‌خوردند |
| `check_static_assets.py`، `git diff --check` | موفق | |
| نمای ۳۶۰/۷۶۸/۱۱۰۰/۱۴۴۰ | بررسی شد | مقایسه با طرح نهایی؛ با دادهٔ ساختگی، نه سرور واقعی؛ بدون سرریز افقی |
| E2E و CI روی این شاخه | اجرا نشده | |

## بازبینی مستقل
- دور اول: `architect`، `security-reviewer`، `code-reviewer`؛ دور دوم: `security-reviewer`، `code-reviewer`. بدون Critical/High.
- یافتهٔ دور دوم: دور زدن قفل مقدار با شناسهٔ تکراری؛ اصلاح و تست شد.

## امنیت، داده و سازگاری
- تغییر Schema فقط افزایشی است؛ به هیچ نقشی مجوز داده نمی‌شود؛ روی دیتابیس مشتری اجرا نشده است.
- بازگشت: Revert کد؛ `Down` فقط با Runbook.

## ریسک‌ها و کارهای باقی‌مانده
- تا ساخت «تعریف کالا»، `IInventoryItemRegistry` خالی است و قفل‌ها عملاً فعال نمی‌شوند. ثبت کالا و ذخیرهٔ تنظیمات باید با یک قفل مشترک اتمیک شوند.
- عملیات «انتقال دوره» وجود ندارد و هیچ مسیری در برنامه دوره را `Closed` نمی‌کند.
- یکتایی کد و عنوان مقادیر در دیتابیس قید ندارد.
- موارد باز بخش 18 سند.

## شناسه‌های Git
- Branch: `feature/d-155-inventory-settings` (روی شاخهٔ PR #1036)
- Pull Request: ساخته نشده
