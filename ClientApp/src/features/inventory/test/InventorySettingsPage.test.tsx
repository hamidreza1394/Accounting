import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AppShell } from '@/components/AppShell';
import { resetFormsForTests, workspaceStatus } from '@/lib/formGuard';
import { duplicated } from '../model';
import { InventorySettingsPage } from '../pages/InventorySettingsPage';

const body = (overrides: Record<string, unknown> = {}) => ({
  settings: {
    separator: '-',
    autoCode: true,
    itemSerial: { enabled: true, kind: 'numeric', length: 4 },
    warehouseCodeLength: 2,
    storageCenterCodeLength: 3,
    rules: { allowManualCode: false, uniqueName: true, uniqueLatinName: false, allowRenameWithTransactions: true, lastLayerOnly: true },
    layers: [{ id: 'l1', title: 'گروه اصلی', kind: 'numeric', length: 2 }],
    attributes: [
      { id: 'a1', title: 'مدل', kind: 'numeric', length: 4, isTree: true, values: [], levels: [{ id: 't1', title: 'برند', kind: 'numeric', length: 1 }] },
    ],
  },
  saved: true,
  rowVersion: 'AAAAAAAAB9E=',
  copiedFromPeriodTitle: null,
  copiedFromRowVersion: null,
  locked: false,
  lockedAttributeIds: [],
  allowsWrites: true,
  periodTitle: '۱۴۰۵',
  periodId: 'p1',
  ...overrides,
});

const json = (value: unknown, status = 200) =>
  new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } });
const token = () => json({ headerName: 'X-CSRF', requestToken: 'token' });

function serve(get: unknown, put: () => Response | Promise<Response> = () => json(get)) {
  const calls: RequestInit[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init: RequestInit) => {
      if (url.endsWith('/antiforgery/token')) return token();
      if (init.method === 'PUT' || init.method === 'POST') {
        calls.push(init);
        return put();
      }
      return json(get);
    }),
  );
  return calls;
}

const page = ({ canCreate = true, canEdit = true } = {}) =>
  render(<InventorySettingsPage periodId="p1" companyName="شرکت نمونه" canCreate={canCreate} canEdit={canEdit} onUnauthenticated={() => true} />);
const save = () => screen.getAllByRole('button', { name: 'ذخیره تغییرات' })[0] as HTMLButtonElement;
const title = () => screen.findByRole('textbox', { name: 'عنوان لایه ۱' });

