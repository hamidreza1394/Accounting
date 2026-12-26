import { useEffect, useState, type FormEvent, type ReactNode, useRef } from 'react';
import { AlertTriangle, CheckCircle2, ChevronDown } from 'lucide-react';
import { FEATURE_CATALOG } from '@/components/license/ModuleSelectionPanel';
import { Button } from '@/components/ui/button';
import { JalaliDateField, useDateFieldValidity } from '@/components/ui/JalaliDateField';
import { formatJalaliNumeric } from '@/lib/jalali';
import { COMPANY_STEP, exportActivationBundle, fetchQuickInstallReadiness, LICENSE_STEP, packageSubsystems, QuickInstallError, runQuickInstall, type QuickInstallInput, type QuickInstallProgress, type QuickInstallReadiness } from '@/lib/quickInstall';
import { EMAIL_SHAPE } from '@/lib/provisioningValidation';
import { SUBSYSTEM_CATALOG } from '@/lib/subsystemCatalog';
import { useUnsavedChanges } from '@/lib/unsavedChanges';

const INPUT = 'mt-1 h-11 w-full rounded-lg border border-input bg-background px-3 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring/50 disabled:opacity-60';
const SECTION = 'min-w-0 rounded-2xl border border-border bg-card p-5 shadow-sm';
const count = (value: number) => new Intl.NumberFormat('fa-IR').format(value);
/** A numbered card of the single-page form. */
function Section({ step, title, hint, children }: { step: number; title: string; hint?: string; children: ReactNode }) {
  return (
    <section className={SECTION} aria-label={title}>
      <header className="mb-4 flex items-center gap-3">
        <span aria-hidden="true" className="grid h-8 w-8 shrink-0 place-items-center rounded-full bg-primary text-sm font-bold text-primary-foreground">{count(step)}</span>
        <div>
          <h2 className="text-base font-bold text-[#193b57]">{title}</h2>
          {hint && <p className="text-xs leading-6 text-muted-foreground">{hint}</p>}
        </div>
      </header>
      {children}
    </section>
  );
}

// UTC on purpose: the server validates in UTC, so a Tehran date after midnight would not be valid yet.
const today = () => new Date().toISOString().slice(0, 10);
const nextYear = () => {
  const date = new Date();
  date.setUTCFullYear(date.getUTCFullYear() + 1);
  return date.toISOString().slice(0, 10);
};

// Mirrors LicenseInputLimits.MaxFeatureCount; the server is authoritative.
const MAX_FEATURE_COUNT = 1_000_000;

