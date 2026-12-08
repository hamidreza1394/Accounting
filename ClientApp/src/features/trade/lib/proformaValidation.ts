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

export function isPositiveDecimal(value: string): boolean {
  return decimalPattern.test(value.trim()) && Number(value) > 0;
}

function toNumber(value: string): number {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : 0;
}

/** The terms of one stored Revision as form state, so an edit starts from what is stored. */
export function termsFromRevision(revision: ProformaRevisionView): ProformaTermsDraft {
  return {
    validUntil: revision.validUntil,
    currencyCode: revision.currencyCode,
    incotermCode: revision.incotermCode ?? '',
    lines: revision.lines.map(
      (line: ProformaLineView): ProformaLineDraft => ({
        productId: '',
        productLabel: `${line.productName} (${line.tradeUnitCode})`,
        hsCode: line.hsCode,
        quantity: String(line.tradeQuantity),
        unitCode: line.tradeUnitCode,
        unitPrice: String(line.unitPrice),
      }),
    ),
    finalAmount: String(revision.finalAmount),
    stages: revision.stages.map(
      (stage: ProformaPaymentStageView): ProformaStageDraft => ({
        methodCode: stage.methodCode,
        percent: stage.percent === null ? '' : String(stage.percent),
        amount: stage.percent === null ? String(stage.amount) : '',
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
      if (!isPositiveDecimal(line.unitPrice)) {
        errors.lines = 'فیٔ هر ردیف باید عددی مثبت باشد.';
        break;
      }
    }
  }

  if (!isPositiveDecimal(draft.finalAmount)) errors.finalAmount = 'مبلغ نهایی الزامی و باید عددی مثبت باشد.';

  if (draft.stages.length === 0) {
    errors.stages = 'دست‌کم یک مرحلهٔ پرداخت الزامی است.';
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
        const percent = toNumber(stage.percent);
        if (!(percent > 0 && percent <= 100)) {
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
  finalAmount: number;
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
      quantity: toNumber(line.quantity),
      unitCode: line.unitCode,
      unitPrice: toNumber(line.unitPrice),
    })),
    finalAmount: toNumber(draft.finalAmount),
    stages: draft.stages.map((stage) => ({
      methodCode: stage.methodCode,
      percent: stage.percent.trim() === '' ? null : toNumber(stage.percent),
      amount: stage.amount.trim() === '' ? null : toNumber(stage.amount),
    })),
  };
}

export function buildCreateProformaBody(
  form: { importCaseId: string; proformaNumber: string; sellerPartyId: string },
  draft: ProformaTermsDraft,
): CreateProformaBody {
  return { ...form, ...buildProformaTerms(draft) };
}

export function buildUpdateProformaDraftBody(draft: ProformaTermsDraft, rowVersion: string): UpdateProformaDraftBody {
  return { ...buildProformaTerms(draft), rowVersion };
}
