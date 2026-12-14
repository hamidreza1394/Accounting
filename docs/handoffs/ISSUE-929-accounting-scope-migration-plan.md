# تحویل: طرح کامل Migration برای AccountingScope (M1/M2) — فقط طراحی

- Issue: 929 (گام ۳). شاخه: `claude/accounting-scope-migration-plan` (پایه: شاخهٔ #937 با ADR D-141).
- وضعیت (D-030): طرح = `Proposed`/`NeedsApproval`؛ پیاده‌سازی Migration = `NotImplemented`. هیچ Migration ساخته یا اجرا نشد و هیچ داده‌ای تغییر نکرد.

## محتوا
`docs/ACCOUNTING_SCOPE_MIGRATION_PLAN.md`: Schema واقعی ۵ جدول، مدل هدف `AccountingScopes`، گام‌های M1/M2، سازگاری TenantId/CompanyId، ماتریس اثر، Rollback، تقسیم PR-3a/PR-3b و پرسش‌های باز.

## نکات مهم
- شکستن PR-3 به M1 افزایشی (PR-3a) و M2 همراه تغییر Navigation (PR-3b) توصیه شده است.
- ریسک‌ها: `DatabaseContext` فقط TenantId را از `Companies` می‌خواند؛ `TradeAuthorizationAdapter` بدون Guard نوع Scope؛ تغییر Navigation حدود ۳۰ فایل Server و ۵۹ فایل تست را درگیر می‌کند.
- انحراف‌های توصیه‌ای از متن D-141 (مدل بدون آینه TenantId، ستون‌های اضافه) نیازمند تصمیم مالک‌اند.
- تولید Migration باید با `scripts/generate_migrations.py` و `verify_migration_model.py` انجام شود.

## اجرا نشد
`dotnet ef`، تست روی SQL Server، اثبات فرض‌های قفل/زمان اجرا (فهرست در بخش ۹ سند).

## تصمیم‌های لازم از مالک
تأیید D-141 (A2)، OD-34، OD-35، Tenant در Cloud (D-093)، و تأیید صریح M1/M2 پیش از هر Migration.
