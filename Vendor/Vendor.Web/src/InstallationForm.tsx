import { useEffect, useState, type FormEvent, useRef } from 'react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { ManagedSelect, type SelectOption } from '@/components/forms/managed-select';
import { DisclosureSection } from '@/components/forms/disclosure-section';
import { VendorField, inputClass, textareaClass } from '@/components/forms/vendor-field';
import { useSubmitLock } from '@/components/forms/submit-lock';
import { useUnsavedChanges } from '@/lib/unsavedChanges';
import { toPersianDigits } from '@/lib/persian';
import { savedRecordFrom, type SavedRecord } from '@/lib/vendorApi';

export type InstallationDraft = {
  id?: string;
  customerId: string;
  installationCode: string;
  name: string;
  environment: string;
  status?: string;
  rowVersion?: string;
  deploymentType?: string | null;
  domain?: string | null;
  hostname?: string | null;
  operatingSystem?: string | null;
  productVersion?: string | null;
  edition?: string | null;
  notes?: string | null;
};

type DeploymentType = 'Dedicated' | 'Cloud';

/**
 * Unsaved create-form state kept by the setup wizard so the typed values survive stepping
 * away and back (PR-C, same contract as the retained license draft of D-127).
 */
export type InstallationFormDraft = {
  customerId: string;
  installationCode: string;
  name: string;
  environment: string;
  deploymentType: DeploymentType | '';
  details: Record<OptionalTextKey, string>;
  notes: string;
  /** True once the operator edited anything; drives the unsaved-changes guard. */
  touched: boolean;
};

type InstallationFormProps = {
  initial?: InstallationDraft;
  /** Restores a retained draft instead of an empty form (create mode). */
  initialDraft?: InstallationFormDraft;
  /** Publishes the live create draft (including `touched`) after every change. */
  onDraftChange?: (draft: InstallationFormDraft) => void;
  canReadCustomers: boolean;
  onCancel: () => void;
  /** Receives `{ id, rowVersion }` from the server response when available. */
  onSaved: (saved?: SavedRecord) => void;
  /** Creates the installation for this known customer without loading the customer list (setup wizard). */
  fixedCustomer?: { id: string; label: string };
  createLabel?: string;
};

const deploymentTypes: { value: DeploymentType; label: string; description: string }[] = [
  { value: 'Dedicated', label: 'اختصاصی', description: 'روی سرور یا زیرساخت خود مشتری نصب می‌شود.' },
  { value: 'Cloud', label: 'ابری', description: 'روی زیرساخت ابری ارائه‌دهنده اجرا می‌شود.' },
];

/** Optional free-text metadata of an installation (D-127); never hardware fingerprints or keys. */
const optionalTextFields = [
  { key: 'domain', label: 'دامنه', maxLength: 253, ltr: true },
  { key: 'hostname', label: 'نام میزبان (Hostname)', maxLength: 253, ltr: true },
  { key: 'operatingSystem', label: 'سیستم‌عامل', maxLength: 100, ltr: false },
  { key: 'productVersion', label: 'نسخهٔ محصول', maxLength: 64, ltr: true },
  { key: 'edition', label: 'ویرایش محصول', maxLength: 64, ltr: false },
] as const;
type OptionalTextKey = typeof optionalTextFields[number]['key'];

type Customer = { id: string; customerNumber: string; displayName: string };
type PageResponse<T> = {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
};
type ApiError = { error?: string; message?: string; errorCode?: string; userMessage?: string };

const environments: SelectOption[] = [
  { value: 'Production', label: 'عملیاتی' },
  { value: 'Staging', label: 'آزمایشی' },
  { value: 'Development', label: 'توسعه' },
];

