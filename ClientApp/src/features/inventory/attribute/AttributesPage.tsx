import { useMemo, useRef } from 'react';
import { useOpenInNewTab } from '@/components/shell/WorkspaceTabs';
import { statusLabel } from '../storage/api';
import { fa } from '../storage/formModel';
import { Icon } from '../storage/icons';
import { Drawer } from '../storage/ListDrawers';
import type { ColumnSpec } from '../storage/listModel';
import { RecordList, type RecordListConfig, type RecordListProps } from '../storage/RecordList';
import { faCode } from '../taxid/text';
import { download } from '../warehouse/api';
import {
  attributeErrors,
  attributeExportUrl,
  attributesRoute,
  attributeTemplateUrl,
  changeValueStatus,
  deleteValue,
  importValues,
  loadAttributes,
  maxExportSelection,
  type Attribute,
  type AttributeData,
  type AttributeValue,
} from './api';
import { attributesPrint } from './print';
import { chain, children, depthCount, levelOf, pathTitle } from './tree';

export type AttributeRow = {
  id: string;
  source: { status: AttributeValue['status']; statusReason: string; rowVersion: string };
  code: string;
  name: string;
  status: string;
  attr: string;
  layer: string;
  latin: string;
  ext: string;
  path: string;
  kids: string;
  level: number;
  /** A value that items can carry: the last layer of its branch. */
  leaf: boolean;
  /** A group above the deepest level can take a child. */
  canHaveChild: boolean;
  attributeId: string;
};

const columns: ColumnSpec = {
  name: { label: 'عنوان', width: 2.2 },
  code: { label: 'کد', width: 1 },
  status: { label: 'وضعیت', width: 1.1 },
  attr: { label: 'ویژگی', width: 1.1 },
  layer: { label: 'لایه', width: 0.9 },
  latin: { label: 'انگلیسی', width: 1.1 },
  ext: { label: 'کد مرجع خارجی', width: 1.1 },
  path: { label: 'مسیر', width: 1.8 },
  kids: { label: 'زیرمجموعه', width: 0.8 },
};

export function attributeRows(data: AttributeData): AttributeRow[] {
  return data.attributes.flatMap((attribute: Attribute) =>
    attribute.values.map((value) => {
      const level = chain(attribute, value.id).length;
      const kids = children(attribute, value.id).length;
      return {
        id: value.id,
        // All values share one settings version, so a row is told apart by what it holds.
        source: { status: value.status, statusReason: '', rowVersion: JSON.stringify(value) },
        code: faCode(value.code),
        name: value.title,
        status: statusLabel[value.status],
        attr: attribute.title,
        layer: levelOf(attribute, level).title,
        latin: value.latinTitle || '—',
        ext: value.externalCode || '—',
        path: pathTitle(attribute, value.id),
        kids: value.isGroup ? fa(kids) : '—',
        level,
        leaf: !value.isGroup,
        canHaveChild: value.isGroup && level < depthCount(attribute),
        attributeId: attribute.id,
      };
    }),
  );
}

const maxLevelViews = 10;

/**
 * The list's configuration. `version` is the settings version of the rows on screen: every write sends it and
 * takes over the new one, so only changes made elsewhere are refused.
 */
