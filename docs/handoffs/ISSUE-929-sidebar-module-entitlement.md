# تحویل: فیلتر Sidebar و مسیرهای کلاینت بر اساس ماژول فعال شرکت

- Issue: 929 (مسیر نصب واقعی Customer). شاخه: `claude/sidebar-module-entitlement` (پایه: `claude/customer-v3-runtime-enforcement`، #933).
- وضعیت (D-030): کلاینت = `Implemented`؛ Enforcement واقعی همچنان سمت Backend است (فقط Trade امروز Gate ماژول دارد؛ شکاف ثبت‌شده).

## مسئله (از بررسی کد)
سرور `GET /api/v1/me/permissions` فیلدهای `enabledModules` و `modules[]` (`isLicenseEntitled`، `isActivatedInCompany`، `isEffectivelyEnabled`) را برمی‌گرداند ولی ClientApp آن‌ها را دور می‌ریخت و Sidebar فقط با Permission Code فیلتر می‌شد؛ گروه‌های «به‌زودی» همیشه نمایش داده می‌شدند.

## تغییر
- `parseCurrentPermissions` فیلدهای ماژول را می‌خواند؛ نبودن یا بدشکلی → `null` (بدون `ContractError`).
- `lib/modules.ts`: نگاشت گروه ← کد ماژول (`finance`، `sales`، `inventory`، `treasury`، `TRADE_IMPORT`)؛ «حقوق و دستمزد» و «دارایی ثابت» کد ماژول سروری ندارند ← همیشه پنهان.
- Fail-closed: پاسخ بدون ماژول یعنی هیچ ماژولی فعال نیست؛ مدیر نصب هم ماژول خاموش را نمی‌بیند.
- مسیرهای `/trade/*` با `permission: 'module.TRADE_IMPORT'` در Direct URL به حالت Forbidden موجود می‌روند.

## تست‌ها (نتیجهٔ واقعی؛ گزارش Agent، Node 22.23.5)
- `npm run typecheck` موفق؛ `npm run build` موفق؛ `npm run check:offline` موفق (۱۰۴ منبع محلی)؛ `python3 scripts/check_static_assets.py` PASS.
- `npm test` (اجرای نهایی Lead پس از اصلاح بازبینی): ۱۴۵۸ تست، ۱۴۵۵ موفق، ۳ ناموفق. **۳ شکست روی کد پایهٔ بدون تغییر (worktree تمیز) هم تکرار شد** (`securityAuditClient.test.ts` ×۱ و `SecurityAuditPage.test.tsx` ×۲؛ `TypeError: object.stream is not a function`، `Blob.stream` در jsdom محلی) → از قبل موجود و غیرمرتبط؛ CI کلاینت #933 سبز است.
- `dotnet build/test`: اجرا نشد (C# تغییر نکرد).

## بازبینی مستقل (`code-reviewer`): بدون Critical/High
- اصلاح‌شده: کامنت قدیمی `tradeRoutes.tsx`؛ `can()` برای `module.*` اکنون `sameCompany` را هم می‌سنجد (+ تست)؛ handoff/WORK_LOG.
- **نیازمند تأیید مالک:** پنهان‌شدن «حقوق و دستمزد» و «دارایی ثابت» (کد ماژول سروری ندارند) و حذف جایگزین‌های «به‌زودی» ماژول‌های خاموش؛ تغییر رفتار قابل‌مشاهده است (ارتباط با D-081 جایگزین صادقانه).
- باز (UX، غیرحیاتی): پیام Forbidden عمومی برای ماژول خاموش؛ پرش چیدمان Sidebar هنگام بارگذاری؛ تست قفل‌کنندهٔ فهرست گروه‌های بدون `module` (گروه آیندهٔ فراموش‌شده Fail-open می‌شود).
- بررسی امنیتی اختصاصی اجرا نشد (فقط Presentation؛ کنترل واقعی Backend).

## ریسک / باقی‌مانده
- رفتار تغییر کرد: سرور بدون `modules` ← منوی ماژول‌دار و `/trade/*` پنهان.
- Backend: `RequireCompanyModule` در هیچ Endpoint تولیدی جز Trade استفاده نشده؛ ماژول‌های آینده باید Gate بگیرند.
- ماژول‌های جدید کلاینت باید `permission: 'module.<code>'` بگیرند.

## اصلاح قرارداد نهایی Sidebar (بازبینی PR #942، 2026-12-09)
- `ClientApp/src/components/shell/AppSidebar.tsx`: شرط نمایش عنوان گروه از `group.children.some(leaf => leaf.to !== undefined) && leaves.length === 0` به `!leaves.some(leaf => leaf.to !== undefined)` تغییر کرد؛ یعنی عنوان فقط با حداقل یک Leaf واقعی (دارای `to`) که از فیلتر ماژول/مجوز گذشته نمایش داده می‌شود. گروه فقط-Placeholder (حتی ماژول فعال: حسابداری، انبار، فروش، خزانه‌داری، «عمومی») و گروهی که همهٔ Leafهای مسیردارش ممنوع‌اند، کامل (با «به‌زودی») حذف می‌شود.
- prop اختیاری `entries` (پیش‌فرض `navigation`) برای تست منطق عمومی/data-driven با داده مصنوعی افزوده شد؛ رفتار تولیدی بدون تغییر.
- تست‌ها: در `AppSidebarModules.test.tsx` بلوک «group title rule» (Leaf بدون مجوز، فقط بدون `to`، ماژول غیرفعال، گروه غیرماژولی، گروه با Leaf مجاز، و تغییر Company/License با rerender). تست‌های قدیمی که Placeholder گروه خالی را انتظار داشتند (`AppSidebar.test.tsx`، `AppShell.test.tsx`، `TradeIntegration.test.tsx`، `AppSidebarModules.test.tsx`) مطابق قرارداد جدید اصلاح شدند.
- نتیجهٔ واقعی (Node موجود در worktree): `npm run typecheck` موفق؛ `npm run build` موفق؛ `npm run check:offline` موفق (۱۰۴ منبع)؛ vitest فایل‌های Sidebar/permissions/AppShell/TradeIntegration/currentPermissionsModules: ۲۹ فایل، ۲۹۱ تست، همه موفق؛ کل `vitest run` قبل از آخرین اصلاح تست: ۱۴۶۳ تست، ۴ ناموفق = ۳ شکست شناخته‌شدهٔ `object.stream is not a function` (securityAuditClient، SecurityAuditPage ×2) + ۱ تست جدید من که بعد اصلاح (استفاده از عضو بدون نقش) در اجرای هدفمند موفق شد؛ اجرای مجدد کل مجموعه پس از اصلاح انجام نشد. `dotnet`/`check_static_assets.py`: اجرا نشد (Razor/C# تغییر نکرد).
- شکاف‌ها (فقط گزارش): بازخوانی `/me/permissions` فقط با تغییر Company، `visibilitychange` پس از ۶۰ ثانیه، یا 403 انجام می‌شود؛ تغییر License/ماژول در همان تب فعال تا آن زمان در Sidebar دیده نمی‌شود. سمت سرور، Endpointهای تولیدی غیر از Trade هنوز `RequireCompanyModule` ندارند.
