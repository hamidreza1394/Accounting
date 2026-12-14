import { CircleAlert, Plus, Trash2 } from 'lucide-react';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { FormField, Input, Select } from '@/components/ui/FormField';
import { FormSection } from '@/components/ui/FormSection';
import { JalaliDateField } from '@/components/ui/JalaliDateField';
import { SearchableCombobox, type ComboboxOption } from '@/components/ui/SearchableCombobox';
import { toAsciiDigits } from '@/lib/digits';
import type { CurrencyRef, IncotermRef, PaymentMethodRef, ProductListItem } from '../api/tradeTypes';
import type { ProformaStageDraft, ProformaTermsDraft, ProformaTermsErrors } from '../lib/proformaValidation';
import type { ProformaFieldKey } from '../lib/tradeErrors';
import { fa as faNumber, proformaLabels } from '../lib/tradeLabels';

// The presentational fields of the Proforma form: the picker lists (case, seller, product, unit, method,
// currency, Incoterm), the goods lines and the payment stages. Every control is disabled while saving, and
// every list state (loading/error) is explained in the field's hint. The server stays authoritative: these
// controls only mirror the real endpoints and the server's own validation.

export type ProformaPickerLists = {
  products: readonly ProductListItem[];
  currencies: readonly CurrencyRef[];
  incoterms: readonly IncotermRef[];
  paymentMethods: readonly PaymentMethodRef[];
  /** The Incoterms allowed by the case's recorded profile version; `null` until the profile is read. */
  allowedIncoterms: ReadonlySet<string> | null;
};

export type ProformaFormFieldsProps = {
  terms: ProformaTermsDraft;
  errors: ProformaTermsErrors;
  /** Field messages of the last refused save, shown on the field the server named. */
  serverErrors?: Partial<Record<ProformaFieldKey, string>> | undefined;
  disabled: boolean;
  lists: ProformaPickerLists;
  productSearch: (query: string, signal: AbortSignal) => Promise<readonly ComboboxOption[]>;
  /** Without the two searches the case and the seller are fixed and shown read-only. */
  caseSearch?: (query: string, signal: AbortSignal) => Promise<readonly ComboboxOption[]>;
  sellerSearch?: (query: string, signal: AbortSignal) => Promise<readonly ComboboxOption[]>;
  pickedCaseId: string | null;
  pickedCase: ComboboxOption | null;
  onPickedCaseChange?: (value: string | null, option: ComboboxOption | null) => void;
  pickedSeller: ComboboxOption | null;
  onPickedSellerChange?: (value: string | null, option: ComboboxOption | null) => void;
  onChange: (patch: Partial<ProformaTermsDraft>) => void;
};

/**
 * A decimal text field. Persian and Arabic digits become ASCII, the Persian decimal separator becomes a point and invisible
 * direction marks are dropped. Grouping is not supported: separators, spaces and any other character stay visible, so
 * validation refuses them instead of the value silently changing.
 */
function decimalInput(value: string, onChange: (next: string) => void, disabled: boolean, placeholder: string) {
  return (
    <Input
      value={value}
      dir="ltr"
      inputMode="decimal"
      placeholder={placeholder}
      autoComplete="off"
      disabled={disabled}
      onChange={(event) => onChange(toAsciiDigits(event.target.value).replace(/\u066B/g, '.').replace(/[\u061C\u200C-\u200F]/g, ''))}
    />
  );
}

