import { createFlashStore } from './tradeFlash';

// The one-shot message from a Proforma form page to the detail page (see `tradeFlash.ts`).

export type ProformaFlashKind = 'created' | 'updated' | 'finalized' | 'revision-created' | 'validity-changed';

const store = createFlashStore<ProformaFlashKind>();

export const setProformaFlash = store.set;
export const peekProformaFlash = store.peek;
export const clearProformaFlash = store.clear;

export const proformaFlashText: Record<ProformaFlashKind, string> = {
  created: 'پیش‌فاکتور با نخستین نسخهٔ پیش‌نویس ثبت شد.',
  updated: 'نسخهٔ پیش‌نویس پیش‌فاکتور به‌روز شد.',
  finalized: 'نسخهٔ جاری نهایی شد و از این پس تغییرناپذیر است.',
  'revision-created': 'نسخهٔ جدید پیش‌فاکتور ثبت شد.',
  'validity-changed': 'تاریخ اعتبار پیش‌فاکتور با دلیل ثبت شد.',
};
