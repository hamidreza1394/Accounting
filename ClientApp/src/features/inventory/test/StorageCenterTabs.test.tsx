import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { SelectedContext, Session } from '@/api/types';
import { AppShell } from '@/components/AppShell';
import { resetFormsForTests } from '@/lib/formGuard';
import type { AccessSnapshot } from '@/lib/permissions';
import { useParams } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { EditGrid } from '../storage/EditGrid';
import { StorageCenterForm } from '../storage/StorageCenterForm';

const session: Session = { username: 'hamid', fullName: 'حمید رضایی', accountKind: 'User', isAdministrator: false };
const access: AccessSnapshot = { status: 'ready', isInstallationAdministrator: true, companyId: 'company-1', companyCodes: [] };
const context: SelectedContext = {
  company: { id: 'company-1', name: 'شرکت نمونه', nationalId: null, roleName: 'مدیر سیستم' },
  fiscalPeriod: { id: 'p1', title: '۱۴۰۵', startDate: '2026-03-21', endDate: '2027-03-20', status: 'Open', isSelectable: true, accessMode: 'readWrite' },
};
const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };
const routes = [
  { path: '/', element: () => <h1>داشبورد</h1>, title: 'داشبورد' },
  { path: '/inventory/storage-centers/new', element: () => <StorageCenterForm centerId={null} {...rights} />, title: 'مرکز نگهداری جدید' },
  { path: '/inventory/storage-centers/:centerId', element: () => <StorageCenterForm centerId={useParams()['centerId'] ?? ''} {...rights} />, title: 'مرکز نگهداری' },
] as const;

const saved = {
  periodId: 'p1', allowsWrites: true, id: 'c1', rowVersion: 'v1', code: '01', codeLocked: false, name: 'مرکز تهران', status: 'active', statusReason: '',
  regionId: 'r1', keeperName: '', phone: '021-88123456', postalCode: '', address: 'نشانی', tafsiliCode: '', tafsiliTitle: '', warehouseIds: [], docks: [],
  tafsiliSecondTitle: '', tafsiliClassification: '', tafsiliParentCode: '', tafsiliCurrency: '', usedWarehouseIds: [], dockPairs: [], notes: [], messages: [], attachments: [],
  createdAtUtc: '2026-12-01T08:00:00Z', updatedAtUtc: '2026-12-01T08:00:00Z',
};
const api = () =>
  stubApi({
    ...antiforgeryRoute,
    'GET /api/v1/inventory/storage-centers/options': {
      status: 200,
      body: { periodId: 'p1', allowsWrites: true, codeLength: 2, codeLengthLocked: false, nextCode: '01', warehouseCodeLength: 2, nextWarehouseCode: '01',
        regions: [{ id: 'r1', parentId: null, name: 'تهران', type: 'province', code: '', secondName: '', abbreviation: '', phonePrefix: '', assetCode: '', rowVersion: 'v1' }], warehouses: [], centers: [] },
    },
    'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: saved },
    'POST /api/v1/inventory/storage-centers': { status: 200, body: saved },
  });

const tabbar = () => screen.getByRole('navigation', { name: 'تب‌های کاری باز' });
const tabNames = () =>
  within(tabbar())
    .getAllByRole('button')
    .filter((button) => button.className.includes('faranou-tab-button'))
    .map((button) => button.textContent?.trim());

async function fillAndPress(button: string) {
  window.history.pushState(null, '', '/app/inventory/storage-centers/new');
  render(
    <AppShell session={session} context={context} access={access} routes={routes} workspaceTabs onChangeContext={vi.fn()} onLogout={vi.fn()}>
      <main />
    </AppShell>,
  );
  const user = userEvent.setup();
  await user.type(await screen.findByRole('textbox', { name: 'نام' }), 'مرکز تهران');
  await user.click(screen.getByRole('combobox', { name: 'بخش' }));
    await user.click(screen.getByRole('option', { name: 'تهران' }));
  await user.type(screen.getByRole('textbox', { name: 'تلفن' }), '021-88123456');
  await user.type(screen.getByRole('textbox', { name: 'آدرس' }), 'نشانی');
  await user.click(screen.getByRole('button', { name: button }));
}

afterEach(() => {
  cleanup();
  window.history.pushState(null, '', '/app/');
  resetFormsForTests();
  vi.unstubAllGlobals();
});

/** Lists inside a record are read only until «ویرایش» opens the section on screen. */
async function unlock() {
  const button = screen.queryByRole('button', { name: 'ویرایش این بخش', pressed: false });
  if (button) await userEvent.click(button);
}

