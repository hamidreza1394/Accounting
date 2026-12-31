import { tabKeyPathname } from './tabContext';
import { tabLabel, type WorkspaceTab } from './workspaceTabs';

/** What a tab card says: the form it is, and whether it introduces, edits or only shows. */
export type TabMode = 'new' | 'edit' | 'view';
export type TabMeta = { form: string; mode: TabMode | null; name: string };
export const tabModeLabels: Record<TabMode, string> = { new: 'معرفی', edit: 'ویرایش', view: 'نمایش' };

const inventoryForms: Record<string, string> = {
  goods: 'کالا', attributes: 'ویژگی کالا', units: 'واحد سنجش', warehouses: 'انبار', 'storage-centers': 'مرکز نگهداری', 'tax-ids': 'شناسه مالیاتی',
};
const listNames: Record<string, string> = {
  goods: 'فهرست کالا', attributes: 'فهرست ویژگی', units: 'فهرست واحدها', warehouses: 'فهرست انبارها', 'storage-centers': 'فهرست مراکز', 'tax-ids': 'فهرست شناسه مالیاتی',
};
const pages: Record<string, [string, TabMode]> = {
  'goods/tree': ['تعریف درختی کالا', 'new'], 'goods/import': ['دریافت کالا از Excel', 'new'], 'attributes/tree': ['درخت ویژگی‌ها', 'view'],
  settings: ['تنظیمات کدینگ', 'edit'], regions: ['بخش‌های انبار', 'edit'],
};

/** Inventory pages have short form names and a mode; other pages keep their own title. */
export function tabMeta(tab: WorkspaceTab): TabMeta {
  const name = tabLabel(tab);
  const [area, entity = '', record, extra] = tabKeyPathname(tab.key).split('/').filter(Boolean);
  if (area !== 'inventory' || extra) return { form: name, mode: null, name };
  const page = pages[record ? `${entity}/${record}` : entity];
  if (page) return { form: page[0], mode: page[1], name };
  const form = inventoryForms[entity];
  if (!form || record === 'print') return { form: name, mode: null, name };
  if (!record) return { form: listNames[entity]!, mode: 'view', name };
  return { form, mode: record === 'new' ? 'new' : 'edit', name };
}

/** The number that tells apart cards of the same form and mode; 0 when it is the only one. */
export function tabNumber(tabs: readonly WorkspaceTab[], tab: WorkspaceTab): number {
  const own = tabMeta(tab);
  if (own.mode === null) return 0;
  const same = tabs.filter((other) => {
    const meta = tabMeta(other);
    return meta.form === own.form && meta.mode === own.mode;
  });
  return same.length > 1 ? same.findIndex((other) => other.key === tab.key) + 1 : 0;
}

/** "mode — record", for tooltips and the list of open tabs. */
export function tabFullName(tab: WorkspaceTab): string {
  const meta = tabMeta(tab);
  return meta.mode === null ? meta.name : `${tabModeLabels[meta.mode]} ${meta.form} — ${meta.name}`;
}
