import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AppRouteDataContext, type AppRouteData } from '@/components/AppRoutes';
import { AppShell } from '@/components/AppShell';
import type { AccessSnapshot } from '@/lib/permissions';
import type { SelectedContext, Session } from '@/api/types';
import { resetFormsForTests } from '@/lib/formGuard';
import { useNavigate } from '@/lib/router';
import { standardDoc, type PrintProfile } from '../printModel';
import { centersPrint } from '../../inventory/storage/centersPrint';
import { RouterProvider } from '@/lib/router';
import { PrintDialog } from '../PrintDialog';

const profile: PrintProfile = {
  ...centersPrint,
  loadRecords: async () => ({ cells: [{ id: 'a', statusId: 'active', code: '۱', name: 'مرکز الف', status: 'فعال', region: '—', phone: '—', address: '—' }], periodId: 'period-1' }),
};
const layouts = [{ id: 't1', name: 'قالب شرکت', doc: standardDoc(centersPrint) }];
const templateAnswer = (answeredFor = 'company-1', withLayouts = layouts) =>
  new Response(JSON.stringify({ companyId: answeredFor, content: { layouts: withLayouts, defaultId: 't1', logo: '' }, rowVersion: null }), { status: 200, headers: { 'Content-Type': 'application/json' } });

function open(onClose = vi.fn(), answeredFor = 'company-1') {
  vi.stubGlobal('fetch', vi.fn(async () => templateAnswer(answeredFor)));
  render(<RouterProvider routes={[]}><PrintDialog profile={profile} companyId="company-1" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={onClose} /></RouterProvider>);
  return onClose;
}

const session: Session = { username: 'hamid', fullName: 'حمید رضایی', accountKind: 'User', isAdministrator: false };
const context: SelectedContext = {
  company: { id: 'company-1', name: 'شرکت نمونه', nationalId: null, roleName: 'مدیر سیستم' },
  fiscalPeriod: { id: 'period-1', title: 'سال مالی ۱۴۰۵', startDate: '2026-03-21', endDate: '2027-03-20', status: 'Open', isSelectable: true, accessMode: 'readWrite' },
};
const access: AccessSnapshot = { status: 'ready', isInstallationAdministrator: true, companyId: 'company-1', companyCodes: [] };
const routeData = { session, context, access, refreshAccess: () => undefined, refreshContext: async () => true, onUnauthenticated: (): boolean => false } as unknown as AppRouteData;

function Go({ to, label }: { to: string; label: string }) {
  const navigate = useNavigate();
  return (
    <button type="button" onClick={() => navigate(to)}>
      {label}
    </button>
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
  resetFormsForTests();
});

