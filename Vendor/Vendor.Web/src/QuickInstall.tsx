import { useState, type FormEvent } from 'react';
import { Button } from '@/components/ui/button';
import { JalaliDateField, useDateFieldValidity } from '@/components/ui/JalaliDateField';
import { formatJalaliNumeric } from '@/lib/jalali';
import { COMPANY_STEP, exportActivationBundle, LICENSE_STEP, packageSubsystems, QuickInstallError, runQuickInstall, type QuickInstallInput, type QuickInstallProgress } from '@/lib/quickInstall';
import { EMAIL_SHAPE } from '@/lib/provisioningValidation';
import { SUBSYSTEM_CATALOG } from '@/lib/subsystemCatalog';
import { useUnsavedChanges } from '@/lib/unsavedChanges';

const INPUT = 'h-10 w-full rounded-md border border-input bg-background px-3 text-sm';
// TRADE_IMPORT is company-scoped (D-059) and cannot be sold on this installation-level path.
const SUBSYSTEMS = SUBSYSTEM_CATALOG.filter(entry => entry.code !== 'TRADE_IMPORT');

// UTC on purpose: the server validates in UTC, so a Tehran date after midnight would not be valid yet.
const today = () => new Date().toISOString().slice(0, 10);
const nextYear = () => {
  const date = new Date();
  date.setUTCFullYear(date.getUTCFullYear() + 1);
  return date.toISOString().slice(0, 10);
};

