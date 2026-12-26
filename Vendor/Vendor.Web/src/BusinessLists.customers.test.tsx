import { afterEach, describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { BusinessLists, type BusinessSection } from './BusinessLists';

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) };
}

function customerPage(items: unknown[]) {
  return {
    items, page: 1, pageSize: 25, totalCount: items.length, totalPages: 1,
    hasPreviousPage: false, hasNextPage: false,
  };
}

const rows = [
  {
    id: 'customer-1', rowVersion: 'AQIDBAUG', customerNumber: 'CUS-0001',
    legalName: 'شرکت الف', displayName: 'الف', status: 'Active',
    setupSummary: { status: 'InProgress', currentStep: 4, verifiedSteps: [1, 2, 3], softwareStatus: 'Failed', updatedAtUtc: '2026-12-18T12:00:00Z' },
  },
  {
    id: 'customer-2', rowVersion: 'AQIDBAUH', customerNumber: 'CUS-0002',
    legalName: 'شرکت ب', displayName: 'ب', status: 'Suspended',
    setupSummary: { status: null, currentStep: null, verifiedSteps: [], softwareStatus: 'Ready', updatedAtUtc: null },
  },
];

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function installListApi(items: unknown[] = rows) {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url.startsWith('/api/vendor/customers/')) return Promise.resolve(response(customerPage(items)));
    if (url === '/api/vendor/approvals/pending/customer/customer-1') {
      return Promise.resolve(response({ status: 'None' }));
    }
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

async function openRowMenu(customerName: string) {
  fireEvent.click(await screen.findByRole('button', { name: `عملیات مشتری ${customerName}` }));
  return screen.findByRole('menu', { name: `عملیات مشتری ${customerName}` });
}

