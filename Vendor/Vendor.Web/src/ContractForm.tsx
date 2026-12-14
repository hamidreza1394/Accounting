import { useEffect, useState, type FormEvent } from 'react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { ManagedSelect, type SelectOption } from '@/components/forms/managed-select';
import { DisclosureSection } from '@/components/forms/disclosure-section';
import { useSubmitLock } from '@/components/forms/submit-lock';
import { useUnsavedChanges } from '@/lib/unsavedChanges';
import { JalaliDateField, useDateFieldValidity } from '@/components/ui/JalaliDateField';
import { isoDateToUtcInstant, todayIso, utcInstantToIsoDate } from '@/lib/jalali';
import { toPersianDigits } from '@/lib/persian';
import { INVALID_AMOUNT, parseAmount, wireAmountFrom } from '@/lib/amount';
import { savedRecordFrom, type SavedRecord } from '@/lib/vendorApi';
import { VendorField, inputClass, textareaClass } from '@/components/forms/vendor-field';

export type ContractDraft = {
  id?: string;
  customerId: string;
  contractNumber: string;
  startsAtUtc: string;
  endsAtUtc: string;
  currencyCode: string;
  status?: string;
  rowVersion?: string;
  title?: string | null;
  contractType?: string | null;
  signedAtUtc?: string | null;
  /** Exact decimal string (PR #853 Option C); a legacy JSON number is normalized on prefill. */
  amount?: string | number | null;
  notes?: string | null;
};

/**
 * Unsaved create-form state kept by the setup wizard so the typed values survive stepping
 * away and back (PR-C, same contract as the retained license draft of D-127).
 */
export type ContractFormDraft = {
  customerId: string;
  contractNumber: string;
  startsAtUtc: string;
  endsAtUtc: string;
  currencyCode: string;
  title: string;
  contractType: string;
  signedAtUtc: string;
  amount: string;
  notes: string;
  /** True once the operator edited anything; drives the unsaved-changes guard. */
  touched: boolean;
};

type ContractFormProps = {
  initial?: ContractDraft;
  /** Restores a retained draft instead of an empty form (create mode). */
  initialDraft?: ContractFormDraft;
  /** Publishes the live create draft (including `touched`) after every change. */
  onDraftChange?: (draft: ContractFormDraft) => void;
  canReadCustomers: boolean;
  onCancel: () => void;
  /** Receives `{ id, rowVersion }` from the server response when available. */
  onSaved: (saved?: SavedRecord) => void;
  /** Creates the contract for this known customer without loading the customer list (setup wizard). */
  fixedCustomer?: { id: string; label: string };
  createLabel?: string;
};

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

const currencies: SelectOption[] = [
  { value: 'IRR', label: 'ریال ایران (IRR)' },
  { value: 'USD', label: 'دلار آمریکا (USD)' },
  { value: 'EUR', label: 'یورو (EUR)' },
  { value: 'AED', label: 'درهم امارات (AED)' },
];

const contractTypes: SelectOption[] = [
  { value: '', label: 'انتخاب نشده' },
  { value: 'Sale', label: 'فروش' },
  { value: 'Subscription', label: 'اشتراک' },
  { value: 'Support', label: 'پشتیبانی' },
  { value: 'Other', label: 'سایر' },
];

function currencyOptionsFor(currentCode?: string): SelectOption[] {
  if (!currentCode || currencies.some(option => option.value === currentCode)) return currencies;
  return [{ value: currentCode, label: `ارز فعلی ثبت‌شده (${currentCode})` }, ...currencies];
}

function errorMessage(status: number, code: string): string {
  if (status === 401) return 'نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.';
  if (status === 403) return 'حساب شما مجوز لازم برای این عملیات را ندارد.';
  if (status === 400 && code === 'invalid_contract') return 'شماره، تاریخ‌ها، مبلغ یا کد ارز معتبر نیستند (پایان نباید پیش از شروع و تاریخ امضا نباید پس از پایان باشد).';
  if (status === 400 && code === 'customer_not_found') return 'مشتری انتخاب‌شده وجود ندارد یا در دسترس نیست.';
  if (status === 400 && code === 'invalid_row_version') return 'نسخه اطلاعات برای ویرایش معتبر نیست؛ فهرست را تازه‌سازی کنید.';
  if (status === 409 && code === 'contract_number_exists') return 'این شماره قرارداد برای مشتری انتخاب‌شده قبلاً ثبت شده است.';
  if (status === 409 && code === 'stale_row_version') return 'قرارداد تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.';
  if (status === 409 && code === 'contract_not_editable_after_draft') return 'قرارداد از وضعیت پیش‌نویس خارج شده و دیگر قابل ویرایش نیست.';
  if (status === 429) return 'تعداد درخواست‌ها زیاد است؛ کمی بعد دوباره تلاش کنید.';
  if (status >= 500) return 'خطای داخلی سامانه رخ داد. جزئیات حساس نمایش داده نمی‌شود.';
  return 'ذخیره اطلاعات قرارداد ناموفق بود؛ دوباره تلاش کنید.';
}