export function QuickInstall({ canSupport = true }: { canSupport?: boolean }) {
  const [form, setForm] = useState<QuickInstallInput>(() => ({
    customerType: 'Legal', name: '', nationalNumber: '', mobile: '', subsystems: ['finance'],
    deploymentType: 'Dedicated', maxUsers: 10, validFrom: today(), validUntil: nextYear(), support: null,
    adminUserName: 'manager', adminEmail: '',
  }));
  const [progress, setProgress] = useState<QuickInstallProgress>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<{ step: string; message: string } | null>(null);
  const started = Boolean(progress.customerId || progress.uncertain);
  const licenseUncertain = progress.uncertain?.step === LICENSE_STEP;
  const { hasInvalidDate, bind } = useDateFieldValidity();
  const finished = Boolean(progress.envelopeJson && progress.packageJson);
  const [touched, setTouched] = useState(false);
  const [bundleError, setBundleError] = useState('');
  const [bundleBusy, setBundleBusy] = useState(false);
  // Validity and support have safe defaults, so they stay folded unless something in them needs attention.
  const [moreOpen, setMoreOpen] = useState(false);
  // Leaving loses the ids of the finished steps, so the shell asks first until every file is ready.
  useUnsavedChanges((touched || busy || started) && !finished);
  const set = (patch: Partial<QuickInstallInput>) => {
    setTouched(true);
    setForm(current => ({ ...current, ...patch }));
  };

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    if (!form.name.trim()) return setError({ step: 'بررسی فرم', message: 'نام مشتری را وارد کنید.' });
    if (form.subsystems.length === 0) return setError({ step: 'بررسی فرم', message: 'حداقل یک زیرسیستم انتخاب کنید.' });
    // Without one of these no company can be set up, and the customer would get only half of the install.
    if (form.deploymentType === 'Dedicated' && !(Number.isInteger(form.maxUsers) && form.maxUsers >= 1)) return setError({ step: 'بررسی فرم', message: 'سقف کاربران باید عددی از ۱ به بالا باشد.' });
    if (packageSubsystems(form.subsystems).length === 0) return setError({ step: 'بررسی فرم', message: 'حقوق و دستمزد هنوز به‌تنهایی قابل راه‌اندازی نیست؛ حداقل یکی از زیرسیستم‌های مالی، فروش، انبار یا خزانه‌داری را هم انتخاب کنید.' });
    if (form.adminUserName.trim().length < 3) return setError({ step: 'بررسی فرم', message: 'نام کاربری مدیر حداقل ۳ نویسه است.' });
    if (!EMAIL_SHAPE.test(form.adminEmail.trim())) return setError({ step: 'بررسی فرم', message: 'ایمیل مدیر برنامهٔ مشتری را درست وارد کنید.' });
    // Everything the server would reject later is checked before the first record is created.
    const dateError = dateProblem();
    if (dateError) {
      setMoreOpen(true);
      return setError({ step: 'بررسی فرم', message: dateError });
    }
    setBusy(true);
    setError(null);
    try {
      await runQuickInstall(form, { ...progress }, setProgress);
    } catch (reason) {
      if (reason instanceof QuickInstallError && reason.step === 'ثبت قرارداد پشتیبانی') setMoreOpen(true);
      setError(reason instanceof QuickInstallError
        ? { step: reason.step, message: reason.message }
        : { step: 'نصب', message: reason instanceof Error ? reason.message : 'خطای ناشناخته در مرورگر.' });
    } finally {
      setBusy(false);
    }
  }

  function dateProblem(): string | null {
    // With an unknown result the same request is replayed; today's date must not block that.
    if (progress.licenseId || licenseUncertain) return null;
    if (hasInvalidDate) return 'یکی از تاریخ‌ها نادرست یا ناقص است.';
    if (!form.validFrom) return 'شروع اعتبار را وارد کنید.';
    if (form.validFrom > today()) return 'شروع اعتبار نباید در آینده باشد.';
    if (form.validUntil && form.validUntil <= form.validFrom) return 'پایان اعتبار باید پس از شروع اعتبار باشد.';
    if (form.validUntil && form.validUntil < today()) return 'پایان اعتبار گذشته است.';
    if (form.support && (!form.support.startsAt || !form.support.endsAt || form.support.endsAt < form.support.startsAt)) {
      return 'تاریخ‌های قرارداد پشتیبانی را کامل و به ترتیب درست وارد کنید.';
    }
    return null;
  }

  // Signed on demand: the company setup inside it expires 24 hours after it was signed.
  async function downloadBundle() {
    setBundleBusy(true);
    setBundleError('');
    try {
      download(await exportActivationBundle(progress.licenseId!, progress.provisioningId!),
        `faranou-activation-${progress.installationId}.json`);
    } catch (reason) {
      setBundleError(reason instanceof Error ? reason.message : 'دریافت فایل ناموفق بود.');
    } finally {
      setBundleBusy(false);
    }
  }

  function download(content: string, fileName: string) {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(new Blob([content], { type: 'application/json' }));
    link.download = fileName;
    link.click();
    URL.revokeObjectURL(link.href);
  }

  return (
    <form onSubmit={submit} className="max-w-3xl space-y-5" dir="rtl" noValidate aria-label="نصب سریع">
      <fieldset disabled={busy || started} className="grid gap-3 sm:grid-cols-2">
        <legend className="mb-2 text-sm font-semibold">مشخصات مشتری</legend>
        <label className="text-sm">نوع شخص
          <select className={INPUT} value={form.customerType}
            onChange={e => set({ customerType: e.target.value as QuickInstallInput['customerType'] })}>
            <option value="Legal">حقوقی</option>
            <option value="Individual">حقیقی</option>
          </select>
        </label>
        <label className="text-sm">{form.customerType === 'Legal' ? 'نام شرکت' : 'نام و نام خانوادگی'}
          <input className={INPUT} maxLength={200} value={form.name} onChange={e => set({ name: e.target.value })} />
        </label>
        <label className="text-sm">{form.customerType === 'Legal' ? 'شناسه ملی (اختیاری)' : 'کد ملی (اختیاری)'}
          <input className={INPUT} dir="ltr" value={form.nationalNumber} onChange={e => set({ nationalNumber: e.target.value })} />
        </label>
        <label className="text-sm">موبایل (اختیاری)
          <input className={INPUT} dir="ltr" value={form.mobile} onChange={e => set({ mobile: e.target.value })} />
        </label>
      </fieldset>

      {/* The deployment type is consumed by the installation create: it locks as soon as that
          record exists (or while an operation is in flight), and while any create result is still
          unknown — a lost answer may have already stored the installation, so the value must not
          change until the retry resolves it (CodeAnt). */}
      <fieldset disabled={busy || Boolean(progress.uncertain) || Boolean(progress.installationId)} className="grid gap-3 sm:grid-cols-2">
        <legend className="mb-2 text-sm font-semibold">نوع نسخه</legend>
        <label className="text-sm">محل نصب
          <select className={INPUT} value={form.deploymentType}
            onChange={e => set({ deploymentType: e.target.value as QuickInstallInput['deploymentType'] })}>
            <option value="Dedicated">نصبی / اختصاصی (روی سرور مشتری)</option>
            <option value="Cloud">ابری (میزبانی‌شده)</option>
          </select>
        </label>
      </fieldset>

      {/* The user limit is sent only with the license create, so it stays editable after a definite
          license-validation refusal (e.g. limit_above_plan_ceiling): the customer and installation
          are already saved, and a permanently disabled input would make every retry send the same
          rejected value. It locks again while busy, while the license result is unknown, and after
          the license exists. */}
      {form.deploymentType === 'Dedicated' && (
        <fieldset disabled={busy || licenseUncertain || Boolean(progress.licenseId)} className="grid gap-3 sm:grid-cols-2">
          <legend className="mb-2 text-sm font-semibold">محدودیت نسخهٔ اختصاصی</legend>
          <div className="text-sm">
            <label htmlFor="quick-max-users">سقف کاربران</label>
            <input id="quick-max-users" className={INPUT} dir="ltr" type="number" min={1}
              value={Number.isNaN(form.maxUsers) ? '' : form.maxUsers}
              onChange={e => set({ maxUsers: e.target.valueAsNumber })} />
          </div>
        </fieldset>
      )}

      <fieldset disabled={busy || progress.uncertain?.step === COMPANY_STEP || Boolean(progress.provisioningId)} className="grid gap-3 sm:grid-cols-2">
        <legend className="mb-2 text-sm font-semibold">مدیر برنامهٔ مشتری</legend>
        <label className="text-sm">نام کاربری مدیر برنامهٔ مشتری
          <input className={INPUT} dir="ltr" maxLength={64} value={form.adminUserName} onChange={e => set({ adminUserName: e.target.value })} />
        </label>
        <label className="text-sm">ایمیل مدیر برنامهٔ مشتری
          <input className={INPUT} dir="ltr" type="email" maxLength={254} value={form.adminEmail} onChange={e => set({ adminEmail: e.target.value })} />
        </label>
        <p className="text-xs text-muted-foreground sm:col-span-2">
          {form.customerType === 'Legal' ? 'شرکت' : 'برای شخص حقیقی، شرکت'} با همین نام خودکار تعریف می‌شود و نیازی به ثبت جداگانه نیست.
        </p>
      </fieldset>

      <fieldset disabled={busy || licenseUncertain || Boolean(progress.licenseId)} className="space-y-2">
        <legend className="text-sm font-semibold">زیرسیستم‌ها</legend>
        <div className="flex flex-wrap gap-4">
          {SUBSYSTEMS.map(entry => (
            <label key={entry.code} className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={form.subsystems.includes(entry.code)}
                onChange={e => set({ subsystems: e.target.checked
                  ? [...form.subsystems, entry.code]
                  : form.subsystems.filter(code => code !== entry.code) })} />
              {entry.label}
            </label>
          ))}
        </div>
      </fieldset>

      <details className="rounded-md border border-border p-3" open={moreOpen}
        onToggle={e => setMoreOpen(e.currentTarget.open)}>
        <summary className="cursor-pointer text-sm font-semibold">تنظیمات بیشتر (اعتبار قفل و قرارداد پشتیبانی)</summary>
        <div className="mt-3 space-y-5">
          <fieldset disabled={busy || licenseUncertain || Boolean(progress.licenseId)} className="grid gap-3 sm:grid-cols-2">
            <div className="text-sm"><label htmlFor="quick-from">شروع اعتبار</label>
              <JalaliDateField id="quick-from" onValidityChange={bind('from')} value={form.validFrom} onChange={value => set({ validFrom: value })} />
            </div>
            <div className="text-sm"><label htmlFor="quick-until">پایان اعتبار (خالی = دائمی)</label>
              <JalaliDateField id="quick-until" onValidityChange={bind('until')} value={form.validUntil} onChange={value => set({ validUntil: value })} />
            </div>
          </fieldset>
          <fieldset disabled={!canSupport || busy || Boolean(progress.uncertain) || Boolean(progress.contractId) || Boolean(progress.licenseId)} className="space-y-2">
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={form.support !== null}
                onChange={e => set({ support: e.target.checked ? { startsAt: today(), endsAt: nextYear() } : null })} />
              قرارداد پشتیبانی دارد
            </label>
            {form.support && (
              <div className="grid gap-3 sm:grid-cols-2">
                <div className="text-sm"><label htmlFor="quick-support-from">شروع پشتیبانی</label>
                  <JalaliDateField id="quick-support-from" onValidityChange={bind('supportFrom')} value={form.support.startsAt}
                    onChange={value => set({ support: { ...form.support!, startsAt: value } })} />
                </div>
                <div className="text-sm"><label htmlFor="quick-support-to">پایان پشتیبانی</label>
                  <JalaliDateField id="quick-support-to" onValidityChange={bind('supportTo')} value={form.support.endsAt}
                    onChange={value => set({ support: { ...form.support!, endsAt: value } })} />
                </div>
              </div>
            )}
          </fieldset>
        </div>
      </details>

      {error && (
        <div role="alert" className="rounded-md border border-destructive/40 p-3 text-sm text-destructive">
          <b>خطا در مرحلهٔ «{error.step}»:</b> {error.message}
          {started && <p className="mt-1">{progress.uncertain
            ? 'نتیجهٔ این مرحله معلوم نیست؛ دوباره دکمه را بزنید تا بدون ثبت تکراری ادامه یابد.'
            : 'مراحل قبلی ذخیره شده‌اند؛ پس از رفع مشکل دوباره دکمه را بزنید.'}</p>}
        </div>
      )}

      {progress.envelopeJson && (
        <div role="status" className="space-y-2 rounded-md border border-border p-3 text-sm">
          <p><b>قفل ساخته شد.</b></p>
          {!finished && <p>تعریف شرکت هنوز کامل نشده است؛ فایل قفل آماده و قابل دریافت است.</p>}
          {progress.packageJson && <p>{form.deploymentType === 'Dedicated'
            ? 'برای نصب تازه فقط «فایل راه‌اندازی کامل» را روی خود سرور مشتری در صفحهٔ فعال‌سازی انتخاب کنید؛ ورود اپراتور لازم نیست. فایل تا ۲۴ ساعت معتبر است.'
            : 'در برنامهٔ مشتری با حساب اپراتور نصب، اول فایل قفل و سپس فایل راه‌اندازی شرکت را وارد کنید. فایل راه‌اندازی مهلت محدود دارد.'}</p>}
          {bundleError && <p role="alert" className="text-destructive">{bundleError}</p>}
          <p>شناسهٔ نصب (در تنظیم <span dir="ltr">Provisioning:InstallationId</span> برنامهٔ مشتری):{' '}
            <code dir="ltr">{progress.installationCode}</code></p>
          <div className="flex flex-wrap gap-2">
            {progress.packageJson && form.deploymentType === 'Dedicated' && <Button type="button" disabled={bundleBusy}
              onClick={() => void downloadBundle()}>دریافت فایل راه‌اندازی کامل</Button>}
            <Button type="button" variant="outline" onClick={() => download(progress.envelopeJson!, `farano-lock-${progress.installationId}.json`)}>دریافت فایل قفل</Button>
            {progress.packageJson && <Button type="button" variant="outline"
              onClick={() => download(progress.packageJson!, `faranou-provisioning-${progress.requestId}.json`)}>دریافت فایل راه‌اندازی شرکت</Button>}
            <Button type="button" variant="outline" onClick={() => window.location.reload()}>مشتری بعدی</Button>
          </div>
        </div>
      )}

      {!finished && !progress.licenseId && (
        <p className="text-sm text-muted-foreground">
          {form.validUntil ? <>اعتبار قفل تا <bdi>{formatJalaliNumeric(form.validUntil)}</bdi></> : 'اعتبار قفل: دائمی'}
        </p>
      )}

      {!finished && (
        <Button type="submit" disabled={busy}>
          {busy ? 'در حال ساخت قفل…' : started ? 'ادامه از مرحلهٔ ناموفق' : 'ثبت و ساخت قفل'}
        </Button>
      )}
    </form>
  );
}