export function QuickInstall({ canSupport = true }: { canSupport?: boolean }) {
  const [form, setForm] = useState<QuickInstallInput>(() => ({
    customerType: 'Legal', name: '', nationalNumber: '', mobile: '', subsystems: ['finance'],
    deploymentType: 'Dedicated', maxUsers: 10, validFrom: today(), validUntil: nextYear(), support: null,
    adminUserName: 'manager', adminEmail: '', features: [],
  }));
  // Fail closed: a new installation starts only after the server explicitly answered «ready».
  const [readiness, setReadiness] = useState<QuickInstallReadiness | 'checking' | null>('checking');
  const [readinessCheck, setReadinessCheck] = useState(0);
  const [activeModule, setActiveModule] = useState('finance');
  useEffect(() => {
    let active = true;
    setReadiness('checking');
    void fetchQuickInstallReadiness().then(result => { if (active) setReadiness(result); });
    return () => { active = false; };
  }, [readinessCheck]);
  const [progress, setProgress] = useState<QuickInstallProgress>({});
  // A Dedicated run that passed readiness may resume without it; records saved for Cloud grant nothing.
  const dedicatedApproved = useRef(false);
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
  const dedicated = form.deploymentType === 'Dedicated';
  // Trade is a company entitlement (D-059), so only the company-scoped Dedicated license can carry it.
  const modules = SUBSYSTEM_CATALOG.filter(entry => dedicated || entry.code !== 'TRADE_IMPORT');
  const ready = readiness !== null && readiness !== 'checking' && readiness.ready;
  const blocked = dedicated && !ready;
  const features = form.features ?? [];
  const set = (patch: Partial<QuickInstallInput>) => {
    setTouched(true);
    setForm(current => ({ ...current, ...patch }));
  };

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    const nothingSaved = started ? 'مرحلهٔ تازه‌ای ثبت نشد.' : 'چیزی ثبت نشد.';
    const resuming = started && dedicatedApproved.current;
    if (blocked && !resuming) return setError({ step: 'آمادگی سرور', message: readiness === 'checking'
      ? `آمادگی سرور هنوز بررسی می‌شود؛ چند لحظه بعد دوباره دکمه را بزنید. ${nothingSaved}`
      : `تا وقتی آمادگی سرور تأیید نشود نصب تازه شروع نمی‌شود؛ پیام بالای صفحه را ببینید. ${nothingSaved}` });
    if (dedicated && features.some(feature => form.subsystems.includes(feature.code.split('.')[0]!) && feature.type === 'max_count' && !(Number.isInteger(feature.maxCount) && feature.maxCount! >= 1 && feature.maxCount! <= MAX_FEATURE_COUNT))) return setError({ step: 'بررسی فرم', message: `سقف هر قابلیت باید عددی از ۱ تا ${MAX_FEATURE_COUNT.toLocaleString('fa-IR')} باشد.` });
    if (!form.name.trim()) return setError({ step: 'بررسی فرم', message: 'نام مشتری را وارد کنید.' });
    if (form.subsystems.length === 0) return setError({ step: 'بررسی فرم', message: 'حداقل یک زیرسیستم انتخاب کنید.' });
    // Without one of these no company can be set up, and the customer would get only half of the install.
    if (form.deploymentType === 'Dedicated' && !(Number.isInteger(form.maxUsers) && form.maxUsers >= 1)) return setError({ step: 'بررسی فرم', message: 'سقف کاربران باید عددی از ۱ به بالا باشد.' });
    if (packageSubsystems(form.subsystems).length === 0) return setError({ step: 'بررسی فرم', message: 'حقوق و دستمزد هنوز به‌تنهایی قابل راه‌اندازی نیست؛ حداقل یکی از زیرسیستم‌های مالی، فروش، انبار یا خزانه‌داری را هم انتخاب کنید.' });
    // A create whose answer was lost is retried with its STORED body, and the server answers that
    // request id from its saved row before applying today's rules; so a rule that got stricter here
    // (the username) must not block the retry of a request that was already accepted.
    const replayingStoredRequest = Boolean(progress.companyRequest);
    // The same rule the server enforces (3-20 Latin characters); a wider form only fails later.
    if (!replayingStoredRequest && !/^[a-zA-Z0-9._@+-]{3,20}$/.test(form.adminUserName.trim())) return setError({ step: 'بررسی فرم', message: 'نام کاربری مدیر باید بین ۳ تا ۲۰ نویسه و فقط شامل حروف لاتین، رقم و نویسه‌های . _ @ + - باشد.' });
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
      if (dedicated && !resuming) {
        // The shown answer can be old (a certificate may have expired meanwhile): ask again before the first write.
        const fresh = await fetchQuickInstallReadiness();
        setReadiness(fresh);
        if (!fresh?.ready) {
          setError({ step: 'آمادگی سرور', message: `تا وقتی آمادگی سرور تأیید نشود نصب تازه شروع نمی‌شود؛ پیام بالای صفحه را ببینید. ${nothingSaved}` });
          return;
        }
      }
      if (dedicated) dedicatedApproved.current = true;
      else if (!started) dedicatedApproved.current = false;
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

  const moduleLocked = busy || licenseUncertain || Boolean(progress.licenseId);
  function toggleModule(code: string, on: boolean) {
    set({
      subsystems: on ? [...form.subsystems, code] : form.subsystems.filter(item => item !== code),
      ...(on ? {} : { features: features.filter(feature => !feature.code.startsWith(`${code}.`)) }),
    });
    setActiveModule(code);
  }

  function setFeature(code: string, type: 'enabled' | 'max_count', on: boolean, maxCount?: number) {
    const rest = features.filter(feature => feature.code !== code);
    set({ features: on ? [...rest, type === 'enabled' ? { code, type, enabled: true } : { code, type, maxCount: maxCount ?? 5 }] : rest });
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
    <form onSubmit={submit} className="mx-auto max-w-4xl space-y-4" dir="rtl" noValidate aria-label="نصب سریع">
      {dedicated && (ready
        ? <p role="status" className="flex items-center gap-2 rounded-xl border border-[#b7dfc3] bg-[#e6f4ea] px-4 py-3 text-sm text-[#14532d]"><CheckCircle2 size={18} aria-hidden="true" /> سرور Vendor برای ساخت فایل راه‌اندازی کامل آماده است.</p>
        : <div role="status" className="rounded-xl border border-[#e5b962] bg-[#fdf6e7] px-4 py-3 text-sm text-[#6b4e12]">
            {readiness === 'checking' ? <p>در حال بررسی آمادگی سرور…</p> : <>
              <p className="flex items-center gap-2 font-bold"><AlertTriangle size={18} aria-hidden="true" />
                {readiness === null ? 'آمادگی سرور بررسی نشد؛ ارتباط و دسترسی خود را بررسی و دوباره تلاش کنید.'
                  : readiness.temporary ? 'بررسی آمادگی کامل نشد؛ کمی بعد دوباره تلاش کنید.'
                    : 'پیش از شروع، این موارد را روی سرور Vendor تنظیم کنید:'}</p>
              {readiness && <ul className="mt-2 list-disc space-y-1 ps-6">{readiness.problems.map(problem => <li key={problem}>{problem}</li>)}</ul>}
              <Button type="button" variant="outline" size="sm" className="mt-2" onClick={() => setReadinessCheck(current => current + 1)}>بررسی دوباره</Button>
            </>}
          </div>)}

      <Section step={1} title="مشخصات مشتری" hint="نوع نصب و هویت مشتری">
        <fieldset disabled={busy || started} className="grid gap-4 sm:grid-cols-2">
          <legend className="sr-only">مشخصات مشتری</legend>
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
        {/* The deployment type is consumed by the installation create: it locks once that record exists, while an
            operation runs and while any create result is unknown, since a lost answer may already have stored it. */}
        <fieldset disabled={busy || Boolean(progress.uncertain) || Boolean(progress.installationId)} className="mt-4 grid gap-4 sm:grid-cols-2">
          <legend className="sr-only">نوع نسخه</legend>
          <label className="text-sm">نوع نسخه
            <select className={INPUT} value={form.deploymentType}
              onChange={e => {
                const deploymentType = e.target.value as QuickInstallInput['deploymentType'];
                set({ deploymentType, ...(deploymentType === 'Cloud' ? { subsystems: form.subsystems.filter(code => code !== 'TRADE_IMPORT') } : {}) });
              }}>
              <option value="Dedicated">نصبی / اختصاصی (روی سرور مشتری)</option>
              <option value="Cloud">ابری (میزبانی‌شده)</option>
            </select>
          </label>
        </fieldset>
        {/* The user limit is sent only with the license create, so it stays editable after a definite refusal of
            that create; otherwise every retry would send the same rejected value. */}
        {dedicated && (
          <fieldset disabled={busy || licenseUncertain || Boolean(progress.licenseId)} className="mt-4 grid gap-4 sm:grid-cols-2">
            <legend className="sr-only">محدودیت نسخهٔ اختصاصی</legend>
            <div className="text-sm">
              <label htmlFor="quick-max-users">سقف کاربران</label>
              <input id="quick-max-users" className={INPUT} dir="ltr" type="number" min={1} value={Number.isNaN(form.maxUsers) ? '' : form.maxUsers}
                onChange={e => set({ maxUsers: e.target.valueAsNumber })} />
            </div>
          </fieldset>
        )}
      </Section>

      <Section step={2} title="زیرسیستم‌ها و قابلیت‌ها" hint="زیرسیستم را انتخاب کنید؛ قابلیت‌های آن کنارش نمایش داده می‌شود.">
        <div className="mb-3 flex flex-wrap items-center gap-2">
          <span aria-live="polite" className="me-auto text-sm text-muted-foreground">{count(form.subsystems.length)} زیرسیستم انتخاب شده</span>
          <Button type="button" variant="outline" size="sm" disabled={moduleLocked} onClick={() => set({ subsystems: modules.map(entry => entry.code) })}>انتخاب همه</Button>
          <Button type="button" variant="outline" size="sm" disabled={moduleLocked} onClick={() => set({ subsystems: [], features: [] })}>پاک کردن</Button>
        </div>
        <fieldset disabled={moduleLocked} className="grid gap-3 md:grid-cols-2">
          <legend className="sr-only">زیرسیستم‌ها</legend>
          <ul className="space-y-2">
            {modules.map(entry => {
              const selected = form.subsystems.includes(entry.code);
              const total = FEATURE_CATALOG.filter(feature => feature.module === entry.code).length;
              return (
                <li key={entry.code} className={`flex items-center gap-3 rounded-xl border px-3 py-2 transition-colors ${selected ? 'border-primary bg-accent' : 'border-border'}`}>
                  <input type="checkbox" className="h-5 w-5 accent-[#163554]" aria-label={entry.label} checked={selected}
                    onChange={e => toggleModule(entry.code, e.target.checked)} />
                  <button type="button" className="min-h-11 flex-1 text-start" aria-expanded={activeModule === entry.code} aria-controls="quick-module-features" onClick={() => setActiveModule(entry.code)}>
                    <span className="block text-sm font-bold">{entry.label}</span>
                    <span className="block text-xs leading-5 text-muted-foreground">{entry.code === 'TRADE_IMPORT' ? 'پرونده‌های واردات؛ برای شرکت ثبت می‌شود' : entry.description.split(' (')[0]}</span>
                  </button>
                  {dedicated && total > 0 && <span className="shrink-0 text-xs text-muted-foreground">{count(total)} قابلیت</span>}
                </li>
              );
            })}
          </ul>
          <div id="quick-module-features" className="rounded-xl bg-muted p-4">
            <p className="mb-3 text-sm font-bold">قابلیت‌های {modules.find(entry => entry.code === activeModule)?.label}</p>
            {!dedicated ? <p className="text-xs leading-6 text-muted-foreground">انتخاب قابلیت فقط در نسخهٔ نصبی ممکن است.</p>
              : FEATURE_CATALOG.filter(feature => feature.module === activeModule).length === 0
                ? <p className="text-xs leading-6 text-muted-foreground">این زیرسیستم قابلیت جداگانه ندارد.</p>
                : !form.subsystems.includes(activeModule)
                  ? <p className="text-xs leading-6 text-muted-foreground">برای انتخاب قابلیت‌ها، ابتدا خود زیرسیستم را انتخاب کنید.</p>
                  : <ul className="space-y-2">
                      {FEATURE_CATALOG.filter(feature => feature.module === activeModule).map(feature => {
                        const chosen = features.find(item => item.code === feature.code);
                        return (
                          <li key={feature.code} className="flex min-h-12 items-center gap-3 rounded-lg border border-border bg-card px-3 py-2">
                            <input type="checkbox" className="h-5 w-5 accent-[#163554]" aria-label={feature.label} checked={Boolean(chosen)}
                              onChange={e => setFeature(feature.code, feature.type as 'enabled' | 'max_count', e.target.checked)} />
                            <span className="flex-1 text-sm">{feature.label}</span>
                            {feature.type === 'max_count' && chosen && (
                              <label className="flex items-center gap-2 text-xs text-muted-foreground">سقف
                                <input type="number" min={1} dir="ltr" aria-label={`سقف ${feature.label}`} className="h-9 w-20 rounded-md border border-input bg-background px-2 text-center"
                                  max={MAX_FEATURE_COUNT} value={Number.isNaN(chosen.maxCount) ? '' : chosen.maxCount}
                                  onChange={e => setFeature(feature.code, 'max_count', true, e.target.valueAsNumber)} />
                              </label>
                            )}
                          </li>
                        );
                      })}
                    </ul>}
          </div>
        </fieldset>
      </Section>

      <Section step={3} title="مدیر برنامهٔ مشتری" hint={`${form.customerType === 'Legal' ? 'شرکت' : 'برای شخص حقیقی، شرکت'} با همین نام خودکار تعریف می‌شود. رمز را خود مدیر تعیین می‌کند.`}>
        <fieldset disabled={busy || progress.uncertain?.step === COMPANY_STEP || Boolean(progress.provisioningId)} className="grid gap-4 sm:grid-cols-2">
          <legend className="sr-only">مدیر برنامهٔ مشتری</legend>
          <label className="text-sm">نام کاربری مدیر برنامهٔ مشتری
            <input className={INPUT} dir="ltr" maxLength={20} value={form.adminUserName} onChange={e => set({ adminUserName: e.target.value })} />
          </label>
          <label className="text-sm">ایمیل مدیر برنامهٔ مشتری
            <input className={INPUT} dir="ltr" type="email" maxLength={254} value={form.adminEmail} onChange={e => set({ adminEmail: e.target.value })} />
          </label>
        </fieldset>
      </Section>

      <details className={SECTION} open={moreOpen}
        onToggle={e => setMoreOpen(e.currentTarget.open)}>
        <summary className="flex min-h-11 cursor-pointer items-center gap-2 text-sm font-semibold"><ChevronDown size={16} aria-hidden="true" />تنظیمات بیشتر (اعتبار قفل و قرارداد پشتیبانی)</summary>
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
        <div role="status" className="space-y-3 rounded-2xl border-2 border-primary bg-card p-5 text-sm shadow-sm">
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

      {!finished && (
        <div className="z-10 flex sm:sticky sm:bottom-0 flex-wrap items-center gap-3 rounded-2xl border border-border bg-card/95 p-4 shadow-lg backdrop-blur">
          <div className="me-auto min-w-0">
            <p className="truncate text-sm font-bold">{form.name.trim() || 'مشتری جدید'}</p>
            <p className="text-xs text-muted-foreground">
              {dedicated ? 'اختصاصی' : 'ابری'} · {count(form.subsystems.length)} زیرسیستم ·{' '}
              {form.validUntil ? <>اعتبار قفل تا <bdi>{formatJalaliNumeric(form.validUntil)}</bdi></> : 'اعتبار قفل: دائمی'}
            </p>
          </div>
          <Button type="button" variant="outline" disabled={busy} onClick={() => { window.location.hash = '#/customers'; }}>انصراف و بازگشت</Button>
          <Button type="submit" disabled={busy}>
            {busy ? 'در حال ساخت قفل…' : started ? 'ادامه از مرحلهٔ ناموفق' : 'ثبت و ساخت قفل'}
          </Button>
        </div>
      )}
    </form>
  );
}
