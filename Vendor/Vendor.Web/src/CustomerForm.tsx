import { useEffect, useState, type FormEvent, type ReactElement } from 'react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { DisclosureSection } from '@/components/forms/disclosure-section';
import { FieldGroup, VendorField, inputClass, textareaClass } from '@/components/forms/vendor-field';
import { useSubmitLock } from '@/components/forms/submit-lock';
import { useUnsavedChanges } from '@/lib/unsavedChanges';
import { normalizeAsciiDigits, toPersianDigits } from '@/lib/persian';
import {
  DIGIT_FIELDS, EMPTY_PROFILE, INDIVIDUAL_ONLY_FIELDS, LEGAL_ONLY_FIELDS, cleanValue, serverFieldMessage, validateProfile,
  type CustomerProfileField, type CustomerProfileFields, type CustomerType,
} from '@/lib/customerProfile';
import { savedRecordFrom, type SavedRecord } from '@/lib/vendorApi';

export type CustomerDraft = {
  id?: string;
  customerNumber: string;
  legalName: string;
  displayName: string;
  rowVersion?: string;
  customerType?: string | null;
} & Partial<Record<CustomerProfileField, string | null>>;

/**
 * Unsaved create-form state kept by the setup wizard so the typed values survive stepping
 * away and back (PR-C, same contract as the retained license draft of D-127).
 */
export type CustomerFormDraft = {
  customerType: CustomerType | '';
  customerNumber: string;
  legalName: string;
  displayName: string;
  displayTouched: boolean;
  profile: CustomerProfileFields;
  /** True once the operator edited anything; drives the unsaved-changes guard. */
  touched: boolean;
};

type CustomerFormProps = {
  initial?: CustomerDraft;
  /** Restores a retained draft instead of an empty form (create mode). */
  initialDraft?: CustomerFormDraft;
  /** Publishes the live create draft (including `touched`) after every change. */
  onDraftChange?: (draft: CustomerFormDraft) => void;
  onCancel: () => void;
  /** Receives `{ id, rowVersion }` from the server response when available. */
  onSaved: (saved?: SavedRecord) => void;
  /** Overrides the create button text (the setup wizard uses «ثبت مشتری و ادامه»). */
  createLabel?: string;
};

/** Optional fields shown inside the «اطلاعات تکمیلی» disclosure; legal identifiers stay visible. */
const DISCLOSURE_FIELDS: ReadonlySet<CustomerProfileField> = new Set<CustomerProfileField>([
  'contactName', 'contactTitle', 'phone', 'mobile', 'email', 'financeEmail', 'supportEmail',
  'country', 'province', 'city', 'address', 'postalCode', 'sitePhone', 'referralSource', 'notes',
]);

type ApiError = { error?: string; message?: string; errorCode?: string; userMessage?: string; correlationId?: string; field?: string; reason?: string };
type FieldErrors = Partial<Record<CustomerProfileField | 'customerType' | 'legalName' | 'displayName' | 'customerNumber', string>>;

function serverMessageFor(status: number, body: ApiError, code: string): string {
  const mapped = errorMessage(status, code);
  if (status >= 500) {
    const curated = typeof body.userMessage === 'string' && body.userMessage ? body.userMessage
      : (typeof body.message === 'string' && body.message ? body.message : '');
    if (curated) return curated;
  }
  return mapped;
}

