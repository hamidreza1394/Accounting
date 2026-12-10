# Handoff: تست بازیابی و هم‌زمانی First Activation (Customer)

- Issue: UNNUMBERED. شاخه: `claude/vendor-v3-activation-recovery-tests` (پایه: شاخه #956).

## تصمیم
Import و Apply در Customer دو تراکنش جدا (Serializable) روی یک DB هستند و رد‌های Apply داخل تراکنش خودشان Audit را Commit می‌کنند؛ تراکنش واحد نیازمند بازطراحی هر دو سرویس حساس است، پس انجام نشد و ادعای Atomicity نمی‌شود (تصمیم مالک). به‌جای آن، ماشین حالت قابل بازیابی (`bootstrap_pending`) با تست واقعی اثبات شد. کد Production تغییر نکرد؛ فقط Hook خطای تست (`ApplyFaultInterceptor` روی `DatabaseContext`) در Host تستی.

## تست‌ها (SQL Server واقعی + Customer Host واقعی روی HTTP)
| سناریو | نتیجه |
|---|---|
| قطع زیرساخت بین Import و Apply: پاسخ غیر OK، `(مجوز,کاربر,شرکت)=(1,0,0)`، فاز `bootstrap_pending`؛ Restart؛ مجوز دیگر ⇒ 409 `activation_closed` بدون نوشتن؛ همان Bundle ⇒ `(1,1,1)`؛ تکرار پس از «پاسخ گم‌شده» بی‌اثر | اجرا شد، پاس |
| دو Host هم‌زمان با یک DB: حداقل یکی OK، بازنده فقط 409/503/400، نتیجه دقیقاً `(1,1,1)`؛ Retry بعدی همگرا | اجرا شد، پاس |
- کل کلاس `VendorV3SubjectEntitlementTests`: 48 اجرا، 48 پاس، 0 شکست.

## اجرا نشد
- Crash واقعی فرایند (kill -9) وسط فعال‌سازی؛ فقط شکست تزریق‌شده در SaveChanges شبیه‌سازی شد.
- Backup/Restore پس از Activation، Replay/Downgrade در سطح HTTP (فقط سطح سرویس)، Cross-Installation در HTTP برای Apply.
