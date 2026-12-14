# تحویل وظیفه — ISSUE-929-accounting-scope-adr

- **Issue:** [#929](https://github.com/hamidreza1394/Accounting/issues/929) — مرحله ۴ (ADR و ممیزی S3-0)
- **تاریخ:** 2026-12-09
- **وضعیت:** فقط مستندات؛ ADR `Proposed/NeedsApproval`؛ پیاده‌سازی `NotImplemented`.
- **تغییر:** ADR جدید D-141 (شماره از انتهای `DECISIONS.md` خوانده شد؛ پس از D-140)، `docs/ACCOUNTING_SCOPE_AUDIT.md`، ردیف `INDEX.md`، `WORK_LOG.md`. بدون کد، Schema و Migration.
- **تحلیل:** معمار مستقل (فقط‌خواندنی)؛ Build/Test اجرا نشد. جزئیات و موارد بررسی‌نشده در سند ممیزی.
- **تصمیم‌های مالک:** تأیید A2، OD-34، OD-35، Tenant در Cloud (D-093)، M1/M2، سرویس مجوز واحد، روش تعیین اولین مدیر Individual.
- **ریسک:** بدهی نام‌گذاری `CompanyId`؛ Guard نوع Scope در Trade الزامی؛ بازگشت Migration پس از اولین Individual یک‌طرفه.
- **توجه:** محدودیت Individual در #933 (`individual_scope_not_supported`) یک Guard موقت است و به‌عنوان تصمیم دائمی ثبت نمی‌شود.