function errorMessage(status: number, code: string): string {
  if (status === 401) return 'نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.';
  if (status === 403) return 'حساب شما مجوز لازم برای این عملیات را ندارد.';
  if (status === 400 && code === 'invalid_installation') return 'اطلاعات نصب معتبر نیست؛ فیلدها (از جمله کد نصب: کد دستی با الگوی INS- و بیش از ۶ رقم مجاز نیست) را بررسی کنید.';
  if (status === 400 && code === 'customer_not_found') return 'مشتری انتخاب‌شده وجود ندارد یا در دسترس نیست.';
  if (status === 400 && code === 'invalid_row_version') return 'نسخه اطلاعات برای ویرایش معتبر نیست؛ فهرست را تازه‌سازی کنید.';
  if (status === 409 && code === 'number_sequence_exhausted') return 'ظرفیت شماره‌گذاری خودکار تمام شده است؛ شماره را دستی وارد کنید.';
  if (status === 409 && code === 'installation_code_exists') return 'این کد نصب قبلاً ثبت شده است.';
  if (code === 'installation_code_immutable') return 'کد نصب پس از ثبت قابل تغییر نیست، چون در بستهٔ امضاشدهٔ راه‌اندازی استفاده می‌شود.';
  if (status === 409 && code === 'stale_row_version') return 'اطلاعات نصب تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.';
  if (status === 409 && code === 'invalid_status_transition') return 'این تغییر وضعیت مجاز نیست.';
  if (status === 429) return 'تعداد درخواست‌ها زیاد است؛ کمی بعد دوباره تلاش کنید.';
  if (status >= 500) return 'خطای داخلی سامانه رخ داد. جزئیات حساس نمایش داده نمی‌شود.';
  return 'ذخیره اطلاعات نصب ناموفق بود؛ دوباره تلاش کنید.';
}