function listConfig(version: { current: string | null }): RecordListConfig<AttributeRow> {
  return {
    route: attributesRoute,
    crumb: 'انبار ‹ اطلاعات پایه ‹ فهرست‌ها',
    noun: 'ویژگی',
    title: 'ویژگی کالا',
    label: 'ویژگی‌های کالا',
    loadingText: 'در حال دریافت ویژگی‌ها…',
    emptyText: 'هنوز مقداری تعریف نشده است. ویژگی‌ها و لایه‌ها در «تنظیمات کدینگ کالا و انبار» تعریف می‌شوند.',
    deleteNote: 'این کار برگشت ندارد. موردی که زیرمجموعه دارد حذف نمی‌شود.',
    columns,
    defaultHidden: ['ext'],
    defaultSort: { id: 'code', dir: 1 },
    filterFields: ['name', 'code', 'status', 'attr', 'layer', 'latin', 'ext', 'path'],
    defaultView: 'last',
    views: [
      ['last', 'لایهٔ آخر'],
      ['all', 'همهٔ لایه‌ها'],
      ...Array.from({ length: maxLevelViews }, (_, i) => [`l${i + 1}`, `لایهٔ ${fa(i + 1)}`] as const),
    ],
    inView: (row, view) => (view === 'last' ? row.leaf : view === 'all' ? true : row.level === Number(view.slice(1))),
    searchKeys: ['name', 'code', 'latin', 'ext', 'attr', 'path'],
    searchPlaceholder: 'جستجو در کد، عنوان یا مسیر',
    print: attributesPrint,
    layoutForm: 'attributes',
    quickReasons: { active: [], suspended: [], inactive: [] },
    noStatusReason: true,
    async load(signal) {
      const data = await loadAttributes(signal);
      version.current = data.rowVersion;
      return { periodId: data.periodId, allowsWrites: data.allowsWrites, rows: attributeRows(data) };
    },
    errors: attributeErrors,
    async changeStatus(id, periodId, _row, status) {
      version.current = (await changeValueStatus(id, periodId, version.current, status)).rowVersion;
    },
    async remove(id, periodId) {
      version.current = (await deleteValue(id, periodId, version.current)).rowVersion;
    },
    exportRows(rows, _visible, all) {
      if (rows.length === 0) return 'ردیفی برای خروجی نیست.';
      const everything = rows.length === all.length;
      if (!everything && rows.length > maxExportSelection) return `برای خروجی حداکثر ${fa(maxExportSelection)} مورد را انتخاب کنید یا همه را خروجی بگیرید.`;
      download(attributeExportUrl(everything ? [] : rows.map((row) => row.id)));
      return `خروجی Excel ${fa(rows.length)} مورد دریافت می‌شود.`;
    },
    async importFile(file, periodId) {
      await importValues(periodId, version.current, file);
      return 'ردیف‌های فایل Excel ثبت شدند.';
    },
    cardLine: (row) => `${row.attr}، ${row.layer}`,
    renderDetail: (row, onClose, onEdit) => (
      <Drawer label="نمای سریع" title={row.name} lead={<span className="tag">{row.code}</span>} onClose={onClose}>
        <dl className="facts">
          <dt>وضعیت</dt>
          <dd>{row.status}</dd>
          <dt>ویژگی</dt>
          <dd>{row.attr}</dd>
          <dt>لایه</dt>
          <dd>{row.layer}</dd>
          <dt>مسیر</dt>
          <dd>{row.path}</dd>
          <dt>انگلیسی</dt>
          <dd>{row.latin}</dd>
          <dt>کد مرجع خارجی</dt>
          <dd>{row.ext}</dd>
        </dl>
        <button type="button" className="btn pri" onClick={onEdit}>
          <Icon name="edit" size={15} />
          ویرایش
        </button>
      </Drawer>
    ),
  };
}

export type AttributesPageProps = Omit<RecordListProps, 'storageKey'> & { storageKey?: string };

export function AttributesPage({ storageKey = 'farano.attributes', ...props }: AttributesPageProps) {
  const canCreate = props.canCreate === true;
  const openInNewTab = useOpenInNewTab();
  const version = useRef<string | null>(null);
  const open = useRef(openInNewTab);
  open.current = openInNewTab;
  const config = useMemo<RecordListConfig<AttributeRow>>(
    () => ({
      ...listConfig(version),
      headerActions: (writes) => (
        <>
          <button type="button" className="btn" onClick={() => open.current(`${attributesRoute}/tree`)}>
            <Icon name="list" size={17} />
            نمای تمام درختی
          </button>
          {canCreate && writes ? (
            <button type="button" className="btn" onClick={() => download(attributeTemplateUrl())}>
              <Icon name="export" size={17} />
              فایل الگوی Excel
            </button>
          ) : null}
        </>
      ),
      rowActions: (row, writes) =>
        writes && canCreate && row.canHaveChild
          ? [{ label: 'زیرمجموعهٔ جدید', icon: 'list', run: () => open.current(`${attributesRoute}/new?attribute=${row.attributeId}&parent=${row.id}`) }]
          : [],
    }),
    [canCreate],
  );
  return <RecordList config={config} storageKey={storageKey} {...props} />;
}
