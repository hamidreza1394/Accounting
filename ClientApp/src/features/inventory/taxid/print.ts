import { statusLabel } from '../storage/api';
import { baseDoc, onlyColumns, type PrintProfile, type PrintStore } from '../../print/printModel';
import { loadTaxId, loadTaxIds, taxIdErrors, taxIdsRoute } from './api';
import { faCode, jalali, vatText } from './text';

const signatures = ['تهیه‌کننده', 'تأیید مدیر'] as const;
const sections = { basic: 'مشخصات' };
const columns = { code: 'شناسه', title: 'نام کالا و خدمات', kind: 'نوع', vat: 'ارزش افزوده', made: 'تاریخ ایجاد', start: 'تاریخ اجرا', end: 'تاریخ انقضا' };

const standard = (title: string) =>
  baseDoc(
    title,
    [
      ['code', true, 3],
      ['title', true, 5],
      ['kind', true, 2],
      ['vat', true, 2],
      ['made', true, 2],
      ['start', true, 2],
      ['end', true, 2],
    ],
    Object.keys(sections),
    signatures,
  );

const standardStore = (): PrintStore => ({
  defaultId: 't1',
  logo: '',
  layouts: [
    { id: 't1', name: 'فهرست کامل (رسمی)', doc: standard('فهرست شناسه‌های مالیاتی') },
    { id: 't2', name: 'فهرست مختصر', doc: { ...onlyColumns(standard('فهرست مختصر شناسه‌های مالیاتی'), ['code', 'title', 'vat']), theme: 'minimal', extras: [] } },
    { id: 'card', name: 'شناسنامهٔ شناسه مالیاتی', doc: { ...standard('شناسنامهٔ شناسه مالیاتی'), kind: 'card' } },
  ],
});

export const taxIdsPrint: PrintProfile = {
  kind: 'tax-ids',
  noun: 'شناسه',
  listRoute: taxIdsRoute,
  columns,
  sections,
  sortOptions: [
    ['code', 'شناسه'],
    ['title', 'نام کالا و خدمات'],
    ['kind', 'نوع'],
  ],
  groupOptions: [
    ['kind', 'نوع'],
    ['status', 'وضعیت'],
  ],
  signatures,
  standardStore,
  async loadRecords(signal) {
    const data = await loadTaxIds(signal);
    const cells = data.items.map((item) => ({
      id: item.id,
      statusId: item.status,
      code: faCode(item.code),
      // The designer sorts, searches and heads a row by «name».
      name: item.title,
      title: item.title,
      kind: item.kindTitle,
      vat: vatText(item.vatRate),
      made: jalali(item.issuedOn),
      start: jalali(item.effectiveOn),
      end: jalali(item.expiresOn),
      status: statusLabel[item.status],
    }));
    // The list names its period, so a print never accepts rows of another company's work context.
    return { cells, periodId: data.periodId };
  },
  async loadCard(id, signal) {
    const { item } = await loadTaxId(id, signal);
    return {
      code: item.code,
      sections: {
        basic: [
          ['شناسه', faCode(item.code)],
          ['نام کالا و خدمات', item.title],
          ['نوع', item.kindTitle],
          ['ارزش افزوده', vatText(item.vatRate)],
          ['تاریخ ایجاد', jalali(item.issuedOn)],
          ['تاریخ اجرا', jalali(item.effectiveOn)],
          ['تاریخ انقضا', jalali(item.expiresOn)],
          ['وضعیت', statusLabel[item.status]],
        ],
      },
    };
  },
  errors: taxIdErrors,
};