describe('customer list management', () => {
  it('offers the status change only when the session may request approvals', async () => {
    installListApi();
    const { unmount } = render(<BusinessLists
      section="customers"
      permissions={['vendor.customers.read', 'vendor.customers.manage']}
    />);

    const withoutApproval = await openRowMenu('الف');
    expect(within(withoutApproval).queryByRole('menuitem', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument();
    unmount();

    render(<BusinessLists
      section="customers"
      permissions={['vendor.customers.read', 'vendor.customers.manage', 'vendor.approvals.request']}
    />);

    const active = await openRowMenu('الف');
    expect(within(active).getByRole('menuitem', { name: 'غیرفعال‌کردن مشتری' })).toBeInTheDocument();

    // A suspended customer offers reactivation, never a second suspension.
    const suspended = await openRowMenu('ب');
    expect(within(suspended).getByRole('menuitem', { name: 'فعال‌کردن مجدد مشتری' })).toBeInTheDocument();
    expect(within(suspended).queryByRole('menuitem', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument();
  });

  it('opens the one-operator status dialog from the row menu', async () => {
    installListApi();
    render(<BusinessLists
      section="customers"
      permissions={['vendor.customers.read', 'vendor.customers.manage', 'vendor.approvals.request']}
    />);

    fireEvent.click(within(await openRowMenu('الف')).getByRole('menuitem', { name: 'غیرفعال‌کردن مشتری' }));

    const dialog = await screen.findByRole('dialog', { name: 'غیرفعال‌کردن مشتری' });
    expect(within(dialog).getByText(/CUS-0001/)).toBeInTheDocument();
    expect(within(dialog).getByText(/نیازی به تأیید اپراتور دوم ندارد/)).toBeInTheDocument();
  });

  it('filters the loaded page and says that the search is page-scoped', async () => {
    installListApi();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} />);

    expect(await screen.findByText('شرکت الف')).toBeInTheDocument();
    expect(screen.getByText('شرکت ب')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('جست‌وجو در این صفحه'), { target: { value: 'CUS-0002' } });

    expect(screen.queryByText('شرکت الف')).not.toBeInTheDocument();
    expect(screen.getByText('شرکت ب')).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('۱ نتیجه از ۲ رکورد همین صفحه');

    fireEvent.change(screen.getByLabelText('جست‌وجو در این صفحه'), { target: { value: 'ناموجود' } });
    expect(screen.getByText('رکوردی با این جست‌وجو و فیلترها پیدا نشد')).toBeInTheDocument();
  });

  it('searches setup progress by both Latin and Persian digits on the current page', async () => {
    installListApi();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} />);

    const search = await screen.findByLabelText('جست‌وجو در این صفحه');
    expect(screen.getByRole('progressbar', { name: 'پیشرفت راه‌اندازی الف' })).toHaveAttribute('aria-valuenow', '29');

    fireEvent.change(search, { target: { value: '29' } });
    expect(screen.getByText('شرکت الف')).toBeInTheDocument();
    expect(screen.queryByText('شرکت ب')).not.toBeInTheDocument();

    fireEvent.change(search, { target: { value: '۲۹' } });
    expect(screen.getByText('شرکت الف')).toBeInTheDocument();
    expect(screen.queryByText('شرکت ب')).not.toBeInTheDocument();
  });

  it('renders verified setup progress and filters current-page customer and setup states', async () => {
    installListApi();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} />);

    expect(await screen.findByRole('progressbar', { name: 'پیشرفت راه‌اندازی الف' })).toHaveAttribute('aria-valuenow', '29');
    expect(screen.getByText(/آخرین مرحلهٔ تأییدشده: ۳\. محصول و مجوز/)).toBeInTheDocument();
    expect(screen.getByText(/نرم‌افزار: ناموفق؛ نیازمند بررسی/)).toBeInTheDocument();
    expect(screen.getByText('بدون راه‌اندازی ثبت‌شده')).toBeInTheDocument();
    expect(screen.getByRole('progressbar', { name: 'پیشرفت راه‌اندازی ب' })).toHaveAttribute('aria-valuenow', '0');
    expect(screen.getByText(/نرم‌افزار: آمادهٔ نصب/)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('فیلتر وضعیت مشتری'), { target: { value: 'Suspended' } });
    expect(screen.queryByText('شرکت الف')).not.toBeInTheDocument();
    expect(screen.getByText('شرکت ب')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('فیلتر وضعیت مشتری'), { target: { value: 'all' } });
    fireEvent.change(screen.getByLabelText('فیلتر وضعیت راه‌اندازی'), { target: { value: 'InProgress' } });
    expect(screen.getByText('شرکت الف')).toBeInTheDocument();
    expect(screen.queryByText('شرکت ب')).not.toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('فیلتر وضعیت راه‌اندازی'), { target: { value: 'none' } });
    expect(screen.queryByText('شرکت الف')).not.toBeInTheDocument();
    expect(screen.getByText('شرکت ب')).toBeInTheDocument();
  });

  it('sorts the current page by verified setup progress in both directions', async () => {
    installListApi();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} />);

    const sort = await screen.findByRole('button', { name: 'مرتب‌سازی بر اساس وضعیت راه‌اندازی' });
    fireEvent.click(sort);
    expect(within(screen.getAllByRole('row')[1]!).getByText('CUS-0002')).toBeInTheDocument();

    fireEvent.click(sort);
    expect(within(screen.getAllByRole('row')[1]!).getByText('CUS-0001')).toBeInTheDocument();
  });

  it('returns keyboard focus to the operations trigger before running a row action', async () => {
    installListApi();
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    render(<BusinessLists
      section="customers"
      permissions={['vendor.customers.read', 'vendor.customers.manage']}
      onFormRoute={() => {}}
    />);

    const trigger = await screen.findByRole('button', { name: 'عملیات مشتری الف' });
    trigger.focus();
    fireEvent.click(trigger);

    const menu = await screen.findByRole('menu', { name: 'عملیات مشتری الف' });
    const edit = within(menu).getByRole('menuitem', { name: 'ویرایش در تب جدید' });
    edit.focus();
    expect(document.activeElement).toBe(edit);

    fireEvent.click(edit);

    // The clicked menuitem disappears; a dialog opened by the action must not capture a removed node
    // as its focus-return target, so focus goes back to the still-mounted trigger first.
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    expect(document.activeElement).toBe(trigger);
    expect(open).toHaveBeenCalledWith('#/customers?form=edit&recordId=customer-1', '_blank', 'noopener');
    open.mockRestore();
  });

  it('hides every row write from a read-only session', async () => {
    installListApi();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} />);

    expect(await screen.findByText('شرکت الف')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'عملیات مشتری الف' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'ثبت مشتری' })).not.toBeInTheDocument();
  });
});

