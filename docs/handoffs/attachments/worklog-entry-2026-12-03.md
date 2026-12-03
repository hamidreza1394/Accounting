## 2026-12-03 — آماده‌سازی مهاجرت Tenant/Company در Trade و ماتریس گیت‌های S3 (فقط مستندات)
- **دامنه:** `main@8fa9cec`؛ بدون تغییر در `Modules/Trade/**`، `Server/**`، `ClientApp/**`، Schema، Migration، Backfill یا API. هیچ ADR/OD جدیدی ثبت و هیچ `Proposed` به `Accepted` ارتقا نیافت.
- **انجام‌شده:** سند `TRADE_TENANT_COMPANY_MIGRATION_PLAN.md`، `TRADE_S3_START_GATES.md` و `TRADE_STATUS_MATRIX_2026-12-03.md`؛ ثبت یافتهٔ دو-Context و اصلاح ردیف‌های کهنه (Entitlement واقعی #874، Core Tenant #869، فرمان `--backfill-tenants`)؛ handoff `docs/handoffs/ISSUE-UNNUMBERED-trade-tenant-migration-s3-gates-2026-12-03.md`.
- **اصلاح بازبینی:** یافتهٔ Greptile دربارهٔ P4 و سناریوی ۱۲ معتبر بود: بررسی‌های پس از مهاجرت اکنون مالکیت قدیمی را روی `CompanyId` می‌سنجند و `TenantId` را جداگانه با `Companies.TenantId` مقایسه می‌کنند (commit `dde2e58`)؛ کوئری‌های P0 بدون تغییر ماندند.
- **ثبت تحویل:** این ورودی `WORK_LOG.md` و ردیف‌های `INDEX.md` در همان PR #879 افزوده شدند؛ محتوای قبلی `WORK_LOG.md` فقط با افزودن در انتهای فایل حفظ شد (بدون بازنویسی یا حذف سابقه).
- **PR مرتبط:** #878 (اصلاح تست ناپایدار) پس از سبزی چهار Check لازم Squash Merge شد (`8fa9cec`)؛ تکمیل Trade نیست.
- **اجرا نشد:** Docker/SQL Server و `FARANOU_TEST_SQLSERVER` در این محیط نیست؛ هیچ تست SQL Server، Migration یا Backfill اجرا نشد.
- **Branch/PR:** `docs/trade-tenant-migration-s3-gates` / PR #879 (بدون Merge؛ Merge فقط با تصمیم مالک).