export function ContractForm({ initial, initialDraft, onDraftChange, canReadCustomers, onCancel, onSaved, fixedCustomer, createLabel }: ContractFormProps) {
  const editing = Boolean(initial?.id);
  const fixed = !editing && Boolean(fixedCustomer);
  // A draft created for a different fixed customer must never leak into this form: ignore it entirely.
  const draft = initialDraft && (!fixedCustomer?.id || initialDraft.customerId === fixedCustomer.id) ? initialDraft : undefined;
  const { hasInvalidDate, bind: dateValidity } = useDateFieldValidity();
  const [customerId, setCustomerId] = useState(draft ? draft.customerId : initial?.customerId ?? fixedCustomer?.id ?? '');
  const [customerOptions, setCustomerOptions] = useState<SelectOption[]>([]);
  const [customerPage, setCustomerPage] = useState(1);
  const [customerPages, setCustomerPages] = useState({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
  const [customerLoading, setCustomerLoading] = useState(false);
  const [customerError, setCustomerError] = useState('');
  const [customerLabel, setCustomerLabel] = useState('');
  const [contractNumber, setContractNumber] = useState(draft ? draft.contractNumber : initial?.contractNumber ?? '');
  const [startsAtUtc, setStartsAtUtc] = useState(draft ? draft.startsAtUtc : initial?.startsAtUtc ? utcInstantToIsoDate(initial.startsAtUtc) : todayIso());
  const [endsAtUtc, setEndsAtUtc] = useState(draft ? draft.endsAtUtc : utcInstantToIsoDate(initial?.endsAtUtc));
  const [currencyCode, setCurrencyCode] = useState(draft ? draft.currencyCode : initial?.currencyCode ?? 'IRR');
  const [title, setTitle] = useState(draft ? draft.title : initial?.title ?? '');
  const [contractType, setContractType] = useState(draft ? draft.contractType : initial?.contractType ?? '');
  const [signedAtUtc, setSignedAtUtc] = useState(draft ? draft.signedAtUtc : utcInstantToIsoDate(initial?.signedAtUtc));
  const [amount, setAmount] = useState(draft ? draft.amount : wireAmountFrom(initial?.amount) ?? '');
  const [notes, setNotes] = useState(draft ? draft.notes : initial?.notes ?? '');
  const [touched, setTouched] = useState(draft?.touched === true);
  const [signedDraftInvalid, setSignedDraftInvalid] = useState(false);
  const { busy, acquire, release } = useSubmitLock();
  const [error, setError] = useState('');
  useUnsavedChanges(touched);

  // Publish the unsaved create draft so the setup wizard can restore it across step changes.
  useEffect(() => {
    if (editing || !onDraftChange) return;
    onDraftChange({
      customerId, contractNumber, startsAtUtc, endsAtUtc, currencyCode,
      title, contractType, signedAtUtc, amount, notes, touched,
    });
  }, [editing, onDraftChange, customerId, contractNumber, startsAtUtc, endsAtUtc, currencyCode,
    title, contractType, signedAtUtc, amount, notes, touched]);

  useEffect(() => {
    if (editing || fixed || !canReadCustomers) return;
    let active = true;
    setCustomerLoading(true);
    setCustomerError('');
    fetch(`/api/vendor/customers/?page=${customerPage}&pageSize=100`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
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
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error('نام مشتری مرتبط قابل دریافت نیست.');
      const customer = await response.json() as { customerNumber?: string; displayName?: string };
      if (active) setCustomerLabel([customer.customerNumber, customer.displayName].filter(Boolean).join(' — ') || initial.customerId);
    }).catch(() => { if (active) setCustomerLabel(initial.customerId); });
    return () => { active = false; };
  }, [canReadCustomers, editing, initial?.customerId]);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (hasInvalidDate || !acquire()) return;
    setError('');
    let saved: SavedRecord | undefined;
    let succeeded = false;
    try {
      const number = contractNumber.trim();
      const parsedAmount = parseAmount(amount);
      const currency = currencyCode.trim().toUpperCase();
      if (!editing && !fixed && (!canReadCustomers || !customerId)) throw new Error('برای انتخاب مشتری باید مجوز مشاهده مشتریان را داشته باشید.');
      if (!number || number.length > 64 || !startsAtUtc || !/^[A-Z]{3}$/.test(currency) ||
          (endsAtUtc && endsAtUtc < startsAtUtc)) {
        throw new Error('شماره قرارداد، تاریخ‌ها یا کد ارز معتبر نیستند.');
      }
      if (parsedAmount === INVALID_AMOUNT) {
        throw new Error('مبلغ قرارداد باید عددی بزرگ‌تر یا مساوی صفر با حداکثر دو رقم اعشار باشد.');
      }
      if (signedAtUtc && endsAtUtc && signedAtUtc > endsAtUtc) {
        throw new Error('تاریخ امضا نباید پس از تاریخ پایان قرارداد باشد.');
      }
      const tokenResponse = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
      if (!tokenResponse.ok) throw new Error(errorMessage(tokenResponse.status, ''));
      const tokenBody = await tokenResponse.json() as { requestToken?: string };
      if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');

      const payload = {
        ...(!editing ? { customerId } : {}),
        contractNumber: number,
        startsAtUtc: isoDateToUtcInstant(startsAtUtc),
        endsAtUtc: endsAtUtc ? isoDateToUtcInstant(endsAtUtc) : null,
        currencyCode: currency,
        title: title.trim() || null,
        contractType: contractType || null,
        signedAtUtc: signedAtUtc ? isoDateToUtcInstant(signedAtUtc) : null,
        amount: parsedAmount, // exact decimal string or null; never a JS number
        notes: notes.trim() || null,
        ...(editing ? { rowVersion: initial?.rowVersion ?? '' } : {}),
      };
      const response = await fetch(editing ? `/api/vendor/contracts/${initial!.id}` : '/api/vendor/contracts/', {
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
      setError(reason instanceof Error ? reason.message : 'ذخیره اطلاعات قرارداد ناموفق بود.');
    } finally {
      release();
    }
    if (succeeded) onSaved(saved);
  }

  const endsError = endsAtUtc && startsAtUtc && endsAtUtc < startsAtUtc
    ? 'تاریخ پایان نباید پیش از تاریخ شروع باشد.' : undefined;
  const signedError = signedAtUtc && endsAtUtc && signedAtUtc > endsAtUtc
    ? 'تاریخ امضا نباید پس از تاریخ پایان قرارداد باشد.' : undefined;
  const amountError = amount && parseAmount(amount) === INVALID_AMOUNT ? 'مبلغ معتبر نیست.' : undefined;
  const disclosureFilled = [title, contractType, signedAtUtc, notes].filter(value => value.trim().length > 0).length;

  return <Card aria-labelledby="contract-form-title" dir="rtl" className="w-full max-w-[72rem] overflow-visible">
    <CardHeader className="border-b">
      <CardTitle id="contract-form-title">{editing ? 'ویرایش قرارداد پیش‌نویس' : 'ثبت قرارداد جدید'}</CardTitle>
      <CardDescription>قرارداد جدید در وضعیت پیش‌نویس ثبت می‌شود؛ فقط قراردادهای پیش‌نویس قابل ویرایش هستند. این فرم دیتابیس حسابداری مشتری را تغییر نمی‌دهد.</CardDescription>
    </CardHeader>
    <CardContent className="pt-4">
      <form className="space-y-4" onSubmit={submit}
        onInput={() => setTouched(true)} onChange={() => setTouched(true)}>
        {editing || fixed ? (
          <div className="grid gap-2">
            <span className="text-sm font-semibold">مشتری مرتبط</span>
            <p className="rounded-md border border-input bg-muted/40 px-3 py-2 text-sm" dir="auto">{fixed ? fixedCustomer?.label : (customerLabel || initial?.customerId)}</p>
          </div>
        ) : (
          <div className="space-y-2">
            <ManagedSelect name="contract-customer" label="مشتری تجاری" options={customerOptions} value={customerId}
              onValueChange={setCustomerId} required disabled={busy || customerLoading || !canReadCustomers}
              hint={customerLoading ? 'در حال دریافت مشتریان…' : customerPages.totalCount === 0 ? 'ابتدا مشتری تجاری ثبت کنید.' : `مجموع مشتریان: ${customerPages.totalCount}`}
              {...(!canReadCustomers ? { error: 'برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.' } : customerError ? { error: customerError } : {})} />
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
          <div className="space-y-2">
            <label htmlFor="contract-number" className="text-sm font-medium vw-required">شماره قرارداد</label>
            <input id="contract-number" required maxLength={64} autoComplete="off" dir="ltr"
              className="h-10 w-full rounded-md border border-input bg-background px-3 text-left outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
              value={contractNumber} onChange={event => setContractNumber(event.target.value)} disabled={busy} />
          </div>
          <ManagedSelect label="ارز قرارداد" name="contract-currency"
            options={currencyOptionsFor(initial?.currencyCode)} value={currencyCode}
            onValueChange={setCurrencyCode} required disabled={busy} />
          <div className="space-y-2">
            <label htmlFor="contract-starts" className="text-sm font-medium vw-required">تاریخ شروع</label>
            <JalaliDateField id="contract-starts" required
              value={startsAtUtc} onChange={value => { setTouched(true); setStartsAtUtc(value); }} onValidityChange={dateValidity('starts')} disabled={busy} />
          </div>
          <div className="space-y-2">
            <label htmlFor="contract-ends" className="text-sm font-medium">تاریخ پایان (اختیاری)</label>
            <JalaliDateField id="contract-ends" min={startsAtUtc || undefined}
              value={endsAtUtc} onChange={value => { setTouched(true); setEndsAtUtc(value); }} onValidityChange={dateValidity('ends')} disabled={busy} />
            {endsError && <p role="alert" className="text-xs leading-6 text-destructive">{endsError}</p>}
          </div>
          <VendorField id="contract-amount" label="مبلغ قرارداد" optional
            hint="عدد بزرگ‌تر یا مساوی صفر به واحد ارز قرارداد؛ ارقام فارسی پذیرفته می‌شود."
            error={amountError}>
            <input inputMode="decimal" autoComplete="off" dir="ltr" maxLength={32} className={inputClass + ' text-left'}
              value={amount} onChange={event => setAmount(event.target.value)} disabled={busy} />
          </VendorField>
        </div>
        <DisclosureSection id="contract-more" title="اطلاعات تکمیلی"
          description="عنوان، نوع، تاریخ امضا و یادداشت قرارداد اختیاری‌اند؛ تا پیش از ثبت هر زمان قابل تکمیل‌اند و پس از ثبت فقط تا پیش از خروج از وضعیت پیش‌نویس."
          {...(disclosureFilled > 0 ? { summary: `${toPersianDigits(disclosureFilled)} مورد تکمیل شده` } : {})}
          hasError={Boolean(signedError) || signedDraftInvalid || Boolean(amountError)}>
        <div className="grid gap-4 md:grid-cols-2">
          <VendorField id="contract-title" label="عنوان قرارداد" optional>
            <input maxLength={200} autoComplete="off" className={inputClass}
              value={title} onChange={event => setTitle(event.target.value)} disabled={busy} />
          </VendorField>
          <ManagedSelect label="نوع قرارداد (اختیاری)" name="contract-type" options={contractTypes}
            value={contractType} onValueChange={setContractType} disabled={busy} />
          <div className="space-y-2">
            <label htmlFor="contract-signed" className="text-sm font-medium">تاریخ امضا (اختیاری)</label>
            <JalaliDateField id="contract-signed" max={endsAtUtc || undefined}
              value={signedAtUtc} onChange={value => { setTouched(true); setSignedAtUtc(value); }}
              onValidityChange={valid => { dateValidity('signed')(valid); setSignedDraftInvalid(!valid); }} disabled={busy} />
            {signedError && <p role="alert" className="text-xs leading-6 text-destructive">{signedError}</p>}
          </div>
          <VendorField id="contract-notes" label="یادداشت قرارداد" optional className="md:col-span-2">
            <textarea maxLength={2000} rows={3} className={textareaClass}
              value={notes} onChange={event => setNotes(event.target.value)} disabled={busy} />
          </VendorField>
        </div>
        </DisclosureSection>
        <p className="text-xs leading-6 text-muted-foreground">انقضای قرارداد، لایسنس دائمی را باطل نمی‌کند.</p>
        <div className="fn-form-actions">
          {error && <p role="alert" className="w-full text-sm leading-6 text-destructive">{error}</p>}
          <Button type="submit" disabled={busy || hasInvalidDate || !contractNumber.trim() || !startsAtUtc || !/^[A-Za-z]{3}$/.test(currencyCode.trim()) ||
            Boolean(endsError) || Boolean(signedError) || (!editing && !fixed && (!customerId || !canReadCustomers || customerLoading || Boolean(customerError)))}>
            {busy ? 'در حال ذخیره…' : editing ? 'ذخیره تغییرات' : (createLabel ?? 'ثبت قرارداد')}
          </Button>
          <Button type="button" variant="outline" onClick={onCancel} disabled={busy}>انصراف</Button>
        </div>
      </form>
    </CardContent>
  </Card>;
}