/**
 * A status change spans two awaited calls (request + decision). The dialog may disappear in the
 * middle of that flow (navigation closes it, and the operator can reopen the same customer), so the
 * page must be able to tell which *cycle* an answer belongs to. These tests hold the first request
 * open, close the dialog by navigating, reopen the same customer and then let the old answer arrive.
 *
 * They also pin two server facts that the generation guard must not swallow: an accepted approval
 * keeps existing for the customer (reopening continues it instead of posting a second request), and a
 * decision that commits after its dialog is gone still invalidates the row on screen.
 */
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(res => {
    resolve = res;
  });
  return { promise, resolve };
}

function emptyPage() {
  return { items: [], page: 1, pageSize: 25, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false };
}

const STATUS_PERMISSIONS = [
  'vendor.customers.read',
  'vendor.customers.manage',
  'vendor.approvals.request',
  'vendor.installations.read',
  'vendor.installations.manage',
];

/** Hosts the real page and lets the test move between two business sections, like the sidebar. */
function SectionHarness() {
  const [section, setSection] = useState<BusinessSection>('customers');
  return (
    <div>
      <button type="button" onClick={() => setSection('installations')}>رفتن به نصب‌ها</button>
      <button type="button" onClick={() => setSection('customers')}>بازگشت به مشتریان</button>
      <BusinessLists section={section} permissions={STATUS_PERMISSIONS} />
    </div>
  );
}

/**
 * The customers list answers with the given rows, so a refetch after a committed change is visible in
 * the table. `decision` is resolved by the test.
 */
function installDeferredApi(options: {
  rows?: unknown[];
  holdDecision?: boolean;
  /** Status of the 1st, 2nd, … decision answer; the last one repeats. Defaults to success. */
  decisionStatuses?: number[];
  /**
   * `none`: nothing pending. `approval`: a Pending approval exists. `after-request`: it appears once
   * the status-change request has been sent (the server commits before it answers). `elsewhere`:
   * another operator holds the pending approval, so this account can neither create nor decide.
   */
  pendingLookup?: 'none' | 'approval' | 'after-request' | 'elsewhere';
} = {}) {
  const firstRequest = deferred<ReturnType<typeof response>>();
  const decision = deferred<ReturnType<typeof response>>();
  const calls = { statusChange: 0, decisions: [] as string[], pending: 0, customerList: 0 };
  const decisionStatuses = options.decisionStatuses ?? [200];
  let listRows = options.rows ?? rows;
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url.startsWith('/api/vendor/customers/')) {
      calls.customerList += 1;
      return Promise.resolve(response(customerPage(listRows)));
    }
    if (url.startsWith('/api/vendor/installations/')) return Promise.resolve(response(emptyPage()));
    if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-status' }));
    if (url === '/api/vendor/approvals/status-change') {
      calls.statusChange += 1;
      return calls.statusChange === 1
        ? firstRequest.promise
        : Promise.resolve(response({ id: 'approval-new', rowVersion: 'AQIDBAUG' }, 202));
    }
    if (url.startsWith('/api/vendor/approvals/pending/customer/')) {
      calls.pending += 1;
      // Explicit lookup contract: 200 `status: None` = authorized operator, nothing pending for it.
      if (options.pendingLookup === 'approval') {
        return Promise.resolve(response({ id: 'approval-recovered', status: 'Pending', rowVersion: 'AQIDBAUH' }));
      }
      if (options.pendingLookup === 'elsewhere') {
        return Promise.resolve(response({ status: 'PendingElsewhere' }));
      }
      if (options.pendingLookup === 'after-request' && calls.statusChange > 0) {
        // The approval the first request created is the one the server now reports.
        return Promise.resolve(response({ id: 'approval-old', status: 'Pending', rowVersion: 'AQIDBAUG' }));
      }
      return Promise.resolve(response({ status: 'None' }));
    }
    if (url.endsWith('/decision')) {
      calls.decisions.push(url);
      const index = Math.min(calls.decisions.length - 1, decisionStatuses.length - 1);
      const status = decisionStatuses[index]!;
      if (status !== 200) return Promise.resolve(response({ error: 'forbidden' }, status));
      return options.holdDecision ? decision.promise : Promise.resolve(response({ status: 'Approved' }));
    }
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return {
    firstRequest,
    decision,
    calls,
    /** Rows returned by the next list requests, e.g. the customer's new status. */
    setRows(next: unknown[]) {
      listRows = next;
    },
  };
}

const suspendedRows = [
  { ...rows[0], rowVersion: 'AQIDBAUI', status: 'Suspended' },
  rows[1],
];