describe('PrintDialog', () => {
  it('shows the overview first and then «چاپ و خروجی» with every format', async () => {
    open();
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    expect(await within(dialog).findByRole('button', { name: /قالب شرکت/ })).toHaveAttribute('aria-pressed', 'true');
    expect(within(dialog).getByRole('button', { name: '+ چاپ جدید' })).toBeEnabled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'چاپ و خروجی' }));
    const out = screen.getByRole('dialog', { name: 'چاپ و خروجی' });
    for (const format of ['PDF', 'Excel', 'Word', 'CSV', 'HTML']) expect(within(out).getByRole('button', { name: format })).toBeEnabled();
    expect(within(out).getByRole('button', { name: '✕ بستن و خروج' })).toBeInTheDocument();
  });

  it('offers no layout of another company', async () => {
    open(vi.fn(), 'company-2');
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('شرکت فعال تغییر کرده است');
    expect(within(dialog).queryByRole('button', { name: /قالب شرکت/ })).not.toBeInTheDocument();
  });

  it('keeps Tab inside the dialog', async () => {
    open();
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    await within(dialog).findByRole('button', { name: /قالب شرکت/ });
    const stops = within(dialog).getAllByRole('button').filter((b) => !(b as HTMLButtonElement).disabled);
    dialog.focus();
    fireEvent.keyDown(window, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(stops[stops.length - 1]);
    fireEvent.keyDown(window, { key: 'Tab' });
    expect(document.activeElement).toBe(stops[0]);
  });

  it('says there is nothing to print for a card of an empty list', async () => {
    const card = [{ id: 'c1', name: 'کارت', doc: { ...standardDoc(centersPrint), kind: 'card' as const } }];
    vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ companyId: 'company-1', content: { layouts: card, defaultId: 'c1', logo: '' }, rowVersion: null }), { status: 200, headers: { 'Content-Type': 'application/json' } })));
    render(<RouterProvider routes={[]}><PrintDialog profile={{ ...profile, loadRecords: async () => ({ cells: [], periodId: 'period-1' }) }} companyId="company-1" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={vi.fn()} /></RouterProvider>);
    expect(await screen.findByText('موردی برای چاپ وجود ندارد.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'چاپ و خروجی' })).toBeDisabled();
  });

  it('closes with Escape', () => {
    const onClose = open();
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(onClose).toHaveBeenCalled();
  });

  it('makes the scrolling pages region focusable and named in «چاپ و خروجی»', async () => {
    open();
    const pick = screen.getByRole('dialog', { name: 'چاپ' });
    await within(pick).findByRole('button', { name: /قالب شرکت/ });
    fireEvent.click(within(pick).getByRole('button', { name: 'چاپ و خروجی' }));
    const out = screen.getByRole('dialog', { name: 'چاپ و خروجی' });
    const region = within(out).getByRole('region', { name: 'صفحه‌های چاپ' });
    expect(region.getAttribute('tabindex')).toBe('0');
    // It is part of the dialog's Tab trap: the same selector the handler cycles through holds it.
    const stops = [...out.querySelectorAll<HTMLElement>('button:not(:disabled), select:not(:disabled), input:not(:disabled), [href], [tabindex="0"]')];
    expect(stops).toContain(region);
  });

  it('keeps the focus inside the dialog when the mode changes', async () => {
    open();
    const pick = screen.getByRole('dialog', { name: 'چاپ' });
    await within(pick).findByRole('button', { name: /قالب شرکت/ });
    expect(document.activeElement).toBe(pick);
    fireEvent.click(within(pick).getByRole('button', { name: 'چاپ و خروجی' }));
    const out = screen.getByRole('dialog', { name: 'چاپ و خروجی' });
    expect(document.activeElement).toBe(out);
  });

  it('prints no records of another work context', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => templateAnswer('company-1')));
    render(
      <AppRouteDataContext.Provider value={routeData}>
        <RouterProvider routes={[]}>
          <PrintDialog
            profile={{ ...profile, loadRecords: async () => ({ cells: [{ id: 'b', statusId: 'active', code: '۲', name: 'مرکز ب', status: 'فعال', region: '—', phone: '—', address: '—' }], periodId: 'period-2' }) }}
            companyId="company-1"
            scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]}
            onClose={vi.fn()}
          />
        </RouterProvider>
      </AppRouteDataContext.Provider>,
    );
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    // The templates passed their company check, but the records name another period: nothing is offered.
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('شرکت فعال تغییر کرده است');
    expect(within(dialog).queryByRole('button', { name: /قالب شرکت/ })).not.toBeInTheDocument();
  });

  it('stays out of a hidden workspace tab: no dialog and no keys until its tab is active again', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    vi.stubGlobal('fetch', vi.fn(async () => templateAnswer('company-1')));
    window.history.pushState(null, '', '/app/print');
    render(
      <AppRouteDataContext.Provider value={routeData}>
        <AppShell
          session={session}
          context={context}
          access={access}
          workspaceTabs
          onChangeContext={vi.fn()}
          onLogout={vi.fn().mockResolvedValue(undefined)}
          routes={[
            { path: '/print', title: 'چاپ', element: () => (<><PrintDialog profile={profile} companyId="company-1" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={onClose} /><Go to="/other" label="دیگر" /></>) },
            { path: '/other', title: 'دیگر', element: () => <Go to="/print" label="بازگشت به چاپ" /> },
          ]}
        >
          <main>جایگزین</main>
        </AppShell>
      </AppRouteDataContext.Provider>,
    );
    expect(await screen.findByRole('dialog', { name: 'چاپ' })).toBeTruthy();
    // The old page stays mounted when another tab becomes active, but its dialog must not cover it.
    await user.click(screen.getByRole('button', { name: 'دیگر' }));
    expect(await screen.findByText('بازگشت به چاپ')).toBeTruthy();
    expect(screen.queryByRole('dialog', { name: 'چاپ' })).toBeNull();
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(onClose).not.toHaveBeenCalled();
    // Back on its own tab the dialog is there again, with what had been chosen, and the keyboard focus
    // comes back inside the modal instead of staying on the pane heading behind it.
    await user.click(screen.getByRole('button', { name: 'بازگشت به چاپ' }));
    const restored = await screen.findByRole('dialog', { name: 'چاپ' });
    expect(document.activeElement).toBe(restored);
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(onClose).toHaveBeenCalled();
  });

  it('leaves nothing stale printable while a retry read is in flight', async () => {
    let delayed = false;
    vi.stubGlobal('fetch', vi.fn(async () => {
      if (delayed) await new Promise((r) => setTimeout(r, 40));
      return templateAnswer('company-1');
    }));
    const view = render(<RouterProvider routes={[]}><PrintDialog profile={profile} companyId="company-1" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={vi.fn()} /></RouterProvider>);
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    await within(dialog).findByRole('button', { name: /قالب شرکت/ });
    expect(within(dialog).getByText('مرکز الف')).toBeTruthy();
    // The dialog is in «چاپ و خروجی» when the context change lands, like a user who had moved on.
    fireEvent.click(within(dialog).getByRole('button', { name: 'چاپ و خروجی' }));
    // A work context change remounts the reads: the templates of company-1 refuse company-2, and the
    // error stands over the data still held in state.
    view.rerender(<RouterProvider routes={[]}><PrintDialog profile={profile} companyId="company-2" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={vi.fn()} /></RouterProvider>);
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('شرکت فعال تغییر کرده است');
    // The retry repeats from scratch: the accepted data leaves the screen while the read is in flight,
    // and the output view shows the preparing status instead of dereferencing the absent layout.
    delayed = true;
    fireEvent.click(within(dialog).getByRole('button', { name: 'تلاش دوباره' }));
    expect(within(dialog).queryByText('مرکز الف')).not.toBeInTheDocument();
    expect(within(dialog).getByRole('status')).toHaveTextContent('در حال آماده‌سازی چاپ…');
    expect(within(dialog).getByRole('region', { name: 'صفحه‌های چاپ' })).toBeTruthy();
    // The exit stays available in the fallback view: the dialog can always be closed.
    expect(within(dialog).getByRole('button', { name: '✕ بستن و خروج' })).toBeTruthy();
    // The replacement answers with the other company's templates: blocked again, with nothing shown.
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('شرکت فعال تغییر کرده است');
    expect(within(dialog).queryByText('مرکز الف')).not.toBeInTheDocument();
  });

  it('retries a failed card alone, without rereading the shared templates', async () => {
    const cardLayouts = [{ id: 'card', name: 'شناسنامه', doc: { ...standardDoc(centersPrint), kind: 'card' as const } }];
    let templateCalls = 0;
    let cardCalls = 0;
    vi.stubGlobal('fetch', vi.fn(async (input: string) => {
      if (String(input).includes('print-templates')) {
        templateCalls += 1;
        return templateAnswer('company-1', cardLayouts);
      }
      throw new Error('unexpected fetch');
    }));
    const p: PrintProfile = {
      ...profile,
      loadCard: async () => {
        cardCalls += 1;
        if (cardCalls === 1) throw new Error('boom');
        return { code: '۱', sections: { basic: [['کد', '۱']] } };
      },
    };
    render(<RouterProvider routes={[]}><PrintDialog profile={p} companyId="company-1" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={vi.fn()} /></RouterProvider>);
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    expect(await within(dialog).findByRole('alert')).toBeTruthy();
    expect(within(dialog).getByRole('button', { name: 'چاپ و خروجی' })).toBeDisabled();
    // The card repeats alone: the accepted templates are not reread, so a transient shared failure
    // cannot hide the recovered card behind a new error.
    fireEvent.click(within(dialog).getByRole('button', { name: 'تلاش دوباره' }));
    expect(await within(dialog).findByRole('button', { name: 'چاپ و خروجی' })).toBeEnabled();
    expect(within(dialog).queryByRole('alert')).not.toBeInTheDocument();
    expect(templateCalls).toBe(1);
  });

  it('offers a retry after a failed load and recovers with it', async () => {
    let healthy = false;
    vi.stubGlobal('fetch', vi.fn(async () => {
      if (!healthy) return new Response(null, { status: 500 });
      return templateAnswer('company-1');
    }));
    render(<RouterProvider routes={[]}><PrintDialog profile={profile} companyId="company-1" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={vi.fn()} /></RouterProvider>);
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    expect(await within(dialog).findByRole('alert')).toBeTruthy();
    expect(within(dialog).queryByRole('button', { name: /قالب شرکت/ })).not.toBeInTheDocument();
    healthy = true;
    fireEvent.click(within(dialog).getByRole('button', { name: 'تلاش دوباره' }));
    expect(await within(dialog).findByRole('button', { name: /قالب شرکت/ })).toBeInTheDocument();
    expect(within(dialog).queryByRole('alert')).not.toBeInTheDocument();
  });
});
