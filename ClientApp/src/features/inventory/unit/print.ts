import { statusLabel } from '../storage/api';
import { fa } from '../storage/formModel';
import { baseDoc, onlyColumns, type PrintProfile, type PrintStore } from '../../print/printModel';
import { loadUnit, loadUnitOptions, loadUnits, unitErrors, unitsRoute } from './api';

const signatures = ['امضای انباردار', 'تأیید مدیر'] as const;
const sections = { basic: 'مشخصات', notes: 'یادداشت‌ها' };
const columns = { code: 'کد', name: 'عنوان', dimension: 'بعد سنجش', shortName: 'عنوان اختصار', status: 'وضعیت' };

const standard = (title: string) =>
  baseDoc(
    title,
    [
      ['code', true, 1],
      ['name', true, 4],
      ['dimension', true, 2],
      ['shortName', true, 2],
      ['status', true, 2],
    ],
    Object.keys(sections),
    signatures,
  );

const standardStore = (): PrintStore => ({
  defaultId: 't1',
  logo: '',
  layouts: [
    { id: 't1', name: 'فهرست کامل (رسمی)', doc: standard('فهرست واحدهای سنجش') },
    { id: 't2', name: 'فهرست مختصر', doc: { ...onlyColumns(standard('فهرست مختصر واحدهای سنجش'), ['code', 'name']), theme: 'minimal', extras: [] } },
    { id: 'card', name: 'شناسنامهٔ واحد سنجش', doc: { ...standard('شناسنامهٔ واحد سنجش'), kind: 'card' } },
  ],
});

export const unitsPrint: PrintProfile = {
  kind: 'units',
  noun: 'واحد',
  listRoute: unitsRoute,
  columns,
  sections,
  sortOptions: [
    ['code', 'کد'],
    ['name', 'عنوان'],
    ['dimension', 'بعد سنجش'],
  ],
  groupOptions: [
    ['dimension', 'بعد سنجش'],
    ['status', 'وضعیت'],
  ],
  signatures,
  standardStore,
  async loadRecords(signal) {
    const data = await loadUnits(signal);
    const cells = data.items.map((item) => ({
      id: item.id,
      statusId: item.status,
      code: fa(item.code),
      name: item.name,
      dimension: item.dimensionTitle,
      shortName: item.shortName || '—',
      status: statusLabel[item.status],
    }));
    // The list names its period, so a print never accepts rows of another company's work context.
    return { cells, periodId: data.periodId };
  },
  async loadCard(id, signal) {
    const [detail, options] = await Promise.all([loadUnit(id, signal), loadUnitOptions(signal)]);
    return {
      code: String(detail.code),
      sections: {
        basic: [
          ['کد', fa(detail.code)],
          ['عنوان', detail.name],
          ['عنوان اختصار', detail.shortName || '—'],
          ['بعد سنجش', options.dimensions.find((item) => item.key === detail.dimension)?.title ?? '—'],
          ['وضعیت', statusLabel[detail.status]],
        ],
        notes: detail.notes.map((note): [string, string] => [`${note.title}:`, note.text]),
      },
    };
  },
  errors: unitErrors,
};