function errorMessage(status: number, code: string): string {
  if (status === 401) return 'نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.';
  if (status === 403) return 'حساب شما مجوز مدیریت مشتریان را ندارد.';
  if (status === 409 && code === 'number_sequence_exhausted') return 'ظرفیت شماره‌گذاری خودکار تمام شده است؛ شماره را دستی وارد کنید.';
  if (status === 409 && code === 'customer_number_exists') return 'این شماره مشتری قبلاً ثبت شده است.';
  if (status === 409 && code === 'customer_national_id_exists') return 'مشتری دیگری با همین شناسهٔ ملی ثبت شده است.';
  if (status === 409 && code === 'customer_national_code_exists') return 'مشتری دیگری با همین کد ملی ثبت شده است.';
  if (code === 'customer_number_immutable') return 'شماره مشتری پس از ثبت قابل تغییر نیست، چون در فایل مجوز استفاده می‌شود.';
  if (status === 409 && code === 'stale_row_version') return 'اطلاعات مشتری تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.';
  if (status === 400 && code === 'invalid_customer') return 'اطلاعات مشتری معتبر نیست؛ فیلدها را بررسی کنید.';
  if (status === 400 && code === 'invalid_row_version') return 'نسخه اطلاعات برای ویرایش معتبر نیست؛ فهرست را تازه‌سازی کنید.';
  if (status === 429) return 'تعداد درخواست‌ها زیاد است؛ کمی بعد دوباره تلاش کنید.';
  if (status >= 500) return 'خطای داخلی سامانه رخ داد. جزئیات حساس نمایش داده نمی‌شود.';
  return 'ذخیره اطلاعات ناموفق بود؛ دوباره تلاش کنید.';
}

function initialProfile(initial?: CustomerDraft): CustomerProfileFields {
  const profile = { ...EMPTY_PROFILE };
  if (!initial) return profile;
  for (const key of Object.keys(EMPTY_PROFILE) as CustomerProfileField[]) {
    const value = initial[key];
    profile[key] = typeof value === 'string' ? value : '';
  }
  return profile;
}

function initialType(initial?: CustomerDraft): CustomerType | '' {
  return initial?.customerType === 'Legal' || initial?.customerType === 'Individual' ? initial.customerType : '';
}

