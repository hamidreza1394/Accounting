import { fa } from './formModel';

/** Messages of the inventory record list, kept together until the app has a translation layer (UI-02). */
export const listText = {
  layoutSaveFailed: 'چیدمان ستون‌ها در سرور ذخیره نشد؛ فقط در این مرورگر ماند.',
  groupedExported: (count: number) => `${fa(count)} مورد با گروه‌بندی در فایل CSV (قابل بازکردن در Excel) ذخیره شد.`,
};