export function InstallationForm({ initial, initialDraft, onDraftChange, canReadCustomers, onCancel, onSaved, fixedCustomer, createLabel }: InstallationFormProps) {
  const editing = Boolean(initial?.id);
  const fixed = !editing && Boolean(fixedCustomer);
  // A draft created for a different fixed customer must never leak into this form: ignore it entirely.
  const draft = initialDraft && (!fixedCustomer?.id || initialDraft.customerId === fixedCustomer.id) ? initialDraft : undefined;
  const deploymentRequired = !editing || Boolean(initial?.deploymentType);
  const [customerId, setCustomerId] = useState(draft ? draft.customerId : initial?.customerId ?? fixedCustomer?.id ?? '');
  const [customerOptions, setCustomerOptions] = useState<SelectOption[]>([]);
  const [customerPage, setCustomerPage] = useState(1);
  const [customerPages, setCustomerPages] = useState({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
  const [customerLoading, setCustomerLoading] = useState(false);
  const [customerError, setCustomerError] = useState('');
  const [customerLabel, setCustomerLabel] = useState('');
  const [installationCode, setInstallationCode] = useState(draft ? draft.installationCode : initial?.installationCode ?? '');
  const [name, setName] = useState(draft ? draft.name : initial?.name ?? '');
  // The system fills the name from the customer until the operator types one.
  const nameTyped = useRef(draft?.touched === true || Boolean(draft?.name));
  const customerDisplay = fixed ? fixedCustomer?.label : customerOptions.find(option => option.value === customerId)?.label;
  useEffect(() => {
    if (editing || nameTyped.current || !customerDisplay) return;
    setName(`نصب ${customerDisplay.replace(/^.*? — /, '')}`.slice(0, 200));
  }, [editing, customerDisplay]);
  const [environment, setEnvironment] = useState(draft ? draft.environment : initial?.environment ?? 'Production');
  const [deploymentType, setDeploymentType] = useState<DeploymentType | ''>(
    draft ? draft.deploymentType
      : initial?.deploymentType === 'Dedicated' || initial?.deploymentType === 'Cloud' ? initial.deploymentType : '');
  const [details, setDetails] = useState<Record<OptionalTextKey, string>>(() => draft ? { ...draft.details } : {
    domain: initial?.domain ?? '',
    hostname: initial?.hostname ?? '',
    operatingSystem: initial?.operatingSystem ?? '',
    productVersion: initial?.productVersion ?? '',
    edition: initial?.edition ?? '',
  });
  const [notes, setNotes] = useState(draft ? draft.notes : initial?.notes ?? '');
  const [touched, setTouched] = useState(draft?.touched === true);
  const { busy, acquire, release } = useSubmitLock();
  const [error, setError] = useState('');
  useUnsavedChanges(touched);

  // Publish the unsaved create draft so the setup wizard can restore it across step changes.
  useEffect(() => {
    if (editing || !onDraftChange) return;
    onDraftChange({
      customerId, installationCode, name, environment, deploymentType,
      details: { ...details }, notes, touched,
    });
  }, [editing, onDraftChange, customerId, installationCode, name, environment, deploymentType, details, notes, touched]);

  useEffect(() => {
    if (editing || fixed || !canReadCustomers) return;
    let active = true;
    setCustomerLoading(true);
    setCustomerError('');
    fetch(`/api/vendor/customers/?page=${customerPage}&pageSize=100`, {
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error(errorMessage(response.status, ''));
      const page = await response.json() as PageResponse<Customer>;
      if (!Array.isArray(page.items) || typeof page.hasNextPage !== 'boolean' ||
          typeof page.hasPreviousPage !== 'boolean' || typeof page.totalCount !== 'number') {
        throw new Error('پاسخ فهرست مشتریان با قرارداد صفحه‌بندی سازگار نیست.');
      }
      if (!active) return;
      const options = page.items.filter(item => typeof item.id === 'string')
        .map(item => ({ value: item.id, label: `${item.customerNumber} — ${item.displayName}` }));
      setCustomerOptions(options);
      setCustomerPages({ hasPreviousPage: page.hasPreviousPage, hasNextPage: page.hasNextPage, totalCount: page.totalCount });
      setCustomerId(current => options.some(option => option.value === current) ? current : (options[0]?.value ?? ''));
    }).catch(reason => {
      if (active) {
        setCustomerOptions([]);
        setCustomerError(reason instanceof Error ? reason.message : 'دریافت فهرست مشتریان ناموفق بود.');
      }
    }).finally(() => { if (active) setCustomerLoading(false); });
    return () => { active = false; };
  }, [canReadCustomers, customerPage, editing, fixed]);

  useEffect(() => {
    if (!editing || !initial?.customerId || !canReadCustomers) {
      if (editing && initial?.customerId) setCustomerLabel(initial.customerId);
      return;
    }
    let active = true;
    fetch(`/api/vendor/customers/${initial.customerId}`, {
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error('نام مشتری مرتبط قابل دریافت نیست.');
      const customer = await response.json() as { customerNumber?: string; displayName?: string };
      if (active) setCustomerLabel([customer.customerNumber, customer.displayName].filter(Boolean).join(' — ') || initial.customerId);
    }).catch(() => { if (active) setCustomerLabel(initial.customerId); });
    return () => { active = false; };
  }, [canReadCustomers, editing, initial?.customerId]);

  const NO_SPACE_ERROR = 'این مقدار نباید شامل فاصله یا نیم‌فاصله باشد.';
  const domainError = /[\s\u200c]/.test(details.domain.trim()) ? NO_SPACE_ERROR : '';
  const hostnameError = /[\s\u200c]/.test(details.hostname.trim()) ? NO_SPACE_ERROR : '';

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    // Inline validation for the optional metadata: a value with internal whitespace is
    // rejected by the server with a generic error that names no field — catch it here so the
    // failing field shows an inline message and the disclosure opens instead of hiding it.
    if (domainError || hostnameError) return;
    if (!acquire()) return;
    setError('');
    let saved: SavedRecord | undefined;
    let succeeded = false;
    try {
      if (!editing && !fixed && (!canReadCustomers || !customerId)) {
        throw new Error('برای انتخاب مشتری باید مجوز مشاهده مشتریان را داشته باشید.');
      }
      if (deploymentRequired && !deploymentType) throw new Error('نوع استقرار (اختصاصی یا ابری) را انتخاب کنید.');
      const tokenResponse = await fetch('/api/auth/antiforgery', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!tokenResponse.ok) throw new Error(errorMessage(tokenResponse.status, ''));
      const tokenBody = await tokenResponse.json() as { requestToken?: string };
      if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');

      const payload = {
        ...(!editing ? { customerId } : {}),
        installationCode: editing ? (initial?.installationCode ?? '') : installationCode.trim(),
        name: name.trim(),
        environment,
        ...(editing ? { rowVersion: initial?.rowVersion ?? '' } : {}),
        deploymentType: deploymentType || null,
        domain: details.domain.trim() || null,
        hostname: details.hostname.trim() || null,
        operatingSystem: details.operatingSystem.trim() || null,
        productVersion: details.productVersion.trim() || null,
        edition: details.edition.trim() || null,
        notes: notes.trim() || null,
      };
      const response = await fetch(editing ? `/api/vendor/installations/${initial!.id}` : '/api/vendor/installations/', {
        method: editing ? 'PUT' : 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': tokenBody.requestToken },
        body: JSON.stringify(payload),
      });
      if (!response.ok) {
        let code = '';
        try {
          const body = await response.json() as ApiError;
          code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
        } catch {
          // Keep the public error generic when the response is not JSON.
        }
        throw new Error(errorMessage(response.status, code));
      }
      saved = await savedRecordFrom(response);
      succeeded = true;
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'ذخیره اطلاعات نصب ناموفق بود.');
    } finally {
      release();
    }
    if (succeeded) onSaved(saved);
  }

  const disclosureFilled = [...optionalTextFields.map(field => details[field.key]), notes]
    .filter(value => value.trim().length > 0).length;

  return <Card aria-labelledby="installation-form-title" dir="rtl" className="w-full max-w-[72rem] overflow-visible">
    <CardHeader className="border-b">
      <CardTitle id="installation-form-title">{editing ? 'ویرایش نصب' : 'ثبت نصب جدید'}</CardTitle>
      <CardDescription>این فرم فقط فرادادهٔ نصب را در سامانه مرکزی ثبت می‌کند؛ سرور یا دیتابیس حسابداری مشتری را ایجاد یا تغییر نمی‌دهد.</CardDescription>
    </CardHeader>
    <CardContent className="pt-4">
      <form className="space-y-4" onSubmit={submit}
        onInput={() => setTouched(true)} onChange={() => setTouched(true)}>
        {editing || fixed ? (
          <div className="grid gap-2" dir="rtl">
            <span className="text-sm font-semibold">مشتری مرتبط</span>
            <p className="rounded-md border border-input bg-muted/40 px-3 py-2 text-sm" dir="auto">{fixed ? fixedCustomer?.label : (customerLabel || initial?.customerId)}</p>
          </div>
        ) : (
          <div className="space-y-2">
            <ManagedSelect
              name="installation-customer"
              label="مشتری تجاری"
              options={customerOptions}
              value={customerId}
              onValueChange={setCustomerId}
              required
              disabled={busy || customerLoading || !canReadCustomers}
              hint={customerLoading ? 'در حال دریافت مشتریان…' : `مجموع مشتریان: ${customerPages.totalCount}`}
              {...(!canReadCustomers
                ? { error: 'برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.' }
                : customerError ? { error: customerError } : {})}
            />
            {canReadCustomers && (customerPages.hasPreviousPage || customerPages.hasNextPage) && (
              <div className="flex flex-wrap items-center gap-2">
                <Button type="button" size="sm" variant="outline" disabled={busy || customerLoading || !customerPages.hasPreviousPage}
                  onClick={() => setCustomerPage(page => Math.max(1, page - 1))}>مشتریان قبلی</Button>
                <span className="text-xs text-muted-foreground">صفحه {customerPage}</span>
                <Button type="button" size="sm" variant="outline" disabled={busy || customerLoading || !customerPages.hasNextPage}
                  onClick={() => setCustomerPage(page => page + 1)}>مشتریان بعدی</Button>
              </div>
            )}
          </div>
        )}
        <div className="grid gap-4 md:grid-cols-2">
          <VendorField id="installation-code" label="کد نصب"
            hint={editing
              ? 'کد نصب پس از ثبت تغییر نمی‌کند، چون در بستهٔ امضاشدهٔ راه‌اندازی استفاده می‌شود.'
              : 'شناسهٔ نمایشی و یکتای نصب که در مجوز و بستهٔ راه‌اندازی می‌آید. در صورت خالی‌بودن خودکار ساخته می‌شود (مثلاً INS-0001-K7Q2M9XB).'}>
            <input maxLength={64} autoComplete="off" dir="ltr" readOnly={editing}
              className={inputClass + ' text-left'}
              value={installationCode} onChange={event => setInstallationCode(event.target.value)} disabled={busy} />
          </VendorField>
          <VendorField id="installation-name" label="نام نصب" required
            hint="عنوانی خوانا برای شما، مثلاً «سرور مرکزی تهران»؛ بعداً قابل ویرایش است.">
            <input required maxLength={200} autoComplete="off" className={inputClass}
              value={name} onChange={event => { nameTyped.current = true; setName(event.target.value); }} disabled={busy} />
          </VendorField>
          <fieldset className="grid gap-2 md:col-span-2">
            <legend className={'text-sm font-medium' + (deploymentRequired ? ' vw-required' : '')}>
              نوع استقرار{deploymentRequired ? '' : ' (اختیاری)'}
            </legend>
            <div className="grid gap-2 sm:grid-cols-2">
              {deploymentTypes.map(option => (
                <label key={option.value} className="flex min-h-11 items-start gap-2 rounded-md border border-input p-3 text-sm">
                  <input type="radio" name="installation-deployment" value={option.value} className="mt-1"
                    checked={deploymentType === option.value} required={deploymentRequired} disabled={busy}
                    onChange={() => setDeploymentType(option.value)} />
                  <span><b>{option.label}</b><span className="block text-xs leading-6 text-muted-foreground">{option.description}</span></span>
                </label>
              ))}
            </div>
          </fieldset>
          <ManagedSelect label="محیط نصب" name="installation-environment" options={environments}
            value={environment} onValueChange={setEnvironment} required disabled={busy} />
        </div>
        <DisclosureSection id="installation-more" title="اطلاعات تکمیلی"
          description="فرادادهٔ اختیاری نصب (دامنه، میزبان، سیستم‌عامل و نسخه)؛ هر زمان بعداً هم قابل تکمیل است."
          {...(disclosureFilled > 0 ? { summary: `${toPersianDigits(disclosureFilled)} مورد تکمیل شده` } : {})}
          hasError={Boolean(domainError || hostnameError)}>
          <div className="grid gap-4 md:grid-cols-2">
            {optionalTextFields.map(field => (
              <VendorField key={field.key} id={`installation-${field.key}`} label={field.label} optional
                error={field.key === 'domain' ? domainError : field.key === 'hostname' ? hostnameError : ''}>
                <input maxLength={field.maxLength} autoComplete="off" {...(field.ltr ? { dir: 'ltr' } : {})}
                  className={inputClass + (field.ltr ? ' text-left' : '')}
                  value={details[field.key]} onChange={event => { const value = event.target.value; setDetails(current => ({ ...current, [field.key]: value })); }}
                  disabled={busy} />
              </VendorField>
            ))}
            <VendorField id="installation-notes" label="یادداشت نصب" optional className="md:col-span-2">
              <textarea maxLength={2000} rows={3} className={textareaClass}
                value={notes} onChange={event => setNotes(event.target.value)} disabled={busy} />
            </VendorField>
          </div>
        </DisclosureSection>
        <p className="rounded-md border border-border bg-muted/40 px-3 py-2 text-xs leading-6 text-muted-foreground">
          اثر انگشت سخت‌افزار و کلید نصب ورود دستی ندارند؛ فقط از فایل امضاشدهٔ مشتری و فرایند فنی راه‌اندازی دریافت می‌شوند.
        </p>
        <div className="fn-form-actions">
          {error && <p role="alert" className="w-full text-sm leading-6 text-destructive">{error}</p>}
          <Button type="submit" disabled={busy || !name.trim() || (!editing && !fixed && (!customerId || !canReadCustomers || customerLoading || Boolean(customerError)))}>
            {busy ? 'در حال ذخیره…' : editing ? 'ذخیره تغییرات' : (createLabel ?? 'ثبت نصب')}
          </Button>
          <Button type="button" variant="outline" onClick={onCancel} disabled={busy}>انصراف</Button>
        </div>
      </form>
    </CardContent>
  </Card>;
}