export function ProformaFormFields({
  terms,
  errors,
  serverErrors = {},
  disabled,
  lists,
  productSearch,
  caseSearch,
  sellerSearch,
  pickedCaseId,
  pickedCase,
  onPickedCaseChange,
  pickedSeller,
  onPickedSellerChange,
  onChange,
}: ProformaFormFieldsProps) {
  const updateLine = (index: number, patch: Partial<(typeof terms.lines)[number]>) => {
    onChange({
      lines: terms.lines.map((line, lineIndex) => (lineIndex === index ? { ...line, ...patch } : line)),
    });
  };

  const updateStage = (index: number, patch: Partial<ProformaStageDraft>) => {
    onChange({
      stages: terms.stages.map((stage, stageIndex) => (stageIndex === index ? { ...stage, ...patch } : stage)),
    });
  };

  const emptyLine = (): (typeof terms.lines)[number] => ({
    productId: '',
    productLabel: '',
    hsCode: null,
    quantity: '',
    unitCode: '',
    unitPrice: '',
  });

  const emptyStage = (): ProformaStageDraft => ({ methodCode: '', percent: '', amount: '' });

  return (
    <>
      <Alert tone="info">
        پس از نهایی‌شدن نسخهٔ جاری، ویرایش در همان نسخه دیگر ممکن نیست؛ هر تغییری با دلیل، نسخهٔ تازه‌ای می‌سازد و
        نسخه‌های پیشین تغییر نمی‌کنند. برنامهٔ پرداخت یا همه‌ش درصدی است یا همه‌ش مبلغی؛ درصدها باید به ۱۰۰ برسند و
        مبالغ باید مبلغ نهایی را کامل کنند.
      </Alert>

      {caseSearch && sellerSearch ? (
        <FormSection title="پرونده و فروشنده" description="پیش‌فاکتور به یک پروندهٔ واردات تعلق دارد و فروشنده از طرف‌حساب‌های این شرکت انتخاب می‌شود.">
          <FormField
            label={proformaLabels.importCase}
            required
            error={serverErrors.importCaseId}
            hint="با شمارهٔ پرونده جست‌وجو کنید؛ پیش‌فاکتور پس از ثبت به پروندهٔ دیگر منتقل نمی‌شود."
          >
            <SearchableCombobox
              value={pickedCaseId}
              onChange={onPickedCaseChange ?? (() => undefined)}
              loadOptions={caseSearch}
              selectedOption={pickedCase}
              aria-label="جست‌وجو و انتخاب پروندهٔ واردات"
              placeholder="جست‌وجوی پروندهٔ واردات…"
              emptyText="پرونده‌ای با این عبارت پیدا نشد"
              loadingText="در حال جست‌وجوی پرونده…"
              errorText="بارگذاری پرونده‌های این شرکت انجام نشد."
              retryLabel="تلاش دوباره"
              disabled={disabled}
            />
          </FormField>
          <FormField
            label={proformaLabels.seller}
            required
            error={serverErrors.sellerPartyId}
            hint="با کد یا نام طرف‌حساب جست‌وجو کنید؛ فقط فروشندگان این شرکت می‌آیند."
          >
            <SearchableCombobox
              value={pickedSeller?.value ?? null}
              onChange={onPickedSellerChange ?? (() => undefined)}
              loadOptions={sellerSearch}
              selectedOption={pickedSeller}
              aria-label="جست‌وجو و انتخاب فروشنده"
              placeholder="جست‌وجوی فروشنده…"
              emptyText="فروشنده‌ای با این عبارت پیدا نشد"
              loadingText="در حال جست‌وجوی فروشنده…"
              errorText="بارگذاری طرف‌حساب‌های این شرکت انجام نشد."
              retryLabel="تلاش دوباره"
              disabled={disabled}
            />
          </FormField>
        </FormSection>
      ) : (
        <FormSection title="پرونده و فروشنده" description="پروندهٔ واردات و فروشندهٔ پیش‌فاکتور ثبت‌شده قابل تغییر نیستند.">
          <FormField label={proformaLabels.importCase}>
            <Input value={pickedCase?.label ?? ''} readOnly />
          </FormField>
          <FormField label={proformaLabels.seller}>
            <Input value={pickedSeller?.label ?? ''} readOnly />
          </FormField>
        </FormSection>
      )}

      <FormSection
        title="اعتبار و شرایط"
        description="ارز، Incoterm (اختیاری) و تاریخ اعتبار نسخهٔ جاری. تاریخ اعتبار روی نسخه ثبت می‌شود (A-1)."
      >
        <div className="grid gap-4 sm:grid-cols-2">
          <FormField label={proformaLabels.validUntil} required error={errors.validUntil ?? serverErrors.validUntil}>
            <JalaliDateField
              value={terms.validUntil}
              onChange={(validUntil) => onChange({ validUntil })}
              disabled={disabled}
            />
          </FormField>
          <FormField label={proformaLabels.currency} required error={errors.currencyCode ?? serverErrors.currencyCode}>
            <Select
              value={terms.currencyCode}
              disabled={disabled}
              onChange={(event) => onChange({ currencyCode: event.target.value })}
            >
              <option value="">انتخاب ارز…</option>
              {lists.currencies.map((currency) => (
                <option key={currency.code} value={currency.code}>
                  {currency.code} — {currency.nameFa}
                </option>
              ))}
            </Select>
          </FormField>
          <FormField
            label={proformaLabels.incoterm}
            error={errors.incotermCode ?? serverErrors.incotermCode}
            hint="اختیاری؛ فقط Incotermهای مجاز این شرکت قابل انتخاب‌اند."
          >
            <Select
              value={terms.incotermCode}
              disabled={disabled}
              onChange={(event) => onChange({ incotermCode: event.target.value })}
            >
              <option value="">بدون Incoterm</option>
              {lists.incoterms.map((incoterm) => {
                const allowed = lists.allowedIncoterms === null || lists.allowedIncoterms.has(incoterm.code);
                return (
                  <option key={incoterm.code} value={incoterm.code} disabled={!allowed}>
                    {incoterm.code} — {incoterm.nameFa}
                    {incoterm.seaOnly ? ' (فقط دریایی)' : ''}
                    {allowed ? '' : ' (مجاز نیست)'}
                  </option>
                );
              })}
            </Select>
          </FormField>
        </div>
      </FormSection>

      <FormSection
        title={proformaLabels.lines}
        description="هر کالا فقط یک بار می‌تواند در پیش‌فاکتور بیاید؛ بیشترین تعداد ردیف‌ها از سقف پروفایل جاری خوانده می‌شود."
      >
        <div className="space-y-3">
          {terms.lines.length === 0 ? (
            <p className="flex items-center gap-2 text-sm text-sub">
              <CircleAlert aria-hidden="true" className="text-warning" size={18} />
              هنوز کالایی اضافه نشده است.
            </p>
          ) : null}
          {terms.lines.map((line, index) => (
            <div key={index} className="rounded-xl border border-line bg-cool/40 p-3">
              <div className="mb-2 flex items-center justify-between gap-2">
                <bdi className="text-xs font-bold text-sub">{proformaLabels.lineNumber} {faNumber(index + 1)}</bdi>
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  disabled={disabled}
                  onClick={() => onChange({ lines: terms.lines.filter((_, lineIndex) => lineIndex !== index) })}
                >
                  <Trash2 aria-hidden="true" />
                  حذف ردیف
                </Button>
              </div>
              <div className="grid gap-3 md:grid-cols-4">
                <FormField
                  label={proformaLabels.product}
                  required
                  error={errors.lines ?? serverErrors[`lines[${index}].productId`] ?? serverErrors.lines}
                  hint={line.hsCode ? `کد تعرفه: ${line.hsCode}` : undefined}
                >
                  <SearchableCombobox
                    value={line.productId}
                    onChange={(value, option) => {
                      if (value === null) {
                        updateLine(index, { productId: '', productLabel: '', hsCode: null, unitCode: '' });
                        return;
                      }
                      const product = lists.products.find((item) => item.id === value) ?? null;
                      updateLine(index, {
                        productId: value,
                        productLabel: option?.label ?? '',
                        hsCode: product?.hsCode ?? null,
                        unitCode: product?.baseUnitCode ?? '',
                      });
                    }}
                    loadOptions={productSearch}
                    selectedOption={
                      line.productId === ''
                        ? null
                        : {
                            value: line.productId,
                            label: line.productLabel,
                            ...(line.hsCode === null ? {} : { code: line.hsCode }),
                          }
                    }
                    aria-label={`کالای ردیف ${index + 1}`}
                    placeholder="جست‌وجوی کالا…"
                    emptyText="کالایی با این عبارت پیدا نشد"
                    loadingText="در حال جست‌وجوی کالا…"
                    errorText="بارگذاری کالاهای این شرکت انجام نشد."
                    retryLabel="تلاش دوباره"
                    disabled={disabled}
                  />
                </FormField>
                <FormField label={proformaLabels.quantity} required error={errors.lines ?? serverErrors[`lines[${index}].quantity`] ?? serverErrors.lines}>
                  {decimalInput(line.quantity, (quantity) => updateLine(index, { quantity }), disabled, '۰')}
                </FormField>
                <FormField label={proformaLabels.unitPrice} required error={errors.lines ?? serverErrors[`lines[${index}].unitPrice`] ?? serverErrors.lines}>
                  {decimalInput(line.unitPrice, (unitPrice) => updateLine(index, { unitPrice }), disabled, '۰')}
                </FormField>
                <FormField label="واحد" hint="واحد پایهٔ کالای انتخاب‌شده" error={serverErrors[`lines[${index}].unitCode`]}>
                  <Input value={line.unitCode} dir="ltr" disabled />
                </FormField>
              </div>
            </div>
          ))}
        </div>
        <Button
          type="button"
          variant="outline"
          size="lg"
          className="mt-3"
          disabled={disabled}
          onClick={() => onChange({ lines: [...terms.lines, emptyLine()] })}
        >
          <Plus aria-hidden="true" />
          افزودن کالا
        </Button>
      </FormSection>

      <FormSection title={proformaLabels.finalAmount} description="مبلغ نهایی نسخه، به ارز انتخاب‌شده.">
        <FormField label={proformaLabels.finalAmount} required error={errors.finalAmount ?? serverErrors.finalAmount}>
          {decimalInput(terms.finalAmount, (finalAmount) => onChange({ finalAmount }), disabled, '۰')}
        </FormField>
      </FormSection>

      <FormSection
        title={proformaLabels.stages}
        description="برنامهٔ پرداخت: در هر مرحله یا درصد یا مبلغ وارد کنید. اگر همهٔ مراحل درصدی باشند، مجموع درصدها باید ۱۰۰ باشد؛ اگر همه مبلغی باشند، مجموع مبالغ باید مبلغ نهایی را کامل کند."
      >
        <div className="space-y-3">
          {terms.stages.length === 0 ? (
            <p className="flex items-center gap-2 text-sm text-sub">
              <CircleAlert aria-hidden="true" className="text-warning" size={18} />
              هنوز مرحله‌ای اضافه نشده است.
            </p>
          ) : null}
          {terms.stages.map((stage, index) => (
            <div key={index} className="grid gap-3 rounded-xl border border-line bg-cool/40 p-3 md:grid-cols-[1fr_1fr_1fr_auto] md:items-end">
              <FormField label={proformaLabels.method} required error={errors.stages ?? serverErrors.stages}>
                <Select
                  value={stage.methodCode}
                  disabled={disabled}
                  onChange={(event) => updateStage(index, { methodCode: event.target.value })}
                >
                  <option value="">انتخاب روش…</option>
                  {lists.paymentMethods.map((method) => (
                    <option key={method.code} value={method.code}>
                      {method.code} — {method.nameFa}
                    </option>
                  ))}
                </Select>
              </FormField>
              <FormField
                label={`${proformaLabels.percent} (۰ تا ۱۰۰)`}
                error={errors.stages ?? serverErrors.stages}
                hint="اگر درصد وارد شود، مبلغ محاسبه می‌شود."
              >
                {decimalInput(stage.percent, (percent) => updateStage(index, { percent, amount: '' }), disabled, '۰')}
              </FormField>
              <FormField label={proformaLabels.amount} error={errors.stages ?? serverErrors.stages} hint="اگر مبلغ وارد شود، درصد محاسبه نمی‌شود.">
                {decimalInput(stage.amount, (amount) => updateStage(index, { amount, percent: '' }), disabled, '۰')}
              </FormField>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                disabled={disabled}
                onClick={() => onChange({ stages: terms.stages.filter((_, stageIndex) => stageIndex !== index) })}
              >
                <Trash2 aria-hidden="true" />
                حذف مرحله
              </Button>
            </div>
          ))}
        </div>
        <Button
          type="button"
          variant="outline"
          size="lg"
          className="mt-3"
          disabled={disabled}
          onClick={() => onChange({ stages: [...terms.stages, emptyStage()] })}
        >
          <Plus aria-hidden="true" />
          افزودن مرحلهٔ پرداخت
        </Button>
      </FormSection>
    </>
  );
}