export function CustomerForm({ initial, initialDraft, onDraftChange, onCancel, onSaved, createLabel }: CustomerFormProps) {
  const editing = Boolean(initial?.id);
  const [customerType, setCustomerType] = useState<CustomerType | ''>(initialDraft ? initialDraft.customerType : initialType(initial));
  const [customerNumber, setCustomerNumber] = useState(initialDraft ? initialDraft.customerNumber : initial?.customerNumber ?? '');
  const [legalName, setLegalName] = useState(initialDraft ? initialDraft.legalName : initial?.legalName ?? '');
  const [displayName, setDisplayName] = useState(initialDraft ? initialDraft.displayName : initial?.displayName ?? '');
  const [displayTouched, setDisplayTouched] = useState(initialDraft ? initialDraft.displayTouched : editing);
  const [profile, setProfile] = useState<CustomerProfileFields>(() => initialDraft ? { ...initialDraft.profile } : initialProfile(initial));
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({});
  const [touched, setTouched] = useState(initialDraft?.touched === true);
  const { busy, acquire, release } = useSubmitLock();
  const [error, setError] = useState('');
  useUnsavedChanges(touched);

  // Publish the unsaved create draft so the setup wizard can restore it across step changes.
  useEffect(() => {
    if (editing || !onDraftChange) return;
    onDraftChange({
      customerType, customerNumber, legalName, displayName, displayTouched,
      profile: { ...profile }, touched,
    });
  }, [editing, onDraftChange, customerType, customerNumber, legalName, displayName, displayTouched, profile, touched]);

  function setField(field: CustomerProfileField, value: string) {
    setProfile(current => ({ ...current, [field]: value }));
    setFieldErrors(current => {
      if (!current[field]) return current;
      const next = { ...current };
      delete next[field];
      return next;
    });
  }

  function changeLegalName(value: string) {
    setLegalName(value);
    if (!displayTouched) setDisplayName(value);
  }

  function buildPayload() {
    const profilePayload: Record<string, string | null> = {};
    for (const key of Object.keys(EMPTY_PROFILE) as CustomerProfileField[]) {
      const mismatched = (customerType !== 'Legal' && LEGAL_ONLY_FIELDS.includes(key)) ||
        (customerType !== 'Individual' && INDIVIDUAL_ONLY_FIELDS.includes(key));
      profilePayload[key] = mismatched ? null : cleanValue(profile[key], DIGIT_FIELDS.has(key));
    }
    return {
      customerNumber: editing ? (initial?.customerNumber ?? '') : normalizeAsciiDigits(customerNumber).trim(),
      legalName: legalName.trim(),
      displayName: displayName.trim(),
      ...(editing ? { rowVersion: initial?.rowVersion ?? '' } : {}),
      customerType: customerType || null,
      ...profilePayload,
    };
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!acquire()) return;
    setError('');
    let saved: SavedRecord | undefined;
    let succeeded = false;
    try {
      const clientErrors: FieldErrors = validateProfile(profile, customerType);
      if (!editing && !customerType) clientErrors.customerType = 'نوع مشتری را انتخاب کنید.';
      if (Object.keys(clientErrors).length > 0) {
        setFieldErrors(clientErrors);
        setError('برخی فیلدها معتبر نیستند؛ موارد مشخص‌شده را اصلاح کنید.');
        return;
      }
      setFieldErrors({});
      const tokenResponse = await fetch('/api/auth/antiforgery', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!tokenResponse.ok) throw new Error(errorMessage(tokenResponse.status, ''));
      const tokenBody = await tokenResponse.json() as { requestToken?: string };
      if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');

      const response = await fetch(editing ? `/api/vendor/customers/${initial!.id}` : '/api/vendor/customers/', {
        method: editing ? 'PUT' : 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': tokenBody.requestToken },
        body: JSON.stringify(buildPayload()),
      });
      if (!response.ok) {
        let body: ApiError = {};
        try {
          body = await response.json() as ApiError;
        } catch {
          // Keep the public error generic when the response is not JSON.
        }
        const code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
        if (code === 'invalid_customer' && typeof body.field === 'string') {
          setFieldErrors({ [body.field]: serverFieldMessage(body.field, String(body.reason ?? '')) });
        } else if (code === 'customer_national_id_exists') {
          setFieldErrors({ nationalId: 'این شناسهٔ ملی برای مشتری دیگری ثبت شده است.' });
        } else if (code === 'customer_national_code_exists') {
          setFieldErrors({ nationalCode: 'این کد ملی برای مشتری دیگری ثبت شده است.' });
        } else if (code === 'customer_number_exists') {
          setFieldErrors({ customerNumber: 'این شماره مشتری قبلاً ثبت شده است.' });
        }
        throw new Error(serverMessageFor(response.status, body, code));
      }
      saved = await savedRecordFrom(response);
      succeeded = true;
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'ذخیره اطلاعات ناموفق بود.');
    } finally {
      release();
    }
    if (succeeded) onSaved(saved);
  }

  const textField = (field: CustomerProfileField, label: string, options: {
    maxLength: number; ltr?: boolean; inputMode?: 'numeric' | 'tel' | 'email'; type?: string; autoComplete?: string; className?: string; hint?: string;
  }): ReactElement => (
    <VendorField key={field} id={`customer-${field}`} label={label} optional error={fieldErrors[field]}
      {...(options.hint ? { hint: options.hint } : {})} {...(options.className ? { className: options.className } : {})}>
      <input name={field} maxLength={options.maxLength} autoComplete={options.autoComplete ?? 'off'}
        {...(options.ltr ? { dir: 'ltr' } : {})} {...(options.inputMode ? { inputMode: options.inputMode } : {})}
        type={options.type ?? 'text'}
        className={inputClass + (options.ltr ? ' text-left' : '')}
        value={profile[field]} onChange={event => setField(field, event.target.value)} disabled={busy} />
    </VendorField>
  );

  const nameLabel = customerType === 'Individual' ? 'نام و نام خانوادگی' : 'نام حقوقی';
  const disclosureError = Object.keys(fieldErrors).some(key => DISCLOSURE_FIELDS.has(key as CustomerProfileField));
  const disclosureFilled = [...DISCLOSURE_FIELDS].filter(field => profile[field].trim().length > 0).length;

  return <Card aria-labelledby="customer-form-title" dir="rtl" className="w-full max-w-[72rem] overflow-visible">
    <CardHeader className="border-b">
      <CardTitle id="customer-form-title">{editing ? 'ویرایش مشتری تجاری' : 'ثبت مشتری تجاری'}</CardTitle>
      <CardDescription>
        این فرم فقط اطلاعات تجاری سامانه مرکزی را ثبت می‌کند و در دیتابیس حسابداری مشتری تغییری ایجاد نمی‌کند.
        فقط فیلدهای ستاره‌دار اجباری‌اند؛ بقیه را هر زمان بعداً می‌توانید تکمیل کنید.
      </CardDescription>
    </CardHeader>
    <CardContent className="pt-4">
      <form className="space-y-4" onSubmit={submit}
        onInput={() => setTouched(true)} onChange={() => setTouched(true)}>
        <FieldGroup title="اطلاعات پایه">
          <fieldset className="grid gap-2 md:col-span-2" aria-describedby={fieldErrors.customerType ? 'customer-type-error' : undefined}>
            <legend className={'text-sm font-medium ' + (!editing ? 'vw-required' : '')}>
              نوع مشتری{editing ? ' (اختیاری)' : ''}
            </legend>
            <div className="flex flex-wrap gap-4 text-sm">
              {(['Legal', 'Individual'] as const).map(type => (
                <label key={type} className="flex min-h-11 items-center gap-2">
                  <input type="radio" name="customerType" value={type} checked={customerType === type}
                    required={!editing} disabled={busy}
                    onChange={() => {
                      setCustomerType(type);
                      setFieldErrors(current => { const next = { ...current }; delete next.customerType; return next; });
                    }} />
                  <span>{type === 'Legal' ? 'حقوقی' : 'حقیقی'}</span>
                </label>
              ))}
            </div>
            {editing && !initialType(initial) && <p className="text-xs leading-6 text-muted-foreground">نوع این مشتری قدیمی «نامشخص» است؛ در صورت انتخاب، ذخیره می‌شود.</p>}
            {fieldErrors.customerType && <p id="customer-type-error" role="alert" className="text-xs leading-6 text-destructive">{fieldErrors.customerType}</p>}
          </fieldset>
          <VendorField id="customer-number" label="شماره مشتری" error={fieldErrors.customerNumber}
            hint={editing ? 'شماره مشتری پس از ثبت تغییر نمی‌کند، چون در فایل مجوز استفاده می‌شود.' : 'در صورت خالی‌بودن خودکار ساخته می‌شود (مثلاً CUS-0001).'}>
            <input name="customerNumber" maxLength={32} autoComplete="off" dir="ltr"
              className={inputClass + ' text-left'} readOnly={editing}
              value={customerNumber} onChange={event => setCustomerNumber(event.target.value)} disabled={busy} />
          </VendorField>
          <VendorField id="customer-legal-name" label={nameLabel} required error={fieldErrors.legalName}>
            <input name="legalName" required maxLength={200} autoComplete={customerType === 'Individual' ? 'name' : 'organization'}
              className={inputClass} value={legalName} onChange={event => changeLegalName(event.target.value)} disabled={busy} />
          </VendorField>
          <VendorField id="customer-display-name" label="نام نمایشی" required error={fieldErrors.displayName} className="md:col-span-2"
            hint={!editing ? 'به‌طور پیش‌فرض همان نام بالا است و قابل تغییر است.' : undefined}>
            <input name="displayName" required maxLength={200} autoComplete="off"
              className={inputClass} value={displayName}
              onChange={event => { setDisplayTouched(true); setDisplayName(event.target.value); }} disabled={busy} />
          </VendorField>
        </FieldGroup>

        <FieldGroup title="شناسه‌های رسمی" description={customerType ? 'ارقام فارسی یا لاتین پذیرفته می‌شوند.' : 'برای ورود شناسه‌ها ابتدا نوع مشتری را انتخاب کنید.'}>
          {customerType === 'Legal' && <>
            {textField('nationalId', 'شناسهٔ ملی', { maxLength: 16, ltr: true, inputMode: 'numeric', hint: '۱۱ رقم' })}
            {textField('registrationNumber', 'شمارهٔ ثبت', { maxLength: 32, ltr: true })}
            {textField('economicCode', 'کد اقتصادی', { maxLength: 20, ltr: true, inputMode: 'numeric' })}
          </>}
          {customerType === 'Individual' &&
            textField('nationalCode', 'کد ملی', { maxLength: 14, ltr: true, inputMode: 'numeric', hint: '۱۰ رقم' })}
        </FieldGroup>

        <DisclosureSection id="customer-more" title="اطلاعات تکمیلی"
          description="اطلاعات تماس، نشانی و یادداشت‌ها؛ فقط فیلدهای اختیاری اینجا هستند و هر زمان بعداً هم قابل تکمیل‌اند."
          {...(disclosureFilled > 0 ? { summary: `${toPersianDigits(disclosureFilled)} مورد تکمیل شده` } : {})}
          hasError={disclosureError}>
          <FieldGroup title="اطلاعات تماس">
            {textField('contactName', 'نام رابط', { maxLength: 200, autoComplete: 'name' })}
            {textField('contactTitle', 'سمت رابط', { maxLength: 100, autoComplete: 'organization-title' })}
            {textField('phone', 'تلفن', { maxLength: 32, ltr: true, inputMode: 'tel', autoComplete: 'tel' })}
            {textField('mobile', 'موبایل', { maxLength: 32, ltr: true, inputMode: 'tel', autoComplete: 'tel' })}
            {textField('email', 'ایمیل', { maxLength: 254, ltr: true, inputMode: 'email', autoComplete: 'email' })}
            {textField('financeEmail', 'ایمیل مالی', { maxLength: 254, ltr: true, inputMode: 'email' })}
            {textField('supportEmail', 'ایمیل پشتیبانی', { maxLength: 254, ltr: true, inputMode: 'email' })}
          </FieldGroup>

          <FieldGroup title="نشانی">
            {textField('country', 'کشور', { maxLength: 64, autoComplete: 'country-name' })}
            {textField('province', 'استان', { maxLength: 64, autoComplete: 'address-level1' })}
            {textField('city', 'شهر', { maxLength: 64, autoComplete: 'address-level2' })}
            {textField('postalCode', 'کد پستی', { maxLength: 14, ltr: true, inputMode: 'numeric', autoComplete: 'postal-code', hint: '۱۰ رقم' })}
            <VendorField id="customer-address" label="نشانی" optional error={fieldErrors.address} className="md:col-span-2">
              <textarea name="address" maxLength={500} rows={2} autoComplete="street-address" className={textareaClass}
                value={profile.address} onChange={event => setField('address', event.target.value)} disabled={busy} />
            </VendorField>
            {textField('sitePhone', 'تلفن محل نصب', { maxLength: 32, ltr: true, inputMode: 'tel' })}
          </FieldGroup>

          <FieldGroup title="سایر">
            {textField('referralSource', 'نحوهٔ آشنایی', { maxLength: 100 })}
            <VendorField id="customer-notes" label="یادداشت" optional error={fieldErrors.notes} className="md:col-span-2">
              <textarea name="notes" maxLength={2000} rows={3} className={textareaClass}
                value={profile.notes} onChange={event => setField('notes', event.target.value)} disabled={busy} />
            </VendorField>
          </FieldGroup>
        </DisclosureSection>

        <div className="fn-form-actions">
          {error && <p role="alert" className="w-full text-sm leading-6 text-destructive">{error}</p>}
          <Button type="submit" disabled={busy || !legalName.trim() || !displayName.trim()}>
            {busy ? 'در حال ذخیره…' : editing ? 'ذخیره تغییرات' : (createLabel ?? 'ثبت مشتری')}
          </Button>
          <Button type="button" variant="outline" onClick={onCancel} disabled={busy}>انصراف</Button>
        </div>
      </form>
    </CardContent>
  </Card>;
}
