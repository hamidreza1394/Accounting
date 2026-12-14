import { createFlashStore } from './tradeFlash';

// The one-shot message from an import case form page to the detail page (see `tradeFlash.ts`).

export type ImportCaseFlashKind = 'created' | 'replacement-created';

const store = createFlashStore<ImportCaseFlashKind>();

export const setImportCaseFlash = store.set;
export const peekImportCaseFlash = store.peek;
export const clearImportCaseFlash = store.clear;

export const importCaseFlashText: Record<ImportCaseFlashKind, string> = {
  created: 'پروندهٔ واردات با موفقیت ثبت شد.',
  'replacement-created': 'پروندهٔ جایگزین ثبت شد؛ پروندهٔ قبلی بدون تغییر ماند.',
};
