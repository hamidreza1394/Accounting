import { act, cleanup, fireEvent, render, renderHook, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { TabList } from '../storage/formParts';
import { requestFormTab, useFormTab } from '../warehouse/formTab';
import { parseCodeRows } from '../warehouse/BulkAddDialog';
import { WarehouseForm } from '../warehouse/WarehouseForm';
import { WarehousesPage } from '../warehouse/WarehousesPage';

const row = (id: string, code: string, name: string) => ({
  id, code, name, status: 'active', statusReason: '', type: 'raw', typeTitle: 'مواد اولیه', storageCenterId: null,
  centerName: '', itemCount: 0, externalCode: '', gln: '', startDate: null, updatedAtUtc: '2026-12-01T08:00:00Z', rowVersion: 'v1',
});
const list = { periodId: 'p1', allowsWrites: true, items: [row('w1', '01', 'انبار مواد'), row('w2', '02', 'انبار قطعات')] };
const options = {
  periodId: 'p1', allowsWrites: true, codeLength: 2, nextCode: '03', centers: [],
  types: [{ key: 'raw', title: 'مواد اولیه' }], canChooseProducts: true,
};
const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };
const inRouter = (node: React.ReactNode) => render(<RouterProvider routes={[]}>{node}</RouterProvider>);
const press = (code: string, keys: { ctrlKey?: boolean; altKey?: boolean }) => fireEvent.keyDown(window, { code, ...keys });

afterEach(() => {
  cleanup();
  resetFormsForTests();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('WarehousesPage', () => {
  const page = async () => {
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/warehouses': { status: 200, body: list },
      'GET /api/v1/inventory/warehouses/options': { status: 200, body: options },
    });
    inRouter(<WarehousesPage {...rights} />);
    await screen.findByRole('table');
  };

  it('shows each command with its key in the tooltip', async () => {
    await page();

    expect(screen.getByRole('button', { name: 'خروجی Excel' }).getAttribute('title')).toBe('خروجی Excel (Alt+X)');
    expect(screen.getByRole('button', { name: 'جدید' }).getAttribute('title')).toBe('جدید (Alt+N)');
  });

  it('runs the toolbar by keyboard and deletes only a selected row', async () => {
    await page();

    press('KeyD', { ctrlKey: true });
    expect(screen.queryByRole('alertdialog')).toBeNull();

    press('KeyA', { altKey: true });
    press('KeyD', { ctrlKey: true });
    expect(await screen.findByRole('alertdialog')).toBeTruthy();
  });

  it('moves to the search box by keyboard', async () => {
    await page();

    press('Slash', { altKey: true });

    expect(screen.getByLabelText('جستجوی سریع')).toHaveFocus();
  });
});

describe('WarehouseForm', () => {
  const api = () =>
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/warehouses/options': { status: 200, body: options },
      'POST /api/v1/inventory/warehouses': { status: 409, body: { detail: 'storage_duplicate_code' } },
    });

  it('runs «ذخیره» with Ctrl+S, also from a field and with a Persian layout', async () => {
    api();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);
    const name = await screen.findByLabelText(/^عنوان انبار/);
    await userEvent.type(name, 'انبار تازه');
    expect(screen.queryByRole('alert')).toBeNull();

    fireEvent.keyDown(name, { key: 'س', code: 'KeyS', ctrlKey: true });

    // The centre is still missing, so saving answers with the form's own message.
    expect((await screen.findByRole('alert')).textContent).toContain('مرکز');
  });

  it('switches tabs with Alt and a number', async () => {
    api();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);
    await screen.findByLabelText(/^عنوان انبار/);

    press('Digit2', { altKey: true });

    expect(screen.getByRole('tab', { selected: true }).getAttribute('title')).toContain('Alt+2');
  });
});

describe('a tab asked for from the list', () => {
  it('reaches the open form of that warehouse only, and a form opened afterwards', () => {
    const open = renderHook(() => useFormTab('w1'));

    act(() => requestFormTab('w2', 'audit'));
    expect(open.result.current[0]).toBe('main');
    expect(renderHook(() => useFormTab('w2')).result.current[0]).toBe('audit');

    act(() => requestFormTab('w1', 'items'));
    expect(open.result.current[0]).toBe('items');
  });
});

describe('tabs inside a modal', () => {
  it('advertise no shortcut, because none runs while a dialog is open', () => {
    render(<TabList label="روش" items={[{ id: 'a', label: 'الف' }]} value="a" onSelect={() => undefined} noShortcuts />);
    expect(screen.getByRole('tab').getAttribute('title')).toBeNull();
    expect(screen.getByRole('tab').getAttribute('data-shortcut')).toBeNull();
  });
});

describe('parseCodeRows', () => {
  it('reads one code and place per line', () => {
    expect(parseCodeRows('1001\n1002\tقفسه الف')).toHaveLength(2);
  });
});
