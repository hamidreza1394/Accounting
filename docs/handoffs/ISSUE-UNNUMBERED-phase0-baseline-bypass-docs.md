# تحویل وظیفه — ISSUE-UNNUMBERED-phase0-baseline-bypass-docs

- **Issue:** UNNUMBERED (شماره‌ای ثبت نشده است)
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-19
- **وضعیت:** انجام‌شده، منتظر بازبینی/تأیید مالک؛ Merge انجام نشده است

## هدف و معیارهای پذیرش
- [x] حذف اشارهٔ منسوخ به ثبت `DevelopmentLicenseBypass` در DI از `docs/PHASE_0_BASELINE.md`.
- [x] حذف `DevelopmentLicenseBypassTests` (فایل در #996 حذف شد) از فهرست تست‌ها و افزودن `TradeDevelopmentNoBypassHttpTests` که واقعاً در main هست.
- [x] اصلاح ردیف «Module activation» که هنوز از Bypass توسعهٔ Trade به‌عنوان رفتار فعلی نام می‌برد.
- [x] بررسی سایر مستندات برای تناقض با کد فعلی؛ بدون تغییر کد، تنظیمات یا رفتار.

## تغییرات
- فقط `docs/PHASE_0_BASELINE.md` (۳ نقطه) + همین Handoff + یک ورودی WORK_LOG.

## شواهد
- `git grep` روی `Server`, `Domain`, `Licensing.Contracts`, `ClientApp/src`, `tests`, `scripts` در main (`363be78`): تنها اشاره‌های باقیمانده در `TradeDevelopmentNoBypassHttpTests` است و عمداً کلید قدیمی را می‌دهد تا ثابت کند اثری ندارد.
- همهٔ نام‌های فهرست تست‌های `PHASE_0_BASELINE.md` در درخت main موجودند (بررسی با `git ls-tree`).
- سایر مستندات (`LICENSING.md`, `DEVELOPMENT.md`, `TRADE_MODULE.md`, `CUSTOMER_ACTIVATION_BOOTSTRAP_DESIGN.md`, `runbooks/FIRST-STAGING-LICENSE-CYCLE.md`) از قبل حذف Bypass را درست گزارش می‌کنند؛ تغییری لازم نبود. اشاره‌های `docs/WORK_LOG.md` و Handoffهای قدیمی تاریخچه‌اند و (Append-only) دست نخوردند.

## اجرا نشد
- `dotnet build/test` و تست کلاینت: تغییر فقط مستندات است.

## ریسک و کار باقی‌مانده
- ریسک رفتاری ندارد (فقط مستندات). با این حال Merge منتظر تأیید و اجازهٔ صریح مالک است؛ بدون آن Merge نمی‌شود.