afterEach(() => {
  cleanup();
  resetFormsForTests();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('InventorySettingsPage', () => {
  it('saves an edited title with the row version and the anti-forgery header', async () => {
    const calls = serve(body());
    const user = userEvent.setup();
    page();

    const input = await title();
    expect(save().disabled).toBe(true);
    await user.type(input, ' کالا');
    await user.click(save());

    expect(await screen.findByText('تنظیمات ذخیره شد.')).toBeTruthy();
    expect(calls[0]?.method).toBe('PUT');
    const sent = JSON.parse(String(calls[0]?.body));
    expect(sent.rowVersion).toBe('AAAAAAAAB9E=');
    expect(sent.periodId).toBe('p1');
    expect(sent.settings.layers[0]).toEqual({ id: 'l1', title: 'گروه اصلی کالا', kind: 'numeric', length: 2 });
    expect(new Headers(calls[0]?.headers).get('X-CSRF')).toBe('token');
  });

  it('does not send an empty title and names the row', async () => {
    const calls = serve(body());
    const user = userEvent.setup();
    page();

    await user.clear(await title());
    await user.click(save());

    expect(screen.getByRole('alert').textContent).toContain('عنوان لایه کدینگ ۱ خالی است.');
    expect(calls).toHaveLength(0);
  });

  it.each([
    [() => json({ title: 'x', detail: 'inventory_concurrency_conflict' }, 409), 'کاربر دیگری تنظیمات را تغییر داده است'],
    [() => json({ title: 'ویژگی «رنگ» قفل است', detail: 'inventory_attribute_locked' }, 409), 'ویژگی «رنگ» قفل است'],
    [() => json({}, 500), 'خطای سرور رخ داد'],
    [() => Promise.reject(new TypeError('Failed to fetch')), 'ارتباط قطع شد و نتیجه ذخیره مشخص نیست'],
    [() => json({ title: 'اول', detail: 'inventory_settings_invalid', errors: { settings: ['پیام سرور'] } }, 400), 'پیام سرور'],
  ])('explains a failed save in Persian (%#)', async (put, message) => {
    serve(body(), put);
    const user = userEvent.setup();
    page();

    await user.type(await title(), 'ی');
    await user.click(save());

    expect((await screen.findByRole('alert')).textContent).toContain(message);
  });

  it('reports being offline without sending', async () => {
    const calls = serve(body());
    const user = userEvent.setup();
    page();
    await user.type(await title(), 'ی');
    vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);

    await user.click(save());

    expect(screen.getByRole('alert').textContent).toContain('اینترنت شما قطع است؛ درخواست ارسال نشد.');
    expect(calls).toHaveLength(0);
  });

  it('limits tree levels to the attribute code length and restores them on cancel', async () => {
    serve(body());
    const user = userEvent.setup();
    page();
    await title();

    await user.click(screen.getByRole('button', { name: 'ویرایش ساختار' }));
    const dialog = within(screen.getByRole('dialog'));
    await user.click(dialog.getByRole('button', { name: '+ افزودن لایه' }));
    await user.click(dialog.getByRole('button', { name: 'افزایش طول کد لایه درختی ۲' }));
    // 1 + 3 = 4, the attribute code length: nothing more fits.
    expect((dialog.getByRole('button', { name: /طول کد ویژگی پر شده است/ }) as HTMLButtonElement).disabled).toBe(true);
    expect((dialog.getByRole('button', { name: 'افزایش طول کد لایه درختی ۱' }) as HTMLButtonElement).disabled).toBe(true);
    expect((dialog.getByRole('button', { name: 'تأیید' }) as HTMLButtonElement).disabled).toBe(true); // empty title

    await user.click(dialog.getByRole('button', { name: 'انصراف' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(save().disabled).toBe(true);
  });

  it('freezes only the coding layers once items exist and keeps titles editable', async () => {
    serve(body({ locked: true }));
    page();

    expect((await title()).hasAttribute('readonly')).toBe(false);
    expect((screen.getByRole('button', { name: 'افزایش طول کد لایه ۱' }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: '+ افزودن لایه' }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'افزایش طول کد ویژگی ۱' }) as HTMLButtonElement).disabled).toBe(false);
  });

  it('freezes an attribute that an item variant uses and nothing else', async () => {
    serve(body({ lockedAttributeIds: ['a1'] }));
    page();
    await title();

    expect((screen.getByRole('button', { name: 'افزایش طول کد ویژگی ۱' }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'حذف ویژگی ۱' }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'افزایش طول کد لایه ۱' }) as HTMLButtonElement).disabled).toBe(false);
  });

  it('creates with POST, and needs the create permission for the first save only', async () => {
    const calls = serve(body({ saved: false, rowVersion: null }));
    const user = userEvent.setup();
    page({ canEdit: false });
    await title();
    await user.click(save());
    expect(calls[0]?.method).toBe('POST');
    cleanup();
    resetFormsForTests();

    page({ canCreate: false });
    await title();
    expect(screen.getByText('شما اجازه ایجاد تنظیمات انبار را ندارید.')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'ذخیره تغییرات' })).toBeNull();
  });

  it('is read-only in a closed period', async () => {
    serve(body({ allowsWrites: false }));
    page();

    expect((await title()).hasAttribute('readonly')).toBe(true);
    expect(screen.queryByRole('button', { name: 'ذخیره تغییرات' })).toBeNull();
    expect(screen.getByText('تنظیمات دوره مالی بسته فقط قابل مشاهده است.')).toBeTruthy();
  });

  it('says which previous period an unsaved period was filled from', async () => {
    serve(body({ saved: false, rowVersion: null, copiedFromPeriodTitle: '۱۴۰۴' }));
    page();
    await title();

    expect(screen.getByText(/تنظیمات دوره «۱۴۰۴» نمایش داده شده است/)).toBeTruthy();
    expect(save().disabled).toBe(false);
  });

  it('sends back the version of the copied settings and keeps guarding a failed first save', async () => {
    const calls = serve(body({ saved: false, rowVersion: null, copiedFromPeriodTitle: '۱۴۰۴', copiedFromRowVersion: 'AAAAAAAAB8M=' }), () => {
      throw new TypeError('Failed to fetch');
    });
    const user = userEvent.setup();
    page();
    await title();
    await user.click(save());
    expect(await screen.findByRole('alert')).toBeTruthy();
    expect(JSON.parse(String(calls[0]?.body)).copiedFromRowVersion).toBe('AAAAAAAAB8M=');
    expect(workspaceStatus()).toBe('error');
    // Pressing the kind that is already chosen changes nothing and must not clear the unknown outcome.
    await user.click(screen.getAllByRole('button', { name: 'عددی' })[0] as HTMLElement);
    expect(workspaceStatus()).toBe('error');
  });

  it('moves the focus to the other stepper button when a bound is reached', async () => {
    serve(body());
    const user = userEvent.setup();
    page();
    await title();
    const group = screen.getAllByRole('group').find((item) => item.className === 'step') as HTMLElement;
    const [less, more] = [...group.querySelectorAll('button')] as [HTMLButtonElement, HTMLButtonElement];
    while (!less.disabled) await user.click(less);
    expect(document.activeElement).toBe(more);
  });

  it('shows nothing when the server answers for another fiscal period than the page header', async () => {
    serve(body({ periodId: 'other' }));
    page();
    expect(await screen.findByText(/شرکت یا دوره مالی فعال تغییر کرده است/)).toBeTruthy();
    expect(screen.queryByRole('textbox')).toBeNull();
  });

  it('takes its dialog down while another workspace tab is active and brings it back with the draft', async () => {
    serve(body());
    const user = userEvent.setup();
    window.history.pushState(null, '', '/app/');
    const Settings = () => <InventorySettingsPage periodId="p1" companyName="شرکت نمونه" canCreate canEdit onUnauthenticated={() => true} />;
    const routes = [
      { path: '/', element: () => <a href="/app/inventory/settings">رفتن به تنظیمات</a>, title: 'داشبورد' },
      { path: '/inventory/settings', element: Settings, title: 'تنظیمات' },
    ];
    render(
      <AppShell
        session={{ username: 'u', fullName: 'کاربر', accountKind: 'User', isAdministrator: false }}
        context={{
          company: { id: 'c1', name: 'شرکت نمونه', nationalId: null, roleName: 'مدیر' },
          fiscalPeriod: { id: 'p1', title: '۱۴۰۵', startDate: '2026-03-21', endDate: '2027-03-20', status: 'Open', isSelectable: true, accessMode: 'readWrite' },
        }}
        access={{ status: 'ready', isInstallationAdministrator: true, companyId: 'c1', companyCodes: [] }}
        routes={routes} workspaceTabs onChangeContext={vi.fn()} onLogout={vi.fn().mockResolvedValue(undefined)}>
        <main />
      </AppShell>,
    );
    window.history.pushState(null, '', '/app/inventory/settings');
    window.dispatchEvent(new PopStateEvent('popstate'));
    await user.click(await screen.findByRole('button', { name: 'ویرایش ساختار' }));
    const level = await screen.findByRole('textbox', { name: 'عنوان لایه درختی ۱' });
    await user.type(level, ' تازه');

    window.history.back();
    window.dispatchEvent(new PopStateEvent('popstate'));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());

    window.history.forward();
    window.dispatchEvent(new PopStateEvent('popstate'));
    expect(await screen.findByRole('textbox', { name: 'عنوان لایه درختی ۱' })).toHaveProperty('value', 'برند تازه');
    // The focus moves in an effect, which may run just after the dialog is drawn.
    await waitFor(() => expect(screen.getByRole('dialog').contains(document.activeElement)).toBe(true));
  });

  it('compares titles like the server: ß and SS are different, letter case is not', () => {
    expect(duplicated(['Straße', 'STRASSE'], 'Straße')).toBe(false);
    expect(duplicated(['Color', 'COLOR'], 'Color')).toBe(true);
    expect(duplicated(['كالا', 'کالا'], 'کالا')).toBe(true);
  });
});
