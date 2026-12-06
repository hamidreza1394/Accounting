import { validateText } from './partyValidation';

// Client-side mirror of the server rules of `ImportCase` (case number <= 64 as a TradeDocumentNumber, every
// change reason <= 500 and mandatory after creation, the replacement evidence reference <= 200 and mandatory).
// The server stays authoritative; this only saves a round trip. Messages never echo the value.

export const importCaseLimits = { caseNumber: 64, reason: 500, evidenceReference: 200 } as const;

/** Persian labels shared by the create form and the item dialogs. */
export const importCaseLabels = {
  caseNumber: 'شمارهٔ پرونده',
  reason: 'دلیل تغییر',
  replacementReason: 'دلیل جایگزینی پرونده',
  evidenceReference: 'مدرک قابل ردیابی',
} as const;

export type ImportCaseFormState = {
  caseNumber: string;
  replacesAnotherCase: boolean;
  replacementReason: string;
  replacementEvidenceReference: string;
};

export const emptyImportCaseForm: ImportCaseFormState = {
  caseNumber: '',
  replacesAnotherCase: false,
  replacementReason: '',
  replacementEvidenceReference: '',
};

export type ImportCaseFormFieldKey = 'caseNumber' | 'replacementReason' | 'replacementEvidenceReference';
export type ImportCaseFormFieldErrors = Partial<Record<ImportCaseFormFieldKey, string>>;

/** `replacesImportCaseId` is chosen from a real case lookup; the form only validates the two texts. */
export function validateImportCaseForm(form: ImportCaseFormState): ImportCaseFormFieldErrors {
  const errors: ImportCaseFormFieldErrors = {};
  const caseNumber = validateText(form.caseNumber, importCaseLabels.caseNumber, importCaseLimits.caseNumber, true);
  if (caseNumber) errors.caseNumber = caseNumber;
  if (form.replacesAnotherCase) {
    const reason = validateText(form.replacementReason, importCaseLabels.replacementReason, importCaseLimits.reason, true);
    if (reason) errors.replacementReason = reason;
    const evidence = validateText(
      form.replacementEvidenceReference,
      importCaseLabels.evidenceReference,
      importCaseLimits.evidenceReference,
      true,
    );
    if (evidence) errors.replacementEvidenceReference = evidence;
  }
  return errors;
}

export type ItemReasonState = { reason: string };

/** The mandatory reason of every goods change (Add / Replace / Remove share one rule). */
export function validateItemReason(reason: string): string | undefined {
  return validateText(reason, importCaseLabels.reason, importCaseLimits.reason, true);
}

export type ImportCaseSubmitState = {
  caseNumber: string;
  productIds: readonly string[];
  replacesImportCaseId: string | null;
  replacementReason: string | null;
  replacementEvidenceReference: string | null;
};

/** The request body, built field by field and trimmed like the server does. Call it only after validation.
 * `replacesImportCaseId` comes from the form's own case lookup against the real list API (never typed in). */
export function buildImportCaseBody(
  form: ImportCaseFormState,
  productIds: readonly string[],
  replacesImportCaseId: string | null,
): ImportCaseSubmitState {
  return {
    caseNumber: form.caseNumber.trim(),
    productIds,
    replacesImportCaseId: form.replacesAnotherCase ? replacesImportCaseId : null,
    replacementReason: form.replacesAnotherCase ? form.replacementReason.trim() : null,
    replacementEvidenceReference: form.replacesAnotherCase ? form.replacementEvidenceReference.trim() : null,
  };
}