async function openStatusDialog(customerName: string, action = 'غیرفعال‌کردن مشتری') {
  fireEvent.click(within(await openRowMenu(customerName)).getByRole('menuitem', { name: action }));
  return screen.findByRole('dialog', { name: action });
}

describe('customer status operation generation', () => {
  it('ignores a late answer of a closed cycle and continues the server approval on reopen', async () => {
    // The server commits the approval before it answers, so the reopened cycle finds it with its own
    // opening lookup; the late answer of the closed cycle must neither decide it nor write the cache.
    const api = installDeferredApi({ pendingLookup: 'after-request' });
    render(<SectionHarness />);

    const first = await openStatusDialog('الف');
    fireEvent.click(within(first).getByRole('button', { name: 'غیرفعال‌کردن مشتری' }));
    expect(await within(first).findByText('در حال ثبت…')).toBeInTheDocument();

    // Navigation closes the dialog while the request is still in flight.
    fireEvent.click(screen.getByRole('button', { name: 'رفتن به نصب‌ها' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به مشتریان' }));
    const second = await openStatusDialog('الف');

    // The reopened dialog is a fresh cycle, not the busy state of the previous one.
    expect(within(second).queryByText('در حال ثبت…')).not.toBeInTheDocument();

    // The answer of the OLD cycle arrives now.
    api.firstRequest.resolve(response({ id: 'approval-old', rowVersion: 'AQIDBAUG' }, 202));
    await new Promise(resolve => setTimeout(resolve, 30));

    // It must not close the new dialog, must not decide the old approval and must not post a notice…
    expect(screen.getByRole('dialog', { name: 'غیرفعال‌کردن مشتری' })).toBeInTheDocument();
    expect(api.calls.decisions).toEqual([]);
    expect(screen.queryByText(/تغییر کرد و در ممیزی ثبت شد/)).not.toBeInTheDocument();

    // …but the server does hold a Pending approval for this customer. The reopened cycle continues it
    // instead of posting a second request the unique pending index would reject.
    expect(within(second).getByText(/همان درخواست ادامه داده می‌شود/)).toBeInTheDocument();
    fireEvent.click(within(second).getByRole('button', { name: 'تصمیم دوباره همین درخواست' }));

    expect(await screen.findByText(/تغییر کرد و در ممیزی ثبت شد/)).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument());
    expect(api.calls.statusChange).toBe(1);
    expect(api.calls.decisions).toEqual(['/api/vendor/approvals/approval-old/decision']);
  });

  it('never lets a late answer for one customer touch the dialog of another', async () => {
    const api = installDeferredApi();
    render(<SectionHarness />);

    const first = await openStatusDialog('الف');
    fireEvent.click(within(first).getByRole('button', { name: 'غیرفعال‌کردن مشتری' }));
    expect(await within(first).findByText('در حال ثبت…')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'رفتن به نصب‌ها' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به مشتریان' }));

    // A different customer: the menu offers reactivation for the suspended row.
    fireEvent.click(within(await openRowMenu('ب')).getByRole('menuitem', { name: 'فعال‌کردن مجدد مشتری' }));
    const other = await screen.findByRole('dialog', { name: 'فعال‌کردن مجدد مشتری' });

    api.firstRequest.resolve(response({ id: 'approval-old', rowVersion: 'AQIDBAUG' }, 202));
    await new Promise(resolve => setTimeout(resolve, 30));

    expect(screen.getByRole('dialog', { name: 'فعال‌کردن مجدد مشتری' })).toBe(other);
    expect(api.calls.decisions).toEqual([]);
    expect(screen.queryByText(/تغییر کرد و در ممیزی ثبت شد/)).not.toBeInTheDocument();
    // A's accepted approval belongs to A: B is not told to continue somebody else's request.
    expect(within(other).queryByText(/همان درخواست ادامه داده می‌شود/)).not.toBeInTheDocument();
  });

  it('refreshes the list when a decision commits after its dialog cycle was closed', async () => {
    const api = installDeferredApi({ holdDecision: true });
    render(<SectionHarness />);

    const first = await openStatusDialog('الف');
    fireEvent.click(within(first).getByRole('button', { name: 'غیرفعال‌کردن مشتری' }));
    // The request is accepted and the decision stays in flight.
    expect(await within(first).findByText('در حال ثبت…')).toBeInTheDocument();
    api.firstRequest.resolve(response({ id: 'approval-old', rowVersion: 'AQIDBAUG' }, 202));
    await waitFor(() => expect(api.calls.decisions).toEqual(['/api/vendor/approvals/approval-old/decision']));

    // Navigation closes the dialog (and its generation) while the decision is still running.
    fireEvent.click(screen.getByRole('button', { name: 'رفتن به نصب‌ها' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به مشتریان' }));

    // The operator opens the same customer again; this cycle must not be closed by the old answer.
    const second = await openStatusDialog('الف');
    const listFetches = api.calls.customerList;
    api.setRows(suspendedRows);

    // The decision of the superseded cycle commits now.
    api.decision.resolve(response({ status: 'Approved' }));
    await waitFor(() => expect(api.calls.customerList).toBeGreaterThan(listFetches));

    // The newer dialog keeps its own state and is not replaced by an obsolete notice…
    expect(screen.getByRole('dialog', { name: 'غیرفعال‌کردن مشتری' })).toBe(second);
    expect(within(second).queryByText(/تغییر کرد و در ممیزی ثبت شد/)).not.toBeInTheDocument();
    // …but the row on screen is refetched from the server, so it cannot keep showing «فعال».
    await waitFor(() => {
      const row = screen.getByText('شرکت الف').closest('tr');
      expect(row).not.toBeNull();
      expect(within(row as HTMLElement).getByText('غیرفعال')).toBeInTheDocument();
    });
  });

  it('checks the server once when the dialog opens and then reuses the retained approval', async () => {
    // The first decision is refused (permission), so the approval stays Pending; the retry succeeds.
    const api = installDeferredApi({ decisionStatuses: [403, 200] });
    render(<SectionHarness />);

    const first = await openStatusDialog('الف');
    // Opening a cycle without a retained approval asks the server once (reload/remount recovery).
    await waitFor(() => expect(api.calls.pending).toBe(1));
    fireEvent.click(within(first).getByRole('button', { name: 'غیرفعال‌کردن مشتری' }));
    api.firstRequest.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
    // The decision fails with a permission answer, so the approval stays Pending.
    await waitFor(() => expect(api.calls.decisions).toEqual(['/api/vendor/approvals/approval-1/decision']));
    expect(await within(first).findByText(/می‌توانید همین درخواست را دوباره تصمیم بگیرید/)).toBeInTheDocument();

    // Closing and reopening the same customer continues the same approval: no new request and no
    // second lookup, because the page still holds the approval the server accepted.
    fireEvent.click(within(first).getByRole('button', { name: 'انصراف' }));
    const second = await openStatusDialog('الف');
    expect(within(second).getByText(/همان درخواست ادامه داده می‌شود/)).toBeInTheDocument();
    fireEvent.click(within(second).getByRole('button', { name: 'تصمیم دوباره همین درخواست' }));

    expect(await screen.findByText(/تغییر کرد و در ممیزی ثبت شد/)).toBeInTheDocument();
    expect(api.calls.statusChange).toBe(1);
    expect(api.calls.pending).toBe(1);
  });
});

describe('customer status dialog approvals link', () => {
  it('hands the approvals page to the dialog only when the session may read approvals', async () => {
    // Without `vendor.approvals.read` the destination page is denied, so offering the button would be a
    // dead end: the page removes the handler instead of rendering a link it cannot follow.
    installDeferredApi({ pendingLookup: 'elsewhere' });
    const first = render(
      <BusinessLists section="customers" permissions={STATUS_PERMISSIONS} onOpenApprovals={vi.fn()} />,
    );
    const denied = await openStatusDialog('الف');
    expect(await within(denied).findByText(/درخواست جدیدی ثبت نکنید/)).toBeInTheDocument();
    expect(within(denied).queryByRole('button', { name: 'درخواست‌های تأیید' })).not.toBeInTheDocument();
    first.unmount();

    const onOpenApprovals = vi.fn();
    render(
      <BusinessLists
        section="customers"
        permissions={[...STATUS_PERMISSIONS, 'vendor.approvals.read']}
        onOpenApprovals={onOpenApprovals}
      />,
    );
    const allowed = await openStatusDialog('الف');
    fireEvent.click(await within(allowed).findByRole('button', { name: 'درخواست‌های تأیید' }));
    expect(onOpenApprovals).toHaveBeenCalledTimes(1);
  });
});
