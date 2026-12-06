# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-wizard-persistent-chrome

- **Issue:** UNNUMBERED (مأموریت تکمیل Wizard راه‌اندازی مشتری؛ PR اول)
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-06
- **وضعیت:** Implemented (CI و Visual QA ماک‌شده؛ بدون E2E واقعی)

## هدف و معیارهای پذیرش
- [x] Header (عنوان + مرحلهٔ جاری) در بالای Wizard ثابت می‌ماند
- [x] Stepper دقیقاً زیر آن ثابت است، کم‌ارتفاع است (۹۷–۱۱۰px دسکتاپ) و در موبایل فشرده می‌شود
- [x] Footer عملیات (بازگشت، ذخیره و ادامه، ذخیره و ادامه بعداً، لغو) ثابت است؛ در گام ۱ «بازگشت» و در گام ۸ «ذخیره و ادامه» مطابق منطق قبلی غیرفعال/پنهان است
- [x] نوار عملیات فرم‌های داخل گام و Stepper فرم Provisioning با Header/Footer Wizard هم‌پوشان نمی‌شوند
- [x] هیچ فیلد یا پیام اعتبارسنجی زیر Footer پنهان نمی‌شود (`scroll-margin`/`scroll-padding`)

## خلاصه تغییرات
- `CustomerSetupWizard.tsx`: بخش `.vw-setup-chrome` (عنوان، نوار پیشرفت، Stepper)؛ هوک `useWizardChromeMetrics` برای انتشار `--vw-chrome-h` و `--vw-footer-h`؛ Footer با کلاس استاندارد `fn-form-actions`؛ `Card` گام `overflow-visible`؛ متن توضیحی و دکمه‌های «پروندهٔ مشتری» و «بررسی دوباره» از ناحیهٔ ثابت بیرون و در محتوا ماندند تا ارتفاع ثابت کم شود.
- `styles/index.css`: استایل chrome، Stepper هشت/چهار ستونه و حالت فشردهٔ موبایل، آفست نوارهای تو در توی داخل Wizard.
- دو تست جدید در `CustomerSetupWizard.test.tsx`.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/CustomerSetupWizard.tsx` (+ تست)
- `Vendor/Vendor.Web/src/styles/index.css`
- `docs/WORK_LOG.md`، این فایل، تصاویر `docs/handoffs/assets/wizard-chrome-*.png`

## تصمیم‌های فنی
- ارتفاع Header/Footer از اندازه‌گیری زنده می‌آید (نه عدد ثابت)، چون روی موبایل Footer تا سه ردیف می‌شکند. در jsdom بدون `ResizeObserver` فقط مقدار اولیه نوشته می‌شود.
- اسکرول فقط اسکرول صفحه است؛ هیچ اسکرول تو در توی جدید ساخته نشد.
- PR #903 (الگوی «اطلاعات تکمیلی») همین فایل را ویرایش می‌کند؛ این PR فقط ساختار chrome/footer را تغییر می‌دهد و با آن منطق/State مشترکی ندارد. هم‌پوشانی متنی ممکن است و در زمان ادغام باید دستی حل شود.
- خروجی build در `Vendor.Host/wwwroot` Commit نشد. ADR جدید لازم نبود.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `npm run typecheck` | موفق | |
| `npx vitest run` | موفق | ۲۸ فایل، ۳۴۰ تست |
| `node --test tests/vendor-ui/*.test.mjs` | موفق | ۲۹ + ۳۵ + ۲ |
| Visual QA (Chrome/Playwright، API ماک‌شده) | موفق | گام ۱ در ۵ اندازه، گام‌های ۳ و ۶ در ۲ اندازه |
| `dotnet` / SQL Server / E2E / Lint | اجرا نشد | ابزار یا اسکریپت در محیط نیست |

## ریسک‌ها و کارهای باقی‌مانده
- گام ۶/۷ در QA ماک‌شده محتوای کوتاه دارد؛ هم‌پوشانی Stepper داخلی Provisioning با داده واقعی فقط با CSS و محاسبه بررسی شد.
- جمع‌کردن اطلاعات اختیاری فرم مشتری در PR دوم/PR #903 است.
- شاخه: `fix/vendor-wizard-persistent-chrome`
