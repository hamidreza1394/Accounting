import type {
  CreateProformaBody,
  ProformaLineInput,
  ProformaLineView,
  ProformaPaymentStageInput,
  ProformaPaymentStageView,
  ProformaRevisionView,
  UpdateProformaDraftBody,
} from '../api/tradeTypes';

// Client-side mirror of the Proforma rules of `ProformaService.BuildTermsAsync` and `PaymentPlanCalculator`
// (S3-3). The server stays authoritative; this only saves a round trip and keeps the entered data in the form
// after a failure. Messages never echo the value.

export const proformaLimits = {
  proformaNumber: 64,
  reason: 500,
  productName: 200,
  hsCode: 16,
  maxLines: 12,
  maxStages: 12,
} as const;

/** One goods line in the form: the picked product plus its entered quantity and price. */
export type ProformaLineDraft = {
  productId: string;
  /** Code/name of the picked product, kept only to render the row before a save. */
  productLabel: string;
  hsCode: string | null;
  quantity: string;
  unitCode: string;
  unitPrice: string;
};

/** One payment stage in the form. `percent` empty means an amount stage (the server decides). */
export type ProformaStageDraft = {
  methodCode: string;
  percent: string;
  amount: string;
};

export type ProformaTermsDraft = {
  validUntil: string;
  currencyCode: string;
  /** Empty string means "no Incoterm on this Revision". */
  incotermCode: string;
  lines: ProformaLineDraft[];
  finalAmount: string;
  stages: ProformaStageDraft[];
};

export const emptyProformaTerms: ProformaTermsDraft = {
  validUntil: '',
  currencyCode: '',
  incotermCode: '',
  lines: [],
  finalAmount: '',
  stages: [],
};

export type ProformaTermsFieldKey =
  | 'validUntil'
  | 'currencyCode'
  | 'incotermCode'
  | 'lines'
  | 'finalAmount'
  | 'stages';

export type ProformaTermsErrors = Partial<Record<ProformaTermsFieldKey, string>>;

const decimalPattern = /^\d+(\.\d+)?$/;

/** The server column is decimal(28,10): more digits are refused here and there, never rounded. */
const maxIntegerDigits = 18;
const maxFractionDigits = 10;

/** The significant digits of a plain decimal, or `null` when the text is not one the column holds exactly. */
function decimalParts(value: string): { integer: string; fraction: string } | null {
  const text = value.trim();
  if (!decimalPattern.test(text)) return null;
  const [whole = '', decimals = ''] = text.split('.');
  const integer = whole.replace(/^0+/, '');
  const fraction = decimals.replace(/0+$/, '');
  return integer.length <= maxIntegerDigits && fraction.length <= maxFractionDigits ? { integer, fraction } : null;
}

export function isPositiveDecimal(value: string): boolean {
  const parts = decimalParts(value);
  return parts !== null && (parts.integer !== '' || parts.fraction !== '');
}

/** The server's quantity limit (`TradeUnitConversion`): at most 1,000,000,000 with at most six decimals. */
function isQuantity(value: string): boolean {
  const parts = decimalParts(value);
  if (parts === null || parts.fraction.length > 6) return false;
  return parts.integer.length < 10 || (parts.integer === '1000000000' && parts.fraction === '');
}

/** True for a positive percent of at most 100, compared digit by digit. */
function isPercent(value: string): boolean {
  const parts = decimalParts(value);
  if (parts === null || !isPositiveDecimal(value)) return false;
  return parts.integer.length < 3 || (parts.integer === '100' && parts.fraction === '');
}

/** The terms of one stored Revision as form state, so an edit starts from what is stored. */
export function termsFromRevision(revision: ProformaRevisionView): ProformaTermsDraft {
  return {
    validUntil: revision.validUntil,
    currencyCode: revision.currencyCode,
    incotermCode: revision.incotermCode ?? '',
    lines: revision.lines.map(
      (line: ProformaLineView): ProformaLineDraft => ({
        productId: line.productId,
        productLabel: `${line.productName} (${line.tradeUnitCode})`,
        hsCode: line.hsCode,
        quantity: line.tradeQuantity,
        unitCode: line.tradeUnitCode,
        unitPrice: line.unitPrice,
      }),
    ),
    finalAmount: revision.finalAmount,
    stages: revision.stages.map(
      (stage: ProformaPaymentStageView): ProformaStageDraft => ({
        methodCode: stage.methodCode,
        percent: stage.percent ?? '',
        amount: stage.percent === null ? stage.amount : '',
      }),
    ),
  };
}

/**
 * Client-side validation of the terms. `maxItems` is the per-Proforma item cap of the case's recorded
 * profile version; `null` hides the cap (the server still enforces it).
 */
