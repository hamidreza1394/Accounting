import { formatPersianDate } from '@/lib/date';
import { fa } from '../storage/formModel';

export const taxKindTitle = (value: string, titles: readonly (readonly [string, string])[]) =>
  titles.find(([key]) => key === value)?.[1] ?? '—';
export const jalali = (iso: string) => (iso ? formatPersianDate(iso) : '—');
export const vatText = (rate: string) => (Number(rate) ? `${fa(rate.replace('.', '٫'))}٪` : 'معاف');
export const faCode = (code: string) => code.replace(/[0-9]/g, (digit) => '۰۱۲۳۴۵۶۷۸۹'[Number(digit)]!);

/** Today as an ISO calendar date of the browser. */
export function today(): string {
  const now = new Date();
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}