describe('storage center tabs', () => {
  it('moves a created center to its own tab and closes the new-record tab', async () => {
    api();
    await fillAndPress('ذخیره');

    await waitFor(() => expect(tabNames()).toHaveLength(1));
    expect(window.location.pathname).toBe('/app/inventory/storage-centers/c1');
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('closes the tab after save and close without asking about unsaved changes', async () => {
    api();
    await fillAndPress('ذخیره و بستن');

    await waitFor(() => expect(window.location.pathname).toBe('/app/'));
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('keeps one empty form after save and new', async () => {
    api();
    await fillAndPress('ذخیره و جدید');

    expect(await screen.findByText('ذخیره شد.')).toBeTruthy();
    expect((screen.getByRole('textbox', { name: 'نام' }) as HTMLInputElement).value).toBe('');
    expect(window.location.pathname).toBe('/app/inventory/storage-centers/new');
  });

  it('opens the delete question on the record tab and keeps the address clean', async () => {
    api();
    window.history.pushState(null, '', '/app/inventory/storage-centers/c1?delete');
    render(
      <AppShell session={session} context={context} access={access} routes={routes} workspaceTabs onChangeContext={vi.fn()} onLogout={vi.fn()}>
        <main />
      </AppShell>,
    );

    expect(await screen.findByRole('alertdialog', { name: /حذف مرکز/ })).toBeTruthy();
    await waitFor(() => expect(window.location.search).toBe(''));
  });

  it('does not close a tab while a list row is incomplete', async () => {
    api();
    window.history.pushState(null, '', '/app/inventory/storage-centers/c1');
    render(
      <AppShell session={session} context={context} access={access} routes={routes} workspaceTabs onChangeContext={vi.fn()} onLogout={vi.fn()}>
        <main />
      </AppShell>,
    );
    const user = userEvent.setup();
    await screen.findByRole('button', { name: 'ویرایش این بخش' });
    await unlock();
    await user.click(await screen.findByRole('button', { name: /^افزودن جایگاه/ }));
    const close = () => user.click(tabbar().querySelector<HTMLElement>('.faranou-tab-close')!);
    await close();

    const dialog = screen.getByRole('dialog', { name: 'خطا' });
    expect(within(dialog).getByText(/اطلاعات لیست کامل نمی\u200cباشند/)).toBeTruthy();
    await user.click(within(dialog).getByRole('button', { name: 'قبول' }));
    expect(tabNames()).toHaveLength(1);

    await user.click(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' }));
    await close();
    await waitFor(() => expect(window.location.pathname).toBe('/app/'));
  });
});

describe('a grid in a form that cannot be changed', () => {
  it('shows the values as text and refuses to add or remove a row', async () => {
    type Row = { key: string; name: string };
    const rows: Row[] = [{ key: 'a', name: 'الف' }];
    const add = vi.fn();
    render(
      <EditGrid<Row>
        label="ردیف‌ها"
        noun="ردیف"
        empty="ردیفی نیست."
        rows={rows}
        onAdd={add}
        onRemove={() => undefined}
        readOnly
        columns={[
          {
            head: 'نام',
            width: '',
            view: (row) => row.name,
            edit: (row) => <input aria-label={`نام ${row.key}`} defaultValue={row.name} />,
          },
        ]}
      />,
    );
    const user = userEvent.setup();

    // Even the selected row keeps its text: no editor opens at all.
    await user.click(screen.getAllByRole('row')[1]!);
    expect(screen.queryByLabelText('نام a')).toBeNull();
    expect(screen.getByRole('button', { name: /^افزودن ردیف/ })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' })).toHaveAttribute('aria-disabled', 'true');
    await user.click(screen.getByRole('button', { name: /^افزودن ردیف/ }));
    expect(add).not.toHaveBeenCalled();
  });

  it('does not remove a row selected before the form became read-only', async () => {
    const remove = vi.fn();
    const grid = (readOnly: boolean) => (
      <EditGrid<{ name: string }>
        label="ردیف‌ها"
        noun="ردیف"
        empty="ردیفی نیست."
        rows={[{ name: 'الف' }]}
        onAdd={() => undefined}
        onRemove={remove}
        readOnly={readOnly}
        columns={[{ head: 'نام', width: '', view: (row) => row.name }]}
      />
    );
    const { rerender } = render(grid(false));
    const user = userEvent.setup();
    await user.click(screen.getAllByRole('row')[1]!);
    rerender(grid(true));

    await user.click(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' }));

    expect(remove).not.toHaveBeenCalled();
  });
});
