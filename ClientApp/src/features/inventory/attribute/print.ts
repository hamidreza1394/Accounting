import { statusLabel } from '../storage/api';
import { baseDoc, onlyColumns, type PrintProfile, type PrintStore } from '../../print/printModel';
import { faCode } from '../taxid/text';
import { attributeErrors, attributesRoute, loadAttributes } from './api';
import { chain, findValue, fullCode, levelOf, pathTitle } from './tree';

const signatures = ['تهیه‌کننده', 'تأیید مدیر'] as const;
const sections = { basic: 'مشخصات' };
const columns = { code: 'کد', title: 'عنوان فارسی', latin: 'عنوان انگلیسی', external: 'کد مرجع خارجی', attribute: 'ویژگی', layer: 'لایه', path: 'مسیر' };

const standard = (title: string) =>
  baseDoc(
    title,
    [
      ['code', true, 2],
      ['title', true, 4],
      ['latin', true, 3],
      ['external', false, 2],
      ['attribute', true, 2],
      ['layer', true, 2],
      ['path', true, 4],
    ],
    Object.keys(sections),
    signatures,
  );

const standardStore = (): PrintStore => ({
  defaultId: 't1',
  logo: '',
  layouts: [
    { id: 't1', name: 'فهرست ویژگی‌ها', doc: standard('فهرست ویژگی‌های کالا') },
    { id: 't2', name: 'فهرست مختصر', doc: { ...onlyColumns(standard('فهرست مختصر ویژگی‌ها'), ['code', 'title', 'attribute']), theme: 'minimal', extras: [] } },
    { id: 'card', name: 'شناسنامهٔ ویژگی', doc: { ...standard('شناسنامهٔ ویژگی'), kind: 'card' } },
  ],
});

export const attributesPrint: PrintProfile = {
  kind: 'attributes',
  noun: 'ویژگی',
  listRoute: attributesRoute,
  columns,
  sections,
  sortOptions: [
    ['code', 'کد'],
    ['title', 'عنوان فارسی'],
    ['attribute', 'ویژگی'],
  ],
  groupOptions: [
    ['attribute', 'ویژگی'],
    ['layer', 'لایه'],
    ['status', 'وضعیت'],
  ],
  signatures,
  standardStore,
  async loadRecords(signal) {
    const data = await loadAttributes(signal);
    const cells = data.attributes.flatMap((attribute) =>
      attribute.values.map((value) => ({
        id: value.id,
        statusId: value.status,
        code: faCode(value.code),
        // The designer sorts, searches and heads a row by «name».
        name: value.title,
        title: value.title,
        latin: value.latinTitle,
        external: value.externalCode,
        attribute: attribute.title,
        layer: levelOf(attribute, chain(attribute, value.id).length).title,
        path: pathTitle(attribute, value.id),
        status: statusLabel[value.status],
      })),
    );
    // The list names its period, so a print never accepts rows of another company's work context.
    return { cells, periodId: data.periodId };
  },
  async loadCard(id, signal) {
    const found = findValue((await loadAttributes(signal)).attributes, id);
    if (!found) throw new Error('attribute_value_missing');
    const { attribute, value } = found;
    return {
      code: value.code,
      sections: {
        basic: [
          ['ویژگی', attribute.title],
          ['مسیر', pathTitle(attribute, value.id)],
          ['کد', faCode(value.code)],
          ['کد کامل', faCode(fullCode(attribute, value.id))],
          ['عنوان فارسی', value.title],
          ['عنوان انگلیسی', value.latinTitle || '—'],
          ['کد مرجع خارجی', value.externalCode || '—'],
          ['وضعیت', statusLabel[value.status]],
          ['یادداشت', value.note || '—'],
        ],
      },
    };
  },
  errors: attributeErrors,
};
