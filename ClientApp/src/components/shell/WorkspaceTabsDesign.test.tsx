import { describe, expect, it } from 'vitest';
import { tabFullName, tabMeta, tabNumber } from '@/lib/tabMeta';
import type { WorkspaceTab } from '@/lib/workspaceTabs';

const tab = (key: string, declaredTitle: string | null = null): WorkspaceTab => ({ key, path: key, title: 'کالا', declaredTitle, scrollY: 0 });

describe('open forms cards', () => {
  it('names the form, its mode and the record', () => {
    expect(tabMeta(tab('/inventory/goods/new')).mode).toBe('new');
    expect(tabMeta(tab('/inventory/goods')).form).toBe('فهرست کالا');
    expect(tabFullName(tab('/inventory/goods/7', 'کیف سفری'))).toBe('ویرایش کالا — کیف سفری');
    expect(tabMeta(tab('/admin/users', 'کاربران')).mode).toBeNull();
  });

  it('numbers cards of the same form and mode', () => {
    const tabs = [tab('/inventory/goods/1'), tab('/inventory/goods/2'), tab('/inventory/goods/new')];
    expect(tabs.map((entry) => tabNumber(tabs, entry))).toEqual([1, 2, 0]);
  });
});