export function validateProformaTerms(
  draft: ProformaTermsDraft,
  maxItems: number | null,
): ProformaTermsErrors {
  const errors: ProformaTermsErrors = {};
  if (draft.validUntil.trim() === '') errors.validUntil = 'تاریخ اعتبار الزامی است.';
  if (draft.currencyCode.trim() === '') errors.currencyCode = 'ارز الزامی است.';
  if (draft.lines.length === 0) {
    errors.lines = 'دست‌کم یک ردیف کالا الزامی است.';
  } else {
    if (maxItems !== null && draft.lines.length > maxItems) {
      errors.lines = `تعداد ردیف‌ها نمی‌تواند بیش از سقف مجاز (${maxItems}) باشد.`;
    }
    const productIds = new Set<string>();
    for (const line of draft.lines) {
      if (line.productId === '') {
        errors.lines = 'کالای همهٔ ردیف‌ها را انتخاب کنید.';
        break;
      }
      if (productIds.has(line.productId)) {
        errors.lines = 'هر کالا فقط یک بار می‌تواند در پیش‌فاکتور بیاید.';
        break;
      }
      productIds.add(line.productId);
      if (!isPositiveDecimal(line.quantity)) {
        errors.lines = 'مقدار هر ردیف باید عددی مثبت باشد.';
        break;
      }
      if (!isQuantity(line.quantity)) {
        errors.lines = 'مقدار هر ردیف حداکثر ۱٬۰۰۰٬۰۰۰٬۰۰۰ و با حداکثر ۶ رقم اعشار است.';
        break;
      }
      if (!isPositiveDecimal(line.unitPrice)) {
        errors.lines = 'فیٔ هر ردیف باید عددی مثبت باشد.';
        break;
      }
    }
  }

  if (!isPositiveDecimal(draft.finalAmount)) errors.finalAmount = 'مبلغ نهایی الزامی و باید عددی مثبت باشد.';

  if (draft.stages.length === 0) {
    errors.stages = 'دست‌کم یک مرحلهٔ پرداخت الزامی است.';
  } else if (draft.stages.length > proformaLimits.maxStages) {
    errors.stages = 'برنامهٔ پرداخت بیش از ۱۲ مرحله نمی‌پذیرد.';
  } else {
    for (const stage of draft.stages) {
      if (stage.methodCode === '') {
        errors.stages = 'روش پرداخت هر مرحله را انتخاب کنید.';
        break;
      }
      const hasPercent = stage.percent.trim() !== '';
      const hasAmount = stage.amount.trim() !== '';
      if (hasPercent === hasAmount) {
        errors.stages = 'هر مرحله باید یا درصد یا مبلغ داشته باشد، نه هر دو و نه هیچ‌کدام.';
        break;
      }
      if (hasPercent) {
        if (!isPercent(stage.percent)) {
          errors.stages = 'درصد هر مرحله باید بین ۰ و ۱۰۰ باشد.';
          break;
        }
      } else if (!isPositiveDecimal(stage.amount)) {
        errors.stages = 'مبلغ هر مرحله باید عددی مثبت باشد.';
        break;
      }
    }
  }

  return errors;
}

export type ProformaTermsBodyState = {
  validUntil: string;
  currencyCode: string;
  incotermCode: string | null;
  lines: readonly ProformaLineInput[];
  finalAmount: string;
  stages: readonly ProformaPaymentStageInput[];
};

/** The terms part of a write body, built field by field. Call it only after validation. */
export function buildProformaTerms(draft: ProformaTermsDraft): ProformaTermsBodyState {
  return {
    validUntil: draft.validUntil.trim(),
    currencyCode: draft.currencyCode.trim(),
    incotermCode: draft.incotermCode === '' ? null : draft.incotermCode.trim(),
    lines: draft.lines.map((line) => ({
      productId: line.productId,
      quantity: line.quantity.trim(),
      unitCode: line.unitCode,
      unitPrice: line.unitPrice.trim(),
    })),
    finalAmount: draft.finalAmount.trim(),
    stages: draft.stages.map((stage) => ({
      methodCode: stage.methodCode,
      percent: stage.percent.trim() === '' ? null : stage.percent.trim(),
      amount: stage.amount.trim() === '' ? null : stage.amount.trim(),
    })),
  };
}

export function buildCreateProformaBody(
  form: { importCaseId: string; proformaNumber: string; sellerPartyId: string },
  draft: ProformaTermsDraft,
): CreateProformaBody {
  return { ...form, ...buildProformaTerms(draft) };
}

export function buildUpdateProformaDraftBody(
  draft: ProformaTermsDraft,
  rowVersion: string,
  validityChangeReason?: string,
): UpdateProformaDraftBody {
  const reason = validityChangeReason?.trim();
  return { ...buildProformaTerms(draft), rowVersion, ...(reason ? { validityChangeReason: reason } : {}) };
}
